namespace Nib;

/// <summary>One blind snap: the jump the notes asked for (T) and the jump the cursor made (A), both in screen units.</summary>
public sealed record SnapTrial(double AngleDeg, double DistPx, double Tx, double Ty, double Ax, double Ay, bool AtEdge = false);

/// <summary>
/// What blind snaps say about the area. Gain = how far the hand moved the cursor, relative to what the note asked for,
/// along the jump. 1.08 means 8 % too far: an area 8 % bigger turns that same hand movement into exactly the jump.
/// Rotation: how much the hand's jumps are turned against the notes (degrees, clockwise on screen); adding it to the
/// area's rotation lines the hand up with the screen.
/// </summary>
public sealed record SnapResult(
    double Gain, double GainSe,
    double GainX, double GainY,
    double RotationDeg, double RotationSe,
    double[] DirGain,
    double SpreadPct,
    int Used, int Dropped);

/// <summary>
/// What the lab says about the area after a snap test. Off: the size is off beyond the noise. Size: the size the snaps
/// fit with the aspect kept (null when it fits, or when the tablet has no room left for it). PerAxis: each axis with its
/// own gain (null when the axes agree or it would change nothing). Turned: the rotation that lines the snaps up, with
/// Size's size when there is one (null when not turned beyond the noise).
/// </summary>
public sealed record SnapAdvice(string Verdict, bool Off, Area? Size, Area? PerAxis, Area? Turned);

public static class Snap
{
    public const int Directions = 8;
    public const int MinJumps = 12;

    /// <summary>Along-the-jump ratio of one snap.</summary>
    public static double Ratio(SnapTrial t) => (t.Ax * t.Tx + t.Ay * t.Ty) / (t.Tx * t.Tx + t.Ty * t.Ty);

    /// <summary>
    /// The snaps that say something about the area. Out: a snap that barely moved, went the wrong way or ran into the
    /// screen edge, then outliers against the rest (a slip, a double tap): beyond 4 robust sd of the median.
    /// </summary>
    public static List<SnapTrial> Usable(IReadOnlyList<SnapTrial> all)
    {
        var ok = all.Where(t =>
        {
            if (t.AtEdge) return false;
            double tl = Math.Sqrt(t.Tx * t.Tx + t.Ty * t.Ty);
            if (tl < 1) return false;
            double r = Ratio(t);
            double perp = Math.Abs(t.Ax * t.Ty - t.Ay * t.Tx) / tl;
            return r is > 0.4 and < 2.0 && perp < 0.6 * tl;
        }).ToList();
        if (ok.Count >= 6)
        {
            var rs = ok.Select(Ratio).ToList();
            double med = Median(rs), mad = Median(rs.Select(r => Math.Abs(r - med)).ToList()) * 1.4826;
            if (mad > 1e-6) ok = ok.Where(t => Math.Abs(Ratio(t) - med) <= 4 * mad).ToList();
        }
        return ok;
    }

    public static SnapResult Analyze(IReadOnlyList<SnapTrial> all)
    {
        var ok = Usable(all);
        int dropped = all.Count - ok.Count;
        if (ok.Count < 4)
            return new SnapResult(1, 0, 1, 1, 0, 0, Enumerable.Repeat(double.NaN, Directions).ToArray(), 0, ok.Count, dropped);

        // The fit and all 300 bootstrap samples sort the same number of ratios.
        var ratios = new double[ok.Count];
        var (gain, gx, gy, rot) = Fit(ok, ratios);

        // standard errors: bootstrap (fixed seed, the same data gives the same numbers)
        var rng = new Random(9241);
        var gains = new List<double>(300);
        var rots = new List<double>(300);
        var sample = new List<SnapTrial>(ok.Count);
        for (int b = 0; b < 300; b++)
        {
            sample.Clear();
            for (int i = 0; i < ok.Count; i++) sample.Add(ok[rng.Next(ok.Count)]);
            var (g, _, _, r) = Fit(sample, ratios);
            gains.Add(g);
            rots.Add(r);
        }

        var dir = new double[Directions];
        for (int d = 0; d < Directions; d++)
        {
            var inDir = ok.Where(t => DirIndex(t.AngleDeg) == d).Select(Ratio).ToList();
            dir[d] = inDir.Count > 0 ? Median(inDir) : double.NaN;
        }
        var spread = Sd(ok.Select(Ratio).ToList()) * 100;
        return new SnapResult(gain, Sd(gains), gx, gy, rot, Sd(rots), dir, spread, ok.Count, dropped);
    }

