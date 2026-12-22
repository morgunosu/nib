// SPDX-License-Identifier: GPL-3.0-only
#pragma once
#include "pen.hpp"
#include <linux/input.h>
#include <optional>

namespace pen {
class Frames {
    Sample s{};
    bool dropped=false;
public:
    void init(Sample state) { s=state; dropped=false; }
    template<class Snapshot>
    std::optional<Sample> push(const input_event& e, Snapshot readState) {
        if (e.type==EV_SYN && e.code==SYN_DROPPED) {
            dropped=true;
            return Sample{}; // release held buttons immediately
        }
        if (e.type==EV_SYN && e.code==SYN_REPORT) {
            if (dropped) init(readState());
            auto frame=s;
            frame.in=s.in||s.eraser;
            if (!frame.in) {s.tip=s.side=s.top=false; s.pressure=0; frame=s;}
            return frame;
        }
        if (dropped) return {};
        if (e.type==EV_ABS) {
            if (e.code==ABS_PRESSURE) s.pressure=e.value;
            if (e.code==ABS_X) s.x=e.value;
            if (e.code==ABS_Y) s.y=e.value;
        } else if (e.type==EV_KEY) {
            switch(e.code) {
            case BTN_TOOL_RUBBER: s.eraser=e.value; break;
            case BTN_TOOL_PEN: s.in=e.value; break;
            case BTN_TOUCH: s.tip=e.value; break;
            case BTN_STYLUS: s.side=e.value; break;
            case BTN_STYLUS2: s.top=e.value; break;
            }
        }
        return {};
    }
};
template<class Send>
void emit(Cursor c, bool in, Send send) {
    if (in) {
        send(EV_ABS,ABS_X,c.x);
        send(EV_ABS,ABS_Y,c.y);
    }
    send(EV_KEY,BTN_LEFT,c.left);
    send(EV_KEY,BTN_RIGHT,c.right);
    send(EV_KEY,BTN_MIDDLE,c.middle);
    send(EV_SYN,SYN_REPORT,0);
}
}
