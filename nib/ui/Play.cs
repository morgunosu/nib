namespace Nib;

/// <summary>
/// A slider's path in osu px: the polyline osu! turns the curve into, cut or stretched to the length the map gives
/// (osu!stable's rules: a longer curve is cut, a shorter one goes on straight along its last piece).
/// </summary>
public sealed class SliderPath
{
    private readonly double[] xs, ys, cum;

    private SliderPath(List<(double X, double Y)> pts)
    {
        int n = Math.Max(1, pts.Count);
        xs = new double[n];
        ys = new double[n];
        cum = new double[n];
        for (int i = 0; i < pts.Count; i++)
        {
            (xs[i], ys[i]) = pts[i];
            if (i > 0) cum[i] = cum[i - 1] + Math.Sqrt(Sq(xs[i] - xs[i - 1]) + Sq(ys[i] - ys[i - 1]));
        }
    }

    public int Count => xs.Length;
    public double Length => cum[^1];
    public (double X, double Y) Point(int i) => (xs[i], ys[i]);
    public double DistanceAt(int i) => cum[i];
    public (double X, double Y) Start => (xs[0], ys[0]);
    public (double X, double Y) End => (xs[^1], ys[^1]);

    /// <summary>The point <paramref name="d"/> osu px along the path (clamped to its ends).</summary>
    public (double X, double Y) At(double d)
    {
        if (!(d > 0) || xs.Length == 1) return (xs[0], ys[0]);
        if (d >= cum[^1]) return (xs[^1], ys[^1]);
        int lo = 0, hi = cum.Length - 1;  // cum[lo] <= d < cum[hi]
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (cum[mid] <= d) lo = mid;
            else hi = mid;
        }
        double seg = cum[hi] - cum[lo], k = seg > 0 ? (d - cum[lo]) / seg : 0;
        return (xs[lo] + (xs[hi] - xs[lo]) * k, ys[lo] + (ys[hi] - ys[lo]) * k);
    }

    /// <summary>The direction of the path at its start (<paramref name="atEnd"/> false) or its end, a unit vector.</summary>
    public (double X, double Y) Direction(bool atEnd)
    {
        int n = xs.Length;
        for (int k = 1; k < n; k++)
        {
            int a = atEnd ? n - 1 - k : k - 1, b = atEnd ? n - k : k;
            double dx = xs[b] - xs[a], dy = ys[b] - ys[a], len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 1e-6) return (dx / len, dy / len);
        }
        return (1, 0);
    }

    /// <summary>The same path moved by (dx, dy): a stacked slider.</summary>
    public SliderPath Shifted(double dx, double dy)
    {
        var pts = new List<(double, double)>(xs.Length);
        for (int i = 0; i < xs.Length; i++) pts.Add((xs[i] + dx, ys[i] + dy));
        return new SliderPath(pts);
    }

    /// <summary>
    /// The path of a slider: the control points (head first) as osu!stable reads the curve type, then fitted to
    /// <paramref name="length"/> osu px (0 or less: the curve's own length).
    /// </summary>
    public static SliderPath Of(char kind, IReadOnlyList<(double X, double Y)> points, double length)
    {
        var pts = Curve.Approximate(kind, points);
        if (pts.Count == 0) pts.Add(points.Count > 0 ? points[0] : (0, 0));
        if (length > 0) Fit(pts, length);
        return new SliderPath(pts);
    }

    /// <summary>Cuts the polyline at <paramref name="length"/>, or makes its last piece longer to reach it.</summary>
    private static void Fit(List<(double X, double Y)> pts, double length)
    {
        if (pts.Count < 2) return;
        var cum = new double[pts.Count];
        for (int i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + Dist(pts[i - 1], pts[i]);
        double total = cum[^1];
        if (Math.Abs(total - length) < 1e-9) return;
        // stable: a path whose last two points are the same is not made longer
        if (length > total && Dist(pts[^1], pts[^2]) < 1e-9) return;
        int last = pts.Count - 1;
        while (last > 1 && cum[last - 1] >= length) last--;  // drop whole pieces past the length
        pts.RemoveRange(last + 1, pts.Count - last - 1);
        // the last piece's direction; a zero-length piece takes the one before it
        int from = last - 1;
        while (from > 0 && Dist(pts[from], pts[last]) < 1e-9) from--;
        double dx = pts[last].X - pts[from].X, dy = pts[last].Y - pts[from].Y, d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1e-9) return;
        double rest = length - cum[from];
        pts[last] = (pts[from].X + dx / d * rest, pts[from].Y + dy / d * rest);
        if (from < last - 1) pts.RemoveRange(from + 1, last - from - 1);
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Sq(a.X - b.X) + Sq(a.Y - b.Y));
    private static double Sq(double v) => v * v;
}

