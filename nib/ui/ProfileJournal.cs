using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nib;

/// <summary>
/// Which nib profile drove the pen when: spans of time with one profile, extended every minute while nib runs
/// (window or tray) and connected to the core with a tablet. A play counts for the span that holds its end. Outside
/// every span nib's ui was closed (the core may still have run) or the journal did not exist yet: unknown.
/// The profiles themselves sit in profiles\&lt;hash&gt;.conf, the same format as presets.
/// </summary>
public static class ProfileJournal
{
    public readonly record struct Span(DateTime From, DateTime To, string Hash);

    /// <summary>The self test looks, never writes.</summary>
    public static bool ReadOnly;

    private static readonly object Gate = new();
    private static List<Span>? spans;
    private static List<string> unread = [];
    private static bool open, dirty;
    private static DateTime lastWrite;
    private static readonly TimeSpan Continuity = TimeSpan.FromMinutes(3);  // heartbeats come every minute
    private static readonly TimeSpan WriteEvery = TimeSpan.FromMinutes(2);  // a crash loses less than the 3 minutes a play may miss its span by
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

    /// <summary>The lines that change where the cursor goes; bindings and the aspect lock do not split the stats.</summary>
    private static readonly string[] AimKeys = ["tablet.area", "display.area", "area.clip", "area.limit", "tip.threshold", "filter."];

    public static string AimText(string profileText) => string.Join('\n', profileText.Split('\n')
        .Select(l => Regex.Replace(l.Trim(), @"\s+", " "))
        // Keep existing SendInput histories continuous, split only the alternate method.
        .Where(l => l == "output.method setcursorpos" || AimKeys.Any(k => l.StartsWith(k, StringComparison.Ordinal))));

    public static string Hash(string profileText, string tabletName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tabletName + "\n" + AimText(profileText))))[..8];

    /// <summary>nib drives the pen with this profile now.</summary>
    public static void Note(string profileText, string tabletName, DateTime now)
    {
        var hash = Hash(profileText, tabletName);
        lock (Gate)
        {
            if (Loaded() is not { } list) return;  // the journal could not be read: nothing is written over it
            bool fresh = open && list.Count > 0 && now >= list[^1].To && now - list[^1].To <= Continuity;
            if (fresh && list[^1].Hash == hash)
            {
                list[^1] = list[^1] with { To = now };
                dirty = true;
                if (now - lastWrite >= WriteEvery) Write();
                return;
            }
            if (fresh) list[^1] = list[^1] with { To = now };  // the previous profile ends where this one starts
            list.Add(new Span(now, now, hash));
            open = true;
            dirty = true;
            SaveProfile(hash, profileText);
            Write();
        }
    }

    /// <summary>The pen is not nib's now (no core, no tablet, a lab preview) or nib is closing: the span ends.</summary>
    public static void Pause(DateTime now)
    {
        lock (Gate)
        {
            if (!open || Loaded() is not { } list) return;
            if (list.Count > 0 && now >= list[^1].To && now - list[^1].To <= Continuity) list[^1] = list[^1] with { To = now };
            open = false;
            dirty = true;
            Write();
        }
    }

    public static void Flush()
    {
        lock (Gate) Write();
    }

    /// <summary>Forget what was read (tests: the store moved).</summary>
    internal static void Unload()
    {
        lock (Gate)
        {
            (spans, open, dirty) = (null, false, false);
            unread = [];
        }
    }

    public static List<Span> Snapshot()
    {
        lock (Gate) return Loaded() is { } list ? [.. list] : [];
    }

    /// <summary>The profile text a span refers to, null when its file is gone.</summary>
    public static string? ProfileText(string hash)
    {
        try { return File.ReadAllText(Path.Combine(StatsStore.ProfilesDir, hash + ".conf")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The spans, read once; null while the file is there but cannot be read (tried again next time).</summary>
    private static List<Span>? Loaded()
    {
        if (spans != null) return spans;
        string[]? lines;
        try { lines = StatsStore.ReadLines(StatsStore.JournalFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var list = new List<Span>();
        var other = new List<string>();
        foreach (var line in lines ?? [])
        {
            if (line.Trim().Length == 0 || line.StartsWith('#')) continue;
            var a = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 3 &&
                DateTime.TryParseExact(a[0], TimeFormat, Inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var from) &&
                DateTime.TryParseExact(a[1], TimeFormat, Inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var to) &&
                to >= from)
                list.Add(new Span(from, to, a[2]));
            else other.Add(line);  // written back as it is
        }
        list.Sort((x, y) => x.From.CompareTo(y.From));
        unread = other;
        return spans = list;
    }

    private static void Write()
    {
        if (!dirty || ReadOnly || spans == null) return;
        var sb = new StringBuilder("# nib profile journal: from, to (utc), profile (profiles\\<profile>.conf). a play counts for the span that holds its end.\n");
        foreach (var s in spans)
            sb.Append(s.From.ToString(TimeFormat, Inv)).Append(' ').Append(s.To.ToString(TimeFormat, Inv)).Append(' ').Append(s.Hash).Append('\n');
        foreach (var line in unread) sb.Append(line).Append('\n');
        try
        {
            StatsStore.WriteHistory(StatsStore.JournalFile, sb.ToString());
            dirty = false;
            lastWrite = DateTime.UtcNow;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next heartbeat tries again */ }
    }

    private static void SaveProfile(string hash, string text)
    {
        if (ReadOnly) return;
        var path = Path.Combine(StatsStore.ProfilesDir, hash + ".conf");
        try
        {
            if (!File.Exists(path)) StatsStore.WriteAtomic(path, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Short name of a setup: area (size, rotation) and the filters that are on.</summary>
    public static string Label(Profile p)
    {
        var a = p.Tablet;
        var parts = new List<string> { string.Create(Inv, $"{a.W:0.#} x {a.H:0.#} mm") + (Math.Abs(a.Rot) >= 0.05 ? string.Create(Inv, $" {a.Rot:0.#}°") : "") };
        if (p.UseCursorPos) parts.Add("setcursorpos");
        if (p.QuietOn) parts.Add(p.QuietAuto ? "quiet auto" : "quiet");
        if (p.AntichatterOn) parts.Add(string.Create(Inv, $"antichatter {p.AntichatterMm:0.##} mm"));
        if (p.SmoothOn) parts.Add(string.Create(Inv, $"smooth {p.SmoothMs:0.#} ms"));
        if (p.RadialOn) parts.Add(string.Create(Inv, $"radial {p.RadialMm:0.##} mm"));
        if (p.RfOn) parts.Add(string.Create(Inv, $"radial follow {p.RfOuter:0.##}"));
        if (p.DcOn) parts.Add(string.Create(Inv, $"devocub {p.DcHz:0} Hz") + (p.DcPredict ? " predict" : ""));
        else if (p.RsOn) parts.Add(string.Create(Inv, $"resample {p.RsHz:0} Hz"));
        return string.Join(", ", parts);
    }

    public static string ScreenLabel(Profile p) => string.Create(Inv, $"screen {p.Display.W:0}x{p.Display.H:0}");
}
