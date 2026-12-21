namespace Nib;

/// <summary>A cursor sample: ms on the test (or song) clock, position in osu px.</summary>
public readonly record struct TrackPoint(double T, double X, double Y);

/// <summary>
/// A note to aim at: ms on the test clock, osu px, the run (chain of jumps) and round it belongs to. Follow: the end of
/// a slider, reached by following the ball from the note before it (its head), not by a jump; the next jump starts
/// there. Obj: the <see cref="PlayObject"/> it belongs to in a whole map, -1 otherwise.
/// </summary>
public sealed record AimNote(double T, double X, double Y, int Run, int Round = 0, bool Counted = true, int Number = 1, int Color = 0,
                             bool Follow = false, int Obj = -1);

/// <summary>Where the cursor landed on a note. Ok = a clear landing; Pressed = taken at a key press.</summary>
public readonly record struct Landing(double X, double Y, bool Ok, bool Hit, bool Pressed);

/// <summary>
/// A playable list of notes, already on the test clock (speed applied), with the rounds' start times. A whole map
/// (<see cref="MapPlay"/>) also has its objects: sliders and spinners to draw and judge.
/// </summary>
public sealed record PlaySet(string Title, double CircleSize, double AR, double OD, List<AimNote> Notes, double[] RoundStart, double End,
                             IReadOnlyList<PlayObject>? Objects = null, double Rate = 1)
{
    public double Radius => Osu.Radius(CircleSize);
    public double Preempt => Osu.Preempt(AR) / Rate;
    public double Window => Osu.Window50(OD) / Rate;
    public double Window300 => Osu.Window300(OD) / Rate;
    public double Window100 => Osu.Window100(OD) / Rate;
    public string Difficulty => FormattableString.Invariant($"ar {AR:0.##}   od {OD:0.##}   cs {CircleSize:0.##}   {Rate * 100:0}% speed");

    /// <summary>The jumps the snap analysis can use: note to next note of the same run, long and quick enough, no slider body.</summary>
    public int Jumps
    {
        get
        {
            int n = 0;
            for (int i = 1; i < Notes.Count; i++)
                if (Aim.IsJump(Notes[i - 1], Notes[i])) n++;
            return n;
        }
    }

    public int Count(ObjectKind kind) => Objects?.Count(o => o.Kind == kind) ?? (kind == ObjectKind.Circle ? Notes.Count : 0);

    /// <summary>
    /// How far what the player aims at has moved from note <paramref name="i"/> at test time <paramref name="t"/>: the
    /// slider ball, for a slider's head (after it starts) and end (before it ends); nothing for a circle.
    /// </summary>
    public (double X, double Y) Shift(int i, double t)
    {
        var n = Notes[i];
        if (Objects == null || n.Obj < 0 || Objects[n.Obj] is not { Path: not null } o) return (0, 0);
        var (bx, by) = o.BallAt(Math.Clamp(t, o.T, o.End));
        return (bx - n.X, by - n.Y);
    }
}

/// <summary>
/// Aim without clicking. A note's landing is the key press near it when the player taps (or in a replay), else the
/// point where the cursor was slowest around the note's time: a snap brakes on the note and turns there. That point
/// does not depend on being early or late, and it is not pulled towards the note, so over- and undershoot stay in it.
/// </summary>
public static class Aim
{
    public const double MinJump = 90, MaxGap = 340;

