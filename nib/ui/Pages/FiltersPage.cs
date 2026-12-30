using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nib.Pages;

/// <summary>
/// The core's filters. Per report, inside the reader thread: quiet, antichatter, smooth, radial, then AbstractQbit's
/// radial follow. After that an optional output-rate stage (devocub or resample) moves the cursor at its own rate.
/// On top: the chain in its real order (lit = on) and what it costs all together. Each card: name, on/off, one line,
/// a "costs" line in lag (ms) or trail (mm and screen px at the current area); the settings only while it is on,
/// every setting with its own tooltip.
/// </summary>
public sealed class FiltersPage : Section
{
    public override string Title => "filters";
    public override bool Live => true;  // the noise table is live

    private sealed class BandRow
    {
        public required TextBlock Label, Samples, Sigma;
        public required Border Bar;
        public required StackPanel Row;
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly List<BandRow> bands = [];
    private readonly List<Action> refresh = [];  // the chain, the total and every "costs" line: redone on each edit
    private TextBlock? quietNow, outNow;
    private double sigmaUm = 30;  // the noise quiet works with right now (the core's own fallback until it has learned)
    private double reportHz;      // the tablet's measured rate while the pen is in range

    private void Touch()
    {
        foreach (var r in refresh) r();
    }

    private void Changed()
    {
        Core.I.Changed();
        Touch();
    }

    /// <summary>Screen pixels per tablet millimetre at the current area (rotation keeps the scale).</summary>
    private static double PxPerMm(Profile p) => p.Tablet.W > 0 ? p.Display.W / p.Tablet.W : 1;

    private static string Mm(Profile p, double mm) => string.Create(Inv, $"{mm:0.##} mm = {mm * PxPerMm(p):0.#} px");

    private double ReportMs => reportHz >= 1 ? 1000 / reportHz : Core.I.ReportMs;

    // ---------------------------------------------------------- what the core's formulas cost
    /// <summary>quiet and antichatter: a pen that goes further than the radius in one report passes 1:1.</summary>
    private string Damped(Profile p, double mm) =>
        string.Create(Inv, $"faster than {mm / ReportMs * 1000:0} mm/s the pen passes 1:1; slower, the cursor is up to {Mm(p, mm)} behind");

    /// <summary>Steady lag of the average: a = 1 - e^(-dt / time), one step per report, so less at a low report rate.</summary>
    private double SmoothLagMs(Profile p) => ReportMs / (Math.Exp(ReportMs / p.SmoothMs) - 1);

    private static double QuietMm(Profile p, double sigmaUm) => Math.Clamp(p.QuietK * sigmaUm, 5, 1000) / 1000;

    /// <summary>Devocub far from the pen, where the antichatter part fades: the steady lag and the time to cover 90 % (ms).</summary>
    private static (double lag, double ninety) DcBig(Profile p)
    {
        var tick = 1000 / p.DcHz;
        var weight = p.DcLatency <= 0 ? 1 : 1 - Math.Pow(0.1, tick / p.DcLatency);
        var share = p.DcOffsetY <= 0 ? 1 : Math.Min(1, weight / p.DcOffsetY);
        return share >= 1 ? (0, 0) : (tick * (1 - share) / share, tick * Math.Log(0.1) / Math.Log(1 - share));
    }

