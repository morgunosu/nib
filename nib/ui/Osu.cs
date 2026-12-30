using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Nib;

/// <summary>
/// One hit object of an osu!standard beatmap: osu px, map time in ms, the type bits of the .osu line; a slider's curve
/// as the line gives it, a spinner's end time.
/// </summary>
public readonly record struct HitObject(double X, double Y, double T, int Type, SliderSpec? Curve = null, double SpinEnd = double.NaN)
{
    public bool Circle => (Type & 1) != 0;
    public bool Slider => (Type & 2) != 0;
    public bool Spinner => (Type & 8) != 0;
    public bool NewCombo => (Type & 4) != 0;
    public int ComboSkip => (Type >> 4) & 7;
}

/// <summary>
/// A slider as its .osu line gives it: the curve type (L linear, P perfect circle, B bezier, C catmull), the control
/// points from the head on (osu px, a point given twice starts a new bezier piece), how many times the ball runs the
/// path (1 = no repeat) and the path's length in osu px.
/// </summary>
public sealed record SliderSpec(char Kind, (double X, double Y)[] Points, int Slides, double Length);

/// <summary>A line of [TimingPoints]: red (uninherited) lines set the beat length, green ones the slider velocity.</summary>
public readonly record struct TimingPoint(double T, double BeatLength, bool Red);

/// <summary>The parts of a .osu file the lab needs: names, difficulty, timing, hit objects.</summary>
public sealed class Beatmap
{
    public string Artist = "", Title = "", Version = "";
    public int Mode, FormatVersion = 14;
    public double CS = 5, AR = double.NaN, OD = 5;
    public double SliderMultiplier = 1.4, SliderTickRate = 1, StackLeniency = 0.7;
    public readonly List<HitObject> Objects = [];
    public List<TimingPoint> Timing = [];
    public readonly List<(double From, double To)> Breaks = [];
    public double ElapsedTo(int count, int mods)
    {
        if (count < 1 || count > Objects.Count) return double.NaN;
        double start = Objects[0].T, end = Objects[count-1].T;
        double seconds = (end - start - Breaks.Sum(p => Math.Max(0, Math.Min(end,p.To)-Math.Max(start,p.From)))) / 1000;
        return seconds / Osu.Rate(mods);
    }

    public string Name => $"{Artist} - {Title} [{Version}]";

