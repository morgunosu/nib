use crate::windows::Handle;
use std::{
    fs::File,
    io::{BufRead, BufReader},
    path::PathBuf,
};
use windows_sys::Win32::{
    Foundation::*,
    System::{Diagnostics::ToolHelp::*, Threading::*},
    UI::WindowsAndMessaging::*,
};
fn string(a: &[u16]) -> String {
    String::from_utf16_lossy(a.split(|c| *c == 0).next().unwrap_or_default())
}
pub fn conflicts() -> String {
    unsafe {
        let raw = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if raw == INVALID_HANDLE_VALUE {
            return "conflict-none".into();
        }
        let h = Handle(raw);
        let mut p = PROCESSENTRY32W::default();
        p.dwSize = size_of::<PROCESSENTRY32W>() as u32;
        let mut found = vec![];
        let mut ok = Process32FirstW(h.0, &mut p);
        while ok != 0 {
            let exe = string(&p.szExeFile);
            if matches!(
                exe.to_ascii_lowercase().as_str(),
                "opentabletdriver.daemon.exe"
                    | "wtabletservicepro.exe"
                    | "wtabletservicecon.exe"
                    | "wacom_tablet.exe"
                    | "pen_tablet.exe"
                    | "tabletdriverservice.exe"
                    | "huiontablet.exe"
                    | "pentabletservice.exe"
                    | "pentablet.exe"
                    | "tabletdriver.exe"
                    | "tabletdrivergui.exe"
                    | "next_tablet_driver.exe"
            ) {
                found.push(format!("conflict {exe}"))
            }
            ok = Process32NextW(h.0, &mut p)
        }
        found.sort();
        found.dedup();
        if found.is_empty() {
            "conflict-none".into()
        } else {
            found.join("\n")
        }
    }
}
pub fn map_title(title: &str) -> bool {
    let branch = |s: &str| {
        let k: String = s
            .to_ascii_lowercase()
            .chars()
            .filter(char::is_ascii_alphabetic)
            .collect();
        k == "ce" || k.contains("cuttingedge")
    };
    let Some((prefix, tail)) = title.split_once("osu!") else {
        return false;
    };
    if !prefix.is_empty() && !branch(prefix) {
        return false;
    }
    let tail = tail.trim_start();
    let Some((i, ch)) = tail
        .match_indices(['-', '–', '—'])
        .take(2)
        .find(|(i, _)| *i == 0 || branch(&tail[..*i]))
    else {
        return false;
    };
    let name = tail[i + ch.len()..].trim();
    match (name.rfind('['), name.rfind(']')) {
        (Some(a), Some(b)) => a > 0 && b > a + 1,
        (None, None) => name
            .split_once(" - ")
            .is_some_and(|(a, b)| !a.is_empty() && !b.trim().is_empty()),
        _ => false,
    }
}
#[derive(Clone, Copy, Debug, PartialEq)]
enum App {
    Other,
    Stable,
    Lazer(u64),
}

#[derive(Default)]
pub struct Game {
    foreground: Option<(u32, Handle, App)>,
    session: Lazer,
}

#[derive(Default)]
struct Lazer {
    pid: u32,
    epoch: u64,
    reader: Option<BufReader<File>>,
    active: bool,
    multi: bool,
    pending: String,
}
impl Lazer {
    fn transition(&mut self, line: &str) {
        let Some((_, s)) = line
            .split_once("OsuScreenStack#")
            .and_then(|(_, v)| v.split_once(") "))
        else {
            return;
        };
        if let Some(screen) = s
            .strip_prefix("entered ")
            .or_else(|| s.strip_prefix("resume to "))
        {
            self.active = screen.starts_with("SoloPlayer#")
                || screen.starts_with("MultiplayerPlayer#")
                || self.multi && screen.starts_with("ScreenGameplay#");
            self.multi = screen.starts_with("MultiplayerPlayerLoader#")
        } else if s.starts_with("suspended ") || s.starts_with("exit from ") {
            self.active = false;
            self.multi = s.starts_with("suspended MultiplayerPlayerLoader#")
        }
    }
    fn lazer(&mut self) -> bool {
        if self.reader.is_none() {
            let Some(dir) = std::env::var_os("APPDATA") else {
                return false;
            };
            let Ok(files) = std::fs::read_dir(PathBuf::from(dir).join("osu/logs")) else {
                return false;
            };
            let best = files
                .flatten()
                .filter_map(|f| {
                    let n = f
                        .file_name()
                        .to_str()?
                        .strip_suffix(".runtime.log")?
                        .parse::<u64>()
                        .ok()?;
                    (n >= self.epoch && n - self.epoch < 120).then(|| (n, f.path()))
                })
                .max();
            self.reader = best
                .and_then(|(_, p)| File::open(p).ok())
                .map(BufReader::new);
        }
        let Some(mut r) = self.reader.take() else {
            return false;
        };
        for _ in 0..8192 {
            match r.read_line(&mut self.pending) {
                Ok(0) => {
                    self.reader = Some(r);
                    return self.active;
                }
                Ok(_) => {
                    if self.pending.ends_with('\n') {
                        let line = std::mem::take(&mut self.pending);
                        self.transition(&line);
                        self.pending = line;
                        self.pending.clear();
                    }
                }
                Err(_) => {
                    self.pending.clear();
                    return false;
                }
            }
        }
        self.reader = Some(r);
        false
    }
}