    protected override Control Build()
    {
        var p = Core.I.Profile;
        bands.Clear();
        refresh.Clear();
        quietNow = outNow = null;
        if (p == null) return NoTablet();
        var root = Ui.Col();
        root.Children.Add(Ui.Row(Ui.B("minimum latency", () =>
        {
            Core.I.Use(Tuning.Direct(p));
            Core.I.Say("raw pen at tablet rate. area and bindings kept. save to keep this mode.");
        }, "primary"), Ui.T("direct output   /   all filters off   /   keeps area and bindings", "dim")));
        if (OperatingSystem.IsWindows())
        {
            Action<int>? activate = null;
            var method = Ui.Tabs(["sendinput", "setcursorpos"], i =>
            {
                if (p.UseCursorPos == (i == 1)) return;
                p.UseCursorPos = i == 1;
                activate?.Invoke(i);
                Changed();
            }, out var select);
            activate = select;
            select(p.UseCursorPos ? 1 : 0);
            var row = Ui.Row(Ui.T("cursor output", "h"), method);
            ToolTip.SetTip(row, "sendinput is the default. setcursorpos moves the windows cursor directly. " +
                "use sendinput if a game misses movement. clicks and keys always use sendinput.");
            root.Children.Add(Ui.Panel(row, 8));
        }
        root.Children.Add(Chain(p));

        // ---------------------------------------------------------- output rate first: the one most players touch
        root.Children.Add(OutputStage(p));

        root.Children.Add(Ui.T("per report, in this order", "h"));

        // ---------------------------------------------------------- quiet
        quietNow = Ui.T("move the pen slowly for a few seconds to teach the core", "dim");
        var table = Ui.Col();
        table.Spacing = 2;
        for (int b = 0; b < 17; b++)
        {
            var row = new BandRow
            {
                Label = Ui.T(BandName(b), "dim"),
                Samples = Ui.T("", "dim"),
                Sigma = Ui.T("", null),
                Bar = new Border { Height = 10, Width = 0, Background = Ui.Acc, VerticalAlignment = VerticalAlignment.Center },
                Row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, IsVisible = false },
            };
            row.Label.Width = 110;
            row.Samples.Width = 120;
            row.Sigma.Width = 90;
            row.Row.Children.AddRange([row.Label, row.Sigma, row.Bar, row.Samples]);
            bands.Add(row);
            table.Children.Add(row.Row);
        }
        var forget = Ui.Row(Ui.B("forget learned noise", async () =>
        {
            await Core.I.ResetNoise();
        }, "danger"));
        ToolTip.SetTip(forget, "after a new tablet surface, a firmware change or a move to another pc. it learns again in a minute of use.");
        var auto = Ui.Check("auto strength", () => p.QuietAuto, v => { p.QuietAuto = v; Changed(); });
        ToolTip.SetTip(auto, "strength sets the maximum at rest. speed and acceleration above the noise floor reduces the radius smoothly to zero. curve stays as set.");
        var adapt = Ui.Row(auto, Ui.T("less damping as the pen speeds up", "dim"));
        root.Children.Add(Filter(p, "quiet", "calms your tablet's own sensor noise.",
            "the core learns the noise while you use the pen: when the pen is slow, the second difference of its position is " +
            "pure sensor noise. one estimate per hover height (the sensor is noisier higher up); the radius follows the height " +
            "you are at. while the pen is within the radius of the cursor, the cursor covers only a part of the way per report (the " +
            "closer, the less); once it is further, the cursor lands right on the pen. so slow moves trail a little too.",
            () => p.QuietOn, v => p.QuietOn = v, Ui.Col(adapt, table, forget), quietNow,
            () => p.QuietAuto ? $"auto reduces the radius from {Mm(p, QuietMm(p, sigmaUm))} at rest to zero on fast moves"
                              : Damped(p, QuietMm(p, sigmaUm)),
            ("strength", "x noise", () => p.QuietK, v => p.QuietK = Math.Clamp(v, 1, 20), 0.5,
             "radius = strength x the measured noise. of a resting pen's jitter about 74 % is left at 3, 39 % at 5, 18 % at 10 (curve 2); higher = slow moves trail more."),
            ("curve", "", () => p.QuietPower, v => p.QuietPower = Math.Clamp(v, 0.5, 6), 0.5,
             "inside the radius the cursor covers (distance / radius) ^ curve of the way per report, at least 2 %. higher = calmer and slower.")));

        // ---------------------------------------------------------- classic ones
        root.Children.Add(Filter(p, "antichatter", "same as quiet with a radius you set by hand.",
            "while the pen is within the radius of the cursor, the cursor covers only a part of the way per report (the closer, the less); " +
            "once it is further, the cursor lands right on the pen. a big radius drags at every slow move: quiet sets its own from the noise.",
            () => p.AntichatterOn, v => p.AntichatterOn = v, null, null,
            () => Damped(p, p.AntichatterMm),
            ("radius", "mm", () => p.AntichatterMm, v => p.AntichatterMm = Math.Max(0.01, v), 0.05,
             "how far from the cursor the pen gets before the cursor jumps right onto it."),
            ("curve", "", () => p.AntichatterPower, v => p.AntichatterPower = Math.Clamp(v, 0.5, 6), 0.5,
             "inside the radius the cursor covers (distance / radius) ^ curve of the way per report, at least 2 %. higher = calmer and slower.")));

