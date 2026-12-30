using System.Globalization;
using System.Text;

namespace Nib;

/// <summary>Size + center (+ rotation for the tablet). Tablet in mm, display in px from the desktop's top-left.</summary>
public sealed class Area
{
    public double W, H, X, Y, Rot;
    public Area Clone() => (Area)MemberwiseClone();
}

/// <summary>
/// A tablet profile. Same plain-text format nib core reads and writes ("key value..." lines),
/// so presets are just .conf files you can also edit by hand.
/// </summary>
public sealed class Profile
{
    public Area Tablet = new(), Display = new();
    public bool Clip = true, Limit, Lock = true;
    public bool UseCursorPos;
    public string OutputMethod => UseCursorPos ? "setcursorpos" : "sendinput";
    public double TipThreshold = 1;
    public string Tip = "mouse left", Eraser = "mouse left";
    public string[] Pen = ["mouse right", "mouse middle", "none"];
    public string[] Aux = Enumerable.Repeat("none", MaxAux).ToArray();
    public const int MaxAux = 24;  // core/rust/profile.rs

    public bool QuietOn, QuietAuto;
    public double QuietK = 5, QuietPower = 2;
    public bool AntichatterOn;
    public double AntichatterMm = 0.5, AntichatterPower = 2;
    public bool SmoothOn;
    public double SmoothMs = 2;
    public bool RadialOn;
    public double RadialMm = 0.3, RadialRecenterMs;

    // AbstractQbit's Radial Follow (tablet space), same settings as the OpenTabletDriver plugin
    public bool RfOn;
    public double RfOuter = 1, RfInner = 0, RfSmoothing = 0.95, RfKnee = 1, RfLeak = 0;

    // output-rate stage: drives the cursor at its own rate between tablet reports (one at a time)
    public bool DcOn;  // Devocub antichatter
    public double DcLatency = 2, DcHz = 1000, DcStrength = 3, DcMultiplier = 1, DcOffsetX = 0, DcOffsetY = 1;
    public bool DcPredict;
    public double DcPStrength = 1.1, DcPSharpness = 1, DcPOffsetX = 3, DcPOffsetY = 0.3;
    public bool RsOn, RsImmediate;  // resample: 0 = interpolate (one report of lag), 1 = extrapolate (no lag)
    public double RsHz = 1000, RsPredict = 0.5;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Only the output stages exclude each other. The other combinations are
    // legal and can be useful, so describe their cumulative effect.
    public IEnumerable<string> FilterHints()
    {
        if (DcOn && RsOn)
            yield return "devocub overrides resample. select one output mode.";
        var damp = new List<string>(3);
        if (QuietOn) damp.Add("quiet");
        if (AntichatterOn && AntichatterMm > 0) damp.Add("antichatter");
        if (DcOn && DcMultiplier > 0 && DcStrength > 0) damp.Add("devocub");
        if (damp.Count > 1)
            yield return string.Join(" + ", damp) + " can hide small corrections. try one at a time.";
        if (RadialOn && RadialMm > 0 && RfOn && (RfInner > 0 || RfOuter > 0))
            yield return "radial + radial follow can increase cursor trail. try disabling radial.";
        if (SmoothOn && SmoothMs > 0)
        {
            if (DcOn && DcLatency > 0 && DcOffsetY > 0)
                yield return "smooth + devocub can add delay. try reducing smooth time.";
            else if (!DcOn && RsOn && !RsImmediate && RsPredict < 1)
                yield return "smooth + resample can add delay. try immediate mode.";
        }
    }

    public Profile Clone()
    {
        var copy = (Profile)MemberwiseClone();
        copy.Tablet = Tablet.Clone();
        copy.Display = Display.Clone();
        copy.Pen = (string[])Pen.Clone();
        copy.Aux = (string[])Aux.Clone();
        return copy;
    }

