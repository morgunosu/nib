using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nib;

/// <summary>
/// osu!stable on this pc: where it is, its settings file, its replays and its beatmap list. Read only. The folder is
/// the one the player chose (osu.conf) while it looks like osu!'s, else the one nib finds by itself.
/// </summary>
public static class OsuLocal
{
    private static string? dir;
    private static bool looked;
    private static readonly object Gate = new();

    /// <summary>%APPDATA%\nib\osu.conf: "folder &lt;path&gt;", the osu! folder the player chose. No line: nib finds osu! itself.</summary>
    public static string SettingsFile { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "osu.conf");

    public static string? Dir
    {
        get
        {
            lock (Gate)
            {
                if (!looked)
                {
                    looked = true;
                    dir = Chosen is { } c && Looks(c) ? c : Find();
                }
                return dir;
            }
        }
    }

    /// <summary>The folder the player chose, null when they let nib find osu!.</summary>
    public static string? Chosen
    {
        get
        {
            try
            {
                foreach (var raw in File.ReadLines(SettingsFile))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("folder ", StringComparison.Ordinal) && line[7..].Trim() is { Length: > 0 } path) return path;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* none chosen */ }
            return null;
        }
    }

    /// <summary>Where nib finds osu! by itself: osu!'s registry entry (the one osu:// links open), else %LOCALAPPDATA%\osu!.</summary>
    public static string? Found => Find();

    /// <summary>
    /// The player's choice: a folder (osu!'s own when they picked its Songs, Data or Data\r, or the folder osu! sits in),
    /// or null to let nib find osu! again. False, and nothing changes, when the folder does not look like osu!stable's.
    /// </summary>
    public static bool Choose(string? picked, out string? folder)
    {
        folder = picked == null ? null : OsuFolderOf(picked);
        if (picked != null && folder == null) return false;
        StatsStore.WriteAtomic(SettingsFile, "# nib: the osu! folder the player chose. no folder line: nib finds osu! itself.\n" +
                                             (folder != null ? $"folder {folder}\n" : ""));
        Forget();
        return true;
    }

    /// <summary>Look for the folder again on the next use.</summary>
    public static void Forget()
    {
        lock (Gate) (looked, dir) = (false, null);
    }

    /// <summary>osu!'s folder for a folder the player picked: itself, one or two up (Songs, Data, Data\r), or an "osu!" in it.</summary>
    public static string? OsuFolderOf(string picked)
    {
        DirectoryInfo d;
        try { d = new DirectoryInfo(Path.GetFullPath(picked.Trim().Trim('"'))); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
        foreach (var c in new[] { d, d.Parent, d.Parent?.Parent, new DirectoryInfo(Path.Combine(d.FullName, "osu!")) })
            if (c != null && Looks(c.FullName)) return c.FullName;
        return null;
    }

    /// <summary>osu!stable's folder holds osu!.exe; a copy without the game still has osu!.db and Data.</summary>
    public static bool Looks(string folder) =>
        Directory.Exists(folder) &&
        (File.Exists(Path.Combine(folder, "osu!.exe")) || (File.Exists(Path.Combine(folder, "osu!.db")) && Directory.Exists(Path.Combine(folder, "Data"))));

    private static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"osu\shell\open\command");
            if (k?.GetValue("") is string cmd)
            {
                var exe = cmd.StartsWith('"') ? cmd[1..cmd.IndexOf('"', 1)] : cmd.Split(' ')[0];
                var d = Path.GetDirectoryName(exe);
                if (d != null && File.Exists(Path.Combine(d, "osu!.exe"))) return d;
            }
        }
        catch { /* no registry entry: try the default place */ }
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!");
        return File.Exists(Path.Combine(local, "osu!.exe")) ? local : null;
    }

    /// <summary>The player's settings (osu!.&lt;name&gt;.cfg, the newest one). Only key = value lines; nothing is written.</summary>
    public static Dictionary<string, string> Config()
    {
        var cfg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Dir == null) return cfg;
        var file = new DirectoryInfo(Dir).EnumerateFiles("osu!.*.cfg")
            .Where(f => !f.Name.Equals("osu!.cfg", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (file == null) return cfg;
        foreach (var line in File.ReadLines(file.FullName))
        {
            int eq = line.IndexOf('=');
            if (eq > 0) cfg[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return cfg;
    }

    public static string? Songs
    {
        get
        {
            if (Dir == null) return null;
            var d = Config().GetValueOrDefault("BeatmapDirectory", "Songs");
            return Path.IsPathRooted(d) ? d : Path.Combine(Dir, d);
        }
    }

    /// <summary>
    /// What osu!'s settings do to latency and to the area, one line each (ok = nothing to change). From the osu! wiki:
    /// vsync buffers 1-2 frames, windowed / borderless adds up to a frame; with raw input on, osu! scales absolute
    /// input by its sensitivity and can map it to its window, on top of the tablet area.
    /// </summary>
    public static List<(string Text, bool Ok)> Check()
    {
        var lines = new List<(string, bool)>();
        if (Dir == null) return lines;
        var c = Config();
        if (c.Count == 0) return lines;
        string Get(string k) => c.GetValueOrDefault(k, "");
        var sync = Get("FrameSync");
        if (sync.Contains("VSync", StringComparison.OrdinalIgnoreCase))
            lines.Add(("frame limiter vsync: 1-2 frames of extra latency. use optimal or unlimited.", false));
        else if (sync.Equals("Custom", StringComparison.OrdinalIgnoreCase))
            lines.Add(($"frame limiter custom, {Get("CustomFrameLimit")} fps", true));
        else if (sync.Length > 0)
            lines.Add(($"frame limiter {sync.ToLowerInvariant()}", !sync.Contains("120") && !sync.Contains("Saving", StringComparison.OrdinalIgnoreCase)));
        lines.Add(Get("Fullscreen") == "0"
            ? ("windowed / borderless: up to one frame more latency than fullscreen.", false)
            : ("fullscreen", true));
        bool raw = Get("RawInput") == "1";
        if (raw && Get("AbsoluteToOsuWindow") == "1")
            lines.Add(("raw input maps the tablet to the osu! window, on top of nib's area: turn \"map absolute input to osu! window\" off.", false));
        else if (raw && c.TryGetValue("MouseSpeed", out var ms) && double.TryParse(ms, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) && Math.Abs(speed - 1) > 0.001)
            lines.Add(($"raw input with sensitivity {speed:0.##}: it scales nib's area. set it to 1.0.", false));
        else
            lines.Add((raw ? "raw input on, sensitivity 1.0" : "raw input off", true));
        return lines;
    }

    // ------------------------------------------------------------------------------------------ beatmaps by md5

    /// <summary>Beatmap md5 -> .osu path, from osu!.db; if that file cannot be read, by hashing Songs (cached).</summary>
    public static Dictionary<string, string> MapIndex(Action<string>? progress = null) =>
        Maps(progress).Maps.ToDictionary(kv => kv.Key, kv => kv.Value.Path, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The player's name and every osu!standard beatmap by md5, from osu!.db. Without a readable osu!.db: the maps found
    /// by hashing Songs (only their paths are known then) and no name.
    /// </summary>
    public static (string Player, Dictionary<string, MapInfo> Maps) Maps(Action<string>? progress = null)
    {
        if (Dir == null || Songs is not { } songs) return ("", new Dictionary<string, MapInfo>(StringComparer.OrdinalIgnoreCase));
        try
        {
            return ReadDbFull(Path.Combine(Dir, "osu!.db"), songs);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            var paths = HashSongs(songs, progress);
            return ("", paths.ToDictionary(kv => kv.Key, kv => MapInfo.PathOnly(kv.Value), StringComparer.OrdinalIgnoreCase));
        }
    }

    private static string Str(BinaryReader r)
    {
        byte b = r.ReadByte();
        if (b == 0) return "";
        if (b != 0x0b) throw new InvalidDataException("osu!.db: bad string");
        int len = 0, shift = 0;
        byte x;
        do
        {
            x = r.ReadByte();
            len |= (x & 0x7f) << shift;
            shift += 7;
        } while ((x & 0x80) != 0 && shift < 35);
        return Encoding.UTF8.GetString(r.ReadBytes(len));
    }

    /// <summary>osu!.db, the layout of the osu! wiki's "legacy database file structure" (versions back to 2014).</summary>
    public static Dictionary<string, string> ReadDb(string path, string songs) =>
        ReadDbFull(path, songs).Maps.ToDictionary(kv => kv.Key, kv => kv.Value.Path, StringComparer.OrdinalIgnoreCase);

    /// <summary>The player's name and the osu!standard beatmaps of osu!.db: names, difficulty, star ratings per mods, length, bpm.</summary>
    public static (string Player, Dictionary<string, MapInfo> Maps) ReadDbFull(string path, string songs)
    {
        var map = new Dictionary<string, MapInfo>(StringComparer.OrdinalIgnoreCase);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        using var r = new BinaryReader(fs);
        int version = r.ReadInt32();
        r.ReadInt32();
        r.ReadBoolean();
        r.ReadInt64();
        string player = Str(r);
        int count = r.ReadInt32();
        if (count < 0 || count > 2_000_000) throw new InvalidDataException("osu!.db: bad count");
        bool modern = version >= 20140609;
        var points = new List<(double MsPerBeat, double Offset, bool Red)>();
        for (int i = 0; i < count; i++)
        {
            if (version < 20191106) r.ReadInt32();
            string artist = Str(r);
            Str(r);
            string title = Str(r);
            Str(r);
            string creator = Str(r), diff = Str(r);
            Str(r);                           // audio file
            string md5 = Str(r), file = Str(r);
            byte status = r.ReadByte();
            int circles = r.ReadUInt16(), sliders = r.ReadUInt16(), spinners = r.ReadUInt16();
            r.ReadInt64();                    // modified
            double ar, cs, hp, od;
            if (modern) (ar, cs, hp, od) = (r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            else (ar, cs, hp, od) = (r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
            r.ReadDouble();                   // slider velocity
            Dictionary<int, double>? stars = null;
            if (modern)
                for (int m = 0; m < 4; m++)
                {
                    int n = r.ReadInt32();
                    if (n < 0 || n > 4096) throw new InvalidDataException("osu!.db: bad star ratings");
                    for (int k = 0; k < n; k++)
                    {
                        r.ReadByte();
                        int mods = r.ReadInt32();
                        byte type = r.ReadByte();
                        double sr = type == 0x0c ? r.ReadSingle() : type == 0x0d ? r.ReadDouble()
                            : throw new InvalidDataException("osu!.db: bad star rating");
                        if (m == 0) (stars ??= [])[mods] = sr;  // osu!standard; the other three are taiko, catch, mania
                    }
                }
            int drain = r.ReadInt32(), total = r.ReadInt32();
            r.ReadInt32();                    // preview
            int np = r.ReadInt32();
            if (np < 0 || np > 100_000) throw new InvalidDataException("osu!.db: bad timing points");
            points.Clear();
            for (int k = 0; k < np; k++) points.Add((r.ReadDouble(), r.ReadDouble(), r.ReadBoolean()));
            int beatmapId = r.ReadInt32(), setId = r.ReadInt32();
            r.ReadBytes(4 + 4 + 2 + 4);       // thread id, grades, offset, stack leniency
            byte mode = r.ReadByte();
            Str(r);
            Str(r);
            r.ReadInt16();
            Str(r);
            r.ReadBytes(1 + 8 + 1);           // unplayed, last played, osz2
            string folder = Str(r);
            r.ReadBytes(8 + 5);               // last checked, ignore / disable flags
            if (!modern) r.ReadInt16();
            r.ReadBytes(4 + 1);               // last modified, mania scroll speed
            if (md5.Length != 32) throw new InvalidDataException("osu!.db: bad md5");
            if (mode == 0 && file.Length > 0)
                map[md5] = new MapInfo(Path.Combine(songs, folder, file), artist, title, diff, creator, beatmapId, setId, status,
                                       circles, sliders, spinners, ar, cs, hp, od, drain, total, MainBpm(points, total),
                                       (IReadOnlyDictionary<int, double>?)stars ?? MapInfo.NoStars);
        }
        return (player, map);
    }

    /// <summary>The bpm the map spends the most time in (uninherited timing points only), NaN without any.</summary>
    public static double MainBpm(IReadOnlyList<(double MsPerBeat, double Offset, bool Red)> points, double totalMs)
    {
        var reds = points.Where(p => p.Red && p.MsPerBeat > 0).OrderBy(p => p.Offset).ToList();
        if (reds.Count == 0) return double.NaN;
        var time = new Dictionary<double, double>();
        for (int i = 0; i < reds.Count; i++)
        {
            double end = i + 1 < reds.Count ? reds[i + 1].Offset : Math.Max(totalMs, reds[i].Offset);
            double bpm = Math.Round(60000 / reds[i].MsPerBeat, 1);
            time[bpm] = time.GetValueOrDefault(bpm) + Math.Max(1, end - reds[i].Offset);
        }
        return time.MaxBy(kv => kv.Value).Key;
    }

    private static Dictionary<string, string> HashSongs(string songs, Action<string>? progress)
    {
        var cacheFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nib", "songs.idx");
        var cache = new Dictionary<string, (long Size, long Ticks, string Md5)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.ReadLines(cacheFile))
            {
                var p = line.Split('\t');
                if (p.Length == 4) cache[p[0]] = (long.Parse(p[1], CultureInfo.InvariantCulture), long.Parse(p[2], CultureInfo.InvariantCulture), p[3]);
            }
        }
        catch { /* first run */ }
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(songs, "*.osu", SearchOption.AllDirectories))
        {
            var fi = new FileInfo(f);
            long ticks = fi.LastWriteTimeUtc.Ticks;
            string md5 = cache.TryGetValue(f, out var c) && c.Size == fi.Length && c.Ticks == ticks
                ? c.Md5
                : Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(f)));
            map[md5] = f;
            lines.Add($"{f}\t{fi.Length}\t{ticks}\t{md5}");
            if (++n % 1000 == 0) progress?.Invoke($"indexing your maps: {n}");
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            File.WriteAllLines(cacheFile, lines);
        }
        catch { /* only a cache */ }
        return map;
    }
}