        root.Children.Add(Filter(p, "smooth", "a calmer cursor that is always a little behind.",
            "an exponential average with a time constant in ms. it steps once per report, so on a slow tablet the same time smooths " +
            "and lags less. the lag is the same at any pen speed: it hides noise and shaky hands, and it costs aim.",
            () => p.SmoothOn, v => p.SmoothOn = v, null, null,
            () => string.Create(Inv, $"lag ~{SmoothLagMs(p):0.##} ms at every speed"),
            ("time", "ms", () => p.SmoothMs, v => p.SmoothMs = Math.Clamp(v, 0.1, 100), 0.5,
             "time constant: the cursor covers 63 % of the way in this time. higher = calmer and further behind.")));

        root.Children.Add(Filter(p, "radial", "the cursor moves only once the pen leaves a circle around it.",
            "\"string pull\": the cursor stays put while the pen is inside the radius and is dragged along its edge after. " +
            "a resting pen's noise stays inside the circle, but a moving cursor is one radius behind, and after a turn back the " +
            "pen crosses up to the whole circle before the cursor moves. recenter > 0 keeps pulling the cursor to the pen, moving or not.",
            () => p.RadialOn, v => p.RadialOn = v, null, null,
            () => $"cursor up to {Mm(p, p.RadialMm)} behind the pen" +
                  (p.RadialRecenterMs > 0 ? string.Create(Inv, $", pulled to it all the time (63 % in {p.RadialRecenterMs:0} ms)") : ""),
            ("radius", "mm", () => p.RadialMm, v => p.RadialMm = Math.Clamp(v, 0, 10), 0.05,
             "the circle the pen moves in freely."),
            ("recenter", "ms", () => p.RadialRecenterMs, v => p.RadialRecenterMs = Math.Clamp(v, 0, 1000), 5,
             "0 = off. otherwise the cursor is always pulled to the pen, 63 % of the way in this time: shorter = closer to the pen, less calm.")));

        // ---------------------------------------------------------- ported
        root.Children.Add(Filter(p, "radial follow", "AbstractQbit's: the cursor on a soft string.",
            "port of AbstractQbit's Radial Follow (tablet coordinates): no movement inside the inner radius, a smooth catch-up " +
            "between it and the outer one, where the lag stops growing (unless leak is on). same settings and defaults, identical output to the original code.",
            () => p.RfOn, v => p.RfOn = v, null, null,
            () => $"cursor up to {Mm(p, Math.Max(p.RfOuter, p.RfInner))} behind" +
                  (p.RfLeak > 0 ? ", more on fast moves (leak)" : "") + (p.RfInner > 0 ? $", still under {Mm(p, p.RfInner)}" : ""),
            ("outer radius", "mm", () => p.RfOuter, v => p.RfOuter = Math.Clamp(v, 0, 1000), 0.1,
             "the furthest the cursor gets behind the pen (with leak 0)."),
            ("inner radius", "mm", () => p.RfInner, v => p.RfInner = Math.Clamp(v, 0, 1000), 0.05,
             "inside it the cursor does not move at all (a dead zone, like radial)."),
            ("smoothing", "0.0001-1", () => p.RfSmoothing, v => p.RfSmoothing = Math.Clamp(v, 0.0001, 1), 0.01,
             "the share of the distance left after each report, between the radii: 1 = smoothest, small = almost no lag."),
            ("soft knee", "0-100", () => p.RfKnee, v => p.RfKnee = Math.Clamp(v, 0, 100), 0.1,
             "how gradually the lag reaches its limit at the outer radius. 0 = a sharp corner."),
            ("leak", "0-1", () => p.RfLeak, v => p.RfLeak = Math.Clamp(v, 0, 1), 0.05,
             "lets the lag grow past the outer radius on fast moves: 0 = a hard limit, 1 = no limit.")));

        Touch();
        return Ui.Scroll(root);
    }

