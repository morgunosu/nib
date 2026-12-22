// SPDX-License-Identifier: GPL-3.0-only
// C++ port of the Devocub antichatter + prediction filter, as shipped for OpenTabletDriver in
// https://github.com/OpenTabletDriver/TabletDriverFilters (DevocubFilters/AntiChatter.cs, GPL-3.0-only),
// originally from Devocub's fork of hawku's TabletDriver.
//
// It runs at its own output rate ("frequency", 1000 Hz by default): every tick the cursor moves a
// latency-derived fraction of the way to the target, and that fraction shrinks for tiny distances
// (antichatter):  weight / ((distance + offsetX)^-strength * multiplier + offsetY).
// Optional prediction pushes the target ahead along the last movement, strongest around a given speed.
// This is the "higher Hz" smoothing hawku's TabletDriver was known for.
#pragma once
#include <algorithm>
#include <cmath>

namespace nib {

// At matching input/output rates two independent clocks periodically cross:
// one sample gets two ticks, the next none. Detect a stable cadence over
// multiple intervals, not one USB packet (700 Hz also has 1 ms intervals).
struct DevocubClock {
    unsigned intervals = 0;
    double sum = 0;
    bool matched = false;

    bool observe(double dtMs, double periodMs) {
        if (!(dtMs > 0) || dtMs >= 30.0 || !(periodMs > 0)) {
            *this = {};
            return false;
        }
        sum += dtMs;
        if (++intervals == 64) {
            matched = std::abs(sum / (64 * periodMs) - 1) <= (matched ? 0.035 : 0.015);
            intervals = 0;
            sum = 0;
        }
        return matched;
    }
};

struct Devocub {
    // settings (same names and defaults as the OTD plugin)
    float latency = 2, frequency = 1000;
    float strength = 3, multiplier = 1, offsetX = 0, offsetY = 1;
    bool prediction = false;
    float pStrength = 1.1f, pSharpness = 1, pOffsetX = 3, pOffsetY = 0.3f;

    // state
    bool ready = false;
    bool fresh = true;                 // no previous target yet (start, or the pen just came back)
    float weight = 0;
    float px = 0, py = 0;              // filtered position (mm)
    float prevTx = 0, prevTy = 0;      // previous raw target, for prediction
    float calcX = 0, calcY = 0;        // per-report target, prediction applied

    void configure(float lat, float hz, float str, float mult, float ox, float oy, bool pred, float ps, float psh, float pox,
                   float poy) {
        latency = std::clamp(lat, 0.0f, 1000.0f);
        frequency = std::max(1.0f, hz);
        strength = str;
        multiplier = mult;
        offsetX = ox;
        offsetY = oy;
        prediction = pred;
        pStrength = ps;
        pSharpness = psh;
        pOffsetX = pox;
        pOffsetY = poy;
        reset();
    }

    // the pen left: next time snap to it, and do not predict from where it was before.
    // (the plugin never resets, so on re-entry it slides from the old spot and, with prediction on,
    // first jumps 30% past the pen along the hop - the one place nib differs on purpose)
    void reset() {
        ready = false;
        fresh = true;
    }

    // per tablet report (ConsumeState)
    void consume(float tx, float ty) {
        if (fresh) {
            fresh = false;
            prevTx = calcX = tx;
            prevTy = calcY = ty;
            return;
        }
        if (prediction) {
            if (prevTx != tx || prevTy != ty) {
                float dx = tx - prevTx, dy = ty - prevTy;
                const float distance = std::sqrt(dx * dx + dy * dy);
                const float mod = 1.0f / std::cosh((distance - pOffsetX) * pSharpness) * pStrength + pOffsetY;
                dx *= mod;
                dy *= mod;
                calcX = tx + dx;
                calcY = ty + dy;
                if (!std::isfinite(calcX) || !std::isfinite(calcY)) {
                    calcX = tx;
                    calcY = ty;
                }
                prevTx = tx;
                prevTy = ty;
            }
        } else {
            calcX = tx;
            calcY = ty;
        }
    }

    void setFrequency(float hz) {
        frequency = std::max(1.0f, hz);
        setWeight();
    }

    // per output tick (UpdateState -> Filter)
    void tick(float& ox, float& oy) {
        if (!ready) {
            px = calcX;
            py = calcY;
            setWeight();
            ready = true;
            ox = px;
            oy = py;
            return;
        }
        const float dx = calcX - px, dy = calcY - py;
        if (dx == 0 && dy == 0) { ox = px; oy = py; return; }
        const float distance = std::sqrt(dx * dx + dy * dy);
        // Negative bases with fractional powers used to poison every later tick.
        float base = distance + offsetX;
        if (base < 0 && strength != std::trunc(strength)) base = 0;
        float wm = 0;
        if (multiplier != 0) wm = std::pow(base, -strength) * multiplier;
        wm += offsetY;
        wm = wm > 0 ? std::min(1.f, weight / wm) : 1.f;
        px += dx * wm;
        py += dy * wm;
        ox = px;
        oy = py;
    }

private:
    void setWeight() {
        if (latency <= 0) { weight = 1; return; }
        const float timerInterval = 1000 / frequency;
        const float stepCount = latency / timerInterval;
        const float target = 1 - 0.9f;
        weight = 1.0f - (1.0f / std::pow(1.0f / target, 1.0f / stepCount));
    }
};

} // namespace nib
