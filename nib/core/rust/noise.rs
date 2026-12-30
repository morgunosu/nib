// SPDX-License-Identifier: GPL-3.0-only
#[derive(Default, Clone, Copy)]
pub struct History {
    pub have: u32,
    pub head: u32,
    pub x: [f64; 16],
    pub y: [f64; 16],
    pub prev: f64,
}
// Second differences cancel constant velocity. Average over the measured USB
// period so that bursty 1 kHz devices use the same speed gate as stock ones.
pub fn nib_noise(
    h: &mut History,
    period: &mut f64,
    x: f64,
    y: f64,
    dt: f64,
    sum: &mut f64,
    n: &mut f64,
) -> bool {
    if dt > 0. && dt < 30. {
        *period += (dt - *period) * 0.02
    } else {
        h.have = 0
    }
    let p = period.max(0.1);
    let i = h.head as usize & 15;
    let mut accepted = false;
    if h.have >= 2 && h.prev + dt < 2.5 * p {
        let k = ((7.5 / p).round() as usize)
            .clamp(1, 15)
            .min(h.have as usize);
        let j = (i + 16 - k) & 15;
        let dx = x - 2. * h.x[(i + 15) & 15] + h.x[(i + 14) & 15];
        let dy = y - 2. * h.y[(i + 15) & 15] + h.y[(i + 14) & 15];
        let (sx, sy) = (x - h.x[j], y - h.y[j]);
        let slow = 30. * (k as f64 * p / 1000.);
        if sx * sx + sy * sy < slow * slow && dx.abs() < 0.5 && dy.abs() < 0.5 {
            let forget = 1. - p / (7.5 * 16384.);
            *sum = *sum * forget + dx * dx + dy * dy;
            *n = *n * forget + 2.;
            accepted = true;
        }
    }
    h.x[i] = x;
    h.y[i] = y;
    h.head = ((i + 1) & 15) as u32;
    h.have = h.have.saturating_add(1).min(16);
    h.prev = dt;
    accepted
}
