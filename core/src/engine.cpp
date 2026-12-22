#include "engine.h"
#include "resample.h"

#include <avrt.h>
#include <cfgmgr32.h>
#include <timeapi.h>

#include <algorithm>
#include <cmath>
#include <map>
#include <regex>
#include <unordered_map>

#include "log.h"

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

namespace nib {

void Engine::capture_stop() {
    int state = capture_.load(std::memory_order_acquire);
    while (state != 0) {
        if (state == 1 && capture_.compare_exchange_strong(state, 0, std::memory_order_acq_rel)) break;
        state = capture_.load(std::memory_order_acquire);
    }
}

void Engine::capture_start() {
    capture_stop();
    samples_.clear();
    traceProfile_ = profile();
    samples_.reserve(4096);
    captureEnd_ = qpc() + 4 * qpf();
    capture_.store(1, std::memory_order_release);
}

void Engine::sample(int64_t t, double x, double y, int band) {
    int armed = 1;
    if (!capture_.compare_exchange_strong(armed, 2, std::memory_order_acquire)) return;
    if (t <= captureEnd_ && t >= captureEnd_ - 4 * qpf() && samples_.size() < 4096)
        samples_.push_back({t, x, y, noise_.sigma_or(band, 0.03)});
    capture_.store(t >= captureEnd_ || samples_.size() == 4096 ? 0 : 1, std::memory_order_release);
}

std::string Engine::capture_result() {
    capture_stop();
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

Engine::Engine() {
    stopEv_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    rescanEv_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    arrivalEv_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    asyncWake_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    screen_ = screen_query();
    buf_.resize(64);
}

Engine::~Engine() {
    stop();
    CloseHandle(stopEv_);
    CloseHandle(rescanEv_);
    CloseHandle(arrivalEv_);
    CloseHandle(asyncWake_);
}

// runs on a system thread pool thread: only wake the reader
static DWORD CALLBACK on_hid_arrival(HCMNOTIFICATION, PVOID ctx, CM_NOTIFY_ACTION action, PCM_NOTIFY_EVENT_DATA, DWORD) {
    if (action == CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL) SetEvent(static_cast<HANDLE>(ctx));
    return ERROR_SUCCESS;
}

void Engine::start() {
    ResetEvent(stopEv_);
    // no tablet: sleep until windows reports a new hid device instead of scanning the bus every second
    CM_NOTIFY_FILTER filter{};
    filter.cbSize = sizeof filter;
    filter.FilterType = CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE;
    filter.u.DeviceInterface.ClassGuid = hid_class_guid();
    HCMNOTIFICATION h = nullptr;
    if (CM_Register_Notification(&filter, arrivalEv_, on_hid_arrival, &h) == CR_SUCCESS) devNotify_ = h;
    else LOGW("hid", "no device notifications, looking for the tablet every 1.5 s instead");
    th_ = std::thread([this] { run(); });
    asyncTh_ = std::thread([this] { async_run(); });
}

void Engine::stop() {
    if (!th_.joinable()) return;
    if (devNotify_) {
        CM_Unregister_Notification(static_cast<HCMNOTIFICATION>(devNotify_));
        devNotify_ = nullptr;
    }
    SetEvent(stopEv_);
    th_.join();
    if (asyncTh_.joinable()) asyncTh_.join();
}

void Engine::rescan() { SetEvent(rescanEv_); }

Profile Engine::profile() const {
    std::lock_guard lk(mu_);
    return profile_;
}

bool Engine::profile_saved() const {
    std::lock_guard lk(mu_);
    return saved_;
}

void Engine::set_profile(const Profile& p) {
    {
        std::lock_guard lk(mu_);
        profile_ = p;
        preview_.reset();
    }
    dirty_.store(true, std::memory_order_release);
}

void Engine::preview(std::optional<Profile> p) {
    std::lock_guard lk(mu_);
    if (!p && !preview_) return;
    preview_ = std::move(p);
    dirty_.store(true, std::memory_order_release);
}

std::wstring Engine::profile_path(const TabletSpec& d) const {
    return config_dir() + L"\\tablets\\" + widen(d.name) + L".conf";
}

bool Engine::save() {
    const TabletSpec* d = device();
    if (!d) return false;
    std::string text;
    {
        std::lock_guard lk(mu_);
        text = profile_to_text(profile_, d->name);
    }
    auto path = profile_path(*d);
    auto tmp = path + L".tmp";
    FILE* f = _wfopen(tmp.c_str(), L"wb");
    if (!f) {
        LOGE("conf", "cannot write %s", narrow(path).c_str());
        return false;
    }
    fwrite(text.data(), 1, text.size(), f);
    fclose(f);
    if (!MoveFileExW(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING)) {
        LOGE("conf", "cannot replace %s (%lu)", narrow(path).c_str(), GetLastError());
        return false;
    }
    {
        std::lock_guard lk(mu_);
        saved_ = true;
    }
    LOGI("conf", "saved %s", narrow(path).c_str());
    return true;
}

bool Engine::reload() {
    const TabletSpec* d = device();
    if (!d) return false;
    Screen s = screen();
    Profile p = profile_default(*d, s.vw, s.vh);
    bool saved = false;
    FILE* f = _wfopen(profile_path(*d).c_str(), L"rb");
    if (f) {
        std::string text;
        char b[4096];
        size_t n;
        while ((n = fread(b, 1, sizeof b, f)) > 0) text.append(b, n);
        fclose(f);
        std::string warn;
        profile_from_text(text, p, warn);
        if (!warn.empty()) LOGW("conf", "%s: %s", d->name, warn.c_str());
        saved = true;
    }
    {
        std::lock_guard lk(mu_);
        profile_ = p;
        preview_.reset();
        saved_ = saved;
    }
    dirty_.store(true, std::memory_order_release);
    LOGI("conf", "%s profile for %s", saved ? "loaded" : "default", d->name);
    return true;
}

Screen Engine::screen() const {
    std::lock_guard lk(mu_);
    return screen_;
}

bool Engine::refresh_screen() {
    Screen s = screen_query();
    {
        std::lock_guard lk(mu_);
        if (s == screen_) return false;
        screen_ = s;
    }
    LOGI("screen", "desktop is now %dx%d (%zu monitors)", s.vw, s.vh, s.monitors.size());
    dirty_.store(true, std::memory_order_release);
    return true;
}

// ---------------------------------------------------------------------------------------------- threads

static void boost_thread(const char* what) {
    // MMCSS "Games": the scheduler treats the thread like a game's render thread
    DWORD idx = 0;
    if (HANDLE h = AvSetMmThreadCharacteristicsW(L"Games", &idx)) {
        AvSetMmThreadPriority(h, AVRT_PRIORITY_HIGH);
        LOGI("core", "%s thread registered with MMCSS (Games, high)", what);
    } else {
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL);
        LOGW("core", "MMCSS unavailable (%lu), %s thread uses time-critical priority", GetLastError(), what);
    }
}

void Engine::run() {
    boost_thread("reader");
    int quick = 0;  // fast retries after a device appeared: its interfaces come up one by one
    for (;;) {
        if (!hid_.is_open()) {
            if (!try_open()) {
                HANDLE w[3] = {stopEv_, rescanEv_, arrivalEv_};
                const DWORD wait = quick > 0 ? 1000 : devNotify_ ? 30000 : 1500;  // 30 s: only a fallback
                const DWORD r = WaitForMultipleObjects(3, w, FALSE, wait);
                if (r == WAIT_OBJECT_0) break;
                if (r == WAIT_OBJECT_0 + 2) quick = 3;
                else if (quick > 0) quick--;
                continue;
            }
            quick = 0;
        }
        const int n = hid_.read(buf_.data(), uint32_t(buf_.size()), stopEv_, rescanEv_);
        const int64_t t = qpc();
        if (n == 0) {
            if (WaitForSingleObject(stopEv_, 0) == WAIT_OBJECT_0) break;
            LOGI("hid", "rescan requested");
            close_device();
            continue;
        }
        if (n < 0) {
            LOGW("hid", "%s disconnected (%lu)", spec_ ? spec_->name : "tablet", GetLastError());
            close_device();
            continue;
        }
        process(buf_.data(), n, t);
    }
    close_device();
}

// ---------------------------------------------------------------------------------------------- detection

static bool regex_search_cached(const std::string& s, const char* pattern) {
    static std::unordered_map<const char*, std::regex> cache;
    static std::unordered_map<const char*, bool> broken;
    if (broken.count(pattern)) return false;
    auto it = cache.find(pattern);
    if (it == cache.end()) {
        try {
            it = cache.emplace(pattern, std::regex(pattern, std::regex::ECMAScript)).first;
        } catch (const std::regex_error&) {
            broken[pattern] = true;
            LOGW("hid", "unsupported device string pattern %s", pattern);
            return false;
        }
    }
    return std::regex_search(s, it->second);
}

bool Engine::try_open() {
    static const std::vector<uint16_t> vids = [] {
        std::vector<uint16_t> v;
        for (size_t i = 0; i < kTabletCount; i++)
            for (int k = 0; k < kTablets[i].nIds; k++)
                if (std::find(v.begin(), v.end(), kTablets[i].ids[k].vid) == v.end()) v.push_back(kTablets[i].ids[k].vid);
        return v;
    }();

    auto all = hid_enumerate(vids);
    if (all.empty()) return false;

    std::map<std::pair<std::wstring, int>, std::pair<bool, std::string>> strings;  // (path, index) -> read ok, value
    auto matches_strings = [&](const HidInfo& info, const Identifier& id) {
        for (int i = 0; i < id.nStrings; i++) {
            auto key = std::make_pair(info.path, int(id.strings[i].index));
            auto it = strings.find(key);
            if (it == strings.end()) {
                std::string s;
                bool ok = hid_get_string(info, id.strings[i].index, s);
                it = strings.emplace(key, std::make_pair(ok, s)).first;
            }
            if (!it->second.first || !regex_search_cached(it->second.second, id.strings[i].pattern)) return false;
        }
        return true;
    };

    // identifiers that check device strings first: on shared vendor/product ids they are the precise ones
    for (int pass = 0; pass < 2; pass++)
        for (size_t ti = 0; ti < kTabletCount; ti++) {
            const TabletSpec& t = kTablets[ti];
            for (int k = 0; k < t.nIds; k++) {
                const Identifier& id = t.ids[k];
                if ((id.nStrings > 0) != (pass == 0)) continue;
                for (const auto& info : all) {
                    if (info.vid != id.vid || info.pid != id.pid) continue;
                    if (id.inLen >= 0 && info.inLen != id.inLen) continue;
                    if (id.outLen >= 0 && info.outLen != id.outLen) continue;
                    if (id.iface >= 0 && info.iface != id.iface) continue;
                    if (!matches_strings(info, id)) continue;
                    if (open_and_init(info, t, id, all)) return true;
                }
            }
        }
    return false;
}

bool Engine::open_and_init(const HidInfo& info, const TabletSpec& t, const Identifier& id, const std::vector<HidInfo>& all) {
    LOGI("hid", "found %s (%04x:%04x, %s, report %u bytes, interface %d)", t.name, info.vid, info.pid, parser_name(id.parser),
         info.inLen, info.iface);
    if (!hid_.open(info)) return false;

    // same order as OpenTabletDriver: string reads, feature reports, output reports
    for (int i = 0; i < id.nInitStrings; i++) {
        std::string s;
        hid_.get_string(id.initStrings[i], s);
    }
    for (int i = 0; i < id.nFeature; i++) {
        if (t.featureDelayMs) Sleep(t.featureDelayMs);
        const Bytes& b = id.feature[i];
        bool ok = hid_.set_feature(b.data, b.len);
        if (!ok)  // some revisions take it on a sibling collection
            for (const auto& other : all)
                if (other.vid == info.vid && other.pid == info.pid && other.path != info.path && other.featLen &&
                    hid_send_feature(other, b.data, b.len)) {
                    ok = true;
                    break;
                }
        if (ok) LOGI("hid", "feature report %d/%d sent (%u bytes)", i + 1, id.nFeature, b.len);
        else LOGW("hid", "feature report %d/%d failed (%lu)", i + 1, id.nFeature, GetLastError());
    }
    for (int i = 0; i < id.nOutput; i++) {
        const Bytes& b = id.output[i];
        if (hid_.write_output(b.data, b.len)) LOGI("hid", "output report %d/%d sent", i + 1, id.nOutput);
        else LOGW("hid", "output report %d/%d failed (%lu)", i + 1, id.nOutput, GetLastError());
    }

    // A reconnect of the same model keeps the session. Different tablets
    // have unrelated physical coordinates, even if their sizes happen to match.
    if (heatDevice_ != &t) {
        reset_heat();
        heatDevice_ = &t;
    }
    spec_ = &t;
    id_ = &id;
    pstate_ = ParserState{};
    buf_.assign(std::max<size_t>(64, info.inLen), 0);
    if (!t.verified) LOGW("hid", "%s: supported through OpenTabletDriver's data, not tested with nib on real hardware yet", t.name);
    load_noise(t);
    dev_.store(&t, std::memory_order_release);
    ident_.store(&id, std::memory_order_release);
    lastReport_ = 0;
    reload();
    dirty_.store(false, std::memory_order_relaxed);
    pickup_settings();
    if (on_change) on_change();
    return true;
}

void Engine::close_device() {
    if (!hid_.is_open() && !spec_) return;
    asyncOn_.store(false, std::memory_order_release);
    lastPen_.store(0, std::memory_order_seq_cst);
    reportMsAvg_.store(0, std::memory_order_relaxed);
    release_all();
    out_.flush();
    save_noise();
    hid_.close();
    filt_.reset();
    spec_ = nullptr;
    id_ = nullptr;
    dev_.store(nullptr, std::memory_order_release);
    ident_.store(nullptr, std::memory_order_release);
    if (on_change) on_change();
}

// ---------------------------------------------------------------------------------------------- settings

static bool same_action(const Action& a, const Action& b) {
    return a.kind == b.kind && a.mouse == b.mouse && a.nkeys == b.nkeys && memcmp(a.vk, b.vk, sizeof a.vk) == 0;
}

static bool same_bindings(const Profile& a, const Profile& b) {
    if (!same_action(a.tip, b.tip) || !same_action(a.eraser, b.eraser)) return false;
    for (int i = 0; i < kMaxPen; i++)
        if (!same_action(a.pen[i], b.pen[i])) return false;
    for (int i = 0; i < kMaxAux; i++)
        if (!same_action(a.aux[i], b.aux[i])) return false;
    return true;
}

void Engine::pickup_settings() {
    Profile next;
    Screen s;
    {
        std::lock_guard lk(mu_);
        next = preview_ ? *preview_ : profile_;
        s = screen_;
    }
    // held buttons are let go with the old bindings, so nothing stays held. only when a binding changed: a new area or
    // filter while the pen is down (dragging in nib's window, a lab round) must not lift the tip
    if (!same_bindings(live_, next)) release_all();
    live_ = next;
    dcClock_ = {};
    if (spec_) map_.build(live_, spec_->widthMm, spec_->heightMm, spec_->maxX, spec_->maxY);
    filt_.configure(live_);
    rf_.reset(); // start the new profile on the pen
    rf_.configure(live_.rfOuter, live_.rfInner, live_.rfSmoothing, live_.rfKnee, live_.rfLeak);
    out_.set_screen(s.vw, s.vh);

    {
        std::lock_guard lk(asyncMu_);
        asyncCfg_.devocub = live_.dcOn;
        asyncCfg_.resample = live_.rsOn && !live_.dcOn;
        asyncCfg_.hz = live_.dcOn ? live_.dcHz : live_.rsHz;
        asyncCfg_.predict = live_.rsPredict;
        asyncCfg_.immediate = asyncCfg_.resample && live_.rsImmediate;
        asyncCfg_.map = map_;
        asyncCfg_.vw = s.vw;
        asyncCfg_.vh = s.vh;
    }
    measureStart_.store(head_.load(std::memory_order_relaxed), std::memory_order_release);
    {
        std::lock_guard lk(outputMu_);
        asyncVer_.fetch_add(1, std::memory_order_release);
        dc_.configure(float(live_.dcLatency), float(live_.dcHz), float(live_.dcStrength), float(live_.dcMultiplier),
                      float(live_.dcOffsetX), float(live_.dcOffsetY), live_.dcPredict, float(live_.dcPStrength),
                      float(live_.dcPSharpness), float(live_.dcPOffsetX), float(live_.dcPOffsetY));
        predictionBudget_ = {};
        immediateOut_.set_screen(s.vw, s.vh);
    }
    asyncOn_.store(live_.dcOn || live_.rsOn, std::memory_order_release);
    SetEvent(asyncWake_);
}

void Engine::release_pen() {
    if (tipDown_) out_.action(tipIsEraser_ ? live_.eraser : live_.tip, false);
    for (int i = 0; i < kMaxPen; i++)
        if (penDown_ & (1u << i)) out_.action(live_.pen[i], false);
    tipDown_ = false;
    penDown_ = 0;
}

void Engine::release_all() {
    release_pen();
    for (int i = 0; i < kMaxAux; i++)
        if (auxDown_ & (1u << i)) out_.action(live_.aux[i], false);
    auxDown_ = 0;
}

// ---------------------------------------------------------------------------------------------- per report

void Engine::sent(uint32_t id, int64_t t) {
    const auto elapsed = std::clamp<int64_t>(qpc() - t, 0, UINT32_MAX - 2);
    uint64_t pending = uint64_t(id) << 32;
    const auto value = pending | (uint64_t(elapsed) + 1);
    latency_[id % kRing].compare_exchange_strong(pending, value, std::memory_order_relaxed);
}

void Engine::process(const uint8_t* buf, int n, int64_t t) {
    if (!spec_) return;
    if (dirty_.load(std::memory_order_acquire)) {
        dirty_.store(false, std::memory_order_relaxed);
        pickup_settings();
    }
    if (resetNoise_.load(std::memory_order_acquire)) {
        resetNoise_.store(false, std::memory_order_relaxed);
        noise_.reset();
        filt_.reset();
    }
    if (resetHeat_.load(std::memory_order_acquire)) {
        for (auto& row : heat_) for (auto& cell : row) cell.store(0, std::memory_order_relaxed);
        trailHead_.store(0, std::memory_order_release);
        trailX_ = trailY_ = 0;
        trailN_ = 0;
        lastHeat_ = trailTicks_ = 0;
        heatTicks_.store(0, std::memory_order_relaxed);
        // Until all counters are clear, the pipe sees an empty session even with the pen away.
        resetHeat_.store(false, std::memory_order_release);
    }

    Report r;
    if (!parse(id_->parser, buf, size_t(n), pstate_, r)) return;

    const bool debug = debug_.load(std::memory_order_relaxed);
    bool moved = false;
    uint32_t h = head_.load(std::memory_order_relaxed);
    double rawX = 0, rawY = 0;
    int band = 0;
    double dtMs = 0;
    if (r.pen || r.oor) {
        dtMs = lastReport_ ? ticks_to_ms(t - lastReport_) : 0;
        lastReport_ = t;
        latency_[h % kRing].store((uint64_t(h) << 32) | (debug && r.pen ? 0u : UINT32_MAX), std::memory_order_relaxed);
        ring_[h % kRing].store(t, std::memory_order_relaxed);
        head_.store(h + 1, std::memory_order_release);
        total_.store(total_.load(std::memory_order_relaxed) + 1, std::memory_order_relaxed);
    }
    if (r.oor) {
        noise_.reset_history();
        release_pen();
        out_.forget_position();  // a mouse can move the cursor while the pen is away
        filt_.reset();
        rf_.reset();
        // the pen left: the output-rate stage stops now instead of coasting on for another report interval
        // (opentabletdriver's async filters also emit nothing after an out-of-range report)
        lastPen_.store(0, std::memory_order_seq_cst);
    }

    if (r.pen) {
        // what the output-rate stage uses to decide the pen is still there (OTD: PenIsInRange)
        const int64_t prev = lastPen_.load(std::memory_order_relaxed);  // only this thread writes it
        const float d = prev ? float(ticks_to_ms(t - prev)) : 0.f;
        if (prev) {
            const float avg = reportMsAvg_.load(std::memory_order_relaxed);
            if (d > 0 && d < NoiseModel::kPauseMs)
                reportMsAvg_.store(avg == 0 ? d : avg + (d - avg) * 0.1f, std::memory_order_relaxed);
            if (d >= NoiseModel::kPauseMs) {
                // Some devices stop sending without an out-of-range packet.
                // Do not smooth or pull from a previous stroke.
                out_.forget_position();
                filt_.reset();
                rf_.reset();
            }
        }

        double mx, my, px, py;
        map_.to_mm(r.x, r.y, mx, my);

        rawX = mx;
        rawY = my;
        band = NoiseModel::bucket(uint16_t(std::min<uint32_t>(r.pressure, 0xFFFF)),
                                  uint8_t(r.hasProx ? std::min<uint32_t>(r.hover, 255) : 0));
        // Quiet needs this sample's updated estimate. All other modes can
        // finish learning after the cursor and buttons have been sent.
        if (filt_.qOn) noise_.feed(mx, my, band, dtMs);

        if (playing_.load(std::memory_order_relaxed)) {
            // Drift windows count only continuous in-game pen time.
            if (prev && prev == lastHeat_ && d > 0 && d < NoiseModel::kPauseMs) {
                trailTicks_ += t - prev;
                // Single writer. No locked increment on the report path.
                heatTicks_.store(heatTicks_.load(std::memory_order_relaxed) + (t - prev), std::memory_order_relaxed);
            }
            lastHeat_ = t;
            if (trailTicks_ >= 10 * qpf()) {
                if (trailN_ > 0) {
                    const uint32_t th = trailHead_.load(std::memory_order_relaxed);
                    auto& point = trail_[th % kTrail];
                    point.x.store(float(trailX_ / trailN_), std::memory_order_relaxed);
                    point.y.store(float(trailY_ / trailN_), std::memory_order_relaxed);
                    point.n.store(trailN_, std::memory_order_relaxed);
                    trailHead_.store(th + 1, std::memory_order_release);
                }
                trailTicks_ = 0;
                trailX_ = trailY_ = 0;
                trailN_ = 0;
            }
            trailX_ += mx;
            trailY_ += my;
            trailN_++;
            if (const int cx = int(mx), cy = int(my); cx >= 0 && cy >= 0 && cx < kHeatW && cy < kHeatH) {
                auto& cell = heat_[cy][cx];
                cell.store(cell.load(std::memory_order_relaxed) + 1, std::memory_order_relaxed);
            }
        } else lastHeat_ = 0;

        if (filt_.any()) filt_.apply(mx, my, t, filt_.qOn ? noise_.sigma_or(band, 0.03) : 0.03);
        if (live_.rfOn) {
            float fx = float(mx), fy = float(my);
            rf_.filter(fx, fy, ticks_to_ms(t));
            mx = fx;
            my = fy;
        }

        // A tablet running at the configured Devocub rate is itself the clock.
        // Keep one filter state across transitions. Only the timer or the
        // reader may advance it, never both for the same report.
        const bool wasClocked = dcClock_.matched;
        const bool clocked = live_.dcOn && dcClock_.observe(d, 1000.0 / live_.dcHz);
        if (clocked) {
            std::lock_guard gate(outputMu_);
            if (!wasClocked) {
                asyncOn_.store(false, std::memory_order_release);
                out_.forget_position();
            }
            float ox, oy;
            dc_.consume(float(mx), float(my));
            dc_.tick(ox, oy);
            mx = ox;
            my = oy;
            outTicks_.fetch_add(1, std::memory_order_relaxed);
        }
        const bool async = !clocked && (live_.rsOn || live_.dcOn);
        const bool immediate = async && live_.rsOn && live_.rsImmediate && !live_.dcOn;
        if (async) {
            // Publish the newest sample for the timer. Immediate mode also
            // delivers every real position here, before another can replace it.
            tgtSeq_.fetch_add(1, std::memory_order_acq_rel);
            tgtX_.store(float(mx), std::memory_order_relaxed);
            tgtY_.store(float(my), std::memory_order_relaxed);
            tgtT_.store(t, std::memory_order_relaxed);
            tgtId_.store(h, std::memory_order_relaxed);
            tgtVer_.store(asyncVer_.load(std::memory_order_relaxed), std::memory_order_relaxed);
            // A quick lift and return may happen entirely between two output ticks.
            if (!prev || d >= NoiseModel::kPauseMs)
                tgtStroke_.store(t, std::memory_order_relaxed);
            tgtSeq_.fetch_add(1, std::memory_order_release);
        }
        bool wakePrediction = false;
        if (immediate) {
            std::lock_guard lk(outputMu_);
            // Complete publication before entering SendInput. Otherwise the
            // prediction thread sees a new target with an old timestamp and
            // spins for the entire system call. It cannot emit until unlock.
            lastPen_.store(t, std::memory_order_seq_cst);
            if (!prev || d >= NoiseModel::kPauseMs) immediateOut_.forget_position();
            if (map_.to_px(float(mx), float(my), px, py) && immediateOut_.move(px, py) && immediateOut_.flush()) {
                if (debug) sent(h, t);
            }
            const auto period = int64_t(reportMsAvg_.load(std::memory_order_relaxed) * qpf() / 1000.0);
            predictionBudget_.readerDone(qpc(), t, period, qpf());
            const auto tick = int64_t(qpf() / std::max(50.0, live_.rsHz));
            wakePrediction = live_.rsPredict > 0 && predictionBudget_.schedule(t, period, tick);
            // Park the timer as well as suppressing its sends. Only a
            // subsequent eligible report can rearm it after a slow flush.
            asyncOn_.store(wakePrediction, std::memory_order_release);
        }
        // Publish the timestamp after the target. Pair with the idle flag and recheck in async_run.
        if (async) {
            if (!immediate) lastPen_.store(t, std::memory_order_seq_cst);
            // Publish the new target before rearming the timer.
            if (wasClocked) asyncOn_.store(true, std::memory_order_release);
            if (immediate ? wakePrediction : (wasClocked || asyncIdle_.load(std::memory_order_seq_cst))) SetEvent(asyncWake_);
        } else {
            lastPen_.store(t, std::memory_order_relaxed);
            if (map_.to_px(mx, my, px, py)) moved = out_.move(px, py);
        }

        const bool tip = double(r.pressure) > live_.tipThreshold / 100.0 * double(spec_->maxPressure);
        if (tip != tipDown_) {
            if (tip) tipIsEraser_ = r.eraser;
            out_.action(tipIsEraser_ ? live_.eraser : live_.tip, tip);
            tipDown_ = tip;
        }
        const uint8_t changed = uint8_t(r.buttons ^ penDown_);
        if (changed) {
            for (int i = 0; i < kMaxPen; i++)
                if (changed & (1u << i)) out_.action(live_.pen[i], (r.buttons >> i) & 1);
            penDown_ = r.buttons;
        }
    }

    if (r.aux) {
        const uint32_t mask = r.nAux >= 32 ? 0xFFFFFFFFu : ((1u << r.nAux) - 1);
        const uint32_t now = r.auxBits & mask & ((1u << kMaxAux) - 1);
        const uint32_t changed = now ^ auxDown_;
        if (changed) {
            for (int i = 0; i < kMaxAux; i++)
                if (changed & (1u << i)) out_.action(live_.aux[i], (now >> i) & 1);
            auxDown_ = now;
        }
    }

    if (out_.flush() && moved && debug) sent(h, t);
    if (r.pen) {
        if (!filt_.qOn) noise_.feed(rawX, rawY, band, dtMs);
        noiseBand_.store(band, std::memory_order_relaxed);
        if (capture_.load(std::memory_order_relaxed) == 1) sample(t, rawX, rawY, band);
    }
    if (r.pen || r.oor) cost_[h % kRing].store(uint32_t(qpc() - t), std::memory_order_relaxed);

    if (debug) {
        if (r.pen || r.oor) snap_.r = r;
        snap_.aux = auxDown_;
        snap_.rawLen = uint8_t(std::min<int>(n, sizeof snap_.raw));
        memcpy(snap_.raw, buf, snap_.rawLen);
        uint64_t words[kWords]{};
        memcpy(words, &snap_, sizeof snap_);
        snapSeq_.fetch_add(1, std::memory_order_acq_rel);
        for (size_t i = 0; i < kWords; i++) snapWords_[i].store(words[i], std::memory_order_relaxed);
        snapSeq_.fetch_add(1, std::memory_order_release);
    }
}

// ---------------------------------------------------------------------------------------------- output-rate stage

void Engine::async_run() {
    boost_thread("output");
    HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    const bool coarse = !timer;
    if (coarse) {
        timer = CreateWaitableTimerW(nullptr, FALSE, nullptr);
        timeBeginPeriod(1);
        LOGW("core", "high resolution timer unavailable, using 1 ms timer resolution");
    }

    AsyncCfg cfg;
    uint32_t cfgVer = ~0u, seen = 0, reportId = 0;
    Motion motion;
    bool recorded = false;
    Output out;
    bool primed = false;
    float lastX = 0, lastY = 0, velX = 0, velY = 0;
    int64_t lastT = 0, next = 0, lastStroke = 0;

    for (;;) {
        if (WaitForSingleObject(stopEv_, 0) == WAIT_OBJECT_0) break;

        const uint32_t ver = asyncVer_.load(std::memory_order_acquire);
        if (ver != cfgVer) {
            std::lock_guard lk(asyncMu_);
            cfg = asyncCfg_;
            cfgVer = ver;
            out.set_screen(cfg.vw, cfg.vh);
            motion = {};
            next = 0;
            primed = false;
        }

        const int64_t now = qpc();
        const int64_t lp = lastPen_.load(std::memory_order_seq_cst);
        const float avg = reportMsAvg_.load(std::memory_order_relaxed);
        // A single report may have no successor and no out-of-range notification.
        const double timeoutMs = avg > 0 ? std::max(3.0f, avg * 1.5f) : NoiseModel::kPauseMs;
        const bool penIn = lp && ticks_to_ms(now - lp) < timeoutMs;
        if (!asyncOn_.load(std::memory_order_acquire) || !penIn) {
            primed = false;
            if (cfg.devocub && !penIn) {
                std::lock_guard gate(outputMu_);
                if (asyncOn_.load(std::memory_order_acquire) && cfgVer == asyncVer_.load(std::memory_order_acquire) &&
                    lastPen_.load(std::memory_order_acquire) == lp) dc_.reset();
            }
            out.forget_position();
            // Either this recheck sees the report or the reader sees idle and signals the event.
            // The auto-reset event also retains a signal sent just before the wait.
            asyncIdle_.store(true, std::memory_order_seq_cst);
            if (lastPen_.load(std::memory_order_seq_cst) == lp && asyncVer_.load(std::memory_order_acquire) == ver) {
                HANDLE w[2] = {stopEv_, asyncWake_};
                if (WaitForMultipleObjects(2, w, FALSE, INFINITE) == WAIT_FAILED) Sleep(1);
            }
            asyncIdle_.store(false, std::memory_order_release);
            next = 0;
            continue;
        }

        // newest target from the reader thread
        float tx = 0, ty = 0;
        int64_t tt = 0, stroke = 0;
        uint32_t s1 = 0, targetId = 0, targetVer = 0;
        bool got = false;
        for (int tries = 0; tries < 64 && !got; tries++) {
            s1 = tgtSeq_.load(std::memory_order_acquire);
            if (s1 & 1) {
                YieldProcessor();
                continue;
            }
            tx = tgtX_.load(std::memory_order_relaxed);
            ty = tgtY_.load(std::memory_order_relaxed);
            tt = tgtT_.load(std::memory_order_relaxed);
            targetId = tgtId_.load(std::memory_order_relaxed);
            targetVer = tgtVer_.load(std::memory_order_relaxed);
            stroke = tgtStroke_.load(std::memory_order_relaxed);
            std::atomic_thread_fence(std::memory_order_acquire);
            got = tgtSeq_.load(std::memory_order_relaxed) == s1;
        }
        if (!got || targetVer != cfgVer || !tt) {
            Sleep(1);
            continue;
        }
        if (lp != tt) {
            // Eligible reports signal on completion. A parked timer rechecks asyncOn_ after the bounded wait.
            if (cfg.immediate && lastPen_.load(std::memory_order_acquire) != tt)
                WaitForSingleObject(asyncWake_, 1);
            continue;
        }
        std::unique_lock dcGate(outputMu_, std::defer_lock);
        if (cfg.devocub) {
            dcGate.lock();
            if (!asyncOn_.load(std::memory_order_acquire) || asyncVer_.load(std::memory_order_acquire) != ver ||
                tgtSeq_.load(std::memory_order_acquire) != s1) continue;
        }
        const bool fresh = s1 != seen;
        if (fresh) {
            reportId = targetId;
            recorded = false;
            seen = s1;
            if (stroke != lastStroke) {
                primed = false;
                if (cfg.devocub) dc_.reset();
                out.forget_position();
                lastStroke = stroke;
            }
            if (cfg.devocub) dc_.consume(tx, ty);
            if (primed && tt > lastT) {
                const float dt = float(ticks_to_ms(tt - lastT));
                if (cfg.immediate) motion.step(tx - lastX, ty - lastY, dt, avg);
                velX = dt > 0 && dt < 50 ? (tx - lastX) / dt : 0;
                velY = dt > 0 && dt < 50 ? (ty - lastY) / dt : 0;
            } else {
                velX = velY = 0;
                motion = {};
            }
            lastX = tx;
            lastY = ty;
            lastT = tt;
            primed = true;
        }
        if (!primed) {
            if (dcGate.owns_lock()) dcGate.unlock();
            next = 0;
            Sleep(1);
            continue;
        }

        float ox, oy;
        if (cfg.devocub) {
            dc_.tick(ox, oy);
        } else if (cfg.immediate) {
            const float lead = fresh ? 0.f : motion.lead(float(ticks_to_ms(now - lastT)), avg, float(cfg.predict));
            ox = lastX + motion.vx * lead;
            oy = lastY + motion.vy * lead;
        } else {
            // resample: predict = 1 extrapolates (no lag), 0 interpolates (one report of lag)
            const float period = avg > 0 ? avg : 7.5f;
            const float u = std::clamp(float(ticks_to_ms(now - lastT)), 0.0f, period);
            const float k = u + float(cfg.predict - 1.0) * period;
            ox = lastX + velX * k;
            oy = lastY + velY * k;
        }
        double px, py;
        // Serialize only the final prediction with the reader. A busy reader
        // wins: the next report will wake us with a newer target.
        {
            std::unique_lock gate(outputMu_, std::defer_lock);
            if (!cfg.immediate || (!fresh && gate.try_lock())) {
                Output& cursor = cfg.immediate ? immediateOut_ : out;
                // Never let a late prediction overtake a fresh position or a lift.
                if (asyncVer_.load(std::memory_order_acquire) != cfgVer ||
                    lastPen_.load(std::memory_order_acquire) != lastT ||
                    tgtSeq_.load(std::memory_order_acquire) != seen) continue;
                const auto reportTicks = int64_t(avg * qpf() / 1000.0);
                if ((!cfg.immediate || (asyncOn_.load(std::memory_order_acquire) &&
                    predictionBudget_.allows(qpc(), lastT, reportTicks))) &&
                    cfg.map.to_px(ox, oy, px, py)) {
                    const bool moved = cursor.move(px, py);
                    if (cursor.flush() && moved) {
                        if (cfg.immediate) predictionBudget_.complete(qpc(), lastT, reportTicks, qpf());
                        else if (!recorded && debug_.load(std::memory_order_relaxed)) {
                            sent(reportId, lastT);
                            recorded = true;
                        }
                    }
                }
            }
        }
        outTicks_.fetch_add(1, std::memory_order_relaxed);

        if (dcGate.owns_lock()) dcGate.unlock();

        // fixed schedule, so the rate does not drift with processing time
        const int64_t period = int64_t(double(qpf()) / std::max(50.0, cfg.hz));
        next = cfg.immediate ? (fresh ? lastT : next) + period : next ? next + period : now + period;
        const int64_t after = qpc();
        if (after > next + period) next = after + period;
        // Don't compress late Devocub ticks into a burst of synthetic moves.
        if (cfg.devocub && next <= after) next = after + period;
        // No more distinct predictions on this segment. Keep the wake event
        // armed for actual reports but skip redundant sub-millisecond ticks.
        if (cfg.immediate && (motion.trust == 0 || cfg.predict <= 0 ||
            (!fresh && ticks_to_ms(now - lastT) >= avg * 0.5)))
            next = std::max(next, lastT + int64_t(timeoutMs * qpf() / 1000.0) + 1);
        const int64_t wait = next - after;
        if (wait > 0) {
            LARGE_INTEGER due;
            due.QuadPart = -std::max<int64_t>(1, wait * 10000000 / qpf());
            if (!timer || !SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE)) {
                WaitForSingleObject(stopEv_, 1);
            } else if (cfg.immediate) {
                // A report can interrupt the gap timer. Coalesced signals may
                // already be consumed by the current iteration: ignore stale wakes.
                HANDLE w[] = {stopEv_, asyncWake_, timer};
                for (;;) {
                    DWORD rc = WaitForMultipleObjects(3, w, FALSE, 100);
                    if (rc == WAIT_FAILED) Sleep(1);
                    if (rc != WAIT_OBJECT_0 + 1 || tgtSeq_.load(std::memory_order_acquire) != seen ||
                        asyncVer_.load(std::memory_order_acquire) != cfgVer) break;
                }
            } else if (WaitForSingleObject(timer, 100) == WAIT_FAILED) Sleep(1);
        }
    }
    if (timer) CloseHandle(timer);
    if (coarse) timeEndPeriod(1);
}

