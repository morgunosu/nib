// Real report handler and output loop with no hardware, pipe or Windows input.
#include "../src/engine.h"
#include "../src/storage.h"
#include "../src/gameplay.h"
#include "../src/resample.h"
#include <memory>
#include <cassert>
#include <avrt.h>

static std::atomic<unsigned> moves{};
static bool reject = false;
static UINT acceptLimit = UINT_MAX;
static std::vector<INPUT>* traceInput = nullptr;
static void (*atSend)() = nullptr;
static UINT capture(UINT n, INPUT* p, int) {
    if (atSend) atSend();
    if (reject) return 0;
    n = std::min(n, acceptLimit);
    if (traceInput) traceInput->insert(traceInput->end(), p, p + n);
    if (n && (p->mi.dwFlags & MOUSEEVENTF_MOVE)) moves++;
    return n;
}
static std::atomic<unsigned> cursorCalls{};
static int cursorX, cursorY;
static BOOL capturePosition(int x, int y) {
    cursorX = x;
    cursorY = y;
    ++cursorCalls;
    return !reject;
}
#define SetCursorPos capturePosition
#define SendInput capture
#include "../src/output.cpp"
#undef SendInput
#undef SetCursorPos

namespace nib {
struct EngineTest {
    static void regressions() {
        wchar_t dir[MAX_PATH], file[MAX_PATH];
        assert(GetTempPathW(MAX_PATH, dir) && GetTempFileNameW(dir, L"nib", 0, file));
        assert(write_file(file, "original"));
        HANDLE locked = CreateFileW(file, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
        assert(locked != INVALID_HANDLE_VALUE && !write_file(file, "replacement"));
        char data[16]{};
        DWORD bytes = 0;
        assert(ReadFile(locked, data, sizeof data, &bytes, nullptr) && bytes == 8 && std::string_view(data) == "original");
        CloseHandle(locked);
        assert(write_file(file, "retry") && DeleteFileW(file));
        std::puts("storage   failed replacement preserves original, retry succeeds: PASS");

        std::vector<INPUT> log;
        traceInput = &log;
        Output out;
        Action z;
        assert(action_from_text("key Z", z));
        out.action(z, true);
        out.action(z, true);
        out.action(z, false);
        assert(out.flush() && log.size() == 1);
        out.action(z, false);
        reject = true;
        assert(!out.flush());
        reject = false;
        assert(out.retry_releases() && out.retry_releases());
        assert(log.size() == 2 && (log.back().ki.dwFlags & KEYEVENTF_KEYUP));
        Action chord;
        assert(action_from_text("key LCtrl+Z", chord));
        out.action(chord, true);
        assert(out.flush());
        acceptLimit = 1;
        out.action(chord, false);
        assert(!out.flush() && log.size() == 5 && log.back().ki.wVk == 'Z');
        assert(out.retry_releases() && log.size() == 6 && log.back().ki.wVk == VK_LCONTROL);
        acceptLimit = UINT_MAX;
        out.set_screen(3640, 1920, -1080, -469, true);
        assert(out.move(1820, 960) && out.flush());
        assert(cursorX == 739 && cursorY == 490 && cursorCalls == 1);
        assert(!out.move(1820, 960));
        reject = true;
        assert(out.move(0, 0) && !out.flush());
        reject = false;
        assert(out.move(0, 0) && out.flush() && cursorX == -1080 && cursorY == -469);
        out.set_screen(3640, 1920, -1080, -469, false);
        assert(out.move(0, 0) && out.flush() && cursorCalls == 3 && log.size() == 7);
        auto e = std::make_unique<Engine>();
        for (size_t i = 0; i < kTabletCount; i++)
            if (std::string_view(kTablets[i].name) == "Wacom CTL-472") e->spec_ = &kTablets[i];
        assert(e->spec_);
        e->id_ = e->spec_->ids;
        auto p = profile_default(*e->spec_, 1920, 1080);
        p.tip = {ActKind::mouse, 1};
        for (bool useCursorPos : {false, true}) for (int mode : {0, 1, 2}) {
            p.useCursorPos = useCursorPos;
            p.rsOn = mode != 2;
            p.dcOn = mode == 2;
            p.rsImmediate = mode == 1;
            e->set_profile(p);
            uint8_t b[10] = {2, 0xc0, 70, 30, 80, 17, 255, 3};
            log.clear();
            e->stats();
            e->process(b, 10, qpc());
            assert(log.size() == 2 && (log[0].mi.dwFlags & MOUSEEVENTF_MOVE) && log[1].mi.dwFlags == MOUSEEVENTF_LEFTDOWN);
            Sleep(1);
            auto s = e->stats();
            assert(s.moveHz > 0 && s.outHz == 0);
            b[1] = 0x80;
            e->process(b, 10, qpc());
            assert(log.back().mi.dwFlags == MOUSEEVENTF_LEFTUP);
        }
        traceInput = nullptr;
        // Immediate and direct must change API live, even for an unchanged target.
        p.dcOn = false;
        uint8_t hover[10] = {2, 0xc0, 70, 30, 80, 17};
        for (bool immediate : {true, false}) {
            p.rsOn = p.rsImmediate = immediate;
            for (bool method : {true, false}) {
                p.useCursorPos = method;
                e->set_profile(p);
                const auto before = cursorCalls.load();
                e->process(hover, 10, qpc());
                assert(cursorCalls == before + unsigned(method));
                assert(e->asyncCfg_.useCursorPos == method);
            }
        }
        std::puts("cursor    live switch, immediate, mixed clicks, negative origin, retry: PASS");
        e->dev_.store(e->spec_);
        for (bool apply : {false, true}) {
            e->noise_.n[1] = 40000;
            bool ok = !apply;
            std::thread ipc([&] { ok = e->reset_noise(); });
            assert(WaitForSingleObject(e->noiseRequest_, 1000) == WAIT_OBJECT_0);
            e->finish_noise_reset(apply);
            ipc.join();
            assert(ok == apply && e->noise_.n[1] == (apply ? 0 : 40000));
            e->noise_.n[1] = 1234;
            e->finish_noise_reset(true);
            assert(e->noise_.n[1] == 1234);
        }
        moves = 0;
        std::puts("output    shared key, rejected and partial release, ordered clicks, move rate, noise reset/cancel: PASS");
    }
    static void run(bool stress, bool paced) {
        Output guard;
        guard.set_screen(1920,1080);
        assert(!guard.move(NAN, 0) && !guard.move(0, INFINITY) && !guard.move(1e100, 1));
        PredictionBudget parked;
        assert(parked.schedule(1000, 1000, 500) && !parked.schedule(1000, 1000, 1000));
        parked.readerDone(1500, 1000, 1000, 1000000);
        assert(!parked.schedule(126499, 1000, 500) && parked.schedule(126500, 1000, 500));
        PredictionBudget budget;
        assert(budget.allows(1500, 1000, 1000) && !budget.allows(1800, 1000, 1000));
        budget.complete(2100, 1000, 1000, 1000000);
        assert(!budget.allows(3500, 3000, 1000) && budget.allows(128500, 128000, 1000));
        DevocubClock clock;
        for (int i = 0; i < 64; ++i) assert(clock.observe(i % 2 ? 1.1 : .9, 1) == (i == 63));
        for (int i = 0; i < 64; ++i) assert(clock.observe(i ? 1 : 2, 1)); // isolated late packet
        assert(!clock.observe(0, 1)); // lift
        for (int i = 0; i < 192; ++i) {
            double usb = std::floor((i+1)*10./7) - std::floor(i*10./7);
            assert(!clock.observe(usb, 1)); // 700 Hz over USB
        }
        clock = {};
        for (int i = 0; i < 64; ++i) clock.observe(2, 2);
        assert(clock.matched && !clock.observe(30, 2));
        Devocub dc;
        dc.configure(0,1000,2.5f,1,-0.5f,0,false,0,0,0,0);
        float dx,dy;
        dc.consume(1,2); dc.tick(dx,dy);
        dc.consume(1.1f,2); dc.tick(dx,dy);
        assert(std::isfinite(dx) && dy==2);
        dc.consume(9,2); dc.tick(dx,dy);
        assert(dx==9 && dy==2);
        Motion m;
        m.step(0.5f, 0, 1, 1);
        assert(m.trust == 0);
        m.step(0.5f, 0, 1, 1);
        assert(m.lead(0.4f, 1, 1) == 0.4f && m.lead(30, 1, 1) == 0.5f && !m.lead(1, 1, 0));
        m.step(-0.5f, 0, 1, 1);
        assert(!m.trust);
        m.step(-0.01f, 0, 1, 1);
        assert(!m.trust);
        m.step(20, 0, 1, 1);
        m.step(20, 0, 1, 1);
        assert(m.lead(5, 1, 1) * m.vx <= 1.00001f);
        m.step(1, 0, 0, 1);
        assert(!m.trust && !m.vx);

        auto ptr = std::make_unique<Engine>();
        auto& e = *ptr;
        for (size_t i = 0; i < kTabletCount; ++i)
            if (std::string_view(kTablets[i].name) == "Wacom CTL-472") e.spec_ = &kTablets[i];
        assert(e.spec_ && e.spec_->ids[0].parser == ParserId::Intuos);
        e.id_ = e.spec_->ids;
        e.screen_.vw = 1920;
        e.screen_.vh = 1080;
        Profile p;
        p.tablet = {152, 95, 76, 47.5, 180};
        p.display = {1920, 1080, 960, 540, 0};
        e.set_profile(p);
        e.set_debug(true);
        auto report = [&](unsigned x, bool away = false, int64_t time = qpc()) {
            uint8_t b[10] = {2, uint8_t(away ? 0x80 : 0xc0), uint8_t(x), uint8_t(x >> 8), 0x8e, 0x12};
            e.process(b, 10, time);
        };
        e.capture_start();
        const auto captureTime = qpc();
        for (int i = 0; i < 100; ++i)
            e.sample(captureTime + i * qpf() / 700, 70 + (i % 2) * .01, 45, 1);
        const auto trace = e.capture_result();
        assert(trace.starts_with("trace-begin\n") && trace.ends_with("\ntrace-end"));
        assert(std::count(trace.begin(), trace.end(), '\n') == 101);
        assert(trace.find("nan") == std::string::npos);
        const auto row = split_ws(trace.substr(12, trace.find('\n',12)-12));
        assert(row.size() == 15 && row[1] == row[13] && row[2] == row[14]);
        auto filtered = p;
        filtered.dcOn = true;
        e.set_profile(filtered);
        e.capture_start();
        auto t0 = qpc();
        e.sample(t0,10,10,1);
        e.sample(t0 + qpf()/1000,20,10,1);
        e.sample(t0 + qpf()/10,40,10,1);
        auto replay = e.capture_result();
        std::replace(replay.begin(), replay.end(), '\n', ' ');
        auto fields = split_ws(replay);
        assert(fields.size() == 47 && std::stod(fields[29]) > 10 && std::stod(fields[29]) < 20);
        assert(std::stod(fields[44]) == 40);
        e.set_profile(p);
        assert(e.capture_result() == "trace-begin\ntrace-end");
        reject = true;
        report(7600);
        reject = false;
        report(7600);
        report(7600);
        report(7650);
        auto s = e.stats();
        PenSnap pen;
        assert(e.pen(pen) && pen.rawLen == 10 && pen.r.pen && pen.r.x == 7650);
        assert(s.measured == 4 && s.sent == 2 && moves == 2 && s.send50 <= s.send95 && s.send95 <= s.send99);
        Profile test = p;
        test.rsOn = test.rsImmediate = true;
        test.rsHz = 2000;
        test.tablet.w = 85;
        e.preview(test);
        assert(e.profile().tablet.w == 152);
        if (!stress) {
            // Even with no prediction thread scheduled, a burst must arrive in order.
            const auto before = moves.load();
            static Engine* publishing;
            publishing = &e;
            atSend = [] {
                assert(publishing->lastPen_.load() == publishing->tgtT_.load());
            };
            for (unsigned i = 0; i < 64; ++i) report(7200 + i * 5);
            atSend = nullptr;
            assert(moves == before + 64 && e.stats().sent == 64);
            report(0, true);
            e.measureStart_.store(e.head_.load());
        }
        std::thread t([&] { e.async_run(); });
        if (stress) {
            HANDLE clock = paced ? CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS) : nullptr;
            assert(!paced || clock);
            DWORD index = 0;
            HANDLE task = AvSetMmThreadCharacteristicsW(L"Games", &index);
            if (task) AvSetMmThreadPriority(task, AVRT_PRIORITY_HIGH);
            std::printf("synthetic reader MMCSS: %s\n", task ? "yes" : "no");
            for (unsigned workers : {0u, std::max(1u, std::thread::hardware_concurrency())}) {
                std::atomic<bool> done{};
                std::vector<std::thread> load;
                for (unsigned i = 0; i < workers; ++i)
                    load.emplace_back([&] { while (!done.load(std::memory_order_relaxed)) YieldProcessor(); });
                Sleep(100);
                e.measureStart_.store(e.head_.load());
                const auto begin = qpc();
                int64_t slot = -1;
                while (true) {
                    const auto current = (qpc() - begin) * 1000 / qpf();
                    if (current >= 900) break;
                    if (slot == current) {
                        // Optional HID-like blocking source. Keep the original spin source for A/B tests.
                        const auto wait = begin + (slot + 1) * qpf() / 1000 - qpc();
                        if (clock && wait > qpf() / 2500) {
                            LARGE_INTEGER due;
                            due.QuadPart = -(wait * 10000000 / qpf() - 3500);
                            if (SetWaitableTimer(clock, &due, 0, nullptr, nullptr, FALSE)) WaitForSingleObject(clock, 10);
                        } else YieldProcessor();
                        continue;
                    }
                    slot = current;
                    report(7000 + unsigned(slot % 100) * 10);
                }
                Sleep(10);
                const auto stats = e.stats();
                done = true;
                for (auto& th : load) th.join();
                std::printf("workers=%u sent=%u/%u planned=900 input=1000Hz p50/p95/p99 us %.1f %.1f %.1f\n",
                    workers, unsigned(stats.sent), unsigned(stats.measured), stats.send50, stats.send95, stats.send99);
                assert(stats.measured && stats.sent);
                report(0, true);
                Sleep(60);
            }
            if (clock) CloseHandle(clock);
            if (task) AvRevertMmThreadCharacteristics(task);
            SetEvent(e.stopEv_);
            t.join();
            return;
        }
        for (int i = 0; i < 12; ++i) {
            const auto start = moves.load();
            report(7650);
            for (int j = 0; j < 200 && moves == start; j++) Sleep(1);
            assert(moves == start + 1);
            report(0, true);
        }
        Sleep(60);
        auto ticks = e.outTicks_.load();
        Sleep(40);
        assert(ticks == e.outTicks_ && e.live_.tablet.w == 85);
        SetEvent(e.stopEv_);
        t.join();
        s = e.stats();
        assert(s.sent == 12 && s.measured == 12);
        e.preview(std::nullopt);
        report(7650);
        assert(!e.live_.rsOn && e.live_.tablet.w == 152 && e.stats().sent == 1);
        e.set_debug(false);
        report(7700);
        assert(!e.stats().measured);

        // No timer thread remains. At equal rates the reader must now run
        // Devocub on every report even with no timer scheduled.
        e.preview(filtered);
        report(0, true);
        const auto baseTime = qpc() - qpf()/2;
        const auto initialTicks = e.outTicks_.load();
        for (int i = 0; i < 128; ++i)
            report(6000 + 12*i, false, baseTime + i*qpf()/1000);
        assert(e.dcClock_.matched && !e.asyncOn_ && e.outTicks_ == initialTicks + 64);
        assert(e.dc_.ready && std::isfinite(e.dc_.px));
        for (int i = 0; i < 65; ++i)
            report(7500 + i, false, baseTime + (129+2*i)*qpf()/1000);
        assert(!e.dcClock_.matched && e.asyncOn_);
        report(0, true);
        e.preview(std::nullopt);
        report(7700);
        assert(!e.dcClock_.matched && !e.asyncOn_);
        std::puts("devocub  matched clock, jitter, lift, fallback and profile reset: PASS");

        // A reset has to be visible before another report arrives. Make sure
        // neither the old trail nor its last unfinished interval can come back.
        e.dev_.store(e.spec_);
        Engine::HeatView view;
        LazerScreen screen;
        screen.line("OsuScreenStack#647(depth:6) entered SoloPlayer#595");
        assert(screen.active);
        screen.line("OsuScreenStack#647(depth:6) suspended SoloPlayer#595 (waiting on SoloResultsScreenV2#711)");
        assert(!screen.active);
        screen.line("OsuScreenStack#647(depth:6) entered ReplayPlayer#411");
        assert(!screen.active);
        screen.line("OsuScreenStack#647(depth:7) suspended MultiplayerPlayerLoader#474 (waiting on ScreenGameplay#246)");
        screen.line("OsuScreenStack#647(depth:8) entered ScreenGameplay#246");
        assert(screen.active);
        screen.line("OsuScreenStack#647(depth:7) exit from ScreenGameplay#246");
        assert(!screen.active);
        screen.line("OsuScreenStack#360(depth:6) entered MultiplayerPlayer#122");
        assert(screen.active);
        screen.line("OsuScreenStack#360(depth:6) suspended MultiplayerPlayer#122 (waiting on MultiplayerResultsScreen#1)");
        assert(!screen.active);
        screen.line("OsuScreenStack#360(depth:5) entered MultiplayerPlayerLoader#474");
        assert(!screen.active);
        assert(map_title(L"osu! - Artist - Title") && map_title(L"osu! \u2013 Song [Hard]"));
        assert(!map_title(L"osu! - Artist -  ") && !map_title(L"osu! - Artist - Song []"));
        assert(map_title(L"osu!  - Artist - Title [Insane]") && map_title(L"osu! - Song [Hard]"));
        assert(map_title(L"osu!cuttingedge - Artist - Title [Insane]"));
        assert(map_title(L"osu! (Cutting Edge) - Song [Hard]"));
        assert(map_title(L"osu! [Cutting-Edge] - Artist - Title"));
        assert(map_title(L"[CE] osu! - Song [Hard]"));
        assert(!map_title(L"osu! [Cutting Edge]") && !map_title(L"osu!cuttingedge - Song"));
        assert(!map_title(L"osu! settings - Song [Hard]"));
        assert(!map_title(L"osu!") && !map_title(L"osu! - Song") && !map_title(L"other [Hard]"));
        report(7700);
        assert(e.heat_block(view).starts_with("heat-begin 152 95 0 0\n") && !e.trailN_);
        assert(!e.last_heat_cell());
        e.set_playing(true);
        report(7750);
        e.trailTicks_ = 11 * qpf();
        report(7800);
        report(0, true);
        assert(e.heat_block(view, 1).find("\ntrail ") != std::string::npos);
        assert(e.last_heat_cell());
        e.reset_heat();
        assert(!e.last_heat_cell());
        assert(e.heat_block(view, 2, 1) == "heat-begin 0 0 0 0 2\nheat-end");
        e.reset_heat();
        assert(e.heat_block(view) == "heat-begin 0 0 0 0\nheat-end");
        report(4250);
        auto first = e.heat_block(view, 3, 2);
        assert(first.starts_with("heat-begin 152 95 1 1 3\n") && first.find("\ntrail ") == std::string::npos);
        assert(e.trailN_ == 1 && view.cells[47 * 152 + 42] == 1);
        e.set_playing(false);
        Engine::HeatView idle;
        const auto lastCell = e.last_heat_cell();
        report(4250);
        report(4400);
        assert(lastCell && lastCell == e.last_heat_cell());
        assert(e.trailN_ == 1 && e.heat_block(idle).starts_with("heat-begin 152 95 1 1\n"));
        e.set_playing(true);
        report(4350);
        report(4550);
        auto cell = [](int x) { return std::to_string((47 * 152 + x) * 64 + 63); };
        assert(e.heat_block(view, 4, 3) == "heat-patch 4 " + cell(43) + " " + cell(45));
        assert(e.heat_block(view, 5, 4) == "heat-patch 5");
        assert(e.heat_block(view, 6, 4).starts_with("heat-begin 152 95 1 3 6\n"));
        report(4550);
        assert(e.heat_block(view, 7, 6).starts_with("heat-begin 152 95 2 4 7\n"));
        e.set_playing(false);
        e.reset_heat();
        report(0, true);
        assert(e.heat_block(view).starts_with("heat-begin 152 95 0 0\n"));
        const auto start = qpc();
        e.set_playing(true);
        for (int i = 0; i <= 1000; ++i) report(4250, false, start + i * qpf() / 1000);
        e.set_playing(false);
        report(4600, false, start + 2 * qpf());
        e.set_playing(true);
        report(4250, false, start + 2 * qpf() + qpf() / 1000);
        report(4250, false, start + 4 * qpf());
        assert(e.heat_block(view).find("\nactive-ms 1000\n") != std::string::npos);
        assert(e.trailTicks_ == qpf() && e.trailN_ == 1003);
        e.reset_heat();
        report(0, true, start + 5 * qpf());
        assert(e.heat_block(view).find("\nactive-ms 0\n") != std::string::npos);
        p.smoothOn = p.radialOn = p.rfOn = true;
        p.smoothMs = 30;
        p.radialMm = 2;
        p.rfOuter = 2;
        e.set_profile(p);
        auto base = start + 6 * qpf();
        report(3500, false, base);
        report(4200, false, base + qpf()/1000);
        assert(e.filt_.fx < 42);
        report(6200, false, base + 41*qpf()/1000);
        assert(std::abs(e.filt_.rx-62) < 1e-5 && std::abs(e.rf_.cx-62) < 1e-5);
        report(0, true, base + 42*qpf()/1000);
        report(7000, false, base + 43*qpf()/1000);
        assert(std::abs(e.rf_.cx-70) < 1e-5);
        std::puts("filters   pen return after a silent pause and explicit lift: PASS");
        std::puts("heat      osu! gameplay gate, 1 kHz active time, idle reset, repeated reset, first report, changed cells, missed reply, peak and drift: PASS");
    }
};
}
int main(int argc, char** argv) {
    const bool paced = argc == 3 && std::string_view(argv[2]) == "--paced";
    const bool stress = (argc == 2 || paced) && std::string_view(argv[1]) == "--stress";
    if (!stress) nib::EngineTest::regressions();
    nib::EngineTest::run(stress, paced);
    if (stress) return 0;
    std::puts("resample  prediction limits, first-send latency, 12 returns, idle, preview restore: PASS");
}
