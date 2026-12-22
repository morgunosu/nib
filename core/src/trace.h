// SPDX-License-Identifier: GPL-3.0-only
#pragma once
#include "filters.h"
#include "radial_follow.h"
#include "resample.h"
#include "noise.h"
#include "devocub.h"

namespace nib {
template<class Sample>
std::string filter_trace(std::vector<Sample>& samples_, const Profile& traceProfile_) {
    std::string block = "trace-begin";
    Filters quiet[3];
    for (int i = 0; i < 3; i++) {
        quiet[i].qOn = quiet[i].qAuto = true;
        quiet[i].qK = i == 0 ? 3 : i == 1 ? 5 : 8;
    }
    RadialFollow rf;
    rf.configure(1, 0, .95, 1, 0);
    Motion motion;
    float period = 0;
    // Offline only. Simulate the selected profile on the same pen samples.
    // Timer stages use ideal ticks with the first tick on the first report.
    const auto& cfg = traceProfile_;
    Filters active;
    active.configure(cfg);
    RadialFollow follow;
    follow.configure(cfg.rfOuter,cfg.rfInner,cfg.rfSmoothing,cfg.rfKnee,cfg.rfLeak);
    Devocub dc;
    DevocubClock clock;
    dc.configure(float(cfg.dcLatency),float(cfg.dcHz),float(cfg.dcStrength),float(cfg.dcMultiplier),
                 float(cfg.dcOffsetX),float(cfg.dcOffsetY),cfg.dcPredict,float(cfg.dcPStrength),
                 float(cfg.dcPSharpness),float(cfg.dcPOffsetX),float(cfg.dcPOffsetY));
    const double tick = 1000.0 / std::clamp(cfg.dcOn ? cfg.dcHz : cfg.rsHz,50.0,2000.0);
    double next = 0, lastX = 0, lastY = 0, vx = 0, vy = 0;
    float ox = 0, oy = 0;
    Sample prev{};
    block.reserve(samples_.size()*150 + 32);
    for (auto& p : samples_) {
        const double ms = ticks_to_ms(p.time - samples_.front().time);
        char line[320];
        const float dt = float(ticks_to_ms(p.time - prev.time));
        bool first = !prev.time || dt >= NoiseModel::kPauseMs;
        if (first) {
            for (auto& q : quiet) q.reset();
            rf.reset();
            active.reset();
            follow.reset();
            dc.reset();
            clock = {};
            motion = {};
            period = 0;
            next = ms;
        }
        double fx = p.x, fy = p.y;
        active.apply(fx,fy,p.time,p.noise);
        if (cfg.rfOn) {
            float u = float(fx), v = float(fy);
            follow.filter(u,v,ms);
            fx = u; fy = v;
        }
        double x[3], y[3];
        for (int i = 0; i < 3; i++) {
            x[i] = p.x;
            y[i] = p.y;
            quiet[i].apply(x[i], y[i], p.time, p.noise);
        }
        float a = float(p.x), b = float(p.y);
        rf.filter(a, b, ms);
        const float oldPeriod = period;
        if (!first && dt > 0)
            period = period == 0 ? dt : .9f * period + .1f * dt;
        if (!first) motion.step(float(p.x-prev.x), float(p.y-prev.y), dt, period);
        if (cfg.dcOn) {
            if (clock.observe(first ? 0 : dt, tick)) next = ms;
            while (next < ms - 1e-6) { dc.tick(ox,oy); next += tick; }
            dc.consume(float(fx),float(fy));
            if (next <= ms + 1e-6) { dc.tick(ox,oy); next += tick; }
            fx = ox; fy = oy;
        } else if (cfg.rsOn && !cfg.rsImmediate) {
            // A fixed-rate resampler holds the last tick between updates.
            while (next < ms - 1e-6) {
                double k = std::clamp(next-ms+dt,0.0,double(oldPeriod)) + (cfg.rsPredict-1.0)*oldPeriod;
                ox = float(lastX + vx*k);
                oy = float(lastY + vy*k);
                next += tick;
            }
            vx = !first && dt > 0 ? (fx-lastX)/dt : 0;
            vy = !first && dt > 0 ? (fy-lastY)/dt : 0;
            if (next <= ms + 1e-6) {
                ox = float(fx + vx*(cfg.rsPredict-1.0)*period);
                oy = float(fy + vy*(cfg.rsPredict-1.0)*period);
                next += tick;
            }
            lastX = fx; lastY = fy;
            fx = ox; fy = oy;
        }
        // Immediate emits the filtered target at report time. Predictions
        // between reports are shown separately by the predict preset.
        const float lead = motion.lead(.5f, period, .7f);
        prev = p;
        snprintf(line, sizeof(line), "\n%.3f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f %.5f",
                 ms, p.x, p.y, x[0], y[0], x[1], y[1], x[2], y[2], a, b, p.x+motion.vx*lead, p.y+motion.vy*lead, fx, fy);
        block += line;
    }
    samples_.clear();
    return block + "\ntrace-end";
}
} // namespace nib
