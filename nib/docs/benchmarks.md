# Reader timing · 0.6.8 beta

Windows x64 build 26300, AMD Ryzen 5 8400F, Rust 1.101.0, release profile, GNU Windows target. Three runs on the same machine using the Rust release candidate before the beta version label was applied. Background activity and processor power states can affect the results.

## 1,000 reports per second

[The test](../core/rust/synthetic.rs) generates 10-byte CTL-472 hover packets with two triangular sweeps. A worker paces them at 1 ms intervals. Quiet uses automatic strength with settings 5 and 2. Each run drops 1,000 warm-up reports and measures the next 10,000. The timer starts just before locking the engine and ends after processing the report and releasing the lock.

| Mode | Run | Median, µs | p95, µs | p99, µs | p99.9, µs | Max, µs | Late starts |
|---|---:|---:|---:|---:|---:|---:|---:|
| Game | 1 | 0.3 | 1.9 | 3.2 | 5.3 | 52.3 | 0 |
| Game | 2 | 0.2 | 0.3 | 0.4 | 1.2 | 4.1 | 0 |
| Game | 3 | 0.3 | 1.2 | 2.3 | 3.7 | 238.8 | 7 |
| Debug | 1 | 0.3 | 1.2 | 2.8 | 4.8 | 56.7 | 0 |
| Debug | 2 | 0.2 | 0.3 | 0.5 | 2.0 | 7.7 | 0 |
| Debug | 3 | 0.3 | 1.4 | 2.9 | 6.3 | 1016.3 | 3 |
| Stress | 1 | 0.3 | 1.2 | 2.4 | 4.5 | 12.4 | 0 |
| Stress | 2 | 0.3 | 0.5 | 1.7 | 4.5 | 6.0 | 36 |
| Stress | 3 | 0.3 | 0.5 | 0.6 | 2.0 | 3.7 | 0 |

Game runs with gameplay detection set and no stats requests. Debug requests statistics 10 times per second. Stress requests a full state snapshot immediately before every packet to force contention. A late start means the test thread started at least 1 ms behind schedule. That delay is outside the reader timer. The maximum in debug run 3 exceeded the 1 ms interval. All runs processed every generated report.

Output is simulated. The measurement excludes USB polling, HID delivery, the Windows cursor call, game input, rendering and the display. A different tablet or system may behave differently.

## Throughput

Each cell is elapsed time divided by one million reports with a virtual 1 ms input clock. Timing the loop without pacing measures how much work the core does per report. It cannot predict the delay seen by a player.

| Configuration | Run 1, ns | Run 2, ns | Run 3, ns |
|---|---:|---:|---:|
| Default profile | 94.57 | 96.42 | 101.13 |
| Diagnostics enabled | 137.77 | 139.60 | 149.10 |
| Gameplay flag set | 99.59 | 101.23 | 103.52 |
| Quiet, auto | 120.12 | 121.39 | 127.70 |
| Resample, 2,000 Hz immediate | 238.43 | 238.53 | 248.16 |

## Reproduce

Run in the directory containing `core/Cargo.toml` with the [build tools](release.md) on PATH. Leave `NIB_TEST_REPORTS` unset for the generated input. An explicit path overrides it with a raw capture in 10-byte packets.

```powershell
1..3 | ForEach-Object {
    cargo test --release --locked --target x86_64-pc-windows-gnu --manifest-path core/Cargo.toml --lib -- --ignored --nocapture --test-threads=1
    if ($LASTEXITCODE) { throw "Benchmark failed" }
}
```

The console prints nanoseconds. The README takes the median of the three run medians, the median of the three p99 values and the single largest measured duration for each mode.

## Comparing drivers

### CTL-472 parser test

This test measures a small part of the Rust reader. One CTL-472 capture contained 11,999 ten-byte pen reports, 11,995 distinct coordinate pairs, and a mean rate of 999.75 Hz. The recording stays private. Each program loaded it into memory once, then decoded entire passes with no pacing, filter, mapping, cursor output or UI.

| Parser | Run 1 | Run 2 | Run 3 | All passes | p99 of pass averages |
|---|---:|---:|---:|---:|---:|
| nib 0.6.8 beta | 12.201 | 12.201 | 11.776 | **12.201** | 16.243 |
| NextTabletDriver | 13.009 | 12.884 | 12.976 | **12.976** | 22.369 |
| OpenTabletDriver | 12.868 | 12.851 | 13.026 | **12.918** | 18.393 |

Units are ns per report. Each value through “All passes” is the lower median of elapsed time per pass divided by 11,999. The p99 is also computed over pass averages. Individual packet latency cannot be inferred from those averages.