// ---------------------------------------------------------------------------------------------- readers

Stats Engine::stats() {
    Stats s;
    s.total = total_.load(std::memory_order_relaxed);
    const int64_t now = qpc(), f = qpf();

    // cursor updates of the output-rate stage
    const uint32_t ticks = outTicks_.load(std::memory_order_relaxed);
    if (outTicksAt_ && now > outTicksAt_)
        s.outHz = double(ticks - outTicksPrev_) * double(f) / double(now - outTicksAt_);
    outTicksAt_ = now;
    outTicksPrev_ = ticks;

    const uint32_t h = head_.load(std::memory_order_acquire);
    const uint32_t n = std::min(h, kRing - 64);
    if (debug_.load(std::memory_order_relaxed)) {
        static thread_local std::vector<uint32_t> delays;
        delays.clear();
        const uint32_t count = std::min(n, h - measureStart_.load(std::memory_order_acquire));
        for (uint32_t i = 1; i <= count; ++i) {
            const uint32_t id = h - i;
            if (ring_[id % kRing].load(std::memory_order_relaxed) < now - f) break;
            const auto v = latency_[id % kRing].load(std::memory_order_relaxed);
            if ((v >> 32) != id || uint32_t(v) == UINT32_MAX) continue;
            ++s.measured;
            if (uint32_t(v)) delays.push_back(uint32_t(v) - 1);
        }
        s.sent = uint32_t(delays.size());
        if (s.sent) {
            std::sort(delays.begin(), delays.end());
            auto pct = [&](size_t p) { return delays[(p * delays.size() + 99) / 100 - 1] * 1e6 / double(f); };
            s.send50 = pct(50);
            s.send95 = pct(95);
            s.send99 = pct(99);
        }
    }
    if (n < 2) return s;
    const int64_t newest = ring_[(h - 1) % kRing];
    const bool active = now - newest < f / 4;

    uint64_t costSum = 0;
    uint32_t costMax = 0, costN = 0;
    for (uint32_t i = 1; i < n && i <= 1000; i++) {
        const uint32_t c = cost_[(h - 1 - i) % kRing];
        if (!c) continue;
        costSum += c;
        costMax = std::max(costMax, c);
        costN++;
    }
    if (costN) {
        s.coreAvgUs = double(costSum) / costN * 1e6 / double(f);
        s.coreMaxUs = double(costMax) * 1e6 / double(f);
    }

    static thread_local std::vector<double> iv;
    iv.clear();
    const int64_t windowStart = now - f;
    for (uint32_t i = 1; i < n && iv.size() < 1000; i++) {
        const int64_t a = ring_[(h - 1 - i) % kRing], b = ring_[(h - i) % kRing];
        if (b < windowStart && iv.size() >= 50) break;
        const double ms = ticks_to_ms(b - a);
        if (ms > 0 && ms < 250) iv.push_back(ms);
    }
    if (iv.empty()) return s;

    double sum = 0;
    s.minMs = 1e9;
    for (double v : iv) {
        sum += v;
        s.minMs = std::min(s.minMs, v);
        s.maxMs = std::max(s.maxMs, v);
    }
    s.avgMs = sum / double(iv.size());
    double var = 0;
    for (double v : iv) var += (v - s.avgMs) * (v - s.avgMs);
    s.jitterMs = std::sqrt(var / double(iv.size()));
    std::sort(iv.begin(), iv.end());
    s.p99Ms = iv[(iv.size() * 99 + 99) / 100 - 1];
    s.hz = active && s.avgMs > 0 ? 1000.0 / s.avgMs : 0;
    if (!active) s.outHz = 0;
    peak_ = std::max(peak_, s.hz);
    s.peakHz = peak_;
    return s;
}