    // ---------------------------------------------------------- the chain and its total
    private Control Chain(Profile p)
    {
        var steps = new (string name, Func<bool> on)[]
        {
            ("quiet", () => p.QuietOn), ("antichatter", () => p.AntichatterOn), ("smooth", () => p.SmoothOn),
            ("radial", () => p.RadialOn), ("radial follow", () => p.RfOn),
            ("output rate", () => p.RsOn || p.DcOn),
        };
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(Control c)
        {
            c.Margin = new Thickness(0, 0, 8, 4);
            wrap.Children.Add(c);
        }
        Add(Ui.T("pen", null));
        foreach (var (name, on) in steps)
        {
            Add(Ui.T(">", "dim"));
            var t = Ui.T(name, null);
            refresh.Add(() =>
            {
                var lit = on();
                t.Text = name == "output rate" && lit ? (p.DcOn ? "devocub" : "resample") : name;
                t.Foreground = lit ? Ui.Acc : Ui.Dim;
                t.FontWeight = lit ? FontWeight.Bold : FontWeight.Normal;
            });
            Add(t);
        }
        Add(Ui.T(">", "dim"));
        Add(Ui.T("cursor", null));
        ToolTip.SetTip(wrap, "the order the core runs them in, highlighted = on. all off = the raw pen, at the tablet's own rate.");

        var total = Ui.T("", null);
        total.TextWrapping = TextWrapping.Wrap;
        var hints = Ui.T("", null);
        hints.Foreground = Ui.Warn;
        hints.TextWrapping = TextWrapping.Wrap;
        ToolTip.SetTip(hints, "output modes are exclusive. other filters run in order and their effects can add up. your settings are unchanged.");
        refresh.Add(() =>
        {
            var text = string.Join("\n", p.FilterHints().Select(h => "! " + h));
            if (hints.Text != text) hints.Text = text;
            hints.IsVisible = text.Length != 0;
        });
        refresh.Add(() =>
        {
            var lag = (p.SmoothOn ? SmoothLagMs(p) : 0) +
                      (p.DcOn ? DcBig(p).lag : 0) +
                      (p.RsOn && !p.DcOn && !p.RsImmediate ? (1 - p.RsPredict) * ReportMs : 0);
            var trail = (p.QuietOn ? QuietMm(p, sigmaUm) : 0) + (p.AntichatterOn ? p.AntichatterMm : 0) +
                        (p.RadialOn ? p.RadialMm : 0) + (p.RfOn ? Math.Max(p.RfOuter, p.RfInner) : 0);
            var parts = new List<string>();
            if (lag > 0.05) parts.Add(string.Create(Inv, $"~{lag:0.#} ms on steady large moves"));
            if (trail > 0) parts.Add($"up to {Mm(p, trail)} behind");
            if (p.RfOn && p.RfLeak > 0) parts.Add("more on fast moves (leak)");
            var any = p.QuietOn || p.AntichatterOn || p.SmoothOn || p.RadialOn || p.RfOn || p.DcOn || p.RsOn;
            total.Text = parts.Count == 0 ? any ? "no fixed smoothing delay estimated. small movements may still be damped." : "nothing is on: the cursor is the raw pen." : "all together: " + string.Join(", ", parts) +
                         (reportHz < 1 && Core.I.ReportMs == 7.5 ? " (estimate until the pen moves)." : ".");
            total.Foreground = lag > 8 || trail * PxPerMm(p) > 8 ? Ui.Warn : Ui.Fg;
        });
        ToolTip.SetTip(total, "lag = time the cursor is behind the pen (smooth, resample, devocub on big moves; devocub's small ones lag more). " +
                              "behind = the furthest it can trail: quiet and antichatter only on slow moves, radial and radial follow " +
                              "on all. px across the screen at your area now: " +
                              string.Create(Inv, $"1 mm = {PxPerMm(p):0.#} px."));
        return Ui.Panel(Ui.Col(wrap, total, hints), 12);
    }

    // ---------------------------------------------------------- output rate
    private Control OutputStage(Profile p)
    {
        var title = Ui.T("output rate (runs last)", "h");
        ToolTip.SetTip(title, "a separate high-priority thread on a high-resolution timer moves the cursor between tablet reports, " +
                              "as hawku's TabletDriver did at 1000 Hz. it runs only while the pen is in range (a report within 1.5x " +
                              "the usual interval, opentabletdriver's rule) and sleeps otherwise. useful when the tablet reports " +
                              "rarely (a stock wacom: 133 Hz); a 700 Hz-1 kHz tablet gains little.");
        var col = Ui.Col(title, Ui.T("more cursor updates than tablet reports, while the pen is in range.", "dim"));

        // switching only redraws the settings below the tabs: the page stays where it is
        var body = new ContentControl();
        Action<int>? setTab = null;
        var tabs = Ui.Tabs(["off", "resample", "devocub"], i =>
        {
            p.RsOn = i == 1;
            p.DcOn = i == 2;
            Changed();
            setTab?.Invoke(i);
            body.Content = OutputSettings(p, body);
        }, out var set);
        setTab = set;
        setTab(p.DcOn ? 2 : p.RsOn ? 1 : 0);
        col.Children.Add(tabs);
        body.Content = OutputSettings(p, body);
        col.Children.Add(body);
        return Ui.Panel(col, 12);
    }

