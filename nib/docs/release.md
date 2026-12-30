# Building nib for Windows x64

Use Windows x64, PowerShell 7, Python 3.10+, the .NET 10 SDK, stable Rust with rustup and the GNU Windows x64 toolchain. WinLibs POSIX UCRT supplies gcc and windres. Open PowerShell in `nib`.

The first test build downloads a [pinned OpenTabletDriver snapshot](https://github.com/OpenTabletDriver/OpenTabletDriver/tree/7d9e03a2452c45b7c74a6f2f10fe94603ecbb0ac) and checks its SHA-256. It extracts only the two C# reference libraries and their build metadata and license into `tests/DiffTest/obj`. This revision matches the parser versions used to port the catalog. The NuGet release with the same version number has different parsers. For a standalone DiffTest run, first run `python tools/test_reference.py`. Development builds with `-NoTest` skip this dependency.

```powershell
rustup target add x86_64-pc-windows-gnu
.\build.ps1 -Package
```

The output is `..\dist\nib.zip` and its SHA-256 file. The ZIP includes the portable app, the matching source archive, license, notices, Russian guides and a checksum manifest. The app is unsigned by default. To sign both binaries supply `-SignThumbprint` and `-TimestampUrl` with an installed code signing certificate and the Windows SDK's SignTool.

## Automated checks

- Run the Rust tests and the report stress test. The stress test exercises three profiles with 250,000 generated packets each.
- Compare parsers and area mapping with OpenTabletDriver. Test filters, replay decoding, hit order, score history, offline API responses and the named pipe. The credential test uses a temporary Windows credential.
- Check that changing only the miss distribution of a synthetic play does not change its inferred objects. Reject non-finite cursor coordinates.
- Run the packaged executable offline with an isolated stats store. Verify area preview, reset, filter output modes, the statistics layout at four window sizes and chart rendering.
- Verify binary versions, the embedded Rust core, local documentation links, source files, notices and checksums before replacing the release ZIP.

`-NoTest` is for development builds. Run just the synthetic replay checks with `dotnet run -c Release --project tests/DiffTest -- --review-tests`. Personal replays are opt-in. The separate `--review` command reads the installed library and reports differences in counts. Set `NIB_TEST_LOCAL_REPLAYS=1` only for local integration testing. Leave both this variable and `NIB_TEST_REPORTS` unset for release measurements.

## Before tagging a release

1. Update the version in Cargo, the resource file, the UI project, the UI version constant and both guides. Refresh screenshots with `python tools/smoke.py ..\dist\nib\nib.exe ..\screenshots` in a new output folder. Use only sample data.
2. Run the [benchmarks](benchmarks.md) on the same machine. Inspect late starts, p99 and the longest sample. Repeat unexplained outliers.
3. Build with `-Package`. Unpack the source archive in a clean directory and repeat the build. Compare the outer ZIP digest with `Get-FileHash ..\dist\nib.zip` and verify the files against `SHA256SUMS.txt`.
4. On a test machine, check hover and tip, button release, USB unplug and reconnect, both cursor backends, and exit via **close all**. Confirm saved areas, presets and history survive an upgrade. Check fullscreen osu! and returning to the desktop.
5. Review the Windows CI run for the exact revision. Publish the ZIP and checksum together. Describe tested hardware and any remaining limitations.

## Driver reference

```text
tablet.area             65 36.5625 110.64087 62.720993 180   # w h center-x center-y rotation (mm)
display.area            1920 1080 960 540                    # w h center-x center-y (px)
area.clip               on
tip.threshold           1
bind.tip                none
bind.pen1               mouse right
bind.aux1               key LCtrl+Z
filter.quiet            on 5 2
filter.radialfollow     off 1 0 0.95 1 0                     # outer inner smoothing knee leak
filter.devocub          off 2 1000 3 1 0 1                   # latency hz strength multiplier offset-x offset-y
filter.devocub.predict  off 1.1 1 3 0.3                      # strength sharpness offset-x offset-y
filter.resample         off 1000 0.5                         # hz predict [immediate]
```

### pipe

`\\.\pipe\nib-core`, one text line per message. `python tools/nibctl.py` prints the state,
`nibctl.py debug 3` streams report rate, `nibctl.py send "save"` sends commands.

Use `core\build\nib-core.exe --probe` to check for a readable HID interface without moving the pointer. The device catalog is already in the source tree. Only maintainers refreshing it need the upstream JSON files. Run `python tools/gen_devices.py <path-to-Configurations> core/rust/catalog.in` with the directory containing the brand folders.
