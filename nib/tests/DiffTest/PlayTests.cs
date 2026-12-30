using System.Globalization;
using Nib;

/// <summary>
/// 17. a whole map as osu! plays it (Play.cs): slider curves against their geometry, lengths cut and stretched like
/// osu!stable, durations from the timing points, ticks / repeats / tail, stacking and combos, the snap analysis on a map
/// with sliders and spinners, the play window's judgement (PlayJudge.cs), then this pc's replays: the player's cursor
/// follows the slider ball nib computes.
/// </summary>
static class PlayTests
{
    public static void Run(Action<string, bool, string> check)
    {
        Curves(check);
        Timing(check);
        Stacks(check);
        Analysis(check);
        Difficulty(check);
        JumpAccuracyChart(check);
        Judge(check);
        if (ReviewTests.UseLibrary) ThisPc(check);
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private static string P((double X, double Y) p) => string.Create(Inv, $"({p.X:0.###},{p.Y:0.###})");

    /// <summary>A .osu text: difficulty, timing points and hit objects.</summary>
    private static string Map(string difficulty, IEnumerable<string> timing, IEnumerable<string> objects, int version = 14, double leniency = 0.7) =>
        string.Join("\n", new[] { $"osu file format v{version}", "", "[General]", "Mode: 0", string.Create(Inv, $"StackLeniency: {leniency}"), "",
                                  "[Metadata]", "Title:T", "Artist:A", "Version:V", "", "[Difficulty]" }
            .Concat(difficulty.Split(';')).Concat(["", "[TimingPoints]"]).Concat(timing).Concat(["", "[HitObjects]"]).Concat(objects));

    // ------------------------------------------------------------------------------------------ curves

    private static void Curves(Action<string, bool, string> check)
    {
        // straight: cut at the length, stretched along the last piece, not stretched past a doubled last point
        var cut = SliderPath.Of('L', [(0, 0), (200, 0)], 150);
        check("curve linear cut", Dist(cut.End, (150, 0)) < 1e-9 && Math.Abs(cut.Length - 150) < 1e-9, $"{P(cut.End)} {cut.Length}");
        var corner = SliderPath.Of('L', [(0, 0), (100, 0), (100, 100)], 50);
        check("curve linear cut before a corner", Dist(corner.End, (50, 0)) < 1e-9 && corner.Count == 2, $"{P(corner.End)}, {corner.Count} points");
        var longer = SliderPath.Of('L', [(0, 0), (100, 0), (100, 100)], 250);
        check("curve linear stretch", Dist(longer.End, (100, 150)) < 1e-9 && Dist(longer.At(100), (100, 0)) < 1e-9, $"{P(longer.End)}");
        var doubled = SliderPath.Of('L', [(0, 0), (100, 0), (100, 0)], 150);
        check("curve no stretch past a doubled point", Dist(doubled.End, (100, 0)) < 1e-9 && Math.Abs(doubled.Length - 100) < 1e-9, $"{P(doubled.End)} {doubled.Length}");

        // perfect circle: half a circle of radius 100 round (256, 192), through its top
        (double X, double Y) a = (156, 192), b = (256, 92), c = (356, 192), centre = (256, 192);
        // (the chords are a little shorter than the arc: osu! goes on along the last one, here by ~0.1 px)
        var half = SliderPath.Of('P', [a, b, c], Math.PI * 100);
        double off = Enumerable.Range(0, half.Count - 1).Max(i => Math.Abs(Dist(half.Point(i), centre) - 100));
        check("curve arc", Dist(half.End, c) < 0.15 && Dist(half.At(Math.PI * 50), b) < 0.06 && off < 1e-6,
              $"end {P(half.End)} middle {P(half.At(Math.PI * 50))} off the circle {off:0.000000}");
        var quarter = SliderPath.Of('P', [a, b, c], Math.PI * 50);
        check("curve arc cut", Dist(quarter.End, b) < 0.05, P(quarter.End));
        var below = SliderPath.Of('P', [a, (256, 292), c], Math.PI * 50);
        check("curve arc other side", Dist(below.End, (256, 292)) < 0.05, P(below.End));
        var flat = SliderPath.Of('P', [(0, 0), (50, 0), (100, 0)], 100);
        check("curve arc on a line is straight", Dist(flat.End, (100, 0)) < 1e-9 && Dist(flat.At(50), (50, 0)) < 1e-9, P(flat.End));
        (double X, double Y)[] four = [(0, 0), (100, 0), (100, 100), (200, 100)];
        var p4 = SliderPath.Of('P', four, 0);
        var b4 = SliderPath.Of('B', four, 0);
        check("curve P with 4 points is a bezier", p4.Count == b4.Count && Math.Abs(p4.Length - b4.Length) < 1e-9, $"{p4.Count} / {b4.Count} points");

        // bezier: the parabola (200t, 200t(1-t)), length 100 (sqrt 2 + asinh 1); half of it ends on its top
        (double X, double Y)[] para = [(0, 0), (100, 100), (200, 0)];
        double exact = 100 * (Math.Sqrt(2) + Math.Asinh(1));
        var whole = SliderPath.Of('B', para, 0);
        check("curve bezier length", Math.Abs(whole.Length - exact) < 0.05, $"{whole.Length:0.0000}, exact {exact:0.0000}");
        var halfPara = SliderPath.Of('B', para, exact / 2);
        check("curve bezier middle", Dist(halfPara.End, (100, 50)) < 0.05, P(halfPara.End));
        // a cubic stays within osu!'s tolerance of its polyline
        (double X, double Y)[] cubic = [(0, 0), (60, 220), (300, -150), (400, 120)];
        var cub = SliderPath.Of('B', cubic, 0);
        double worst = 0;
        for (int k = 0; k <= 2000; k++)
        {
            var q = Curve.Point(cubic, k / 2000.0);
            double best = double.MaxValue;
            for (int i = 1; i < cub.Count; i++) best = Math.Min(best, SegDist(q, cub.Point(i - 1), cub.Point(i)));
            worst = Math.Max(worst, best);
        }
        check("curve bezier tolerance", worst < 0.3 && Dist(cub.End, cubic[^1]) < 1e-9, $"{worst:0.000} osu px off, {cub.Count} points");
        // a red anchor (a point given twice) makes a sharp corner
        var anchored = SliderPath.Of('B', [(0, 0), (100, 0), (100, 0), (100, 100)], 150);
        check("curve red anchor", Dist(anchored.At(100), (100, 0)) < 1e-9 && Dist(anchored.End, (100, 50)) < 1e-9, $"{P(anchored.At(100))} {P(anchored.End)}");
        // catmull-rom runs through its points
        (double X, double Y)[] cat = [(0, 0), (100, 50), (200, 0), (300, 50)];
        var cr = SliderPath.Of('C', cat, 0);
        bool through = cat.All(p => Enumerable.Range(0, cr.Count).Any(i => Dist(cr.Point(i), p) < 1e-9));
        check("curve catmull", through && Dist(cr.End, (300, 50)) < 1e-9, $"{cr.Count} points, end {P(cr.End)}");
        Console.WriteLine(string.Create(Inv, $"curves  line / arc / bezier / anchors / catmull: the arc's middle {Dist(half.At(Math.PI * 50), b):0.0000} px off, ") +
                          string.Create(Inv, $"the parabola {whole.Length - exact:+0.0000;-0.0000} px long, a cubic within {worst:0.000} px"));
    }

    private static double SegDist((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double k = l2 > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1) : 0;
        return Dist(p, (a.X + dx * k, a.Y + dy * k));
    }

    // ------------------------------------------------------------------------------------------ durations, ticks, repeats

    private static void Timing(Action<string, bool, string> check)
    {
        var text = Map("CircleSize:4;OverallDifficulty:8;ApproachRate:9;SliderMultiplier:1.4;SliderTickRate:2",
            [
                "1000,500,4,2,0,100,1,0",    // 120 bpm
                "3000,-50,4,2,0,100,0,0",    // velocity x2
                "5000,-200,4,2,0,100,0,0",   // x0.5, written before the red line of the same time: still wins
                "5000,400,4,2,0,100,1,0",    // 150 bpm
                "6000,400,4,2,0,100,1,0",    // a red line alone: velocity back to 1
                "7000,-5,4,2,0,100,0,0",     // x20 asked, osu! stops at x10
            ],
            [
                "100,100,500,2,0,L|240:100,1,140",    // before the first line: its beat, velocity 1 -> one beat, 500 ms
                "100,100,1000,6,0,L|240:100,1,140",   // 500 ms
                "100,100,3000,2,0,L|240:100,1,140",   // x2: 250 ms
                "100,100,4000,2,0,L|240:100,3,140",   // three runs of 250 ms, ends at the tail
                "100,100,5000,2,0,L|240:100,2,140",   // x0.5 at 400 ms a beat: 800 ms a run, two runs, ends at the head
                "100,100,6000,2,0,L|240:100,1,140",   // x1 at 400: 400 ms
                "100,100,7000,2,0,L|240:100,1,140",   // x10 at 400: 40 ms
            ]);
        var b = Beatmap.Parse(text);
        double[] want = [500, 500, 250, 750, 1600, 400, 40];
        var got = b.Objects.Select(b.SliderDuration).ToArray();
        check("slider durations", got.Zip(want).All(x => Math.Abs(x.First - x.Second) < 1e-6),
              string.Join(" ", got.Select(g => g.ToString("0.###", Inv))) + " want " + string.Join(" ", want));
        check("slider velocity", Math.Abs(b.SliderVelocity(3000) - 0.56) < 1e-12 && Math.Abs(b.VelocityMultiplierAt(5000) - 0.5) < 1e-12 &&
                                 Math.Abs(b.VelocityMultiplierAt(7000) - 10) < 1e-12 && Math.Abs(b.BeatLengthAt(200) - 500) < 1e-12,
              string.Create(Inv, $"{b.SliderVelocity(3000)} {b.VelocityMultiplierAt(5000)} {b.VelocityMultiplierAt(7000)} {b.BeatLengthAt(200)}"));

        var set = MapPlay.Build(b, 1, "t");
        var o = set.Objects!;
        check("slider play durations", o.Select(x => x.End - x.T).Zip(want).All(x => Math.Abs(x.First - x.Second) < 1e-6),
              string.Join(" ", o.Select(x => (x.End - x.T).ToString("0.###", Inv))));
        check("slider ends", Dist((o[3].EndX, o[3].EndY), (240, 100)) < 1e-9 && Dist((o[4].EndX, o[4].EndY), (100, 100)) < 1e-9,
              $"three runs end at {P((o[3].EndX, o[3].EndY))}, two at {P((o[4].EndX, o[4].EndY))}");
        // ticks every 70 px x velocity (tick rate 2), none within 10 ms of a run's end; repeats; the tail 36 ms early
        var e1 = o[1].Events;
        check("slider tick", e1.Length == 2 && e1[0].Kind == SliderEventKind.Tick && Math.Abs(e1[0].T - o[1].T - 250) < 1e-6 &&
                             Dist((e1[0].X, e1[0].Y), (170, 100)) < 1e-9 && e1[1].Kind == SliderEventKind.Tail && Math.Abs(o[1].End - e1[1].T - 36) < 1e-6,
              string.Join(" ", e1.Select(e => string.Create(Inv, $"{e.Kind}@{e.T - o[1].T:0.#}"))));
        var e3 = o[3].Events;
        check("slider repeats", e3.Length == 3 && e3[0].Kind == SliderEventKind.Repeat && Math.Abs(e3[0].T - o[3].T - 250) < 1e-6 && Dist((e3[0].X, e3[0].Y), (240, 100)) < 1e-9 &&
                                e3[1].Kind == SliderEventKind.Repeat && Math.Abs(e3[1].T - o[3].T - 500) < 1e-6 && Dist((e3[1].X, e3[1].Y), (100, 100)) < 1e-9 &&
                                e3[2].Kind == SliderEventKind.Tail,
              string.Join(" ", e3.Select(e => string.Create(Inv, $"{e.Kind}@{e.T - o[3].T:0.#} {P((e.X, e.Y))}"))));
        // the ball: half way through the second of three runs it is back in the middle, coming home
        var ball = o[3].BallAt(o[3].T + 375);
        check("slider ball", Dist(ball, (170, 100)) < 1e-9 && o[3].SpanAt(o[3].T + 375) == 1, P(ball));
        // at 75 % speed everything on the test clock takes 4/3 as long
        var slow = MapPlay.Build(b, 0.75, "t").Objects!;
        check("slider speed", Math.Abs(slow[1].End - slow[1].T - 500 / 0.75) < 1e-6 && Math.Abs(slow[2].T - slow[1].T - 2000 / 0.75) < 1e-6,
              string.Create(Inv, $"{slow[1].End - slow[1].T:0.##} ms"));
        Console.WriteLine($"timing  7 sliders: velocity from red / green lines (clamped, green wins), {string.Join(" ", want)} ms; ticks, repeats, tail 36 ms early");
    }

    // ------------------------------------------------------------------------------------------ stacks, combos

    private static void Stacks(Action<string, bool, string> check)
    {
        var text = Map("CircleSize:4;OverallDifficulty:8;ApproachRate:9;SliderMultiplier:1.4;SliderTickRate:1",
            ["0,500,4,2,0,100,1,0"],
            [
                "200,200,1000,5,0", "200,200,1100,1,0", "200,200,1200,1,0",   // a stack of three
                "300,300,2000,38,0,L|400:300,1,100",                         // a slider (new combo, 2 colours skipped)
                "400,300,2500,1,0", "400,300,2600,1,0",                      // two circles on its end
                "300,300,3000,12,0,4000",                                    // a spinner
                "100,100,4500,1,0",                                          // no new combo of its own: the spinner gives it one
            ]);
        var set = MapPlay.Build(Beatmap.Parse(text), 1, "t");
        var o = set.Objects!;
        double r10 = Osu.Radius(4) / 10;
        int[] stacks = [2, 1, 0, 0, -1, -2];
        bool ok = true;
        var got = new List<string>();
        (double X, double Y)[] at = [(200, 200), (200, 200), (200, 200), (300, 300), (400, 300), (400, 300)];
        for (int i = 0; i < 6; i++)
        {
            var want = (at[i].X - stacks[i] * r10, at[i].Y - stacks[i] * r10);
            ok &= Dist((o[i].X, o[i].Y), want) < 1e-9;
            got.Add(P((o[i].X, o[i].Y)));
        }
        check("stacking", ok, string.Join(" ", got));
        // combo numbers and colours
        int[] numbers = [1, 2, 3, 1, 2, 3, 0, 1];
        int[] colours = [0, 0, 0, 3, 3, 3, 3, 4];
        check("combos", o.Select(x => x.Number).SequenceEqual(numbers) && o.Select(x => x.Color).SequenceEqual(colours),
              string.Join(" ", o.Select(x => $"{x.Number}/{x.Color}")));
        // notes: circles, the slider's head and end, nothing for the spinner, which splits the chain
        var n = set.Notes;
        check("map notes", n.Count == 8 && n[4].Follow && Dist((n[4].X, n[4].Y), (400, 300)) < 1e-9 && n[7].Run != n[6].Run && !Aim.IsJump(n[3], n[4]),
              string.Join(" ", n.Select(x => $"{(x.Follow ? "end" : "note")}/{x.Run}")));
        // older maps (v5): their own stacking, here the same three circles
        var old = MapPlay.Build(Beatmap.Parse(Map("CircleSize:4;ApproachRate:9", ["0,500,4,2,0,100,1,0"], ["200,200,1000,5,0", "200,200,1100,1,0", "200,200,1200,1,0"], 5)), 1, "t").Objects!;
        check("stacking old", Math.Abs(old[0].X - (200 - 2 * r10)) < 1e-9 && Math.Abs(old[1].X - (200 - r10)) < 1e-9 && old[2].X == 200,
              string.Join(" ", old.Select(x => P((x.X, x.Y)))));
        Console.WriteLine("stacks  a stack of three, circles under a slider end, combos with a skip and after a spinner, v5 stacking");
    }

    // ------------------------------------------------------------------------------------------ snaps on a map with sliders

    /// <summary>The cursor of a hand seen through a 133 Hz tablet, read every millisecond like the play window.</summary>
    private static List<TrackPoint> ThroughTablet(Func<double, (double X, double Y)> hand, double end)
    {
        var list = new List<TrackPoint>();
        double lx = double.NaN, ly = double.NaN, lt = double.MinValue;
        for (double t = 0; t <= end; t += 1)
        {
            var (x, y) = hand(Math.Floor(t / 7.5) * 7.5);
            if (x == lx && y == ly && t - lt < 20) continue;
            list.Add(new TrackPoint(t, x, y));
            (lx, ly, lt) = (x, y, t);
        }
        return list;
    }

    /// <summary>A made-up map: jumps between circles and sliders (straight, arcs, beziers; some slow, some with repeats), a spinner.</summary>
    private static string JumpMap(int seed)
    {
        var g = new Random(seed);
        var objs = new List<string>();
        double t = 1000, x = 256, y = 192;
        (double, double) Next()
        {
            for (int k = 0; k < 100; k++)
            {
                double a = g.NextDouble() * 2 * Math.PI, d = 120 + g.NextDouble() * 160;
                double nx = x + Math.Cos(a) * d, ny = y + Math.Sin(a) * d;
                if (nx > 40 && nx < 472 && ny > 40 && ny < 344) return (nx, ny);
            }
            return (256, 192);
        }
        for (int i = 0; i < 260; i++)
        {
            (x, y) = Next();
            if (i == 130)
            {
                objs.Add(string.Create(Inv, $"256,192,{t:0},12,0,{t + 1500:0}"));
                t += 2000;
                continue;
            }
            if (i % 3 == 2)
            {
                // a slider 60..150 px long; its end is where the next jump starts
                double a = g.NextDouble() * 2 * Math.PI, len = 60 + g.NextDouble() * 90;
                double ex = Math.Clamp(x + Math.Cos(a) * len, 20, 492), ey = Math.Clamp(y + Math.Sin(a) * len, 20, 364);
                double mx = (x + ex) / 2 + (g.NextDouble() - 0.5) * 60, my = (y + ey) / 2 + (g.NextDouble() - 0.5) * 60;
                string curve = (i / 3 % 3) switch
                {
                    0 => string.Create(Inv, $"L|{ex:0}:{ey:0}"),
                    1 => string.Create(Inv, $"P|{mx:0}:{my:0}|{ex:0}:{ey:0}"),
                    _ => string.Create(Inv, $"B|{mx:0}:{my:0}|{ex:0}:{ey:0}"),
                };
                int slides = i % 7 == 0 ? 2 : 1;
                double straight = Math.Sqrt((ex - x) * (ex - x) + (ey - y) * (ey - y));
                objs.Add(string.Create(Inv, $"{x:0},{y:0},{t:0},2,0,{curve},{slides},{straight:0.##}"));
                // velocity x1 at 500 ms a beat, 1.4 multiplier: 0.28 px per ms
                t += slides * straight / 0.28 + 180 + g.Next(0, 4) * 20;
                var path = SliderPath.Of(curve[0], [(x, y), .. Points(curve)], straight);
                (x, y) = slides % 2 == 1 ? path.End : (x, y);
                continue;
            }
            objs.Add(string.Create(Inv, $"{x:0},{y:0},{t:0},1,0"));
            t += 180 + g.Next(0, 4) * 20;
        }
        return Map("CircleSize:4;OverallDifficulty:8;ApproachRate:9.3;SliderMultiplier:1.4;SliderTickRate:1", ["0,500,4,2,0,100,1,0"], objs);
    }

    private static IEnumerable<(double X, double Y)> Points(string curve) =>
        curve.Split('|').Skip(1).Select(s => s.Split(':')).Select(p => (double.Parse(p[0], Inv), double.Parse(p[1], Inv)));

    private static void Analysis(Action<string, bool, string> check)
    {
        var b = Beatmap.Parse(JumpMap(17));
        var set = MapPlay.Build(b, 1, "t");
        var track = ThroughTablet(Aim.SimulatedHand(set, new Random(8), 1.12, 1.06, 4), set.End);
        var land = Aim.Landings(set.Notes, track, null, set.Radius, set.Window, set.Shift);
        var trials = Aim.SnapTrials(set.Notes, land);
        var r = Snap.Analyze(trials);
        int fromEnds = 0, bodies = 0;
        for (int i = 1; i < set.Notes.Count; i++)
        {
            if (set.Notes[i].Follow && Aim.IsJump(set.Notes[i - 1], set.Notes[i], 0, double.MaxValue)) bodies++;
            if (set.Notes[i - 1].Follow && Aim.IsJump(set.Notes[i - 1], set.Notes[i])) fromEnds++;
        }
        check("map snaps", set.Count(ObjectKind.Slider) > 50 && set.Count(ObjectKind.Spinner) == 1 && fromEnds > 40 && bodies == 0 && trials.Count >= set.Jumps * 0.85,
              $"{set.Count(ObjectKind.Slider)} sliders, {fromEnds} jumps from slider ends, {bodies} bodies as jumps, {trials.Count} of {set.Jumps} jumps landed");
        check("map snap x", Math.Abs(r.GainX - 1.12) < 0.03, $"x gain {r.GainX:0.000}, true 1.12");
        check("map snap y", Math.Abs(r.GainY - 1.06) < 0.03, $"y gain {r.GainY:0.000}, true 1.06");
        check("map snap rotation", Math.Abs(r.RotationDeg - 4) < 1, $"rotation {r.RotationDeg:0.00}, true 4");
        // the jumps that start at a slider's end alone: the end is where they start
        var endTrials = Aim.SnapTrials(set.Notes.Select((n, i) => i > 0 && set.Notes[i - 1].Follow ? n : n with { Counted = n.Follow }).ToList(), land);
        var re = Snap.Analyze(endTrials);
        check("map snaps from slider ends", endTrials.Count > 30 && Math.Abs(re.GainX - 1.12) < 0.05 && Math.Abs(re.GainY - 1.06) < 0.05,
              $"{endTrials.Count} jumps: x {re.GainX:0.000} y {re.GainY:0.000}");
        // the same hand matching its area
        var exact = Snap.Analyze(Aim.SnapTrials(set.Notes, Aim.Landings(set.Notes, ThroughTablet(Aim.SimulatedHand(set, new Random(9), 1, 1, 0), set.End),
                                                                         null, set.Radius, set.Window, set.Shift)));
        check("map snap exact", Math.Abs(exact.Gain - 1) < 0.02 && Math.Abs(exact.RotationDeg) < 1, $"gain {exact.Gain:0.000} rot {exact.RotationDeg:0.00}");
        Console.WriteLine($"mapaim  {set.Notes.Count} notes ({set.Count(ObjectKind.Slider)} sliders, {fromEnds} jumps from their ends) -> x {r.GainX:0.000} y {r.GainY:0.000} " +
                          $"rot {r.RotationDeg:0.00}; from slider ends alone x {re.GainX:0.000} y {re.GainY:0.000}; matching hand {exact.Gain:0.000}");
    }

    // ------------------------------------------------------------------------------------------ judgement

    /// <summary>The cursor fed to the judge sample by sample, the clock moving with it, as the play window does.</summary>
    private static PlayJudge Judged(PlaySet set, List<TrackPoint> track)
    {
        var j = new PlayJudge(set);
        foreach (var p in track)
        {
            j.Feed(p);
            j.Advance(p.T);
        }
        j.Advance(set.End + 1000);
        return j;
    }

    private static void Difficulty(Action<string, bool, string> check)
    {
        var runs = Aim.NibJumps(20, 3);
        PlaySet Jumps(double ar, double od, double speed = 1) => Aim.Build("jumps", [runs], 4, ar, od, speed, false);
        int Grade(PlaySet set, params double[] offsets)
        {
            var n = set.Notes[0];
            var j = Judged(set, offsets.Select(ms => new TrackPoint(n.T + ms, n.X, n.Y)).ToList());
            return j.Result[0];
        }
        var normal = Jumps(9, 8);
        var hard = Jumps(10, 10);
        var slow = Jumps(9, 8, 0.8);
        check("lab ar / od", normal.Preempt == 600 && normal.Window300 == 32 && normal.Window100 == 76 && normal.Window == 120 &&
              hard.Preempt == 450 && hard.Notes[0].T == normal.Notes[0].T - 150 && slow.Preempt == 750 && slow.Window300 == 40 &&
              slow.Window100 == 95 && slow.Window == 150 && normal.Difficulty.Contains("ar 9   od 8"),
              $"ar 9 od 8 at 80%: {slow.Preempt} ms, windows {slow.Window300}/{slow.Window100}/{slow.Window}");
        check("lab hover grades", Grade(Jumps(9, 4), 40) == 300 && Grade(normal, 40) == 100 && Grade(slow, 40) == 300 &&
              Grade(hard, 70) == 50 && Grade(hard, 101) == -1 && Grade(hard, -65) == 50 && Grade(hard, -50, 0) == 300 &&
              Grade(hard, -65, -45) == 100, "early, late, held, missed and rate-scaled circles");
        var map = Beatmap.Parse(Map("ApproachRate:9;OverallDifficulty:4;CircleSize:5", ["0,500,4,2,0,100,1,0"],
            ["100,100,1000,1,0", "100,100,1700,1,0", "256,192,2400,8,0,4400"]));
        var custom = MapPlay.Build(map, 0.8, "t", 0, 10);
        var original = MapPlay.Build(map, 0.8, "t");
        check("lab map overrides", custom.Preempt == 2250 && custom.Window300 == 25 && custom.Notes[0].X < 100 &&
              original.Preempt == 750 && original.Window300 == 70 && original.Notes[0].X == 100 && original.AR == 9 && original.OD == 4 &&
              custom.CircleSize == 5 && custom.Objects![2].SpinsNeeded > original.Objects![2].SpinsNeeded,
              $"stacked x {custom.Notes[0].X}, base x {original.Notes[0].X}, spins {custom.Objects![2].SpinsNeeded} vs {original.Objects![2].SpinsNeeded}");
    }

    private static void JumpAccuracyChart(Action<string, bool, string> check)
    {
        var set = new PlaySet("chart", 4, 9, 8, [
            new(100, 10, 10, 0), new(300, 190, 10, 0), new(500, 190, 230, 0),
            new(700, 490, 230, 0), new(900, 490, 130, 0), new(1100, 10, 10, 1),
            new(1300, 350, 10, 1, Counted:false), new(1500, 90, 10, 1),
            new(1700, 120, 10, 1), new(1900, 400, 10, 1, Follow:true)], [0], 2700);
        var j = new PlayJudge(set);
        j.Feed(new(300,190,10));
        j.Feed(new(540,190,230));
        j.Feed(new(790,490,230));
        var partial = j.JumpScores();
        check("accuracy partial", partial.Directions.Sum(d=>d.Count)==3 && partial.Directions.Sum(d=>d.Misses)==0,
            "unplayed jumps must not be counted as misses");
        j.Advance(3000);
        var chart = j.JumpScores();
        check("accuracy grades", chart.Directions[0] == new JumpScore(2,350,0) && chart.Directions[2] == new JumpScore(1,100,0)
              && chart.Directions[6] == new JumpScore(1,0,1) && chart.Directions.Sum(d=>d.Count)==4 &&
              chart.Distances.SequenceEqual([new JumpScore(2,300,1),new JumpScore(1,100,0),new JumpScore(1,50,0)]) &&
              chart.Distances[0].Accuracy == 0.5, "directions, bins at 220/300, misses, warm-up, short moves and follow excluded");
    }

    private static void Judge(Action<string, bool, string> check)
    {
        var set = MapPlay.Build(Beatmap.Parse(JumpMap(17)), 1, "t");
        var o = set.Objects!;
        // a hand that aims true: every circle, slider and the spinner
        var good = Judged(set, ThroughTablet(Aim.SimulatedHand(set, new Random(9), 1, 1, 0), set.End));
        int sliders300 = o.Select((x, k) => x.IsSlider && good.Result[k] == 300).Count(v => v);
        check("judge a good hand", good.Judged == o.Count && good.Misses == 0 && good.Accuracy > 0.98 && sliders300 >= set.Count(ObjectKind.Slider) - 2 &&
                                   o.Select((x, k) => !x.IsSpinner || good.Result[k] == 300).All(v => v) && good.MaxCombo > o.Count,
              $"{good.Judged}/{o.Count} judged, {good.Misses} misses, accuracy {good.Accuracy:P2}, {sliders300} sliders whole, max combo {good.MaxCombo}");
        // a cursor that rests off the playfield: nothing
        var still = Judged(set, [new TrackPoint(0, -300, -300), new TrackPoint(set.End, -300, -300)]);
        check("judge a resting cursor", still.Judged == o.Count && still.N300 + still.N100 + still.N50 == 0 && still.MaxCombo == 0,
              $"{still.Judged} judged, {still.N300} 300s, max combo {still.MaxCombo}");
        // a hand that takes every slider's head and leaves the ball 30 ms later: the heads count, the bodies do not
        // (a head reached late is a miss now and then)
        var hand = Aim.SimulatedHand(set, new Random(9), 1, 1, 0);
        var leave = Judged(set, ThroughTablet(t =>
        {
            foreach (var s in o)
                if (s.IsSlider && t > s.T + 30 && t < s.End) return (-300, -300);
            return hand(t);
        }, set.End));
        int cut = o.Select((x, k) => x.IsSlider && leave.Result[k] is 50 or 100).Count(v => v);
        check("judge sliders left at the head", cut >= set.Count(ObjectKind.Slider) - 2 && leave.Misses <= 3,
              $"{cut} of {set.Count(ObjectKind.Slider)} sliders a 50 or 100, {leave.Misses} misses");
        Console.WriteLine($"judge   a true hand: {good.Accuracy:P2} with {good.MaxCombo}x; a resting cursor: {still.Misses} misses; " +
                          $"sliders left at the head: {cut} of {set.Count(ObjectKind.Slider)} a 50 / 100");
    }

    // ------------------------------------------------------------------------------------------ this pc's replays

    /// <summary>
    /// The player followed osu!stable's slider ball: in their replays, from 10 to 90 % through each slider of 400 ms or
    /// more, the cursor matches nib's ball best at nib's own speed. The hand trails the ball by some ms, so a delay is
    /// fitted with each speed: a wrong duration shows as a speed other than 1, a late hand only as a delay.
    /// </summary>
    private static void ThisPc(Action<string, bool, string> check)
    {
        if (Replays.Folder is not { } folder || !Directory.Exists(folder))
        {
            Console.WriteLine("sliders this pc's replays skipped: no osu!stable here");
            return;
        }
        var index = OsuLocal.MapIndex();
        const int notThePlayers = Osu.ModAutoplay | Osu.ModAutopilot | Osu.ModCinema | Osu.ModRelax | Osu.ModHardRock | Osu.ModEasy;
        var frames = new List<(PlayObject O, double T, double X, double Y)>();
        int replays = 0;
        double radius = 0;
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*.osr").OrderByDescending(f => f.LastWriteTimeUtc).Take(120))
        {
            if (replays >= 12) break;
            try
            {
                var rp = Replay.Read(f.FullName);
                if (rp.Mode != 0 || (rp.Mods & notThePlayers) != 0 || !index.TryGetValue(rp.MapMd5, out var path) || !File.Exists(path)) continue;
                var b = Beatmap.Parse(File.ReadAllText(path));
                if (b.Mode != 0 || b.Objects.Count == 0) continue;
                var set = MapPlay.Build(b, 1, "t");
                double toTest = MapPlay.LeadIn + set.Preempt - b.Objects[0].T;  // song time -> the lab's clock
                var (track, _) = rp.Frames();
                if (track.Count < 100) continue;
                int before = frames.Count;
                foreach (var o in set.Objects!)
                {
                    if (!o.IsSlider || o.End - o.T < 400) continue;
                    double dur = o.End - o.T;
                    foreach (var p in track)
                    {
                        double t = p.T + toTest;
                        if (t >= o.T + 0.1 * dur && t <= o.T + 0.9 * dur) frames.Add((o, t, p.X, p.Y));
                    }
                }
                if (frames.Count > before)
                {
                    replays++;
                    radius = set.Radius;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException) { }
        }
        if (frames.Count < 300)
        {
            Console.WriteLine($"sliders this pc's replays: too few slider frames ({frames.Count})");
            return;
        }
        // median distance to the ball at speed k, the hand d ms late
        var dist = new double[frames.Count];
        double Median(double k, double d)
        {
            for (int i = 0; i < frames.Count; i++)
            {
                var (o, t, x, y) = frames[i];
                dist[i] = Dist((x, y), o.BallAt(o.T + (t - d - o.T) * k));
            }
            Array.Sort(dist);
            return dist[dist.Length / 2];
        }
        double[] speeds = [0.8, 0.9, 1, 1.1, 1.25];
        var bySpeed = new Dictionary<double, double>();
        var lateBy = new Dictionary<double, double>();
        foreach (var k in speeds)
        {
            bySpeed[k] = double.MaxValue;
            for (double d = 0; d <= 100; d += 5)
                if (Median(k, d) is var m && m < bySpeed[k]) (bySpeed[k], lateBy[k]) = (m, d);
        }
        double bestK = speeds.MinBy(k => bySpeed[k]);
        check("replays follow the ball", bestK == 1 && bySpeed[0.9] > 1.05 * bySpeed[1] && bySpeed[1.1] > 1.05 * bySpeed[1] && bySpeed[1] < radius,
              string.Join(" ", speeds.Select(k => string.Create(Inv, $"x{k}: {bySpeed[k]:0.0}"))) + $" osu px, best x{bestK}");
        Console.WriteLine(string.Create(Inv, $"sliders {replays} replays, {frames.Count} frames on long sliders: the cursor follows nib's ball best at its own speed, ") +
                          string.Create(Inv, $"{bySpeed[1]:0.0} osu px off (median, the hand {lateBy[1]:0} ms late); a ball x0.9 / x1.1 as fast: {bySpeed[0.9]:0.0} / {bySpeed[1.1]:0.0}"));
    }
}
