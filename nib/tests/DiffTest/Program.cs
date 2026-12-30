using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Area = OpenTabletDriver.Plugin.Area;
using System.Text;
using Nib;
using OpenTabletDriver.Configurations.Parsers.Wacom.Intuos;
using OpenTabletDriver.Plugin;
using OpenTabletDriver.Plugin.Output;
using OpenTabletDriver.Plugin.Platform.Pointer;
using OpenTabletDriver.Plugin.Tablet;

if (args is ["--review"]) return ReviewTests.Compare();
if (args is ["--review-tests"]) { ReviewTests.Verify(); Console.WriteLine("Replay fixtures PASS"); return 0; }
// usage: DiffTest <path to nibtest.exe> [seed]
var nibtest = args.Length > 0 ? args[0] : throw new ArgumentException("path to nibtest.exe");
var rng = new Random(args.Length > 1 ? int.Parse(args[1]) : 472);
var inv = CultureInfo.InvariantCulture;
int failures = 0;
string lastErr = "";  // what nibtest wrote to stderr on its last run (profile warnings)

string[] Run(string mode, string extra, string input)
{
    var psi = new ProcessStartInfo(nibtest, $"{mode} {extra}".Trim())
    {
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    using var p = Process.Start(psi)!;
    var outTask = p.StandardOutput.ReadToEndAsync();
    var errTask = p.StandardError.ReadToEndAsync();
    p.StandardInput.Write(input);
    p.StandardInput.Close();
    var output = outTask.Result;
    lastErr = errTask.Result.Trim();
    p.WaitForExit();
    return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimEnd('\r')).ToArray();
}

// profile lines compared without caring how wide the key column is
static string Squash(string line) => System.Text.RegularExpressions.Regex.Replace(line.Trim(), @"\s+", " ");

void Check(string name, bool ok, string detail)
{
    if (ok) return;
    if (++failures <= 15) Console.WriteLine($"  FAIL {name}: {detail}");
}

// ------------------------------------------------------------------------------------------ 1. every report parser
// every parser OpenTabletDriver's configurations use, at every report length they declare. a probe first finds which
// values of the first three bytes steer the parser (report ids, status bits), then reports are drawn mostly from those.
{
    var table = Run("tablets", "", "").Select(l => l.Split('|')).ToArray();
    var combos = table.Select(a => (parser: a[4], len: int.Parse(a[3]))).Distinct()
        .OrderBy(c => c.parser, StringComparer.Ordinal).ThenBy(c => c.len).ToList();
    var types = new[] { typeof(IntuosReportParser).Assembly, typeof(TabletReportParser).Assembly }
        .SelectMany(a => a.GetTypes())
        .Where(t => t is { IsAbstract: false, IsGenericTypeDefinition: false } && typeof(IReportParser<IDeviceReport>).IsAssignableFrom(t))
        .GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());
    long total = 0, pens = 0, oors = 0, auxes = 0, others = 0;
    int pairs = 0, pairsBad = 0;
    foreach (var (name, cfgLen) in combos)
    {
        if (!types.TryGetValue(name, out var type))
        {
            Check("parser", false, $"{name} is not an OpenTabletDriver parser");
            continue;
        }
        foreach (var len in cfgLen > 0 ? new[] { cfgLen } : new[] { 10, 64 })
        {
            pairs++;
            int n = Math.Clamp(2_000_000 / len, 3000, 20_000);
            var tree = Discover(type, len, [], new Random(rng.Next()));
            var g = new Random(rng.Next());
            var reports = new List<byte[]>(n);
            for (int i = 0; i < n; i++) reports.Add(Gen(tree, len, g));
            var ours = Run("parse", name, string.Join("\n", reports.Select(Convert.ToHexString)) + "\n");
            var otd = (IReportParser<IDeviceReport>)Activator.CreateInstance(type)!;
            int bad = 0;
            string first = "";
            for (int i = 0; i < n; i++)
            {
                string expect;
                try { expect = Describe(otd.Parse(reports[i])); }
                catch (Exception) { expect = "none"; }
                if (expect.StartsWith("pen", StringComparison.Ordinal)) pens++;
                else if (expect == "oor") oors++;
                else if (expect.StartsWith("aux", StringComparison.Ordinal)) auxes++;
                else others++;
                var got = i < ours.Length ? ours[i] : "<missing>";
                if (got != expect && bad++ == 0)
                    first = $"#{i} {Convert.ToHexString(reports[i])}\n      otd '{expect}'\n      nib '{got}'";
            }
            total += n;
            if (bad > 0)
            {
                pairsBad++;
                failures++;
                Console.WriteLine($"  FAIL parser {name} [{len} bytes]: {bad} of {n} differ, first {first}");
            }
        }
    }
    Console.WriteLine($"parsers {combos.Select(c => c.parser).Distinct().Count()} classes, {pairs} (parser, length) pairs, {table.Length} identifiers: " +
                      $"{total} reports ({pens} pen / {oors} out-of-range / {auxes} aux / {others} other) compared, {pairsBad} pairs differ");
}

// ------------------------------------------------------------------------------------------ 2. area mapping
{
    const int n = 40_000;
    var lines = new StringBuilder();
    var cases = new List<(Probe probe, Vector2 raw, float vw)>(n);
    for (int i = 0; i < n; i++)
    {
        // realistic tablets (CTL-472 / CTL-672 sized) and random areas, rotations, displays
        bool small = rng.Next(2) == 0;
        float wmm = small ? 152 : 216, hmm = small ? 95 : 135;
        float maxX = small ? 15200 : 21600, maxY = small ? 9500 : 13500;
        float tw = R(5, wmm), th = R(5, hmm), tx = R(0, wmm), ty = R(0, hmm);
        float rot = rng.Next(4) switch { 0 => 0, 1 => 180, 2 => R(0, 360), _ => 90 * rng.Next(4) };
        float vw = rng.Next(3) == 0 ? 3840 : 1920, vh = 1080;
        float dw = R(100, vw), dh = R(100, vh), dx = R(0, vw), dy = R(0, vh);
        bool clip = rng.Next(4) != 0, limit = rng.Next(4) == 0;
        var raw = new Vector2(MathF.Round(R(-200, maxX + 200)), MathF.Round(R(-200, maxY + 200)));

        var probe = new Probe
        {
            Tablet = Tablet(wmm, hmm, maxX, maxY),
            AreaClipping = clip,
            AreaLimiting = limit,
        };
        probe.Input = new Area(tw, th, new Vector2(tx, ty), rot);
        probe.Output = new Area(dw, dh, new Vector2(dx, dy));
        cases.Add((probe, raw, vw));
        lines.Append(string.Join(' ', new[] { tw, th, tx, ty, rot, dw, dh, dx, dy, wmm, hmm, maxX, maxY, clip ? 1 : 0, limit ? 1 : 0, raw.X, raw.Y }
            .Select(v => v.ToString("R", inv)))).Append('\n');
    }

    var ours = Run("map", "", lines.ToString());
    double worst = 0;
    int unitDiff = 0, drops = 0;
    for (int i = 0; i < n; i++)
    {
        var (probe, raw, vw) = cases[i];
        var res = probe.Run(new Rep { Position = raw });
        if (res == null)
        {
            drops++;
            Check($"map #{i}", ours[i] == "drop", $"otd dropped, nib '{ours[i]}'");
            continue;
        }
        if (ours[i] == "drop")
        {
            // float32 (otd) vs double (nib) can disagree for a point sitting exactly on the area edge
            Check($"map #{i}", IsOnEdge(probe, res.Position), $"nib dropped, otd {res.Position}");
            continue;
        }
        var p = ours[i].Split(' ').Select(s => double.Parse(s, inv)).ToArray();
        var err = Math.Max(Math.Abs(p[0] - res.Position.X), Math.Abs(p[1] - res.Position.Y));
        worst = Math.Max(worst, err);
        // what reaches SendInput: (int)(px * 65535 / width)
        if (Math.Abs((int)(p[0] * 65535 / vw) - (int)(res.Position.X * 65535 / vw)) > 1) unitDiff++;
        Check($"map #{i}", err < 0.05, $"otd {res.Position} nib {p[0]:0.###},{p[1]:0.###} err {err:0.####}px");
    }
    Check("map units", unitDiff == 0, $"{unitDiff} cases differ by more than 1 SendInput unit");
    Console.WriteLine($"mapper  {n} cases ({drops} limited) compared, worst difference {worst:0.#####} px (otd is float32)");
}

