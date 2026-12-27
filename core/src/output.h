// Optional SetCursorPos for standalone moves. Mixed batches always use SendInput,
// so a move and the click that belongs to it reach the system together and in order.
#pragma once
#include <atomic>
#include <mutex>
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
    void set_screen(int vw, int vh, int vx = 0, int vy = 0, bool useCursorPos = false) {
        vx_ = vx;
        vy_ = vy;
        useCursorPos_ = useCursorPos;
        vw_ = vw > 0 ? vw : 1;
        vh_ = vh > 0 ? vh : 1;
        lastX_ = lastY_ = -1;
    }
    // px relative to the virtual desktop's top-left. skipped when it lands on the same input unit as last time.
    bool move(double px, double py);
    void action(const Action& a, bool down);
    bool flush();
    bool retry_releases();
    void forget_position() { lastX_ = lastY_ = -1; }

private:
    // One logical key may be held by several bindings at once.
    static constexpr unsigned kCodes = 262;
    uint8_t holds_[kCodes]{};
    bool delivered_[kCodes]{};
    INPUT retry_[kCodes]{};
    std::atomic<unsigned> retries_{0};
    std::mutex retryMu_;
    static constexpr UINT kCap = 24;
    int tags_[kCap]{};
    void push(const INPUT& in, int tag = 0) {
        // a full queue goes out first: dropping an event here could leave a key held (letting go of many
        // multi-key bindings at once is more than kCap events)
        if (n_ == kCap) flush();
        tags_[n_] = tag;
        q_[n_++] = in;
    }
    INPUT q_[kCap]{};
    UINT n_ = 0;
    int vw_ = 1, vh_ = 1, vx_ = 0, vy_ = 0;
    bool useCursorPos_ = false;
    int lastX_ = -1, lastY_ = -1;
};

} // namespace nib
