// self-learning sensor noise model, per hover height. no calibration step: it learns from normal use.
//
// a pen held still (or moving slowly) produces positions x[n] = s[n] + e[n], where s is smooth and e is
// sensor noise with per-axis variance sigma^2. the second difference x[n] - 2x[n-1] + x[n-2] removes the
// smooth part (100 mm/s^2 of acceleration leaves ~0.006 mm at 133 Hz, ~0.0001 mm at 1 kHz) and leaves
// e[n] - 2e[n-1] + e[n-2], whose variance is 6 sigma^2. so sigma = sqrt(E[d2^2] / 6), measured on
// reports where the pen is slow, kept separately per hover band because the sensor gets noisier
// the higher the pen is.
//
// nothing here assumes a report rate (stock wacoms send 133 Hz, custom ctl-480 firmware 1 kHz): the model
// learns the report period itself, measures speed over a span of time rather than one report, and forgets
// per unit of pen time.
#pragma once
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>

namespace nib {

struct NoiseModel {
    static constexpr int kBuckets = 17;  // 0 = tip on the surface, 1..16 = hover distance bands
    static constexpr double kMemoryMs = 7.5 * 16384;  // forgetting horizon in accepted pen time, ~2 min
    static constexpr double kSlowMmPerS = 30.0;
    static constexpr double kSpeedSpanMs = 7.5;  // at 1 kHz one report apart is mostly noise, not speed
    static constexpr double kMaxD2Mm = 0.5;      // anything bigger is motion, not noise
    static constexpr double kPauseMs = 30.0;     // longer than any report period: the chain starts over
    static constexpr int kHist = 16;

    // One writer. The live view and periodic save can sample these without blocking HID.
    std::atomic<double> s2[kBuckets]{};  // decayed sum of squared second differences, mm^2 (x and y)
    std::atomic<double> n[kBuckets]{};   // decayed count, per axis

    // the tablet's report period: the mean interval, so usb jitter and bursts after a late read average out
    double periodMs = 7.5;

    int have = 0;  // consecutive reports in the ring
    int head = 0;
    double hx[kHist] = {}, hy[kHist] = {};
    double dtPrev = 0;  // interval between the two reports before this one

    static int bucket(uint16_t pressure, uint8_t hover) {
        return pressure > 0 ? 0 : 1 + (hover > 63 ? 63 : hover) / 4;
    }

    void reset_history() { have = 0; }
    void reset() {
        for (int i = 0; i < kBuckets; i++) s2[i] = n[i] = 0;
        have = 0;
        periodMs = 7.5;
    }

    // x, y in mm; dtMs = time since the previous report (0 = none before it)
    void feed(double x, double y, int b, double dtMs) {
        const bool chained = dtMs > 0 && dtMs < kPauseMs;
        if (chained) periodMs += (dtMs - periodMs) * 0.02;
        else have = 0;
        const double p = std::max(periodMs, 0.1);
        // the tablet sampled the three positions one period apart whenever they arrived: only a lost report
        // stretches their span to three periods
        if (have >= 2 && dtPrev + dtMs < 2.5 * p) {
            const int i1 = (head + kHist - 1) % kHist, i2 = (head + kHist - 2) % kHist;
            const double dx = x - 2 * hx[i1] + hx[i2], dy = y - 2 * hy[i1] + hy[i2];
            const int k = std::min(have, std::clamp(int(std::lround(kSpeedSpanMs / p)), 1, kHist - 1));
            const int ik = (head + kHist - k) % kHist;
            const double sx = x - hx[ik], sy = y - hy[ik];
            const double slow = kSlowMmPerS * (k * p / 1000.0);
            if (sx * sx + sy * sy < slow * slow && std::fabs(dx) < kMaxD2Mm && std::fabs(dy) < kMaxD2Mm) {
                const double forget = 1.0 - p / kMemoryMs;
                s2[b].store(s2[b].load(std::memory_order_relaxed) * forget + dx * dx + dy * dy, std::memory_order_relaxed);
                n[b].store(n[b].load(std::memory_order_relaxed) * forget + 2, std::memory_order_relaxed);
            }
        }
        hx[head] = x;
        hy[head] = y;
        head = (head + 1) % kHist;
        if (have < kHist) have++;
        dtPrev = dtMs;
    }

    double sigma(int b) const {
        const double count = n[b].load(std::memory_order_relaxed);
        return count > 0 ? std::sqrt(s2[b].load(std::memory_order_relaxed) / (6.0 * count)) : 0;
    }

    // the band's own estimate once it has enough samples, else the nearest band that has one
    double sigma_or(int b, double fallback, double minSamples = 400) const {
        if (n[b] >= minSamples) return sigma(b);
        for (int d = 1; d < kBuckets; d++) {
            if (b - d >= 0 && n[b - d] >= minSamples) return sigma(b - d);
            if (b + d < kBuckets && n[b + d] >= minSamples) return sigma(b + d);
        }
        return fallback;
    }
};

} // namespace nib