    public static Profile Parse(string text, Profile? basis = null, bool preset = false)
    {
        var p = basis?.Clone() ?? new Profile();
        if (preset)
        {
            // Old complete presets omitted unbound aux slots and the default output.
            Array.Fill(p.Aux, "none");
            p.UseCursorPos = false;
        }
        foreach (var rawLine in text.Split('\n'))
        {
            var hash = rawLine.IndexOf('#');
            var line = (hash >= 0 ? rawLine[..hash] : rawLine).Trim();
            if (line.Length == 0) continue;
            var t = line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var key = t[0].ToLowerInvariant();
            var rest = line[t[0].Length..].Trim();
            // the first 0.3.0 build glued this key to its value ("filter.devocub.predictoff 1.1 ..."): read that too
            if (key is "filter.devocub.predicton" or "filter.devocub.predictoff")
            {
                t = [key[..22], key[22..], .. t[1..]];
                key = t[0];
            }
            var nums = t.Skip(1).Select(s => double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : double.NaN)
                        .TakeWhile(double.IsFinite).ToArray();
            if (key is "tablet.area" or "display.area" &&
                (nums.Length != t.Length - 1 || nums.Length < 4 || nums.Length > (key == "tablet.area" ? 5 : 4) || nums[0] <= 0 || nums[1] <= 0))
            {
                if (preset) throw new InvalidDataException($"invalid {key}");
                // Partial journal entries from older versions can lack display geometry.
                continue;
            }
            if (preset && !ValidPresetLine(key, t, rest)) throw new InvalidDataException($"invalid {key}");

            switch (key)
            {
                case "tablet.area" when nums.Length >= 4:
                    p.Tablet = new Area { W = nums[0], H = nums[1], X = nums[2], Y = nums[3], Rot = nums.Length > 4 ? ((nums[4] % 360) + 360) % 360 : 0 };
                    break;
                case "display.area" when nums.Length >= 4:
                    p.Display = new Area { W = nums[0], H = nums[1], X = nums[2], Y = nums[3] };
                    break;
                case "area.clip": p.Clip = OnOff(t, p.Clip); break;
                case "area.limit": p.Limit = OnOff(t, p.Limit); break;
                case "output.method": p.UseCursorPos = rest.Equals("setcursorpos", StringComparison.OrdinalIgnoreCase); break;
                case "area.lock": p.Lock = OnOff(t, p.Lock); break;
                case "tip.threshold" when nums.Length >= 1: p.TipThreshold = Math.Clamp(nums[0], 0, 100); break;
                case "filter.quiet":
                    p.QuietOn = OnOff(t, false);
                    p.QuietAuto = t.Length >= 5 && t[4].Equals("auto", StringComparison.OrdinalIgnoreCase);
                    if (FilterArgs(t, 0) is { } q0 && q0 > 0) p.QuietK = Math.Min(q0, 20);
                    if (FilterArgs(t, 1) is { } q1 && q1 > 0) p.QuietPower = Math.Min(q1, 6);
                    break;
                case "filter.antichatter":
                    p.AntichatterOn = OnOff(t, false);
                    if (FilterArgs(t, 0) is { } a0) p.AntichatterMm = a0;
                    if (FilterArgs(t, 1) is { } a1) p.AntichatterPower = a1;
                    break;
                case "filter.smooth":
                    p.SmoothOn = OnOff(t, false);
                    if (FilterArgs(t, 0) is { } s0) p.SmoothMs = s0;
                    break;
                case "filter.radial":
                    p.RadialOn = OnOff(t, false);
                    if (FilterArgs(t, 0) is { } r0) p.RadialMm = r0;
                    if (FilterArgs(t, 1) is { } r1) p.RadialRecenterMs = r1;
                    break;
                case "filter.radialfollow":
                {
                    p.RfOn = OnOff(t, false);
                    var a = Args(t);
                    if (a.Length > 0) p.RfOuter = a[0];
                    if (a.Length > 1) p.RfInner = a[1];
                    if (a.Length > 2) p.RfSmoothing = a[2];
                    if (a.Length > 3) p.RfKnee = a[3];
                    if (a.Length > 4) p.RfLeak = a[4];
                    break;
                }
                case "filter.devocub":
                {
                    p.DcOn = OnOff(t, false);
                    var a = Args(t);
                    if (a.Length > 0) p.DcLatency = a[0];
                    if (a.Length > 1) p.DcHz = Math.Clamp(a[1], 50, 2000);
                    if (a.Length > 2) p.DcStrength = a[2];
                    if (a.Length > 3) p.DcMultiplier = a[3];
                    if (a.Length > 4) p.DcOffsetX = a[4];
                    if (a.Length > 5) p.DcOffsetY = a[5];
                    break;
                }
                case "filter.devocub.predict":
                {
                    p.DcPredict = OnOff(t, false);
                    var a = Args(t);
                    if (a.Length > 0) p.DcPStrength = a[0];
                    if (a.Length > 1) p.DcPSharpness = a[1];
                    if (a.Length > 2) p.DcPOffsetX = a[2];
                    if (a.Length > 3) p.DcPOffsetY = a[3];
                    break;
                }
                case "filter.resample":
                {
                    p.RsOn = OnOff(t, false);
                    p.RsImmediate = t.Length >= 5 && t[4].Equals("immediate", StringComparison.OrdinalIgnoreCase);
                    var a = Args(t);
                    if (a.Length > 0) p.RsHz = Math.Clamp(a[0], 50, 2000);
                    if (a.Length > 1) p.RsPredict = Math.Clamp(a[1], 0, 1);
                    break;
                }
                default:
                    if (key.StartsWith("bind.", StringComparison.Ordinal))
                    {
                        var what = key[5..];
                        var b = Act.Normalize(rest);
                        if (what == "tip") p.Tip = b;
                        else if (what == "eraser") p.Eraser = b;
                        else if (what.StartsWith("pen") && int.TryParse(what[3..], out var pi) && pi >= 1 && pi <= p.Pen.Length) p.Pen[pi - 1] = b;
                        else if (what.StartsWith("aux") && int.TryParse(what[3..], out var ai) && ai >= 1 && ai <= p.Aux.Length) p.Aux[ai - 1] = b;
                    }
                    break;
            }
        }
        return p;
    }

