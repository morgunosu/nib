using System;
using System.Collections.Generic;
using System.Linq;

namespace Nib;

/// <summary>One aimed tap: from the previous target to this one.</summary>
public sealed record Trial(double FromX, double FromY, double ToX, double ToY, double Radius,
                           double TapX, double TapY, double PrevTapX, double PrevTapY, double Seconds);

public sealed record RoundResult(double Scale, int Trials, double Throughput, double EffectiveWidth,
                                 double EffectiveDistance, double MeanSeconds, double ErrorRate, double ThroughputSe = 0);

/// <summary>
/// Fitts' law throughput, ISO 9241-9 style ("effective" values, so speed/accuracy trade-offs cancel out):
///   We  = 4.133 x SD of the tap's deviation along the movement axis
///   De  = mean distance actually travelled between taps
///   IDe = log2(De / We + 1)        bits
///   TP  = IDe / mean movement time  bits per second
/// A higher TP at an area size means you move information faster there: you are quicker, more precise, or both.
/// </summary>
public static class Fitts
{
    // A full tablet cannot grow. Keep the aspect and test each physical size only once.
    public static double[] SweepScales(IEnumerable<double> scales, Area area, TabletInfo tablet)
    {
        double limit = Math.Min(tablet.WidthMm / area.W, tablet.HeightMm / area.H);
        if (limit < 1.005) limit = 1;
        return scales.Select(s => Math.Min(s, limit)).Distinct().ToArray();
    }

    public static RoundResult Evaluate(double scale, IReadOnlyList<Trial> trials)
    {
        var dev = new List<double>();
        var amp = new List<double>();
        var times = new List<double>();
        double seconds = 0;
        int misses = 0;
        foreach (var t in trials)
        {
            double ax = t.ToX - t.FromX, ay = t.ToY - t.FromY, len = Math.Sqrt(ax * ax + ay * ay);
            if (len < 1e-9 || t.Seconds <= 0) continue;
            ax /= len;
            ay /= len;
            dev.Add((t.TapX - t.ToX) * ax + (t.TapY - t.ToY) * ay);
            amp.Add(Math.Sqrt(Sq(t.TapX - t.PrevTapX) + Sq(t.TapY - t.PrevTapY)));
            times.Add(t.Seconds);
            seconds += t.Seconds;
            if (Sq(t.TapX - t.ToX) + Sq(t.TapY - t.ToY) > t.Radius * t.Radius) misses++;
        }

        int n = dev.Count;
        if (n < 3) return new RoundResult(scale, n, 0, 0, 0, 0, 0);
        double mean = dev.Average();
        double sd = Math.Sqrt(dev.Sum(v => Sq(v - mean)) / (n - 1));
        double we = Math.Max(4.133 * sd, 1e-6);
        double de = amp.Average();
        double mt = seconds / n;
        double ide = Math.Log2(de / we + 1);
        double tp = ide / mt;

        // uncertainty: spread of per-jump throughput, as a relative standard error of the round's value
        var perJump = amp.Zip(times, (a, s) => Math.Log2(a / we + 1) / s).ToList();
        double pm = perJump.Average();
        double psd = Math.Sqrt(perJump.Sum(v => Sq(v - pm)) / (n - 1));
        double se = pm > 0 ? tp * (psd / pm) / Math.Sqrt(n) : 0;
        return new RoundResult(scale, n, tp, we, de, mt, misses / (double)n, se);
    }

    private static bool Usable(RoundResult r) => r.Trials >= 3 && r.Throughput > 0;

    public static bool CanCompare(IReadOnlyList<RoundResult> rounds) =>
        rounds.Any(r => r.Scale == 1 && Usable(r)) && rounds.Any(r => r.Scale != 1 && Usable(r));

    /// <summary>
    /// Area scale to use: among rounds that were not much sloppier than the cleanest one, fit a parabola
    /// through (scale, throughput) and take its peak if it lies inside the tested range, else the best round.
    /// Clear = false when the best round does not beat the current size (1.0x) by more than 2 standard errors:
    /// then the honest answer is "no measurable difference", and the current size is returned.
    /// </summary>
    public static (double Scale, bool Clear) Recommend(IReadOnlyList<RoundResult> rounds)
    {
        if (!CanCompare(rounds)) return (1.0, false);
        var valid = rounds.Where(Usable).ToList();
        double minErr = valid.Min(r => r.ErrorRate);
        var ok = valid.Where(r => r.ErrorRate <= minErr + 0.10).ToList();
        var best = ok.MaxBy(r => r.Throughput)!;
        var current = valid.First(r => r.Scale == 1);
        if (best == current) return (1.0, true);
        if (best.Throughput - current.Throughput <= 2 * Math.Sqrt(Sq(best.ThroughputSe) + Sq(current.ThroughputSe)))
            return (1.0, false);
        return (PeakScale(ok, best), true);
    }

    private static double PeakScale(List<RoundResult> ok, RoundResult best)
    {
        if (ok.Select(r => r.Scale).Distinct().Count() < 3) return best.Scale;

        // least squares: tp = a s^2 + b s + c
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var r in ok)
        {
            double s = r.Scale, tp = r.Throughput;
            s0 += 1; s1 += s; s2 += s * s; s3 += s * s * s; s4 += s * s * s * s;
            t0 += tp; t1 += tp * s; t2 += tp * s * s;
        }
        // solve [s4 s3 s2; s3 s2 s1; s2 s1 s0] [a b c] = [t2 t1 t0]
        double det = Det(s4, s3, s2, s3, s2, s1, s2, s1, s0);
        if (Math.Abs(det) < 1e-12) return best.Scale;
        double a = Det(t2, s3, s2, t1, s2, s1, t0, s1, s0) / det;
        double b = Det(s4, t2, s2, s3, t1, s1, s2, t0, s0) / det;
        if (a >= 0) return best.Scale;
        double vertex = -b / (2 * a);
        double lo = ok.Min(r => r.Scale), hi = ok.Max(r => r.Scale);
        return vertex >= lo && vertex <= hi ? vertex : best.Scale;
    }

    private static double Det(double a, double b, double c, double d, double e, double f, double g, double h, double i) =>
        a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);

    private static double Sq(double v) => v * v;
}