/// <summary>
/// osu!'s slider curves as polylines (osu px): L straight pieces, P the circle through three points, B bezier pieces
/// (a point given twice ends one piece and starts the next), C catmull-rom. osu!stable's rules for what a type means:
/// P with other than 3 points is a bezier, P through 3 points on a line is straight.
/// </summary>
public static class Curve
{
    /// <summary>How far a bezier piece may stray from its polyline before it is split (osu px, as osu! does).</summary>
    public const double BezierTolerance = 0.25;
    /// <summary>How far an arc may stray from its chords (osu px).</summary>
    public const double ArcTolerance = 0.1;
    /// <summary>Points per catmull piece.</summary>
    public const int CatmullDetail = 50;

    public static List<(double X, double Y)> Approximate(char kind, IReadOnlyList<(double X, double Y)> points)
    {
        var res = new List<(double X, double Y)>();
        if (points.Count == 0) return res;
        if (points.Count == 1)
        {
            res.Add(points[0]);
            return res;
        }
        kind = char.ToUpperInvariant(kind);
        if (kind == 'P')
        {
            if (points.Count != 3) kind = 'B';
            else if (Collinear(points[0], points[1], points[2])) kind = 'L';
            else if (Arc(points[0], points[1], points[2]) is { } arc) return arc;
            else kind = 'B';
        }
        if (kind == 'C')
        {
            Catmull(points, res);
            return res;
        }
        if (kind == 'L')
        {
            foreach (var p in points) res.Add(p);
            return res;
        }
        // bezier: pieces split where a point repeats (a red anchor); the last point never starts a piece
        int start = 0;
        for (int i = 1; i < points.Count; i++)
        {
            bool split = i < points.Count - 1 && Same(points[i], points[i - 1]);
            if (!split && i < points.Count - 1) continue;
            int end = split ? i - 1 : i;
            AddPiece(points, start, end, res);
            start = split ? i : end;
        }
        return res;
    }

    private static void AddPiece(IReadOnlyList<(double X, double Y)> points, int from, int to, List<(double X, double Y)> res)
    {
        int n = to - from + 1;
        if (n <= 0) return;
        var c = new (double X, double Y)[n];
        for (int i = 0; i < n; i++) c[i] = points[from + i];
        if (res.Count == 0 || !Same(res[^1], c[0])) res.Add(c[0]);
        if (n == 1) return;
        if (n == 2)
        {
            res.Add(c[1]);
            return;
        }
        Bezier(c, res, 0);
    }

    /// <summary>Adds the bezier's points after its first one: split in halves (de Casteljau) until each half is flat.</summary>
    private static void Bezier((double X, double Y)[] c, List<(double X, double Y)> res, int depth)
    {
        if (depth >= 20 || Flat(c))
        {
            // a flat piece: its polygon is the curve within tolerance; add the curve's points at the polygon's points
            int n = c.Length;
            for (int i = 1; i < n; i++)
            {
                double t = (double)i / (n - 1);
                res.Add(Point(c, t));
            }
            return;
        }
        var (left, right) = Split(c);
        Bezier(left, res, depth + 1);
        Bezier(right, res, depth + 1);
    }

    private static bool Flat((double X, double Y)[] c)
    {
        double limit = 4 * BezierTolerance * BezierTolerance;
        for (int i = 1; i < c.Length - 1; i++)
        {
            double dx = c[i - 1].X - 2 * c[i].X + c[i + 1].X, dy = c[i - 1].Y - 2 * c[i].Y + c[i + 1].Y;
            if (dx * dx + dy * dy > limit) return false;
        }
        return true;
    }

    private static ((double X, double Y)[] Left, (double X, double Y)[] Right) Split((double X, double Y)[] c)
    {
        int n = c.Length;
        var work = ((double X, double Y)[])c.Clone();
        var left = new (double X, double Y)[n];
        var right = new (double X, double Y)[n];
        for (int level = 0; level < n; level++)
        {
            left[level] = work[0];
            right[n - 1 - level] = work[n - 1 - level];
            for (int i = 0; i < n - 1 - level; i++) work[i] = ((work[i].X + work[i + 1].X) / 2, (work[i].Y + work[i + 1].Y) / 2);
        }
        return (left, right);
    }

