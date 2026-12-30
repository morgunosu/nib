// SPDX-License-Identifier: GPL-3.0-only
//! Windows x64 tablet processing.
//! Geometry and signal processing shared by the driver and test harness.
pub mod devocub;
pub mod filters;
pub mod hid;
pub mod noise;
pub mod radial_follow;

#[derive(Default, Clone, Copy)]
pub struct Map {
    pub sx: f64,
    pub sy: f64,
    pub ix: f64,
    pub iy: f64,
    pub cos: f64,
    pub sin: f64,
    pub kx: f64,
    pub ky: f64,
    pub ox: f64,
    pub oy: f64,
    pub left: f64,
    pub right: f64,
    pub top: f64,
    pub bottom: f64,
    pub clip: bool,
    pub limit: bool,
}
pub fn nib_project(m: &Map, x: f64, y: f64, px: &mut f64, py: &mut f64) -> bool {
    let (dx, dy) = (x - m.ix, y - m.iy);
    *px = (dx * m.cos - dy * m.sin) * m.kx + m.ox;
    *py = (dx * m.sin + dy * m.cos) * m.ky + m.oy;
    let cx = px.max(m.left).min(m.right);
    let cy = py.max(m.top).min(m.bottom);
    // A point on a rotated boundary may be a few ulps outside it.
    let outside = |v: f64, edge: f64, k: f64| (v - edge).abs() > k.abs() * 1e-9;
    if m.limit && (outside(cx, *px, m.kx) || outside(cy, *py, m.ky)) {
        return false;
    }
    if m.clip {
        *px = cx;
        *py = cy
    }
    true
}
pub fn nib_move(x: f64, y: f64, w: i32, h: i32, last_x: &mut i32, last_y: &mut i32) -> bool {
    if w <= 0 || h <= 0 {
        return false;
    }
    let (x, y) = (x * 65535. / w as f64, y * 65535. / h as f64);
    if !(x.abs() <= i32::MAX as f64 && y.abs() <= i32::MAX as f64) {
        return false;
    }
    let p = (x as i32, y as i32);
    if p == (*last_x, *last_y) {
        return false;
    }
    (*last_x, *last_y) = p;
    true
}

#[derive(Default)]
pub struct Motion {
    pub vx: f32,
    pub vy: f32,
    pub trust: f32,
}
pub fn nib_motion(m: &mut Motion, dx: f32, dy: f32, dt: f32, period: f32) {
    if dt < 0.25 || period <= 0. || dt > 2.5 * period || dt > 30. {
        *m = Motion::default();
        return;
    }
    let (x, y) = (dx / dt, dy / dt);
    let speed = (x * x + y * y).sqrt();
    let prev = (m.vx * m.vx + m.vy * m.vy).sqrt();
    let dot = m.vx * x + m.vy * y;
    let trust = if speed > 0.01 && prev > 0.01 && dot > 0. {
        let direction = (dot / (speed * prev)).min(1.);
        let stable = speed.min(prev) / speed.max(prev);
        direction * direction * stable * ((speed - 0.01) / 0.04).min(1.)
    } else {
        0.
    };
    *m = Motion {
        vx: x,
        vy: y,
        trust,
    };
}
pub fn nib_lead(m: &Motion, age: f32, period: f32, amount: f32) -> f32 {
    if m.trust <= 0. || period <= 0. || age <= 0. {
        return 0.;
    }
    let speed = (m.vx * m.vx + m.vy * m.vy).sqrt();
    age.min(period * 0.5).min(1. / speed) * amount * m.trust
}
pub mod parsers;

pub mod devices;
pub mod engine;
pub mod ipc;
pub mod keys;
pub mod profile;
#[cfg(test)]
mod regression;
pub mod server;
pub mod windows;
