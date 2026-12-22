// cursor + key output through SendInput. events are queued per report and flushed in one call,
// so a move and the click that belongs to it reach the system together and in order.
#pragma once
#include <atomic>
#include "common.h"
#include "profile.h"

namespace nib {

struct Monitor {
    int x = 0, y = 0, w = 0, h = 0;  // relative to the virtual desktop's top-left
    bool primary = false;
};

struct Screen {
    int vx = 0, vy = 0, vw = 0, vh = 0;  // virtual desktop, physical pixels
    std::vector<Monitor> monitors;
    bool operator==(const Screen& o) const;
};

Screen screen_query();

class Output {
public:
    inline static std::atomic<uint64_t> failedBatches{0};
    void set_screen(double vw, double vh) {
        vw_ = vw > 0 ? vw : 1;
        vh_ = vh > 0 ? vh : 1;
        lastX_ = lastY_ = -1;
    }
    // px relative to the virtual desktop's top-left. skipped when it lands on the same input unit as last time.
    bool move(double px, double py);
    void action(const Action& a, bool down);
    bool flush();
    void forget_position() { lastX_ = lastY_ = -1; }

private:
    void push(const INPUT& in) {
        // a full queue goes out first: dropping an event here could leave a key held (letting go of many
        // multi-key bindings at once is more than kCap events)
        if (n_ == kCap) flush();
        q_[n_++] = in;
    }
    static constexpr UINT kCap = 24;
    INPUT q_[kCap]{};
    UINT n_ = 0;
    double vw_ = 1, vh_ = 1;
    int lastX_ = -1, lastY_ = -1;
};

} // namespace nib