impl Game {
    fn identify(&mut self, pid: u32) -> Option<App> {
        // PID reuse cannot revive an exited process handle.
        if let Some((id, proc, app)) = &self.foreground {
            if *id == pid && unsafe { WaitForSingleObject(proc.0, 0) } == WAIT_TIMEOUT {
                return Some(*app);
            }
        }
        self.foreground = None;
        unsafe {
            let query = PROCESS_QUERY_LIMITED_INFORMATION;
            let mut raw = OpenProcess(query | PROCESS_SYNCHRONIZE, 0, pid);
            let cache = !raw.is_null();
            if !cache {
                raw = OpenProcess(query, 0, pid);
                if raw.is_null() {
                    return None;
                }
            }
            let proc = Handle(raw);
            let mut path = [0u16; 1024];
            let mut n = path.len() as u32;
            if QueryFullProcessImageNameW(proc.0, 0, path.as_mut_ptr(), &mut n) == 0 {
                return None;
            }
            let path = PathBuf::from(string(&path[..n as usize]));
            let app = if !path
                .file_name()
                .is_some_and(|s| s.eq_ignore_ascii_case("osu!.exe"))
            {
                App::Other
            } else if path.with_file_name("osu.Game.dll").exists()
                || path.with_file_name("realm-wrappers.dll").exists()
            {
                let [mut start, mut end, mut k, mut u] = [FILETIME::default(); 4];
                if GetProcessTimes(proc.0, &mut start, &mut end, &mut k, &mut u) == 0 {
                    return None;
                }
                let secs =
                    (((start.dwHighDateTime as u64) << 32) | start.dwLowDateTime as u64) / 10000000;
                App::Lazer(secs.saturating_sub(11644473600))
            } else {
                App::Stable
            };
            if cache {
                self.foreground = Some((pid, proc, app));
            }
            Some(app)
        }
    }

    pub fn playing(&mut self) -> bool {
        let h = unsafe { GetForegroundWindow() };
        let mut pid = 0;
        if h.is_null() || unsafe { IsIconic(h) != 0 || GetWindowThreadProcessId(h, &mut pid) == 0 }
        {
            self.foreground = None;
            return false;
        }
        match self.identify(pid) {
            Some(App::Stable) => {
                let mut title = [0u16; 1024];
                let n = unsafe { GetWindowTextW(h, title.as_mut_ptr(), title.len() as i32) };
                map_title(&string(&title[..n as usize]))
            }
            Some(App::Lazer(epoch)) => {
                if self.session.pid != pid || self.session.epoch != epoch {
                    self.session = Lazer {
                        pid,
                        epoch,
                        ..Default::default()
                    };
                }
                self.session.lazer()
            }
            _ => false,
        }
    }
}

#[test]
fn process_cache_tracks_lifetime() {
    let pid = unsafe { GetCurrentProcessId() };
    let mut game = Game::default();
    assert_eq!(game.identify(pid), Some(App::Other));
    assert!(game.foreground.is_some());
    assert_eq!(game.identify(pid), Some(App::Other));
    assert_eq!(game.identify(0), None);
    assert!(game.foreground.is_none());
    // A signalled event simulates a process handle whose owner has exited.
    let done = Handle::event();
    unsafe {
        SetEvent(done.0);
    }
    game.foreground = Some((pid, done, App::Stable));
    assert_eq!(game.identify(pid), Some(App::Other));
}