    private static bool ValidPresetLine(string key, string[] t, string rest)
    {
        if (t.Length < 2) return false;
        if (key is "tablet.area" or "display.area") return true;
        if (key == "output.method") return t.Length == 2 && t[1].ToLowerInvariant() is "sendinput" or "setcursorpos";
        if (key == "tip.threshold") return t.Length == 2 && double.TryParse(t[1],NumberStyles.Float,Inv,out double n) && double.IsFinite(n);
        if (key.StartsWith("bind.", StringComparison.Ordinal))
        {
            var slot = key[5..];
            bool known = slot is "tip" or "eraser" ||
                slot.StartsWith("pen",StringComparison.Ordinal) && int.TryParse(slot[3..], out int i) && i is >= 1 and <= 3 ||
                slot.StartsWith("aux",StringComparison.Ordinal) && int.TryParse(slot[3..], out int j) && j is >= 1 and <= MaxAux;
            return known && (rest.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                t.Length == 3 && t[2].Split('+').Length <= 4 && Act.Normalize(rest) != "none");
        }
        if (OnOff(t,true) != OnOff(t,false)) return false;
        int size = key switch {
            "area.clip" or "area.lock" or "area.limit" => 0, "filter.smooth" => 1,
            "filter.quiet" or "filter.resample" or "filter.antichatter" or "filter.radial" => 2,
            "filter.devocub.predict" => 4, "filter.radialfollow" => 5, "filter.devocub" => 6, _ => -1
        };
        if (size < 0 || Args(t).Length != size) return false;
        return t.Length == size + 2 || t.Length == size + 3 &&
            (key,t[^1].ToLowerInvariant()) is ("filter.quiet","auto") or ("filter.resample","immediate");
    }

    private static bool OnOff(string[] t, bool fallback) =>
        t.Length < 2 ? fallback : t[1].ToLowerInvariant() switch
        {
            "on" or "1" or "true" or "yes" => true,
            "off" or "0" or "false" or "no" => false,
            _ => fallback,
        };

    private static double? FilterArgs(string[] t, int index) =>
        t.Length > 2 + index && double.TryParse(t[2 + index], NumberStyles.Float, Inv, out var v) && double.IsFinite(v) && v >= 0 ? v : null;