// ------------------------------------------------------------------------------------------ 3. profile text round trip
{
    var src = """
        # hand written, messy spacing
        tablet.area   65 36.5625 110.64087 62.720993 540
        display.area  1920 1080 960 540
        area.clip on
        area.limit 1
        area.lock off
        tip.threshold 150
        bind.tip   key z
        bind.pen1  mouse right
        bind.pen2  key LCtrl+z
        bind.aux3  mouse x2
        bind.aux99 key Q
        filter.smooth on 3.5
        filter.antichatter off 0.8 3
        filter.radial on 0.25 40
        what.is.this 1
        """;
    var once = Run("profile", "", src);
    var twice = Run("profile", "", string.Join("\n", once) + "\n");
    Check("profile idempotent", once.SequenceEqual(twice), "second pass differs");
    // what the core writes, it must read back without a single complaint (every key separated from its value)
    Check("profile re-read clean", lastErr.Length == 0, lastErr);
    var lines = once.Select(Squash).ToList();
    foreach (var expect in new[] { "output.method sendinput", "tablet.area 65 36.5625 110.64087 62.720993 180", "bind.pen2 key LCtrl+Z", "tip.threshold 100",
                                   "bind.aux3 mouse x2", "filter.radial on 0.25 40", "area.limit on", "bind.tip key Z",
                                   "filter.devocub.predict off 1.1 1 3 0.3", "filter.resample off 1000 0.5" })
        Check("profile", lines.Contains(expect), $"missing '{expect}'\n{string.Join("\n", once)}");
    Console.WriteLine($"profile round trip: {once.Length} lines, stable, re-read without warnings");
}

// ------------------------------------------------------------------------------------------ 3b. the ui's profile text, read by the core
{
    var ui = new Nib.Profile
    {
        Tablet = new Nib.Area { W = 65, H = 36.5625, X = 110.64087, Y = 62.720993, Rot = 180 },
        Display = new Nib.Area { W = 1920, H = 1080, X = 960, Y = 540 },
        Clip = true, Limit = true, Lock = false, TipThreshold = 7.5, Tip = "key Z", Eraser = "mouse right",
        QuietOn = true, QuietK = 4.5, QuietPower = 2.5, AntichatterOn = true, AntichatterMm = 0.35, AntichatterPower = 3,
        SmoothOn = true, SmoothMs = 3.5, RadialOn = true, RadialMm = 0.25, RadialRecenterMs = 40,
        RfOn = true, RfOuter = 1.5, RfInner = 0.25, RfSmoothing = 0.9, RfKnee = 2, RfLeak = 0.1,
        DcOn = true, DcLatency = 20, DcHz = 2000, DcStrength = 20, DcMultiplier = 1, DcOffsetX = 0.7, DcOffsetY = -0.5,
        DcPredict = true, DcPStrength = 0.3, DcPSharpness = 0.7, DcPOffsetX = 2, DcPOffsetY = 0.3,
        RsOn = false, RsHz = 750, RsPredict = 0.25,
    };
    ui.Pen[0] = "mouse middle";
    ui.Pen[1] = "key LCtrl+Z";
    ui.Aux[0] = "key X";
    ui.Aux[23] = "mouse x2";
    var text = ui.ToText("test");
    var core = Run("profile", "", text);
    Check("ui profile read clean", lastErr.Length == 0, lastErr);
    var back = Nib.Profile.Parse(string.Join("\n", core));
    Check("ui profile round trip", back.ToText("test") == text, $"\nui:\n{text}\nback:\n{back.ToText("test")}");
    var alternate = ui.Clone();
    alternate.UseCursorPos = true;
    var alternateText = alternate.ToText("test");
    var alternateBack = Nib.Profile.Parse(string.Join("\n", Run("profile", "", alternateText)));
    Check("output method", lastErr.Length == 0 && alternateBack.UseCursorPos && alternateBack.Clone().UseCursorPos &&
        alternateBack.ToText("test") == alternateText && !Nib.Profile.Parse(text, alternateBack).UseCursorPos, lastErr);
    var legacyText = string.Join("\n", text.Split('\n').Where(line => !line.StartsWith("output.method")));
    Check("legacy output", !Nib.Profile.Parse(legacyText).UseCursorPos &&
        ProfileJournal.Hash(legacyText, "test") == ProfileJournal.Hash(text, "test") &&
        ProfileJournal.Hash(text, "test") != ProfileJournal.Hash(alternateText, "test"), "profile history or default changed");
    ui.QuietAuto = true;
    var adaptive = ui.ToText("test");
    var autoLines = Run("profile", "", adaptive);
    var restored = Nib.Profile.Parse(string.Join("\n", autoLines));
    Check("quiet auto profile", lastErr.Length == 0 && restored.QuietAuto && restored.ToText("test") == adaptive &&
        restored.Clone().QuietAuto && Nib.Profile.Parse(text, restored).ToText("test") == text &&
        ProfileJournal.Hash(text, "test") != ProfileJournal.Hash(adaptive, "test"), "new and old quiet settings must survive round trips");
    // a profile saved by the first 0.3.0 build had the predict key glued to its value: still read right
    var glued = Run("profile", "", "filter.devocub.predicton 0.5 2 1 0.1\n").Select(Squash).ToList();
    Check("glued predict line", lastErr.Length == 0 && glued.Contains("filter.devocub.predict on 0.5 2 1 0.1"), $"{lastErr} {string.Join(" | ", glued)}");
    var gluedUi = Nib.Profile.Parse("filter.devocub.predicton 0.5 2 1 0.1\n");
    Check("glued predict line (ui)", gluedUi is { DcPredict: true, DcPStrength: 0.5, DcPOffsetY: 0.1 }, gluedUi.ToText("test"));
    Console.WriteLine($"ui text {text.Split('\n').Length - 1} lines -> core: no warnings, read back identical (all filters, 24 keys)");
}

// ------------------------------------------------------------------------------------------ 4. filters behave
{
    var sb = new StringBuilder();
    double t = 0;
    var jitter = new Random(7);
    for (int i = 0; i < 400; i++, t += 7.5) // 133 Hz, pen held still with +-0.02 mm sensor noise
        sb.Append(inv, $"{50 + (jitter.NextDouble() - 0.5) * 0.04} {30 + (jitter.NextDouble() - 0.5) * 0.04} {t}\n");
    for (int i = 0; i < 200; i++, t += 7.5) // then a fast 40 mm stroke
        sb.Append(inv, $"{50 + i * 0.2} 30 {t}\n");
    var o = Run("filters", "", sb.ToString()).Select(l => l.Split(' ').Select(s => double.Parse(s, inv)).ToArray()).ToArray();
    double still = 0;
    for (int i = 101; i < 400; i++) still = Math.Max(still, Math.Abs(o[i][0] - o[i - 1][0]) + Math.Abs(o[i][1] - o[i - 1][1]));
    var lag = (50 + 199 * 0.2) - o[^1][0];
    Check("filters finite", o.All(v => double.IsFinite(v[0]) && double.IsFinite(v[1])), "NaN/inf");
    Check("filters damp noise", still < 0.01, $"cursor still moves {still:0.####} mm per report while the pen rests");
    Check("filters follow strokes", lag < 1.0, $"cursor lags {lag:0.###} mm behind a fast stroke");
    Console.WriteLine($"filters: resting pen moves the cursor at most {still:0.#####} mm/report, stroke lag {lag:0.###} mm");
}

