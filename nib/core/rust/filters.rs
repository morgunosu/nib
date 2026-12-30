// SPDX-License-Identifier: GPL-3.0-only
#[derive(Clone, Copy, Default)]
pub struct Point {
    pub x: f64,
    pub y: f64,
}
impl Point {
    fn towards(&mut self, p: Point, a: f64) {
        self.x += (p.x - self.x) * a;
        self.y += (p.y - self.y) * a
    }
    fn distance2(self, p: Point) -> f64 {
        let x = p.x - self.x;
        let y = p.y - self.y;
        x * x + y * y
    }
    fn damp(&mut self, p: Point, r: f64, power: f64) {
        let d = self.distance2(p);
        let a = if d >= r * r {
            1.
        } else if power == 2. {
            d / (r * r)
        } else {
            (d.sqrt() / r).powf(power)
        };
        self.towards(p, a.max(0.02))
    }
}
#[derive(Default, Clone, Copy)]
pub struct Config {
    pub quiet: bool,
    pub auto: bool,
    pub chatter: bool,
    pub smooth: bool,
    pub radial: bool,
    pub k: f64,
    pub power: f64,
    pub ac: f64,
    pub ac_power: f64,
    pub ms: f64,
    pub radius: f64,
    pub recenter: f64,
}
#[derive(Default, Clone, Copy)]
pub struct State {
    pub reference: Point,
    pub drift: Point,
    pub q: Point,
    pub a: Point,
    pub s: Point,
    pub r: Point,
}
impl State {
    // Compare the pen to a slow reference, independent of filter output.
    fn radius(&mut self, c: &Config, p: Point, dt: f64, sigma: f64) -> f64 {
        let radius = (c.k * sigma).clamp(0.005, 1.);
        if !c.auto {
            return radius;
        }
        if dt >= 30. {
            self.reference = p;
            self.drift = Point::default();
            return 0.;
        }
        let span = 8. + dt;
        let dx = p.x - self.reference.x;
        let dy = p.y - self.reference.y;
        self.reference.towards(p, dt / span);
        let v = Point {
            x: dx / span,
            y: dy / span,
        };
        let change = (v.x - self.drift.x).hypot(v.y - self.drift.y) * span;
        self.drift.towards(v, dt / (12. + dt));
        let travel = dx.hypot(dy) - 2.75 * sigma + 0.8 * (change - 3.5 * sigma).max(0.);
        let u = (travel / (0.018 * span)).clamp(0., 1.);
        radius * (1. - u) * (1. - u) * (1. + 2. * u)
    }
}
pub fn nib_filter(
    c: &Config,
    s: &mut State,
    x: &mut f64,
    y: &mut f64,
    dt: f64,
    sigma: f64,
    first: bool,
) -> f64 {
    let mut p = Point { x: *x, y: *y };
    if first {
        *s = State {
            reference: p,
            drift: Point::default(),
            q: p,
            a: p,
            s: p,
            r: p,
        };
        return 0.;
    }
    let dt = dt.clamp(0., 100.);
    let mut radius = 0.;
    if c.quiet {
        radius = s.radius(c, p, dt, sigma);
        if radius > 0. {
            s.q.damp(p, radius, c.power)
        } else {
            s.q = p
        }
        p = s.q;
    }
    if c.chatter {
        s.a.damp(p, c.ac, c.ac_power);
        p = s.a
    }
    if c.smooth {
        s.s.towards(p, 1. - (-dt / c.ms).exp());
        p = s.s
    }
    if c.radial {
        let d = s.r.distance2(p).sqrt();
        if d > c.radius && d > 0. {
            s.r.towards(p, (d - c.radius) / d)
        }
        if c.recenter > 0. {
            s.r.towards(p, 1. - (-dt / c.recenter).exp())
        }
        p = s.r
    }
    *x = p.x;
    *y = p.y;
    radius
}
