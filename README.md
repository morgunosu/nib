<p align="center"><img src="nib/assets/logo-128.png" width="72" height="72" alt=""></p>

<h1 align="center">nib</h1>

<p align="center">A Windows tablet driver for osu!<br>
Set your area, tune the pen filters and review your aim after a play.</p>

<p align="center"><a href="https://github.com/morgunosu/nib/releases/download/v0.6.8-beta/nib-0.6.8-beta-win-x64.zip"><strong>Download 0.6.8 beta · Windows x64</strong></a> · <a href="https://github.com/morgunosu/nib/releases/latest">Stable</a> · <a href="nib/README.txt">Руководство</a> · <a href="nib/docs/history.md">Changes in 0.6.8-beta</a></p>

## Screenshots

<a href="nib/docs/screenshots/area.png"><img src="nib/docs/screenshots/area.png" width="49%" alt="Tablet heatmap with a proposed rotation and the mapped monitor"></a>
<a href="nib/docs/screenshots/progress.png"><img src="nib/docs/screenshots/progress.png" width="49%" alt="Daily accuracy and the seven-day trend for sample scores"></a>

**Area** shows where your pen moves. Preview a new position before applying it. **Progress** compares your last seven playing days with the previous seven. Both views use sample data. [See the filter controls](nib/docs/screenshots/filters.png).

## Benchmarks

Rust reader time at **1,000 reports/s** on a Ryzen 5 8400F with Windows x64. Three runs of 10,000 generated CTL-472 reports per mode, with Quiet on auto. Times include waiting for the engine lock.

| Mode | Median | p99 | Worst sample |
|---|---:|---:|---:|
| Playing | 0.3 µs | 2.3 µs | 238.8 µs |
| Debug · 10 stats requests/s | 0.3 µs | 2.8 µs | 1,016.3 µs |

The test simulates cursor output. USB, Windows input delivery, osu! and the display add latency outside this measurement. [All runs, late starts and reproduction steps](nib/docs/benchmarks.md).

## What changed in 0.6.8 beta

The driver core moved from C++ to Rust. It reads the tablet, runs filters and sends cursor updates in a separate process. The window and tray still use C# and Avalonia. Both ship in one portable `nib.exe`.

- **Input.** Direct output skips the filter pipeline. With the window in the tray, the core stops collecting detailed timing samples. Pen input and noise learning continue.
- **Mapping.** Fixed rotated area edges, heatmap scaling and the cursor offset on monitors left of or above the primary display.
- **Profiles.** Saving validates the full update. Loading a preset clears bindings for unused tablet keys.
- **Replay review.** Short sliders and same-millisecond taps use the recorded frame order. The score supplies the total. Estimated locations can still differ from it.

[Full change list](nib/docs/history.md) · [Release notes and SHA-256](https://github.com/morgunosu/nib/releases/tag/v0.6.8-beta)

## First run

Upgrading from 0.6.7? Choose **close all** in the tray before opening the beta. Keep your previous folder for rollback. The beta is unsigned and shares your existing settings and history.

1. Extract the Windows ZIP. Stop any other tablet driver, then open `nib.exe`.
2. In **area**, choose a monitor and set your tablet area in millimetres. Press **Ctrl+S** to save.
3. Start with **filters → minimum latency** for direct output. If your pen shakes while hovering, try **quiet** on its own.
4. Close the window to play. The tray menu has **close all** to stop both the driver and the window.

The catalog has 364 tablet configurations from OpenTabletDriver. The Wacom CTL-472 has been tested on hardware. Check your own input rate in **debug**. Raising the output rate does not change how often the tablet reports.

## Replay review

Open **stats** and pick a score with a local replay. The miss total comes from osu!. The timeline estimates locations from the map and recorded frames. Missing frames, slider tracking and overlapping objects can leave a miss unlocated or suggest several possible locations. Review leaves the replay file untouched.

Settings, presets and history live in `%APPDATA%\nib`. The app extracts its core to `%LOCALAPPDATA%\nib\core`. The Avalonia window talks to it through a named pipe. The osu! API is optional.

## Build and support

[Build from source and run the release checks](nib/docs/release.md) · [Quiet filter measurements](nib/README-quiet.txt) · [Report a problem](https://github.com/morgunosu/nib/issues)

For a bug report, use **log → save diagnostics** and inspect the ZIP before sharing it. Include the tablet model and steps to reproduce the problem.

## Credits

[GPL-3.0-only](nib/LICENSE). Tablet configurations and report parsers from [OpenTabletDriver](https://github.com/OpenTabletDriver/OpenTabletDriver) (LGPL-3.0-or-later), Radial Follow by [AbstractQbit](https://github.com/AbstractQbit/AbstractOTDPlugins) (MPL-2.0), and Devocub's antichatter from [TabletDriverFilters](https://github.com/OpenTabletDriver/TabletDriverFilters) (GPL-3.0-only). The UI uses [DejaVu Sans Mono](nib/ui/Assets/DejaVu-LICENSE).