// ------------------------------------------------------------------------------------------ 5. noise model learns the real sigma
// stock wacoms report at 133 Hz, custom ctl-480 firmware at 1 kHz (usb polling 2 ms -> 1 ms), the user's ctl-472 at
// ~700 Hz, other tablets in between (huion / xp-pen / gaomon 200..300 Hz, some 500 Hz): the model learns the report
// period itself. Arrival: "jitter" around the period; "poll" the sensor's own clock behind 1 ms usb polling (700 Hz
// arrives 1 and 2 ms apart, the positions stay evenly timed); "bursts" a late reader that drains the queue at once,
// and lost reports.
foreach (var (label, period, arrival) in new[]
         {
             ("100 Hz", 10.0, "jitter"), ("133 Hz", 7.5, "jitter"), ("200 Hz", 5.0, "jitter"), ("266 Hz", 3.76, "jitter"),
             ("500 Hz", 2.0, "jitter"), ("700 Hz poll", 1000.0 / 700, "poll"), ("1 kHz", 1.0, "jitter"), ("1 kHz bursts", 1.0, "bursts"),
         })
{
    var g = new Random(11);
    double Gauss() => Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());
    double Q(double mm) => Math.Round(mm * 100) / 100; // the tablet reports 0.01 mm steps
    var sb = new StringBuilder();
    double t = 0, clock = 0, readerFree = 0;
    void Emit(double x, double y, int p, int hover, double sigma)
    {
        if (arrival == "jitter") t += period + (g.NextDouble() - 0.5) * 0.6; // usb arrival jitter
        else if (arrival == "poll")
        {
            clock += period;                                                  // the sensor samples on its own clock
            t = Math.Max(Math.Ceiling(clock) + g.NextDouble() * 0.05, t + 0.5); // delivered at the next 1 ms usb poll
        }
        else
        {
            clock += period;                                                         // the tablet samples on its own clock
            if (g.NextDouble() < 0.005) return;                                      // a lost report
            if (g.NextDouble() < 0.02) readerFree = clock + 2 + g.NextDouble() * 2; // the reader is late, a burst follows
            t = Math.Max(Math.Max(clock + 0.1 + g.NextDouble() * 0.2, readerFree), t + 0.005);
        }
        sb.Append(inv, $"{Q(x + Gauss() * sigma)} {Q(y + Gauss() * sigma)} {p} {hover} {t:0.###}\n");
    }
    var per = 7.5 / period; // every phase lasts as long at any report rate
    // a: pen held still, hovering at height 10 (band 3), sigma 0.020 mm
    for (int i = 0; i < 3000 * per; i++) Emit(60, 40, 0, 10, 0.020);
    // b: slow circles while touching (band 0), sigma 0.030 mm, 15.7 mm/s
    for (int i = 0; i < 3000 * per; i++) { var a = i * period / 2000 * 2 * Math.PI; Emit(70 + 5 * Math.Cos(a), 40 + 5 * Math.Sin(a), 300, 0, 0.030); }
    // c: osu-like play at height 30 (band 8), sigma 0.015 mm: holds and 40 mm jumps in 60 ms
    double cx = 30, cy = 30;
    int steps = (int)Math.Round(8 * per);
    for (int k = 0; k < 120; k++)
    {
        for (int i = 0; i < 25 * per; i++) Emit(cx, cy, 0, 30, 0.015);
        double nx = 20 + g.NextDouble() * 100, ny = 20 + g.NextDouble() * 50;
        for (int i = 1; i <= steps; i++) Emit(cx + (nx - cx) * i / steps, cy + (ny - cy) * i / steps, 0, 30, 0.015);
        cx = nx; cy = ny;
    }
    var lines = Run("noise", "", sb.ToString()).Select(l => l.Split(' ')).ToList();
    var bands = lines.Where(a => a[0] != "period").ToDictionary(a => int.Parse(a[0]), a => double.Parse(a[2], inv));
    var learned = lines.Where(a => a[0] == "period").Select(a => double.Parse(a[1], inv)).FirstOrDefault();
    Check($"noise {label} period", Math.Abs(learned - period) / period < 0.03, $"learned {learned:0.###} ms, true {period} ms");
    foreach (var (band, truth) in new[] { (3, 20.0), (0, 30.0), (8, 15.0) })
    {
        var got = bands.GetValueOrDefault(band);
        Check($"noise {label} band {band}", Math.Abs(got - truth) / truth < 0.15, $"learned {got:0.0} um, true {truth} um");
        Console.WriteLine($"noise   {label,-12} band {band,2}: learned {got,5:0.0} um, true {truth:0.0} um ({(got - truth) / truth * 100:+0.0;-0.0}%)");
    }
}

// ------------------------------------------------------------------------------------------ 6. quiet filter: kills noise, no lag on strokes
{
    var g = new Random(5);
    double Gauss() => Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());
    var sb = new StringBuilder();
    var input = new List<(double x, double y)>();
    double t = 0;
    for (int i = 0; i < 1000; i++, t += 7.5) { var p = (50 + Gauss() * 0.02, 30 + Gauss() * 0.02); input.Add(p); sb.Append(inv, $"{p.Item1} {p.Item2} {t}\n"); }
    for (int i = 1; i <= 60; i++, t += 7.5) { var p = (50 + i * 1.5, 30.0); input.Add(p); sb.Append(inv, $"{p.Item1} {p.Item2} {t}\n"); }   // 200 mm/s
    for (int i = 1; i <= 400; i++, t += 7.5) { var p = (140 + i * 0.0375, 30.0); input.Add(p); sb.Append(inv, $"{p.Item1} {p.Item2} {t}\n"); } // 5 mm/s
    var o = Run("quiet", "5 2 0.02", sb.ToString()).Select(l => l.Split(' ').Select(s => double.Parse(s, inv)).ToArray()).ToArray();
    double Rms(Func<int, double> step, int from, int to) => Math.Sqrt(Enumerable.Range(from, to - from).Average(i => step(i) * step(i)));
    var inJitter = Rms(i => Math.Sqrt(Math.Pow(input[i].x - input[i - 1].x, 2) + Math.Pow(input[i].y - input[i - 1].y, 2)), 100, 1000);
    var outJitter = Rms(i => Math.Sqrt(Math.Pow(o[i][0] - o[i - 1][0], 2) + Math.Pow(o[i][1] - o[i - 1][1], 2)), 100, 1000);
    var fastLag = Enumerable.Range(1005, 55).Max(i => Math.Abs(input[i].x - o[i][0]));
    var slowLag = Enumerable.Range(1200, 260).Max(i => Math.Abs(input[i].x - o[i][0]));
    Check("quiet damps", outJitter < inJitter * 0.25, $"jitter {inJitter * 1000:0.0} -> {outJitter * 1000:0.0} um");
    Check("quiet fast", fastLag < 0.001, $"lag {fastLag * 1000:0.000} um at 200 mm/s");
    Check("quiet slow", slowLag < 0.08, $"lag {slowLag * 1000:0.0} um at 5 mm/s");
    Console.WriteLine($"quiet   resting jitter {inJitter * 1000:0.0} -> {outJitter * 1000:0.0} um/report, lag at 200 mm/s {fastLag * 1000:0.000} um, at 5 mm/s {slowLag * 1000:0.0} um");
}

// Speed-dependent quiet on USB grids, including reports bunched at one timestamp.
{
    foreach (int hz in new[] {100, 133, 266, 500, 700, 1000})
    {
        var g = new Random(344);
        double Noise() => 0.02 * Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());
        var sb = new StringBuilder();
        double X(int i) => 30 + Math.Clamp(i - 1500, 0, 250) * 20.0 / hz + Math.Max(0, i - 1750) * 180.0 / hz;
        for (int i = 0; i < 1850; ++i)
        {
            double x = X(i) + (i < 1500 ? Noise() : 0);
            double t = Math.Round((i % 67 == 16 ? i - 1 : i) * 1000.0 / hz);
            sb.Append(inv, $"{x} 0 {t}\n");
        }
        sb.Append(inv, $"{X(1849)+0.01} 0 {1850*1000.0/hz+40}\n");
        double[] OutputX(string mode) => Run("quiet", "5 2 0.02" + mode, sb.ToString())
            .Select(l => double.Parse(l.Split(' ')[0], inv)).ToArray();
        var fixedK = OutputX("");
        var adaptive = OutputX(" auto");
        double Rest(double[] a) => Math.Sqrt(a.Skip(100).Take(1400).Average(x => (x-30)*(x-30)));
        double Lag(double[] a) => Enumerable.Range(1550,200).Average(i => Math.Abs(X(i)-a[i]));
        Check($"auto quiet {hz} hz", adaptive.All(double.IsFinite) && Rest(adaptive) < 0.011 &&
              Rest(adaptive) < Rest(fixedK)*1.15 && Lag(adaptive) <= Lag(fixedK)+0.001 &&
              (hz < 500 || Lag(adaptive) < Lag(fixedK)*0.5) &&
              Enumerable.Range(1760,90).All(i=>Math.Abs(adaptive[i]-X(i)) < 0.00001) &&
              Math.Abs(adaptive[^1]-X(1849)-0.01) < 0.00001,
              $"rest {Rest(adaptive)}, lag {Lag(fixedK)} -> {Lag(adaptive)}, restart {adaptive[^1]}");
    }
    Console.WriteLine("quiet auto   rest, motion, bursts and pauses at 100 / 133 / 266 / 500 / 700 / 1000 Hz");
}

