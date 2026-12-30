# Release history

## 0.6.8 beta · 5b

The Windows core has been ported from C++ to Rust. The C# / Avalonia interface, local profiles and separate driver process remain. This is the first public beta of the Rust core.

### Input and diagnostics

- Direct output skips filters when they are off. The prediction and noise paths skip unused work.
- The core collects detailed timing samples while diagnostics are visible. Returning to the page starts a fresh one-second window.
- Debug separates lock wait, reader processing and scheduled cursor output. A four-second trace supports input up to 2,000 Hz. Filter previews preserve short pen lifts.
- Fixed SetCursorPos offsets on secondary displays, rotated tablet boundaries and heatmap dimensions. The area editor previews position and angle before applying them.
- Tablet keys on separate HID interfaces are matched by device container. Check the buttons page for your model.

### Profiles and interface

- Profile saves validate the full update before replacing the file. Unsaved changes survive a UI reconnect to the same running core.
- Loading a full profile clears unused tablet button bindings. Lab rounds wait for the core to acknowledge setting changes.
- Pen position updates are grouped between UI updates. Pressure and button transitions retain their order. The window and tray use the new nib icon.

### Stats and replays

- Stable review accounts for short sliders, held input at slider start and overlapping circles. The recorded miss count no longer selects which objects to mark. Invalid cursor coordinates are rejected.
- The score view distinguishes missing markers from extra possible locations. Replay files stay unchanged.
- Statistics retry temporary read failures and incomplete metadata. Saved API credentials are matched to the client ID.

### Verification

The test suite uses generated tablet packets and replay fixtures by default. Release packaging runs offline UI checks, checks the embedded core and bundles matching sources, dependency notices and SHA-256 hashes.

## 0.6.7 · 5b

