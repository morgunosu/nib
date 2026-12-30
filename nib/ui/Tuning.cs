namespace Nib;

// Comparisons change only tablet geometry and filters. Keep the output monitor,
// clipping policy and button bindings throughout a run.
public sealed record TestSetup(string Name, Profile Settings);
public sealed record SetupScore(TestSetup Setup, JumpScore Jumps, int Clear, double Error, double[] Loss);
public sealed record Comparison(SetupScore[] Scores, SetupScore? Choice, string Reason);
public sealed record AimHeat(int[] Count, int[] Off)
{
    public const int Cols = 24, Rows = 18;
}

public static class Tuning
{
    public static Profile Direct(Profile basis)
    {
        var p = basis.Clone();
        p.QuietOn = p.AntichatterOn = p.SmoothOn = p.RadialOn = p.RfOn = p.DcOn = p.RsOn = false;
        return p;
    }

    public static Profile WithSetup(Profile basis, Profile source)
    {
        var p = source.Clone();
        p.Display = basis.Display.Clone();
        p.Clip = basis.Clip;
        p.Limit = basis.Limit;
        p.TipThreshold = basis.TipThreshold;
        p.Tip = basis.Tip;
        p.Eraser = basis.Eraser;
        p.Pen = (string[])basis.Pen.Clone();
        p.Aux = (string[])basis.Aux.Clone();
        return p;
    }

    public static string Chain(Profile p)
    {
        var steps = new List<string> { "pen" };
        if (p.QuietOn) steps.Add(p.QuietAuto ? "quiet auto" : "quiet");
        if (p.AntichatterOn) steps.Add("antichatter");
        if (p.SmoothOn) steps.Add("smooth");
        if (p.RadialOn) steps.Add("radial");
        if (p.RfOn) steps.Add("radial follow");
        steps.Add(p.DcOn ? "devocub" : !p.RsOn ? "direct" : p.RsImmediate ? "immediate" : "resample");
        return string.Join("  →  ", steps);
    }

    public static (double X, double Y)? Map(Profile p, double x, double y)
    {
        var t = p.Tablet;
        var d = p.Display;
        if (t.W <= 0 || t.H <= 0 || d.W <= 0 || d.H <= 0) return null;
        double angle = -t.Rot * Math.PI / 180;
        var (sin, cos) = Math.SinCos(angle);
        double u = ((x - t.X) * cos - (y - t.Y) * sin) / t.W;
        double v = ((x - t.X) * sin + (y - t.Y) * cos) / t.H;
        if (p.Limit && (Math.Abs(u) > 0.5 + 1e-9/t.W || Math.Abs(v) > 0.5 + 1e-9/t.H)) return null;
        if (p.Clip) { u = Math.Clamp(u, -0.5, 0.5); v = Math.Clamp(v, -0.5, 0.5); }
        return (d.X + d.W * u, d.Y + d.H * v);
    }

    public static TestSetup[] Choices(Profile basis)
    {
        TestSetup Auto(int k, double predict = 0)
        {
            var p = Direct(basis);
            p.QuietOn = p.QuietAuto = true;
            p.QuietK = k;
            p.QuietPower = 2;
            if (predict == 0) return new($"quiet auto {k}", p);
            p.RsOn = p.RsImmediate = true;
            p.RsHz = 2000;
            p.RsPredict = predict;
            return new($"quiet 5 + predict {predict:0.##}", p);
        }
        return [new("direct", Direct(basis)), Auto(3), Auto(5), Auto(8), Auto(5, 0.35), Auto(5, 0.7)];
    }

    // The same targets, timing and warm-up for every setup. Use a separate
    // warm-up even on a map with only one usable run.
    public static PlaySet Matched(int rounds, double ar, double od, double speed, int seed,
                                  IReadOnlyList<IReadOnlyList<(double X, double Y, double T)>>? map = null, double cs = 4)
    {
        var runs = new List<IReadOnlyList<(double X, double Y, double T)>> { Aim.NibJumps(8, seed, cs)[0] };
        if (map is { Count: > 0 }) runs.AddRange(map);
        else runs.AddRange(Aim.NibJumps(48, seed ^ 472, cs));
        var same = Enumerable.Repeat<IReadOnlyList<IReadOnlyList<(double X, double Y, double T)>>>(runs, rounds).ToArray();
        return Aim.Build("profile test", same, cs, ar, od, speed, true);
    }

    public static AimHeat Heat(PlaySet set, Landing[] landings)
    {
        int[] count = new int[AimHeat.Cols * AimHeat.Rows], off = new int[count.Length];
        for (int i = 1; i < set.Notes.Count; ++i)
        {
            var l = landings[i];
            if (!l.Ok || !Aim.IsJump(set.Notes[i - 1], set.Notes[i]) ||
                !(l.X >= 0 && l.X < 512 && l.Y >= 0 && l.Y < 384)) continue;
            int index = (int)(l.Y * AimHeat.Rows / 384) * AimHeat.Cols + (int)(l.X * AimHeat.Cols / 512);
            count[index]++;
            var n = set.Notes[i];
            if (Math.Pow(l.X - n.X, 2) + Math.Pow(l.Y - n.Y, 2) > set.Radius * set.Radius) off[index]++;
        }
        return new(count, off);
    }

    public static Comparison Evaluate(TestSetup[] order, PlaySet set, Landing[] landings, int[] grades)
    {
        var scores = new List<SetupScore>();
        for (int r = 0; r < order.Length; r++)
        {
            var score = new JumpScore();
            var loss = new List<double>();
            int clear = 0;
            double sum = 0;
            for (int i = 1; i < set.Notes.Count; i++)
            {
                var b = set.Notes[i];
                if (b.Round != r || !Aim.IsJump(set.Notes[i - 1], b)) continue;
                int mark = grades[i] == 0 ? -1 : grades[i];
                score = score.Add(mark);
                var l = landings[i];
                double distance = 2;
                if (l.Ok)
                {
                    distance = Math.Sqrt(Math.Pow(l.X - b.X, 2) + Math.Pow(l.Y - b.Y, 2)) / set.Radius;
                    clear++;
                    sum += distance;
                }
                // A full miss costs one, two radii off cost another half.
                loss.Add(1 - Math.Max(0, mark) / 300.0 + Math.Min(2, distance) * 0.25);
            }
            scores.Add(new(order[r], score, clear, clear > 0 ? sum / clear : 0, loss.ToArray()));
        }
        var rows = scores.ToArray();
        if (rows.Length < 2 || rows.Any(s => s.Jumps.Count < 20 || s.Clear < 0.6 * s.Jumps.Count ||
                s.Jumps.Count != rows[0].Jumps.Count))
            return new(rows, null, "too few matched jumps or clear landings. repeat with nib jumps.");
        var sorted = rows.OrderBy(s => s.Loss.Average()).ToArray();
        var best = sorted[0];
        foreach (var other in sorted.Skip(1))
        {
            var delta = other.Loss.Zip(best.Loss, (a, b) => a - b).ToArray();
            var mean = delta.Average();
            double se = Math.Sqrt(delta.Sum(x => (x - mean) * (x - mean)) / (delta.Length * (delta.Length - 1)));
            if (mean <= Math.Max(0.01, 2 * se))
                return new(rows, null, "too close to call. keep your setup and repeat another day.");
        }
        return new(rows, best, "best combined accuracy and landing precision in this run.");
    }
}