    private TextBlock? outCost;

    /// <summary>The settings of the chosen output-rate engine; <paramref name="host"/> is redrawn when they change shape.</summary>
    private Control OutputSettings(Profile p, ContentControl host)
    {
        var mode = p.DcOn ? 2 : p.RsOn ? 1 : 0;
        var col = Ui.Col();
        void Redraw() => host.Content = OutputSettings(p, host);
        void Num(string label, string unit, Func<double> get, Action<double> set, double step, string tip, string fmt = "0.###")
        {
            var field = Ui.Field(label, Ui.Row(Ui.Num(get, v => { set(v); Changed(); }, step, fmt), Ui.T(unit, "dim")), 150);
            ToolTip.SetTip(field, tip);
            col.Children.Add(field);
        }
        outNow = null;
        outCost = null;

        if (mode == 1)
        {
            col.Children.Add(Ui.Check("immediate reports + adaptive prediction", () => p.RsImmediate, v =>
            {
                p.RsImmediate = v;
                Changed();
                Redraw();
            }));
            col.Children.Add(Ui.T(p.RsImmediate ? "actual reports first. predict only between reports and back off on turns."
                : "fixed timer. interpolate or predict between reports.", "dim"));
            Num("rate", p.RsImmediate ? "hz between reports" : "hz", () => p.RsHz, v => p.RsHz = Math.Clamp(v, 50, 2000), 125,
                "in immediate mode this is the gap timer. real reports always wake the output thread.", "0");
            Num("predict", p.RsImmediate ? "0 = actual points only, 1 = full adaptive lead" : "0 = one report late, 1 = extrapolate",
                () => p.RsPredict, v => p.RsPredict = Math.Clamp(v, 0, 1), 0.1,
                "adaptive prediction is limited to half a report or 1 mm and fades when the pen brakes. fixed mode keeps the old interpolation.", "0.##");
        }
        else if (mode == 2)
        {
            var d = Ui.T("Devocub's antichatter: holds small moves, lets big ones through.", "dim");
            ToolTip.SetTip(d, "port of Devocub's antichatter (his fork of hawku's TabletDriver, the opentabletdriver plugin \"Devocub Antichatter\"), " +
                              "matches the plugin during normal motion. resets on pen lift. every tick the cursor covers a share of the way " +
                              "to the pen: weight / ((distance + offset x)^-strength * multiplier + offset y), at most all of it.");
            col.Children.Add(d);
            Num("latency", "ms", () => p.DcLatency, v => p.DcLatency = Math.Clamp(v, 0, 1000), 1,
                "how long a big move takes to cover 90 % of the way (with offset y 1). the main smoothing knob.");
            Num("rate", "Hz", () => p.DcHz, v => p.DcHz = Math.Clamp(v, 50, 2000), 125,
                "target updates per second. when the pen rate matches, each report advances devocub directly.", "0");
            Num("strength", "", () => p.DcStrength, v => p.DcStrength = v, 0.5,
                "how sharp the line between held and free moves is. higher = moves under ~1 mm held more, bigger ones less.");
            Num("multiplier", "", () => p.DcMultiplier, v => p.DcMultiplier = Math.Max(0.0001, v), 1,
                "scales the antichatter part: bigger = small moves held more.");
            Num("offset x", "", () => p.DcOffsetX, v => p.DcOffsetX = v, 0.1,
                "added to the distance to the pen (mm): higher = small moves held less.");
            Num("offset y", "", () => p.DcOffsetY, v => p.DcOffsetY = v, 0.1,
                "the floor of the formula: 1 = big moves follow the latency, 0 = they pass at once, above 1 = slower.");
            col.Children.Add(Ui.Check("prediction", () => p.DcPredict, v => { p.DcPredict = v; Changed(); Redraw(); }));
            if (p.DcPredict)
            {
                Num("  strength", "", () => p.DcPStrength, v => p.DcPStrength = v, 0.1, "at the best speed: how far past the pen it aims, as a share of the last move.");
                Num("  sharpness", "", () => p.DcPSharpness, v => p.DcPSharpness = v, 0.1, "how narrow the band of speeds it predicts at.");
                Num("  offset x", "", () => p.DcPOffsetX, v => p.DcPOffsetX = v, 0.1, "the move per report (mm) it predicts most at.");
                Num("  offset y", "", () => p.DcPOffsetY, v => p.DcPOffsetY = v, 0.1, "the share it aims ahead at every speed (added to the strength).");
            }
            void Preset(double latency, double strength, double multiplier, double offX, double offY)
            {
                (p.DcLatency, p.DcStrength, p.DcMultiplier, p.DcOffsetX, p.DcOffsetY) = (latency, strength, multiplier, offX, offY);
                Changed();
                Redraw();
            }
            var presets = Ui.Row(Ui.T("presets", "dim"),
                Ui.B("simple", () => Preset(15, 3, 1, 0, 1)),
                Ui.B("straight", () => Preset(30, 20, 1, 0.7, 0.6)),
                Ui.B("smooth", () => Preset(10, 3, 100, 1.5, 1)),
                Ui.B("low latency", () => Preset(p.DcLatency, p.DcStrength, p.DcMultiplier, p.DcOffsetX, 0)));
            ToolTip.SetTip(presets, "the community's usual devocub settings. low latency keeps yours and sets offset y to 0.");
            col.Children.Add(presets);
        }
        if (mode != 0)
        {
            outCost = Ui.T("", "dim");
            col.Children.Add(outCost);
            outNow = Ui.T("move the pen over the tablet", "dim");
            col.Children.Add(outNow);
            UpdateOutCost(p);
        }
        return col;
    }

