/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/. */

// C++ port of AbstractQbit's RadialFollowCore
// (https://github.com/AbstractQbit/AbstractOTDPlugins, RadialFollow/RadialFollowCore.cs, MPL-2.0).
// The cursor follows the pen like on a string: inside the inner radius nothing moves, towards the
// outer radius the cursor catches up smoothly (soft knee), beyond it the lag is capped.
// Same float/double mix as the original so results match it bit for bit where possible.
#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>

namespace nib {

struct RadialFollow {
    double rOuter = 0, rInner = 0, smoothCoef = double(0.0001f), knScale = 0, leakCoef = 0;
    double xOffset = 0, scaleComp = 0;
    double gridScale = 1;
    float cx = 0, cy = 0;
    double lastMs = -1e9;

    void reset() { lastMs = -1e9; }

    void configure(double outer, double inner, double smoothing, double knee, double leak) {
        rOuter = std::clamp(outer, double(0.0f), double(1000000.0f));
        rInner = std::clamp(inner, double(0.0f), double(1000000.0f));
        smoothCoef = std::clamp(smoothing, double(0.0001f), double(1.0f));
        knScale = std::clamp(knee, double(0.0f), double(100.0f));
        updateDerivedParams();
        leakCoef = std::clamp(leak, double(0.0f), double(1.0f));
    }

    // target in mm, nowMs any monotonic clock. a pause of 50 ms or more snaps the cursor to the pen.
    void filter(float& tx, float& ty, double nowMs) {
        float dx = tx - cx, dy = ty - cy;
        if (dx == 0 && dy == 0) { lastMs = nowMs; return; }
        const float len = std::sqrt(dx * dx + dy * dy);
        const float distToMove = float(deltaFn(len, xOffset, scaleComp));
        dx /= len;
        dy /= len;
        cx = cx + dx * distToMove;
        cy = cy + dy * distToMove;
        const double elapsed = nowMs - lastMs;
        lastMs = nowMs;
        if (!(std::isfinite(cx) && std::isfinite(cy) && elapsed < 50)) {
            cx = tx;
            cy = ty;
        }
        tx = cx;
        ty = cy;
    }

private:
    static double kneeFunc(double x) {
        if (x < -3) return x;
        if (x < 3) return std::log(std::tanh(std::exp(x)));
        return 0;
    }
    double kneeScaled(double x) const {
        return knScale > double(0.0001f) ? knScale * kneeFunc(x / knScale) + 1 : (x > 0 ? 1 : 1 + x);
    }
    static double inverseTanh(double x) { return std::log((1 + x) / (1 - x)) / 2; }
    double inverseKneeScaled(double x) const { return knScale * std::log(inverseTanh(std::exp((x - 1) / knScale))); }
    double derivKneeScaled(double x) const {
        const double e = std::exp(x / knScale);
        const double t = std::tanh(e);
        return (e - e * (t * t)) / t;
    }
    void updateDerivedParams() {
        if (knScale > double(0.0001f)) {
            xOffset = inverseKneeScaled(0);
            scaleComp = derivKneeScaled(xOffset);
        } else {
            xOffset = -1;
            scaleComp = 1;
        }
    }
    double rOuterAdjusted() const { return gridScale * std::max(rOuter, rInner + double(0.0001f)); }
    double rInnerAdjusted() const { return gridScale * rInner; }
    double leakedFn(double x, double offset, double sc) const {
        return kneeScaled(x + offset) * (1 - leakCoef) + x * leakCoef * sc;
    }
    double smoothedFn(double x, double offset, double sc) const { return leakedFn(x * smoothCoef / sc, offset, sc); }
    double scaleToOuter(double x, double offset, double sc) const {
        const double span = rOuterAdjusted() - rInnerAdjusted();
        return span * smoothedFn(x / span, offset, sc);
    }
    double deltaFn(double x, double offset, double sc) const {
        return x > rInnerAdjusted() ? x - scaleToOuter(x - rInnerAdjusted(), offset, sc) - rInnerAdjusted() : 0;
    }
};

} // namespace nib