    /// <summary>The bezier's point at <paramref name="t"/> (de Casteljau).</summary>
    public static (double X, double Y) Point(IReadOnlyList<(double X, double Y)> c, double t)
    {
        int n = c.Count;
        Span<double> x = n <= 64 ? stackalloc double[n] : new double[n];
        Span<double> y = n <= 64 ? stackalloc double[n] : new double[n];
        for (int i = 0; i < n; i++) (x[i], y[i]) = c[i];
        for (int level = n - 1; level > 0; level--)
            for (int i = 0; i < level; i++)
            {
                x[i] += (x[i + 1] - x[i]) * t;
                y[i] += (y[i + 1] - y[i]) * t;
            }
        return (x[0], y[0]);
    }

    /// <summary>The arc from a through b to c, or null when the three points give no usable circle.</summary>
    public static List<(double X, double Y)>? Arc((double X, double Y) a, (double X, double Y) b, (double X, double Y) c)
    {
        double d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        if (Math.Abs(d) < 1e-9) return null;
        double aa = a.X * a.X + a.Y * a.Y, bb = b.X * b.X + b.Y * b.Y, cc = c.X * c.X + c.Y * c.Y;
        double cx = (aa * (b.Y - c.Y) + bb * (c.Y - a.Y) + cc * (a.Y - b.Y)) / d;
        double cy = (aa * (c.X - b.X) + bb * (a.X - c.X) + cc * (b.X - a.X)) / d;
        double r = Math.Sqrt((a.X - cx) * (a.X - cx) + (a.Y - cy) * (a.Y - cy));
        if (!double.IsFinite(r) || r <= 0) return null;
        double start = Math.Atan2(a.Y - cy, a.X - cx), end = Math.Atan2(c.Y - cy, c.X - cx);
        while (end < start) end += 2 * Math.PI;
        while (end - start >= 2 * Math.PI) end -= 2 * Math.PI;
        double range = end - start, dir = 1;
        // counter-clockwise (in angle) from a to c, unless b lies on the other side of the chord a-c
        double ox = c.Y - a.Y, oy = -(c.X - a.X);
        if (ox * (b.X - a.X) + oy * (b.Y - a.Y) < 0)
        {
            dir = -1;
            range = 2 * Math.PI - range;
        }
        int pieces = 2 * r <= ArcTolerance ? 1 : Math.Max(1, (int)Math.Ceiling(range / (2 * Math.Acos(1 - ArcTolerance / r))));
        if (pieces > 10000) return null;  // a near-straight "circle" thousands of px wide
        var res = new List<(double X, double Y)>(pieces + 1);
        for (int i = 0; i <= pieces; i++)
        {
            double th = start + dir * range * i / pieces;
            res.Add((cx + r * Math.Cos(th), cy + r * Math.Sin(th)));
        }
        return res;
    }

    private static void Catmull(IReadOnlyList<(double X, double Y)> p, List<(double X, double Y)> res)
    {
        int n = p.Count;
        for (int i = 0; i < n - 1; i++)
        {
            (double X, double Y) v1 = i > 0 ? p[i - 1] : p[i];
            (double X, double Y) v2 = p[i];
            (double X, double Y) v3 = i < n - 1 ? p[i + 1] : (2 * v2.X - v1.X, 2 * v2.Y - v1.Y);
            (double X, double Y) v4 = i < n - 2 ? p[i + 2] : (2 * v3.X - v2.X, 2 * v3.Y - v2.Y);
            for (int k = i == 0 ? 0 : 1; k <= CatmullDetail; k++)
            {
                double t = (double)k / CatmullDetail, t2 = t * t, t3 = t2 * t;
                res.Add((0.5 * (2 * v2.X + (-v1.X + v3.X) * t + (2 * v1.X - 5 * v2.X + 4 * v3.X - v4.X) * t2 + (-v1.X + 3 * v2.X - 3 * v3.X + v4.X) * t3),
                         0.5 * (2 * v2.Y + (-v1.Y + v3.Y) * t + (2 * v1.Y - 5 * v2.Y + 4 * v3.Y - v4.Y) * t2 + (-v1.Y + 3 * v2.Y - 3 * v3.Y + v4.Y) * t3)));
            }
        }
    }

