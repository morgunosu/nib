// \\.\pipe\nib-core - line based text protocol, one client at a time.
//
// client -> core                         core -> client
//   hello                                  hello nib-core <version> <codename>
//   profile-begin / ... / profile-end      tablet none | tablet <vid> <pid> <w> <h> <maxx> <maxy> <maxp> <pen> <aux> <verified> <name>
//   save [revision] | reload | detect | quit          screen <x> <y> <w> <h> / monitor <x> <y> <w> <h> <primary> / screen-end
//   debug on|off                           profile-begin saved|default / ... / profile-end
//   preview-begin / ... / profile-end     temporary settings, cleared on preview-end or disconnect
//   log                                    stats <hz> <avg> <min> <max> <p99> <jitter> <peak> <total> <core-avg-us> <core-max-us> <out-hz> <send-p50-us> <send-p95-us> <send-p99-us> <sent> <measured> <moves-hz>
//   heat | heat-reset | noise-reset        pen <inrange> <x> <y> <pressure> <buttons> <eraser> <hover> <aux-hex> <rawhex>
//                                          noise <band> <quiet-radius-um> (<samples> <sigma-um>) x 17
//                                          heat-begin <cols> <rows> <max> <total> / rows / colsum / rowsum / trail x y n / heat-end
//   heat <id> [base-id]                    heat-begin ... <id> or heat-patch <id> [cell-index * 64 + level ...]
//                                          conflict <exe> | conflict-none
//                                          log <line> | ok <cmd> | err <cmd> <why> | warn <text>
#pragma once
#include <functional>
#include <mutex>
#include <thread>

#include "engine.h"

namespace nib {

class Ipc {
public:
    explicit Ipc(Engine& e);
    ~Ipc();
    void start();
    void stop();

    bool connected() const { return conn_.load(std::memory_order_relaxed); }
    bool debug() const { return debug_.load(std::memory_order_relaxed); }

    // queues the line for the writer thread and returns at once: callable from any thread, the tablet's reader
    // thread included (device events log and push the tablet), whatever the client does with the pipe
    void send(const std::string& line);
    void push_state();
    void push_tablet();
    void push_screen();
    void push_profile();
    void push_conflicts(const std::vector<std::string>& exes);
    void push_stats();
    void push_pen();

    std::function<void()> on_quit;
    std::function<void()> on_live;

private:
    void run();
    void serve(HANDLE pipe);
    void handle(const std::string& line);
    void write_run();
    void write(const std::string& data, uint64_t generation);

    Engine& e_;
    Engine::HeatView heatView_;
    std::thread th_, wth_;
    HANDLE stop_ = nullptr, wev_ = nullptr;
    std::mutex wmu_;  // pipe_ and the write on it
    HANDLE pipe_ = INVALID_HANDLE_VALUE;
    // lines waiting for the writer thread, '\n' after each, sent in one write. a client that stops reading costs
    // nothing but this buffer, capped: past the cap lines are dropped until it reads again
    static constexpr size_t kMaxQueued = 1 << 20;
    HANDLE qev_ = nullptr;
    std::mutex qmu_;
    std::string q_;
    uint64_t generation_ = 0; // changed under both locks, read under either
    std::atomic<bool> conn_{false}, debug_{false};
    bool inProfile_ = false, preview_ = false;
    std::string profBuf_;
    std::mutex cmu_;
    std::vector<std::string> conflicts_;
    uint32_t lastPenSeq_ = 0;
};

} // namespace nib
