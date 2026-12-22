// built-in filters, all in tablet millimetres, all allocation-free and synchronous:
// they run once per report on the reader thread, no timers, no extra threads.
//
//  quiet        antichatter whose radius is k x the sensor noise *measured for the current hover height*
//               (see noise.h). a pen further than the radius from the cursor passes 1:1, so fast
//               aim gets no added latency; slow moves trail by less than the radius.
//  antichatter  same shape with a fixed radius: slow moves are damped, a pen further than the radius passes 1:1.
//               alpha = (distance / radius) ^ power.
//  smooth       exponential moving average with a time constant in ms, one step per report.
//  radial       "string pull": the cursor only moves once the pen is `radius` away from it,
//               optionally pulled to the pen all the time, time constant `recenter` ms.
#pragma once
#include <algorithm>
#include <cmath>

#include "common.h"
#include "profile.h"

namespace nib {

struct Filters {
    bool qOn = false, qAuto = false, acOn = false, smOn = false, raOn = false;
    double qK = 3, qPow = 2, acMm = 0.5, acPow = 2, smMs = 2, raMm = 0.3, raMs = 0;
    std::atomic<double> lastQuietRadius{0};  // read by housekeeping
    double refX = 0, refY = 0, driftX = 0, driftY = 0;

    bool primed = false;
    double qx = 0, qy = 0, ax = 0, ay = 0, fx = 0, fy = 0, rx = 0, ry = 0;
    int64_t last = 0;

    void configure(const Profile& p) {
        qOn = p.quietOn && p.quietK > 0;
        qAuto = p.quietAuto;
        qK = p.quietK;
        qPow = p.quietPower;
        acOn = p.antichatterOn && p.antichatterMm > 0;
        acMm = p.antichatterMm;
        acPow = p.antichatterPower;
        smOn = p.smoothOn && p.smoothMs > 0;
        smMs = p.smoothMs;
        raOn = p.radialOn && (p.radialMm > 0 || p.radialRecenterMs > 0);
        raMm = p.radialMm;
        raMs = p.radialRecenterMs;
        reset();
    }

    bool any() const { return qOn || acOn || smOn || raOn; }
    void reset() {
        primed = false;
        driftX = driftY = 0;
        lastQuietRadius.store(0, std::memory_order_relaxed);
    }

    // Compare raw position to a slow reference, not to the damped cursor. On a straight
    // stroke the distance is speed * (memory + dt). Subtract a noise allowance so a
    // stationary 1 kHz pen does not keep switching the filter off on individual reports.
    double quiet_radius(double x, double y, double dt, double sigma) {
        const double radius = std::clamp(qK * sigma, 0.005, 1.0);
        if (!qAuto) return radius;
        if (dt >= 30) {
            refX = x;
            refY = y;
            driftX = driftY = 0;
            return 0;
        }
        const double spanMs = 8.0 + dt;
        const double dx = x - refX, dy = y - refY;
        refX += dx * (dt / spanMs);
        refY += dy * (dt / spanMs);
        // Acceleration relative to the recent velocity, in mm over this span.
        // Suppress the noisy part of the derivative. Do not extrapolate through a pause.
        const double vx = dx / spanMs, vy = dy / spanMs;
        const double change = std::hypot(vx - driftX, vy - driftY) * spanMs;
        const double weight = dt / (12.0 + dt);
        driftX += weight * (vx - driftX);
        driftY += weight * (vy - driftY);
        const double onset = std::max(0.0, change - 3.5 * sigma);
        const double travel = std::hypot(dx, dy) - 2.75 * sigma + 0.8 * onset;
        if (travel <= 0) return radius;
        // Fade the radius to zero over 18 mm/s above the noise floor.
        const double u = std::min(1.0, travel / (0.018 * spanMs));
        return radius * (1.0 - u) * (1.0 - u) * (1.0 + 2.0 * u);
    }

    static void damp(double& sx, double& sy, double x, double y, double radius, double power) {
        const double dx = x - sx, dy = y - sy;
        const double d2 = dx * dx + dy * dy, r2 = radius * radius;
        // Tablet coordinates are bounded in mm. The usual quadratic curve
        // needs neither a square root nor a general power function.
        const double a = d2 >= r2 ? 1.0 : std::max(0.02, power == 2.0 ? d2 / r2 : std::pow(std::sqrt(d2) / radius, power));
        sx += (x - sx) * a;
        sy += (y - sy) * a;
    }

    // noiseMm: measured per-axis sensor noise (sigma) at the current hover height
    void apply(double& x, double& y, int64_t t, double noiseMm = 0.03) {
        if (!primed) {
            refX = qx = ax = fx = rx = x;
            refY = qy = ay = fy = ry = y;
            last = t;
            primed = true;
            return;
        }
        double dt = ticks_to_ms(t - last);
        last = t;
        dt = std::clamp(dt, 0.0, 100.0);

        if (qOn) {
            const double radius = quiet_radius(x, y, dt, noiseMm);
            lastQuietRadius.store(radius, std::memory_order_relaxed);
            if (radius > 0) damp(qx, qy, x, y, radius, qPow);
            else { qx = x; qy = y; }
            x = qx;
            y = qy;
        }
        if (acOn) {
            damp(ax, ay, x, y, acMm, acPow);
            x = ax;
            y = ay;
        }
        if (smOn) {
            const double a = 1.0 - std::exp(-dt / smMs);
            fx += (x - fx) * a;
            fy += (y - fy) * a;
            x = fx;
            y = fy;
        }
        if (raOn) {
            const double dx = x - rx, dy = y - ry, d = std::sqrt(dx * dx + dy * dy);
            if (d > raMm && d > 0) {
                const double k = (d - raMm) / d;
                rx += dx * k;
                ry += dy * k;
            }
            if (raMs > 0) {
                const double a = 1.0 - std::exp(-dt / raMs);
                rx += (x - rx) * a;
                ry += (y - ry) * a;
            }
            x = rx;
            y = ry;
        }
    }
};

} // namespace nib
