// SPDX-License-Identifier: GPL-3.0-only
// Devocub AntiChatter.cs, OpenTabletDriver/TabletDriverFilters.
#[derive(Default, Clone, Copy)]
pub struct Dc {
    pub latency: f32,
    pub hz: f32,
    pub strength: f32,
    pub mult: f32,
    pub ox: f32,
    pub oy: f32,
    pub predict: bool,
    pub gain: f32,
    pub sharp: f32,
    pub px: f32,
    pub py: f32,
    pub ready: bool,
    pub fresh: bool,
    pub weight: f32,
    pub x: f32,
    pub y: f32,
    pub last_x: f32,
    pub last_y: f32,
    pub tx: f32,
    pub ty: f32,
}
pub fn nib_dc_weight(s: &mut Dc) {
    let steps = s.latency / (1000. / s.hz);
    s.weight = if s.latency <= 0. {
        1.
    } else {
        1. - 1. / (1f32 / (1. - 0.9f32)).powf(1. / steps)
    };
}
pub fn nib_dc_input(s: &mut Dc, x: f32, y: f32) {
    if s.fresh {
        s.fresh = false;
        s.last_x = x;
        s.last_y = y;
        s.tx = x;
        s.ty = y;
        return;
    }
    if !s.predict {
        s.tx = x;
        s.ty = y;
        return;
    }
    if (x, y) == (s.last_x, s.last_y) {
        return;
    }
    let (dx, dy) = (x - s.last_x, y - s.last_y);
    let distance = (dx * dx + dy * dy).sqrt();
    let gain = 1. / ((distance - s.px) * s.sharp).cosh() * s.gain + s.py;
    s.tx = x + dx * gain;
    s.ty = y + dy * gain;
    if !s.tx.is_finite() || !s.ty.is_finite() {
        s.tx = x;
        s.ty = y
    }
    s.last_x = x;
    s.last_y = y;
}
pub fn nib_dc_tick(s: &mut Dc, x: &mut f32, y: &mut f32) {
    if !s.ready {
        s.x = s.tx;
        s.y = s.ty;
        nib_dc_weight(s);
        s.ready = true
    } else if (s.tx, s.ty) != (s.x, s.y) {
        let (dx, dy) = (s.tx - s.x, s.ty - s.y);
        let mut base = (dx * dx + dy * dy).sqrt() + s.ox;
        if base < 0. && s.strength != s.strength.trunc() {
            base = 0.
        }
        let m = if s.mult != 0. {
            base.powf(-s.strength) * s.mult
        } else {
            0.
        };
        let w = m + s.oy;
        let a = if w > 0. { (s.weight / w).min(1.) } else { 1. };
        s.x += dx * a;
        s.y += dy * a;
    }
    *x = s.x;
    *y = s.y;
}