    private void UpdateOutCost(Profile p)
    {
        if (outCost == null) return;
        outCost.Text = p.DcOn
            ? string.Create(Inv, $"costs: big moves cover 90 % of the way {(DcBig(p).ninety < 0.05 ? "at once" : string.Create(Inv, $"in ~{DcBig(p).ninety:0.#} ms"))}, small ones take longer") +
              (p.DcPredict ? ", prediction can overshoot" : "")
            : p.RsOn && p.RsImmediate ? "reports bypass the timer. prediction can overshoot."
            : p.RsOn
                ? string.Create(Inv, $"costs: ~{(1 - p.RsPredict) * ReportMs:0.##} ms lag") +
                  (p.RsPredict > 0 ? ", overshoots on sharp turns" : "")
                : "";
        outCost.Foreground = Ui.Warn;
    }

    private bool penActive;

    public override void OnStats(StatsInfo s)
    {
        penActive = s.Hz >= 1;  // a report within the last 250 ms
        if (penActive && Math.Abs(s.Hz - reportHz) > reportHz * 0.05)
        {
            reportHz = s.Hz;
            Touch();  // resample's lag is a share of the report interval
        }
        var p = Core.I.Profile;
        if (p != null) UpdateOutCost(p);
        if (outNow == null) return;
        outNow.Text = penActive ? $"tablet {s.Hz:0} Hz · {s.MoveHz:0} moves/s · {s.OutHz:0} ticks/s" : "pen away: the thread sleeps";
        outNow.Foreground = penActive ? Ui.Acc : Ui.Dim;
    }

    public override void OnNoise(NoiseInfo n)
    {
        if (quietNow == null || bands.Count == 0) return;
        double maxSigma = Math.Max(1, n.SigmaUm.Where((s, i) => n.Samples[i] >= 50).DefaultIfEmpty(1).Max());
        for (int b = 0; b < Math.Min(bands.Count, n.SigmaUm.Length); b++)
        {
            var row = bands[b];
            var learned = n.Samples[b] >= 400;
            var current = penActive && b == n.Band;
            row.Row.IsVisible = n.Samples[b] >= 50 || current;
            row.Sigma.Text = n.Samples[b] >= 50 ? $"{n.SigmaUm[b],5:0.0} um" : "  ...";
            row.Samples.Text = learned ? $"{n.Samples[b]:0} samples" : $"learning {n.Samples[b]:0}/400";
            row.Bar.Width = n.Samples[b] >= 50 ? Math.Max(2, n.SigmaUm[b] / maxSigma * 160) : 0;
            row.Bar.Background = learned ? Ui.Acc : Ui.Dim;
            row.Label.Foreground = current ? Ui.Strong : Ui.Dim;
            row.Label.FontWeight = current ? FontWeight.Bold : FontWeight.Normal;
        }

        var p = Core.I.Profile;
        // what the core uses: the band's own estimate from 400 samples on, else the nearest band that has 400, else 30 um
        var ready = Enumerable.Range(0, n.SigmaUm.Length).Where(i => n.Samples[i] >= 400).ToList();
        var band = Math.Clamp(n.Band, 0, n.SigmaUm.Length - 1);
        var use = ready.Count == 0 ? -1 : ready.MinBy(i => Math.Abs(i - band));
        var newSigma = use < 0 ? 30 : n.SigmaUm[use];
        if (Math.Abs(newSigma - sigmaUm) > 0.05)
        {
            sigmaUm = newSigma;
            Touch();
        }

        var known = Enumerable.Range(0, n.SigmaUm.Length).Where(i => n.Samples[i] >= 50).ToList();
        quietNow.IsVisible = true;
        if (known.Count == 0)
        {
            quietNow.Text = "move the pen slowly for a few seconds to teach the core";
            return;
        }
        if (!penActive)
        {
            // with quiet on, the table below says it all
            quietNow.IsVisible = p is not { QuietOn: true };
            quietNow.Text = "learned: " + string.Join(", ", known.Take(3).Select(i => $"{n.SigmaUm[i]:0.0} um {BandName(i)}"));
            return;
        }
        quietNow.Text = $"now: {BandName(band)}, noise {sigmaUm:0.0} um" + (use < 0 ? " (still learning, 30 um assumed)" : "") +
                        (p is { QuietOn: true } ? $", radius {n.QuietRadiusUm} um" +
                            (p.QuietAuto ? $" / {QuietMm(p, sigmaUm) * 1000:0} um max" : "") :
                            $", quiet at rest {sigmaUm * (p?.QuietK ?? 5):0} um");
    }

    /// <summary>Same names as the table rows: band 0 = touching, then 4 hover units per band.</summary>
    private static string BandName(int b) => b == 0 ? "touching" : $"hover {4 * (b - 1)}-{4 * b - 1}";

    /// <summary>
    /// A filter card: [on] [name] and one line, then what it costs (<paramref name="cost"/>, redone on every edit);
    /// <paramref name="status"/> always under it, the settings and <paramref name="extra"/> only while the filter is on.
    /// <paramref name="more"/> is the tooltip on the name, each setting carries its own.
    /// </summary>
    private Control Filter(Profile p, string name, string about, string? more, Func<bool> on, Action<bool> setOn, Control? extra,
                           Control? status, Func<string> cost,
                           params (string label, string unit, Func<double> get, Action<double> set, double step, string tip)[] args)
    {
        var title = Ui.T(name, "h");
        title.Margin = new Thickness(0);
        if (more != null) ToolTip.SetTip(title, more);
        var settings = Ui.Col();
        foreach (var (label, unit, get, set, step, tip) in args)
        {
            var field = Ui.Field(label, Ui.Row(Ui.Num(get, v => { set(v); Changed(); }, step, "0.###"), Ui.T(unit, "dim")), 150);
            ToolTip.SetTip(field, tip);
            settings.Children.Add(field);
        }
        if (extra != null) settings.Children.Add(extra);
        settings.IsVisible = on();
        var check = Ui.Check("", on, v =>
        {
            setOn(v);
            settings.IsVisible = v;
            Changed();
        });
        var desc = Ui.T(about, "dim");
        desc.TextWrapping = TextWrapping.Wrap;
        var costLine = Ui.T("", "dim");
        costLine.TextWrapping = TextWrapping.Wrap;
        refresh.Add(() =>
        {
            var lit = on();
            costLine.Text = (lit ? "costs: " : "if on: ") + cost();
            costLine.Foreground = lit ? Ui.Warn : Ui.Dim;
        });
        var col = Ui.Col(Ui.Row(check, title), desc, costLine);
        if (status != null) col.Children.Add(status);
        col.Children.Add(settings);
        return Ui.Panel(col, 12);
    }
}