bool Engine::pen(PenSnap& out, uint32_t* seq) const {
    for (int tries = 0; tries < 8; tries++) {
        const uint32_t a = snapSeq_.load(std::memory_order_acquire);
        if (a & 1) continue;
        uint64_t words[kWords];
        for (size_t i = 0; i < kWords; i++) words[i] = snapWords_[i].load(std::memory_order_relaxed);
        std::atomic_thread_fence(std::memory_order_acquire);
        if (snapSeq_.load(std::memory_order_relaxed) == a) {
            memcpy(static_cast<void*>(&out), words, sizeof out);
            if (seq) *seq = a;
            return a != 0;
        }
    }
    return false;
}

// ---------------------------------------------------------------------------------------------- noise + heat

NoiseSnap Engine::noise() const {
    NoiseSnap s;
    s.current = noiseBand_.load(std::memory_order_relaxed);
    for (int b = 0; b < NoiseModel::kBuckets; b++) {
        s.samples[b] = noise_.n[b];
        s.sigmaMm[b] = noise_.sigma(b);
    }
    s.quietRadiusMm = filt_.lastQuietRadius.load(std::memory_order_relaxed);
    return s;
}

void Engine::save_noise() {
    // housekeeping (every minute) and the reader (tablet gone) may both call it, and it must never run while
    // load_noise has the model half reset: it would write zeros over the learned file
    std::lock_guard lk(noiseFileMu_);
    const TabletSpec* d = device();
    if (!d) return;
    double total = 0;
    for (int b = 0; b < NoiseModel::kBuckets; b++) total += noise_.n[b];
    if (total == noiseSavedN_) return;  // nothing learned since the last write
    auto path = config_dir() + L"\\tablets\\" + widen(d->name) + L".noise";
    FILE* f = _wfopen(path.c_str(), L"wb");
    if (!f) return;
    fprintf(f, "# nib core sensor noise model: band sum-of-squared-second-differences samples\n");
    for (int b = 0; b < NoiseModel::kBuckets; b++)
        fprintf(f, "%d %.12g %.12g\n", b, noise_.s2[b].load(std::memory_order_relaxed), noise_.n[b].load(std::memory_order_relaxed));
    fclose(f);
    noiseSavedN_ = total;
}

