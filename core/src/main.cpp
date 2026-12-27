// nib core - the tablet driver process behind nib.exe.
#include "engine.h"
#include "ipc.h"
#include "gameplay.h"
#include "log.h"

#include <tlhelp32.h>

#include <algorithm>
#include <memory>

#ifndef PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION
#define PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION 0x4
#endif

using namespace nib;

// other drivers that read the same tablet and move the cursor too
static const char* kConflicts[] = {
    "opentabletdriver.daemon.exe", "wtabletservicepro.exe", "wtabletservicecon.exe", "wacom_tablet.exe",
    "pen_tablet.exe",              "tabletdriverservice.exe", "huiontablet.exe",    "pentabletservice.exe",
    "pentablet.exe",               "tabletdriver.exe",        "tabletdrivergui.exe",
};

static std::vector<std::string> find_conflicts() {
    std::vector<std::string> found;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return found;
    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof pe;
    for (BOOL ok = Process32FirstW(snap, &pe); ok; ok = Process32NextW(snap, &pe)) {
        std::string exe = lower(narrow(pe.szExeFile));
        for (const char* c : kConflicts)
            if (exe == c && std::find(found.begin(), found.end(), pe.szExeFile[0] ? narrow(pe.szExeFile) : exe) == found.end())
                found.push_back(narrow(pe.szExeFile));
    }
    CloseHandle(snap);
    return found;
}

static void tune_process() {
    // physical pixels everywhere, so the mapping matches the real desktop at any scaling
    using SetCtx = BOOL(WINAPI*)(HANDLE);
    if (auto f = reinterpret_cast<SetCtx>(GetProcAddress(GetModuleHandleW(L"user32.dll"), "SetProcessDpiAwarenessContext")))
        f(reinterpret_cast<HANDLE>(-4));  // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2

    SetPriorityClass(GetCurrentProcess(), HIGH_PRIORITY_CLASS);

    // never let windows put the core on efficiency cores / coarse timers
    PROCESS_POWER_THROTTLING_STATE st{};
    st.Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION;
    st.ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
    st.StateMask = 0;
    SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, &st, sizeof st);
}

int main(int argc, char** argv) {
    for (int i = 1; i < argc; i++)
        if (!strcmp(argv[i], "--version")) {
            printf("nib core %s \"%s\"\n", kVersion, kCodename);
            return 0;
        }

    HANDLE instance = CreateMutexW(nullptr, TRUE, L"Local\\nib-core-instance");
    if (GetLastError() == ERROR_ALREADY_EXISTS) return 0;

    tune_process();
    log_open();
    LOGI("core", "nib core %s \"%s\" (pid %lu), %zu tablets known", kVersion, kCodename, GetCurrentProcessId(), kTabletCount);

    auto enginePtr = std::make_unique<Engine>();  // ~200 KB of rings + heatmap: heap, not the main stack
    Engine& engine = *enginePtr;
    Ipc ipc(engine);
    HANDLE quit = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HANDLE resume = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    HANDLE signals[] = {quit, resume};
    ipc.on_quit = [&] { SetEvent(quit); };
    ipc.on_live = [&] { SetEvent(resume); };
    engine.on_change = [&] {
        ipc.push_tablet();
        ipc.push_profile();
    };

    Screen s = engine.screen();
    LOGI("screen", "desktop %dx%d at %d,%d, %zu monitors", s.vw, s.vh, s.vx, s.vy, s.monitors.size());

    engine.start();
    ipc.start();

    // housekeeping in background mode: the process snapshot, the noise file and the ui's live data never take cpu or
    // disk time from a game (the process is high priority for the reader and output threads, which run on MMCSS)
    SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN);

    // housekeeping, only while the ui is open and looking: pen position 60/s, stats 10/s.
    // Foreground and caption events wake this thread even in the tray.
    Gameplay game;
    engine.set_playing(game.playing());
    int64_t lastGame = qpc();
    int64_t lastDiagnostic = 0;
    int64_t healthAt = lastGame, checkAt = 0;
    uint64_t reports = 0, failures = 0;
    const char* lastReason = nullptr;
    // Periodic checks: the desktop every 3 s (a resolution change must remap at once), other
    // tablet drivers every 3 s while nib's window is connected, every 15 s without it (a process snapshot costs ms).
    std::vector<std::string> conflicts;
    int64_t lastSlow = 0, lastConflicts = 0, lastStats = 0, lastNoiseSave = qpc();
    for (;;) {
        // Opening Area can interrupt the one-second background wait.
        const DWORD wait = ipc.connected() && ipc.debug() ? 16 : game.interval();
        DWORD result = MsgWaitForMultipleObjectsEx(2, signals, wait, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        if (result == WAIT_OBJECT_0) break;
        if (result == WAIT_OBJECT_0 + 2) {
            MSG msg;
            while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&msg);
        }
        const int64_t now = qpc();
        // Debug streaming runs at 60 Hz. Only a window event or the fallback
        // deadline needs another foreground process / title check.
        if (result == WAIT_OBJECT_0 + 2 || ticks_to_ms(now - lastGame) >= game.interval()) {
            lastGame = now;
            engine.set_playing(game.playing());
        }
        // Aggregate only on the housekeeping thread, including while in the tray.
        if (now - checkAt >= qpf()) {
            checkAt = now;
            engine.retry_releases(); // even if the tablet is now disconnected
            const auto failed = Output::failedBatches.load(std::memory_order_relaxed);
            if (failed != failures && (!failures || now - healthAt >= 60 * qpf())) {
                LOGW("input", "Windows rejected or partially sent %llu batches (total %llu)", failed - failures, failed);
                failures = failed;
            }
            const bool heartbeat = now - healthAt >= 60 * qpf();
            if (heartbeat || game.last_reason() != lastReason) {
                lastReason = game.last_reason();
                LOGD("heat", "%s", game.diagnostic(engine.last_heat_cell()).c_str());
            }
            if (heartbeat) {
                const auto total = engine.report_count();
                LOGD("core", "reports %llu in %.1fs, total %llu, failed batches %llu",
                     total - reports, ticks_to_ms(now - healthAt) / 1000, total, failed);
                reports = total;
                healthAt = now;
            }
        }
        if (ipc.connected() && ipc.debug()) {
            ipc.push_pen();
            if (now - lastDiagnostic >= qpf()) {
                lastDiagnostic = now;
                ipc.send("heat-status " + game.diagnostic(engine.last_heat_cell()));
            }
            if (now - lastStats >= qpf() / 10) {
                lastStats = now;
                ipc.push_stats();
            }
        }

        if (now - lastNoiseSave >= 60 * qpf()) {  // the learned noise model survives restarts
            lastNoiseSave = now;
            engine.save_noise();
        }
        if (now - lastSlow >= 3 * qpf()) {
            lastSlow = now;
            if (engine.refresh_screen() && ipc.connected()) ipc.push_screen();
        }
        if (now - lastConflicts >= (ipc.connected() ? 3 : 15) * qpf()) {
            lastConflicts = now;
            auto c = find_conflicts();
            if (c != conflicts) {
                for (const auto& exe : c)
                    if (std::find(conflicts.begin(), conflicts.end(), exe) == conflicts.end())
                        LOGW("core", "%s is running and drives the tablet too - close it", exe.c_str());
                conflicts = c;
                if (ipc.connected()) ipc.push_conflicts(conflicts);
            }
        }
    }

    LOGI("core", "shutting down");
    ipc.stop();
    engine.stop();
    CloseHandle(resume);
    CloseHandle(quit);
    ReleaseMutex(instance);
    return 0;
}