    public static Beatmap Parse(string text)
    {
        var b = new Beatmap();
        string section = "";
        bool first = true;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (first)
            {
                first = false;
                const string head = "osu file format v";
                if (line.StartsWith(head, StringComparison.Ordinal) && int.TryParse(line[head.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                {
                    b.FormatVersion = v;
                    continue;
                }
            }
            if (line[0] == '[')
            {
                section = line;
                continue;
            }
            if (section == "[Events]")
            {
                var parts = line.Split(',');
                if (parts.Length >= 3 && parts[0] is "2" or "Break" && D(parts[1],out var from) &&
                    D(parts[2],out var to) && to > from) b.Breaks.Add((from,to));
                continue;
            }
            if (section == "[HitObjects]")
            {
                var p = line.Split(',');
                if (p.Length >= 4 && D(p[0], out var x) && D(p[1], out var y) && D(p[2], out var t) &&
                    int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
                {
                    var o = new HitObject(x, y, t, type);
                    if (o.Slider) o = o with { Curve = ParseCurve(x, y, p) };
                    else if (o.Spinner) o = o with { SpinEnd = p.Length > 5 && D(p[5], out var end) ? Math.Max(t, end) : t };
                    b.Objects.Add(o);
                }
                continue;
            }
            if (section == "[TimingPoints]")
            {
                // time,beatLength,meter,sampleSet,sampleIndex,volume,uninherited,effects. without the 7th column a
                // positive beat length is a timing change, a negative one a velocity change (old maps)
                var p = line.Split(',');
                if (p.Length >= 2 && D(p[0], out var t) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var beat))
                    b.Timing.Add(new TimingPoint(t, beat, p.Length > 6 ? p[6].Trim() == "1" : beat > 0));
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            switch (section, key)
            {
                case ("[General]", "Mode"): int.TryParse(value, out b.Mode); break;
                case ("[General]", "StackLeniency"): if (D(value, out var sl)) b.StackLeniency = sl; break;
                case ("[Metadata]", "Artist"): b.Artist = value; break;
                case ("[Metadata]", "Title"): b.Title = value; break;
                case ("[Metadata]", "Version"): b.Version = value; break;
                case ("[Difficulty]", "CircleSize"): if (D(value, out var cs)) b.CS = cs; break;
                case ("[Difficulty]", "ApproachRate"): if (D(value, out var ar)) b.AR = ar; break;
                case ("[Difficulty]", "OverallDifficulty"): if (D(value, out var od)) b.OD = od; break;
                case ("[Difficulty]", "SliderMultiplier"): if (D(value, out var sm) && sm > 0) b.SliderMultiplier = sm; break;
                case ("[Difficulty]", "SliderTickRate"): if (D(value, out var tr) && tr > 0) b.SliderTickRate = tr; break;
            }
        }
        if (double.IsNaN(b.AR)) b.AR = b.OD;  // old maps: approach rate was the overall difficulty
        b.Objects.Sort((a, c) => a.T.CompareTo(c.T));
        // in time order; at the same time a green line wins over a red one (it sets the velocity the red one resets)
        b.Timing = b.Timing.OrderBy(tp => tp.T).ThenBy(tp => tp.Red ? 0 : 1).ToList();
        return b;
    }

    /// <summary>"B|x:y|x:y,slides,length" of a slider line; the head is the first control point.</summary>
    private static SliderSpec ParseCurve(double x, double y, string[] p)
    {
        char kind = 'B';
        var points = new List<(double X, double Y)> { (x, y) };
        if (p.Length > 5)
        {
            var parts = p[5].Split('|');
            for (int i = 0; i < parts.Length; i++)
            {
                var s = parts[i].Trim();
                if (s.Length == 0) continue;
                if (char.IsLetter(s[0]))
                {
                    if (i == 0) kind = char.ToUpperInvariant(s[0]);  // newer files name a type per piece: stable reads the first
                    continue;
                }
                int c = s.IndexOf(':');
                if (c > 0 && D(s[..c], out var px) && D(s[(c + 1)..], out var py)) points.Add((px, py));
            }
        }
        int slides = p.Length > 6 && int.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 9999) : 1;
        double length = p.Length > 7 && D(p[7], out var len) ? len : 0;
        return new SliderSpec(kind, points.ToArray(), slides, length);
    }

    /// <summary>The beat length (ms) of the red line in force at <paramref name="t"/>; before the first one, the first one's.</summary>
    public double BeatLengthAt(double t)
    {
        double beat = double.NaN;
        foreach (var tp in Timing)
        {
            if (!tp.Red) continue;
            if (tp.T > t && !double.IsNaN(beat)) break;
            beat = tp.BeatLength;
        }
        return double.IsFinite(beat) ? Math.Clamp(beat, 6, 60000) : 500;
    }

    /// <summary>The slider velocity multiplier at <paramref name="t"/>: a green line's 100 / -beat length (0.1 .. 10), 1 after a red line.</summary>
    public double VelocityMultiplierAt(double t)
    {
        double sv = 1;
        foreach (var tp in Timing)
        {
            if (tp.T > t) break;
            sv = tp.Red || double.IsNaN(tp.BeatLength) ? 1 : 100 / Math.Clamp(-tp.BeatLength, 10, 1000);
        }
        return sv;
    }

    /// <summary>How fast a slider starting at <paramref name="t"/> runs, osu px per ms: 100 px per beat x SliderMultiplier x the velocity.</summary>
    public double SliderVelocity(double t) => 100 * SliderMultiplier * VelocityMultiplierAt(t) / BeatLengthAt(t);

    /// <summary>A slider's time from head to end, ms (all its runs).</summary>
    public double SliderDuration(HitObject o) =>
        o.Curve is { } c ? c.Slides * Math.Max(0, c.Length) / SliderVelocity(o.T) : 0;

    /// <summary>When an object ends, ms: a slider after its last run, a spinner at its end, a circle when it is hit.</summary>
    public double EndTime(HitObject o) => o.Slider ? o.T + SliderDuration(o) : o.Spinner && double.IsFinite(o.SpinEnd) ? o.SpinEnd : o.T;

    private static bool D(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    /// <summary>
    /// The map's jumps: chains of circle-to-circle moves at most <paramref name="maxGap"/> ms apart and at least
    /// <paramref name="minDist"/> osu px long, kept when they have <paramref name="minJumps"/> jumps or more.
    /// Sliders, spinners and streams end a chain.
    /// </summary>
    public List<List<HitObject>> JumpRuns(double maxGap = 340, double minDist = 90, int minJumps = 3)
    {
        var runs = new List<List<HitObject>>();
        var cur = new List<HitObject>();
        void Close()
        {
            if (cur.Count - 1 >= minJumps) runs.Add(cur);
            cur = [];
        }
        foreach (var o in Objects)
        {
            if (!o.Circle)
            {
                Close();
                continue;
            }
            if (cur.Count > 0)
            {
                var prev = cur[^1];
                bool jump = o.T - prev.T <= maxGap && Math.Sqrt(Sq(o.X - prev.X) + Sq(o.Y - prev.Y)) >= minDist;
                if (!jump)
                {
                    Close();
                }
            }
            cur.Add(o);
        }
        Close();
        return runs;
    }

    private static double Sq(double v) => v * v;
}

/// <summary>osu!stable's numbers: playfield placement, circle radius, approach time, hit windows, mods.</summary>
public static class Osu
{
    public const int ModEasy = 2, ModHidden = 8, ModHardRock = 16, ModDoubleTime = 64, ModRelax = 128, ModHalfTime = 256, ModNightcore = 512,
                     ModFlashlight = 1024, ModAutoplay = 2048, ModAutopilot = 8192, ModCinema = 4194304, ModTarget = 8388608;

    /// <summary>The 512 x 384 playfield inside a w x h window: 4:3, 80 % of the height (or width), 8 osu px below the centre.</summary>
    public static (double Left, double Top, double Scale) Playfield(double w, double h)
    {
        double s = 0.8 * Math.Min(w, h * 4 / 3) / 512;
        return ((w - 512 * s) / 2, (h - 384 * s) / 2 + 8 * s, s);
    }

    public static double Radius(double cs) => 54.4 - 4.48 * cs;
    public static double Preempt(double ar) => ar < 5 ? 1200 + 600 * (5 - ar) / 5 : 1200 - 750 * (ar - 5) / 5;
    public static double FadeIn(double preempt) => 400 * Math.Min(1, preempt / 450);
    public static double Window300(double od) => 80 - 6 * od;
    public static double Window100(double od) => 140 - 8 * od;
    public static double Window50(double od) => 200 - 10 * od;

    public static double Rate(int mods) => (mods & (ModDoubleTime | ModNightcore)) != 0 ? 1.5 : (mods & ModHalfTime) != 0 ? 0.75 : 1;

    /// <summary>
    /// osu!stable's grade (osu!standard): SS = every hit a 300; S = over 90 % 300s, under 1 % 50s, no miss; A = over
    /// 80 % 300s and no miss, or over 90 %; B = over 70 % and no miss, or over 80 %; C = over 60 %; else D.
    /// </summary>
    public static string Grade(int n300, int n100, int n50, int miss)
    {
        int n = n300 + n100 + n50 + miss;
        if (n == 0) return "D";
        double r300 = n300 / (double)n, r50 = n50 / (double)n;
        if (n300 == n) return "SS";
        if (r300 > 0.9 && r50 < 0.01 && miss == 0) return "S";
        if ((r300 > 0.8 && miss == 0) || r300 > 0.9) return "A";
        if ((r300 > 0.7 && miss == 0) || r300 > 0.8) return "B";
        return r300 > 0.6 ? "C" : "D";
    }

    /// <summary>Hidden or flashlight: osu! shows SS and S in silver.</summary>
    public static bool Silver(int mods) => (mods & (ModHidden | ModFlashlight)) != 0;

    /// <summary>Circle size and overall difficulty with hard rock / easy applied.</summary>
    public static (double Cs, double Od) Apply(int mods, double cs, double od)
    {
        if ((mods & ModHardRock) != 0) return (Math.Min(10, cs * 1.3), Math.Min(10, od * 1.4));
        if ((mods & ModEasy) != 0) return (cs * 0.5, od * 0.5);
        return (cs, od);
    }

    /// <summary>The .osu texts inside a file: itself, or every difficulty of an .osz.</summary>
    public static List<(string Name, string Text)> ReadMaps(string path)
    {
        var list = new List<(string, string)>();
        if (path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var e in zip.Entries)
            {
                if (!e.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) || e.Length > 8 << 20) continue;
                using var s = e.Open();
                using var r = new StreamReader(s, Encoding.UTF8);
                list.Add((Path.GetFileName(e.FullName), r.ReadToEnd()));
            }
        }
        else
            list.Add((Path.GetFileName(path), File.ReadAllText(path)));
        return list;
    }
}

/// <summary>Maps loaded into the lab: a copy of each .osu text in %APPDATA%\nib\maps (no audio, no images).</summary>
public static class MapLibrary
{
    public sealed record Entry(string File, Beatmap Map, int Jumps);