    public static (double X, double Y) At(IReadOnlyList<TrackPoint> track, double t)
    {
        int n = track.Count;
        if (n == 0) return (double.NaN, double.NaN);
        if (t <= track[0].T) return (track[0].X, track[0].Y);
        if (t >= track[n - 1].T) return (track[n - 1].X, track[n - 1].Y);
        int lo = 0, hi = n - 1;  // track[lo].T <= t < track[hi].T
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (track[mid].T <= t) lo = mid;
            else hi = mid;
        }
        var a = track[lo];
        var b = track[hi];
        double dt = b.T - a.T, start = a.T;
        if (dt > 25)
        {
            // a long gap is a resting cursor: it stayed at a and moved only just before b
            start = b.T - 8;
            dt = 8;
            if (t < start) return (a.X, a.Y);
        }
        double k = dt > 0 ? (t - start) / dt : 1;
        return (a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k);
    }

    /// <summary>
    /// Where the cursor landed on each note. With <paramref name="shift"/> (a whole map: <see cref="PlaySet.Shift"/>) the
    /// cursor is seen from what it aims at: on a slider it rests against the ball, so its head's landing is where it
    /// caught the ball and its end's where it let go, both carried back onto the note (a slow slider's ball does not pass
    /// for the turn, a slider left early does not shorten the next jump).
    /// </summary>
    public static Landing[] Landings(IReadOnlyList<AimNote> notes, IReadOnlyList<TrackPoint> track, IReadOnlyList<double>? presses,
                                     double radius, double window, Func<int, double, (double X, double Y)>? shift = null)
    {
        var res = new Landing[notes.Count];
        if (track.Count == 0) return res;
        // At most 150 ms on each side sampled every 2 ms, plus three samples at either end.
        Span<(double X, double Y)> pos = stackalloc (double, double)[157];
        double r2 = radius * radius;
        int pi = 0;
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            bool prevSame = i > 0 && notes[i - 1].Run == n.Run, nextSame = i + 1 < notes.Count && notes[i + 1].Run == n.Run;
            double before = prevSame ? Math.Min(120, 0.5 * (n.T - notes[i - 1].T)) : 150;
            double after = nextSame ? Math.Min(120, 0.5 * (notes[i + 1].T - n.T)) : 150;
            double w = Math.Min(window, Math.Min(before, after));
            int note = i;
            (double X, double Y) Seen(double t)
            {
                var (x, y) = At(track, t);
                if (shift == null) return (x, y);
                var (sx, sy) = shift(note, t);
                return (x - sx, y - sy);
            }

            // a key press for this note (in time order, each press used once)
            double? press = null;
            if (presses != null)
            {
                while (pi < presses.Count && presses[pi] < n.T - w) pi++;
                if (pi < presses.Count && presses[pi] <= n.T + w) press = presses[pi++];
            }
            if (press is { } pt)
            {
                var (px, py) = Seen(pt);
                res[i] = new Landing(px, py, true, Sq(px - n.X) + Sq(py - n.Y) <= r2, true);
                continue;
            }

            bool hit = false;
            for (double t = n.T - w; t <= n.T + w && !hit; t += 2)
            {
                var (hx, hy) = Seen(t);
                hit = Sq(hx - n.X) + Sq(hy - n.Y) <= r2;
            }

            double from = n.T - before, to = n.T + after;
            if (track[0].T > from || track[^1].T < to)
            {
                res[i] = new Landing(double.NaN, double.NaN, false, hit, false);
                continue;
            }
            int steps = (int)((to - from) / 2) + 1;
            for (int k = 0; k < steps + 6; k++) pos[k] = Seen(from - 6 + 2 * k);
            int kMin = 3;
            double vMin = double.MaxValue, vMax = 0;
            for (int k = 3; k < steps + 3; k++)
            {
                double v = Math.Sqrt(Sq(pos[k + 3].X - pos[k - 3].X) + Sq(pos[k + 3].Y - pos[k - 3].Y)) / 12;
                if (v < vMin)
                {
                    vMin = v;
                    kMin = k;
                }
                vMax = Math.Max(vMax, v);
            }
            // slowest at the very edge of the window and still fast there: the cursor had not arrived (or already left)
            bool edge = kMin - 3 < 4 || steps + 2 - kMin < 4;
            bool ok = !edge || vMin < 0.25 * vMax;
            res[i] = new Landing(pos[kMin].X, pos[kMin].Y, ok, hit, false);
        }
        return res;
    }

    /// <summary>
    /// A jump the analysis can use: consecutive notes of a run, both counted, at most <paramref name="maxGap"/> ms and at
    /// least <paramref name="minDist"/> osu px apart, and not a slider's body (head to end is followed, not jumped).
    /// </summary>
    public static bool IsJump(AimNote a, AimNote b, double minDist = MinJump, double maxGap = MaxGap) =>
        a.Run == b.Run && a.Counted && b.Counted && !b.Follow && b.T - a.T <= maxGap && Math.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y)) >= minDist;

    /// <summary>Consecutive notes of a run, both landed: the jump the notes asked for against the jump the cursor made.</summary>
    public static List<SnapTrial> SnapTrials(IReadOnlyList<AimNote> notes, Landing[] land, Func<double, double, bool>? atEdge = null,
                                             double minDist = MinJump, double maxGap = MaxGap)
    {
        var trials = new List<SnapTrial>();
        for (int i = 1; i < notes.Count; i++)
        {
            var a = notes[i - 1];
            var b = notes[i];
            if (a.Run != b.Run || !a.Counted || !b.Counted || b.Follow || !land[i - 1].Ok || !land[i].Ok || b.T - a.T > maxGap) continue;
            double tx = b.X - a.X, ty = b.Y - a.Y, d = Math.Sqrt(tx * tx + ty * ty);
            if (d < minDist) continue;
            bool edge = atEdge != null && (atEdge(land[i].X, land[i].Y) || atEdge(land[i - 1].X, land[i - 1].Y));
            trials.Add(new SnapTrial(Math.Atan2(ty, tx) * 180 / Math.PI, d, tx, ty,
                                     land[i].X - land[i - 1].X, land[i].Y - land[i - 1].Y, edge));
        }
        return trials;
    }

    /// <summary>The same jumps as Fitts' law trials (one round): landing spread along the jump, the note interval as time.</summary>
    public static List<Trial> FittsTrials(IReadOnlyList<AimNote> notes, Landing[] land, double radius, int round)
    {
        var trials = new List<Trial>();
        for (int i = 1; i < notes.Count; i++)
        {
            var a = notes[i - 1];
            var b = notes[i];
            if (a.Run != b.Run || b.Round != round || !a.Counted || !b.Counted || b.Follow || !land[i - 1].Ok || !land[i].Ok) continue;
            trials.Add(new Trial(a.X, a.Y, b.X, b.Y, radius, land[i].X, land[i].Y, land[i - 1].X, land[i - 1].Y, (b.T - a.T) / 1000));
        }
        return trials;
    }

    // ------------------------------------------------------------------------------------------ what to play

    /// <summary>
    /// Runs (lists of x, y, map time) per round onto the test clock: a lead-in, the runs one after another with a pause
    /// that lets the next run's first circle fade in, a break between rounds (the area changes there).
    /// </summary>
    public static PlaySet Build(string title, IReadOnlyList<IReadOnlyList<IReadOnlyList<(double X, double Y, double T)>>> rounds,
                                double cs, double ar, double od, double rate, bool warmUp)
    {
        double preempt = Osu.Preempt(ar) / rate;
        var notes = new List<AimNote>();
        var starts = new double[rounds.Count];
        double t = 0;
        int run = 0, color = 0;
        for (int r = 0; r < rounds.Count; r++)
        {
            starts[r] = t;
            t += (r == 0 ? 1000 : 2200) + preempt;
            for (int k = 0; k < rounds[r].Count; k++)
            {
                var src = rounds[r][k];
                double t0 = src[0].T;
                for (int j = 0; j < src.Count; j++)
                    notes.Add(new AimNote(t + (src[j].T - t0) / rate, src[j].X, src[j].Y, run, r, !(warmUp && k == 0), j + 1, color));
                t = notes[^1].T + preempt + 350;
                run++;
                color = (color + 1) % 4;
            }
            t = notes.Count > 0 ? notes[^1].T + 600 : t;
        }
        return new PlaySet(title, cs, ar, od, notes, starts, (notes.Count > 0 ? notes[^1].T : t) + 800, null, rate);
    }

    /// <summary>
    /// nib's own jumps: 8 directions x 3 distances, shuffled, chained into runs of up to 8 at 1/2 of 180 bpm. A run
    /// starts where its first jump fits; jumps longer than the playfield allows are left out.
    /// </summary>
    public static List<List<(double X, double Y, double T)>> NibJumps(int jumps, int seed, double cs = 4, double interval = 1000.0 / 6)
    {
        var rng = new Random(seed);
        double m = Osu.Radius(cs) + 4;
        double[] dists = [180, 260, 340];
        var bag = new List<(double Dx, double Dy)>();
        bool Inside(double x, double y) => x >= m && x <= 512 - m && y >= m && y <= 384 - m;
        var runs = new List<List<(double, double, double)>>();
        int made = 0, guard = 0;
        while (made < jumps && guard++ < 10000)
        {
            if (bag.Count == 0)
            {
                for (int a = 0; a < 8; a++)
                    foreach (var d in dists)
                        bag.Add((Math.Cos(a * Math.PI / 4) * d, Math.Sin(a * Math.PI / 4) * d));
                for (int i = bag.Count - 1; i > 0; i--)
                {
                    int k = rng.Next(i + 1);
                    (bag[i], bag[k]) = (bag[k], bag[i]);
                }
            }
            // where the next jump can start: inside, and inside again after the jump
            var (dx0, dy0) = bag[0];
            double x0 = Math.Max(m, m - dx0), x1 = Math.Min(512 - m, 512 - m - dx0);
            double y0 = Math.Max(m, m - dy0), y1 = Math.Min(384 - m, 384 - m - dy0);
            if (x1 <= x0 || y1 <= y0)
            {
                bag.RemoveAt(0);  // longer than the playfield
                continue;
            }
            double x = x0 + (0.15 + 0.7 * rng.NextDouble()) * (x1 - x0), y = y0 + (0.15 + 0.7 * rng.NextDouble()) * (y1 - y0);
            var r = new List<(double, double, double)> { (x, y, 0) };
            while (r.Count <= 8 && made < jumps && bag.Count > 0)
            {
                int pick = bag.FindIndex(v => Inside(x + v.Dx, y + v.Dy));
                if (pick < 0) break;
                x += bag[pick].Dx;
                y += bag[pick].Dy;
                bag.RemoveAt(pick);
                r.Add((x, y, (r.Count) * interval));
                made++;
            }
            runs.Add(r);
        }
        return runs;
    }

    /// <summary>About <paramref name="jumps"/> jumps of the map, runs taken evenly from start to end.</summary>
    public static List<List<HitObject>> Pick(List<List<HitObject>> runs, int jumps)
    {
        int total = runs.Sum(r => r.Count - 1);
        if (total <= jumps) return runs;
        var picked = new List<List<HitObject>>();
        double step = (double)total / jumps, acc = 0;
        int got = 0;
        foreach (var r in runs)
        {
            acc += r.Count - 1;
            if (acc / step >= got + (r.Count - 1) / 2.0 && got < jumps)
            {
                picked.Add(r);
                got += r.Count - 1;
            }
        }
        return picked;
    }

    /// <summary>The runs dealt into <paramref name="rounds"/> rounds of similar difficulty, each in map order (runs repeat when the map is short).</summary>
    public static List<List<HitObject>>[] Deal(List<List<HitObject>> runs, int rounds, int jumpsPerRound)
    {
        var buckets = Enumerable.Range(0, rounds).Select(_ => new List<List<HitObject>>()).ToArray();
        if (runs.Count == 0) return buckets;
        var order = runs.OrderBy(r => r.Zip(r.Skip(1), (a, b) => Math.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y)) / Math.Max(1, b.T - a.T)).Average()).ToList();
        int i = 0, guard = 0;
        bool forward = true;
        int Jumps(List<List<HitObject>> b) => b.Sum(r => r.Count - 1);
        while (buckets.Any(b => Jumps(b) < jumpsPerRound) && guard++ < 100000)
        {
            for (int k = 0; k < rounds; k++)
            {
                var b = buckets[forward ? k : rounds - 1 - k];
                if (Jumps(b) >= jumpsPerRound) continue;
                b.Add(order[i % order.Count]);
                i++;
            }
            forward = !forward;
        }
        foreach (var b in buckets) b.Sort((x, y) => x[0].T.CompareTo(y[0].T));
        return buckets;
    }

    public static IReadOnlyList<(double X, double Y, double T)> Points(List<HitObject> run) => run.Select(o => (o.X, o.Y, o.T)).ToList();

    // ------------------------------------------------------------------------------------------ simulated hand

    /// <summary>
    /// A simulated hand for the self test: lands every jump scaled by gx / gy and turned by <paramref name="rotDeg"/>, with
    /// some scatter, arriving a little early or late; between notes it moves on minimum-jerk paths. On a whole map it
    /// follows each slider's ball (sliding from its head's landing onto the ball, so it lets go at the end) and circles
    /// the spinners. After a pause, a spinner or a slider it starts again from the note. Osu px at a test time.
    /// </summary>
    public static Func<double, (double X, double Y)> SimulatedHand(PlaySet set, Random rng, double gx, double gy, double rotDeg)
    {
        double G() => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
        var notes = set.Notes;
        int n = notes.Count;
        var lx = new double[n];
        var ly = new double[n];
        var at = new double[n];
        double th = rotDeg * Math.PI / 180, c = Math.Cos(th), s = Math.Sin(th);
        for (int i = 0; i < n; i++)
        {
            var nt = notes[i];
            if (nt.Follow)
            {
                // it followed the ball: it ends where the ball stops
                lx[i] = nt.X + G() * 2;
                ly[i] = nt.Y + G() * 2;
            }
            else if (i == 0 || notes[i - 1].Run != nt.Run || nt.T - notes[i - 1].T > MaxGap)
            {
                lx[i] = nt.X + G() * 3;
                ly[i] = nt.Y + G() * 3;
            }
            else
            {
                double tx = (nt.X - notes[i - 1].X) * gx, ty = (nt.Y - notes[i - 1].Y) * gy, len = Math.Sqrt(tx * tx + ty * ty);
                lx[i] = lx[i - 1] + c * tx - s * ty + G() * len * 0.04;
                ly[i] = ly[i - 1] + s * tx + c * ty + G() * len * 0.04;
            }
            at[i] = nt.Follow ? nt.T : nt.T + G() * 8;
            if (i > 0) at[i] = Math.Max(at[i], at[i - 1] + 1);  // dense streams: arrivals stay in order
        }
        var spinners = set.Objects?.Where(o => o.IsSpinner).ToArray() ?? [];
        static double Jerk(double k) => k <= 0 ? 0 : k >= 1 ? 1 : k * k * k * (10 - 15 * k + 6 * k * k);
        return t =>
        {
            foreach (var sp in spinners)
                if (t >= sp.T && t <= sp.End)
                {
                    double a = (t - sp.T) / 1000 * 2 * Math.PI * 6;  // 6 turns a second
                    return (sp.X + 70 * Math.Cos(a), sp.Y + 70 * Math.Sin(a));
                }
            int i = Array.BinarySearch(at, t);
            if (i < 0) i = ~i - 1;  // last arrival at or before t
            if (i < 0) i = -1;
            int next = i + 1;
            if (next >= n) return (lx[n - 1], ly[n - 1]);
            if (i >= 0 && notes[next].Follow && notes[next].Obj == notes[i].Obj && set.Objects is { } objs)
            {
                // on the slider: with the ball, its offset going from the head's landing to the end's
                var (bx, by) = objs[notes[next].Obj].BallAt(t);
                double f = Jerk((t - at[i]) / Math.Max(1, at[next] - at[i]));
                return (bx + (lx[i] - notes[i].X) * (1 - f) + (lx[next] - notes[next].X) * f,
                        by + (ly[i] - notes[i].Y) * (1 - f) + (ly[next] - notes[next].Y) * f);
            }
            double fx = i >= 0 ? lx[i] : 256, fy = i >= 0 ? ly[i] : 192;
            // inside a run: straight from the last landing to the next; before a run: rest, then 350 ms to its first circle
            double start = i >= 0 && notes[i].Run == notes[next].Run ? at[i] : at[next] - 350;
            double k = Jerk((t - start) / Math.Max(1, at[next] - start));
            return (fx + (lx[next] - fx) * k, fy + (ly[next] - fy) * k);
        };
    }

    private static double Sq(double v) => v * v;
}
