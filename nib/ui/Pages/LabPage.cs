using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Nib.Pages;

/// <summary>
/// Area lab. Both tests play jumps on osu!'s playfield in their rhythm, the player only aims (see <see cref="PlayWindow"/>):
///  snap test   - where the snaps land against the jumps: the area the hand is tuned to (size, per axis, rotation).
///  area sweep  - the same jumps at several area sizes, shuffled: the size the snaps land most precisely with.
///  replays     - the snap analysis on the player's own osu! replays: no test at all.
/// The jumps are nib's own (8 directions x 3 distances) or the jump sections of a loaded map.
/// </summary>
public sealed partial class LabPage : Section
{
    public override string Title => "lab";

    private const string NibJumps = "nib jumps: 8 directions x 3 distances";
    private const int SweepJumps = 60;
    private static readonly (string Name, double[] Scales)[] Sweeps =
    [
        ("wide", [0.8, 0.9, 1.0, 1.1, 1.2]),
        ("short", [0.9, 1.0, 1.1]),
        ("fine", [0.94, 0.97, 1.0, 1.03, 1.06]),
    ];
    private static readonly int[] JumpCounts = [100, 200, 400, 0];
    private static readonly double[] Speeds = [1.0, 0.9, 0.8, 0.75];
    private static readonly int[] ReplayCounts = [20, 50, 100];

    // remembered in %APPDATA%\nib\lab.txt
    private static string source = "";  // a file in the map library, "" = nib's own jumps
    private static double speed = 1;
    private static double? customAr, customOd;
    private static int jumps = 200, sweep, replayCount = 50;
    private static bool loaded;

    // this session's results
    private static TabletInfo? resultsTablet;
    private static SnapResult? lastSnap;
    private static Area? lastSnapBasis;
    private static string lastSnapInfo = "";
    private static JumpAccuracy? snapScores, sweepScores;
    private static AimHeat? snapHeat, sweepHeat;
    private static Comparison? comparison;
    private static string aName = "current", bName = "quiet auto 5";
    private static List<RoundResult>? lastSweep;
    private static Area? lastSweepBasis;
    private static string lastSweepInfo = "";
    private static ReplayReport? lastReplays;
    private static Area? lastReplaysBasis;
    private static string replayStatus = "";
    private static bool replayRunning;
    private TextBlock? replayStatusText;

    public static void ForTablet(TabletInfo t)
    {
        if (resultsTablet == t) return;
        lastSnap = null;
        lastSweep = null;
        lastReplays = null;
        comparison = null;
        snapHeat = sweepHeat = null;
        resultsTablet = t;
    }

    public static void SetLastSnap(SnapResult r, Area basis, string info, JumpAccuracy? scores = null, AimHeat? heat = null) =>
        (lastSnap, lastSnapBasis, lastSnapInfo, snapScores, snapHeat) = (r, basis.Clone(), info, scores, heat);
    public static void SetLastSweep(List<RoundResult> r, Area basis, string info, JumpAccuracy? scores = null, AimHeat? heat = null) =>
        (lastSweep, lastSweepBasis, lastSweepInfo, sweepScores, sweepHeat) = (r, basis.Clone(), info, scores, heat);
    public static void SetComparison(Comparison value) => comparison = value;
    public static void SetLastReplays(ReplayReport r, Area basis) => (lastReplays, lastReplaysBasis) = (r, basis.Clone());

    public override void ReleaseHidden()
    {
        if (Visible || replayRunning) return;
        replayStatusText = null;
        base.ReleaseHidden();
    }

