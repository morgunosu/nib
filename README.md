# nib

[![Latest release](https://img.shields.io/github/v/release/morgunosu/nib)](https://github.com/morgunosu/nib/releases/latest)
[![Windows downloads](https://img.shields.io/github/downloads/morgunosu/nib/v0.6.4/nib-0.6.4-5b-win-x64.zip?label=Windows&color=2ea44f)](https://github.com/morgunosu/nib/releases/download/v0.6.4/nib-0.6.4-5b-win-x64.zip)
[![Linux downloads](https://img.shields.io/github/downloads/morgunosu/nib/v0.6.4/nib-0.6.4-5b-linux-x86_64.tar.gz?label=Linux&color=64748b)](https://github.com/morgunosu/nib/releases/download/v0.6.4/nib-0.6.4-5b-linux-x86_64.tar.gz)
[![All release asset downloads](https://img.shields.io/github/downloads/morgunosu/nib/total?label=asset%20downloads)](https://github.com/morgunosu/nib/releases)
[![README views](https://hits.sh/github.com/morgunosu/nib.svg?label=README%20views&color=64748b)](https://hits.sh/github.com/morgunosu/nib/)
[![Stars](https://img.shields.io/github/stars/morgunosu/nib?style=flat)](https://github.com/morgunosu/nib/stargazers)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

A tablet driver for osu! with a native C++ engine. Windows and Linux share the Avalonia desktop interface. Linux support is experimental.

| Download 0.6.4 (5b) | What's included |
|---|---|
| [Windows x64 · ZIP](https://github.com/morgunosu/nib/releases/download/v0.6.4/nib-0.6.4-5b-win-x64.zip) | Desktop UI, tray, profiles, filters, replay analysis and statistics |
| [Linux x86-64 · tar.gz](https://github.com/morgunosu/nib/releases/download/v0.6.4/nib-0.6.4-5b-linux-x86_64.tar.gz) | Desktop UI and CLI, profiles, filters, lab, replay analysis and statistics |

[Release notes and SHA-256](https://github.com/morgunosu/nib/releases/tag/v0.6.4) · [Linux setup](linux/README.md) · [OpenTabletDriver comparison](#nib-vs-opentabletdriver) · [Screenshots](#screenshots) · [Руководство на русском](README.txt) · [Quiet filter](README-quiet.txt)

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/area-light.png">
  <img src="docs/screenshots/area-dark.png" alt="Tablet heatmap and display mapping with the suggested area outlined in gold">
</picture>

The cyan region shows which pen movements count toward the suggested position. Grey marks are excluded. View the [dark theme](docs/screenshots/area-dark.png) or [light theme](docs/screenshots/area-light.png).

## Getting started

### Windows

Extract the release ZIP, close other tablet drivers and run `nib.exe`. Select your display and tablet area, then save your profile. Closing the window keeps nib in the system tray. The executable is unsigned.

### Linux

Built on Ubuntu 24.04 x86-64. From the download directory, run

```sh
tar -xzf nib-0.6.4-5b-linux-x86_64.tar.gz
cd nib-linux
./nib
```

Run `./nib-linux --list` for the command-line driver. Use the pen node it prints in place of `event7`. Try `./nib-linux /dev/input/event7 --dry-run` before enabling cursor output. See [Linux permissions and filters](linux/README.md) and [Ubuntu tests](https://github.com/morgunosu/nib/actions/workflows/linux.yml). Hardware testing on Linux is pending. Use X11 or XWayland. The [desktop tests](https://github.com/morgunosu/nib/actions/workflows/desktop.yml) use Xvfb and simulated input. The benchmarks below apply to Windows.

## What you can do

- **Area** — see where you move the pen during gameplay and preview a suggested position based on the active region.
- **Filters** — record a pen movement and compare raw and filtered paths before changing your settings.
- **Stats** — track scores from osu!stable and osu!lazer. Select a score with a local replay to inspect misses.
- **Lab** — step through a possible note lock in slow motion with the cursor, key presses and object numbers visible.

Replay analysis estimates causes using the replay and beatmap. It can differ from the game's judgements, especially on sliders and with custom mods. The driver includes 364 tablet configurations. Hardware testing has been limited to the Wacom CTL-472.

## nib vs OpenTabletDriver

### Immediate in 0.6.2 vs OTD Temporal Resampler

Under CPU load, all three builds produced a separate cursor output for every measured report. In this test, nib 0.6.2 had no sends taking 1 ms or longer. The change in P99 from 0.6.1 was small.

| Driver | Idle P99 (µs) | Loaded P50 (µs) | Loaded P99 (µs) | Loaded max (µs) | ≥ 1 ms under load |
|---|---:|---:|---:|---:|---:|
| nib 0.6.1 | 356.5 | 71.9 | 335.8 | 1,026.2 | 1 / 8,000 |
| **nib 0.6.2** | **367.8** | **72.6** | **332.7** | **847.5** | **0 / 8,000** |
| OTD 0.6.8.1 | 790.5 | 149.0 | 861.6 | 2,979.6 | 44 / 8,000 |

Both modes used a 2,000 Hz output setting and different prediction algorithms. Percentiles pool 4,000 reports per driver at idle and 8,000 under load. The same PC ran all tests. Results can vary with Windows scheduling and hardware.

[First series](docs/immediate-first.csv) · [Load confirmation](docs/immediate-load.csv) · [Pooled results](docs/immediate-pooled.csv)

The CSV files label 0.6.1 as `base061`, the 0.6.2 engine as `candidate` and the earlier development baseline as `before`.

### Other filters from the earlier benchmark

**P99 processing time in microseconds** · Lower is better. Each figure is the average of two runs.

| Filter | nib idle | OTD idle | nib under load | OTD under load |
|---|---:|---:|---:|---:|
| No filters | 234.8 | 248.3 | 200.1 | 345.9 |
| Radial / closest OTD equivalent | 256.1 | 283.1 | 213.0 | 437.1 |
| Radial Follow | 212.3 | 244.5 | 276.3 | 387.4 |
| Devocub | 243.6 | 1,227.3 | 289.8 | 1,167.7 |
| Devocub + prediction | 283.9 | 1,240.9 | 256.3 | 1,284.4 |

With Devocub set to 1,000 Hz and 15 ms smoothing under load, **2,000 of 2,000** reports had a separate cursor output in nib and **1,957 of 2,000** in OTD. A merged output does not imply a lost USB report.

<details>
<summary>Test setup and limitations</summary>

- Both benchmarks replayed the same synthetic Wacom CTL-472 path at a nominal 1,000 Hz. Each run used 200 warm-up reports and 1,000 measured reports. Driver order alternated between runs. The earlier benchmark used a nib 0.6.1 development build and OTD 0.6.8.1.
- Timing starts when the generator hands off a report and ends after the first associated Windows <code>SendInput</code> call. It excludes physical input, smoothing lag and display latency. Reports without a separate output are excluded from the percentiles.
- Idle means no added CPU load. Under load, each available logical processor had a worker computing for 8 ms and requesting 1 ms of sleep. Actual scheduling varied.
- Radial uses an approximate counterpart. The old Immediate rows in the earlier CSV predate the final 0.6.1 scheduler and are superseded by the separate comparison above.
- [Per-run measurements](docs/sendinput.csv) include the earlier nib baseline (<code>before</code>), the tested build (<code>after</code>) and OTD (<code>otd</code>). Load is 0 for idle and 1 for added CPU work.

</details>

## Screenshots

These screenshots use simulated pen movements, a synthetic replay and sample scores. Select an image for the full-size view.

### Replay analysis · misses and note locks

At **0:55.320**, the player tapped on time but stopped 12.5 osu! pixels short of circle **#241**. Select a marker on the timeline to inspect the cursor position at the tap.

[![Miss timeline and cursor falling short of circle 241](docs/screenshots/replay-miss.png)](docs/screenshots/replay-miss.png)

Select **watch chain** to follow the next four taps at 0.25× speed. On **#243**, the cursor is inside the circle and K1 is down, but **#242** may still be blocking the hit.

[![Slow-motion note lock playback with numbered circles, cursor trail, key presses and the chain from 241 to 245](docs/screenshots/notelock-chain.png)](docs/screenshots/notelock-chain.png)

<details>
<summary>Inspect the last miss in the chain</summary>

On **#245**, nib points to **#244** as the possible blocker and links back to **#241** as the first miss.

[![Tap on circle 245 with circle 244 still open](docs/screenshots/replay-notelock.png)](docs/screenshots/replay-notelock.png)

</details>

### Filter replay

Compare the same stroke with raw input in grey, the active profile in green and smoothing alone in orange.

[![Filter replay comparing three pen paths](docs/screenshots/filter-replay.png)](docs/screenshots/filter-replay.png)

| Score trends | Daily scores |
| --- | --- |
| [![Daily accuracy and seven-day trend](docs/screenshots/score-trends.png)](docs/screenshots/score-trends.png) | [![Session summary and individual attempts](docs/screenshots/daily-scores.png)](docs/screenshots/daily-scores.png) |
| Compare daily accuracy with the seven-day trend. | Pick a day to see attempts, misses and combo. |

## Windows data

Profiles and history stay under `%APPDATA%\nib`. The app reads local osu! data for replay analysis. Optional osu! API sync uses your own credentials. The client secret is stored in Windows Credential Manager. Review logs and screenshots for personal details before sharing them.

## Build

**Linux** · Run `make -C linux test` with GCC and Linux userspace headers. See [build instructions](linux/README.md).

**Windows**

Use Windows x64 with an x86-64-v2 processor, the .NET 10 SDK and MinGW-w64 (GCC 13 or newer with mingw32-make and windres). From the repository root in PowerShell run

```powershell
.\build.ps1
```

The script builds the core, runs native regression tests and publishes the self-contained application to dist/nib. The generated device table is checked in.

## License

[GPL-3.0-only](LICENSE). See [third-party credits and licenses](THIRD-PARTY.txt) for device data, parsers, filters, fonts and runtime dependencies.