void Engine::load_noise(const TabletSpec& d) {
    std::lock_guard lk(noiseFileMu_);
    noise_.reset();
    noiseSavedN_ = 0;
    noiseBand_.store(0, std::memory_order_relaxed);
    FILE* f = _wfopen((config_dir() + L"\\tablets\\" + widen(d.name) + L".noise").c_str(), L"rb");
    if (!f) return;
    char line[256];
    double total = 0;
    while (fgets(line, sizeof line, f)) {
        int b;
        double s2, n;
        if (line[0] != '#' && sscanf(line, "%d %lf %lf", &b, &s2, &n) == 3 && b >= 0 && b < NoiseModel::kBuckets &&
            std::isfinite(s2) && std::isfinite(n) && s2 >= 0 && n >= 0) {
            noise_.s2[b] = s2;
            noise_.n[b] = n;
            total += n;
        }
    }
    fclose(f);
    noiseSavedN_ = total;
    LOGI("noise", "loaded noise model (%.0f samples)", total);
}

std::string Engine::heat_block(HeatView& view, uint32_t id, uint32_t base) const {
    const TabletSpec* d = device();
    const auto tag = id ? " " + std::to_string(id) : std::string{};
    if (!d || resetHeat_.load(std::memory_order_acquire)) {
        view.id = 0;
        return "heat-begin 0 0 0 0" + tag + "\nheat-end";
    }
    const int cols = std::min(kHeatW, int(std::ceil(d->widthMm))), rows = std::min(kHeatH, int(std::ceil(d->heightMm)));
    // A missed reply, resize or first request always yields a complete frame. Sample
    // each counter once so the image and both sets of totals use the same values.
    const bool patch = id && base && view.id == base && view.cols == cols && view.rows == rows;
    view.cols = cols;
    view.rows = rows;
    view.id = id;
    view.cells.resize(cols * rows);
    constexpr int limit = 256;
    int changed[limit], count = 0;
    uint32_t mx = 0;
    uint64_t total = 0;
    for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++) {
            const int i = r * cols + c;
            const auto v = heat_[r][c].load(std::memory_order_relaxed);
            if (patch && view.cells[i] != v && count < limit) changed[count++] = i;
            view.cells[i] = v;
            mx = std::max(mx, v);
            total += v;
        }

    const double lmax = std::log1p(double(mx));
    auto level = [&](int i) {
        const auto v = view.cells[i];
        return !v ? 0 : std::min(63, 1 + int(62.0 * std::log1p(double(v)) / lmax));
    };
    // Send only touched pixels between full summaries. Renormalize the whole
    // image early when the peak grows quickly at the start of a session.
    if (patch && count < limit && mx >= view.peak && mx <= view.peak * 1.5) {
        std::string delta = "heat-patch" + tag;
        for (int j = 0; j < count; j++)
            delta += " " + std::to_string((changed[j] << 6) | level(changed[j]));
        return delta;
    }
    view.peak = mx;
    static const char* kAlpha = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_";
    char b[96];
    snprintf(b, sizeof b, "heat-begin %d %d %u %llu%s\n", cols, rows, mx, (unsigned long long)total, tag.c_str());
    std::string s = b;
    s.reserve(s.size() + rows * (cols + 1) + 2048);
    uint64_t xsum[kHeatW]{}, ysum[kHeatH]{};
    for (int r = 0; r < rows; r++) {
        for (int c = 0; c < cols; c++) {
            const int i = r * cols + c;
            xsum[c] += view.cells[i];
            ysum[r] += view.cells[i];
            s += kAlpha[level(i)];
        }
        s += '\n';
    }
    s += "colsum";
    for (int c = 0; c < cols; c++) {
        snprintf(b, sizeof b, " %llu", (unsigned long long)xsum[c]);
        s += b;
    }
    s += "\nrowsum";
    for (int r = 0; r < rows; r++) {
        snprintf(b, sizeof b, " %llu", (unsigned long long)ysum[r]);
        s += b;
    }
    s += '\n';
    snprintf(b, sizeof b, "active-ms %.0f\n", ticks_to_ms(heatTicks_.load(std::memory_order_relaxed)));
    s += b;
    const uint32_t th = trailHead_.load(std::memory_order_acquire);
    const uint32_t trailCount = std::min<uint32_t>(th, kTrail);
    for (uint32_t i = th - trailCount; i < th; i++) {
        const auto& p = trail_[i % kTrail];
        snprintf(b, sizeof b, "trail %.2f %.2f %u\n", double(p.x.load(std::memory_order_relaxed)), double(p.y.load(std::memory_order_relaxed)), p.n.load(std::memory_order_relaxed));
        s += b;
    }
    s += "heat-end";
    return s;
}

} // namespace nib