    private static bool Collinear((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        Math.Abs((b.Y - a.Y) * (c.X - a.X) - (b.X - a.X) * (c.Y - a.Y)) < 1e-3;

    private static bool Same((double X, double Y) a, (double X, double Y) b) => a.X == b.X && a.Y == b.Y;
}

public enum ObjectKind { Circle, Slider, Spinner }

/// <summary>A moment of a slider that osu! judges while the ball runs: a tick, a repeat (the ball turns) or the tail.</summary>
public enum SliderEventKind { Tick, Repeat, Tail }

public readonly record struct SliderEvent(double T, double X, double Y, SliderEventKind Kind, int Span);

/// <summary>
/// A hit object as the lab plays it: on the test clock (ms, speed applied), stacked like osu! does in osu px, with its
/// combo number and colour. Sliders carry their path, how often the ball runs it and the moments osu! judges.
/// </summary>
public sealed class PlayObject
{
    public ObjectKind Kind;
    /// <summary>Hit time and end time on the test clock (the same for a circle).</summary>
    public double T, End;
    public double X, Y, EndX, EndY;
    public int Number = 1, Color, Note = -1;
    // sliders
    public SliderPath? Path;
    public int Spans = 1;
    public double SpanDuration;
    /// <summary>Distances along the path of the ticks of one run (osu px), and every tick / repeat / tail in time order.</summary>
    public double[] TickDistances = [];
    public SliderEvent[] Events = [];
    // spinners
    public double SpinsNeeded;

    public bool IsSlider => Kind == ObjectKind.Slider;
    public bool IsSpinner => Kind == ObjectKind.Spinner;

    /// <summary>Where the slider ball is at test time <paramref name="t"/> (the head before, the end after).</summary>
    public (double X, double Y) BallAt(double t)
    {
        if (Path == null || SpanDuration <= 0) return t <= T ? (X, Y) : (EndX, EndY);
        if (t <= T) return Path.Start;
        if (t >= End) return (EndX, EndY);
        double p = (t - T) / SpanDuration;
        int span = Math.Min(Spans - 1, (int)p);
        double f = p - span;
        if ((span & 1) == 1) f = 1 - f;
        return Path.At(f * Path.Length);
    }

    /// <summary>Which run of the path the ball is on at <paramref name="t"/> (0 before the slider).</summary>
    public int SpanAt(double t) => Path == null || SpanDuration <= 0 || t <= T ? 0 : Math.Min(Spans - 1, (int)((t - T) / SpanDuration));
}

/// <summary>
/// A whole map as osu! plays it, for the lab: every circle, slider and spinner in the map's own rhythm with its AR, CS
/// and OD, stacked like osu!stable stacks them. The notes for the aim analysis are the circles, the slider heads and the
/// slider ends: the jump after a slider starts where its ball stopped, the slider body itself is no jump (a note with
/// <see cref="AimNote.Follow"/>), spinners split the chain.
/// </summary>
public static class MapPlay
{
    public const double LeadIn = 1000, Outro = 800, StackDistance = 3, TailLeniency = 36;

    public static PlaySet Build(Beatmap b, double rate, string title, double? ar = null, double? od = null)
    {
        rate = rate > 0 ? rate : 1;
        // Difficulty overrides belong to this run. The library also uses the original map for analysis.
        double approach = ar ?? b.AR, difficulty = od ?? b.OD;
        double preemptMap = Osu.Preempt(approach), radius = Osu.Radius(b.CS);
        var src = b.Objects.Where(o => o.Circle || o.Slider || o.Spinner).ToList();
        var raw = new List<Raw>(src.Count);
        foreach (var o in src)
        {
            var r = new Raw { Src = o, T = o.T, End = o.T, X = o.X, Y = o.Y, EX = o.X, EY = o.Y };
            if (o.Slider && o.Curve is { } c)
            {
                r.Kind = ObjectKind.Slider;
                r.Path = SliderPath.Of(c.Kind, c.Points, c.Length);
                double length = r.Path.Length, velocity = b.SliderVelocity(o.T);
                r.Spans = c.Slides;
                r.Velocity = velocity;
                r.SpanMs = length / velocity;
                r.End = o.T + r.Spans * r.SpanMs;
                (r.EX, r.EY) = (r.Spans & 1) == 1 ? r.Path.End : r.Path.Start;
                r.TailX = r.Path.End.X;
                r.TailY = r.Path.End.Y;
                // ticks: every 100 px x multiplier x velocity / tick rate along a run, none within 10 ms of its end
                double sv = b.VelocityMultiplierAt(o.T);
                double tickDist = 100 * b.SliderMultiplier * sv / b.SliderTickRate * (b.FormatVersion < 8 ? 1 / sv : 1);
                var ticks = new List<double>();
                if (tickDist > 0 && double.IsFinite(tickDist))
                    for (double d = tickDist; d < length - velocity * 10 && ticks.Count < 4096; d += tickDist) ticks.Add(d);
                r.Ticks = ticks.ToArray();
            }
            else if (o.Spinner)
            {
                r.Kind = ObjectKind.Spinner;
                r.X = r.EX = 256;
                r.Y = r.EY = 192;
                r.End = Math.Max(o.T, double.IsFinite(o.SpinEnd) ? o.SpinEnd : o.T);
            }
            raw.Add(r);
        }
        if (b.FormatVersion >= 6) Stack(raw, preemptMap * b.StackLeniency);
        else StackOld(raw, preemptMap * b.StackLeniency);
        Combos(raw, b.FormatVersion);

        // onto the test clock: a lead-in that lets the first object fade in, the speed applied
        double preempt = preemptMap / rate, t0 = raw.Count > 0 ? raw[0].T : 0, lead = LeadIn + preempt;
        double Clock(double t) => lead + (t - t0) / rate;
        var objects = new List<PlayObject>(raw.Count);
        var notes = new List<AimNote>();
        int run = 0;
        foreach (var r in raw)
        {
            double off = -r.Stack * radius / 10;  // osu! moves stacked objects up and left, a tenth of the radius per level
            var po = new PlayObject
            {
                Kind = r.Kind, T = Clock(r.T), End = Clock(r.End), X = r.X + off, Y = r.Y + off, EndX = r.EX + off, EndY = r.EY + off,
                Number = r.Number, Color = r.Color,
            };
            if (r.Kind == ObjectKind.Spinner)
            {
                (po.X, po.Y, po.EndX, po.EndY) = (256, 192, 256, 192);
                po.SpinsNeeded = Math.Max(1, (int)((r.End - r.T) / 1000 * DifficultyRange(difficulty, 1.5, 2.5, 3.75)));
                objects.Add(po);
                run++;  // no jump into or out of a spinner
                continue;
            }
            po.Note = notes.Count;
            notes.Add(new AimNote(po.T, po.X, po.Y, run, Number: po.Number, Color: po.Color, Obj: objects.Count));
            if (r.Kind == ObjectKind.Slider && r.Path != null)
            {
                po.Path = r.Path.Shifted(off, off);
                po.Spans = r.Spans;
                po.SpanDuration = r.SpanMs / rate;
                po.TickDistances = r.Ticks;
                po.Events = Events(po, r.Ticks, TailLeniency / rate);
                notes.Add(new AimNote(po.End, po.EndX, po.EndY, run, Number: po.Number, Color: po.Color, Follow: true, Obj: objects.Count));
            }
            objects.Add(po);
        }
        double end = objects.Count > 0 ? objects.Max(o => o.End) + Outro : lead + Outro;
        return new PlaySet(title, b.CS, approach, difficulty, notes, [0], end, objects, rate);
    }

    /// <summary>A slider's judged moments: the ticks of every run (in the run's direction), the repeats, the tail 36 ms early.</summary>
    private static SliderEvent[] Events(PlayObject o, double[] ticks, double tailLeniency)
    {
        var list = new List<SliderEvent>();
        var path = o.Path!;
        double len = path.Length;
        for (int span = 0; span < o.Spans; span++)
        {
            double spanStart = o.T + span * o.SpanDuration;
            bool back = (span & 1) == 1;
            foreach (var d in ticks)
            {
                double along = back ? len - d : d;
                var (x, y) = path.At(along);
                list.Add(new SliderEvent(spanStart + d / len * o.SpanDuration, x, y, SliderEventKind.Tick, span));
            }
            if (span < o.Spans - 1)
            {
                var (x, y) = back ? path.Start : path.End;
                list.Add(new SliderEvent(spanStart + o.SpanDuration, x, y, SliderEventKind.Repeat, span));
            }
        }
        double tail = Math.Max(o.T + (o.End - o.T) / 2, o.End - tailLeniency);
        var (tx, ty) = o.BallAt(tail);
        list.Add(new SliderEvent(tail, tx, ty, SliderEventKind.Tail, o.Spans - 1));
        list.Sort((a, c) => a.T.CompareTo(c.T));
        return list.ToArray();
    }

    /// <summary>osu!'s difficulty scale: <paramref name="min"/> at 0, <paramref name="mid"/> at 5, <paramref name="max"/> at 10.</summary>
    public static double DifficultyRange(double d, double min, double mid, double max) =>
        d > 5 ? mid + (max - mid) * (d - 5) / 5 : d < 5 ? mid - (mid - min) * (5 - d) / 5 : mid;

    // ------------------------------------------------------------------------------------------ stacking

    private sealed class Raw
    {
        public HitObject Src;
        public ObjectKind Kind;
        public double T, End, X, Y, EX, EY, TailX, TailY, Velocity, SpanMs;
        public int Spans = 1, Stack, Number = 1, Color;
        public SliderPath? Path;
        public double[] Ticks = [];
    }

    private static double Dist(double ax, double ay, double bx, double by) => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    /// <summary>
    /// osu!stable's stacking (maps v6 and newer): objects on the same spot within preempt x stack leniency of each
    /// other pile up and to the left, one level each; circles under the end of a slider go down and to the right.
    /// </summary>
    private static void Stack(List<Raw> o, double threshold)
    {
        for (int i = o.Count - 1; i > 0; i--)
        {
            var top = o[i];
            if (top.Stack != 0 || top.Kind == ObjectKind.Spinner) continue;
            int n = i;
            if (top.Kind == ObjectKind.Circle)
            {
                while (--n >= 0)
                {
                    var below = o[n];
                    if (below.Kind == ObjectKind.Spinner) continue;
                    if (top.T - below.End > threshold) break;
                    if (below.Kind == ObjectKind.Slider && Dist(below.EX, below.EY, top.X, top.Y) < StackDistance)
                    {
                        // circles on a slider's end: they go below it, down and to the right
                        int offset = top.Stack - below.Stack + 1;
                        for (int j = n + 1; j <= i; j++)
                            if (Dist(below.EX, below.EY, o[j].X, o[j].Y) < StackDistance) o[j].Stack -= offset;
                        break;
                    }
                    if (Dist(below.X, below.Y, top.X, top.Y) < StackDistance)
                    {
                        below.Stack = top.Stack + 1;
                        top = below;
                    }
                }
            }
            else
            {
                while (--n >= 0)
                {
                    var below = o[n];
                    if (below.Kind == ObjectKind.Spinner) continue;
                    if (top.T - below.T > threshold) break;
                    if (Dist(below.EX, below.EY, top.X, top.Y) < StackDistance)
                    {
                        below.Stack = top.Stack + 1;
                        top = below;
                    }
                }
            }
        }
    }

    /// <summary>The stacking of maps older than v6.</summary>
    private static void StackOld(List<Raw> o, double threshold)
    {
        for (int i = 0; i < o.Count; i++)
        {
            var cur = o[i];
            if (cur.Stack != 0 && cur.Kind != ObjectKind.Slider) continue;
            double until = cur.End;
            int sliderStack = 0;
            double px = cur.Kind == ObjectKind.Slider ? cur.TailX : cur.X, py = cur.Kind == ObjectKind.Slider ? cur.TailY : cur.Y;
            for (int j = i + 1; j < o.Count; j++)
            {
                if (o[j].T - threshold > until) break;
                if (Dist(o[j].X, o[j].Y, cur.X, cur.Y) < StackDistance)
                {
                    cur.Stack++;
                    until = o[j].T;
                }
                else if (Dist(o[j].X, o[j].Y, px, py) < StackDistance)
                {
                    sliderStack++;
                    o[j].Stack -= sliderStack;
                    until = o[j].T;
                }
            }
        }
    }

    /// <summary>
    /// Combo numbers and colours: a new combo restarts the number and moves to the next colour (plus the skip the map
    /// asks for). A spinner starts no combo itself: the object after it does (old maps always, newer ones when the
    /// spinner is marked so), with the spinner's skip added.
    /// </summary>
    private static void Combos(List<Raw> o, int version)
    {
        int number = 0, colour = -1, carry = 0;
        bool force = true;
        foreach (var r in o)
        {
            if (r.Kind == ObjectKind.Spinner)
            {
                force |= version <= 8 || r.Src.NewCombo;
                carry += r.Src.ComboSkip;
                r.Number = 0;
                r.Color = Math.Max(0, colour);
                continue;
            }
            if (r.Src.NewCombo || force)
            {
                number = 0;
                colour += 1 + r.Src.ComboSkip + carry;
                carry = 0;
            }
            force = false;
            r.Number = ++number;
            r.Color = Math.Max(0, colour);
        }
    }
}
