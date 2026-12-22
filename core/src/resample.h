#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>

namespace nib {

// Short-horizon prediction between actual reports. All speeds are mm/ms.
// Two consecutive steps must agree before extrapolating. A turn, braking,
// a burst or a missing report immediately reduces the prediction.
struct PredictionBudget {
    int64_t resume = 0;

    // A prediction tick that lands too late cannot improve this report.
    bool schedule(int64_t sample, int64_t period, int64_t tick) const {
        return sample >= resume && period > 0 && tick > 0 && tick <= period * 3 / 4;
    }

    void readerDone(int64_t now, int64_t sample, int64_t period, int64_t frequency) {
        // If real output already took half a report, reserve the following
        // intervals for real reports until the output path has recovered.
        if (period > 0 && now - sample >= period / 2) resume = now + frequency / 8;
    }

    bool allows(int64_t now, int64_t sample, int64_t period) const {
        // Leave at least a quarter of the measured report interval for
        // SendInput to finish before the reader needs the same cursor.
        return period > 0 && now >= resume && now > sample && now - sample <= period * 3 / 4;
    }

    void complete(int64_t now, int64_t sample, int64_t period, int64_t frequency) {
        // If the cursor was busy for an entire report, let actual samples
        // run alone for 1/8 s before probing for spare time again.
        if (period > 0 && now - sample >= period) resume = now + frequency / 8;
    }
};

struct Motion {
    float vx = 0, vy = 0, trust = 0;

    void step(float dx, float dy, float dt, float period) {
        if (dt < 0.25f || period <= 0 || dt > 2.5f * period || dt > 30) {
            *this = {};
            return;
        }
        const float x = dx / dt, y = dy / dt;
        const float speed = std::sqrt(x*x + y*y);
        const float prev = std::sqrt(vx*vx + vy*vy);
        const float dot = vx*x + vy*y;
        trust = 0;
        if (speed > 0.01f && prev > 0.01f && dot > 0) {
            const float direction = std::clamp(dot / (speed * prev), 0.f, 1.f);
            const float stable = std::min(speed, prev) / std::max(speed, prev);
            trust = direction * direction * stable * std::min(1.f, (speed - 0.01f) / 0.04f);
        }
        vx = x;
        vy = y;
    }

    float lead(float age, float period, float amount) const {
        // Bound displacement to half a step and at most 1 mm even on a flick.
        if (trust <= 0 || period <= 0 || age <= 0) return 0;
        const float speed = std::sqrt(vx*vx + vy*vy);
        return std::min({age, period * 0.5f, 1.f / speed}) * amount * trust;
    }
};

} // namespace nib
