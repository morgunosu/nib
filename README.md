# nib

A Windows tablet driver for osu! with a native C++ input engine and a separate desktop UI.

Download the Windows x64 ZIP from **Releases** · [Руководство на русском](README.txt) · [Quiet filter](README-quiet.txt)

Extract the release ZIP, close other tablet drivers and run `nib.exe`. Select your display and tablet area, then save your profile. Closing the window keeps nib in the system tray. The executable is unsigned.

## What you can do

- **Area** — see where you move the pen during gameplay and preview a suggested position based on the active region.
- **Filters** — record a pen movement and compare raw and filtered paths before changing your settings.
- **Stats** — track scores from osu!stable and osu!lazer. Select a score with a local replay to inspect misses.
- **Lab** — step through a possible note lock in slow motion with the cursor, key presses and object numbers visible.

Replay analysis estimates causes using the replay and beatmap. It can differ from the game's judgements, especially on sliders and with custom mods. The driver includes 364 tablet configurations. Hardware testing has been limited to the Wacom CTL-472.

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