    public static int DirIndex(double angleDeg) => (int)Math.Round(((angleDeg % 360) + 360) % 360 / (360.0 / Directions)) % Directions;

    /// <summary>
    /// Gain = trimmed mean of the per-snap ratios. Axes and rotation from the least-squares 2x2 map A ≈ M T:
    /// rotation = the rotation closest to M, axis gains = the diagonal of M with that rotation taken out.
    /// </summary>
    private static (double Gain, double GainX, double GainY, double RotDeg) Fit(List<SnapTrial> ts, double[] ratios)
    {
        double sxx = 0, sxy = 0, syy = 0, axtx = 0, axty = 0, aytx = 0, ayty = 0;
        int i = 0;
        foreach (var t in ts)
        {
            ratios[i++] = Ratio(t);
            sxx += t.Tx * t.Tx;
            sxy += t.Tx * t.Ty;
            syy += t.Ty * t.Ty;
            axtx += t.Ax * t.Tx;
            axty += t.Ax * t.Ty;
            aytx += t.Ay * t.Tx;
            ayty += t.Ay * t.Ty;
        }
        Array.Sort(ratios);
        int cut = ratios.Length / 10;
        double sum = 0;
        for (int k = cut; k < ratios.Length - cut; k++) sum += ratios[k];
        double gain = sum / (ratios.Length - 2 * cut);
        return Matrix(sxx, sxy, syy, axtx, axty, aytx, ayty) is { } m ? (gain, m.GainX, m.GainY, m.RotDeg) : (gain, gain, gain, 0);
    }

    /// <summary>
    /// Axis gains and rotation from the sums of the least-squares 2x2 map A ≈ M T (sums over the snaps of t t^T and
    /// a t^T): rotation = the rotation closest to M, axis gains = the diagonal of M with that rotation taken out.
    /// Null when the jumps all point one way.
    /// </summary>
    public static (double GainX, double GainY, double RotDeg)? Matrix(double sxx, double sxy, double syy,
                                                                      double axtx, double axty, double aytx, double ayty)
    {
        double det = sxx * syy - sxy * sxy;
        if (Math.Abs(det) < 1e-9) return null;
        // M = (sum a t^T)(sum t t^T)^-1
        double i00 = syy / det, i01 = -sxy / det, i11 = sxx / det;
        double m00 = axtx * i00 + axty * i01, m01 = axtx * i01 + axty * i11;
        double m10 = aytx * i00 + ayty * i01, m11 = aytx * i01 + ayty * i11;
        double th = Math.Atan2(m10 - m01, m00 + m11);
        double c = Math.Cos(th), s = Math.Sin(th);
        // R(-th) M
        double gx = c * m00 + s * m10, gy = -s * m01 + c * m11;
        return (gx, gy, th * 180 / Math.PI);
    }

    /// <summary>
    /// The area the hand's snaps fit: size times the gain (per axis unless the aspect is locked), rotation optional.
    /// Never bigger than the tablet: a size with its aspect kept is scaled back as a whole, a per-axis size is cut side
    /// by side (scaled back as a whole, an axis that should grow could come out smaller than it is).
    /// </summary>
    public static Area Natural(Area current, SnapResult r, TabletInfo t, bool perAxis, bool rotate)
    {
        double gx = perAxis ? r.GainX : r.Gain, gy = perAxis ? r.GainY : r.Gain;
        double w = current.W * gx, h = current.H * gy;
        if (perAxis)
        {
            w = Math.Min(w, t.WidthMm);
            h = Math.Min(h, t.HeightMm);
        }
        else
        {
            double fit = Math.Min(1, Math.Min(t.WidthMm / w, t.HeightMm / h));
            w *= fit;
            h *= fit;
        }
        double rot = rotate ? ((current.Rot + r.RotationDeg) % 360 + 360) % 360 : current.Rot;
        return new Area
        {
            W = w,
            H = h,
            X = Math.Clamp(current.X, w / 2, Math.Max(w / 2, t.WidthMm - w / 2)),
            Y = Math.Clamp(current.Y, h / 2, Math.Max(h / 2, t.HeightMm - h / 2)),
            Rot = rot,
        };
    }

