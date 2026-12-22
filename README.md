# nib

[![Latest release](https://img.shields.io/github/v/release/morgunosu/nib)](https://github.com/morgunosu/nib/releases/latest)
[![0.6.1 ZIP downloads](https://img.shields.io/github/downloads/morgunosu/nib/v0.6.1/nib-0.6.1-5b-win-x64.zip?label=0.6.1%20ZIP&color=2ea44f)](https://github.com/morgunosu/nib/releases/tag/v0.6.1)
[![All release asset downloads](https://img.shields.io/github/downloads/morgunosu/nib/total?label=asset%20downloads)](https://github.com/morgunosu/nib/releases)
[![README views](https://hits.sh/github.com/morgunosu/nib.svg?label=README%20views&color=64748b)](https://hits.sh/github.com/morgunosu/nib/)
[![Stars](https://img.shields.io/github/stars/morgunosu/nib?style=flat)](https://github.com/morgunosu/nib/stargazers)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

A Windows tablet driver for osu! with a native C++ input engine and a separate desktop UI.

[Download for Windows x64](https://github.com/morgunosu/nib/releases/latest) В· [Screenshots](#screenshots) В· [Р СѓРєРѕРІРѕРґСЃС‚РІРѕ РЅР° СЂСѓСЃСЃРєРѕРј](README.txt) В· [Quiet filter](README-quiet.txt)

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/area-light.png">
  <img src="docs/screenshots/area-dark.png" alt="Tablet heatmap and display mapping with the suggested area outlined in gold">
</picture>

The cyan region shows which pen movements count toward the suggested position. Grey marks are excluded. View the [dark theme](docs/screenshots/area-dark.png) or [light theme](docs/screenshots/area-light.png).

## Getting started

Extract the release ZIP, close other tablet drivers and run `nib.exe`. Select your display and tablet area, then save your profile. Closing the window keeps nib in the system tray. The executable is unsigned.

## What you can do

- **Area** вЂ” see where you move the pen during gameplay and preview a suggested position based on the active region.
- **Filters** вЂ” record a pen movement and compare raw and filtered paths before changing your settings.
- **Stats** вЂ” track scores from osu!stable and osu!lazer. Select a score with a local replay to inspect misses.
- **Lab** вЂ” step through a possible note lock in slow motion with the cursor, key presses and object numbers visible.

Replay analysis estimates causes using the replay and beatmap. It can differ from the game's judgements, especially on sliders and with custom mods. The driver includes 364 tablet configurations. Hardware testing has been limited to the Wacom CTL-472.

## Screenshots

These screenshots use simulated pen movements, a synthetic replay and sample scores. Select an image for the full-size view.

### Replay analysis В· misses and note locks

At **0:55.320**, the player tapped on time but stopped 12.5 osu! pixels short of circle **#241**. Select a marker on the timeline to inspect the cursor position at the tap.

[![Miss timeline and cursor falling short of circle 241](docs/screenshots/replay-miss.png)](docs/screenshots/replay-miss.png)

Select **watch chain** to follow the next four taps at 0.25Г— speed. On **#243**, the cursor is inside the circle and K1 is down, but **#242** may still be blocking the hit.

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
