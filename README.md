<p align="center"><img src="nib/assets/logo-128.png" width="72" height="72" alt=""></p>

<h1 align="center">nib</h1>

<p align="center">
  <a href="https://github.com/morgunosu/nib/releases/tag/v0.6.8-beta"><img alt="Windows x64 beta 0.6.8" src="https://img.shields.io/badge/windows_x64-0.6.8_beta-87d75f?labelColor=242a27"></a>
  <a href="https://github.com/morgunosu/nib/releases"><img alt="All release asset downloads" src="https://img.shields.io/github/downloads/morgunosu/nib/total?label=asset%20downloads&amp;color=87d75f&amp;labelColor=242a27"></a>
  <a href="https://hits.sh/github.com/morgunosu/nib/"><img alt="README views" src="https://hits.sh/github.com/morgunosu/nib.svg?label=README%20views&amp;color=83c3fa&amp;labelColor=242a27"></a>
  <a href="https://github.com/morgunosu/nib/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/morgunosu/nib?style=flat&amp;color=ffbd79&amp;labelColor=242a27"></a>
  <a href="https://github.com/morgunosu/nib/actions/workflows/windows.yml"><img alt="Windows build and tests" src="https://github.com/morgunosu/nib/actions/workflows/windows.yml/badge.svg?branch=main"></a>
  <a href="nib/LICENSE"><img alt="GPL-3.0-only" src="https://img.shields.io/badge/license-GPL--3.0--only-83c3fa?labelColor=242a27"></a>
</p>

<p align="center">A Windows tablet driver for osu! with a Rust core.<br>
Map your tablet, tune the pen and replay the jumps you missed.</p>

<p align="center"><a href="https://github.com/morgunosu/nib/releases/download/v0.6.8-beta/nib-0.6.8-beta-win-x64.zip"><strong>Download 0.6.8 beta · Windows x64</strong></a> · <a href="https://github.com/morgunosu/nib/releases/latest">Stable</a> · <a href="nib/README.txt">Руководство</a> · <a href="nib/docs/history.md">Changes in 0.6.8-beta</a></p>

## Screenshots

<a href="nib/docs/screenshots/area.png"><img src="nib/docs/screenshots/area.png" width="49%" alt="Tablet heatmap with a proposed rotation and the mapped monitor"></a>
<a href="nib/docs/screenshots/progress.png"><img src="nib/docs/screenshots/progress.png" width="49%" alt="Daily accuracy and the seven-day trend for sample scores"></a>

**Area** shows where your pen moves. Preview a new position before applying it. **Progress** compares your last seven playing days with the previous seven. Both views use sample data. [See the filter controls](nib/docs/screenshots/filters.png).

