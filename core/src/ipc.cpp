#include "ipc.h"

#include <cstdlib>
#include <sddl.h>

#include "log.h"

namespace nib {

#ifdef NIB_TEST_PIPE
static constexpr const wchar_t* kServePipe = L"\\\\.\\pipe\\nib-core-test";  // core/test/ipctest.cpp, beside a running core
#else
static constexpr const wchar_t* kServePipe = kPipeName;
#endif

Ipc::Ipc(Engine& e) : e_(e) {
    stop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    wev_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    qev_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
}

Ipc::~Ipc() {
    stop();
    CloseHandle(stop_);
    CloseHandle(wev_);
    CloseHandle(qev_);
}

void Ipc::start() {
    log_sink([this](const std::string& line) { send("log " + line); });
    wth_ = std::thread([this] { write_run(); });
    th_ = std::thread([this] { run(); });
}

void Ipc::stop() {
    if (!th_.joinable()) return;
    log_sink(nullptr);
    SetEvent(stop_);
    th_.join();
    wth_.join();
}

void Ipc::send(const std::string& line) {
    {
        std::lock_guard lk(qmu_);
        if (!conn_.load(std::memory_order_acquire) || q_.size() + line.size() >= kMaxQueued) return;
        q_ += line;
        q_ += '\n';
    }
    SetEvent(qev_);
}

// the only thread that waits on the pipe: takes everything queued so far and writes it at once
void Ipc::write_run() {
    std::string batch;
    HANDLE w[2] = {qev_, stop_};
    for (;;) {
        const DWORD r = WaitForMultipleObjects(2, w, FALSE, INFINITE);
        uint64_t generation;
        {
            std::lock_guard lk(qmu_);
            generation = generation_;
            batch.swap(q_);  // q_ gets the empty buffer back, with its capacity
        }
        if (!batch.empty()) write(batch, generation);
        batch.clear();
        if (r != WAIT_OBJECT_0) break;  // stopping: what was queued went out first if the pipe took it
    }
}

void Ipc::write(const std::string& data, uint64_t generation) {
    std::lock_guard lk(wmu_);
    if (pipe_ == INVALID_HANDLE_VALUE || generation != generation_) return;
    OVERLAPPED ov{};
    ov.hEvent = wev_;
    DWORD wrote = 0;
    if (WriteFile(pipe_, data.data(), DWORD(data.size()), &wrote, &ov) || GetLastError() != ERROR_IO_PENDING) return;
    // a client that is slow to read only holds up this thread; a gone client fails the write, a stop cancels it
    HANDLE w[2] = {wev_, stop_};
    if (WaitForMultipleObjects(2, w, FALSE, INFINITE) != WAIT_OBJECT_0) CancelIoEx(pipe_, &ov);
    GetOverlappedResult(pipe_, &ov, &wrote, TRUE);
}

void Ipc::push_tablet() {
    const TabletSpec* d = e_.device();
    const Identifier* id = e_.identifier();
    if (!d || !id) {
        send("tablet none");
        return;
    }
    char b[320];
    snprintf(b, sizeof b, "tablet %04x %04x %g %g %g %g %u %u %u %d %s", id->vid, id->pid, double(d->widthMm),
             double(d->heightMm), double(d->maxX), double(d->maxY), d->maxPressure, d->penButtons, d->auxButtons,
             d->verified ? 1 : 0, d->name);
    send(b);
}

// multi-line blocks go out in a single write so lines from other threads (stats, log) can't land inside them

void Ipc::push_screen() {
    Screen s = e_.screen();
    char b[128];
    snprintf(b, sizeof b, "screen %d %d %d %d\n", s.vx, s.vy, s.vw, s.vh);
    std::string block = b;
    for (const auto& m : s.monitors) {
        snprintf(b, sizeof b, "monitor %d %d %d %d %d\n", m.x, m.y, m.w, m.h, m.primary ? 1 : 0);
        block += b;
    }
    block += "screen-end";
    send(block);
}

void Ipc::push_profile() {
    const TabletSpec* d = e_.device();
    if (!d) return;
    std::string block = std::string("profile-begin ") + (e_.profile_saved() ? "saved" : "default") + "\n";
    block += profile_to_text(e_.profile(), d->name);
    block += "profile-end";
    send(block);
}

void Ipc::push_conflicts(const std::vector<std::string>& exes) {
    {
        std::lock_guard lk(cmu_);
        conflicts_ = exes;
    }
    std::string block = exes.empty() ? "conflict-none" : "";
    for (size_t i = 0; i < exes.size(); i++) block += (i ? "\nconflict " : "conflict ") + exes[i];
    send(block);
}

void Ipc::push_state() {
    send(std::string("hello nib-core ") + kVersion + " " + kCodename);
    push_screen();
    push_tablet();
    push_profile();
    std::vector<std::string> c;
    {
        std::lock_guard lk(cmu_);
        c = conflicts_;
    }
    push_conflicts(c);
}

void Ipc::push_stats() {
    Stats s = e_.stats();
    char b[256];
    snprintf(b, sizeof b, "stats %.2f %.3f %.3f %.3f %.3f %.3f %.1f %llu %.2f %.2f %.1f %.2f %.2f %.2f %u %u %.1f", s.hz, s.avgMs, s.minMs, s.maxMs,
             s.p99Ms, s.jitterMs, s.peakHz, (unsigned long long)s.total, s.coreAvgUs, s.coreMaxUs, s.outHz,
             s.send50, s.send95, s.send99, s.sent, s.measured, s.moveHz);
    send(b);

    // noise <current band> <quiet radius um> then per band: <samples> <sigma um>
    NoiseSnap ns = e_.noise();
    std::string line = "noise " + std::to_string(ns.current) + " " + std::to_string(int(ns.quietRadiusMm * 1000 + 0.5));
    for (int i = 0; i < NoiseModel::kBuckets; i++) {
        snprintf(b, sizeof b, " %.0f %.2f", ns.samples[i], ns.sigmaMm[i] * 1000.0);
        line += b;
    }
    send(line);
}

void Ipc::push_pen() {
    char b[256];
    PenSnap p;
    uint32_t seq = 0;
    if (e_.pen(p, &seq) && seq != lastPenSeq_) {  // only when a new report came in
        lastPenSeq_ = seq;
        std::string hex;
        char h[4];
        for (int i = 0; i < p.rawLen; i++) {
            snprintf(h, sizeof h, "%02x", p.raw[i]);
            hex += h;
        }
        snprintf(b, sizeof b, "pen %d %.0f %.0f %u %u %d %u %x %s", p.r.pen ? 1 : 0, double(p.r.x), double(p.r.y),
                 p.r.pressure, p.r.buttons, p.r.eraser ? 1 : 0, p.r.hover, p.aux, hex.c_str());
        send(b);
    }
}

void Ipc::handle(const std::string& raw) {
    std::string line = trim(raw);
    if (inProfile_) {
        if (line == "profile-end") {
            inProfile_ = false;
            if (!e_.device()) {
                send("err profile no tablet");
                return;
            }
            Profile p = e_.profile();
            std::string warn;
            profile_from_text(profBuf_, p, warn);
            if (preview_) e_.preview(p);
            else e_.set_profile(p);
            if (!warn.empty()) {
                warn = trim(warn);
                for (auto& c : warn)
                    if (c == '\n') c = ';';
                send("warn " + warn);
            }
            send("ok profile");
        } else {
            profBuf_ += raw;
            profBuf_ += '\n';
        }
        return;
    }

    auto t = split_ws(line);
    if (t.empty()) return;
    const std::string& cmd = t[0];
    if (cmd == "hello") {
        push_state();
    } else if (cmd == "preview-end") {
        e_.preview(std::nullopt);
        send("ok preview-end");
    } else if (cmd == "profile-begin" || cmd == "preview-begin") {
        preview_ = cmd == "preview-begin";
        inProfile_ = true;
        profBuf_.clear();
    } else if (cmd == "save") {
        const auto tag = t.size() == 2 && t[1].size() <= 20 && t[1].find_first_not_of("0123456789") == std::string::npos
            ? " " + t[1] : std::string{};
        send(e_.save() ? "ok save" + tag : "err save could not write the profile");
    } else if (cmd == "reload") {
        if (!e_.reload()) { send("err reload cannot read profile"); return; }
        push_profile();
        send("ok reload");
    } else if (cmd == "detect") {
        e_.rescan();
        send("ok detect");
    } else if (cmd == "debug") {
        bool on = t.size() > 1 && t[1] == "on";
        debug_.store(on);
        e_.set_debug(on);
        if (on && on_live) on_live();
        send(on ? "ok debug on" : "ok debug off");
    } else if (cmd == "trace-start") {
        e_.capture_start();
    } else if (cmd == "trace-read") {
        send(e_.capture_result());
    } else if (cmd == "heat") {
        const auto id = t.size() > 1 ? std::strtoul(t[1].c_str(), nullptr, 10) : 0;
        const auto base = t.size() > 2 ? std::strtoul(t[2].c_str(), nullptr, 10) : 0;
        send(e_.heat_block(heatView_, id, base));
    } else if (cmd == "heat-reset") {
        e_.reset_heat();
        heatView_.id = 0;
        send("ok heat-reset");
    } else if (cmd == "noise-reset") {
        send(e_.reset_noise() ? "ok noise-reset" : "err noise-reset no active tablet or timeout");
    } else if (cmd == "log") {
        for (const auto& l : log_tail(300)) send("log " + l);
    } else if (cmd == "quit") {
        send("ok quit");
        if (on_quit) on_quit();
    } else {
        send("err " + cmd + " unknown command");
    }
}

void Ipc::serve(HANDLE p) {
    {
        std::scoped_lock lk(wmu_, qmu_);
        ++generation_;
        pipe_ = p;
        q_.clear();  // nothing meant for an earlier client
        conn_.store(true, std::memory_order_release);
    }
    LOGI("ipc", "client connected");
    push_state();
    for (const auto& l : log_tail(200)) send("log " + l);

    HANDLE rev = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    std::string acc;
    char buf[4096];
    for (;;) {
        OVERLAPPED ov{};
        ov.hEvent = rev;
        DWORD got = 0;
        if (!ReadFile(p, buf, sizeof buf, &got, &ov)) {
            if (GetLastError() != ERROR_IO_PENDING) break;
            HANDLE w[2] = {rev, stop_};
            if (WaitForMultipleObjects(2, w, FALSE, INFINITE) != WAIT_OBJECT_0) {
                CancelIoEx(p, &ov);
                GetOverlappedResult(p, &ov, &got, TRUE);
                break;
            }
            if (!GetOverlappedResult(p, &ov, &got, FALSE)) break;
        }
        if (!got) break;
        constexpr size_t maxLine = 16 * 1024, maxProfile = 64 * 1024;
        acc.append(buf, got);
        size_t nl;
        while ((nl = acc.find('\n')) != std::string::npos) {
            if (nl > maxLine || (inProfile_ && profBuf_.size() + nl + 1 > maxProfile))
                goto disconnect; // discard the entire connection, including any trailing commands
            std::string line = acc.substr(0, nl);
            acc.erase(0, nl + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            handle(line);
        }
        if (acc.size() > maxLine) break;
    }
disconnect:
    profBuf_.clear();
    CloseHandle(rev);

    {
        std::lock_guard lk(qmu_);
        conn_.store(false, std::memory_order_release);
        q_.clear();
    }
    debug_.store(false);
    e_.capture_stop();
    heatView_ = {};
    e_.set_debug(false);
    e_.preview(std::nullopt);
    inProfile_ = false;
    {
        std::lock_guard lk(wmu_);
        pipe_ = INVALID_HANDLE_VALUE;
    }
    DisconnectNamedPipe(p);
    LOGI("ipc", "client disconnected");
}

void Ipc::run() {
    // Only the account running this core may open the local pipe.
    alignas(TOKEN_USER) BYTE token[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD bytes;
    LPWSTR sid = nullptr;
    if (!GetTokenInformation(GetCurrentProcessToken(), TokenUser, token, sizeof token, &bytes) ||
        !ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(token)->User.Sid, &sid)) {
        LOGE("ipc", "cannot identify pipe owner (%lu)", GetLastError());
        return;
    }
    std::wstring acl = std::wstring(L"D:P(A;;GA;;;") + sid + L")";
    LocalFree(sid);
    SECURITY_ATTRIBUTES sa{sizeof(SECURITY_ATTRIBUTES), nullptr, FALSE};
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl.c_str(), SDDL_REVISION_1, &sa.lpSecurityDescriptor, nullptr)) {
        LOGE("ipc", "cannot secure pipe (%lu)", GetLastError());
        return;
    }
    HANDLE cev = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    while (WaitForSingleObject(stop_, 0) != WAIT_OBJECT_0) {
        HANDLE p = CreateNamedPipeW(kServePipe, PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
                                    PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 1,
                                    1 << 16, 1 << 16, 0, &sa);
        if (p == INVALID_HANDLE_VALUE) {
            LOGE("ipc", "cannot create pipe (%lu)", GetLastError());
            if (WaitForSingleObject(stop_, 2000) == WAIT_OBJECT_0) break;
            continue;
        }
        OVERLAPPED ov{};
        ov.hEvent = cev;
        bool ok = ConnectNamedPipe(p, &ov) != FALSE;
        if (!ok) {
            DWORD e = GetLastError();
            if (e == ERROR_PIPE_CONNECTED) ok = true;
            else if (e == ERROR_IO_PENDING) {
                HANDLE w[2] = {cev, stop_};
                if (WaitForMultipleObjects(2, w, FALSE, INFINITE) == WAIT_OBJECT_0) {
                    DWORD dummy;
                    ok = GetOverlappedResult(p, &ov, &dummy, FALSE) != FALSE;
                } else {
                    CancelIoEx(p, &ov);
                    DWORD dummy;
                    GetOverlappedResult(p, &ov, &dummy, TRUE);
                }
            }
        }
        if (ok) serve(p);
        CloseHandle(p);
    }
    CloseHandle(cev);
    LocalFree(sa.lpSecurityDescriptor);
}

} // namespace nib