    /// <summary>
    /// The size the snap test offers with the aspect kept: Scale = against the current size (1 = no change), Cut = less
    /// than the snaps ask (by more than half a percent) because the tablet ends there.
    /// </summary>
    public static (Area Size, double Scale, bool Cut) Offer(Area current, SnapResult r, TabletInfo t)
    {
        var a = Natural(current, r, t, perAxis: false, rotate: false);
        double scale = a.W / current.W;
        return (a, scale, scale < r.Gain - 0.005);
    }

    /// <summary>The lab's verdict on a snap result and the areas it offers (see <see cref="SnapAdvice"/>).</summary>
    public static SnapAdvice Advise(SnapResult r, Area current, TabletInfo t)
    {
        bool off = Math.Abs(r.Gain - 1) >= Math.Max(0.02, 2 * r.GainSe);
        var (size, scale, cut) = Offer(current, r, t);
        bool resize = off && Math.Abs(scale - 1) >= 0.005;  // off, and the tablet has room for a change
        string verdict = !off ? "your area fits your snaps: no change needed."
            : !resize ? FormattableString.Invariant($"your snaps go {r.Gain - 1:0%} too far, but the area is already {Edge(current, t)}.")
            : cut ? FormattableString.Invariant($"fits your hand as far as the tablet goes: {size.W:0.0} x {size.H:0.0} mm ({scale - 1:+0.0%;-0.0%} of {r.Gain - 1:+0.0%;-0.0%}, now {current.W:0.0} x {current.H:0.0}).")
            : FormattableString.Invariant($"fits your hand: {size.W:0.0} x {size.H:0.0} mm ({r.Gain - 1:+0%;-0%}, now {current.W:0.0} x {current.H:0.0}).");
        Area? perAxis = null;
        if (r.GainX is > 0.4 and < 2 && r.GainY is > 0.4 and < 2 && Math.Abs(r.GainX - r.GainY) >= 0.04)
        {
            var axes = Natural(current, r, t, perAxis: true, rotate: false);
            if (!SameSize(axes, current) && !(resize && SameSize(axes, size))) perAxis = axes;
        }
        Area? turned = null;
        if (Math.Abs(r.RotationDeg) >= 1.5 && Math.Abs(r.RotationDeg) > 2 * r.RotationSe)
        {
            var rot = Natural(current, r, t, perAxis: false, rotate: true);
            turned = resize ? rot : new Area { W = current.W, H = current.H, X = current.X, Y = current.Y, Rot = rot.Rot };
        }
        return new SnapAdvice(verdict, off, resize ? size : null, perAxis, turned);
    }

    /// <summary>The side of the tablet a size already reaches, when a bigger one with its aspect would not fit.</summary>
    private static string Edge(Area a, TabletInfo t)
    {
        double rw = t.WidthMm / a.W, rh = t.HeightMm / a.H;
        return Math.Abs(rw - rh) < 0.005 ? "the whole tablet" : rw < rh ? "as wide as the tablet" : "as tall as the tablet";
    }

    private static bool SameSize(Area a, Area b) => Math.Abs(a.W - b.W) < 0.05 && Math.Abs(a.H - b.H) < 0.05;

    private static double Median(List<double> v)
    {
        if (v.Count == 0) return double.NaN;
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    private static double Sd(List<double> v)
    {
        if (v.Count < 2) return 0;
        double m = v.Average();
        return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Count - 1));
    }
}
