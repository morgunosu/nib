// ipctest - nib core's pipe server (Ipc, built with NIB_TEST_PIPE: \\.\pipe\nib-core-test) around an engine that is
// never started (no tablet, no cursor), for the differential tests in tests/DiffTest. It runs beside a real core.
//
// stdin, one command a line; stdout answers:
//   connected        waits up to 5 s for a client          -> "connected" | "no client"
//   flood <n>        n lines through Ipc::send             -> "flooded <n> slowest <us> us"
//   log <text>       one log line (reaches the client as "log ...")
//   quit             stops the server and exits
#include <chrono>
#include <cstdio>
#include <iostream>
#include <memory>
#include <string>

#include "../src/engine.h"
#include "../src/ipc.h"
#include "../src/log.h"

using namespace nib;

namespace nib {
struct EngineTest {
    static bool previewing(Engine& e) {
        std::lock_guard lk(e.mu_);
        return e.preview_.has_value();
    }
};
}

int main() {
    std::ios::sync_with_stdio(false);
    auto engine = std::make_unique<Engine>();  // not started: no hid, no threads, "tablet none"
    Ipc ipc(*engine);
    ipc.start();
    printf("ready\n");
    fflush(stdout);

    std::string line;
    while (std::getline(std::cin, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line == "quit") break;
        if (line == "preview") {
            engine->preview(Profile{});
            printf(EngineTest::previewing(*engine) ? "previewing\n" : "missing\n");
        } else if (line == "stats") {
            ipc.push_stats();
        } else if (line == "connected") {
            for (int i = 0; i < 500 && !ipc.connected(); i++) Sleep(10);
            printf(ipc.connected() ? "connected\n" : "no client\n");
        } else if (line.rfind("flood ", 0) == 0) {
            const long n = strtol(line.c_str() + 6, nullptr, 10);
            const std::string pad(100, 'x');
            double slowest = 0;
            for (long i = 0; i < n; i++) {
                const auto t0 = std::chrono::steady_clock::now();
                ipc.send("flood " + std::to_string(i) + " " + pad);
                const double us = std::chrono::duration<double, std::micro>(std::chrono::steady_clock::now() - t0).count();
                if (us > slowest) slowest = us;
            }
            printf("flooded %ld slowest %.0f us\n", n, slowest);
        } else if (line.rfind("log ", 0) == 0) {
            LOGI("test", "%s", line.c_str() + 4);
        }
        fflush(stdout);
    }
    ipc.stop();
    if (EngineTest::previewing(*engine)) return 3;
    return 0;
}
