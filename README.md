# nib

[![Latest release](https://img.shields.io/github/v/release/morgunosu/nib)](https://github.com/morgunosu/nib/releases/latest)
[![Windows downloads](https://img.shields.io/github/downloads/morgunosu/nib/latest/*-win-x64.zip?label=Windows&color=2ea44f&cacheSeconds=3600)](https://github.com/morgunosu/nib/releases/download/v0.6.5/nib-0.6.5-5b-win-x64.zip)
[![Linux downloads](https://img.shields.io/github/downloads/morgunosu/nib/latest/*-linux-x86_64.tar.gz?label=Linux&color=64748b&cacheSeconds=3600)](https://github.com/morgunosu/nib/releases/download/v0.6.5/nib-0.6.5-5b-linux-x86_64.tar.gz)
[![All release asset downloads](https://img.shields.io/github/downloads/morgunosu/nib/total?label=asset%20downloads)](https://github.com/morgunosu/nib/releases)
[![README views](https://hits.sh/github.com/morgunosu/nib.svg?label=README%20views&color=64748b)](https://hits.sh/github.com/morgunosu/nib/)
[![Stars](https://img.shields.io/github/stars/morgunosu/nib?style=flat)](https://github.com/morgunosu/nib/stargazers)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

A tablet driver for osu! with a native C++ engine. Windows and Linux share the Avalonia desktop interface. Linux support is experimental.

**Troubleshooting** � Open **by morgun** or **log** and choose **save diagnostics** after reproducing a problem. Review the local ZIP before sending it to `.morgun.` on Discord. It includes device details, area, filters and recent events. Windows also records input failures and gameplay detection. Nothing is uploaded automatically.

| Download 0.6.5 (5b) | What's included |
|---|---|
| [Windows x64 · ZIP](https://github.com/morgunosu/nib/releases/download/v0.6.5/nib-0.6.5-5b-win-x64.zip) | Desktop UI, tray, profiles, filters, replay analysis and statistics |
| [Linux x86-64 · tar.gz](https://github.com/morgunosu/nib/releases/download/v0.6.5/nib-0.6.5-5b-linux-x86_64.tar.gz) | Desktop UI and CLI, profiles, filters, lab, replay analysis and statistics |

[Release notes and SHA-256](https://github.com/morgunosu/nib/releases/tag/v0.6.5) · [Linux setup](linux/README.md) · [Supported tablets](#supported-tablets) · [OpenTabletDriver comparison](#nib-vs-opentabletdriver) · [Screenshots](#screenshots) · [Руководство на русском](README.txt) · [Quiet filter](README-quiet.txt)

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/area-light.png">
  <img src="docs/screenshots/area-dark.png" alt="Tablet heatmap and display mapping with the suggested area outlined in gold">
</picture>

The cyan region shows which pen movements count toward the suggested position. Grey marks are excluded. View the [dark theme](docs/screenshots/area-dark.png) or [light theme](docs/screenshots/area-light.png).

## Getting started

### Windows

Extract the release ZIP, close other tablet drivers and run `nib.exe`. Select your display and tablet area, then save your profile. Closing the window keeps nib in the system tray. The executable is unsigned.

### Linux

Built on Ubuntu 24.04 x86-64. See [Arch Linux dependencies](linux/README.md#arch-linux-x86-64) for the same archive. From the download directory, run

```sh
tar -xzf nib-0.6.5-5b-linux-x86_64.tar.gz
cd nib-linux
./nib
```

Run `./nib-linux --list` for the command-line driver. Use the pen node it prints in place of `event7`. Try `./nib-linux /dev/input/event7 --dry-run` before enabling cursor output. See [Linux permissions and filters](linux/README.md) and [Ubuntu tests](https://github.com/morgunosu/nib/actions/workflows/linux.yml). Hardware testing on Linux is pending. Use X11 or XWayland. The [desktop tests](https://github.com/morgunosu/nib/actions/workflows/desktop.yml) use Xvfb and simulated input. The benchmarks below apply to Windows.

## What you can do

- **Area** — see where you move the pen during gameplay and preview a suggested position based on the active region.
- **Filters** — record a pen movement and compare raw and filtered paths before changing your settings.
- **Stats** — track scores from osu!stable and osu!lazer. Select a score with a local replay to inspect misses.
- **Lab** — step through a possible note lock in slow motion with the cursor, key presses and object numbers visible.

Replay analysis estimates causes using the replay and beatmap. It can differ from the game's judgements, especially on sliders and with custom mods.

## Supported tablets

**Windows** includes 364 [tablet configurations](core/src/devices.gen.cpp) across 28 brands. Only the **Wacom CTL-472** has been verified on hardware with nib. Other entries come from OpenTabletDriver configurations. Support can vary with the USB interface and firmware.

**Linux** uses the kernel's evdev pen devices. Run `./nib-linux --list` to find compatible pen nodes. The Windows list below does not guarantee Linux support.

<details>
<summary>Show all 364 configurations by brand</summary>

| Brand | Configurations | Models |
|---|---:|---|
| Acepen | 2 | Acepen AP1060, Acepen AP906 |
| Adesso | 1 | Adesso Cybertablet K8 |
| Artisul | 9 | Artisul A1201, Artisul A801, Artisul AP604, Artisul D16<br>Artisul D16 Pro, Artisul D22, Artisul D22S, Artisul M0610<br>Artisul M0610 Pro |
| Bosto | 1 | Bosto BT-12HD |
| Fansjoy | 1 | Fansjoy FJ-S1 |
| FlooGoo | 1 | FlooGoo FMA100 |
| Gaomon | 28 | Gaomon 1060 Pro, Gaomon GM116HD, Gaomon GM156HD, Gaomon GM156HD (16K)<br>Gaomon M106K, Gaomon M106K Pro, Gaomon M10K, Gaomon M10K Pro<br>Gaomon M1220, Gaomon M1230, Gaomon M5, Gaomon M5 V2<br>Gaomon M6, Gaomon M7, Gaomon M8, Gaomon M8 (Variant 2)<br>Gaomon PD1161, Gaomon PD1320, Gaomon PD156 Pro, Gaomon PD1560<br>Gaomon PD1561, Gaomon PD2200, Gaomon S56K, Gaomon S620<br>Gaomon S620 (16K), Gaomon S630, Gaomon S830, Gaomon WH851 |
| Genius | 4 | Genius G-Pen 560, Genius G-Pen F509, Genius i405x, Genius i608x |
| Huion | 81 | Huion 1060 Plus, Huion 420, Huion G10T, Huion G930L<br>Huion GC610, Huion GT-156HD, Huion GT-156HD V2, Huion GT-191 V2<br>Huion GT-220 V2, Huion GT-220 V2 (2048), Huion GT-221, Huion GT-221 Pro<br>Huion H1060P, Huion H1061P, Huion H1161, Huion H320M<br>Huion H420, Huion H420X, Huion H430P, Huion H580X<br>Huion H610 Pro, Huion H610 Pro V2, Huion H610 Pro V3, Huion H610X<br>Huion H640P, Huion H641P, Huion H642, Huion H690<br>Huion H950P, Huion H950P (16K), Huion H951P, Huion HC16<br>Huion HC16 (Variant 2), Huion HS610, Huion HS611, Huion HS64<br>Huion HS95, Huion Kamvas 12, Huion Kamvas 13, Huion Kamvas 13 (Gen 3)<br>Huion Kamvas 16, Huion Kamvas 16 (2021), Huion Kamvas 16 (Gen 3), Huion Kamvas 20<br>Huion Kamvas 22, Huion Kamvas 22 Plus, Huion Kamvas 24, Huion Kamvas 24 Plus<br>Huion Kamvas Pro 12, Huion Kamvas Pro 13, Huion Kamvas Pro 13 (2.5k), Huion Kamvas Pro 16<br>Huion Kamvas Pro 16 (2.5k), Huion Kamvas Pro 16 (4k), Huion Kamvas Pro 16 Plus (4k), Huion Kamvas Pro 16 V2<br>Huion Kamvas Pro 19 (4K), Huion Kamvas Pro 20, Huion Kamvas Pro 22 (2019), Huion Kamvas Pro 24<br>Huion Kamvas Pro 24 (4K), Huion Kamvas Pro 24 (Gen 3), Huion Kamvas Pro 27, Huion KD200<br>Huion L310, Huion L610, Huion New 1060 Plus, Huion New 1060 Plus (2048)<br>Huion Note X10, Huion Q11K, Huion Q11K V2, Huion Q620M<br>Huion Q630M, Huion RDS-160, Huion RDS-220, Huion RTE-100<br>Huion RTM-500, Huion RTP-700, Huion WH1409, Huion WH1409 V2<br>Huion WH1409 V2 (Variant 2) |
| KENTING | 1 | KENTING K5540 |
| LetSketch | 2 | LetSketch WP9620C, LetSketch WP9622C |
| LifeTec | 1 | LifeTec LT9570 |
| Monoprice | 3 | Monoprice 10594, Monoprice 21826, Monoprice MP1060-HA60 |
| Parblo | 16 | Parblo A609, Parblo A610, Parblo A610 Plus, Parblo A610 Pro<br>Parblo A610 Pro (Variant 2), Parblo A640, Parblo A640 V2, Parblo Intangbo M<br>Parblo Intangbo S, Parblo Intangbo SW, Parblo Ninos M, Parblo Ninos N10B<br>Parblo Ninos N4, Parblo Ninos N7, Parblo Ninos N7B, Parblo Ninos S |
| RobotPen | 1 | RobotPen T9A |
| Silvercrest | 1 | Silvercrest SGT 10.6 A2 |
| Trust | 1 | Trust Flex Design Tablet |
| Turcom | 1 | Turcom TS-6580 |
| UC-Logic | 3 | UC-Logic 1060N, UC-Logic PF1209, UC-Logic TWMNA62 |
| UGEE | 10 | UGEE M708, UGEE M708 V2, UGEE M708 V3, UGEE M808<br>UGEE M908, UGEE S1060, UGEE S640, UGEE U1200<br>UGEE U1600, UGEE UE16 |
| VEIKK | 18 | VEIKK A15, VEIKK A15 Pro, VEIKK A15 V2, VEIKK A30<br>VEIKK A30 V2, VEIKK A50, VEIKK A50 (Variant 2), VEIKK S640<br>VEIKK S640 V2, VEIKK VK1060, VEIKK VK1060PRO, VEIKK VK1200<br>VEIKK VK2200PRO, VEIKK VK430, VEIKK VK430 V2, VEIKK VK640<br>VEIKK VK850, VEIKK Voila (VO1060) |
| ViewSonic | 2 | ViewSonic Woodpad PF0730, ViewSonic Woodpad PF1030 |
| Wacom | 95 | Wacom Cintiq 12WX (DTZ-1200W), Wacom Cintiq 13HD (DTK-1300), Wacom Cintiq 13HD Touch (DTH-1300), Wacom Cintiq 16 (DTK-1660)<br>Wacom Cintiq 18SX (PL-800-U), Wacom Cintiq 21UX (DTK-2100), Wacom Cintiq 21UX (DTZ-2100), Wacom Cintiq 22HD (DTK-2200)<br>Wacom Cintiq 22HD Touch (DTH-2200), Wacom Cintiq 27QHD (DTH-2700), Wacom Cintiq Pro 22 (DTH-227), Wacom Cintiq Pro 27 (DTH-271)<br>Wacom Cintiq Pro 32 (DTH-3220), Wacom CTC-4110WL, Wacom CTC-6110WL, Wacom CTE-430<br>Wacom CTE-440, Wacom CTE-450, Wacom CTE-460, Wacom CTE-630<br>Wacom CTE-640, Wacom CTE-650, Wacom CTE-660, Wacom CTF-430<br>Wacom CTH-300, Wacom CTH-301, Wacom CTH-460, Wacom CTH-461<br>Wacom CTH-470, Wacom CTH-480, Wacom CTH-490, Wacom CTH-661<br>Wacom CTH-670, Wacom CTH-680, Wacom CTH-690, Wacom CTK-4120<br>Wacom CTL-4100, Wacom CTL-4100WL, Wacom CTL-460, Wacom CTL-470<br>Wacom CTL-471, Wacom CTL-472, Wacom CTL-480, Wacom CTL-490<br>Wacom CTL-6100, Wacom CTL-6100WL, Wacom CTL-671, Wacom CTL-672<br>Wacom CTL-680, Wacom CTL-690, Wacom DTC-121, Wacom DTC-133<br>Wacom DTH-1320, Wacom ET-0405-U, Wacom ET-0405A-U, Wacom FT-0405-U<br>Wacom GD-0405-U, Wacom GD-0608-U, Wacom GD-0912-U, Wacom GD-1212-U<br>Wacom GD-1218-U, Wacom Movink 13 (DTH-135), Wacom MTE-450, Wacom PTH-450<br>Wacom PTH-451, Wacom PTH-460, Wacom PTH-650, Wacom PTH-651<br>Wacom PTH-660, Wacom PTH-850, Wacom PTH-851, Wacom PTH-860<br>Wacom PTK-1240, Wacom PTK-440, Wacom PTK-450, Wacom PTK-470<br>Wacom PTK-540WL, Wacom PTK-640, Wacom PTK-650, Wacom PTK-670<br>Wacom PTK-840, Wacom PTK-870, Wacom PTU-600U, Wacom PTZ-1230<br>Wacom PTZ-1231W, Wacom PTZ-430, Wacom PTZ-431W, Wacom PTZ-630<br>Wacom PTZ-631W, Wacom PTZ-930, Wacom XD-0405-U, Wacom XD-0608-U<br>Wacom XD-0912-U, Wacom XD-1212-U, Wacom XD-1218-U |
| Waltop | 1 | Waltop Slim Tablet 5.8' |
| XenceLabs | 2 | XenceLabs Pen Tablet Medium, XenceLabs Pen Tablet Small |
| XENX | 3 | XENX P1-640, XENX P3-1060, XENX X1-640 |
| XOPPOX | 1 | XOPPOX D161 |
| XP-Pen | 74 | XP-Pen Artist 10 (2nd Gen), XP-Pen Artist 10S, XP-Pen Artist 12, XP-Pen Artist 12 (2nd Gen)<br>XP-Pen Artist 12 Pro, XP-Pen Artist 13 (2nd Gen), XP-Pen Artist 13.3, XP-Pen Artist 13.3 Pro<br>XP-Pen Artist 13.3 Pro V2, XP-Pen Artist 15.6, XP-Pen Artist 15.6 Pro, XP-Pen Artist 15.6 Pro V2<br>XP-Pen Artist 16, XP-Pen Artist 16 (2nd Gen), XP-Pen Artist 16 Pro, XP-Pen Artist 22 (2nd Gen)<br>XP-Pen Artist 22HD, XP-Pen Artist 22R Pro, XP-Pen Artist 24, XP-Pen Artist 24 Pro<br>XP-Pen Artist Pro 14 (Gen2), XP-Pen Artist Pro 16 (Gen2), XP-Pen Artist Pro 16TP, XP-Pen Artist Pro 19 (Gen2)<br>XP-Pen Artist Pro 22 (Gen2), XP-Pen Artist Pro 24 (Gen2), XP-Pen Artist Ultra 14, XP-Pen Artist Ultra 16<br>XP-Pen Deco 01, XP-Pen Deco 01 V2, XP-Pen Deco 01 V2 (Variant 2), XP-Pen Deco 01 V3<br>XP-Pen Deco 01 V3 (Variant 2), XP-Pen Deco 02, XP-Pen Deco 03, XP-Pen Deco 640 (IT640)<br>XP-Pen Deco Fun L (CT1060), XP-Pen Deco Fun S (CT640), XP-Pen Deco Fun XS (CT430), XP-Pen Deco L<br>XP-Pen Deco LW, XP-Pen Deco LW (Variant 2), XP-Pen Deco M, XP-Pen Deco mini4<br>XP-Pen Deco mini7, XP-Pen Deco mini7 V2, XP-Pen Deco mini7W V2, XP-Pen Deco MW<br>XP-Pen Deco Pro LW Gen2, XP-Pen Deco Pro Medium, XP-Pen Deco Pro MW, XP-Pen Deco Pro MW Gen2<br>XP-Pen Deco Pro Small, XP-Pen Deco Pro SW, XP-Pen Deco Pro XLW Gen2, XP-Pen Innovator 16<br>XP-Pen Star 02, XP-Pen Star 03, XP-Pen Star 03 Pro, XP-Pen Star 03 V2<br>XP-Pen Star 05 V3, XP-Pen Star 06, XP-Pen Star 06C, XP-Pen Star G430<br>XP-Pen Star G430S, XP-Pen Star G430S V2, XP-Pen Star G540, XP-Pen Star G540 Pro<br>XP-Pen Star G640, XP-Pen Star G640 (Variant 2), XP-Pen Star G640S, XP-Pen Star G960<br>XP-Pen Star G960S, XP-Pen Star G960S Plus |

</details>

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