// ------------------------------------------------------------------------------------------ 7. Fitts' law math
{
    var g = new Random(3);
    double Gauss() => Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());
    var trials = new List<Trial>();
    double prevTapX = 0, prevTapY = 0, fromX = 0;
    for (int i = 0; i < 400; i++)
    {
        double toX = i % 2 == 0 ? 300 : 0;
        double tapX = toX + Gauss() * 10, tapY = Gauss() * 10;
        trials.Add(new Trial(fromX, 0, toX, 0, 40, tapX, tapY, prevTapX, prevTapY, 0.5));
        prevTapX = tapX; prevTapY = tapY; fromX = toX;
    }
    var r = Fitts.Evaluate(1.0, trials);
    var withStack = Fitts.Evaluate(1.0, [new Trial(5, 3, 5, 3, 40, 5, 3, 5, 3, 0.01), ..trials]);
    Check("fitts stack timing", r == withStack, "ignored stacked notes must not shift the times of later jumps");
    double expectTp = Math.Log2(300 / 41.33 + 1) / 0.5;
    Check("fitts we", Math.Abs(r.EffectiveWidth - 41.33) / 41.33 < 0.1, $"We {r.EffectiveWidth:0.0} expected ~41.3");
    Check("fitts tp", Math.Abs(r.Throughput - expectTp) / expectTp < 0.06, $"TP {r.Throughput:0.00} expected ~{expectTp:0.00}");
    var (rec, clear) = Fitts.Recommend([
        new RoundResult(0.8, 45, 4.0, 1, 1, 1, 0.05, 0.08), new RoundResult(0.9, 45, 5.0, 1, 1, 1, 0.05, 0.08), new RoundResult(1.0, 45, 5.5, 1, 1, 1, 0.04, 0.08),
        new RoundResult(1.1, 45, 5.2, 1, 1, 1, 0.06, 0.08), new RoundResult(1.2, 45, 4.1, 1, 1, 1, 0.05, 0.08)]);
    Check("fitts recommend", clear && rec > 0.98 && rec < 1.06, $"recommended {rec:0.000} clear={clear}");
    // a "better" size that is only 1 standard error ahead must not be recommended
    var (keep, sig) = Fitts.Recommend([new RoundResult(0.9, 45, 5.25, 1, 1, 1, 0.04, 0.2), new RoundResult(1.0, 45, 5.0, 1, 1, 1, 0.04, 0.2),
                                       new RoundResult(1.1, 45, 4.9, 1, 1, 1, 0.04, 0.2)]);
    Check("fitts noise guard", !sig && keep == 1.0, $"noise-level gap gave {keep:0.000} clear={sig}");
    // the run from the screenshot: current size measured best, +10% within noise -> stay, no curve extrapolation
    var (stay, stayClear) = Fitts.Recommend([new RoundResult(0.9, 20, 4.42, 1, 1, 1, 0, 0.16), new RoundResult(1.0, 20, 4.86, 1, 1, 1, 0, 0.21),
                                             new RoundResult(1.1, 20, 4.81, 1, 1, 1, 0, 0.19)]);
    Check("fitts stay at peak", stayClear && stay == 1.0, $"current best but recommended {stay:0.000}");
    // a clearly better bigger size must still win
    var (go, goClear) = Fitts.Recommend([new RoundResult(0.9, 45, 4.4, 1, 1, 1, 0, 0.1), new RoundResult(1.0, 45, 4.6, 1, 1, 1, 0, 0.1),
                                         new RoundResult(1.1, 45, 5.3, 1, 1, 1, 0, 0.1)]);
    Check("fitts clear win", goClear && go > 1.0, $"clear +10% winner gave {go:0.000} clear={goClear}");
    // per-round standard error should be in the right ballpark for 400 simulated jumps (relative SE ~ sd/mean/sqrt(n))
    Check("fitts se", r.ThroughputSe > 0 && r.ThroughputSe < r.Throughput * 0.05, $"SE {r.ThroughputSe:0.000} of {r.Throughput:0.00}");
    Console.WriteLine($"fitts   We {r.EffectiveWidth:0.0} (true 41.3), TP {r.Throughput:0.00} bit/s (true {expectTp:0.00}), SE {r.ThroughputSe:0.000}, peak of a test curve at {rec:0.000}x, noise guard ok={!sig}");
}

// ------------------------------------------------------------------------------------------ 8. Radial Follow vs AbstractQbit's RadialFollowCore
{
    var sets = new (double outer, double inner, double smooth, double knee, double leak)[]
    {
        (1, 0, 0.95, 1, 0),        // plugin defaults
        (2, 0.5, 0.8, 2, 0.1),
        (0.5, 0, 0.5, 0, 0),       // hard knee
        (3, 0, 0.99, 0.3, 0.5),
        (0.2, 0.1, 1, 10, 1),
        (1, 1.5, 0.95, 1, 0),      // inner radius above the outer one
        (0, 0, 0.00001, 150, 2),   // everything clamped
    };
    double worst = 0;
    int steps = 0, lifts = 0;
    foreach (var s in sets)
    {
        var path = PenPath(new Random(rng.Next()), 2500, lifts: true);
        var ours = Run("radialfollow", string.Join(' ', new[] { s.outer, s.inner, s.smooth, s.knee, s.leak }.Select(v => v.ToString("R", inv))),
                       string.Concat(path.Select(p => string.Create(inv, $"{p.x:R} {p.y:R} {p.t:R}\n"))));
        var core = new RadialFollow.RadialFollowCore
        {
            OuterRadius = s.outer, InnerRadius = s.inner, SmoothingCoefficient = s.smooth, SoftKneeScale = s.knee, SmoothingLeakCoefficient = s.leak,
        };
        Thread.Sleep(60); // first call comes more than 50 ms after the core was made -> snap, like nib's first report
        for (int i = 0; i < path.Count; i++)
        {
            if (i > 0 && path[i].t - path[i - 1].t >= 50)
            {
                Thread.Sleep(60);
                lifts++;
            }
            var o = core.Filter(new Vector2(path[i].x, path[i].y));
            var p = ours[i].Split(' ').Select(v => double.Parse(v, inv)).ToArray();
            var err = Math.Max(Math.Abs(p[0] - o.X), Math.Abs(p[1] - o.Y));
            worst = Math.Max(worst, err);
            steps++;
            Check($"radial follow {s} #{i}", err < 1e-3, $"plugin {o.X:0.######},{o.Y:0.######} nib {p[0]:0.######},{p[1]:0.######}");
        }
    }
    Console.WriteLine($"radial  {sets.Length} settings x {steps / sets.Length} reports ({lifts} pen lifts) vs RadialFollowCore: worst difference {worst * 1000:0.####} um");
}

// ------------------------------------------------------------------------------------------ 9. Devocub antichatter vs the plugin
{
    var sets = new (float lat, float hz, float str, float mult, float ox, float oy, bool pred, float ps, float psh, float pox, float poy)[]
    {
        (2, 1000, 3, 1, 0, 1, false, 1.1f, 1, 3, 0.3f),          // plugin defaults
        (15, 1000, 3, 1, 0, 1, false, 1.1f, 1, 3, 0.3f),         // 15 ms smoothing
        (2, 1000, 3, 1, 0, 1, true, 1.1f, 1, 3, 0.3f),           // + prediction defaults
        (30, 1000, 20, 1, 0.7f, 0.6f, false, 1.1f, 1, 3, 0.3f),  // "straight"
        (10, 2000, 3, 100, 1.5f, 1, false, 1.1f, 1, 3, 0.3f),    // "smooth", 2000 Hz
        (40, 1000, 3, 10, 1, 1, true, 4, 0.75f, 2.5f, 1),        // "fun"
        (20, 500, 3, 1, 0, 0, true, 0.3f, 0.7f, 2, 0.3f),        // offset y 0, 500 Hz
    };
    var calcField = typeof(TabletDriverFilters.Devocub.Antichatter).GetField("calcTarget", BindingFlags.NonPublic | BindingFlags.Instance)!;
    double worst = 0;
    int ticks = 0;
    foreach (var s in sets)
    {
        var path = PenPath(new Random(rng.Next()), 1500, lifts: false);
        var script = new StringBuilder();
        var plan = new List<Vector2?>(); // a report, or null for an output tick
        void AddReport(float x, float y)
        {
            plan.Add(new Vector2(x, y));
            script.Append(inv, $"r {x:R} {y:R}\n");
        }
        void AddTick()
        {
            plan.Add(null);
            script.Append("t\n");
        }
        AddReport(0, 0); // both start at the origin
        AddTick();
        for (int i = 0; i < path.Count; i++)
        {
            AddReport(path[i].x, path[i].y);
            var gap = i + 1 < path.Count ? path[i + 1].t - path[i].t : 7.5;
            for (int k = (int)Math.Round(gap * s.hz / 1000); k > 0; k--) AddTick();
        }
        var ours = Run("devocub", string.Join(' ', new object[] { s.lat, s.hz, s.str, s.mult, s.ox, s.oy, s.pred ? 1 : 0, s.ps, s.psh, s.pox, s.poy }
                       .Select(v => Convert.ToString(v, inv))), script.ToString());
        var ac = new TabletDriverFilters.Devocub.Antichatter
        {
            Frequency = s.hz, Latency = s.lat, AntichatterStrength = s.str, AntichatterMultiplier = s.mult, AntichatterOffsetX = s.ox,
            AntichatterOffsetY = s.oy, PredictionEnabled = s.pred, PredictionStrength = s.ps, PredictionSharpness = s.psh,
            PredictionOffsetX = s.pox, PredictionOffsetY = s.poy, TabletReference = Tablet(1, 1, 1, 1),
        };
        int at = 0;
        foreach (var step in plan)
        {
            if (step is Vector2 v)
            {
                ac.Consume(new PenRep { Position = v });
                continue;
            }
            // what the plugin's UpdateState does on each timer tick (its timer is not started here)
            var o = ac.Filter((Vector2)calcField.GetValue(ac)!);
            var p = ours[at++].Split(' ').Select(x => double.Parse(x, inv)).ToArray();
            var err = Math.Max(Math.Abs(p[0] - o.X), Math.Abs(p[1] - o.Y));
            worst = Math.Max(worst, err);
            ticks++;
            Check($"devocub {s} tick {at}", err < 1e-3, $"plugin {o.X:0.######},{o.Y:0.######} nib {p[0]:0.######},{p[1]:0.######}");
        }
    }
    Console.WriteLine($"devocub {sets.Length} settings, {ticks} output ticks vs the plugin's Antichatter: worst difference {worst * 1000:0.####} um");
}