    protected override Control Build()
    {
        var p = Core.I.Profile;
        var t = Core.I.Tablet;
        if (p == null || t == null) return Ui.Scroll(Ui.Col(NoTablet(), Ui.Panel(LastReplayCard())));
        ForTablet(t);
        Load();
        var maps = MapLibrary.All();
        var map = maps.FirstOrDefault(m => Path.GetFileName(m.File).Equals(source, StringComparison.OrdinalIgnoreCase));
        var root = Ui.Col();
        root.Spacing = 10;

        // ---------------------------------------------------------- what to play
        var names = new List<string> { NibJumps };
        names.AddRange(maps.Select(Label));
        var pick = Ui.Combo(names, map != null ? Label(map) : NibJumps, v =>
        {
            var m = maps.FirstOrDefault(x => Label(x) == v);
            source = m == null ? "" : Path.GetFileName(m.File);
            Save();
            Rebuild();
        }, 460);
        var speedPick = Ui.Combo(Speeds.Select(SpeedName).ToList(), SpeedName(speed), v =>
        {
            speed = Speeds.FirstOrDefault(s => SpeedName(s) == v, 1);
            Save();
            Rebuild();
        }, 120);
        var timing = Ui.T("", "dim");
        var whatText = Ui.T("", "dim");
        var sweepTime = Ui.T("", "dim");
        var scales = Fitts.SweepScales(Sweeps[sweep].Scales, p.Tablet, t);
        var preview = SnapSet(map, jumps, speed, 0);
        var (sweepPreview, _) = SweepSet(map, scales, speed);
        string counts = map == null ? "" : $"{preview.Count(ObjectKind.Circle)} circles, {preview.Count(ObjectKind.Slider)} sliders, " +
                        $"{preview.Count(ObjectKind.Spinner)} spinners, ~";
        counts += $"{preview.Jumps} jumps";
        // Every jump run gets one approach interval. A whole map has just one lead-in.
        // Keep only the timing, so the edit callbacks never retain or rebuild the slider paths.
        var snapTime = Duration(preview);
        var sweepDuration = Duration(sweepPreview);
        var ar = Ui.Num(() => Ar(map), v =>
        {
            if (!double.IsFinite(v)) return;
            customAr = Math.Round(Math.Clamp(v, 0, 10), 2);
            Save();
            RefreshTiming();
        }, 0.1, "0.0#", 72);
        var od = Ui.Num(() => Od(map), v =>
        {
            if (!double.IsFinite(v)) return;
            customOd = Math.Round(Math.Clamp(v, 0, 10), 2);
            Save();
            RefreshTiming();
        }, 0.1, "0.0#", 72);
        ToolTip.SetTip(ar, "approach rate (0 to 10). higher makes circles appear later. arrows change it by 0.1.");
        ToolTip.SetTip(od, "overall difficulty (0 to 10). higher asks for more precise timing and faster spins.");
        var reset = Ui.B(map == null ? "nib defaults" : "map defaults", () =>
        {
            customAr = customOd = null;
            Ui.Reload(ar);
            Ui.Reload(od);
            Save();
            RefreshTiming();
        });
        ToolTip.SetTip(reset, "reset both ar and od. custom values stay in use across maps until reset.");
        // Judge timing can be edited without rebuilding the page or losing keyboard focus.
        void RefreshTiming()
        {
            double a = Ar(map), d = Od(map);
            timing.Text = $"approach {Osu.Preempt(a) / speed:0} ms    300 ±{Osu.Window300(d) / speed:0.#} ms    " +
                          $"100 ±{Osu.Window100(d) / speed:0.#} ms    50 ±{Osu.Window50(d) / speed:0.#} ms" +
                          (customAr != null || customOd != null ? "    custom" : "");
            double approach = Osu.Preempt(a) / speed;
            whatText.Text = $"{counts}, ~{Minutes(snapTime.Fixed + snapTime.Runs * approach)}";
            sweepTime.Text = $"~{Minutes(sweepDuration.Fixed + sweepDuration.Runs * approach)}";
        }
        RefreshTiming();
        ToolTip.SetTip(timing, "at the selected speed. hover on time for a 300. close notes cap the window at half their spacing.");
        root.Children.Add(Ui.Panel(Ui.Col(
            Ui.Field("source", Ui.Row(pick, Ui.B("load map", async () => await LoadMap())), 90),
            Ui.Field("speed", Ui.Row(speedPick, Ui.T("ar", "dim"), ar, Ui.T("od", "dim"), od, reset), 90),
            Ui.Field("timing", timing, 90),
            Ui.T("aim without clicking. follow the slider ball and spin around the centre. esc stops.", "dim")), 12));

        root.Children.Add(CompareCard(p, t, map));

        // ---------------------------------------------------------- snap test
        var snapTitle = Ui.H("snap test");
        ToolTip.SetTip(snapTitle, "plays on osu!'s playfield (full screen, 4:3, 80 % of the screen height) with your area: a loaded " +
                                  "map whole, like osu! (its rhythm, ar, cs and od, sliders, spinners), or nib's own jumps. for " +
                                  "every jump, where the cursor turned against the jump the notes asked for (after a slider: " +
                                  "from where its ball stopped): over- or undershoot is the area your hand is tuned to, per axis " +
                                  "and turned. slider bodies and spinners are no jumps. your area stays as it is.");
        var snapRow = Ui.Row();
        if (map == null)
        {
            snapRow.Children.Add(Ui.T("jumps", "dim"));
            snapRow.Children.Add(Ui.Combo(JumpCounts.Select(CountName).ToList(), CountName(jumps), v =>
            {
                jumps = JumpCounts.FirstOrDefault(c => CountName(c) == v, 200);
                Save();
                Rebuild();
            }, 110));
        }
        snapRow.Children.Add(Ui.B("start snap test", () => StartSnap(p, t, map), "primary"));
        snapRow.Children.Add(whatText);
        var snapCol = Ui.Col(snapTitle, Ui.T($"find your area in mm from where your jumps land. current area   {Size(p.Tablet)}", "dim"), snapRow);
        if (lastSnap != null && lastSnapBasis != null)
            snapCol.Children.Add(SnapResults(lastSnap, lastSnapBasis, t, $"last snap test   {lastSnapInfo}", null, snapScores, snapHeat));
        root.Children.Add(Ui.Panel(snapCol, 12));

        // ---------------------------------------------------------- area sweep
        var sweepTitle = Ui.H("area sweep");
        ToolTip.SetTip(sweepTitle, "the same kind of jumps once per area size, sizes shuffled and applied live; the first run of " +
                                   "every size is warm-up. scored by fitts' throughput: how precisely the snaps land for their " +
                                   "length at this rhythm. another size is only suggested when it beats yours by more than 2 " +
                                   "standard errors. esc puts your area back.");
        var sweepCol = Ui.Col(sweepTitle, Ui.T("compare area sizes in random order. your original area returns after the test.", "dim"),
            Ui.Row(Ui.T("range", "dim"),
                Ui.Combo(Sweeps.Select(s => s.Name).ToList(), Sweeps[sweep].Name, v =>
                {
                    sweep = Math.Max(0, Array.FindIndex(Sweeps, s => s.Name == v));
                    Save();
                    Rebuild();
                }, 120),
                Ui.B("start area sweep", () => StartSweep(p, t, map), "primary"),
                Ui.T($"{scales.Length} sizes   {scales.Min():0%} to {scales.Max():0%}", "dim"), sweepTime));
        if (lastSweep != null && lastSweepBasis != null) sweepCol.Children.Add(SweepResults(lastSweep, lastSweepBasis, t));
        root.Children.Add(Ui.Panel(sweepCol, 12));

        root.Children.Add(Ui.Panel(PenTrace.Card(), 12));

        // ---------------------------------------------------------- replays
        var repTitle = Ui.H("your replays");
        ToolTip.SetTip(repTitle, "reads local osu!stable and lazer replays and maps, nothing is changed. on every " +
                                 "jump: where your cursor turned against the jump the circles asked for (the key press comes a " +
                                 "little before the turn, so it only gives the click accuracy). assumes you played them with " +
                                 "your current area.");
        var repCol = Ui.Col(repTitle);
        repCol.Children.Add(LastReplayCard());
        if (Lazer.Installed || (Replays.Folder is { } folder && Directory.Exists(folder)))
        {
            replayStatusText = Ui.T(replayStatus, "dim");
            repCol.Children.Add(Ui.T("your last plays in osu!: how your snaps land on jumps. no test needed.", "dim"));
            repCol.Children.Add(Ui.Row(Ui.T("plays", "dim"),
                Ui.Combo(ReplayCounts.ToList(), replayCount, v =>
                {
                    replayCount = v;
                    Save();
                }, 90),
                Ui.B(replayRunning ? "reading..." : "analyze", () => AnalyzeReplays(p), "primary"),
                replayStatusText));
            if (lastReplays is { } rep && lastReplaysBasis != null)
            {
                var head = $"{rep.Replays} plays, {rep.Maps} maps" + (rep.From <= rep.To ? $", {rep.From:dd.MM} - {rep.To:dd.MM}" : "");
                var extra = $"your clicks land {rep.ErrorRms:0} osu px from the centre (rms), circles are {rep.Radius:0} osu px in radius.";
                repCol.Children.Add(SnapResults(rep.Result, lastReplaysBasis, t, head, extra));
            }
        }
        root.Children.Add(Ui.Panel(repCol, 12));

        var note = Ui.T("area tests favour the size you are used to: repeat on other days, give a new area a week.", "dim");
        note.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(note);
        return Ui.Scroll(root);
    }