/// <summary>
/// One osu!standard difficulty as osu!.db knows it. Stars: osu!'s own star rating per difficulty-changing mod mix
/// (speed and size mods; newer osu!.db files rate hidden and flashlight too); DrainS: seconds of play without breaks, at 1x.
/// </summary>
public sealed record MapInfo(string Path, string Artist, string Title, string Version, string Creator, int BeatmapId, int SetId,
                             byte Status, int Circles, int Sliders, int Spinners, double AR, double CS, double HP, double OD,
                             double DrainS, double TotalMs, double Bpm, IReadOnlyDictionary<int, double> Stars)
{
    public static readonly IReadOnlyDictionary<int, double> NoStars = new Dictionary<int, double>();

    public static MapInfo PathOnly(string path) =>
        new(path, "", "", "", "", 0, 0, 0, 0, 0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, NoStars);

    public string Name => $"{Artist} - {Title} [{Version}]";

    /// <summary>osu!'s star rating with these mods, NaN when osu! has not rated that mix.</summary>
    public double StarsFor(int mods)
    {
        int key = mods & (Osu.ModEasy | Osu.ModHardRock | Osu.ModDoubleTime | Osu.ModHalfTime | Osu.ModHidden | Osu.ModFlashlight);
        if ((mods & Osu.ModNightcore) != 0) key |= Osu.ModDoubleTime;
        if (Stars.TryGetValue(key, out var s)) return s;
        key &= ~(Osu.ModHidden | Osu.ModFlashlight);  // an older osu!.db rates the speed and size mods only
        return Stars.TryGetValue(key, out s) ? s : double.NaN;
    }
}