// ------------------------------------------------------------------------------------------ 10. snap test math
{
    // a hand that overshoots 12 % sideways, 6 % up/down and is turned 4 degrees clockwise, 4 % scatter, 2 slips, 3 edge hits
    var g = new Random(12);
    double Gauss() => Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());
    List<SnapTrial> Hand(double gx, double gy, double rotDeg, double scatter)
    {
        double th = rotDeg * Math.PI / 180, c = Math.Cos(th), s = Math.Sin(th);
        var list = new List<SnapTrial>();
        for (int rep = 0; rep < 2; rep++)
            for (int a = 0; a < 8; a++)
                foreach (var d in new[] { 130.0, 200, 270 })
                {
                    double ang = a * 45 * Math.PI / 180, tx = Math.Cos(ang) * d * 2.25, ty = Math.Sin(ang) * d * 2.25;
                    double hx = tx * gx, hy = ty * gy, len = Math.Sqrt(hx * hx + hy * hy);
                    list.Add(new SnapTrial(a * 45, d, tx, ty, c * hx - s * hy + Gauss() * len * scatter, s * hx + c * hy + Gauss() * len * scatter));
                }
        return list;
    }
    var trials = Hand(1.12, 1.06, 4, 0.04);
    trials[5] = trials[5] with { Ax = trials[5].Ax * 0.1, Ay = trials[5].Ay * 0.1 };  // tapped before moving
    trials[17] = trials[17] with { Ax = -trials[17].Ax, Ay = -trials[17].Ay };        // slipped the wrong way
    for (int i = 30; i < 33; i++) trials[i] = trials[i] with { AtEdge = true };
    var r = Snap.Analyze(trials);
    Check("snap x", Math.Abs(r.GainX - 1.12) < 0.03, $"x gain {r.GainX:0.000}, true 1.12");
    Check("snap y", Math.Abs(r.GainY - 1.06) < 0.03, $"y gain {r.GainY:0.000}, true 1.06");
    Check("snap rotation", Math.Abs(r.RotationDeg - 4) < 1, $"rotation {r.RotationDeg:0.00}, true 4");
    Check("snap gain", r.Gain > 1.05 && r.Gain < 1.13, $"gain {r.Gain:0.000}");
    Check("snap dropped", r.Dropped == 5, $"dropped {r.Dropped}, expected the 5 bad ones");
    var area = Snap.Natural(new Nib.Area { W = 100, H = 56.25, X = 76, Y = 47.5 }, r, new Nib.TabletInfo("056a", "037a", 152, 95, 15200, 9500, 2047, 2, 0, true, "test"), perAxis: true, rotate: true);
    Check("snap natural", Math.Abs(area.W - 100 * r.GainX) < 0.01 && Math.Abs(area.Rot - r.RotationDeg) < 0.01, $"{area.W:0.00} x {area.H:0.00} rot {area.Rot:0.0}");
    // the suggested rotation, put into the same mapping the core uses (screen = R(-rot) * hand), straightens the hand
    double th4 = 4 * Math.PI / 180, rot = -area.Rot * Math.PI / 180;
    double hxv = Math.Cos(th4), hyv = Math.Sin(th4);  // the hand's move when the jump is straight to the right
    double sx = hxv * Math.Cos(rot) - hyv * Math.Sin(rot), sy = hxv * Math.Sin(rot) + hyv * Math.Cos(rot);
    Check("snap rotation sign", Math.Abs(Math.Atan2(sy, sx)) < 1 * Math.PI / 180, $"still {Math.Atan2(sy, sx) * 180 / Math.PI:0.00} deg off");
    // a hand that matches its area: nothing to change
    var exact = Snap.Analyze(Hand(1, 1, 0, 0.04));
    Check("snap exact", Math.Abs(exact.Gain - 1) < 2 * Math.Max(exact.GainSe, 0.01) && Math.Abs(exact.RotationDeg) < 1.5, $"gain {exact.Gain:0.000} rot {exact.RotationDeg:0.00}");
    // at the tablet's edge (152 x 95 mm): the whole tablet has no room to grow, so no size is offered and the verdict
    // says why; a per-axis size is cut side by side (scaled back as a whole it shrank y, which should grow too); a
    // size short of the edge grows as far as the tablet goes; a smaller size always fits
    var ctl = new Nib.TabletInfo("056a", "037a", 152, 95, 15200, 9500, 2047, 2, 0, true, "test");
    Nib.SnapResult Gains(double g, double gx, double gy, double rotDeg = 0) => new(g, 0.005, gx, gy, rotDeg, 0.3, new double[8], 4, 100, 0);
    var whole = new Nib.Area { W = 152, H = 95, X = 76, Y = 47.5, Rot = 180 };
    var scales = Fitts.SweepScales([0.8, 0.9, 1, 1.1, 1.2], whole, ctl);
    var partScales = Fitts.SweepScales([0.8, 0.9, 1, 1.1, 1.2], new Nib.Area { W = 150, H = 80 }, ctl);
    Check("lab sweep sizes", scales.SequenceEqual([0.8, 0.9, 1.0]) && partScales.SequenceEqual([0.8, 0.9, 1.0, 152.0 / 150]),
        $"full tablet {string.Join(",", scales)}, near edge {string.Join(",", partScales)}");
    var single = new RoundResult(1, 20, 5, 1, 1, 1, 0);
    Check("lab sweep baseline", !Fitts.CanCompare([single]) && !Fitts.CanCompare([single, single]) &&
        Fitts.Recommend([single with { Scale = 0.9 }, single with { Scale = 0.8 }]) == (1.0, false),
        "need the original area and another usable round");
    var onWhole = Snap.Advise(Gains(1.09, 1.12, 1.06, 4), whole, ctl);
    Check("snap edge whole", onWhole.Off && onWhole.Size == null && onWhole.PerAxis == null
                             && onWhole.Verdict == "your snaps go 9% too far, but the area is already the whole tablet."
                             && onWhole.Turned is { W: 152.0, H: 95.0, Rot: 184.0 }, onWhole.Verdict);
    var wholeAxes = Snap.Natural(whole, Gains(1.09, 1.12, 1.06), ctl, perAxis: true, rotate: false);
    Check("snap edge axes", wholeAxes.W == 152 && wholeAxes.H == 95, $"per axis {wholeAxes.W:0.0} x {wholeAxes.H:0.0}");
    var wide = new Nib.Area { W = 152, H = 85.5, X = 76, Y = 47.5 };
    var onWide = Snap.Advise(Gains(1.09, 1.12, 1.06), wide, ctl);
    var wideAxes = onWide.PerAxis ?? new Nib.Area();
    Check("snap edge one side", onWide.Size == null && onWide.Verdict.EndsWith("already as wide as the tablet.")
                                && wideAxes.W == 152 && Math.Abs(wideAxes.H - 85.5 * 1.06) < 1e-9, $"{onWide.Verdict} per axis {wideAxes.W:0.0} x {wideAxes.H:0.00}");
    var part = new Nib.Area { W = 140, H = 87.5, X = 70, Y = 45 };
    var onPart = Snap.Advise(Gains(1.15, 1.15, 1.15), part, ctl);
    var partSize = onPart.Size ?? new Nib.Area();
    Check("snap edge part", Math.Abs(partSize.W - 152) < 1e-9 && Math.Abs(partSize.H - 95) < 1e-9 && Math.Abs(partSize.X - 76) < 1e-9 && Math.Abs(partSize.Y - 47.5) < 1e-9
                            && onPart.Verdict == "fits your hand as far as the tablet goes: 152.0 x 95.0 mm (+8.6% of +15.0%, now 140.0 x 87.5).", onPart.Verdict);
    var onShrink = Snap.Advise(Gains(0.9, 0.9, 0.9), whole, ctl);
    Check("snap edge shrink", onShrink.Size is { } shrunk && Math.Abs(shrunk.W - 136.8) < 1e-9 && Math.Abs(shrunk.H - 85.5) < 1e-9 && shrunk.X == 76
                              && onShrink.Verdict == "fits your hand: 136.8 x 85.5 mm (-10%, now 152.0 x 95.0).", onShrink.Verdict);
    var onFit = Snap.Advise(Gains(1.01, 1.01, 1.01), whole, ctl);
    Check("snap edge fits", !onFit.Off && onFit.Size == null && onFit.Turned == null && onFit.Verdict == "your area fits your snaps: no change needed.", onFit.Verdict);
    Console.WriteLine($"edge    whole tablet, snaps +9%: no size offered, per axis {wholeAxes.W:0.0} x {wholeAxes.H:0.0}; 152 x 85.5 per axis -> " +
                      $"{wideAxes.W:0.0} x {wideAxes.H:0.00}; 140 x 87.5 at +15% -> {partSize.W:0.0} x {partSize.H:0.0} ({partSize.W / 140 - 1:+0.0%})");
    Console.WriteLine($"snap    simulated x 1.12 y 1.06 rot 4.0 -> x {r.GainX:0.000} y {r.GainY:0.000} rot {r.RotationDeg:0.00} (se {r.RotationSe:0.00}), " +
                      $"gain {r.Gain:0.000} ±{r.GainSe:0.000}, {r.Dropped} bad snaps dropped; a matching hand -> {exact.Gain:0.000}");
}

