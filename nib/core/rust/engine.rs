use crate::{devices::*, parsers::Report, profile::Profile, windows::Screen, *};
use std::{collections::VecDeque, fmt::Write, time::Instant};
#[derive(Clone, Copy, PartialEq, Debug)]
pub struct Projected {
    pub absolute: (i32, i32),
    pub pixel: (i32, i32),
}

#[derive(Default)]
pub struct Output {
    pub held: Vec<u16>,
    last: Option<Projected>,
    buttons: u32,
    eraser: bool,
    pub moves: u64,
    pub errors: u64,
    pub retry: bool,
}
impl Output {
    pub fn send(
        &mut self,
        p: &Profile,
        s: &Screen,
        point: Option<Projected>,
        buttons: u32,
    ) -> bool {
        // Collapse shared bindings. Update the held list only for accepted input;
        // retry a rejected release before accepting a new press.
        if buttons == self.buttons && !self.retry {
            let Some(pos) = point.filter(|a| Some(*a) != self.last) else {
                return false;
            };
            let ok = if p.cursor {
                windows::position(s, pos.pixel.0, pos.pixel.1)
            } else {
                windows::send(&[windows::movement(pos.absolute.0, pos.absolute.1)]) == 1
            };
            if ok {
                self.last = point;
                self.moves += 1
            } else {
                self.last = None;
                self.errors += 1
            }
            return ok;
        }
        let mut batch = [windows_sys::Win32::UI::Input::KeyboardAndMouse::INPUT::default(); 233];
        let mut tags = [0i32; 233];
        let mut n = 0;
        let pos = point.filter(|a| Some(*a) != self.last);
        if let Some(Projected {
            absolute: (x, y), ..
        }) = pos
        {
            batch[n] = windows::movement(x, y);
            n += 1
        }
        if buttons != self.buttons || self.retry {
            let mut want = [false; 261];
            for (i, b) in p.bindings.iter().enumerate() {
                if buttons & (1 << i) != 0 {
                    for &key in b {
                        want[key as usize] = true
                    }
                }
            }
            for &key in self.held.iter().rev() {
                if !want[key as usize] {
                    tags[n] = -(key as i32);
                    batch[n] = windows::action(key, false);
                    n += 1
                }
            }
            for (i, b) in p.bindings.iter().enumerate() {
                if buttons & (1 << i) != 0 {
                    for &key in b {
                        if want[key as usize] && !self.held.contains(&key) {
                            tags[n] = key as i32;
                            batch[n] = windows::action(key, true);
                            n += 1;
                            want[key as usize] = false
                        }
                    }
                }
            }
        }
        self.buttons = buttons;
        self.retry = false;
        if n == 0 {
            return false;
        }
        let done = if let (true, 1, Some(pos)) = (p.cursor, n, pos) {
            windows::position(s, pos.pixel.0, pos.pixel.1) as usize
        } else {
            windows::send(&batch[..n])
        };
        for &tag in &tags[..done] {
            if tag > 0 {
                self.held.push(tag as u16)
            } else if tag < 0 {
                self.held.retain(|&v| v != (-tag) as u16)
            }
        }
        if done < n {
            self.errors += 1;
            self.retry = true;
            self.last = None
        }
        let moved = pos.is_some() && done != 0;
        if moved {
            self.last = pos;
            self.moves += 1
        }
        moved
    }
}
#[derive(Default, Clone)]
pub struct Heat {
    pub w: usize,
    pub h: usize,
    cells: Vec<u64>,
    active: f64,
    trail: VecDeque<(f64, f64, u64)>,
    time: f64,
    sum: (f64, f64, u64),
    previous: bool,
}
impl Heat {
    const TRAIL_LIMIT: usize = 360;
    pub fn new(t: &Tablet) -> Self {
        let w = (t.area[0].ceil() as usize).min(256);
        let h = (t.area[1].ceil() as usize).min(160);
        Self {
            w,
            h,
            cells: vec![0; w * h],
            trail: VecDeque::with_capacity(Self::TRAIL_LIMIT),
            ..Self::default()
        }
    }
    fn record(&mut self, t: &Tablet, x: f64, y: f64, dt: f64) {
        if self.previous && dt < 30. {
            self.active += dt;
            self.time += dt
        }
        self.previous = true;
        let col = ((x / t.area[0] * self.w as f64) as usize).min(self.w - 1);
        let row = ((y / t.area[1] * self.h as f64) as usize).min(self.h - 1);
        self.cells[row * self.w + col] += 1;
        self.sum.0 += x;
        self.sum.1 += y;
        self.sum.2 += 1;
        if self.time >= 10000. {
            let (a, b, n) = self.sum;
            if self.trail.len() == Self::TRAIL_LIMIT {
                self.trail.pop_front();
            }
            self.trail.push_back((a / n as f64, b / n as f64, n));
            self.sum = Default::default();
            self.time = 0.;
        }
    }
    pub fn text(&self, tag: &str) -> String {
        let max = self.cells.iter().max().copied().unwrap_or(0);
        let mut s = format!(
            "heat-begin {} {} {max} {}{tag}\n",
            self.w,
            self.h,
            self.cells.iter().sum::<u64>()
        );
        if self.w > 0 {
            let mut cols = vec![0u64; self.w];
            let mut rows = vec![];
            for row in self.cells.chunks(self.w) {
                rows.push(row.iter().sum::<u64>());
                for (i, &v) in row.iter().enumerate() {
                    cols[i] += v;
                    let index = if v == 0 {
                        0
                    } else {
                        1 + (62. * (v as f64).ln_1p() / (max as f64).ln_1p()) as usize
                    };
                    s.push(
                        b"0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_"
                            [index.min(63)] as char,
                    )
                }
                s.push('\n')
            }
            for (key, data) in [("colsum", cols), ("rowsum", rows)] {
                s += key;
                for v in data {
                    let _ = write!(s, " {v}");
                }
                s.push('\n')
            }
            let _ = writeln!(s, "active-ms {:.0}", self.active);
            for (x, y, n) in &self.trail {
                let _ = writeln!(s, "trail {x:.2} {y:.2} {n}");
            }
        }
        s + "heat-end"
    }
}
pub struct Model {
    hist: noise::History,
    pub period: f64,
    pub bands: [(f64, f64); 17],
    pub current: usize,
    pub radius: f64,
}
impl Default for Model {
    fn default() -> Self {
        Self {
            hist: Default::default(),
            period: 7.5,
            bands: [(0., 0.); 17],
            current: 0,
            radius: 0.,
        }
    }
}
impl Model {
    fn feed(&mut self, r: Report, x: f64, y: f64, dt: f64) {
        let i = if r.pressure > 0 {
            0
        } else {
            1 + r.hover.min(63) as usize / 4
        };
        self.current = i;
        let (s, n) = &mut self.bands[i];
        noise::nib_noise(&mut self.hist, &mut self.period, x, y, dt, s, n);
    }
    fn sigma(&self) -> f64 {
        let i = self.current;
        let (sum, n) = self.bands[i];
        if n >= 400. {
            return (sum / (6. * n)).sqrt();
        }
        (0..17)
            .filter(|&j| self.bands[j].1 >= 400.)
            .min_by_key(|&j| j.abs_diff(i))
            .map(|j| {
                let (s, n) = self.bands[j];
                (s / (6. * n)).sqrt()
            })
            .unwrap_or(0.03)
    }
    pub fn snapshot(&self) -> (usize, f64, [(f64, f64); 17]) {
        (self.current, self.radius, self.bands)
    }
    pub fn text((current, radius, bands): (usize, f64, [(f64, f64); 17])) -> String {
        let mut s = format!("noise {} {:.0}", current, radius * 1000.);
        for (v, n) in bands {
            let _ = write!(
                s,
                " {n:.0} {:.2}",
                if n > 0. {
                    (v / (6. * n)).sqrt() * 1000.
                } else {
                    0.
                }
            );
        }
        s
    }
}
pub struct Pipeline {
    pub p: Profile,
    pub m: Map,
    cfg: filters::Config,
    state: filters::State,
    follow: radial_follow::Follow,
    dc: devocub::Dc,
    pub last: Option<f64>,
    period: f64,
    target: (f64, f64),
    motion: Motion,
    next: f64,
    resume: f64,
    matched: bool,
    sum: f64,
    count: u32,
}
impl Pipeline {
    pub fn new(p: Profile, t: [f64; 4]) -> Self {
        Self {
            m: p.map(t),
            cfg: p.config(),
            follow: p.follow(),
            dc: p.dc(),
            p,
            state: Default::default(),
            last: None,
            period: 0.,
            target: (0., 0.),
            motion: Default::default(),
            next: 0.,
            resume: 0.,
            matched: false,
            sum: 0.,
            count: 0,
        }
    }
    pub fn project(&self, x: f64, y: f64, s: &Screen) -> Option<Projected> {
        let (mut a, mut b) = (0., 0.);
        let (mut i, mut j) = (i32::MIN, i32::MIN);
        if !nib_project(&self.m, x, y, &mut a, &mut b) || !nib_move(a, b, s.w, s.h, &mut i, &mut j)
        {
            return None;
        }
        // A click may still need SendInput's absolute coordinates. Never
        // reconstruct a cursor pixel from those truncated 16-bit coordinates.
        let pixel = if self.p.cursor {
            let axis = |v: f64, edge: f64, size: i32| {
                let v = if self.m.clip {
                    v.min(edge.ceil() - 1.)
                } else {
                    v
                };
                (v.floor() as i32).clamp(0, size - 1)
            };
            (axis(a, self.m.right, s.w), axis(b, self.m.bottom, s.h))
        } else {
            (0, 0)
        };
        Some(Projected {
            absolute: (i, j),
            pixel,
        })
    }
    pub fn interval(&self) -> f64 {
        1000.
            / if self.p.on[5] {
                self.p.params[5][1]
            } else {
                self.p.params[7][0]
            }
            .clamp(50., 2000.)
    }
    pub fn timed(&self) -> bool {
        self.p.on[5] || self.p.on[7]
    }
    pub fn feed(
        &mut self,
        mut x: f64,
        mut y: f64,
        t: f64,
        sigma: f64,
    ) -> (Option<(f64, f64)>, f64) {
        // A profile change constructs a fresh pipeline, so raw input needs no filter history.
        if self.p.on == [false; 8] {
            self.last = Some(t);
            self.target = (x, y);
            return (Some(self.target), 0.);
        }
        let dt = t - self.last.unwrap_or(t);
        let first = self.last.is_none() || dt >= 30.;
        let tick = self.interval();
        if first {
            self.dc = self.p.dc();
            self.follow.last = -1e9;
            self.motion = Motion::default();
            self.period = 0.;
            self.next = t;
            self.count = 0;
            self.sum = 0.;
            self.matched = false
        } else if dt > 0. {
            self.period = if self.period == 0. {
                dt
            } else {
                self.period * 0.9 + dt * 0.1
            };
            if self.p.on[5] {
                self.sum += dt;
                self.count += 1;
                if self.count == 64 {
                    self.matched = (self.sum / (64. * tick) - 1.).abs()
                        <= if self.matched { 0.035 } else { 0.015 };
                    self.sum = 0.;
                    self.count = 0
                }
            }
        }
        let radius =
            filters::nib_filter(&self.cfg, &mut self.state, &mut x, &mut y, dt, sigma, first);
        if self.p.on[4] {
            let (mut a, mut b) = (x as f32, y as f32);
            radial_follow::nib_follow(&mut self.follow, &mut a, &mut b, t);
            x = a as f64;
            y = b as f64
        }
        if !first && self.p.on[7] {
            nib_motion(
                &mut self.motion,
                (x - self.target.0) as f32,
                (y - self.target.1) as f32,
                dt as f32,
                self.period as f32,
            )
        }
        self.target = (x, y);
        self.last = Some(t);
        let point = if self.p.on[5] {
            devocub::nib_dc_input(&mut self.dc, x as f32, y as f32);
            if self.matched {
                self.next = t + tick;
                Some(self.dc_point())
            } else {
                self.tick(t)
            }
        } else if self.p.on[7] && !self.p.immediate {
            self.tick(t)
        } else {
            self.next = t + tick;
            Some(self.target)
        };
        (point, radius)
    }
    fn dc_point(&mut self) -> (f64, f64) {
        let (mut x, mut y) = (0., 0.);
        devocub::nib_dc_tick(&mut self.dc, &mut x, &mut y);
        (x as f64, y as f64)
    }
    pub fn deadline(&self) -> Option<f64> {
        if !self.timed() || self.matched {
            return None;
        }
        let age = self.next - self.last?;
        if age >= 30.
            || (!self.p.on[5]
                && self.p.immediate
                && (self.next < self.resume
                    || self.motion.trust <= 0.
                    || self.p.params[7][1] <= 0.
                    || age > self.period * 0.75))
        {
            return None;
        }
        Some(self.next)
    }
    pub fn tick(&mut self, t: f64) -> Option<(f64, f64)> {
        if t + 1e-6 < self.deadline()? {
            return None;
        }
        let age = t - self.last?;
        let d = self.interval();
        self.next += d;
        if self.next <= t {
            self.next = t + d
        }
        if age >= 30. {
            self.last = None;
            return None;
        }
        if self.p.on[5] {
            return Some(self.dc_point());
        }
        let k = self.p.params[7][1];
        let lead = if self.p.immediate {
            if age > self.period * 0.75 {
                return None;
            }
            let lead = nib_lead(&self.motion, age as f32, self.period as f32, k as f32) as f64;
            // Recheck the 1 mm bound after widening the single-precision lead.
            lead.min(1.0 / (self.motion.vx as f64).hypot(self.motion.vy as f64))
        } else {
            age.min(self.period) + (k - 1.) * self.period
        };
        Some((
            self.target.0 + self.motion.vx as f64 * lead,
            self.target.1 + self.motion.vy as f64 * lead,
        ))
    }
}
// The final flag marks the first sample after a pen lift, even on a short gap.
pub type Sample = (f64, f64, f64, f64, bool);
pub fn trace(samples: Vec<Sample>, p: Profile) -> String {
    let mut block = "trace-begin".to_owned();
    let mut variants = [3., 5., 8., 0., 0.].map(|k| {
        let mut q = Profile::default();
        if k > 0. {
            q.on[0] = true;
            q.auto = true;
            q.params[0][0] = k
        }
        Pipeline::new(q, [1.; 4])
    });
    variants[3].p.on[4] = true;
    // The prediction trace needs velocity even when live resampling is off.
    variants[4].p.on[7] = true;
    variants[4].p.immediate = true;
    let mut live = Pipeline::new(p, [1.; 4]);
    let mut current = (0., 0.);
    for (t, x, y, sigma, new_stroke) in samples {
        if new_stroke {
            live.last = None;
            for variant in &mut variants {
                variant.last = None;
            }
        }
        let _ = write!(block, "\n{t:.3} {x:.5} {y:.5}");
        for (i, v) in variants.iter_mut().enumerate() {
            let (mut a, mut b) = v.feed(x, y, t, sigma).0.unwrap();
            if i == 4 {
                let lead = nib_lead(&v.motion, 0.5, v.period as f32, 0.7);
                a += (v.motion.vx * lead) as f64;
                b += (v.motion.vy * lead) as f64
            }
            let _ = write!(block, " {a:.5} {b:.5}");
        }
        while let Some(at) = live.deadline().filter(|a| *a < t - 1e-6) {
            if let Some(pt) = live.tick(at) {
                current = pt
            }
        }
        if let Some(pt) = live.feed(x, y, t, sigma).0 {
            current = pt
        }
        let _ = write!(
            block,
            " {:.5} {:.5} {}",
            current.0,
            current.1,
            u8::from(new_stroke)
        );
    }
    block + "\ntrace-end"
}

