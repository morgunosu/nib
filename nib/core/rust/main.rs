#![windows_subsystem = "windows"]
use nib_core::{
    hid, ipc,
    server::Server,
    windows::{self, Handle, Screen},
};
use std::{
    ptr::null,
    sync::{atomic::Ordering::*, Arc},
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::{Foundation::*, System::Threading::*, UI::HiDpi::*};
mod game;
fn mmcss() {
    unsafe {
        let task = AvSetMmThreadCharacteristicsW(windows_sys::core::w!("Games"), &mut 0);
        if !task.is_null() {
            AvSetMmThreadPriority(task, AVRT_PRIORITY_HIGH);
        }
    }
}
fn output(s: Arc<Server>) {
    mmcss();
    use std::os::windows::io::AsRawHandle;
    let changed = s.output_event.as_raw_handle();
    let timer = Handle(unsafe {
        CreateWaitableTimerExW(
            null(),
            null(),
            CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            TIMER_ALL_ACCESS,
        )
    });
    while !s.quit.load(Acquire) {
        let mut e = s.e.lock().unwrap();
        let now = e.now();
        let Some(due) = e.pipe.deadline() else {
            drop(e);
            unsafe {
                WaitForSingleObject(changed, INFINITE);
            }
            continue;
        };
        if due <= now {
            e.tick(now);
            continue;
        }
        drop(e);
        let delay = (due - now).min(20.);
        let ticks = -((delay * 10000.) as i64).max(1);
        if !timer.0.is_null()
            && unsafe { SetWaitableTimer(timer.0, &ticks, 0, None, null(), 0) } != 0
        {
            unsafe {
                WaitForMultipleObjects(2, [changed, timer.0].as_ptr(), 0, 25);
            }
        } else {
            unsafe {
                WaitForSingleObject(changed, delay.ceil() as u32);
            }
        }
    }
}
fn read_keys(s: Arc<Server>, reader: windows::AuxReader, stop: usize) {
    use std::os::windows::io::AsRawHandle;
    let event = Handle::event();
    let wake = Handle::event();
    let control = Handle::event();
    let mut data = vec![0; reader.id.input as usize];
    while unsafe { WaitForSingleObject(stop as HANDLE, 0) } == WAIT_TIMEOUT {
        let n = unsafe {
            hid::nib_read(
                reader.handle.as_raw_handle(),
                event.0,
                data.as_mut_ptr(),
                data.len() as u32,
                stop as HANDLE,
                wake.0,
                control.0,
            )
        };
        if n <= 0 {
            break;
        }
        if n as usize == data.len() {
            if let Some(bits) = reader.id.kind.buttons(&data) {
                s.e.lock().unwrap().aux_buttons(bits)
            }
        }
    }
    s.e.lock().unwrap().aux_buttons(0);
    if unsafe { WaitForSingleObject(stop as HANDLE, 0) } == WAIT_TIMEOUT {
        s.log("tablet key interface disconnected");
    }
}
fn reader(s: Arc<Server>, wake: usize) {
    mmcss();
    let event = Handle::event();
    let stop = Handle::event();
    let control = Handle::event();
    let wake = wake as HANDLE;
    while !s.quit.load(Acquire) {
        unsafe {
            ResetEvent(wake);
        }
        if s.quit.load(Acquire) {
            break;
        }
        let Some(reader) = windows::detect(true) else {
            unsafe {
                WaitForSingleObject(wake, 1000);
            }
            continue;
        };
        if let Err(err) = s.attach(reader.tablet, reader.id) {
            s.log(&format!("could not read tablet files: {err}"));
            thread::sleep(Duration::from_millis(1000));
            continue;
        }
        s.log(&format!("connected {}", reader.tablet.name));
        if !reader.tablet.extra.is_empty() && reader.aux.is_none() {
            s.log("tablet key interface unavailable · reconnect the device or use detect");
        }
        let key_stop = Handle::event();
        let stop_key = key_stop.0 as usize;
        let keys = reader.aux.map(|a| {
            let host = s.clone();
            thread::spawn(move || read_keys(host, a, stop_key))
        });
        let mut buf = vec![0; reader.len];
        while !s.quit.load(Acquire) {
            let n = unsafe {
                hid::nib_read(
                    reader.handle.0,
                    event.0,
                    buf.as_mut_ptr(),
                    buf.len() as u32,
                    stop.0,
                    wake,
                    control.0,
                )
            };
            let stamp = Instant::now();
            if n <= 0 {
                break;
            }
            let mut e = s.e.lock().unwrap();
            // Reuse the HID completion stamp. No extra clock read in game mode.
            let wait_us = if e.debug {
                stamp.elapsed().as_secs_f64() * 1e6
            } else {
                0.
            };
            let before = e.pipe.deadline();
            e.process_report(&buf[..n as usize], stamp, wait_us);
            let timed = e
                .pipe
                .deadline()
                .is_some_and(|after| before.is_none_or(|due| after < due));
            drop(e);
            if timed {
                s.reschedule()
            }
        }
        if let Some(keys) = keys {
            unsafe {
                SetEvent(key_stop.0);
            }
            let _ = keys.join();
        }
        {
            let mut e = s.e.lock().unwrap();
            e.release();
            e.latest = None;
        }
        if !s.save_noise() {
            s.log("noise save failed")
        }
        {
            let mut e = s.e.lock().unwrap();
            e.device = None;
            e.preview = false;
            e.heat = Default::default();
        }
        s.bus.send("tablet none");
        if !s.quit.load(Acquire) {
            thread::sleep(Duration::from_millis(150))
        }
    }
}
fn main() {
    if std::env::args().any(|s| s == "--version") {
        println!("nib core {} \"5b\"", env!("CARGO_PKG_VERSION"));
        return;
    }
    if std::env::args().any(|s| s == "--probe") {
        let Some(d) = windows::detect(false) else {
            std::process::exit(2)
        };
        println!(
            "{} {:04x}:{:04x} {} bytes {}",
            d.tablet.name,
            d.id.vid,
            d.id.pid,
            d.len,
            d.id.parser.name()
        );
        return;
    }
    let instance =
        unsafe { CreateMutexW(null(), 1, windows_sys::core::w!("Local\\nib-core-instance")) };
    if instance.is_null() || unsafe { GetLastError() } == ERROR_ALREADY_EXISTS {
        return;
    }
    let _instance = Handle(instance);
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        SetPriorityClass(GetCurrentProcess(), HIGH_PRIORITY_CLASS);
        let power = PROCESS_POWER_THROTTLING_STATE {
            Version: 1,
            ControlMask: 5,
            StateMask: 0,
        };
        SetProcessInformation(
            GetCurrentProcess(),
            ProcessPowerThrottling,
            (&raw const power).cast(),
            size_of_val(&power) as u32,
        );
    }
    let s = Arc::new(Server::default());
    s.log(concat!("nib Rust core ", env!("CARGO_PKG_VERSION")));
    let host = s.clone();
    thread::spawn(move || {
        if let Err(e) = ipc::serve(host.clone(), false) {
            host.log(&format!("pipe error {e}"));
            host.quit.store(true, Release)
        }
    });
    let wake = Handle::event();
    let w = wake.0 as usize;
    let host = s.clone();
    let timer = thread::spawn(move || output(host));
    let host = s.clone();
    let worker = thread::spawn(move || reader(host, w));
    let mut game = game::Game::default();
    let mut slow = Instant::now() - Duration::from_secs(10);
    let mut save = Instant::now();
    let mut stats = slow;
    let mut diagnostic = slow;
    let mut game_check = slow;
    while !s.quit.load(Acquire) && !worker.is_finished() && !timer.is_finished() {
        if s.detect.swap(false, AcqRel) {
            unsafe {
                SetEvent(wake.0);
            }
        }
        if game_check.elapsed() >= Duration::from_millis(100) {
            game_check = Instant::now();
            let active = game.playing();
            s.e.lock().unwrap().playing = active;
        }
        if slow.elapsed() >= Duration::from_secs(3) {
            slow = Instant::now();
            let screen = Screen::current();
            let mut e = s.e.lock().unwrap();
            if screen != e.screen {
                e.output.reset_position();
                e.screen = screen.clone();
                drop(e);
                s.bus.send(screen.text());
            } else {
                drop(e);
            }
            let found = game::conflicts();
            let mut old = s.conflicts.lock().unwrap();
            if *old != found {
                s.bus.send(found.clone());
                *old = found
            }
        }
        if save.elapsed() >= Duration::from_secs(60) {
            save = Instant::now();
            s.save_noise();
        }
        let (debug, pen) = {
            let mut e = s.e.lock().unwrap();
            if !e.output.held.is_empty() && e.output.retry {
                e.retry()
            }
            (e.debug, e.latest.take())
        };
        if debug {
            if let Some((r, aux, data, n)) = pen {
                use std::fmt::Write;
                let mut line = String::with_capacity(80 + 2 * n);
                let _ = write!(
                    line,
                    "pen {} {} {} {} {} {} {} {aux:x} ",
                    r.pen as u8, r.x, r.y, r.pressure, r.buttons, r.eraser as u8, r.hover
                );
                for byte in &data[..n] {
                    let _ = write!(line, "{byte:02x}");
                }
                s.bus.send(line)
            }
            if stats.elapsed() >= Duration::from_millis(100) {
                stats = Instant::now();
                s.bus.send(s.stats());
                if diagnostic.elapsed() >= Duration::from_secs(1) {
                    diagnostic = Instant::now();
                    let (playing, errors) = {
                        let e = s.e.lock().unwrap();
                        (e.playing, e.output.errors)
                    };
                    s.bus.send(format!(
                        "heat-status osu! gameplay {}|input errors {}",
                        if playing { "active" } else { "idle" },
                        errors
                    ));
                }
            }
        }
        thread::sleep(Duration::from_millis(if debug { 16 } else { 100 }))
    }
    s.quit.store(true, Release);
    unsafe {
        SetEvent(wake.0);
    }
    s.reschedule();
    let _ = worker.join();
    let _ = timer.join();
    for _ in 0..5 {
        let mut e = s.e.lock().unwrap();
        e.release();
        if e.output.held.is_empty() {
            break;
        }
        drop(e);
        thread::sleep(Duration::from_millis(10))
    }
}
