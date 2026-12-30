use std::{
    fs::File,
    io::{BufRead, BufReader, Write},
    os::windows::io::FromRawHandle,
    ptr::null_mut,
    sync::{
        atomic::{AtomicUsize, Ordering::*},
        mpsc, Arc, Mutex,
    },
    thread,
};
use windows_sys::Win32::{
    Foundation::*, Storage::FileSystem::PIPE_ACCESS_DUPLEX, System::Pipes::*,
};
#[derive(Clone)]
struct Sender {
    tx: mpsc::Sender<String>,
    bytes: Arc<AtomicUsize>,
}
impl Sender {
    // A minimum charge bounds even one-byte lines to 16,384 slots per MiB.
    fn charge(line: &str) -> usize {
        line.len().max(64)
    }
    fn enqueue(&self, s: String, limit: usize) -> Result<(), mpsc::TrySendError<String>> {
        let n = Self::charge(&s);
        if self.bytes.fetch_add(n, Relaxed) + n > limit {
            self.bytes.fetch_sub(n, Relaxed);
            return Err(mpsc::TrySendError::Full(s));
        }
        self.tx.send(s).map_err(|err| {
            self.bytes.fetch_sub(n, Relaxed);
            mpsc::TrySendError::Disconnected(err.0)
        })
    }
    fn send(&self, mut s: String) {
        s.push('\n');
        // Leave space for acknowledgements. Telemetry never waits for a reader.
        let _ = self.enqueue(s, 960 * 1024);
    }
    fn reply(&self, mut s: String) -> bool {
        s.push('\n');
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(2);
        // Each trace fragment is a complete frame so live messages can interleave.
        while s.len() > 512 * 1024 && s.starts_with("trace-begin\n") {
            let Some(i) = s[..512 * 1024].rfind('\n') else {
                return false;
            };
            if !self.enqueue_until(format!("{}\ntrace-more\n", &s[..i]), deadline) {
                return false;
            }
            s.replace_range(..=i, "trace-begin\n");
        }
        self.enqueue_until(s, deadline)
    }
    fn enqueue_until(&self, mut s: String, deadline: std::time::Instant) -> bool {
        if s.len() > 1048576 {
            return false;
        }
        loop {
            match self.enqueue(s, 1048576) {
                Ok(()) => return true,
                Err(mpsc::TrySendError::Full(back)) => s = back,
                Err(mpsc::TrySendError::Disconnected(_)) => return false,
            }
            if std::time::Instant::now() >= deadline {
                return false;
            }
            thread::sleep(std::time::Duration::from_millis(2));
        }
    }
}
#[derive(Default)]
pub struct Bus(Mutex<Option<Sender>>);
impl Bus {
    pub fn send(&self, s: impl Into<String>) {
        if let Some(tx) = self.0.lock().unwrap().clone() {
            tx.send(s.into())
        }
    }
    pub fn connected(&self) -> bool {
        self.0.lock().unwrap().is_some()
    }
}
pub trait Host: Send + Sync + 'static {
    fn bus(&self) -> &Bus;
    fn state(&self) -> String;
    fn command(&self, line: &str) -> String;
    fn disconnected(&self);
}
pub fn serve(host: Arc<impl Host>, test: bool) -> std::io::Result<()> {
    let pipe = if test {
        r"\\.\pipe\nib-core-test"
    } else {
        r"\\.\pipe\nib-core"
    };
    let name: Vec<_> = pipe.encode_utf16().chain([0]).collect();
    loop {
        let raw = unsafe {
            CreateNamedPipeW(
                name.as_ptr(),
                PIPE_ACCESS_DUPLEX | windows_sys::Win32::Storage::FileSystem::FILE_FLAG_OVERLAPPED,
                PIPE_REJECT_REMOTE_CLIENTS,
                1,
                65536,
                65536,
                0,
                null_mut(),
            )
        };
        if raw == INVALID_HANDLE_VALUE {
            return Err(std::io::Error::last_os_error());
        }
        let file = unsafe { File::from_raw_handle(raw) };
        let event = crate::windows::Handle::event();
        let mut ov = OVERLAPPED::default();
        ov.hEvent = event.0;
        unsafe {
            if ConnectNamedPipe(raw, &mut ov) == 0 {
                match GetLastError() {
                    ERROR_PIPE_CONNECTED => {}
                    ERROR_IO_PENDING => {
                        let mut n = 0;
                        if GetOverlappedResult(raw, &ov, &mut n, 1) == 0 {
                            continue;
                        }
                    }
                    _ => continue,
                }
            }
        }
        let mut writer = End::new(file.try_clone()?);
        let (tx, rx) = mpsc::channel::<String>();
        let bytes = Arc::new(AtomicUsize::new(0));
        let sender = Sender {
            tx,
            bytes: bytes.clone(),
        };
        let worker = thread::spawn(move || {
            for line in rx {
                if writer.write_all(line.as_bytes()).is_err() {
                    break;
                }
                bytes.fetch_sub(Sender::charge(&line), Relaxed);
            }
        });
        sender.send(host.state());
        *host.bus().0.lock().unwrap() = Some(sender.clone());
        let mut input = BufReader::new(End::new(file));
        let mut block = String::new();
        loop {
            let mut line = String::new();
            use std::io::Read;
            if !matches!(input.by_ref().take(16385).read_line(&mut line),Ok(n) if n>0&&line.ends_with('\n'))
            {
                break;
            }
            let l = line.trim();
            if !block.is_empty()
                || matches!(
                    l.split_whitespace().next(),
                    Some("profile-begin" | "preview-begin" | "save-begin")
                )
            {
                if block.len() + line.len() > 65536 {
                    break;
                }
                block.push_str(&line);
                if l != "profile-end" {
                    continue;
                }
            } else {
                block = line
            }
            let reply = host.command(block.trim());
            block.clear();
            if !reply.is_empty() && !sender.reply(reply) {
                break;
            }
        }
        drop(sender);
        host.bus().0.lock().unwrap().take();
        host.disconnected();
        unsafe {
            CancelIoEx(raw, null_mut());
            DisconnectNamedPipe(raw);
        }
        let _ = worker.join();
    }
}

