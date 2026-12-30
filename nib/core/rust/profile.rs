use crate::{devocub::Dc, filters::Config, keys::KEYS, radial_follow::*, Map};
use std::fmt::Write;
const NAMES: [&str; 8] = [
    "quiet",
    "antichatter",
    "smooth",
    "radial",
    "radialfollow",
    "devocub",
    "devocub.predict",
    "resample",
];
const SIZES: [usize; 8] = [2, 2, 1, 2, 5, 6, 4, 2];
const MOUSE: [&str; 5] = ["left", "right", "middle", "x1", "x2"];
#[derive(Clone, PartialEq, Debug)]
pub struct Profile {
    pub tablet: [f64; 5],
    pub display: [f64; 4],
    pub clip: bool,
    pub limit: bool,
    pub lock: bool,
    pub cursor: bool,
    pub threshold: f64,
    pub bindings: [Vec<u16>; 29],
    pub on: [bool; 8],
    pub params: [[f64; 6]; 8],
    pub auto: bool,
    pub immediate: bool,
}
impl Default for Profile {
    fn default() -> Self {
        Self {
            tablet: [0.; 5],
            display: [0.; 4],
            clip: true,
            limit: false,
            lock: true,
            cursor: false,
            threshold: 1.,
            bindings: Default::default(),
            on: [false; 8],
            auto: false,
            immediate: false,
            params: [
                [5., 2., 0., 0., 0., 0.],
                [0.5, 2., 0., 0., 0., 0.],
                [2., 0., 0., 0., 0., 0.],
                [0.3, 0., 0., 0., 0., 0.],
                [1., 0., 0.95, 1., 0., 0.],
                [2., 1000., 3., 1., 0., 1.],
                [1.1, 1., 3., 0.3, 0., 0.],
                [1000., 0.5, 0., 0., 0., 0.],
            ],
        }
    }
}
fn boolean(s: &str) -> Option<bool> {
    match s {
        "on" | "true" | "1" | "yes" => Some(true),
        "off" | "false" | "0" | "no" => Some(false),
        _ => None,
    }
}
fn nums(n: &[f64]) -> String {
    n.iter()
        .map(ToString::to_string)
        .collect::<Vec<_>>()
        .join(" ")
}
fn bind(i: usize) -> String {
    match i {
        0 => "tip".into(),
        1 => "eraser".into(),
        2..=4 => format!("pen{}", i - 1),
        _ => format!("aux{}", i - 4),
    }
}
impl Profile {
    pub fn apply(&mut self, text: &str) -> Vec<String> {
        let mut candidate = self.clone();
        let errors = candidate.parse_lines(text, false);
        if errors.is_empty() {
            *self = candidate;
        }
        errors
    }
    // Salvage individual valid lines for the diagnostic profile importer only.
    pub fn import_lines(&mut self, text: &str) -> Vec<String> {
        self.parse_lines(text, true)
    }
    fn parse_lines(&mut self, text: &str, salvage: bool) -> Vec<String> {
        let mut errors = vec![];
        for line in text.lines() {
            let line = line
                .split('#')
                .next()
                .unwrap_or("")
                .trim()
                .to_ascii_lowercase()
                .replace("devocub.predicton", "devocub.predict on")
                .replace("devocub.predictoff", "devocub.predict off");
            if line.is_empty() {
                continue;
            }
            let before = salvage.then(|| self.clone());
            if self.line(&line).is_none() {
                if let Some(previous) = before {
                    *self = previous
                }
                errors.push(line)
            }
        }
        errors
    }
    fn line(&mut self, line: &str) -> Option<()> {
        let mut it = line.split_whitespace();
        let key = it.next()?;
        let v = it.next()?;
        let n = |s: &str| s.parse::<f64>().ok().filter(|x| x.is_finite());
        match key {
            "tablet.area" | "display.area" => {
                let a = [n(v)?, n(it.next()?)?, n(it.next()?)?, n(it.next()?)?];
                if a[0] <= 0. || a[1] <= 0. {
                    return None;
                }
                if key == "tablet.area" {
                    self.tablet[..4].copy_from_slice(&a);
                    self.tablet[4] = match it.next() {
                        Some(v) => n(v)?.rem_euclid(360.),
                        None => 0.,
                    }
                } else {
                    self.display = a
                }
            }
            "area.lock" => self.lock = boolean(v)?,
            "area.clip" => self.clip = boolean(v)?,
            "area.limit" => self.limit = boolean(v)?,
            "tip.threshold" => self.threshold = n(v)?.clamp(0., 100.),
            "output.method" => {
                self.cursor = match v {
                    "setcursorpos" => true,
                    "sendinput" => false,
                    _ => return None,
                }
            }
            _ if key.starts_with("bind.") => {
                let i = (0..29).find(|&i| bind(i) == &key[5..])?;
                self.bindings[i] = match v {
                    "none" => vec![],
                    "mouse" => {
                        let b = it.next()?;
                        vec![256 + MOUSE.iter().position(|&s| s == b)? as u16]
                    }
                    "key" => it
                        .next()?
                        .split('+')
                        .take(5)
                        .map(|s| {
                            KEYS.iter()
                                .find(|k| k.0.eq_ignore_ascii_case(s))
                                .map(|k| k.1)
                        })
                        .collect::<Option<Vec<_>>>()?,
                    _ => return None,
                };
                if self.bindings[i].len() > 4 {
                    return None;
                }
            }
            _ => {
                let i = NAMES
                    .iter()
                    .position(|&s| key.strip_prefix("filter.") == Some(s))?;
                self.on[i] = boolean(v)?;
                for j in 0..SIZES[i] {
                    {
                        let x = n(it.next()?)?;
                        self.params[i][j] = match (i, j) {
                            (0 | 1, _) if x <= 0. => return None,
                            (0, 0) => x.min(20.),
                            (0, 1) => x.min(6.),
                            (2 | 3, _) if x < 0. => return None,
                            (5, 1) | (7, 0) => x.clamp(50., 2000.),
                            (7, 1) => x.clamp(0., 1.),
                            _ => x,
                        }
                    }
                }
                if i == 0 {
                    self.auto = match it.next() {
                        None => false,
                        Some("auto") => true,
                        _ => return None,
                    }
                }
                if i == 7 {
                    self.immediate = match it.next() {
                        None => false,
                        Some("immediate") => true,
                        _ => return None,
                    }
                }
            }
        }
        it.next().is_none().then_some(())
    }
    pub fn text(&self, name: &str) -> String {
        let mut out = format!(
            "# nib {} \"5b\" profile for {name}\n",
            env!("CARGO_PKG_VERSION")
        );
        let mut add = |k: &str, v: String| {
            let _ = writeln!(out, "{k:<23} {v}");
        };
        let flag = |b| if b { "on" } else { "off" };
        add("tablet.area", nums(&self.tablet));
        add("display.area", nums(&self.display));
        for (k, b) in [
            ("area.clip", self.clip),
            ("area.limit", self.limit),
            ("area.lock", self.lock),
        ] {
            add(k, flag(b).into())
        }
        add(
            "output.method",
            if self.cursor {
                "setcursorpos"
            } else {
                "sendinput"
            }
            .into(),
        );
        add("tip.threshold", self.threshold.to_string());
        for (i, b) in self.bindings.iter().enumerate() {
            let s = match b.first() {
                None => "none".into(),
                Some(&m) if m >= 256 => format!("mouse {}", MOUSE[m as usize - 256]),
                _ => format!(
                    "key {}",
                    b.iter()
                        .filter_map(|v| KEYS.iter().find(|k| k.1 == *v).map(|k| k.0))
                        .collect::<Vec<_>>()
                        .join("+")
                ),
            };
            add(&format!("bind.{}", bind(i)), s);
        }
        for i in 0..8 {
            let suffix = match i {
                0 if self.auto => " auto",
                7 if self.immediate => " immediate",
                _ => "",
            };
            add(
                &format!("filter.{}", NAMES[i]),
                format!(
                    "{} {}{}",
                    flag(self.on[i]),
                    nums(&self.params[i][..SIZES[i]]),
                    suffix
                ),
            )
        }
        out
    }
    pub fn map(&self, [w, h, x, y]: [f64; 4]) -> Map {
        let [tw, th, ix, iy, rot] = self.tablet;
        let [dw, dh, ox, oy] = self.display;
        let (sin, cos) = match rot.rem_euclid(360.) {
            0. => (0., 1.),
            90. => (-1., 0.),
            180. => (0., -1.),
            270. => (1., 0.),
            _ => (-rot.to_radians()).sin_cos(),
        };
        let ratio = |v: f64, d: f64| if d > 0. { v / d } else { 1. };
        Map {
            sx: ratio(w, x),
            sy: ratio(h, y),
            ix,
            iy,
            cos,
            sin,
            kx: ratio(dw, tw),
            ky: ratio(dh, th),
            ox,
            oy,
            left: ox - dw / 2.,
            right: ox + dw / 2.,
            top: oy - dh / 2.,
            bottom: oy + dh / 2.,
            clip: self.clip,
            limit: self.limit,
        }
    }
    pub fn config(&self) -> Config {
        let p = self.params;
        Config {
            quiet: self.on[0] && p[0][0] > 0.,
            auto: self.auto,
            chatter: self.on[1] && p[1][0] > 0.,
            smooth: self.on[2] && p[2][0] > 0.,
            radial: self.on[3] && (p[3][0] > 0. || p[3][1] > 0.),
            k: p[0][0],
            power: p[0][1],
            ac: p[1][0],
            ac_power: p[1][1],
            ms: p[2][0],
            radius: p[3][0],
            recenter: p[3][1],
        }
    }
    pub fn follow(&self) -> Follow {
        let mut f = Follow {
            grid: 1.,
            last: -1e9,
            ..Default::default()
        };
        let p = self.params[4];
        nib_follow_config(&mut f, p[0], p[1], p[2], p[3], p[4]);
        f
    }
    pub fn dc(&self) -> Dc {
        let [latency, hz, strength, mult, ox, oy] = self.params[5].map(|x| x as f32);
        let [gain, sharp, px, py, _, _] = self.params[6].map(|x| x as f32);
        Dc {
            latency: latency.clamp(0., 1000.),
            hz: hz.max(1.),
            strength,
            mult,
            ox,
            oy,
            predict: self.on[6],
            gain,
            sharp,
            px,
            py,
            fresh: true,
            ..Default::default()
        }
    }
}