// Keep the absolute stamp exact for matching delayed timer sends. Only the
// short diagnostic durations use f32 (sub-ns spacing at 1 ms).
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Timing {
    pub ms: f64,
    pub reader_us: f32,
    pub sent_us: Option<f32>,
    pub wait_us: f32,
}
pub struct Engine {
    pub device: Option<(&'static Tablet, &'static Id)>,
    pub screen: Screen,
    pub base: Profile,
    pub preview: bool,
    pub saved: bool,
    pub stored: Profile,
    pub pipe: Pipeline,
    pub heat: Heat,
    pub model: Model,
    pub dirty: bool,
    pub playing: bool,
    pub output: Output,
    decoder: parsers::State,
    pub debug: bool,
    pub capture: Option<(Profile, Vec<Sample>)>,
    pub latest: Option<(Report, u32, [u8; 64], usize)>,
    pub total: u64,
    pub timings: VecDeque<Timing>,
    pub ticks: u64,
    pub rates: VecDeque<(f64, u64, u64)>,
    pub started: Instant,
    // Tests can advance the HID timeline independently from the CPU stopwatch.
    #[cfg(test)]
    pub simulated_ms: Option<f64>,
    #[cfg(test)]
    pub service_us: Option<f64>,
}
impl Engine {
    pub fn new() -> Self {
        Self {
            device: None,
            screen: Screen::current(),
            base: Default::default(),
            preview: false,
            saved: false,
            stored: Profile::default(),
            pipe: Pipeline::new(Profile::default(), [1.; 4]),
            heat: Default::default(),
            model: Default::default(),
            dirty: false,
            playing: false,
            output: Output {
                // 29 bindings, at most four keys each. Reserve before input starts.
                held: Vec::with_capacity(29 * 4),
                ..Default::default()
            },
            decoder: Default::default(),
            debug: false,
            capture: None,
            latest: None,
            total: 0,
            timings: VecDeque::new(),
            ticks: 0,
            rates: VecDeque::with_capacity(16),
            started: Instant::now(),
            #[cfg(test)]
            simulated_ms: None,
            #[cfg(test)]
            service_us: None,
        }
    }
    #[cfg(test)]
    pub fn audit_target(&self) -> f64 {
        self.pipe.target.0
    }