    /// <summary>Every number after the on/off word, negative ones too (devocub offsets).</summary>
    private static double[] Args(string[] t) =>
        t.Skip(2).Select(s => double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : double.NaN).TakeWhile(double.IsFinite).ToArray();

    private static string N(double v) => v.ToString("G9", Inv);

    public string ToText(string tabletName)
    {
        var sb = new StringBuilder();
        // key column 23 wide plus a space that is always there ("filter.devocub.predict" is 22 long), as the core writes it
        void L(string k, string v) => sb.Append(k.PadRight(23)).Append(' ').Append(v).Append('\n');
        sb.Append($"# nib {Version.Number} \"{Version.Codename}\" profile for {tabletName}\n");
        L("tablet.area", $"{N(Tablet.W)} {N(Tablet.H)} {N(Tablet.X)} {N(Tablet.Y)} {N(Tablet.Rot)}");
        L("display.area", $"{N(Display.W)} {N(Display.H)} {N(Display.X)} {N(Display.Y)}");
        L("area.clip", Clip ? "on" : "off");
        L("area.limit", Limit ? "on" : "off");
        L("area.lock", Lock ? "on" : "off");
        L("output.method", OutputMethod);
        L("tip.threshold", N(TipThreshold));
        L("bind.tip", Tip);
        L("bind.eraser", Eraser);
        for (int i = 0; i < Pen.Length; i++) L($"bind.pen{i + 1}", Pen[i]);
        for (int i = 0; i < Aux.Length; i++)
            L($"bind.aux{i + 1}", Aux[i]);
        L("filter.quiet", $"{(QuietOn ? "on" : "off")} {N(QuietK)} {N(QuietPower)}" + (QuietAuto ? " auto" : ""));
        L("filter.antichatter", $"{(AntichatterOn ? "on" : "off")} {N(AntichatterMm)} {N(AntichatterPower)}");
        L("filter.smooth", $"{(SmoothOn ? "on" : "off")} {N(SmoothMs)}");
        L("filter.radial", $"{(RadialOn ? "on" : "off")} {N(RadialMm)} {N(RadialRecenterMs)}");
        L("filter.radialfollow", $"{(RfOn ? "on" : "off")} {N(RfOuter)} {N(RfInner)} {N(RfSmoothing)} {N(RfKnee)} {N(RfLeak)}");
        L("filter.devocub", $"{(DcOn ? "on" : "off")} {N(DcLatency)} {N(DcHz)} {N(DcStrength)} {N(DcMultiplier)} {N(DcOffsetX)} {N(DcOffsetY)}");
        L("filter.devocub.predict", $"{(DcPredict ? "on" : "off")} {N(DcPStrength)} {N(DcPSharpness)} {N(DcPOffsetX)} {N(DcPOffsetY)}");
        L("filter.resample", $"{(RsOn ? "on" : "off")} {N(RsHz)} {N(RsPredict)}" + (RsImmediate ? " immediate" : ""));
        return sb.ToString();
    }
}

public static class Version
{
    public const string Number = "0.6.8-beta";
    public const string Codename = "5b";
}

/// <summary>Binding text: "none" | "mouse left|right|middle|x1|x2" | "key Z" | "key LCtrl+Z".</summary>
public static class Act
{
    public static readonly string[] MouseButtons = ["left", "right", "middle", "x1", "x2"];

    public static string Normalize(string text)
    {
        var t = text.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (t.Length >= 2 && t[0].Equals("mouse", StringComparison.OrdinalIgnoreCase) &&
            MouseButtons.Contains(t[1].ToLowerInvariant()))
            return "mouse " + t[1].ToLowerInvariant();
        if (t.Length >= 2 && t[0].Equals("key", StringComparison.OrdinalIgnoreCase))
        {
            var parts = t[1].Split('+').Select(KeyNames.Canonical).ToArray();
            if (parts.All(p => p != null)) return "key " + string.Join('+', parts);
        }
        return "none";
    }

    public static string Kind(string b) => b.Split(' ')[0];
    public static string Value(string b) => b.Contains(' ') ? b[(b.IndexOf(' ') + 1)..] : "";
}

