# nib

[![Latest release](https://img.shields.io/github/v/release/morgunosu/nib)](https://github.com/morgunosu/nib/releases/latest)
[![0.6.1 ZIP downloads](https://img.shields.io/github/downloads/morgunosu/nib/v0.6.1/nib-0.6.1-5b-win-x64.zip?label=0.6.1%20ZIP&color=2ea44f)](https://github.com/morgunosu/nib/releases/tag/v0.6.1)
[![All release asset downloads](https://img.shields.io/github/downloads/morgunosu/nib/total?label=asset%20downloads)](https://github.com/morgunosu/nib/releases)
[![README views](https://hits.sh/github.com/morgunosu/nib.svg?label=README%20views&color=64748b)](https://hits.sh/github.com/morgunosu/nib/)
[![Stars](https://img.shields.io/github/stars/morgunosu/nib?style=flat)](https://github.com/morgunosu/nib/stargazers)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

A Windows tablet driver for osu! with a native C++ input engine and a separate desktop UI.

[Download for Windows x64](https://github.com/morgunosu/nib/releases/latest) · [OpenTabletDriver comparison](#nib-vs-opentabletdriver) · [Screenshots](#screenshots) · [Руководство на русском](README.txt) · [Quiet filter](README-quiet.txt)

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/area-light.png">
  <img src="docs/screenshots/area-dark.png" alt="Tablet heatmap and display mapping with the suggested area outlined in gold">
</picture>

The cyan region shows which pen movements count toward the suggested position. Grey marks are excluded. View the [dark theme](docs/screenshots/area-dark.png) or [light theme](docs/screenshots/area-light.png).

## Getting started

Extract the release ZIP, close other tablet drivers and run `nib.exe`. Select your display and tablet area, then save your profile. Closing the window keeps nib in the system tray. The executable is unsigned.

## What you can do

- **Area** — see where you move the pen during gameplay and preview a suggested position based on the active region.
- **Filters** — record a pen movement and compare raw and filtered paths before changing your settings.
- **Stats** — track scores from osu!stable and osu!lazer. Select a score with a local replay to inspect misses.
- **Lab** — step through a possible note lock in slow motion with the cursor, key presses and object numbers visible.

Replay analysis estimates causes using the replay and beatmap. It can differ from the game's judgements, especially on sliders and with custom mods. The driver includes 364 tablet configurations. Hardware testing has been limited to the Wacom CTL-472.

## nib vs OpenTabletDriver

On this PC, nib processed Devocub reports faster under CPU load. OpenTabletDriver's Temporal Resampler had smaller latency spikes than nib's Immediate mode under the same load.

**P99 processing time in microseconds** · Lower is better. Each figure is the average of two runs.

| Filter | nib idle | OTD idle | nib under load | OTD under load |
|---|---:|---:|---:|---:|
| No filters | 234.8 | 248.3 | 200.1 | 345.9 |
| Radial / closest OTD equivalent | 256.1 | 283.1 | 213.0 | 437.1 |
| Radial Follow | 212.3 | 244.5 | 276.3 | 387.4 |
| Devocub | 243.6 | 1,227.3 | 289.8 | 1,167.7 |
| Devocub + prediction | 283.9 | 1,240.9 | 256.3 | 1,284.4 |
| Immediate / Temporal Resampler | 334.9 | 423.1 | 2,913.6 | 613.5 |

With Devocub set to 1,000 Hz and 15 ms smoothing under load, **2,000 of 2,000** reports had a separate cursor output in nib and **1,957 of 2,000** in OTD. A merged output does not imply a lost USB report.

<details>
<summary>Test setup and limitations</summary>

- A nib 0.6.1 development build and OpenTabletDriver 0.6.8.1 replayed the same synthetic Wacom CTL-472 path at a nominal 1,000 Hz. Each run used 200 warm-up reports and 1,000 measured reports. The second run reversed driver order.
- Timing starts when the generator hands off a report and ends after the first associated Windows <code>SendInput</code> call. It excludes physical input, smoothing lag and display latency. Reports without a separate output are excluded from the percentiles.
- Idle means no added CPU load. Under load, each available logical processor had a worker computing for 8 ms and requesting 1 ms of sleep. Actual scheduling varied.
- Radial and Immediate use approximate counterparts. The Immediate results predate two further scheduling changes in 0.6.1. Those changes have yet to be tested together with real Windows output.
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

## Data

Profiles and history stay under `%APPDATA%\nib`. The app reads local osu! data for replay analysis. Optional osu! API sync uses your own credentials. The client secret is stored in Windows Credential Manager. Review logs and screenshots for personal details before sharing them.

## Build

Use Windows x64 with an x86-64-v2 processor, the .NET 10 SDK and MinGW-w64 (GCC 13 or newer with mingw32-make and windres). From the repository root in PowerShell run

```powershell
.\build.ps1
```

The script builds the core, runs native regression tests and publishes the self-contained application to dist/nib. The generated device table is checked in.

## License

[GPL-3.0-only](LICENSE). See [third-party credits and licenses](THIRD-PARTY.txt) for device data, parsers, filters, fonts and runtime dependencies.