    // ------------------------------------------------------------------------------------------ what to play

    private static string Label(MapLibrary.Entry m) => $"{m.Map.Name}  ({m.Jumps} jumps)";
    private static string SpeedName(double s) => $"{s * 100:0}%";
    private static string CountName(int c) => c == 0 ? "all" : c.ToString(CultureInfo.InvariantCulture);
    private static string Minutes(double ms) => ms < 90_000 ? $"{ms / 1000:0} s" : $"{ms / 60_000:0.#} min";
    private static double Ar(MapLibrary.Entry? map) => customAr ?? Difficulty(map?.Map.AR, 9);
    private static double Od(MapLibrary.Entry? map) => customOd ?? Difficulty(map?.Map.OD, 8);
    private static double Difficulty(double? value, double fallback) =>
        value is double v && double.IsFinite(v) ? Math.Clamp(v, 0, 10) : fallback;
    private static string Size(Area a) => $"{a.W:0.0#} x {a.H:0.0#} mm";
    private static (double Fixed, int Runs) Duration(PlaySet set)
    {
        int runs = set.Objects == null && set.Notes.Count > 0 ? set.Notes[^1].Run + 1 : 1;
        return (set.End - runs * set.Preempt, runs);
    }

    /// <summary>nib's own jumps (as many as asked), or a loaded map whole, as osu! plays it.</summary>
    private static PlaySet SnapSet(MapLibrary.Entry? map, int count, double rate, int seed) =>
        map == null
            ? Aim.Build("snap test   nib jumps", [Aim.NibJumps(count == 0 ? 400 : count, seed)], 4, Ar(map), Od(map), rate, warmUp: false)
            : MapPlay.Build(map.Map, rate, $"snap test   {map.Map.Name}", Ar(map), Od(map));

