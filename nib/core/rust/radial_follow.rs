// SPDX-License-Identifier: MPL-2.0
// Port of AbstractQbit's RadialFollowCore, AbstractOTDPlugins.
// https://mozilla.org/MPL/2.0/
#[derive(Default, Clone, Copy)]
pub struct Follow {
    pub outer: f64,
    pub inner: f64,
    pub smoothing: f64,
    pub knee: f64,
    pub leak: f64,
    pub offset: f64,
    pub scale: f64,
    pub grid: f64,
    pub x: f32,
    pub y: f32,
    pub last: f64,
}
const EPS: f64 = 0.0001f32 as f64;
pub fn nib_follow_config(
    s: &mut Follow,
    outer: f64,
    inner: f64,
    smooth: f64,
    knee: f64,
    leak: f64,
) {
    s.outer = outer.clamp(0., 1e6);
    s.inner = inner.clamp(0., 1e6);
    s.smoothing = smooth.clamp(EPS, 1.);
    s.knee = knee.clamp(0., 100.);
    s.leak = leak.clamp(0., 1.);
    if s.knee > EPS {
        let x = (-1. / s.knee).exp();
        s.offset = s.knee * (((1. + x) / (1. - x)).ln() / 2.).ln();
        let e = (s.offset / s.knee).exp();
        let t = e.tanh();
        s.scale = (e - e * (t * t)) / t;
    } else {
        s.offset = -1.;
        s.scale = 1.
    }
}
impl Follow {
    fn delta(&self, d: f64) -> f64 {
        let inner = self.grid * self.inner;
        if d <= inner {
            return 0.;
        }
        let span = self.grid * self.outer.max(self.inner + EPS) - inner;
        let x = (d - inner) / span * self.smoothing / self.scale;
        let z = x + self.offset;
        let knee = if self.knee > EPS {
            let v = z / self.knee;
            self.knee
                * (if v < -3. {
                    v
                } else if v < 3. {
                    v.exp().tanh().ln()
                } else {
                    0.
                })
                + 1.
        } else {
            1. + z.min(0.)
        };
        d - span * (knee * (1. - self.leak) + x * self.leak * self.scale) - inner
    }
}
pub fn nib_follow(s: &mut Follow, x: &mut f32, y: &mut f32, now: f64) {
    let (dx, dy) = (*x - s.x, *y - s.y);
    let elapsed = now - s.last;
    s.last = now;
    if dx == 0. && dy == 0. {
        return;
    }
    let len = (dx * dx + dy * dy).sqrt();
    let delta = s.delta(len as f64) as f32;
    s.x += dx / len * delta;
    s.y += dy / len * delta;
    if !(s.x.is_finite() && s.y.is_finite() && elapsed < 50.) {
        s.x = *x;
        s.y = *y
    }
    *x = s.x;
    *y = s.y;
}
