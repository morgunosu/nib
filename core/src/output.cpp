#include "output.h"
#include <cmath>
#include <limits>

namespace nib {

bool Screen::operator==(const Screen& o) const {
    if (vx != o.vx || vy != o.vy || vw != o.vw || vh != o.vh || monitors.size() != o.monitors.size()) return false;
    for (size_t i = 0; i < monitors.size(); i++) {
        const auto &a = monitors[i], &b = o.monitors[i];
        if (a.x != b.x || a.y != b.y || a.w != b.w || a.h != b.h || a.primary != b.primary) return false;
    }
    return true;
}

static BOOL CALLBACK enum_mon(HMONITOR m, HDC, LPRECT, LPARAM user) {
    auto* s = reinterpret_cast<Screen*>(user);
    MONITORINFO mi{};
    mi.cbSize = sizeof mi;
    if (GetMonitorInfoW(m, &mi)) {
        Monitor mon;
        mon.x = mi.rcMonitor.left - s->vx;
        mon.y = mi.rcMonitor.top - s->vy;
        mon.w = mi.rcMonitor.right - mi.rcMonitor.left;
        mon.h = mi.rcMonitor.bottom - mi.rcMonitor.top;
        mon.primary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
        s->monitors.push_back(mon);
    }
    return TRUE;
}

Screen screen_query() {
    Screen s;
    s.vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
    s.vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
    s.vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
    s.vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
    EnumDisplayMonitors(nullptr, nullptr, enum_mon, reinterpret_cast<LPARAM>(&s));
    return s;
}

bool Output::move(double px, double py) {
    // same normalisation as OpenTabletDriver: virtual desktop -> 0..65535
    if (vw_ <= 0 || vh_ <= 0) return false;
    const double x = px * 65535.0 / vw_, y = py * 65535.0 / vh_;
    constexpr double bound = std::numeric_limits<int>::max();
    if (!(x >= -bound && x <= bound && y >= -bound && y <= bound)) return false;
    const int nx = int(x), ny = int(y);
    if (nx == lastX_ && ny == lastY_) return false;
    lastX_ = nx;
    lastY_ = ny;
    INPUT in{};
    in.type = INPUT_MOUSE;
    in.mi.dx = nx;
    in.mi.dy = ny;
    in.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
    push(in);
    return true;
}

void Output::action(const Action& a, bool down) {
    if (a.kind == ActKind::mouse) {
        INPUT in{};
        in.type = INPUT_MOUSE;
        switch (a.mouse) {
        case 1: in.mi.dwFlags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
        case 2: in.mi.dwFlags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
        case 3: in.mi.dwFlags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
        case 4:
        case 5:
            in.mi.dwFlags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
            in.mi.mouseData = a.mouse == 4 ? XBUTTON1 : XBUTTON2;
            break;
        default: return;
        }
        const int code = 256 + a.mouse;
        auto& count = holds_[code];
        if (down ? count++ == 0 : (count && --count == 0)) push(in, down ? code : -code);
    } else if (a.kind == ActKind::key) {
        // scan codes: games reading raw input see a real key, independent of the keyboard layout
        for (int k = 0; k < a.nkeys; k++) {
            const uint8_t vk = a.vk[down ? k : a.nkeys - 1 - k];
            if (!vk) continue;
            auto& count = holds_[vk];
            if (down ? count++ != 0 : (!count || --count != 0)) continue;
            const UINT sc = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX);
            INPUT in{};
            in.type = INPUT_KEYBOARD;
            in.ki.wVk = vk;
            in.ki.wScan = WORD(sc & 0xFF);
            in.ki.dwFlags = KEYEVENTF_SCANCODE | ((sc & 0xFF00) == 0xE000 ? KEYEVENTF_EXTENDEDKEY : 0) |
                            (down ? 0 : KEYEVENTF_KEYUP);
            push(in, down ? vk : -int(vk));
        }
    }
}

bool Output::retry_releases() {
    // Only retry releases of presses Windows accepted. An old release must
    // precede a new press of the same key. Never replay a click or a move.
    if (!retries_.load(std::memory_order_acquire)) return true;
    std::lock_guard lk(retryMu_);
    const UINT count = retries_.load(std::memory_order_relaxed);
    if (!count) return true;
    const UINT done = SendInput(count, retry_, sizeof(INPUT));
    if (done != count) {
        memmove(retry_, retry_ + done, (count - done) * sizeof(INPUT));
        failedBatches.fetch_add(1, std::memory_order_relaxed);
    }
    retries_.store(count - done, std::memory_order_release);
    return done == count;
}

bool Output::flush() {
    const bool ready = retry_releases();
    if (n_ == 0) return false;
    // A rejected move never reached the cursor. Do not suppress the next identical target.
    // Retrying a whole batch could duplicate keys or clicks.
    UINT done = 0;
    if (ready) {
        const auto& first = q_[0];
        if (useCursorPos_ && n_ == 1 && first.type == INPUT_MOUSE && (first.mi.dwFlags & MOUSEEVENTF_MOVE)) {
            // Match the pixel selected by absolute SendInput, including negative monitor origins.
            const int64_t x = vx_ + ((int64_t(first.mi.dx) * vw_) >> 16);
            const int64_t y = vy_ + ((int64_t(first.mi.dy) * vh_) >> 16);
            if (x >= INT_MIN && x <= INT_MAX && y >= INT_MIN && y <= INT_MAX)
                done = SetCursorPos(int(x), int(y)) ? 1u : 0u;
        } else {
            done = SendInput(n_, q_, sizeof(INPUT));
        }
    }
    const bool sent = done == n_;
    for (UINT i = 0; i < n_; ++i) {
        const int tag = tags_[i];
        if (tag > 0 && i < done) delivered_[tag] = true;
        if (tag < 0 && delivered_[-tag]) {
            if (i >= done) {
                std::lock_guard lk(retryMu_);
                const auto count = retries_.load(std::memory_order_relaxed);
                retry_[count] = q_[i];
                retries_.store(count + 1, std::memory_order_release);
            }
            delivered_[-tag] = false;
        }
    }
    if (!sent) {
        failedBatches.fetch_add(1, std::memory_order_relaxed);
        forget_position();
    }
    n_ = 0;
    return sent;
}

} // namespace nib