    /// <summary>Rounds of similar jumps, one per size; the sizes in random order.</summary>
    private static (PlaySet Set, double[] Scales) SweepSet(MapLibrary.Entry? map, double[] scales, double rate)
    {
        var order = scales.OrderBy(_ => Random.Shared.Next()).ToArray();
        var rounds = new List<IReadOnlyList<IReadOnlyList<(double X, double Y, double T)>>>();
        if (map == null)
        {
            for (int r = 0; r < order.Length; r++) rounds.Add(Aim.NibJumps(SweepJumps + 8, 7000 + r));
            return (Aim.Build("area sweep   nib jumps", rounds, 4, Ar(map), Od(map), rate, warmUp: true), order);
        }
        foreach (var b in Aim.Deal(map.Map.JumpRuns(), order.Length, SweepJumps)) rounds.Add(b.Select(Aim.Points).ToList());
        return (Aim.Build($"area sweep   {map.Map.Name}", rounds, map.Map.CS, Ar(map), Od(map), rate, true), order);
    }

    private Control CompareCard(Profile p, TabletInfo t, MapLibrary.Entry? map)
    {
        var choices = new List<TestSetup> { new("current", p.Clone()) };
        choices.AddRange(Tuning.Choices(p));
        try
        {
            foreach (var path in Directory.EnumerateFiles(PresetsPage.Dir, "*.conf").Order())
            {
                Profile loaded;
                try { loaded = Profile.Parse(File.ReadAllText(path), p, preset: true); }
                catch (InvalidDataException) { continue; }
                var a = loaded.Tablet;
                if (!(a.W >= 1 && a.H >= 1 && a.W <= t.WidthMm && a.H <= t.HeightMm &&
                      a.X >= 0 && a.X <= t.WidthMm && a.Y >= 0 && a.Y <= t.HeightMm && double.IsFinite(a.Rot))) continue;
                choices.Add(new("preset / " + Path.GetFileNameWithoutExtension(path), Tuning.WithSetup(p, loaded)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Core.I.Say("could not read presets", Level.Warning); }
        var names = choices.Select(c => c.Name).ToArray();
        if (!names.Contains(aName)) aName = names[0];
        if (!names.Contains(bName)) bName = names[1];
        var controls = Ui.Row(Ui.T("a", "dim"), Ui.Combo(names, aName, v => aName = v ?? names[0], 200),
            Ui.T("b", "dim"), Ui.Combo(names, bName, v => bName = v ?? names[1], 200),
            Ui.B("compare", () =>
            {
                if (aName == bName) { Core.I.Say("pick two different setups", Level.Warning); return; }
                Start(choices.Where(c => c.Name == aName || c.Name == bName).ToArray());
            }),
            Ui.B("auto tune", () => Start(Tuning.Choices(p)), "primary"));
        var card = Ui.Col(Ui.H("profile test   /   identical jumps"), controls,
            Ui.T("compare area + filters. auto tune tests six quiet / prediction setups on your area.", "dim"));
        ToolTip.SetTip(controls, "same jumps and warm-up in random profile order. saved presets keep the current display and bindings. esc restores the edited profile. predict uses immediate resample at 2000 hz.");
        if (comparison is { } c)
        {
            foreach (var row in c.Scores)
            {
                var label = Ui.T(row.Setup.Name);
                label.Width = 208;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(label, Size(row.Setup.Settings.Tablet) + "   " + Tuning.Chain(row.Setup.Settings));
                var meter = new Border { Width = 110, Height = 10, Background = Ui.Bg2, VerticalAlignment = VerticalAlignment.Center,
                    Child = new Border { Width = 110 * row.Jumps.Accuracy, HorizontalAlignment = HorizontalAlignment.Left,
                        Background = row == c.Choice ? Ui.Acc : Ui.Blue } };
                var err = row.Clear > 0 ? $"{row.Error:0.00} r" : "—";
                card.Children.Add(Ui.Row(label, meter, Ui.T($"{row.Jumps.Accuracy,6:0.0%}   {row.Jumps.Misses} miss   {err}   {row.Jumps.Count} jumps", "dim")));
            }
            var verdict = Ui.T(c.Reason);
            ToolTip.SetTip(verdict, "r = mean landing error in circle radii. loss = accuracy deficit + 0.25 × landing error capped at 2 radii. needs a lead over every alternative larger than 2 paired standard errors and 0.01.");
            card.Children.Add(verdict);
            if (c.Choice is { } best)
            {
                var rec = Ui.H($"recommended   {best.Setup.Name}");
                rec.Foreground = Ui.Acc;
                card.Children.Add(Ui.Row(rec, Ui.B("use setup", () =>
                {
                    if (Core.I.Tablet != t || Core.I.Profile is not { } current) return;
                    Core.I.Use(Tuning.WithSetup(current, best.Setup.Settings));
                    Core.I.Say("setup applied. save to keep it.");
                }, "primary")));
            }
        }
        return Ui.Panel(card, 12);

        void Start(TestSetup[] order)
        {
            Random.Shared.Shuffle(order);
            var runs = map == null ? null : Aim.Deal(map.Map.JumpRuns(), 1, 48)[0].Select(Aim.Points).ToList();
            var set = Tuning.Matched(order.Length, Ar(map), Od(map), speed, Environment.TickCount, runs, map?.Map.CS ?? 4);
            var win = new PlayWindow(set, p.Clone(), t, roundSetups: order);
            win.Finished += o =>
            {
                if (!ReferenceEquals(Core.I.Tablet, t)) return;
                if (!o.Completed || o.Grades == null) { Core.I.Say("test stopped. original setup restored."); return; }
                comparison = Tuning.Evaluate(order, set, o.Landings, o.Grades);
                (Content as ScrollViewer)?.ScrollToHome();
                Rebuild();
                Core.I.Say("comparison complete. original setup restored.");
            };
            win.Show();
        }
    }

    private void StartSnap(Profile p, TabletInfo t, MapLibrary.Entry? map)
    {
        var basis = p.Clone();
        var set = SnapSet(map, jumps, speed, Environment.TickCount);
        var win = new PlayWindow(set, basis, t);
        win.Finished += o =>
        {
            if (Core.I.Tablet != t) return;
            var trials = Aim.SnapTrials(o.Set.Notes, o.Landings, o.AtEdge);
            var result = Snap.Analyze(trials);
            SetLastSnap(result, basis.Tablet, Info(o), o.Jumps, Tuning.Heat(o.Set, o.Landings));
            (Content as ScrollViewer)?.ScrollToHome();
            Rebuild();
            Core.I.Say(result.Used < Snap.MinJumps ? "too few clear jumps. try a longer test." :
                $"recommended area   {Size(Snap.Advise(result, basis.Tablet, t).Size ?? basis.Tablet)}");
        };
        win.Show();
    }

    private void StartSweep(Profile p, TabletInfo t, MapLibrary.Entry? map)
    {
        var basis = p.Clone();
        var (set, order) = SweepSet(map, Fitts.SweepScales(Sweeps[sweep].Scales, basis.Tablet, t), speed);
        var win = new PlayWindow(set, basis, t, order);
        win.Finished += o =>
        {
            if (Core.I.Tablet != t) return;
            if (!o.Completed)
            {
                Core.I.Say("area sweep stopped: your area is back");
                return;
            }
            var rounds = order.Select((s, r) => Fitts.Evaluate(s, Aim.FittsTrials(o.Set.Notes, o.Landings, o.Set.Radius, r))).ToList();
            SetLastSweep(rounds, basis.Tablet, Info(o), o.Jumps, Tuning.Heat(o.Set, o.Landings));
            Rebuild();
            Core.I.Say("area sweep done, your area is back");
        };
        win.Show();
    }

    private static string Info(PlayOutcome o)
    {
        int split = o.Set.Title.IndexOf("   ", StringComparison.Ordinal);
        string name = split < 0 ? o.Set.Title : o.Set.Title[(split + 3)..];
        string fps = o.Fps > 0 ? $"   {o.Fps:0} fps" : "";
        return $"{name}\n{o.Set.Difficulty}   {o.Accuracy * 100:0.0}%{fps}" + (o.Completed ? "" : "   partial") +
               $"\n300 × {o.N300}    100 × {o.N100}    50 × {o.N50}    miss × {o.Misses}    combo {o.MaxCombo}x";
    }

    private async Task LoadMap()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        IStorageFolder? start = OsuLocal.Songs is { } songs && Directory.Exists(songs) ? await top.StorageProvider.TryGetFolderFromPathAsync(songs) : null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "load an osu! map (.osz or .osu)",
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = [new FilePickerFileType("osu! map") { Patterns = ["*.osz", "*.osu"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try
        {
            var added = MapLibrary.Import(path);
            if (added.Count == 0)
            {
                Core.I.Say("no osu!standard difficulty with jumps in that file", Level.Warning);
                return;
            }
            var best = added.MaxBy(a => a.Jumps)!;
            source = Path.GetFileName(best.File);
            Save();
            Core.I.Say($"loaded {best.Map.Name}: {best.Jumps} jumps" + (added.Count > 1 ? $", +{added.Count - 1} more difficulties" : ""));
            Rebuild();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Core.I.Say($"could not read the map: {e.Message}", Level.Error);
        }
    }

    private async void AnalyzeReplays(Profile p)
    {
        if (replayRunning) return;
        replayRunning = true;
        replayStatus = "reading replays...";
        Rebuild();
        var basis = p.Tablet.Clone();
        var tablet = Core.I.Tablet;
        void Progress(string s) => Dispatcher.UIThread.Post(() =>
        {
            replayStatus = s;
            if (replayStatusText != null) replayStatusText.Text = s;
        });
        try
        {
            var rep = await Task.Run(() => Replays.Analyze(replayCount, Progress));
            replayStatus = rep == null ? "no usable replays (osu!standard, map in Songs)" : "";
            if (rep != null && Core.I.Tablet == tablet) SetLastReplays(rep, basis);
        }
        catch (Exception e)
        {
            replayStatus = "could not read the replays: " + e.Message;
        }
        replayRunning = false;
        Rebuild();
    }

    // ------------------------------------------------------------------------------------------ settings

    private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "lab.txt");

    private static void Load()
    {
        if (loaded) return;
        loaded = true;
        if (!File.Exists(SettingsFile))
        {
            source = MapLibrary.All().FirstOrDefault() is { } m ? Path.GetFileName(m.File) : "";  // a map already in the library: play that
            return;
        }
        try
        {
            foreach (var line in File.ReadAllLines(SettingsFile))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var (k, v) = (line[..eq].Trim(), line[(eq + 1)..].Trim());
                bool valid = double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d);
                switch (k)
                {
                    case "source": source = v; break;
                    case "speed": speed = Speeds.Contains(d) ? d : 1; break;
                    case "ar": customAr = valid && d is >= 0 and <= 10 ? d : null; break;
                    case "od": customOd = valid && d is >= 0 and <= 10 ? d : null; break;
                    case "jumps": jumps = JumpCounts.Contains((int)d) ? (int)d : 200; break;
                    case "sweep": sweep = Math.Clamp((int)d, 0, Sweeps.Length - 1); break;
                    case "replays": replayCount = ReplayCounts.Contains((int)d) ? (int)d : 50; break;
                }
            }
        }
        catch (IOException) { /* defaults */ }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, string.Join(Environment.NewLine,
                $"source = {source}",
                $"speed = {speed.ToString(CultureInfo.InvariantCulture)}",
                $"ar = {customAr?.ToString(CultureInfo.InvariantCulture) ?? "auto"}",
                $"od = {customOd?.ToString(CultureInfo.InvariantCulture) ?? "auto"}",
                $"jumps = {jumps}",
                $"sweep = {sweep}",
                $"replays = {replayCount}"));
        }
        catch (IOException) { /* only a convenience */ }
    }