// ------------------------------------------------------------------------------------------ 11. aim without clicking
{
    // the hand of the lab's self test (x 1.12, y 1.06, 4 degrees, 4 % scatter, +-8 ms timing) seen through a tablet:
    // the cursor jumps to a new position every report (7.5 ms stock, 1 ms on the user's ctl-480 firmware), read every
    // millisecond like the play window does
    List<TrackPoint> ThroughTablet(Func<double, (double X, double Y)> hand, double end, double period = 7.5)
    {
        var list = new List<TrackPoint>();
        double lx = double.NaN, ly = double.NaN, lt = double.MinValue;
        for (double t = 0; t <= end; t += 1)
        {
            var (x, y) = hand(Math.Floor(t / period) * period);
            if (x == lx && y == ly && t - lt < 20) continue;
            list.Add(new TrackPoint(t, x, y));
            (lx, ly, lt) = (x, y, t);
        }
        return list;
    }
    var set = Aim.Build("t", [Aim.NibJumps(144, 3)], 4, 9, 8, 1, false);
    var track = ThroughTablet(Aim.SimulatedHand(set, new Random(8), 1.12, 1.06, 4), set.End);
    var land = Aim.Landings(set.Notes, track, null, set.Radius, set.Window);
    var r = Snap.Analyze(Aim.SnapTrials(set.Notes, land));
    Check("aim jumps", set.Jumps >= 140, $"{set.Jumps} jumps planned, 144 asked");
    Check("aim landings", land.Count(l => l.Ok) >= set.Notes.Count * 0.9, $"{land.Count(l => l.Ok)} of {set.Notes.Count} clear");
    Check("aim x", Math.Abs(r.GainX - 1.12) < 0.03, $"x gain {r.GainX:0.000}, true 1.12");
    Check("aim y", Math.Abs(r.GainY - 1.06) < 0.03, $"y gain {r.GainY:0.000}, true 1.06");
    Check("aim rotation", Math.Abs(r.RotationDeg - 4) < 1, $"rotation {r.RotationDeg:0.00}, true 4");

    // the same hand through a 1 kHz tablet (ctl-480 custom firmware): landings are found on time, not on reports
    var land1k = Aim.Landings(set.Notes, ThroughTablet(Aim.SimulatedHand(set, new Random(8), 1.12, 1.06, 4), set.End, 1.0), null, set.Radius, set.Window);
    var r1k = Snap.Analyze(Aim.SnapTrials(set.Notes, land1k));
    Check("aim 1 kHz", land1k.Count(l => l.Ok) >= set.Notes.Count * 0.9 && Math.Abs(r1k.GainX - 1.12) < 0.03 && Math.Abs(r1k.GainY - 1.06) < 0.03 &&
                       Math.Abs(r1k.RotationDeg - 4) < 1, $"{land1k.Count(l => l.Ok)} of {set.Notes.Count} clear, x {r1k.GainX:0.000} y {r1k.GainY:0.000} rot {r1k.RotationDeg:0.00}");

    // taps near the hit times: the landing is where the cursor was at the tap
    var g = new Random(4);
    var presses = set.Notes.Select(n => n.T + (g.NextDouble() - 0.5) * 30).OrderBy(t => t).ToList();
    var landP = Aim.Landings(set.Notes, track, presses, set.Radius, set.Window);
    var rp = Snap.Analyze(Aim.SnapTrials(set.Notes, landP));
    Check("aim taps", landP.Count(l => l.Pressed) >= set.Notes.Count * 0.95 && Math.Abs(rp.GainX - 1.12) < 0.04 && Math.Abs(rp.GainY - 1.06) < 0.04,
          $"{landP.Count(l => l.Pressed)} pressed, x {rp.GainX:0.000} y {rp.GainY:0.000}");

    // a hand that matches the area, and the same through the area sweep's rounds
    var exactSet = Aim.Build("t", [Aim.NibJumps(96, 5), Aim.NibJumps(96, 6)], 4, 9, 8, 0.75, true);
    var exactTrack = ThroughTablet(Aim.SimulatedHand(exactSet, new Random(9), 1, 1, 0), exactSet.End);
    var exactLand = Aim.Landings(exactSet.Notes, exactTrack, null, exactSet.Radius, exactSet.Window);
    var e = Snap.Analyze(Aim.SnapTrials(exactSet.Notes, exactLand));
    Check("aim exact", Math.Abs(e.Gain - 1) < 0.02 && Math.Abs(e.RotationDeg) < 1, $"gain {e.Gain:0.000} rot {e.RotationDeg:0.00}");
    var rounds = new[] { 0, 1 }.Select(k => Fitts.Evaluate(1, Aim.FittsTrials(exactSet.Notes, exactLand, exactSet.Radius, k))).ToList();
    Check("aim rounds", rounds.All(x => x.Trials >= 70 && x.Throughput > 0), string.Join(", ", rounds.Select(x => $"{x.Trials} trials {x.Throughput:0.00} bit/s")));
    Check("aim warm-up", exactSet.Notes.Count(n => !n.Counted) > 0 && exactSet.RoundStart.Length == 2 && exactSet.RoundStart[1] > exactSet.RoundStart[0], "warm-up runs / rounds");
    Console.WriteLine($"aim     {set.Jumps} jumps through a 133 Hz tablet, no clicks -> x {r.GainX:0.000} y {r.GainY:0.000} rot {r.RotationDeg:0.00}; " +
                      $"through 1 kHz x {r1k.GainX:0.000} y {r1k.GainY:0.000} rot {r1k.RotationDeg:0.00}; with taps x {rp.GainX:0.000} y {rp.GainY:0.000}; " +
                      $"matching hand {e.Gain:0.000}");
}

// ------------------------------------------------------------------------------------------ 12. lzma (osu! replays) vs python's lzma
{
    var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
    foreach (var name in new[] { "frames", "random", "repeat" })
    {
        var packed = File.ReadAllBytes(Path.Combine(dataDir, name + ".lzma"));
        var plain = File.ReadAllBytes(Path.Combine(dataDir, name + ".bin"));
        var a = Lzma.Decode(packed);  // size unknown, ends with the end marker
        var known = (byte[])packed.Clone();
        BitConverter.GetBytes((ulong)plain.Length).CopyTo(known, 5);  // size in the header: stops there
        var b = Lzma.Decode(known);
        void Reject(string reason, byte[] bytes, int cap)
        {
            try { Lzma.Decode(bytes, cap); Check($"lzma {name} {reason}", false, "accepted"); }
            catch (InvalidDataException) { Check($"lzma {name} {reason}", true, ""); }
        }
        Reject("truncated", packed[..^6], plain.Length);
        Reject("limit", packed, plain.Length - 1);
        Reject("header limit", known, plain.Length - 1);
        BitConverter.GetBytes((ulong)plain.Length + 1).CopyTo(known, 5);
        Reject("early end", known, plain.Length + 1);
        Check($"lzma {name}", a.AsSpan().SequenceEqual(plain) && b.AsSpan().SequenceEqual(plain), $"{a.Length} / {b.Length} bytes, want {plain.Length}");
    }
    Console.WriteLine("lzma    3 streams decoded byte for byte (end marker and known size)");
}