    private static readonly Dictionary<string, (DateTime Stamp, Entry Entry)> cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "maps");

    public static List<Entry> All()
    {
        var list = new List<Entry>();
        if (!Directory.Exists(Dir)) return list;
        foreach (var f in Directory.EnumerateFiles(Dir, "*.osu"))
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(f);
                if (!cache.TryGetValue(f, out var c) || c.Stamp != stamp)
                {
                    var b = Beatmap.Parse(File.ReadAllText(f));
                    c = (stamp, new Entry(f, b, b.JumpRuns().Sum(r => r.Count - 1)));
                    cache[f] = c;
                }
                list.Add(c.Entry);
            }
            catch (IOException) { /* being written, or gone */ }
        }
        return list.OrderBy(e => e.Map.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Copies every osu!standard difficulty with 10 jumps or more from an .osu / .osz into the library.</summary>
    public static List<Entry> Import(string path)
    {
        Directory.CreateDirectory(Dir);
        var added = new List<Entry>();
        foreach (var (_, text) in Osu.ReadMaps(path))
        {
            var b = Beatmap.Parse(text);
            if (b.Mode != 0) continue;
            int jumps = b.JumpRuns().Sum(r => r.Count - 1);
            if (jumps < 10) continue;
            var bad = Path.GetInvalidFileNameChars();
            var name = new string(b.Name.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim();
            if (name.Length > 150) name = name[..150];
            var file = Path.Combine(Dir, name + ".osu");
            File.WriteAllText(file, text);
            added.Add(new Entry(file, b, jumps));
        }
        return added;
    }
}