    // ------------------------------------------------------------------------------------------ snap results

    private static StackPanel ResultHeading(string header)
    {
        int split = header.IndexOf('\n');
        var title = Ui.H(split < 0 ? header : header[..split]);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, title.Text);
        var col = Ui.Col(title);
        if (split >= 0) col.Children.Add(Ui.T(header[(split + 1)..], "dim"));
        return col;
    }

    private static void Recommend(StackPanel col, Area area, Area basis, string verdict)
    {
        var line = Ui.H($"recommended area   {Size(area)}");
        line.Foreground = Ui.Acc;
        var tested = Ui.H($"tested   {Size(basis)}");
        tested.Foreground = Ui.Dim;
        var row = Ui.Row(line, tested);
        row.Spacing = 24;
        col.Children.Add(row);
        var detail = Ui.T(verdict);
        detail.TextWrapping = TextWrapping.Wrap;
        col.Children.Add(detail);
    }

    private static Button Apply(string label, Area area, TabletInfo tablet, bool primary = false, bool perAxis = false)
    {
        return Ui.B(label, () =>
        {
            var p = Core.I.Profile;
            if (p == null || Core.I.Tablet != tablet) return;
            p.Tablet = area.Clone();
            if (perAxis) p.Lock = false;
            Core.I.Replaced();
            Core.I.Say($"area set to {Size(area)}, rotation {area.Rot:0.#} deg (not saved yet)");
        }, primary ? "primary" : "");
    }

    private static void AddAccuracy(StackPanel col, JumpAccuracy? scores, bool sweep = false)
    {
        if (scores == null) return;
        int total = scores.Directions.Sum(s => s.Count);
        if (total == 0)
        {
            col.Children.Add(Ui.T("no scored jumps to circles yet", "dim"));
            return;
        }
        double accuracy = scores.Directions.Sum(s => s.Points) / (300.0 * total);
        var header = Ui.H($"jump accuracy   {accuracy:0.0%}   {total} jumps" + (sweep ? "   all sizes" : ""));
        ToolTip.SetTip(header, "grades on circles after jumps, including misses. excludes warm-up, short moves, slider heads and spinners. the area estimate uses cursor positions separately.");
        col.Children.Add(header);
        static StackPanel Bars(string title, string[] labels, JumpScore[] values, IBrush color)
        {
            var stack = Ui.Col(Ui.T(title, "dim"));
            stack.Spacing = 4;
            for (int i = 0; i < values.Length; i++)
            {
                var v = values[i];
                var label = Ui.T(labels[i]);
                label.Width = 86;
                var meter = new Border
                {
                    Width = 124, Height = 10, Background = Ui.Bg2, VerticalAlignment = VerticalAlignment.Center,
                    Child = new Border { Width = 124 * v.Accuracy, HorizontalAlignment = HorizontalAlignment.Left, Background = color }
                };
                var pct = Ui.T(v.Count == 0 ? "  --" : $"{v.Accuracy,6:0.0%}", v.Count == 0 ? "dim" : null);
                pct.Width = 53;
                var row = Ui.Row(label, meter, pct, Ui.T($"{v.Count,3}", "dim"));
                ToolTip.SetTip(row, $"{v.Count} jumps, {v.Misses} misses");
                stack.Children.Add(row);
            }
            return stack;
        }
        var directions = Bars("direction", ["right", "down right", "down", "down left", "left", "up left", "up", "up right"], scores.Directions, Ui.Acc);
        var distances = Bars("distance in osu px", ["90–219", "220–299", "300+"], scores.Distances, Ui.Blue);
        distances.Children.Add(Ui.T("300 / 100 / 50 / miss on circles\nafter jumps. last column = count.", "dim"));
        distances.VerticalAlignment = VerticalAlignment.Top;
        var chart = Ui.Row(directions, distances);
        chart.Spacing = 32;
        col.Children.Add(chart);
    }

    private static void AddHeat(StackPanel col, AimHeat? heat)
    {
        if (heat == null || heat.Count.Sum() == 0) return;
        var legend = Ui.Col(Ui.H("landing heatmap   /   osu! playfield"),
            Ui.T($"{heat.Count.Sum()} landings    {heat.Off.Sum()} outside the circle", "dim"),
            Ui.T("accent  inside        amber   outside", "dim"),
            Ui.T("brighter cells = more landings", "dim"));
        col.Children.Add(Ui.Row(new LandingPlot(heat), legend));
    }

    private Control SnapResults(SnapResult r, Area basis, TabletInfo t, string header, string? extra, JumpAccuracy? scores = null, AimHeat? heat = null)
    {
        var col = ResultHeading(header);
        if (r.Used < Snap.MinJumps)
        {
            col.Children.Add(Ui.T($"only {r.Used} clear jumps. need at least {Snap.MinJumps} to recommend an area.", "dim"));
            AddHeat(col, heat);
            AddAccuracy(col, scores);
            return Ui.Panel(col, 12);
        }

        var advice = Snap.Advise(r, basis, t);
        string reason = advice.Verdict;
        if (advice.Size is { } target)
        {
            double scale = target.W / basis.W;
            reason = r.Gain < 1 ? $"your jumps fall {1 - r.Gain:0.#%} short." : $"your jumps go {r.Gain - 1:0.#%} too far.";
            reason += $" scale both sides by {scale - 1:+0.#%;-0.#%}." + (scale < r.Gain - 0.005 ? " limited by tablet size." : "");
        }
        Recommend(col, advice.Size ?? basis, basis, reason);
        var buttons = Ui.Row();
        if (advice.Size is { } size) buttons.Children.Add(Apply("use this area", size, t, primary: true));
        if (advice.PerAxis is { } axes)
        {
            col.Children.Add(Ui.T($"per axis   {Size(axes)} (unlocks the aspect ratio)", "dim"));
            buttons.Children.Add(Apply("use per-axis size", axes, t, perAxis: true));
        }
        if (advice.Turned is { } rot)
        {
            col.Children.Add(Ui.T($"turned {r.RotationDeg:+0.0;-0.0}°: rotation {rot.Rot:0.#}° lines your snaps up.", "dim"));
            buttons.Children.Add(Apply(advice.Size != null ? "use size + rotation" : "use rotation", rot, t));
        }
        if (buttons.Children.Count > 0)
        {
            buttons.Children.Add(Ui.T("then save", "dim"));
            col.Children.Add(buttons);
        }
        var jumpsUsed = Ui.T($"{r.Used} jumps   {r.Dropped} left out   gain {r.Gain:0.00}x (±{r.GainSe:0.00})", "dim");
        ToolTip.SetTip(jumpsUsed, "gain is how far your cursor went relative to the target. unclear landings, slips and edge hits are left out.");
        col.Children.Add(jumpsUsed);
        col.Children.Add(Ui.T($"x {r.GainX:0.00}   y {r.GainY:0.00}   turned {r.RotationDeg:+0.0;-0.0;0.0}° (±{r.RotationSe:0.0})   scatter ±{r.SpreadPct:0}%", "dim"));
        if (extra != null) col.Children.Add(Ui.T(extra, "dim"));
        AddHeat(col, heat);
        AddAccuracy(col, scores);
        col.Children.Add(Ui.Row(new SnapRose(r.DirGain), Ui.T("bar = how far you went, ring = exact.\n0° = right, 90° = down.", "dim")));
        return Ui.Panel(col, 12);
    }

    // ------------------------------------------------------------------------------------------ sweep results

    private Control SweepResults(List<RoundResult> rounds, Area basis, TabletInfo t)
    {
        var col = ResultHeading($"last area sweep   {lastSweepInfo}");
        if (!Fitts.CanCompare(rounds))
        {
            col.Children.Add(Ui.T("too few clear jumps to compare sizes. try another sweep.", "dim"));
            AddHeat(col, sweepHeat);
            AddAccuracy(col, sweepScores, true);
            return Ui.Panel(col, 12);
        }
        var (rec, clear) = Fitts.Recommend(rounds);
        bool change = clear && Math.Abs(rec - 1) >= 0.015;
        var ra = change ? PlayWindow.ScaledArea(basis, rec, t) : basis;
        string verdict = change ? $"change both sides by {rec - 1:+0.0%;-0.0%}. the sweep restored your original area."
            : clear ? "keep the tested size. no useful improvement from another size."
            : "keep the tested size. the differences are within noise.";
        Recommend(col, ra, basis, verdict);
        if (change)
            col.Children.Add(Ui.Row(Apply("use this area", ra, t, primary: true), Ui.T("then save", "dim")));
        double best = Math.Max(0.1, rounds.Max(r => r.Throughput));
        foreach (var r in rounds.OrderBy(r => r.Scale))
        {
            var a = PlayWindow.ScaledArea(basis, r.Scale, t);
            var bar = new Border { Width = Math.Max(2, r.Throughput / best * 132), Height = 12, Background = r.Throughput >= best - 1e-9 ? Ui.Acc : Ui.Dim, VerticalAlignment = VerticalAlignment.Center };
            var label = Ui.T($"{a.W,5:0.0} x {a.H,4:0.0} mm ({r.Scale - 1:+0%;-0%;0%})", Math.Abs(r.Scale - 1) < 1e-9 ? null : "dim");
            label.Width = 205;
            var nums = Ui.T($"{r.Throughput,5:0.00} ±{r.ThroughputSe:0.00} bit/s   off {r.ErrorRate * 100,3:0}%", "dim");
            ToolTip.SetTip(nums, $"{r.Trials} jumps, spread {r.EffectiveWidth:0} osu px");
            col.Children.Add(Ui.Row(label, bar, nums));
        }
        AddHeat(col, sweepHeat);
        AddAccuracy(col, sweepScores, true);

        return Ui.Panel(col, 12);
    }
}