Added the choice of SendInput or SetCursorPos and fixed gameplay heatmaps for Cutting Edge. [Release notes](https://github.com/morgunosu/nib/releases/tag/v0.6.7)

## new in 0.6 "5b"

- **area → fit position** uses the largest dense patch inside the rotated area, caps dwell weight at the 90th percentile and balances the middle 95% on each axis, within the editor limits. Reset before a session. For an independent estimate choose calibrate, wait two seconds and draw wide oval loops for four seconds without following the cursor. The snapshot shows included cells in cyan, excluded traces in grey and the middle 95% per axis with corner marks. Cancel returns to the live view. The dashed preview changes no settings. Rotation estimates the long axis of an elongated patch, keeping the nearest orientation within 30° of the current angle. Round or nearly straight traces keep the current angle. Uncheck rotation for center only. A full area stays centered. If the rotated corners extend outside the tablet, the preview warns you. Apply keeps the size and changes the center and angle. Save persists them.

- **stats → maps** groups local plays and synced attempts by difficulty hash and mods. Pick a row on days or search by name. Three consecutive tries on the same setup of a map collapse into a single expandable line. Show overview brings back the calendar. Move the section slider or pick a common stopping range. Counts use judged objects, with only attempts that reached the section in the denominator. Some retries and quits are missing. A stop is not necessarily a miss. Map time for incomplete attempts uses the local object timestamps minus breaks when possible, otherwise the proportion of objects played.
- On **stats → days**, open **details** for grades, map mix and available hand metrics. Narrow windows keep accuracy and misses visible. Select a play and open **score details** for the other columns.
- **Alternative note lock** marks a full replay where strict ordering could not produce the recorded max combo. The viewer then checks a start-time ordering against combo and 50s. It keeps classic slider scoring and uses the original key-down frames even when several samples share a timestamp. Locations remain estimates.
- Replay review takes the miss total from the score. Markers estimate locations from replay frames. **Unlocated** is the shortfall when there are too few markers. **Possible locations** lists all candidates when there are too many. Classic sliders can recover through ticks, repeats or the tail. Rotation estimates cover lazer spinners and idle stable spinners. F2 at game over can export a replay. When a matching play is selected, nib also looks in Replays for the same player, map, mods, time, object count and combo. This does not add duplicate plays. The hand tab shows K1/K2 timing and key changes on consecutive hits. Negative offsets mean early.
- With a tablet and local map, practice a section or a miss using the lab window. Pick 80/90/100% of played speed. 3 runs repeats the same slice, Esc stops. Aim only, no audio. The result includes the lead-in objects and up to three following objects. HR, EZ and rate changes are applied, visibility mods are not simulated.
- **lab → filter replay** records up to 4096 reports in memory. Press record and move the pen for four seconds. Toggle raw pen, the current profile or a preset, and independent exponential smoothing (2–40 ms). Compare paths or plot each axis over time. Shift measures displacement from raw in µm. The simulation uses ideal output ticks sampled at report times. Immediate mode shows fresh reports only. The separate predict preset previews 0.5 ms ahead at 0.7. No live settings change.
- **stats → sources** contains the osu! folder and API settings. Local scores now match server results by mods, judgements, combo and available score as well as map and time. The first scan refreshes available replays and retains previously indexed results when a map is missing.

## new in 0.5 "4b"

- **Stats** keeps the date list and the selected day's scores in separate scrolling panes. Pick a day to see its Monday–Sunday totals. Each day starts at 05:00 local time. Map time includes passes and synced fails, estimated using speed-adjusted length and the fraction of objects played. Some retries and quits may be missing. The osu! profile time change between syncs appears separately in the weekly time tooltip when available. The rolling seven-day view and charts use the same attempt totals.
- The Rust release uses thin LTO. The **minimum latency** action keeps the tablet area and bindings and switches off all filters, including the output timer.
- In resample, **immediate reports + adaptive prediction** sends real positions on the reader thread and wakes the prediction thread. The rate controls the interval between predictions. Real reports take priority. Prediction backs off during braking, direction changes and bursts. It is bounded to half a report period and 1 mm. Set predict to 0 for real points only. Profiles without the optional `immediate` suffix retain the fixed timer.
- Quiet auto uses speed and a noise-gated change in velocity. The quiet guide was recalculated using `python tools/quiet_table.py`.
- **osu!lazer** reads the saved username, own standard replays and matching maps in `%APPDATA%\osu` using Realm .NET (Apache-2.0) read-only. Lab selects the newest play across both clients. Stats adds local passes with lazer accuracy. Timing and miss locations are estimates, particularly with custom mods. API sync remains legacy-only.
- **Wheel controls** hover a slider to change sections, step recorded frames, inspect pen reports, adjust the pen threshold in 0.1 percentage point increments or scrub a miss in 1 ms steps. On Progress, enable individual scores and click a score for replay analysis. Esc returns to the chart.
- **Theme** at the bottom left switches between black/green and white/blue. The choice is saved in `%APPDATA%\nib\theme.conf`. Light UI and the full-screen practice field are independent of this choice.
- **Area** shows tablet heat, hand drift and the corresponding projected location on the display before filters. Heat, drift and position fitting require foreground gameplay. For lazer the core follows SoloPlayer and multiplayer gameplay transitions in the current runtime log. For stable it accepts a map with a bracketed difficulty or an artist and song separated by a spaced hyphen in the window title. Pauses and replays with the same title can count too. Returning to Area refreshes the heatmap even in Light UI. Session time uses the measured spacing between in-game pen reports, excluding breaks. Connecting a different tablet model starts a new heatmap. Reset clears the map and drift history immediately, even with the pen away. **Light UI** pauses the live view while the core keeps collecting data. Background windows stop live polling and free cached charts when osu! runs.
- **Lab → last replay** checks the latest own standard play in stable and lazer by score time. Select a marker to compare the tap and beat, see timing and aim evidence, or practice nearby objects at 80% speed. Possible note locks link each on-target tap to the earlier open object and the first missed object in its chain. Watch chain uses the map’s New Combo numbering inside circles and absolute object IDs in the sidebar. It loops the targets, cursor, taps and held keys at 0.1–1× replay speed. Space pauses, arrows step through recorded frames and Esc closes the viewer. Practice includes the entire selected chain.
- **Lab** shows a landing heatmap after a snap test or sweep. Compare two profiles or use **auto tune** to compare direct, quiet auto 3/5/8 and quiet auto 5 plus immediate 2000 Hz at predict 0.35/0.70. Each round repeats the same jumps after a warm-up. The display and bindings stay fixed. A temporary preview ends on close or disconnect. Use setup applies the suggestion and save persists it.
- Per jump the comparison loss is the grade deficit plus a quarter of the landing error in radii (capped at two radii, also used for an unclear landing). Require 20 matched jumps, at least 60% clear landings per setup and a lead over each other setup larger than both 0.01 and two paired standard errors. This is a heuristic for that run.
- **Debug** shows report rate, jitter and latency history. The rolling one-second p50/p95/p99 measure HID read completion through the first successful cursor output call returning for each represented report. Duplicated and superseded positions may have no separate send. USB, game handling and display latency are outside this interval.
  The Windows core also reports the time from HID read completion to acquiring the engine lock, including scheduling. This is part of reader cost. Each p99.9 appears only with at least 1,000 samples in its own window. With diagnostics off the reader skips the extra clock read.
  For an empty heatmap, alt+tab during play and copy the heatmap report in Debug. It retains the last foreground osu! check, shows how recently gameplay and pen samples were detected, and requests a fresh frame. Selecting text pauses report updates.
- The build also runs the native resample test with simulated tablet packets. Set `NIB_SNAP_OFFLINE=1` with `NIB_SNAP` and `NIB_SNAP_LAB=1` to run the UI simulation without starting the core. Use a separate `NIB_STATS_DIR` for test data.

## new in 0.4 "3b"

- **stats from your own plays** (a new page): nib finds osu!stable through its registry entry or in
  `%LOCALAPPDATA%\osu!`, and the page lets you point it to another folder (`osu.conf`). Every replay in `Data\r` is read once into
  `%APPDATA%\nib\stats\plays.tsv`, which keeps it after osu! deletes the replay: accuracy, unstable rate judged
  the way osu! judges taps (the earliest open circle, cursor on it, early clicks miss), how far clicks land from the
  centre, and the snaps of every jump. Three tabs. **days**: today, the last 7 days, the streak, totals, full combos
  and grades, a calendar of passes per day, the list of days and the picked day with its numbers (accuracy, ur, aim,
  form against your own norm on maps of the same star rating, best and worst day, what you played unlike the month
  before) and every pass of it. **progress**: the last 7 days against the 7 before, a chart by day of accuracy, ur,
  aim, stars, form, time or passes with the 7-day trend, top plays, accuracy by star rating (the last week against
  before). **hand & setups**: your hand week by week (gain, axes, rotation), how a session wears on, and setups:
  nib keeps a journal of the profile that drove the pen (`journal.txt`), so every play is matched to the area and
  filters it was played with. Replays are passes only: osu! writes none for fails, quits and retries.
- **osu! api** (the stats page's fourth tab): with an OAuth app of your own on osu.ppy.sh (client credentials, public
  scope), nib asks the osu! server for your profile (pp, ranks, the last 90 days of rank, plays per month), your top
  200 plays and your recent plays with the fails. The server lists recent plays for 24 hours only and rank for 90
  days, so nib keeps them as they come (`server.tsv`, `profile.tsv`, `rank.tsv`, `user.txt` next to the stats) and
  the history grows past both, the way osu!track or osu!daily keep theirs: every 10 minutes while osu! runs, every
  3 hours otherwise, while nib runs (window or tray), at most one request every 1.1 s. A server pass that is a replay
  here gives it its pp; a pass with no replay here (another pc) becomes a play of its own; a fail counts for its day
  and session. The client secret is kept by Windows' credential manager (`nib osu! api`), never in a file.
- **stats that last**: everything lives in `%APPDATA%\nib\stats`, outside nib's folder, so a new nib.exe or a rebuilt
  project never touches it. The history files only grow: a newer version adds columns at the end and an older one
  keeps them, a line a version cannot read stays as it is, a write with fewer lines than the file is refused, a file
  that cannot be read is never taken for an empty one, and `stats\backup` keeps a copy of each file per day for 14
  days.
- **the lab plays whole maps**: with a loaded map the snap test plays all of it the way osu! does: its own rhythm,
  AR, CS and OD, sliders (osu!stable's curves, repeats, ticks, the ball and its follow circle), spinners, stacks,
  combo numbers and colours. A slider counts when you follow its ball, a spinner by its turns; a jump after a slider
  starts where its ball stopped, slider bodies and spinners are no jumps. The playfield is a window of its own that
  draws on its own thread as fast as it can, like osu! with an unlimited frame limiter: SkiaSharp on the gpu through
  ANGLE (the cpu when the gpu will not start), over 1000 fps, shown bottom right. The cursor is read on a 1 ms grid,
  about 1000 times a second.

## new in 0.3 "2b"

- **every tablet OpenTabletDriver knows**: the 364 tablet configurations of OpenTabletDriver 0.6.8 (543 USB
  identifiers, device-string checks, init/feature reports) are compiled into the core, together with Rust ports of
  all 51 report parsers they use. Each parser is fuzzed against OpenTabletDriver's own code (1,715,690 reports in the Rust migration test, identical output).
- **output rate**: a separate high-priority thread on a high-resolution timer moves the cursor between tablet
  reports, the way hawku's TabletDriver ran its smoothing at 1000 Hz. Two engines:
  - *devocub*: a port of Devocub's antichatter + prediction (TabletDriverFilters, as the OpenTabletDriver plugin),
    same settings and defaults. At identical tick times the filter math matches within 0.0005 µm in DiffTest.
  - *resample*: nib's own; keeps the cursor moving along the last velocity, `predict` 0 (interpolate, one report
    of lag) .. 1 (extrapolate, no lag).
  It only runs while the pen is in range (OpenTabletDriver's rule) and sleeps otherwise.
- **radial follow**: a port of AbstractQbit's Radial Follow (tablet space), identical output to `RadialFollowCore`.
- **OpenTabletDriver import** brings Radial Follow (tablet or screen space) and Devocub settings over exactly.
- **tablet keys**: decoded for every tablet with express keys, bindable, with live key lights.
- **lab, played like osu!**: osu!stable's playfield full screen (4:3, 80 % of the height, 8 osu px below the
  centre), circles with approach circles in the rhythm of the jumps, no clicking: a circle counts when the cursor
  is on it in time. Play nib's jumps (8 directions x 3 distances) or load a map (.osz / .osu).
  Change AR and OD from 0 to 10 for either test. AR controls approach time. OD sets the 300, 100 and 50
  hover windows and spinner difficulty. A close pair of notes caps each hover window at half the gap.
  Settings persist across maps. Use **map defaults** for the map's values or **nib defaults** for AR 9 and OD 8.
  - **snap test** plays jumps or a whole map. A 1 kHz sampler tracks where the cursor turns on each jump.
    After at least 12 usable jumps, **recommended area** shows the size in mm, keeping the aspect ratio and
    respecting the tablet edges. If the difference is within noise, nib shows the tested size.
    Optional per-axis sizing unlocks the aspect ratio. Rotation is offered separately.
  - **area sweep** compares distinct sizes in random order using Fitts' throughput on jump sections.
    It restores the original area after the run. For either test, choose **use this area** to try a suggested
    change and **save** to keep it.
  - **your replays**: the same snap analysis on your own osu!stable replays (`Data\r`, maps from `Songs` via
    `osu!.db`, replays decoded with a built-in LZMA decoder), no test needed.
- **game check** on the debug page: the monitor's refresh rate and the osu! settings that add latency (vsync,
  windowed) or change the area (raw input with sensitivity / map to window).
- **one exe + tray**: closing the window keeps nib in the tray; the tray icon (left or right click) opens a small
  window: open nib / close nib (the core keeps the pen) / stop core / close all. A second start of nib.exe
  brings up the running one. Autostart starts nib in the tray.
- the core process is now **nib core** (`nib-core.exe`, pipe `\\.\pipe\nib-core`, log `core.log`). nib 0.3 stops an
  old `nibd.exe` and moves its autostart over.
