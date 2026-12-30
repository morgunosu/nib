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
