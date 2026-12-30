use crate::{devices::*, engine::*, ipc::*, profile::Profile};
use std::{
    collections::VecDeque,
    fmt::Write,
    fs,
    path::PathBuf,
    sync::{
        atomic::{AtomicBool, Ordering::*},
        Mutex,
    },
};
fn path(t: &Tablet, ext: &str) -> PathBuf {
    let mut d = PathBuf::from(std::env::var_os("APPDATA").expect("APPDATA"));
    d.push("nib/tablets");
    d.push(format!("{}.{}", t.name, ext));
    d
}
fn store(t: &Tablet, ext: &str, text: String) -> std::io::Result<()> {
    use std::io::Write;
    let p = path(t, ext);
    fs::create_dir_all(p.parent().unwrap())?;
    let tmp = p.with_extension(format!("{ext}.{}.tmp", std::process::id()));
    let mut f = fs::File::create(&tmp)?;
    f.write_all(text.as_bytes())?;
    f.sync_all()?;
    drop(f);
    fs::rename(tmp, p)
}
// Once a percentile is selected, only its upper partition can contain
// the next one. Keep the pivot in case two ranks coincide on short samples.
fn quantiles<const N: usize>(values: &mut [f64], ranks: [f64; N]) -> [f64; N] {
    if values.is_empty() {
        return [0.; N];
    }
    let mut start = 0;
    ranks.map(|p| {
        let i = ((values.len() - 1) as f64 * p) as usize;
        let value = *values[start..]
            .select_nth_unstable_by(i - start, f64::total_cmp)
            .1;
        start = i;
        value
    })
}

// Reader timestamps are ordered. Copy at most two contiguous runs while holding
// the engine lock, even when the ring wraps during a second of input.
fn copy_recent(ring: &VecDeque<Timing>, now: f64, data: &mut Vec<Timing>) {
    let start = ring.partition_point(|v| now - v.ms > 1000.);
    let end = if ring.back().is_some_and(|v| v.ms > now) {
        ring.partition_point(|v| v.ms <= now)
    } else {
        ring.len()
    };
    let (a, b) = ring.as_slices();
    data.extend_from_slice(&a[start.min(a.len())..end.min(a.len())]);
    data.extend_from_slice(&b[start.saturating_sub(a.len())..end.saturating_sub(a.len())]);
}