    pub fn set_debug(&mut self, on: bool) {
        if self.debug == on {
            return;
        }
        self.debug = on;
        self.latest = None;
        self.rates.clear();
        self.timings = if on {
            VecDeque::with_capacity(4096)
        } else {
            VecDeque::new()
        };
    }
    pub fn now(&self) -> f64 {
        #[cfg(test)]
        if let Some(ms) = self.simulated_ms {
            return ms;
        }
        self.started.elapsed().as_secs_f64() * 1000.
    }
    pub fn release(&mut self) {
        self.output.send(&self.pipe.p, &self.screen, None, 0);
        self.output.last = None;
        self.pipe.last = None;
        self.heat.previous = false
    }
    pub fn apply(&mut self, p: Profile, preview: bool) {
        if p.bindings != self.pipe.p.bindings {
            self.release()
        }
        self.output.last = None;
        self.preview = preview;
        if !preview {
            self.base = p.clone()
        }
        self.pipe = Pipeline::new(p, self.device.map_or([1.; 4], |v| v.0.area));
    }
    pub fn connect(&mut self, t: &'static Tablet, id: &'static Id) {
        self.device = Some((t, id));
        self.rates.clear();
        self.total = 0;
        self.ticks = 0;
        self.output.moves = 0;
        self.decoder = Default::default();
        self.latest = None;
        self.capture = None;
        self.timings.clear();
        self.heat = Heat::new(t);
        self.model = Default::default();
        self.dirty = false;
    }
    pub fn aux_buttons(&mut self, bits: u32) {
        let buttons = (self.output.buttons & 31) | ((bits & 0xffffff) << 5);
        self.output.send(&self.pipe.p, &self.screen, None, buttons);
        if let Some((_, keys, _, _)) = self.latest.as_mut() {
            *keys = bits
        } else if self.debug {
            self.latest = Some((
                Report {
                    aux: true,
                    ..Default::default()
                },
                bits,
                [0; 64],
                0,
            ));
        }
    }
    #[cfg(test)]
    pub fn process(&mut self, data: &[u8], start: Instant) {
        self.process_report(data, start, 0.);
    }
    pub fn process_report(&mut self, data: &[u8], start: Instant, wait_us: f64) {
        let Some((tablet, id)) = self.device else {
            return;
        };
        #[cfg(test)]
        let wall_start = if self.simulated_ms.is_some() {
            Instant::now()
        } else {
            start
        };
        #[cfg(not(test))]
        let wall_start = start;
        let t = start.duration_since(self.started).as_secs_f64() * 1000.;
        #[cfg(test)]
        if let Some(now) = &mut self.simulated_ms {
            *now = now.max(t) + self.service_us.unwrap_or(0.) / 1000.;
        }
        let r = self.decoder.parse(id.parser, data);
        if !r.pen && !r.aux && !r.oor {
            return;
        }
        let mut buttons = self.output.buttons;
        let mut point = None;
        if r.oor {
            buttons &= !31;
            self.pipe.last = None;
            self.output.last = None;
            self.heat.previous = false
        }
        if r.aux {
            buttons = (buttons & 31) | ((r.auxBits & 0xffffff) << 5)
        }
        if r.pen {
            self.total += 1;
            let dt = t - self.pipe.last.unwrap_or(t);
            if dt >= 30. {
                self.output.last = None
            }
            let x = r.x as f64 * self.pipe.m.sx;
            let y = r.y as f64 * self.pipe.m.sy;
            if self.playing {
                self.heat.record(tablet, x, y, dt)
            } else {
                self.heat.previous = false
            }
            self.model.feed(r, x, y, dt);
            // Keep learning even when neither quiet nor the trace consumes sigma.
            let sigma = if self.pipe.cfg.quiet || self.capture.is_some() {
                self.model.sigma()
            } else {
                0.
            };
            self.dirty = true;
            if let Some((_, samples)) = &mut self.capture {
                if samples.len() < 8192 {
                    let origin = samples.first().map_or(t, |s| s.0);
                    if t - origin <= 4000. {
                        samples.push((t, x, y, sigma, self.pipe.last.is_none()))
                    }
                }
            }
            let tip = r.pressure as f64 > self.pipe.p.threshold / 100. * tablet.pressure as f64;
            if buttons & 3 == 0 && tip {
                self.output.eraser = r.eraser
            }
            buttons = (buttons & !31)
                | ((r.buttons & 7) << 2)
                | if tip {
                    1 << (self.output.eraser as u32)
                } else {
                    0
                };
            let (pt, radius) = self.pipe.feed(x, y, t, sigma);
            self.model.radius = radius;
            if self.pipe.timed() && pt.is_some() && (self.pipe.p.on[5] || !self.pipe.p.immediate) {
                self.ticks += 1;
            }
            let xy = if buttons != self.output.buttons {
                Some(self.pipe.target)
            } else {
                pt
            };
            point = xy.and_then(|(x, y)| self.pipe.project(x, y, &self.screen));
        }
        let moved = self.output.send(&self.pipe.p, &self.screen, point, buttons);
        // Immediate resampling uses the elapsed time even with diagnostics off.
        if r.pen && (self.debug || (self.pipe.p.immediate && self.pipe.period > 0.)) {
            let us = wall_start.elapsed().as_secs_f64() * 1e6;
            #[cfg(test)]
            let us = if let Some(now) = &mut self.simulated_ms {
                if self.service_us.is_none() {
                    *now += us / 1000.;
                }
                (*now - t) * 1000.
            } else {
                us
            };
            // Reserve the reader when Windows consumes half a report interval.
            if self.pipe.p.immediate && self.pipe.period > 0. && us >= self.pipe.period * 500. {
                self.pipe.resume = t + us / 1000. + 125.;
            }
            if self.debug {
                if self.timings.len() == 4096 {
                    self.timings.pop_front();
                }
                self.timings.push_back(Timing {
                    ms: t,
                    reader_us: us as f32,
                    sent_us: moved.then_some(us as f32),
                    wait_us: wait_us as f32,
                });
            }
        }
        if self.debug {
            let n = data.len().min(64);
            let mut raw = [0; 64];
            raw[..n].copy_from_slice(&data[..n]);
            self.latest = Some((r, buttons >> 5, raw, n))
        }
    }
    pub fn tick(&mut self, t: f64) {
        #[cfg(test)]
        if let Some(now) = &mut self.simulated_ms {
            *now = now.max(t);
        }
        #[cfg(test)]
        let tick_start = Instant::now();
        if let Some((x, y)) = self.pipe.tick(t) {
            self.ticks += 1;
            let point = self.pipe.project(x, y, &self.screen);
            let sent = self
                .output
                .send(&self.pipe.p, &self.screen, point, self.output.buttons);
            if !self.debug && !self.pipe.p.immediate {
                return;
            }
            #[cfg(test)]
            if let Some(now) = &mut self.simulated_ms {
                *now += self
                    .service_us
                    .unwrap_or_else(|| tick_start.elapsed().as_secs_f64() * 1e6)
                    / 1000.;
            }
            let now = self.now();
            if let Some(last) = self.pipe.last {
                if let Some(row) = self.timings.back_mut() {
                    if row.ms == last && row.sent_us.is_none() && sent {
                        row.sent_us = Some(((now - last) * 1000.) as f32)
                    }
                }
                if self.pipe.p.immediate && now - last >= self.pipe.period {
                    self.pipe.resume = now + 125.
                }
            }
        }
    }
}

#[test]
fn heat_trail_reuses_storage_across_wrap() {
    let t = TABLETS.iter().find(|t| t.name == "Wacom CTL-472").unwrap();
    let mut heat = Heat::new(t);
    let capacity = heat.trail.capacity();
    for i in 0..720 {
        heat.time = 10000.;
        heat.record(t, i as f64 / 10., 5., 1.);
    }
    assert_eq!(heat.trail.capacity(), capacity);
    assert_eq!(heat.trail.len(), 360);
    assert_eq!(heat.trail.front().unwrap().0, 36.);
}

impl Output {
    pub fn reset_position(&mut self) {
        self.last = None
    }
}
impl Engine {
    pub fn retry(&mut self) {
        self.output
            .send(&self.pipe.p, &self.screen, None, self.output.buttons);
    }
}