public sealed class LandingPlot : Control
{
    private readonly AimHeat heat;
    public LandingPlot(AimHeat data) { heat = data; Width = 288; Height = 216; }
    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Ui.Bg, new Rect(Bounds.Size));
        int max = Math.Max(1, heat.Count.Max());
        for (int i = 0; i < heat.Count.Length; i++)
        {
            int n = heat.Count[i];
            double x = i % AimHeat.Cols * 12, y = i / AimHeat.Cols * 12;
            ctx.FillRectangle(Ui.Bg2, new Rect(x, y, 10, 10));
            if (n == 0) continue;
            using (ctx.PushOpacity(0.35 + 0.65 * Math.Sqrt((double)n / max)))
            {
                double amber = 10.0 * heat.Off[i] / n;
                if (amber < 10) ctx.FillRectangle(Ui.Acc, new Rect(x, y, 10 - amber, 10));
                if (amber > 0) ctx.FillRectangle(Ui.Warn, new Rect(x + 10 - amber, y, amber, 10));
            }
        }
    }
}

/// <summary>8 bars, one per snap direction: length = how far the hand went relative to the jump, ring = 1.0.</summary>
public sealed class SnapRose : Control
{
    private const double Max = 1.35;
    private readonly double[] gains;

    public SnapRose(double[] gains)
    {
        this.gains = gains;
        Width = 240;
        Height = 240;
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Ui.Bg, new Rect(Bounds.Size));
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double unit = (Math.Min(Bounds.Width, Bounds.Height) / 2 - 34) / Max;
        ctx.DrawEllipse(null, new Pen(Ui.Line, 2), c, unit, unit);
        var typeface = new Typeface(Ui.Mono);
        for (int d = 0; d < gains.Length; d++)
        {
            double a = d * 2 * Math.PI / gains.Length, cos = Math.Cos(a), sin = Math.Sin(a);
            var g = gains[d];
            if (double.IsNaN(g)) continue;
            double len = Math.Clamp(g, 0, Max) * unit;
            var brush = Math.Abs(g - 1) < 0.03 ? Ui.Acc : g > 1 ? Ui.Warn : Ui.Blue;
            ctx.DrawLine(new Pen(brush, 6), c, new Point(c.X + cos * len, c.Y + sin * len));
            var ft = new FormattedText(g.ToString("0.00", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                                       FlowDirection.LeftToRight, typeface, 11, Ui.Dim);
            double lr = Max * unit + 16;
            ctx.DrawText(ft, new Point(c.X + cos * lr - ft.Width / 2, c.Y + sin * lr - ft.Height / 2));
        }
        ctx.FillRectangle(Ui.Fg, new Rect(c.X - 3, c.Y - 3, 6, 6));
    }
}