public sealed record TabletInfo(string Vid, string Pid, double WidthMm, double HeightMm, double MaxX, double MaxY,
                                double MaxPressure, int PenButtons, int AuxButtons, bool Verified, string Name);

public sealed record Monitor(int X, int Y, int W, int H, bool Primary);

public sealed record ScreenInfo(int X, int Y, int W, int H, IReadOnlyList<Monitor> Monitors);

/// <summary>MoveHz counts accepted moves. OutHz counts ticks per second of the output-rate stage (devocub / resample), 0 when it is off or idle.</summary>
public sealed record StatsInfo(double Hz, double AvgMs, double MinMs, double MaxMs, double P99Ms, double JitterMs, double PeakHz, long Total,
                               double CoreAvgUs, double CoreMaxUs, double OutHz, double Send50 = 0, double Send95 = 0,
                               double Send99 = 0, int Sent = 0, int Measured = 0, double MoveHz = 0,
                               double? Wait95 = null, double Wait99 = 0, double Wait999 = 0, double WaitMax = 0, double Send999 = 0);

/// <summary>The core's learned sensor noise: per hover band (0 = touching) sample count and sigma in micrometres.</summary>
public sealed record NoiseInfo(int Band, int QuietRadiusUm, double[] Samples, double[] SigmaUm);

/// <summary>Where the pen was this session: log-scaled 1 mm cells (0..63), exact per-axis sums, and the hand centre every 10 s.</summary>
public sealed record HeatInfo(int Cols, int Rows, long Total, byte[] Levels, long[] ColSum, long[] RowSum, IReadOnlyList<(double X, double Y, int N)> Trail, long Peak = 0, long ActiveMs = -1)
{
    public double Period(double fallback) => ActiveMs >= 0 && Total > 0 ? (double)ActiveMs / Total : fallback;
}

// Raw tablet coordinates, before rotation or mapping. Balance the margins around
// the middle 95% of the reach, rather than centering on a long stationary hover.
public static class AreaPlacement
{
    public static bool Inside(Area area, double x, double y)
    {
        var (sin, cos) = Math.SinCos(area.Rot * Math.PI / 180);
        double dx = x - area.X, dy = y - area.Y;
        return Math.Abs(dx*cos + dy*sin) <= area.W/2 + 1e-9 &&
               Math.Abs(dy*cos - dx*sin) <= area.H/2 + 1e-9;
    }

