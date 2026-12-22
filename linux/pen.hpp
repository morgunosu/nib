// SPDX-License-Identifier: GPL-3.0-only
#pragma once
#include "filters.h"
#include "noise.h"
#include "radial_follow.h"
#include "devocub.h"
#include <stdexcept>

namespace pen {
struct Sample {
    int x{}, y{};
    bool in{}, tip{}, side{}, top{};
    int pressure{};
    bool eraser{};
};
struct Cursor {
    int x{}, y{};
    bool left{}, right{}, middle{};
    bool operator==(const Cursor&) const = default;
};
struct Options {
    nib::Profile p{};
    double width{}, height{}, cx{}, cy{}, latency{};
    int rotate{};
    bool area{}, click{}, buttons{}, predict{};
};
struct Axis {
    int lo, hi; double resolution;
    double size() const {
        if (hi <= lo || resolution <= 0) throw std::invalid_argument("invalid axis; specify --size W H in mm if resolution is missing");
        return (double(hi)-lo)/resolution;
    }
    double mm(int v) const { return (double(v)-lo)/resolution; }
};
class Engine {
    Options opt;
    Axis ax, ay;
    nib::Filters filters;
    nib::NoiseModel noise;
    nib::RadialFollow follow;
    nib::Devocub dc;
    int64_t last{};
    static int coordinate(double v) {
        if (!std::isfinite(v)) throw std::runtime_error("invalid coordinates");
        return int(std::lround(std::clamp(v,0.,1.)*65535));
    }
public:
    Engine(Options o, Axis x, Axis y):opt(o),ax(x),ay(y) {
        double w=x.size(), h=y.size();
        if (!opt.area) {
            opt.width=w; opt.height=h; opt.cx=w/2; opt.cy=h/2;
        }
        if (!(opt.width>0 && opt.height>0 && opt.cx>=opt.width/2 && opt.cy>=opt.height/2 &&
              opt.cx+opt.width/2<=w+1e-6 && opt.cy+opt.height/2<=h+1e-6))
            throw std::invalid_argument("area outside tablet");
        filters.configure(opt.p);
        follow.configure(opt.p.rfOuter,0,.95,1,0);
        dc.configure(opt.latency,1000,3,1,0,1,opt.predict,1.1f,1,3,.3f);
    }
    void reset() {
        last=0; filters.reset(); noise.reset_history(); follow.reset(); dc.reset();
    }
    Cursor frame(Sample s, int64_t t) {
        if (!s.in) { reset(); return {}; }
        double x=ax.mm(s.x), y=ay.mm(s.y);
        double dt=last ? nib::ticks_to_ms(t-last) : 0;
        if (!(dt>0 && dt<nib::NoiseModel::kPauseMs)) { reset(); dt=0; }
        last=t;
        int band=s.tip ? 0 : 1;
        if (opt.p.quietOn) noise.feed(x,y,band,dt);
        filters.apply(x,y,t,opt.p.quietOn ? noise.sigma_or(band,.03) : .03);
        float a=x,b=y;
        if (opt.p.rfOn) follow.filter(a,b,nib::ticks_to_ms(t));
        if (opt.latency>0) {
            // One tick per input frame. Match the decay time to the event timestamps.
            dc.setFrequency(dt>0 ? float(1000/dt) : 1000.f);
            dc.consume(a,b);
            dc.tick(a,b);
        }
        double u=(a-opt.cx)/opt.width,v=(b-opt.cy)/opt.height;
        switch(opt.rotate) {
        case 90: std::swap(u,v); u=-u; break;
        case 180: u=-u; v=-v; break;
        case 270: std::swap(u,v); v=-v; break;
        }
        return {coordinate(.5+u),coordinate(.5+v),opt.click&&s.tip,
                opt.buttons&&s.side,opt.buttons&&s.top};
    }
};
}