/// <summary>An osu! replay (.osr): the header (player, hit counts, score, mods, time) and the cursor / key frames.</summary>
public sealed class Replay
{
    public int Mode, Version, Mods;
    public double LazerAccuracy = double.NaN;
    public bool ModernLazer;
    public string MapMd5 = "", Player = "";
    public int N300, N100, N50, NGeki, NKatu, NMiss, Score, Combo;
    public bool Perfect;
    public DateTime Played;
    private byte[]? data;

    /// <summary>osu!standard accuracy, 0..1.</summary>
    public double Accuracy
    {
        get
        {
            if (double.IsFinite(LazerAccuracy)) return LazerAccuracy;
            int n = N300 + N100 + N50 + NMiss;
            return n == 0 ? 0 : (300.0 * N300 + 100.0 * N100 + 50.0 * N50) / (300.0 * n);
        }
    }

    public static Replay Read(string path, bool headerOnly = false)
    {
        using var fs = File.OpenRead(path);
        using var r = new BinaryReader(fs);
        var rp = new Replay { Mode = r.ReadByte(), Version = r.ReadInt32() };
        rp.MapMd5 = Str(r);
        rp.Player = Str(r);
        Str(r);                      // replay md5
        rp.N300 = r.ReadUInt16();
        rp.N100 = r.ReadUInt16();
        rp.N50 = r.ReadUInt16();
        rp.NGeki = r.ReadUInt16();
        rp.NKatu = r.ReadUInt16();
        rp.NMiss = r.ReadUInt16();
        rp.Score = r.ReadInt32();
        rp.Combo = r.ReadUInt16();
        rp.Perfect = r.ReadByte() != 0;
        rp.Mods = r.ReadInt32();
        Str(r);                      // life bar
        long ticks = r.ReadInt64();
        rp.Played = ticks > 0 && ticks < DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.MinValue;
        int len = r.ReadInt32();
        if (len < 0 || len > 64 << 20) throw new InvalidDataException("replay: bad length");
        if (len > fs.Length - fs.Position) throw new EndOfStreamException("incomplete replay");
        if (!headerOnly) rp.data = r.ReadBytes(len);
        return rp;
    }