    // Use cell centers, not independent row and column sums: an off-area point
    // can share one coordinate with a valid point. Keep the original image intact.
    public static (long[] X, long[] Y, bool[] Mask) Active(Area area, HeatInfo heat, double widthMm = 0, double heightMm = 0)
    {
        int w = heat.Cols, h = heat.Rows;
        if (w <= 0 || h <= 0 || heat.Peak <= 0 || heat.Levels.Length != w*h) return ([], [], []);
        double sx = widthMm > 0 ? widthMm/w : 1, sy = heightMm > 0 ? heightMm/h : 1;
        var cells = new long[w*h];
        // Undo the pipe's log scale at the middle of each quantization interval.
        var weights = new long[64];
        for (int level = 1; level < 63; level++)
            weights[level] = Math.Max(1, (long)Math.Round(Math.Exp(Math.Log(1d + heat.Peak)*(level-.5)/62)-1));
        weights[63] = heat.Peak;
        for (int i = 0; i < cells.Length; i++)
            if (heat.Levels[i] is > 0 and <= 63 && Inside(area, (i%w+.5)*sx, (i/w+.5)*sy))
                cells[i] = weights[heat.Levels[i]];

        // A one-cell transit line should not join a parked pen to the playing patch.
        var dense = new bool[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] == 0) continue;
            int neighbors = 0;
            for (int y = Math.Max(0,i/w-1); y <= Math.Min(h-1,i/w+1); y++)
                for (int x = Math.Max(0,i%w-1); x <= Math.Min(w-1,i%w+1); x++)
                    if (cells[y*w+x] > 0) neighbors++;
            dense[i] = neighbors >= 5;
        }
        var largest = new List<int>();
        for (int i = 0; i < cells.Length; i++)
        {
            if (!dense[i]) continue;
            var region = new List<int> { i };
            dense[i] = false;
            for (int k = 0; k < region.Count; k++)
            {
                int j = region[k];
                for (int y = Math.Max(0,j/w-1); y <= Math.Min(h-1,j/w+1); y++)
                    for (int x = Math.Max(0,j%w-1); x <= Math.Min(w-1,j%w+1); x++)
                    {
                        int n = y*w+x;
                        if (!dense[n]) continue;
                        dense[n] = false;
                        region.Add(n);
                    }
            }
            if (region.Count > largest.Count) largest = region;
        }
        if (largest.Count == 0) return ([], [], []);
        // Cap dwell time so a pen left resting inside the patch cannot dominate.
        long cap = largest.Select(i => cells[i]).Order().ElementAt(largest.Count*9/10);
        long[] xs = new long[w], ys = new long[h];
        foreach (int i in largest)
        {
            dense[i] = true; // flood fill cleared every flag, now mark only the winning component
            long weight = Math.Min(cells[i],cap);
            xs[i%w] += weight;
            ys[i/w] += weight;
        }
        return (xs,ys,dense);
    }

    public static (int Lo, int Hi) Middle95(long[] bins)
    {
        long tail = bins.Sum() / 40;
        int lo = 0, hi = bins.Length - 1;
        long sum = 0;
        while (lo < hi && (sum += bins[lo]) <= tail) lo++;
        sum = 0;
        while (hi > lo && (sum += bins[hi]) <= tail) hi--;
        return (lo, hi);
    }

    // Each occupied cell gets one vote. A pause at one end of a stroke
    // should not turn the axis towards the resting pen.
    private static double Tilt(Area a, bool[] mask, int cols, int rows,
        int left, int right, int top, int bottom, double sx, double sy)
    {
        if (mask.Length != cols * rows) return 0;
        // The weighted 95% box can be entirely filled on a dense heatmap.
        // Include its shoulders for orientation, still excluding distant stray taps.
        int padX = (right-left+1)/2, padY = (bottom-top+1)/2;
        left = Math.Max(0, left-padX);
        right = Math.Min(cols-1, right+padX);
        top = Math.Max(0, top-padY);
        bottom = Math.Min(rows-1, bottom+padY);
        double mx = 0, my = 0, xx = 0, xy = 0, yy = 0;
        int n = 0;
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                if (!mask[y*cols+x]) continue;
                n++;
                double dx = x*sx-mx, dy = y*sy-my;
                mx += dx/n;
                my += dy/n;
                xx += dx*(x*sx-mx);
                xy += dx*(y*sy-my);
                yy += dy*(y*sy-my);
            }
        if (n < 32) return 0;
        double spread = Math.Sqrt((xx-yy)*(xx-yy) + 4*xy*xy);
        // Reject round patches and nearly straight strokes.
        if (spread < .28*(xx+yy) || (xx+yy-spread)/(2*n) < 2.25) return 0;
        double axis = Math.Atan2(2*xy, xx-yy)*90/Math.PI;
        if (a.H > a.W) axis -= 90;
        // An ellipse cannot tell which end points right. Keep the current handedness.
        double delta = Math.Round(Math.IEEERemainder(axis-a.Rot,180),1);
        return Math.Abs(delta) is >= 1 and <= 30 ? delta : 0;
    }

    public static (Area? Preview, string Message) Fit(Area a, double width, double height,
        long[] xs, long[] ys, double reportMs, bool[]? mask = null, bool[][]? halves = null)
    {
        if (xs.Length == 0 || ys.Length == 0 || !(width > 0 && height > 0) ||
            !(reportMs > 0) || Math.Min(xs.Sum(),ys.Sum()) * reportMs < 1800)
            return (null, "need more movement · try calibrate");
        var (l,r) = Middle95(xs);
        var (t,b) = Middle95(ys);
        double sx = width/xs.Length, sy = height/ys.Length;
        if ((r-l)*sx < Math.Min(5,a.W*.1) || (b-t)*sy < Math.Min(5,a.H*.1))
            return (null, "move in both directions · try calibrate");

        double delta = mask == null ? 0 : Tilt(a,mask,xs.Length,ys.Length,l,r,t,b,sx,sy);
        // A freehand calibration has timestamps. Require the two halves to
        // agree independently before using its angle. Always keep the center fit.
        bool unstable = false;
        if (delta != 0 && halves is { Length: 2 })
        {
            double Part(bool[] cells) => Tilt(a,cells,xs.Length,ys.Length,l,r,t,b,sx,sy);
            double first = Part(halves[0]), second = Part(halves[1]);
            unstable = first*second <= 0 || Math.Abs(first-second) > 5 ||
                Math.Abs(first-delta) > 5 || Math.Abs(second-delta) > 5;
            if (unstable) delta = 0;
        }
        var p = a.Clone();
        if (delta != 0) p.Rot = (Math.Round(a.Rot+delta,1)+360)%360;
        double rad = p.Rot * Math.PI / 180, c = Math.Abs(Math.Cos(rad)), s = Math.Abs(Math.Sin(rad));
        double rx = Math.Max(a.W, c*a.W + s*a.H) / 2, ry = Math.Max(a.H, s*a.W + c*a.H) / 2;
        bool overflow = rx > width/2 + 1e-6 || ry > height/2 + 1e-6;
        if (overflow && delta == 0)
            return (null, "rotated area does not fit the tablet");
        // Keep sensitivity unchanged. Center any axis too large to fit and
        // explicitly flag the unreachable corners before applying a new tilt.
        rx = Math.Min(rx, width/2);
        ry = Math.Min(ry, height/2);
        if (delta == 0 && width-2*rx < 0.01 && height-2*ry < 0.01)
            return (null, unstable ? "tilt varied · repeat calibration" : "full area · no clear rotation change");
        double x = (l+r+1)*.5*sx, y = (t+b+1)*.5*sy;
        p.X = Math.Clamp(x,rx,width-rx);
        p.Y = Math.Clamp(y,ry,height-ry);
        bool edge = Math.Abs(p.X-x) > .01 || Math.Abs(p.Y-y) > .01;
        if (delta == 0 && Math.Abs(p.X-a.X) < .75 && Math.Abs(p.Y-a.Y) < .75)
            return (null, unstable ? "tilt varied · repeat calibration" : edge ? "already at the tablet edge" : "already centered · no rotation change");
        string note = overflow ? " · corners outside tablet" : unstable ? " · tilt varied" : edge ? " · edge" : "";
        return (p, string.Create(CultureInfo.InvariantCulture,
            $"x {p.X:0.##}  y {p.Y:0.##} mm · rot {p.Rot:0.#}° ({delta:+0.#;-0.#;0}°){note}"));
    }
}