- The three programs ran in rotating order, once per round over three rounds. Each process discarded 500 warm-up passes and kept 1,000. All 9,000 measured passes produced the same wrapping 64-bit checksum, `17237422607875671511`, with `sum = sum * 31 + x * 65536 + y`.
- [nib](../core/rust/parsers.rs) used Rust 1.101.0, Windows GNU x64, optimization level 3, thin LTO and abort on panic. The harness passed `ParserId::Intuos` through `black_box` to preserve runtime parser selection. [NextTabletDriver](https://github.com/Next-Tablet-Driver/NextTabletDriver/tree/bfd21c6e35a85ebea33326d46c21cefcb5e95159) used its release build and `IntuosParser`. Both Rust loops used `black_box` on input and output. OpenTabletDriver used its 0.6.8.1 source build, `IntuosReportParser`, .NET 10 Release and pre-split byte arrays.
- The differences are small enough for compiler choices and harness overhead to matter. An exploratory Rust build with a compile-time constant parser ID and different optimization flags measured 2.592 ns for nib. That build allows specialization and is excluded from the chart. No driver-wide speedup follows from either measurement.

## Filter traces

Both traces use the beta’s compiled `core/build/nibtest.exe` on generated data. Run these commands from `nib` after building the core.

### Quiet

Use the same generator as the [Quiet guide](../README-quiet.txt) at 1,000 Hz. It generates Gaussian noise with a standard deviation of 25.4 µm per axis and seed 472. The harness supplies the noise estimate directly. Each speed has 30,000 samples, of which the first 500 are discarded.

```powershell
python -c "from tools import quiet_table as q; q.HZ=1000; q.measure(''.join(q.samples()).encode(), 5, 2, True)"
```

The trace plots the X coordinates of stationary samples 500 through 620 inclusive. The RMS measurement pools both axes over all 29,500 retained stationary samples. Raw RMS was 25.4266 µm and Quiet RMS was 10.2267 µm. This gives 59.8% less jitter relative to the measured input. The script reports 40.3% remaining relative to the generator’s nominal 25.4 µm. Mean signed lag was 15.1 µm at 5 mm/s and −1.3 µm at 20 mm/s.

### Devocub

Feed a position and one tick every simulated millisecond. Keep Y at zero. The simple preset uses 15 ms, 1,000 Hz, strength 3, multiplier 1 and offsets 0 and 1. The prediction parameters are 1.1, 1, 3 and 0.3. Each output line is an X/Y pair in millimetres.

```powershell
$positions = @(0) * 8 + @(1..10 | ForEach-Object { 1.5 * $_ }) + @(15) * 15 +
             @(1..10 | ForEach-Object { 15 - 1.5 * $_ }) + @(0) * 15
$trace = $positions | ForEach-Object { "r $_ 0"; "t" }
$trace | .\core\build\nibtest.exe devocub 15 1000 3 1 0 1 0 1.1 1 3 0.3
$trace | .\core\build\nibtest.exe devocub 15 1000 3 1 0 1 1 1.1 1 3 0.3
```

This isolates the filter math. The chart uses ideal ticks, so it cannot measure timer wake-up delays or the rate-matching transition.

## Earlier Windows tests

These runs used the **C++ core**. Their clock stopped after Windows returned from the first associated `SendInput` call. It started at packet handoff for replay and at the end of a shared HID read for live input. Smoothing displacement, sensor latency, USB delivery, the game and the monitor are outside this timing.

### Three drivers without filters

One recorded CTL-472 pass per driver at 1,000 Hz, 152 × 95 mm, 180° rotation and 2560 × 1440 mapping. Of 11,999 packets, 2,000 were warm-up. The processes ran without GUIs. nib used its C++ engine, NextTabletDriver used its parser and pipeline with simplified output, and OpenTabletDriver used a modified daemon with AbsoluteOutputMode.

| Driver | Replay median | Replay p99 | Replay outputs | Live median | Live p99 | Live outputs |
|---|---:|---:|---:|---:|---:|---:|
| nib | 165.4 µs | 521.1 µs | 9,999 | 75.3 µs | 495.3 µs | 9,773 |
| NextTabletDriver | 169.9 µs | 523.3 µs | 9,999 | 68.7 µs | 161.9 µs | 9,999 |
| OpenTabletDriver | 170.7 µs | 524.8 µs | 9,999 | 71.8 µs | 456.1 µs | 9,999 |

Replay medians differed by at most 5.3 µs. nib was slower in the live run and the inputs differed. Its live stream averaged 949.9 Hz versus 999.8 Hz for the other two. A running driver could also move the pointer during live capture. One pass under these conditions cannot establish an overall ranking.

### Devocub and direct output

The [per-run CSV](https://github.com/morgunosu/nib/blob/72122a609e15499ad31543d4d7c2bec56b0956bd/docs/sendinput.csv) uses `after` for the nib 0.6.1 development build and `otd` for OpenTabletDriver 0.6.8.1. Both received the same synthetic 1,000 Hz CTL-472 path. Each run discarded 200 warm-up reports and measured 1,000. Two runs reversed driver order. For CPU load, each logical processor had a worker computing for 8 ms and requesting 1 ms of sleep per cycle.

| Profile under load | nib p99 | OTD p99 | Separate outputs in nib / OTD |
|---|---:|---:|---:|
| Direct | 200.10 µs | 345.90 µs | 2,000 / 2,000 |
| Radial Follow | 276.30 µs | 387.45 µs | 2,000 / 2,000 |
| Devocub | 289.75 µs | 1,167.65 µs | 2,000 / 1,957 |
| Devocub with prediction | 256.30 µs | 1,284.40 µs | 2,000 / 1,964 |

The chart takes the mean of two per-run p99 values. Devocub used 15 ms smoothing and 1,000 Hz output. Only reports with a separate output enter the timing distribution. Multiple reports can contribute to one output, so a smaller output count does not establish USB loss.

### Immediate and Temporal Resampler

In a [separate comparison](https://github.com/morgunosu/nib/blob/72122a609e15499ad31543d4d7c2bec56b0956bd/docs/immediate-pooled.csv), nib 0.6.2 Immediate and OTD Temporal Resampler used 2,000 Hz output with different prediction algorithms. Their pooled p99 values were 367.8 and 790.5 µs at idle (4,000 reports each), then 332.7 and 861.6 µs under load (8,000 each). Under load, 0 nib sends and 44 OTD sends took at least 1 ms.
