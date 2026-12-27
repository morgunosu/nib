// the driver: finds the tablet, reads it on a dedicated thread and turns reports into cursor/key events.
//
// per-report path (reader thread): ReadFile -> parse -> noise model -> filters -> map -> cursor output.
// no allocation or logging. settings changes are picked up through an atomic flag,
// statistics use single-writer counters with relaxed atomic loads and stores.
//
// with an output-rate filter on (devocub / resample) a second thread emits timer updates
// and predictions. Immediate resampling sends actual reports directly on the reader.
#pragma once
#include <functional>
#include <mutex>
#include <optional>
#include <thread>

#include "devices.h"
#include "devocub.h"
#include "resample.h"
#include "filters.h"
#include "hid.h"
#include "mapper.h"
#include "noise.h"
#include "output.h"
#include "parsers.h"
#include "profile.h"
#include "radial_follow.h"

namespace nib {

struct Stats {
    double hz = 0;  // pen reports per second right now (0 when the pen is away)
    double avgMs = 0, minMs = 0, maxMs = 0, p99Ms = 0, jitterMs = 0;
    double peakHz = 0;
    uint64_t total = 0;
    double coreAvgUs = 0, coreMaxUs = 0;  // reader cost (includes the real move in immediate mode)
    double send50 = 0, send95 = 0, send99 = 0;
    uint32_t sent = 0, measured = 0;
    double moveHz = 0; // accepted moves, including direct output
    double outHz = 0;                     // cursor updates per second from the output-rate stage, 0 = off
};

struct PenSnap {
    Report r;               // last pen / out-of-range report (an aux-only report keeps the previous one)
    uint32_t aux = 0;       // tablet keys held right now
    uint8_t raw[64] = {};   // the last report of any kind, as it came off usb
    uint8_t rawLen = 0;
};

struct NoiseSnap {
    int current = 0;
    double samples[NoiseModel::kBuckets] = {};
    double sigmaMm[NoiseModel::kBuckets] = {};
    double quietRadiusMm = 0;
};

class Engine {
public:
    Engine();
    ~Engine();

    void start();
    void stop();
    void rescan();
    void retry_releases() { out_.retry_releases(); }

    const TabletSpec* device() const { return dev_.load(std::memory_order_acquire); }
    const Identifier* identifier() const { return ident_.load(std::memory_order_acquire); }

    Profile profile() const;
    bool profile_saved() const;
    void set_profile(const Profile& p);
    void preview(std::optional<Profile> p);
    bool save();
    bool reload();

    Screen screen() const;
    bool refresh_screen();

    void set_debug(bool on) { debug_.store(on, std::memory_order_relaxed); }
    Stats stats();
    uint64_t report_count() const { return total_.load(std::memory_order_relaxed); }
    bool pen(PenSnap& out, uint32_t* seq = nullptr) const;

    NoiseSnap noise() const;
    bool reset_noise();
    void save_noise();

    // Only the pipe reader owns this cache. The tablet thread never builds frames.
    struct HeatView {
        std::vector<uint32_t> cells;
        int cols = 0, rows = 0;
        uint32_t id = 0, peak = 0;
    };
    std::string heat_block(HeatView& view, uint32_t id = 0, uint32_t base = 0) const;
    void set_playing(bool value) { playing_.store(value, std::memory_order_relaxed); }
    void reset_heat() { resetHeat_.store(true, std::memory_order_release); }
    int64_t last_heat_cell() const { return resetHeat_.load() ? 0 : lastCell_.load(std::memory_order_relaxed); }

    void capture_start();
    void capture_stop();
    std::string capture_result();

    std::function<void()> on_change;

private:
    friend struct EngineTest;
    // The IPC thread owns storage. The reader may only append while in state 2.
    struct Sample { int64_t time; double x, y, noise; };
    std::vector<Sample> samples_;
    Profile traceProfile_;
    std::atomic<int> capture_{0}; // idle, armed, appending
    int64_t captureEnd_ = 0;
    void sample(int64_t t, double x, double y, int band);
    void run();
    bool try_open();
    bool open_and_init(const HidInfo& info, const TabletSpec& t, const Identifier& id, const std::vector<HidInfo>& all);
    void close_device();
    void process(const uint8_t* buf, int n, int64_t t);
    void pickup_settings();
    void release_pen();
    void release_all();
    std::wstring profile_path(const TabletSpec& d) const;
    void load_noise(const TabletSpec& d);

    // shared, guarded by mu_
    mutable std::mutex mu_;
    Profile profile_;
    std::optional<Profile> preview_;
    bool saved_ = false;
    Screen screen_;