// One live request in flight. A full refresh or reset supersedes earlier replies
// even if they're already in the UI queue. Preserve the last movement during a slow read.
internal sealed class HeatRequests
{
    private uint serial, pending, applied;
    private long sentAt;
    public bool Queued { get; private set; }

    public void Cancel()
    {
        pending = applied = 0;
        Queued = false;
    }

    public string? Next(long now, bool incremental = false, bool reset = false)
    {
        if (incremental && !reset && pending != 0 && now - sentAt < 500)
        {
            Queued = true;
            return null;
        }
        if (!incremental || reset || pending != 0) Cancel();
        if (++serial == 0) serial++;
        pending = serial;
        sentAt = now;
        Queued = false;
        string request = applied == 0 ? $"heat {pending}" : $"heat {pending} {applied}";
        return reset ? "heat-reset\n" + request : request;
    }

    public bool Accept(uint id)
    {
        if (pending == 0 || (id != 0 && id != pending)) return false;
        pending = 0;
        applied = id; // older cores return unnumbered full frames only
        return true;
    }
}

/// <summary>Last pen report, plus the tablet keys held right now (bit i = key i + 1) and the raw bytes of the last report.</summary>
public sealed record PenInfo(bool InRange, int X, int Y, int Pressure, int Buttons, bool Eraser, int Hover, uint Aux, string RawHex);