use std::os::windows::io::AsRawHandle;
use windows_sys::Win32::{
    Storage::FileSystem::{ReadFile, WriteFile},
    System::IO::*,
};
struct End(File, std::os::windows::io::OwnedHandle);
impl End {
    fn new(f: File) -> Self {
        let h = unsafe {
            windows_sys::Win32::System::Threading::CreateEventW(
                std::ptr::null(),
                1,
                0,
                std::ptr::null(),
            )
        };
        assert!(!h.is_null());
        Self(f, unsafe {
            std::os::windows::io::OwnedHandle::from_raw_handle(h)
        })
    }
    fn transfer(&self, op: impl FnOnce(HANDLE, *mut OVERLAPPED) -> i32) -> std::io::Result<usize> {
        let h = self.0.as_raw_handle();
        let mut ov = OVERLAPPED::default();
        ov.hEvent = self.1.as_raw_handle();
        let ov = &raw mut ov;
        unsafe {
            if op(h, ov) == 0 && GetLastError() != ERROR_IO_PENDING {
                return Err(std::io::Error::last_os_error());
            }
            let mut n = 0;
            if GetOverlappedResult(h, ov, &mut n, 1) == 0 {
                return Err(std::io::Error::last_os_error());
            }
            Ok(n as usize)
        }
    }
}
impl std::io::Read for End {
    fn read(&mut self, b: &mut [u8]) -> std::io::Result<usize> {
        self.transfer(|h, o| unsafe { ReadFile(h, b.as_mut_ptr(), b.len() as u32, null_mut(), o) })
    }
}
impl Write for End {
    fn write(&mut self, b: &[u8]) -> std::io::Result<usize> {
        self.transfer(|h, o| unsafe { WriteFile(h, b.as_ptr(), b.len() as u32, null_mut(), o) })
    }
    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn short_lines_leave_room_for_replies() {
        let (tx, rx) = mpsc::channel();
        let sender = Sender {
            tx,
            bytes: Default::default(),
        };
        for _ in 0..20000 {
            sender.send("x".to_owned());
        }
        assert_eq!(sender.bytes.load(Relaxed), 960 * 1024);
        assert!(sender.reply("ok".to_owned()));
        assert_eq!(rx.try_iter().count(), 960 * 1024 / 64 + 1);
        drop(rx);
        let used = sender.bytes.load(Relaxed);
        assert!(!sender.reply("ok".to_owned()));
        assert_eq!(sender.bytes.load(Relaxed), used);
    }
    #[test]
    fn priority_reply_survives_telemetry() {
        let (tx, rx) = mpsc::channel();
        let sender = Sender {
            tx,
            bytes: Default::default(),
        };
        for _ in 0..200 {
            sender.send("x".repeat(16000))
        }
        assert!(sender.reply("ok save 42".to_string()));
        assert!(sender.bytes.load(Relaxed) <= 1048576);
        assert_eq!(rx.try_iter().last().unwrap(), "ok save 42\n");
    }
    #[test]
    fn trace_fragments_are_complete() {
        let (tx, rx) = mpsc::channel();
        let sender = Sender {
            tx,
            bytes: Default::default(),
        };
        let row = "123 4 5 6 7 8 9 ".repeat(6) + "\n";
        assert!(sender.reply(format!("trace-begin\n{}trace-end", row.repeat(8001))));
        let frames: Vec<_> = rx.try_iter().collect();
        assert_eq!(frames.len(), 2);
        assert!(frames[0].ends_with("trace-more\n"));
        assert!(frames[1].ends_with("trace-end\n"));
        assert_eq!(
            frames.iter().map(|f| f.lines().count() - 2).sum::<usize>(),
            8001
        );
    }
}