#[derive(Default)]
struct StatsBuffers {
    samples: Vec<Timing>,
    intervals: Vec<f64>,
    sent: Vec<f64>,
}
pub struct Server {
    buffers: Mutex<StatsBuffers>,
    pub output_event: std::os::windows::io::OwnedHandle,
    pub bus: Bus,
    pub e: Mutex<Engine>,
    pub quit: AtomicBool,
    pub detect: AtomicBool,
    pub conflicts: Mutex<String>,
    pub logs: Mutex<VecDeque<String>>,
    files: Mutex<()>,
}
impl Default for Server {
    fn default() -> Self {
        Self {
            buffers: Default::default(),
            output_event: {
                use std::os::windows::io::FromRawHandle;
                let h = unsafe {
                    windows_sys::Win32::System::Threading::CreateEventW(
                        std::ptr::null(),
                        0,
                        0,
                        std::ptr::null(),
                    )
                };
                assert!(!h.is_null());
                unsafe { std::os::windows::io::OwnedHandle::from_raw_handle(h) }
            },
            bus: Bus::default(),
            e: Mutex::new(Engine::new()),
            quit: false.into(),
            detect: false.into(),
            conflicts: Mutex::new("conflict-none".into()),
            logs: Default::default(),
            files: Mutex::new(()),
        }
    }
}
struct ProfileSnapshot {
    status: &'static str,
    base: Profile,
}
impl ProfileSnapshot {
    fn capture(e: &Engine) -> Self {
        Self {
            status: match (e.saved, e.base != e.stored) {
                (true, true) => "modified",
                (false, true) => "modified-default",
                (true, false) => "saved",
                _ => "default",
            },
            base: e.base.clone(),
        }
    }
    fn text(&self, t: &Tablet) -> String {
        format!(
            "profile-begin {}\n{}profile-end",
            self.status,
            self.base.text(t.name)
        )
    }
}
fn defaults(t: &Tablet, w: f64, h: f64) -> Profile {
    let [tw, th, _, _] = t.area;
    let width = tw.min(th * w / h);
    let mut p = Profile {
        tablet: [width, width * h / w, tw / 2., th / 2., 0.],
        display: [w, h, w / 2., h / 2.],
        ..Default::default()
    };
    p.apply("bind.tip mouse left\nbind.eraser mouse left\nbind.pen1 mouse right\nbind.pen2 mouse middle");
    p
}
fn load(t: &Tablet, w: f64, h: f64) -> std::io::Result<(Profile, bool)> {
    let mut p = defaults(t, w, h);
    match fs::read_to_string(path(t, "conf")) {
        Ok(s) => {
            if !p.apply(&s).is_empty() {
                return Err(std::io::Error::new(
                    std::io::ErrorKind::InvalidData,
                    "invalid profile, original retained",
                ));
            }
            Ok((p, true))
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok((p, false)),
        Err(e) => Err(e),
    }
}
impl Server {
    pub fn log(&self, msg: &str) {
        use std::io::Write;
        let mut logs = self.logs.lock().unwrap();
        if logs.len() >= 300 {
            logs.pop_front();
        }
        let line = format!("log {msg}");
        logs.push_back(line.clone());
        self.bus.send(line);
        if let Some(d) = std::env::var_os("LOCALAPPDATA") {
            let d = PathBuf::from(d).join("nib");
            let _ = fs::create_dir_all(&d);
            if let Ok(mut f) = fs::OpenOptions::new()
                .append(true)
                .create(true)
                .open(d.join("core.log"))
            {
                let _ = writeln!(f, "{msg}");
            }
        }
    }
    pub fn attach(&self, t: &'static Tablet, id: &'static Id) -> std::io::Result<()> {
        let _files = self.files.lock().unwrap();
        let (w, h) = {
            let e = self.e.lock().unwrap();
            (e.screen.w, e.screen.h)
        };
        let (p, saved) = match load(t, w as f64, h as f64) {
            Err(err) if err.kind() == std::io::ErrorKind::InvalidData => {
                // Keep the invalid original and a separate recovery copy. Never
                // overwrite an earlier recovery file on subsequent reconnects.
                use std::io::Write;
                let recovery = path(t, "conf.invalid");
                match fs::OpenOptions::new()
                    .write(true)
                    .create_new(true)
                    .open(recovery)
                {
                    Ok(mut file) => {
                        file.write_all(&fs::read(path(t, "conf"))?)?;
                        file.sync_all()?;
                    }
                    Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {}
                    Err(e) => return Err(e),
                }
                self.log("invalid profile · using defaults, check .conf.invalid before saving");
                (defaults(t, w as f64, h as f64), false)
            }
            result => result?,
        };
        let mut m = Model::default();
        match fs::read_to_string(path(t, "noise")) {
            Ok(text) => {
                for line in text.lines() {
                    let mut a = line.split_whitespace();
                    if let (Some(i), Some(s), Some(n)) = (
                        a.next().and_then(|s| s.parse::<usize>().ok()),
                        a.next().and_then(|s| s.parse::<f64>().ok()),
                        a.next().and_then(|s| s.parse::<f64>().ok()),
                    ) {
                        if i < 17 && s.is_finite() && n.is_finite() && s >= 0. && n >= 0. {
                            m.bands[i] = (s, n)
                        }
                    }
                }
            }
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => {}
            Err(err) => return Err(err),
        }
        let mut e = self.e.lock().unwrap();
        e.connect(t, id);
        e.model = m;
        e.apply(p, false);
        self.reschedule();
        e.stored = e.base.clone();
        e.saved = saved;
        drop(e);
        self.bus.send(self.state());
        Ok(())
    }
    pub fn save_noise(&self) -> bool {
        let _files = self.files.lock().unwrap();
        let mut e = self.e.lock().unwrap();
        let Some((t, _)) = e.device else { return false };
        if !e.dirty {
            return true;
        }
        let bands = e.model.bands;
        e.dirty = false;
        drop(e);
        let mut s = String::from(
            "# nib core sensor noise model: band sum-of-squared-second-differences samples\n",
        );
        for (i, (v, n)) in bands.into_iter().enumerate() {
            let _ = writeln!(s, "{i} {v} {n}");
        }
        if store(t, "noise", s).is_err() {
            self.e.lock().unwrap().dirty = true;
            return false;
        }
        true
    }
    pub fn reschedule(&self) {
        use std::os::windows::io::AsRawHandle;
        unsafe {
            windows_sys::Win32::System::Threading::SetEvent(self.output_event.as_raw_handle());
        }
    }
    pub fn stats(&self) -> String {
        let mut buffers = self.buffers.lock().unwrap();
        let StatsBuffers {
            samples: data,
            intervals: d,
            sent,
        } = &mut *buffers;
        data.clear();
        data.reserve(4096);
        let mut e = self.e.lock().unwrap();
        let now = e.now();
        let total = e.total;
        copy_recent(&e.timings, now, data);
        let snapshot = e.model.snapshot();
        let ticks = e.ticks;
        let moves = e.output.moves;
        while e.rates.front().is_some_and(|r| now - r.0 > 1100.) {
            e.rates.pop_front();
        }
        let (base, bt, bm) = e.rates.front().copied().unwrap_or((now, ticks, moves));
        let elapsed = (now - base).max(1.);
        let ticks_per_second = (ticks - bt) as f64 * 1000. / elapsed;
        let moves_per_second = (moves - bm) as f64 * 1000. / elapsed;
        e.rates.push_back((now, ticks, moves));
        drop(e);
        let noise = Model::text(snapshot);
        d.clear();
        sent.clear();
        d.extend(data.windows(2).map(|a| a[1].ms - a[0].ms));
        let mut cost_sum = 0.;
        let mut cost_max = f64::NEG_INFINITY;
        for row in data.iter() {
            let cost = f64::from(row.reader_us);
            cost_sum += cost;
            cost_max = cost_max.max(cost);
        }
        let cost_mean = cost_sum / data.len().max(1) as f64;
        if data.is_empty() {
            cost_max = 0.;
        }
        sent.extend(data.iter().filter_map(|x| x.sent_us.map(f64::from)));
        let min = d.iter().copied().reduce(f64::min).unwrap_or(0.);
        let max = d.iter().copied().reduce(f64::max).unwrap_or(0.);
        let mean = |v: &[f64]| v.iter().sum::<f64>() / v.len().max(1) as f64;
        let avg = mean(d);
        let jitter =
            (d.iter().map(|x| (x - avg).powi(2)).sum::<f64>() / d.len().max(1) as f64).sqrt();
        let [p99] = quantiles(d, [0.99]);
        let [send50, send95, send99, send999] = quantiles(sent, [0.5, 0.95, 0.99, 0.999]);
        // Reuse the interval scratch space after unlocking the reader.
        d.clear();
        d.extend(data.iter().map(|row| f64::from(row.wait_us)));
        let [w95, w99, w999, wmax] = quantiles(d, [0.95, 0.99, 0.999, 1.0]);
        let hz = |x: f64| if x > 0. { 1000. / x } else { 0. };
        format!("stats {:.2} {avg:.3} {:.3} {:.3} {:.3} {jitter:.3} {:.1} {total} {:.2} {:.2} {:.1} {:.2} {:.2} {:.2} {} {} {:.1} {w95:.2} {w99:.2} {w999:.2} {wmax:.2} {send999:.2}\n{noise}",hz(avg),min,max,p99,hz(min),cost_mean,cost_max,ticks_per_second,send50,send95,send99,sent.len(),data.len(),moves_per_second)
    }
}
impl Host for Server {
    fn bus(&self) -> &Bus {
        &self.bus
    }
    fn state(&self) -> String {
        // Keep tablet, profile and screen consistent. Formatting the profile and
        // acquiring the conflicts lock must never stall the HID reader.
        let (screen, device) = {
            let e = self.e.lock().unwrap();
            (
                e.screen.clone(),
                e.device
                    .map(|(t, id)| (t, id, ProfileSnapshot::capture(&e))),
            )
        };
        let mut s = format!(
            "hello nib-core {} 5b\n{}\n",
            env!("CARGO_PKG_VERSION"),
            screen.text()
        );
        if let Some((t, id, profile)) = device {
            let [w, h, x, y] = t.area;
            let _ = writeln!(
                s,
                "tablet {:04x} {:04x} {w} {h} {x} {y} {} {} {} {} {}",
                id.vid, id.pid, t.pressure, t.buttons, t.aux, t.verified as u8, t.name
            );
            s += &profile.text(t)
        } else {
            s += "tablet none"
        }
        s + "\n" + &self.conflicts.lock().unwrap()
    }
    fn disconnected(&self) {
        let mut e = self.e.lock().unwrap();
        e.set_debug(false);
        e.capture = None;
        if e.preview {
            let p = e.base.clone();
            e.apply(p, false);
            self.reschedule();
        }
        drop(e);
        *self.buffers.lock().unwrap() = StatsBuffers::default();
    }
    fn command(&self, line: &str) -> String {
        let mut fields = line.split_whitespace();
        let Some(cmd) = fields.next() else {
            return String::new();
        };
        let arg = line
            .lines()
            .next()
            .unwrap_or("")
            .split_whitespace()
            .nth(1)
            .unwrap_or("");
        let tag = if !arg.is_empty() && arg.len() <= 20 && arg.bytes().all(|b| b.is_ascii_digit()) {
            format!(" {arg}")
        } else {
            String::new()
        };
        match cmd {
            "hello" => return self.state(),
            "quit" => {
                self.quit.store(true, Release);
                return "ok quit".into();
            }
            "log" => {
                return self
                    .logs
                    .lock()
                    .unwrap()
                    .iter()
                    .cloned()
                    .collect::<Vec<_>>()
                    .join("\n")
            }
            "detect" => {
                self.detect.store(true, Release);
                return "ok detect".into();
            }
            "heat" => {
                let h = self.e.lock().unwrap().heat.clone();
                return h.text(&tag);
            }
            "trace-read" => {
                let capture = self.e.lock().unwrap().capture.take();
                return capture.map_or_else(
                    || "trace-begin\ntrace-end".into(),
                    |(p, mut samples)| {
                        let t = samples.first().map_or(0., |s| s.0);
                        for s in &mut samples {
                            s.0 -= t
                        }
                        trace(samples, p)
                    },
                );
            }
            "save" | "reload" | "noise-reset" => {
                let _files = self.files.lock().unwrap();
                let mut e = self.e.lock().unwrap();
                let Some((t, _)) = e.device else {
                    return format!("err {cmd} no tablet");
                };
                if cmd == "noise-reset" {
                    e.model = Default::default();
                    e.dirty = true;
                    return "ok noise-reset".into();
                }
                if cmd == "save" {
                    let saved = e.base.clone();
                    drop(e);
                    let text = saved.text(t.name);
                    if store(t, "conf", text).is_err() {
                        return "err save could not write the profile".into();
                    }
                    let mut e = self.e.lock().unwrap();
                    e.stored = saved;
                    e.saved = true;
                    return "ok save".to_owned() + &tag;
                }
                let (w, h) = (e.screen.w, e.screen.h);
                drop(e);
                let Ok((p, saved)) = load(t, w as f64, h as f64) else {
                    return "err reload cannot read profile".into();
                };
                let mut e = self.e.lock().unwrap();
                e.apply(p, false);
                self.reschedule();
                e.stored = e.base.clone();
                e.saved = saved;
                let profile = ProfileSnapshot::capture(&e);
                drop(e);
                return profile.text(t) + "\nok reload";
            }
            _ => {}
        }
        // A save block is one transaction. Persist the validated candidate before
        // replacing the live settings. Never hold the input lock during disk IO.
        if matches!(cmd, "profile-begin" | "preview-begin" | "save-begin") {
            let _files = self.files.lock().unwrap();
            let (tablet, mut p) = {
                let e = self.e.lock().unwrap();
                let Some((t, _)) = e.device else {
                    return "err profile no tablet".into();
                };
                (t, e.base.clone())
            };
            let Some(body) = line
                .split_once('\n')
                .and_then(|(_, body)| body.strip_suffix("profile-end"))
            else {
                return "err profile incomplete".into();
            };
            let bad = p.apply(body);
            if !bad.is_empty() {
                return format!("err profile invalid lines: {}", bad.len());
            }
            let save = cmd == "save-begin";
            if save && (tag.is_empty() || store(tablet, "conf", p.text(tablet.name)).is_err()) {
                return "err save could not write the profile".into();
            }
            let mut e = self.e.lock().unwrap();
            if !e.device.is_some_and(|(t, _)| std::ptr::eq(t, tablet)) {
                return "err profile tablet changed".into();
            }
            if save {
                e.saved = true;
                e.stored = p.clone();
            }
            e.apply(p, cmd == "preview-begin");
            self.reschedule();
            return if save {
                format!("ok save{tag}")
            } else {
                format!("ok profile{tag}")
            };
        }
        let mut e = self.e.lock().unwrap();
        match cmd {
            "preview-end" => {
                let p = e.base.clone();
                e.apply(p, false);
                self.reschedule();
                "ok preview-end".into()
            }
            "debug" => {
                let on = arg == "on";
                e.set_debug(on);
                drop(e);
                if !on {
                    *self.buffers.lock().unwrap() = StatsBuffers::default();
                }
                format!("ok debug {}", if on { "on" } else { "off" })
            }
            "trace-start" => {
                e.capture = Some((e.base.clone(), Vec::with_capacity(8192)));
                String::new()
            }
            "heat-reset" => {
                e.heat = e.device.map_or_else(Heat::default, |(t, _)| Heat::new(t));
                "ok heat-reset".into()
            }
            _ => format!("err {cmd} unknown command"),
        }
    }
}

#[test]
fn recent_timings_include_cutoff_across_wrap() {
    let mut ring = VecDeque::with_capacity(16);
    for i in 0..40 {
        if ring.len() == 16 {
            ring.pop_front();
        }
        ring.push_back(Timing {
            ms: i as f64,
            reader_us: 1.,
            sent_us: None,
            wait_us: 0.,
        });
    }
    assert!(!ring.as_slices().1.is_empty());
    for cutoff in 20..=41 {
        let mut data = vec![];
        copy_recent(&ring, 1000. + cutoff as f64, &mut data);
        assert_eq!(
            data,
            ring.iter()
                .copied()
                .filter(|r| r.ms >= cutoff as f64)
                .collect::<Vec<_>>()
        );
    }
}

#[test]
fn diagnostics_match_sorted_samples() {
    for n in [0, 1, 2, 17, 1000, 4096] {
        let mut actual: Vec<_> = (0..n).map(|i| ((i * 71) % 109) as f64).collect();
        let mut sorted = actual.clone();
        sorted.sort_by(f64::total_cmp);
        let ranks = [0.5, 0.95, 0.99];
        for (p, result) in ranks.into_iter().zip(quantiles(&mut actual, ranks)) {
            let index = (sorted.len().saturating_sub(1) as f64 * p) as usize;
            assert_eq!(result, sorted.get(index).copied().unwrap_or(0.));
        }
    }
}