// ------------------------------------------------------------------------------------------ 13. beatmaps
{
    var osu = string.Join("\n",
        "osu file format v14", "", "[General]", "Mode: 0", "", "[Metadata]", "Title:T", "Artist:A", "Version:V", "",
        "[Difficulty]", "CircleSize:4", "OverallDifficulty:9", "ApproachRate:9.5", "",
        "[HitObjects]",
        "100,100,1000,5,0", "300,100,1150,1,0", "100,300,1300,1,0", "400,300,1450,1,0",  // 3 jumps
        "410,300,1520,1,0",                                                               // a stream note: ends the run
        "100,100,2000,2,0,B|200:200,1,100", "400,100,2150,1,0",                          // slider, then a circle
        "100,300,2300,1,0", "400,300,2450,1,0", "100,100,2600,1,0", "300,300,3200,1,0"); // 2 jumps, then a pause
    var b = Beatmap.Parse(osu);
    var runs = b.JumpRuns(minJumps: 2);
    Check("map parse", b.Objects.Count == 11 && b.Name == "A - T [V]" && b.CS == 4 && b.AR == 9.5, $"{b.Objects.Count} objects, {b.Name}");
    Check("map runs", runs.Count == 2 && runs[0].Count == 4 && runs[1].Count == 4, string.Join(" ", runs.Select(x => x.Count)));
    var notes = Replays.Notes(b, hardRock: true, rate: 1);
    Check("map hard rock", notes[0].Y == 384 - 100 && notes.Select(n => n.Run).Distinct().Count() == 4, $"{notes[0].Y}, runs {string.Join(",", notes.Select(n => n.Run))}");
    var (l, t, s) = Osu.Playfield(1920, 1080);
    Check("playfield", Math.Abs(s - 2.25) < 1e-9 && Math.Abs(l - 384) < 1e-9 && Math.Abs(t - 126) < 1e-9, $"{l} {t} {s}");
    Check("preempt", Math.Abs(Osu.Preempt(9.7) - 495) < 1e-9 && Math.Abs(Osu.Preempt(5) - 1200) < 1e-9 && Math.Abs(Osu.Preempt(0) - 1800) < 1e-9, "ar");
    Console.WriteLine($"maps    .osu parsing, jump runs, hard rock, playfield 1920x1080 -> {s} px per osu px at {l},{t}");
}

// ------------------------------------------------------------------------------------------ 14. this pc's osu! replays (when there are any)
if (ReviewTests.UseLibrary && Replays.Folder is { } replayDir && Directory.Exists(replayDir))
{
    var sw = Stopwatch.StartNew();
    var index = OsuLocal.MapIndex();
    var files = new DirectoryInfo(replayDir).EnumerateFiles("*.osr").OrderByDescending(f => f.LastWriteTimeUtc).Take(5).ToList();
    int frames = 0, good = 0;
    foreach (var f in files)
    {
        var rp = Replay.Read(f.FullName);
        var (track, presses) = rp.Frames();
        frames += track.Count;
        bool sorted = track.Zip(track.Skip(1), (a, b) => b.T >= a.T).All(x => x);
        bool inField = track.Count(p => p.X >= -100 && p.X <= 612 && p.Y >= -100 && p.Y <= 484) > track.Count * 0.9;
        if (track.Count > 100 && presses.Count > 10 && sorted && inField && rp.MapMd5.Length == 32) good++;
    }
    Check("replays", files.Count == 0 || good == files.Count, $"{good} of {files.Count} replays decoded cleanly");
    Check("osu!.db", index.Count > 0 && index.Values.Take(50).Count(File.Exists) >= 45, $"{index.Count} maps indexed");
    Console.WriteLine($"replays {files.Count} newest decoded ({frames} frames), osu!.db: {index.Count} maps, {sw.ElapsedMilliseconds} ms");
}
else
    Console.WriteLine("optional local replay scan skipped");

// ------------------------------------------------------------------------------------------ 15. the stats page (StatsTests.cs)
StatsTests.Run(Check);
ReviewTests.Verify();

// ------------------------------------------------------------------------------------------ 16. the osu! api (ApiTests.cs)
ApiTests.Run(Check);

// ------------------------------------------------------------------------------------------ 17. a whole map as osu! plays it (PlayTests.cs)
PlayTests.Run(Check);

// ------------------------------------------------------------------------------------------ 18. the core's pipe (IpcTests.cs)
IpcTests.Run(nibtest, Check);
{
    var basis = new Nib.Profile
    {
        Tablet = new Nib.Area { W = 152, H = 95, X = 76, Y = 47.5, Rot = 180 },
        Display = new Nib.Area { W = 2560, H = 1440, X = 1280, Y = 720 },
        RsOn = true, RsImmediate = true, RsHz = 2000, RsPredict = 0.35, QuietOn = true, QuietAuto = true, Tip = "key Z"
    };
    var original = basis.ToText("test");
    var read = Nib.Profile.Parse(string.Join("\n", Run("profile", "", original)));
    Check("immediate profile", lastErr.Length == 0 && read.RsImmediate && read.ToText("test") == original, lastErr);
    Check("old profile", !Nib.Profile.Parse("filter.resample on 1000 0.5", read).RsImmediate, "legacy timer was changed");
    var mapped = Tuning.Map(basis, 102.3, 36.8);
    Check("area mapping", mapped is { } pt && Math.Round(pt.X) == 837 && Math.Round(pt.Y) == 882, mapped.ToString() ?? "");
    read.Limit = true;
    Check("reject outside", Tuning.Map(read, -1, 0) == null, "outside accepted");
    var candidates = Tuning.Choices(basis);
    var preset = candidates[0].Settings.Clone();
    preset.Tip = "none";
    preset.Tablet.W = 90;
    var mixed = Tuning.WithSetup(basis, preset);
    Check("preserve bindings", mixed.Tip == "key Z" && mixed.Tablet.W == 90 && !mixed.RsOn && basis.ToText("test") == original, "mutated basis");
    Check("auto options", candidates.Length == 6 && candidates.Select(x => x.Settings.ToText("test")).Distinct().Count() == 6,
        "duplicate candidates");
    var set = Tuning.Matched(candidates.Length, 9, 8, 1, 55);
    var notes = set.Notes;
    var pattern = notes.GroupBy(n => n.Round).Select(g => g.Select(n => (n.X, n.Y, n.Counted, Math.Round(n.T - g.First().T, 4))).ToArray()).ToArray();
    Check("matched jumps", pattern.All(p => p.SequenceEqual(pattern[0])) && set.Jumps == candidates.Length * 48, "different targets");
    var land = notes.Select(n => new Landing(n.X, n.Y, true, true, false)).ToArray();
    var marks = notes.Select(n => 300).ToArray();
    Check("tie", Tuning.Evaluate(candidates, set, land, marks).Choice == null, "recommendation on a tie");
    for (int i = 0; i < marks.Length; ++i)
        if (notes[i].Round != 3 && notes[i].Counted) marks[i] = -1;
    var result = Tuning.Evaluate(candidates, set, land, marks);
    Check("paired comparison", result.Choice?.Setup == candidates[3] && result.Scores.All(x => x.Jumps.Count == 48), result.Reason);
    var heat = Tuning.Heat(set, land);
    Check("landing heat", heat.Count.Sum() == set.Jumps && heat.Off.Sum() == 0, "wrong counts");
    Array.Clear(land);
    Check("incomplete comparison", Tuning.Evaluate(candidates, set, land, marks).Choice == null && Tuning.Heat(set, land).Count.Sum() == 0, "empty results");
    Console.WriteLine("4b      mapping, immediate/legacy profiles, 6 x 48 matched jumps, heat, clear win, tie and missing data");
}

{
    var filters = new Nib.Profile();
    Check("raw hints", !filters.FilterHints().Any(), "unexpected warning");
    filters.QuietOn = filters.AntichatterOn = filters.RadialOn = filters.RfOn = true;
    Check("stacked filters", filters.FilterHints().Count() == 2, "damping and trail");
    filters.RadialMm = filters.AntichatterMm = 0;
    Check("inactive radii", !filters.FilterHints().Any(), "zero radius");
    filters.SmoothOn = filters.RsOn = true;
    Check("legacy delay", filters.FilterHints().Single().Contains("immediate"), "missing advice");
    filters.RsImmediate = true;
    Check("immediate delay", !filters.FilterHints().Any(), "unexpected delay warning");
    filters.DcOn = true;
    Check("output conflict", filters.FilterHints().Count() == 3 && filters.FilterHints().First().Contains("overrides"),
          "devocub takes precedence");
}
ReportTests.Run(Check);
Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILURE(S)");
return failures == 0 ? 0 : 1;

