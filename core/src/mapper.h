// tablet -> screen mapping. same math as OpenTabletDriver's absolute mode, so imported areas land
// on exactly the same pixels: raw->mm, minus area center, rotate by -rotation, scale, plus display center.
#pragma once
#include <algorithm>
#include <cmath>

#include "profile.h"

namespace nib {

struct Mapper {
    double sx = 1, sy = 1;               // raw units -> mm
    double inX = 0, inY = 0;             // tablet area center (mm)
    double cosT = 1, sinT = 0;           // rotation by -rot
    double kx = 1, ky = 1;               // mm -> px
    double outX = 0, outY = 0;           // display area center (px)
    double minX = 0, maxX = 0, minY = 0, maxY = 0;
    bool clip = true, limit = false;

    void build(const Profile& p, double widthMm, double heightMm, double rawMaxX, double rawMaxY) {
        sx = rawMaxX > 0 ? widthMm / rawMaxX : 1;
        sy = rawMaxY > 0 ? heightMm / rawMaxY : 1;
        inX = p.tablet.x;
        inY = p.tablet.y;
        const double t = -p.tablet.rot * 3.14159265358979323846 / 180.0;
        cosT = std::cos(t);
        sinT = std::sin(t);
        kx = p.tablet.w > 0 ? p.display.w / p.tablet.w : 1;
        ky = p.tablet.h > 0 ? p.display.h / p.tablet.h : 1;
        outX = p.display.x;
        outY = p.display.y;
        minX = p.display.x - p.display.w / 2;
        maxX = p.display.x + p.display.w / 2;
        minY = p.display.y - p.display.h / 2;
        maxY = p.display.y + p.display.h / 2;
        clip = p.clip;
        limit = p.limit;
    }

    void to_mm(double rx, double ry, double& mx, double& my) const {
        mx = rx * sx;
        my = ry * sy;
    }

    // false = outside the area while "limit" is on: the report must not move the cursor
    bool to_px(double mx, double my, double& px, double& py) const {
        const double dx = mx - inX, dy = my - inY;
        px = (dx * cosT - dy * sinT) * kx + outX;
        py = (dx * sinT + dy * cosT) * ky + outY;
        const double cx = std::clamp(px, minX, maxX), cy = std::clamp(py, minY, maxY);
        if (limit && (cx != px || cy != py)) return false;
        if (clip) {
            px = cx;
            py = cy;
        }
        return true;
    }
};

} // namespace nib