    private static string Str(BinaryReader r)
    {
        byte b = r.ReadByte();
        if (b == 0) return "";
        if (b != 0x0b) throw new InvalidDataException("replay: bad string");
        int len = 0, shift = 0;
        byte x;
        do
        {
            x = r.ReadByte();
            len |= (x & 0x7f) << shift;
            shift += 7;
        } while ((x & 0x80) != 0 && shift < 35);
        if (len < 0 || len > 8 << 20 || len > r.BaseStream.Length - r.BaseStream.Position)
            throw new InvalidDataException("replay: invalid text length");
        return Encoding.UTF8.GetString(r.ReadBytes(len));
    }

    /// <summary>Cursor track (song time, osu px) and the times a key or mouse button went down.</summary>
    public (List<TrackPoint> Track, List<double> Presses) Frames(List<string>? keysDown = null, List<byte>? held = null,
        List<int>? pressFrames = null)
    {
        var track = new List<TrackPoint>();
        var presses = new List<double>();
        if (data == null || data.Length == 0) return (track, presses);
        ReadOnlySpan<byte> text = Lzma.Decode(data);
        // ASCII frame fields are valid UTF-8. Keep only the first four fields.
        Span<Range> fields = stackalloc Range[4];
        double t = 0;
        bool left = false, right = false;
        foreach (var range in text.Split((byte)','))
        {
            var frame = text[range];
            int n = 0;
            foreach (var field in frame.Split((byte)'|'))
            {
                fields[n++] = field;
                if (n == fields.Length) break;
            }
            if (n < fields.Length ||
                !long.TryParse(frame[fields[0]], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) || w == -12345) continue;
            t += w;
            if (!float.TryParse(frame[fields[1]], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !float.TryParse(frame[fields[2]], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !int.TryParse(frame[fields[3]], NumberStyles.Integer, CultureInfo.InvariantCulture, out var keys)) continue;
            if (track.Count > 0 && t < track[^1].T) continue;  // the lead-in frames go back in time
            if (!float.IsFinite(x) || !float.IsFinite(y))
                throw new InvalidDataException("replay: invalid cursor coordinates");
            track.Add(new TrackPoint(t, x, y));
            // stable also sets the mouse bit for a keyboard press. Keep physical
            // inputs separate, one state per accepted frame (including releases).
            held?.Add((byte)(((keys & 4) != 0 ? 1 : (keys & 1) != 0 ? 4 : 0) |
                             ((keys & 8) != 0 ? 2 : (keys & 2) != 0 ? 8 : 0)));
            bool l = (keys & 1) != 0, rt = (keys & 2) != 0;  // M1 is set with K1, M2 with K2
            if ((l && !left) || (rt && !right))
            {
                presses.Add(t);
                pressFrames?.Add(track.Count - 1);
                keysDown?.Add(l && !left && rt && !right ? "both" :
                    l && !left ? ((keys & 4) != 0 ? "k1" : "m1") : ((keys & 8) != 0 ? "k2" : "m2"));
            }
            left = l;
            right = rt;
        }
        return (track, presses);
    }
}

/// <summary>What the player's own replays say about the area: the snap analysis on the jumps of real plays.</summary>
public sealed record ReplayReport(SnapResult Result, int Replays, int Maps, int Jumps, DateTime From, DateTime To,
                                  double ErrorRms, double Radius, int Skipped);

public static class Replays
{
    public static string? Folder => OsuLocal.Dir is { } d ? Path.Combine(d, "Data", "r") : null;

    /// <summary>The newest <paramref name="count"/> osu!standard replays whose map is in Songs (not autoplay / autopilot / cinema).</summary>
    public static ReplayReport? Analyze(int count, Action<string> progress)
    {
        var lazer = Lazer.Read();
        var files = Folder is { } folder && Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles("*.osr") : Enumerable.Empty<FileInfo>();
        files = files.Concat(lazer.Scores.Values.Where(x => x.Pass).Select(x => x.File))
            .OrderByDescending(f => lazer.Scores.TryGetValue(f.Name, out var score) ? score.Time : f.LastWriteTimeUtc);
        progress("reading osu! maps");
        var (player, stable) = OsuLocal.Maps(progress);
        var index = stable.ToDictionary(x => x.Key, x => x.Value.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in lazer.Maps)
            if (!index.TryGetValue(pair.Key, out var path) || !File.Exists(path)) index[pair.Key] = pair.Value.Path;
        var seen = new HashSet<(string,DateTime,int)>();
        var maps = new Dictionary<string, Beatmap?>(StringComparer.OrdinalIgnoreCase);
        var trials = new List<SnapTrial>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int replays = 0, skipped = 0;
        DateTime from = DateTime.MaxValue, to = DateTime.MinValue;
        double errSum = 0, radiusSum = 0;
        int errN = 0;
        const int notOwnAim = Osu.ModAutoplay | Osu.ModAutopilot | Osu.ModCinema | Osu.ModTarget;
        foreach (var f in files)
        {
            if (replays >= count) break;
            try
            {
                var rp = Replay.Read(f.FullName);
                string owner = lazer.Scores.ContainsKey(f.Name) ? lazer.Player : player;
                if ((owner.Length > 0 && !owner.Equals(rp.Player, StringComparison.OrdinalIgnoreCase)) ||
                    !seen.Add((rp.MapMd5, rp.Played, rp.Mods)) || rp.Mode != 0 || (rp.Mods & notOwnAim) != 0 || !index.TryGetValue(rp.MapMd5, out var mapPath))
                {
                    skipped++;
                    continue;
                }
                if (!maps.TryGetValue(rp.MapMd5, out var bm))
                {
                    bm = File.Exists(mapPath) ? Beatmap.Parse(File.ReadAllText(mapPath)) : null;
                    maps[rp.MapMd5] = bm;
                }
                if (bm == null || bm.Mode != 0)
                {
                    skipped++;
                    continue;
                }
                progress($"replay {replays + 1}/{count}: {bm.Name}");
                var (track, presses) = rp.Frames();
                double rate = Osu.Rate(rp.Mods);
                var (cs, od) = Osu.Apply(rp.Mods, bm.CS, bm.OD);
                var notes = Notes(bm, (rp.Mods & Osu.ModHardRock) != 0, rate);
                double radius = Osu.Radius(cs);
                // the area from where the cursor turned on each note: a key press tends to come a little before the turn,
                // which would read as undershoot. the presses only give the click accuracy below.
                var land = Aim.Landings(notes, track, null, radius, Osu.Window50(od));
                var clicks = Aim.Landings(notes, track, presses, radius, Osu.Window50(od));
                var t = Aim.SnapTrials(notes, land, maxGap: Aim.MaxGap * rate);
                if (t.Count == 0)
                {
                    skipped++;
                    continue;
                }
                trials.AddRange(t);
                for (int i = 0; i < notes.Count; i++)
                    if (clicks[i].Pressed)
                    {
                        errSum += Sq(clicks[i].X - notes[i].X) + Sq(clicks[i].Y - notes[i].Y);
                        errN++;
                    }
                radiusSum += radius;
                replays++;
                used.Add(rp.MapMd5);
                if (rp.Played > DateTime.MinValue)
                {
                    if (rp.Played < from) from = rp.Played;
                    if (rp.Played > to) to = rp.Played;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }
        if (replays == 0) return null;
        return new ReplayReport(Snap.Analyze(trials), replays, used.Count, trials.Count, from.ToLocalTime(), to.ToLocalTime(),
                                errN > 0 ? Math.Sqrt(errSum / errN) : 0, radiusSum / replays, skipped);
    }

    /// <summary>
    /// Every circle and slider head on song time, chained into runs: a run ends after a slider or spinner (the next
    /// jump starts from the slider's end, not its head) and at a pause. Hard rock flips the map upside down.
    /// </summary>
    public static List<AimNote> Notes(Beatmap b, bool hardRock, double rate)
    {
        var notes = new List<AimNote>();
        int run = 0;
        HitObject? prev = null;
        foreach (var o in b.Objects)
        {
            if (prev is { } p && (p.Slider || p.Spinner || o.T - p.T > Aim.MaxGap * rate)) run++;
            prev = o;
            if (o.Spinner) continue;
            notes.Add(new AimNote(o.T, o.X, hardRock ? 384 - o.Y : o.Y, run));
        }
        return notes;
    }

    private static double Sq(double v) => v * v;
}