[Get started](#first-run) · [Benchmarks](#benchmarks) · [Quiet](#quiet) · [Devocub](#modified-devocub) · [Supported tablets](#supported-tablets) · [Build](nib/docs/release.md)

## First run

1. Extract the [Windows x64 beta](https://github.com/morgunosu/nib/releases/download/v0.6.8-beta/nib-0.6.8-beta-win-x64.zip). Stop any other tablet driver and run `nib.exe`. The executable is unsigned.
2. Open **area**, select your monitor and enter the tablet area in millimetres. You can rotate the area, lock its aspect ratio and clip the pointer at its edges.
3. Choose **filters → minimum latency** for direct output. This keeps your area and button bindings. Press **Ctrl+S** to save.
4. Move the pen and check **debug**. Reports per second come from the tablet. Cursor moves per second count successful Windows updates. Setting output to 1,000 Hz cannot make a 133 Hz tablet send more reports.
5. Close the window to play. The driver stays in the tray. Choose **close all** to stop both processes.

**Upgrading from 0.6.7?** Use **close all** before switching builds. Keep the old folder for rollback. Both versions use the same settings and history.

## Benchmarks

### One capture, three parsers

The Rust parser took **12.20 ns per report** in our CTL-472 test. That is **5.6% less time than OpenTabletDriver** and **6.0% less than NextTabletDriver** for this step. All three returned the same coordinate checksum.

![Median time per packet in a batch. nib 12.20 ns, NextTabletDriver 12.98 ns, OpenTabletDriver 12.92 ns.](nib/docs/plots/parser.svg)

The tablet produced 11,999 reports at 999.75 Hz. We replayed that capture in memory, without waiting between packets. The difference is less than one nanosecond per report. This measures decoding cost alone. [Test setup, run medians and earlier Windows comparisons](nib/docs/benchmarks.md#comparing-drivers).

### Rust reader at 1,000 Hz

The next test includes the engine lock, mapping and Quiet on auto. A worker feeds generated reports every millisecond. The reader uses simulated output. USB delivery, Windows cursor calls, osu! and display time fall outside the timer.

| 0.6.8 beta · Ryzen 5 8400F | Median | p99 | Slowest report |
|---|---:|---:|---:|
| Playing | 0.3 µs | 2.3 µs | 238.8 µs |
| Debug · 10 stats requests/s | 0.3 µs | 2.8 µs | 1,016.3 µs |

All reports were processed. One debug sample exceeded the 1 ms report interval. [All nine runs, late starts and reproduction steps](nib/docs/benchmarks.md).

## Quiet

**Quiet is nib’s own filter for sensor noise.** Hold the pen still above a small circle. If the cursor trembles, try **filters → quiet** with **strength 5**, **curve 2** and **auto strength**. Move slowly for a few seconds so nib can learn the noise of your pen.

![Quiet at 1,000 Hz. The green filtered trace stays closer to zero than the grey input trace. RMS noise dropped by 59.8 percent.](nib/docs/plots/quiet.svg)

In our 1,000 Hz simulation, Quiet reduced stationary jitter from **25.43 to 10.23 µm RMS** per axis. The trade-off shows up in slow aim. At 5 mm/s the cursor trailed by **15.1 µm** on average, equivalent to about **3 ms** of motion at that speed. The plot shows the first 120 ms after warm-up. The measurement covers 29,500 samples.

- **Strength** sets the largest radius as a multiple of measured noise. At 25.4 µm of noise, strength 5 gives a radius of 0.127 mm.
- **Curve** controls how much the cursor moves inside that radius. A higher value holds small movements more firmly. Outside it, Quiet passes the pen position through.
- **Auto strength** shrinks the radius as movement rises above the noise floor. If micro-adjustments still feel heavy, lower strength before adding another filter.

nib learns separately for contact and hover heights when the tablet reports them. The CTL-472 uses one hover band. A band needs 400 accepted samples. Until then nib uses the nearest learned band or starts at 30 µm.

[Quiet test method](nib/docs/benchmarks.md#filter-traces) · [Strength and curve tables at 700 Hz · Русский](nib/README-quiet.txt) · [Rust implementation](nib/core/rust/filters.rs)

## Modified Devocub

Devocub holds back small changes in position and gives larger movements more freedom. nib ports the original antichatter math to Rust and changes **when the filter advances**. With a 1,000 Hz tablet and a matching 1,000 Hz output rate, each arriving report can advance the filter directly, without waiting for another timer tick.

![A 15 mm movement with the simple preset. Prediction moves the cursor closer to the pen during the jump and slightly past the target at the turn.](nib/docs/plots/devocub.svg)

The dashed line is a simulated 15 mm jump, a stop and a return. At the end of the outward jump the cursor has travelled **7.87 mm** with prediction off and **8.79 mm** with it on. After the stop, prediction carries the cursor **0.15 mm beyond the target**. Try the same motion in **lab → filter replay** before saving a preset.

| In **filters → output rate → devocub** | What changes |
|---|---|
| **simple** | Start here. 15 ms smoothing, strength 3, multiplier 1, offsets 0 and 1. |
| **low latency** | Keeps your other values and sets offset Y to zero so large movements can pass immediately. |
| **straight** or **smooth** | Try a stronger hold on small deviations. Compare the end of a jump and the first movement back. |
| **prediction** | Leads the pen along its last movement. Turn it off if the cursor overshoots on reversals. |

<details>
<summary>How rate matching works and how we checked the port</summary>

Every 64 positive report intervals, nib compares the mean interval with the requested output period. Within 1.5% it switches to one filter step per report. It stays there until the difference exceeds 3.5%. Otherwise a timer drives the filter. A gap of 30 ms or longer starts a fresh sequence.

The filter math was compared against Devocub’s original plugin across seven settings and 85,781 output ticks. The largest coordinate difference was 0.0005 µm. This checks the filter trajectory. Scheduling and Windows delivery are separate measurements.

[Rate matching](nib/core/rust/engine.rs) · [Filter and prediction](nib/core/rust/devocub.rs) · [Reference tests](nib/tests/DiffTest/Program.cs)

</details>

### Earlier Windows latency tests

With Devocub and prediction under CPU load, the earlier **C++** build recorded **256.30 µs** at p99 against **1,284.40 µs** for OpenTabletDriver, about **80% lower**. Direct output showed a smaller difference. These results predate the Rust port.

![Earlier C++ nib versus OpenTabletDriver. Mean p99 under load for direct output, Radial Follow, Devocub and Devocub with prediction.](nib/docs/plots/sendinput.svg)

The clock ran from handing off each generated report until its first associated Windows `SendInput` call returned. Only separate outputs counted. The timer excludes the sensor, USB, smoothing lag and the screen. [Counts, settings, raw CSV links and other comparisons](nib/docs/benchmarks.md#earlier-windows-tests).

## Tuning the driver

[![The filters page with cursor output, output rate and per-report controls](nib/docs/screenshots/filters.png)](nib/docs/screenshots/filters.png)

| If you want to… | Try this |
|---|---|
| Find a comfortable area | Play a few maps, then open **area → fit position**. Cyan marks the cells used for the suggestion. Grey marks excluded movement. Preview the change before saving. |
| Bind a pen or tablet button | In **buttons**, assign a mouse button, key or shortcut. Set the tip to **none** if you tap with the keyboard. |
| Reduce chatter by a fixed amount | Use **antichatter** to set the radius yourself. **Smooth** adds time-based smoothing. **Radial** and **Radial Follow** control how the cursor follows the pen around a radius. |
| Fill gaps between reports | Choose **resample**. In **immediate** mode, real reports go first and predictions fill the gaps. Reduce prediction if corners overshoot. |
| Compare settings on the same motion | In **lab → filter replay**, record four seconds. Compare raw and filtered positions over time or look at the shift in µm. The preview leaves your live profile alone. |
| Check a game that misses movement | Start with **SendInput**. **SetCursorPos** is available for direct Windows pointer movement. Clicks and keys still use SendInput. |

Quiet, Antichatter, Smooth, Radial and Radial Follow run in that order when enabled. The final output stage can use Devocub or Resample. Save a direct profile in **presets** before experimenting so you can compare one change at a time.

## Practice and replay review

**Lab** runs a full-screen aim test with jumps or a local beatmap. Follow the circles without clicking. Check whether your landings consistently fall short, go long or drift to one side. Compare two areas on the same jumps before applying a suggestion.

**Stats → days** opens a score from your local history. In **progress**, turn on **individual scores** to open a play from the chart. The score supplies the miss count. nib estimates *where* misses happened from the map, cursor and key frames. Overlaps, sliders and missing frames can leave a miss unlocated or suggest extra candidates.

- Open **watch chain** to see the cursor trail, presses and the earlier object that may have blocked a hit. Press **Space** to pause, use the arrow keys to step through frames and **Esc** to return.
- Use **practice** to try a section at 80%, 90% or full speed with a local map and tablet.
- **Hand & setups** compares timing and aim across saved profiles. **Sources** lets you locate osu!stable or enable optional osu! API sync. Local analysis also reads your osu!lazer standard replays and maps in read-only mode.

## Supported tablets

nib includes **364 configurations** derived from OpenTabletDriver’s tablet data. Hardware testing has focused on the **Wacom CTL-472**. The 1,000 Hz capture reflects the test setup. Check your own tablet’s report rate in **debug**. A catalog entry means nib has a matching definition and parser. It does not guarantee that every button has been tested on hardware.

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

## What changed in 0.6.8 beta

The driver core moved from C++ to Rust. It reads the tablet, runs filters and sends cursor updates in a separate process. The window and tray still use C# and Avalonia. Both ship in one portable `nib.exe`.

- **Input.** Direct output skips the filter pipeline. With the window in the tray, the core stops collecting detailed timing samples. Pen input and noise learning continue.
- **Mapping.** Fixed rotated area edges, heatmap scaling and the cursor offset on monitors left of or above the primary display.
- **Profiles.** Saving validates the full update. Loading a preset clears bindings for unused tablet keys.
- **Replay review.** Short sliders and same-millisecond taps use the recorded frame order. The score supplies the total. Estimated locations can still differ from it.

[Full change list](nib/docs/history.md) · [Release notes and SHA-256](https://github.com/morgunosu/nib/releases/tag/v0.6.8-beta)

## Files, troubleshooting and builds

The Rust process reads HID reports, applies the active profile and sends pointer updates. The Avalonia window communicates with it through a local Windows named pipe. The pen keeps working when you close the window to the tray.

| Location | Contents |
|---|---|
| `%APPDATA%\nib` | Settings, presets, maps and learned tablet noise |
| `%APPDATA%\nib\stats` | Score history, profile journal and backups |
| `%LOCALAPPDATA%\nib\core` | Core extracted from the portable executable |
| `%LOCALAPPDATA%\nib` | Core log and UI crash log |

**No cursor?** Close competing tablet drivers, check the report counter in **debug** and test over a normal desktop window. Windows may block a non-elevated driver over an administrator window. For a [bug report](https://github.com/morgunosu/nib/issues), choose **log → save diagnostics** and inspect the ZIP before sharing it.

[Build and run the Windows checks](nib/docs/release.md) · [Benchmark methods](nib/docs/benchmarks.md) · [Version history](nib/docs/history.md)

The driver ships with its own Rust catalog. Only the differential tests fetch reference code from OpenTabletDriver. You do not need to install it to use nib.

## Credits

[GPL-3.0-only](nib/LICENSE). Tablet configurations and report parsers from [OpenTabletDriver](https://github.com/OpenTabletDriver/OpenTabletDriver) (LGPL-3.0-or-later), Radial Follow by [AbstractQbit](https://github.com/AbstractQbit/AbstractOTDPlugins) (MPL-2.0), and Devocub's antichatter from [TabletDriverFilters](https://github.com/OpenTabletDriver/TabletDriverFilters) (GPL-3.0-only). The UI uses [DejaVu Sans Mono](nib/ui/Assets/DejaVu-LICENSE).