    std::atomic<const TabletSpec*> dev_{nullptr};
    std::atomic<const Identifier*> ident_{nullptr};
    std::atomic<bool> dirty_{false};
    std::atomic<bool> debug_{false};
    std::atomic<bool> resetHeat_{false};
    HANDLE noiseRequest_ = nullptr, noiseDone_ = nullptr;
    std::mutex noiseRequestMu_;
    std::atomic<bool> pendingNoise_{false};
    bool noiseApplied_ = false;
    void finish_noise_reset(bool apply);
    std::mutex profileFileMu_;
    std::atomic<uint64_t> total_{0};
    HANDLE stopEv_ = nullptr, rescanEv_ = nullptr;
    HANDLE arrivalEv_ = nullptr;  // windows signals it when any hid device appears (plug-in, wake from sleep)
    void* devNotify_ = nullptr;   // HCMNOTIFICATION
    std::thread th_;

    // reader thread only
    HidDevice hid_;
    const TabletSpec* spec_ = nullptr;
    const Identifier* id_ = nullptr;
    ParserState pstate_;
    std::vector<uint8_t> buf_;
    Profile live_;
    Mapper map_;
    Filters filt_;
    RadialFollow rf_;
    Output out_;
    bool tipDown_ = false, tipIsEraser_ = false;
    uint8_t penDown_ = 0;
    uint32_t auxDown_ = 0;
    int64_t lastReport_ = 0;
    NoiseModel noise_;  // learns the report period itself
    std::atomic<int> noiseBand_{0};
    double noiseSavedN_ = -1;  // samples in the file on disk, to skip writes when nothing new was learned
    std::mutex noiseFileMu_;   // save_noise (housekeeping, every minute) against load_noise (reader, a tablet appeared)

    // report timestamps + own processing time, single writer
    static constexpr uint32_t kRing = 4096;
    std::atomic<int64_t> ring_[kRing]{};
    std::atomic<uint32_t> cost_[kRing]{};
    // High word = report id, low word = 0 pending, ticks+1 sent, UINT32_MAX excluded.
    std::atomic<uint64_t> latency_[kRing]{};
    std::atomic<uint32_t> measureStart_{0};
    void sent(uint32_t id, int64_t t);
    std::atomic<uint32_t> head_{0};
    double peak_ = 0;

    // heatmap: 1 mm cells, single writer
    static constexpr int kHeatW = 256, kHeatH = 160, kTrail = 360;
    std::atomic<uint32_t> heat_[kHeatH][kHeatW]{};
    struct TrailPoint { std::atomic<float> x{}, y{}; std::atomic<uint32_t> n{}; };
    TrailPoint trail_[kTrail] = {};
    std::atomic<uint32_t> trailHead_{0};
    double trailX_ = 0, trailY_ = 0;
    uint32_t trailN_ = 0;
    std::atomic<bool> playing_{false};
    const TabletSpec* heatDevice_ = nullptr;
    std::atomic<int64_t> heatTicks_{0};
    std::atomic<int64_t> lastCell_{0};
    int64_t trailTicks_ = 0, lastHeat_ = 0;

    // latest pen state for the debug view, seqlock, single writer
    mutable std::atomic<uint32_t> snapSeq_{0};
    PenSnap snap_;  // only the reader touches this staging copy
    static constexpr size_t kWords = (sizeof(PenSnap) + 7) / 8;
    std::atomic<uint64_t> snapWords_[kWords]{};

    // ---------------------------------------------------------------- output-rate stage
    void async_run();
    struct AsyncCfg {
        bool devocub = false, resample = false, immediate = false;
        double hz = 1000, predict = 0.5;
        Mapper map;
        int vw = 1, vh = 1, vx = 0, vy = 0;
        bool useCursorPos = false;
    };
    // Serialize predictions and Devocub clock changes with the reader.
    std::mutex outputMu_;
    Output immediateOut_;
    PredictionBudget predictionBudget_; // protected by outputMu_
    std::mutex asyncMu_;
    AsyncCfg asyncCfg_;
    std::atomic<uint32_t> asyncVer_{0};
    std::atomic<bool> asyncOn_{false};
    std::atomic<bool> asyncIdle_{true};
    HANDLE asyncWake_ = nullptr;
    std::thread asyncTh_;
    // latest target from the reader thread (seqlock)
    std::atomic<uint32_t> tgtSeq_{0}, tgtId_{0}, tgtVer_{0};
    std::atomic<float> tgtX_{0}, tgtY_{0};
    std::atomic<int64_t> tgtT_{0}, tgtStroke_{0};
    DevocubClock dcClock_; // reader only
    Devocub dc_; // protected by outputMu_ across clock changes
    std::atomic<int64_t> lastPen_{0};
    std::atomic<float> reportMsAvg_{0};
    std::atomic<uint32_t> outTicks_{0};
    int64_t outTicksAt_ = 0;
    uint32_t outTicksPrev_ = 0, movesPrev_ = 0;
    std::atomic<uint32_t> readerMoves_{0}, timerMoves_{0};
    uint32_t edgeVersion_ = 0; // under outputMu_, invalidates timer's cached position
};

} // namespace nib