float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);

// the same text nibtest prints for nib's own parse result
static string Describe(IDeviceReport? r)
{
    if (r is OutOfRangeReport) return "oor";
    var inv = CultureInfo.InvariantCulture;
    var s = new StringBuilder();
    if (r is ITabletReport t)
    {
        var pb = t.PenButtons ?? [];
        uint bits = 0;
        for (int i = 0; i < pb.Length; i++) if (pb[i]) bits |= 1u << i;
        s.Append(inv, $"pen {(long)t.Position.X} {(long)t.Position.Y} {t.Pressure} b{pb.Length}:{bits}");
        if (r is IEraserReport e) s.Append(e.Eraser ? " e1" : " e0");
        if (r is IProximityReport p) s.Append(inv, $" n{(p.NearProximity ? 1 : 0)} h{p.HoverDistance}");
    }
    if (r is IAuxReport a)
    {
        var ab = a.AuxButtons ?? [];
        uint bits = 0;
        for (int i = 0; i < ab.Length && i < 32; i++) if (ab[i]) bits |= 1u << i;
        s.Append(s.Length > 0 ? " " : "").Append(inv, $"aux {ab.Length}:{bits:x}");
    }
    return s.Length == 0 ? "none" : s.ToString();
}

// which values of byte <prefix.Length> change what the parser returns (by report type), recursively for 3 bytes
static Node Discover(Type type, int len, byte[] prefix, Random r)
{
    var parser = (IReportParser<IDeviceReport>)Activator.CreateInstance(type)!;
    int depth = prefix.Length, tries = depth == 2 ? 16 : 32;
    var sig = new string[256];
    var buf = new byte[len];
    var counts = new Dictionary<string, int>();
    for (int v = 0; v < 256; v++)
    {
        counts.Clear();
        for (int k = 0; k < tries; k++)
        {
            r.NextBytes(buf);
            prefix.CopyTo(buf, 0);
            buf[depth] = (byte)v;
            string kind;
            try { kind = parser.Parse((byte[])buf.Clone())?.GetType().Name ?? "null"; }
            catch (Exception) { kind = "throw"; }
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
        }
        // every type seen, even once: a report kind that needs one more byte to line up (1 in 16) must not hide
        sig[v] = string.Join(",", counts.Keys.Order(StringComparer.Ordinal));
    }
    var node = new Node();
    foreach (var grp in Enumerable.Range(0, 256).GroupBy(v => sig[v]))
        node.Groups.Add(new Group(grp.Select(v => (byte)v).ToArray(), grp.Key is "" or "DeviceReport" or "throw" or "null" or "DeviceReport,throw",
                                  grp.Key.Split(',').Length));
    if (depth < 2 && depth + 1 < len)
        foreach (var grp in node.Groups.OrderBy(g => g.Boring).ThenByDescending(g => g.Kinds).Take(depth == 0 ? 12 : 8))
            grp.Child = Discover(type, len, [.. prefix, grp.Values[r.Next(grp.Values.Length)]], r);
    return node;
}

static byte[] Gen(Node root, int len, Random r)
{
    var b = new byte[len];
    r.NextBytes(b);
    Node? node = root;
    for (int pos = 0; node != null && pos < len; pos++)
    {
        var pool = node.Groups.Where(g => !g.Boring).ToList();
        var grp = pool.Count == 0 || r.Next(100) < 10 ? node.Groups[r.Next(node.Groups.Count)] : pool[r.Next(pool.Count)];
        b[pos] = grp.Values[r.Next(grp.Values.Length)];
        node = grp.Child;
    }
    // zero / saturated fields now and then: no pressure, full pressure, all buttons
    if (len > 3 && r.Next(4) == 0)
        for (int k = r.Next(1, 4); k > 0; k--) b[r.Next(3, len)] = r.Next(2) == 0 ? (byte)0 : (byte)0xFF;
    return b;
}

// osu-like pen movement in mm at ~133 Hz: rests with sensor noise, jumps, sliders, slow drags, optional pen lifts
static List<(float x, float y, double t)> PenPath(Random g, int n, bool lifts)
{
    var path = new List<(float x, float y, double t)>(n + 64);
    double t = 0, x = 80, y = 50;
    double Gauss() => Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());
    void Add(double px, double py)
    {
        t += 7.5 + (g.NextDouble() - 0.5) * 0.6;
        path.Add(((float)px, (float)py, t));
    }
    while (path.Count < n)
    {
        switch (g.Next(lifts ? 6 : 5))
        {
            case 0: // resting pen
                for (int i = 0; i < 30; i++) Add(x + Gauss() * 0.02, y + Gauss() * 0.02);
                break;
            case 1: // jump
            {
                double nx = 10 + g.NextDouble() * 130, ny = 10 + g.NextDouble() * 75;
                int k = 3 + g.Next(10);
                for (int i = 1; i <= k; i++) Add(x + (nx - x) * i / k, y + (ny - y) * i / k);
                (x, y) = (nx, ny);
                break;
            }
            case 2: // slider arc
            {
                double r0 = 3 + g.NextDouble() * 12, a0 = g.NextDouble() * 6.28, cx = x - r0 * Math.Cos(a0), cy = y - r0 * Math.Sin(a0);
                for (int i = 1; i <= 50; i++)
                {
                    var a = a0 + i * 0.05;
                    (x, y) = (cx + r0 * Math.Cos(a), cy + r0 * Math.Sin(a));
                    Add(x + Gauss() * 0.01, y + Gauss() * 0.01);
                }
                break;
            }
            case 3: // slow drag, 2-10 mm/s
            {
                double vx = (g.NextDouble() - 0.5) * 0.15, vy = (g.NextDouble() - 0.5) * 0.15;
                for (int i = 0; i < 40; i++)
                {
                    x += vx;
                    y += vy;
                    Add(x + Gauss() * 0.015, y + Gauss() * 0.015);
                }
                break;
            }
            case 4: // fast stream, small steps
                for (int i = 0; i < 24; i++)
                {
                    x += (g.NextDouble() - 0.5) * 6;
                    y += (g.NextDouble() - 0.5) * 6;
                    Add(x, y);
                }
                break;
            default: // pen lift, comes back elsewhere
                t += 60 + g.NextDouble() * 200;
                (x, y) = (10 + g.NextDouble() * 130, 10 + g.NextDouble() * 75);
                break;
        }
    }
    return path;
}

static TabletReference Tablet(float w, float h, float mx, float my) => new(new TabletConfiguration
{
    Name = "test",
    Specifications = new TabletSpecifications
    {
        Digitizer = new DigitizerSpecifications { Width = w, Height = h, MaxX = mx, MaxY = my },
        Pen = new PenSpecifications { MaxPressure = 2047, ButtonCount = 2 },
    },
    DigitizerIdentifiers = [],
}, []);

static bool IsOnEdge(Probe p, Vector2 pos)
{
    var o = p.Output!;
    float minX = o.Position.X - o.Width / 2, maxX = o.Position.X + o.Width / 2;
    float minY = o.Position.Y - o.Height / 2, maxY = o.Position.Y + o.Height / 2;
    const float eps = 0.01f;
    return MathF.Abs(pos.X - minX) < eps || MathF.Abs(pos.X - maxX) < eps || MathF.Abs(pos.Y - minY) < eps || MathF.Abs(pos.Y - maxY) < eps;
}

sealed class Probe : AbsoluteOutputMode
{
    public override IAbsolutePointer? Pointer { get; set; }
    public IAbsolutePositionReport? Run(IAbsolutePositionReport r) => Transform(r);
}

sealed class Rep : IAbsolutePositionReport
{
    public byte[] Raw { get; set; } = [];
    public Vector2 Position { get; set; }
}

sealed class PenRep : ITabletReport
{
    public byte[] Raw { get; set; } = [];
    public Vector2 Position { get; set; }
    public uint Pressure { get; set; }
    public bool[] PenButtons { get; set; } = [false, false];
}

sealed class Node
{
    public readonly List<Group> Groups = [];
}

sealed class Group(byte[] values, bool boring, int kinds)
{
    public byte[] Values { get; } = values;
    public bool Boring { get; } = boring;
    public int Kinds { get; } = kinds;
    public Node? Child { get; set; }
}
