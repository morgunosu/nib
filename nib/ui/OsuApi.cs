using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Nib;

/// <summary>
/// The osu! api settings: the client id and the player's osu! name in %APPDATA%\nib\osu-api.conf; the client secret
/// is kept by Windows' credential manager (<see cref="SecretStore"/>), never in a file.
/// </summary>
public sealed class ApiSettings
{
    public string ClientId = "";
    public string User = "";
    public bool Sync = true;

    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "osu-api.conf");

    public static ApiSettings Load(string? file = null)
    {
        var s = new ApiSettings();
        try
        {
            foreach (var raw in File.ReadLines(file ?? DefaultFile))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int sp = line.IndexOf(' ');
                string key = sp < 0 ? line : line[..sp], value = sp < 0 ? "" : line[(sp + 1)..].Trim();
                switch (key)
                {
                    case "client_id": s.ClientId = value; break;
                    case "user": s.User = value; break;
                    case "sync": s.Sync = value != "off"; break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* not set up yet */ }
        return s;
    }

    public void Save(string? file = null) => StatsStore.WriteAtomic(file ?? DefaultFile,
        "# nib: the osu! api. the client secret is not here: windows' credential manager keeps it (\"" + SecretStore.Target + "\").\n" +
        $"client_id {ClientId.Trim()}\nuser {User.Trim()}\nsync {(Sync ? "on" : "off")}\n");
}

/// <summary>
/// A secret in Windows' credential manager: a generic credential of this user, readable only by them (control panel,
/// credential manager, windows credentials shows it and can remove it).
/// </summary>
public static class SecretStore
{
    public const string Target = "nib osu! api";
    private const uint CredTypeGeneric = 1, CredPersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public uint LastWrittenLow, LastWrittenHigh;  // FILETIME
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    public static void Save(string user, string secret, string target = Target)
    {
#if NIB_LINUX
        LinuxDesktop.Secret("store",target,Convert.ToBase64String(Encoding.UTF8.GetBytes(user+"\n"+secret)));
        return;
#else
        var blob = Encoding.Unicode.GetBytes(secret);
        IntPtr blobPtr = Marshal.AllocHGlobal(Math.Max(1, blob.Length)), targetPtr = Marshal.StringToHGlobalUni(target), userPtr = Marshal.StringToHGlobalUni(user);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var c = new Credential
            {
                Type = CredTypeGeneric, TargetName = targetPtr, CredentialBlobSize = (uint)blob.Length, CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine, UserName = userPtr,
            };
            if (!CredWrite(ref c, 0)) throw new IOException($"windows' credential manager refused the secret (error {Marshal.GetLastWin32Error()})");
        }
        finally
        {
            Marshal.Copy(new byte[blob.Length], 0, blobPtr, blob.Length);  // no copy of the secret left behind
            Array.Clear(blob);
            Marshal.FreeHGlobal(blobPtr);
            Marshal.FreeHGlobal(targetPtr);
            Marshal.FreeHGlobal(userPtr);
        }
#endif
    }

    /// <summary>The user name and secret stored under target, null when there is none.</summary>
    public static (string User, string Secret)? Load(string target = Target)
    {
#if NIB_LINUX
        var result=LinuxDesktop.Secret("lookup",target);
        if (string.IsNullOrWhiteSpace(result)) return null;
        var pair=Encoding.UTF8.GetString(Convert.FromBase64String(result)).Split('\n',2);
        return pair.Length==2 ? (pair[0],pair[1]) : null;
#else
        if (!CredRead(target, CredTypeGeneric, 0, out var ptr)) return null;
        try
        {
            var c = Marshal.PtrToStructure<Credential>(ptr);
            string secret = c.CredentialBlobSize == 0 || c.CredentialBlob == IntPtr.Zero ? "" : Marshal.PtrToStringUni(c.CredentialBlob, (int)c.CredentialBlobSize / 2);
            string user = c.UserName == IntPtr.Zero ? "" : Marshal.PtrToStringUni(c.UserName) ?? "";
            return (user, secret);
        }
        finally
        {
            CredFree(ptr);
        }
#endif
    }
    public static void DeleteChecked(string target = Target)
    {
        if (Delete(target)) return;
#if !NIB_LINUX
        int error = Marshal.GetLastWin32Error();
        if (error == 1168) return; // ERROR_NOT_FOUND
        throw new IOException($"credential manager error {error}");
#else
        throw new IOException("could not remove stored secret");
#endif
    }

    public static bool Delete(string target = Target) =>
#if NIB_LINUX
        LinuxDesktop.Secret("clear",target)!=null;
#else
        CredDelete(target, CredTypeGeneric, 0);
#endif
}

/// <summary>Reading the osu! api's json: missing or null fields give 0, NaN, "" or null instead of throwing.</summary>
internal static class J
{
    public static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    public static JsonElement? Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v : null;

    public static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public static double Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return double.NaN;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
    }

    public static long Long(JsonElement e, string name, long missing = 0)
    {
        double d = Num(e, name);
        return double.IsFinite(d) ? (long)Math.Round(d) : missing;
    }

    public static int Int(JsonElement e, string name, int missing = 0) => (int)Math.Clamp(Long(e, name, missing), int.MinValue, int.MaxValue);

    public static bool? Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    public static DateTime? Time(JsonElement e, string name) =>
        DateTime.TryParse(Str(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : null;
}

/// <summary>
/// One osu!standard score from the osu! server, a pass or a fail. Ended: when the play ended (utc). Stars, Length
/// (seconds of play), Bpm, CS, AR, OD: with the mods played, from osu!.db when the map is on this pc, else from the
/// server. Recent: it came with the player's recent scores, so it is part of a complete day; Best: one of their top
/// plays (those alone say nothing about a day).
/// </summary>
public sealed class ServerScore
{
    public long Id, UserId;
    public DateTime Ended;
    public bool Passed = true, Perfect, Recent, Best;
    // Transient estimate from the local map. Never rewrites history.
    public double? PlayedSeconds;
    public int Judged => N300 + N100 + N50 + NMiss;
    /// <summary>Columns a newer nib wrote after these: kept as they are.</summary>
    public string Extra = "";
    public string Md5 = "", Rank = "", Title = "";
    public int BeatmapId, Mods, N300, N100, N50, NMiss, Combo, Objects;
    public long Score;
    public double Pp = double.NaN, Stars = double.NaN, Length = double.NaN, Bpm = double.NaN, CS = double.NaN, AR = double.NaN, OD = double.NaN;

    // the map as the server describes it, without mods (only while a sync fills the fields above)
    internal double MapStars = double.NaN, MapLength = double.NaN, MapBpm = double.NaN, MapCS = double.NaN, MapAR = double.NaN, MapOD = double.NaN;

    public double Accuracy
    {
        get
        {
            int n = N300 + N100 + N50 + NMiss;
            return n == 0 ? double.NaN : (300.0 * N300 + 100.0 * N100 + 50.0 * N50) / (300.0 * n);
        }
    }

    /// <summary>How much of the map was played: its hits and misses against its objects (a fail stops early).</summary>
    public double Done => Objects > 0 ? Math.Min(1, (N300 + N100 + N50 + NMiss) / (double)Objects) : Passed ? 1 : double.NaN;

    private const int Columns = 26;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string F(double v) => double.IsFinite(v) ? v.ToString("G9", Inv) : "nan";
    private static double D(string s) => s == "nan" ? double.NaN : double.Parse(s, NumberStyles.Float, Inv);
    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public const string Header = "# id user ended passed recent best md5 beatmap mods n300 n100 n50 nmiss combo perfect objects score pp rank stars length bpm cs ar od title";

    public string ToLine() => string.Join('\t',
        Id.ToString(Inv), UserId.ToString(Inv), Ended.Ticks.ToString(Inv), Passed ? "1" : "0", Recent ? "1" : "0", Best ? "1" : "0", Md5, BeatmapId.ToString(Inv),
        Mods.ToString(Inv), N300.ToString(Inv), N100.ToString(Inv), N50.ToString(Inv), NMiss.ToString(Inv), Combo.ToString(Inv),
        Perfect ? "1" : "0", Objects.ToString(Inv), Score.ToString(Inv), F(Pp), Rank.Length > 0 ? Clean(Rank) : "-", F(Stars), F(Length), F(Bpm),
        F(CS), F(AR), F(OD), Clean(Title)) + (Extra.Length > 0 ? "\t" + Extra : "");

    public static ServerScore? Parse(string line)
    {
        if (line.StartsWith('#')) return null;
        var a = line.Split('\t');
        if (a.Length < Columns) return null;  // more: a newer nib's columns, kept in Extra
        try
        {
            return new ServerScore
            {
                Id = long.Parse(a[0], Inv), UserId = long.Parse(a[1], Inv), Ended = new DateTime(long.Parse(a[2], Inv), DateTimeKind.Utc), Passed = a[3] == "1",
                Recent = a[4] == "1", Best = a[5] == "1", Md5 = a[6], BeatmapId = int.Parse(a[7], Inv), Mods = int.Parse(a[8], Inv), N300 = int.Parse(a[9], Inv),
                N100 = int.Parse(a[10], Inv), N50 = int.Parse(a[11], Inv), NMiss = int.Parse(a[12], Inv), Combo = int.Parse(a[13], Inv),
                Perfect = a[14] == "1", Objects = int.Parse(a[15], Inv), Score = long.Parse(a[16], Inv), Pp = D(a[17]), Rank = a[18] == "-" ? "" : a[18],
                Stars = D(a[19]), Length = D(a[20]), Bpm = D(a[21]), CS = D(a[22]), AR = D(a[23]), OD = D(a[24]), Title = a[25],
                Extra = a.Length > Columns ? string.Join('\t', a[Columns..]) : "",
            };
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>osu!'s mod acronyms as stable's bits (nightcore and perfect carry dt and sd, like stable); others are dropped.</summary>
    private static readonly Dictionary<string, int> ModBits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NF"] = 1, ["EZ"] = 2, ["TD"] = 4, ["HD"] = 8, ["HR"] = 16, ["SD"] = 32, ["DT"] = 64, ["RX"] = 128, ["HT"] = 256,
        ["NC"] = 512 | 64, ["FL"] = 1024, ["AT"] = 2048, ["SO"] = 4096, ["AP"] = 8192, ["PF"] = 16384 | 32, ["CN"] = 4194304, ["TP"] = 8388608,
    };

    public static int ModsOf(JsonElement m)
    {
        if (m.ValueKind == JsonValueKind.Number) return m.TryGetInt32(out var bits) ? bits : 0;
        if (m.ValueKind != JsonValueKind.Array) return 0;
        int mods = 0;
        foreach (var x in m.EnumerateArray())
        {
            string a = x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : x.ValueKind == JsonValueKind.Object ? J.Str(x, "acronym") : "";
            if (ModBits.TryGetValue(a, out var bit)) mods |= bit;
        }
        return mods;
    }

    /// <summary>
    /// A score as the api sends it: the current format (x-api-version 20220705: ended_at, statistics great / ok / meh /
    /// miss, mods as objects, legacy_perfect) or the old one (created_at, count_300..., mods as strings, perfect).
    /// Null when it is not osu!standard or misses its id or time.
    /// </summary>
    public static ServerScore? FromJson(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        if (J.Int(e, "ruleset_id", J.Int(e, "mode_int", 0)) != 0) return null;
        var s = new ServerScore { Id = J.Long(e, "id"), UserId = J.Long(e, "user_id") };
        var ended = J.Time(e, "ended_at") ?? J.Time(e, "created_at");
        if (s.Id <= 0 || ended == null) return null;
        s.Ended = ended.Value;
        s.Passed = J.Bool(e, "passed") ?? true;
        if (J.Obj(e, "statistics") is { } st)
        {
            if (st.TryGetProperty("count_300", out _))
                (s.N300, s.N100, s.N50, s.NMiss) = (J.Int(st, "count_300"), J.Int(st, "count_100"), J.Int(st, "count_50"), J.Int(st, "count_miss"));
            else
                (s.N300, s.N100, s.N50, s.NMiss) = (J.Int(st, "great"), J.Int(st, "ok"), J.Int(st, "meh"), J.Int(st, "miss"));
        }
        s.Combo = J.Int(e, "max_combo");
        s.Perfect = J.Bool(e, "legacy_perfect") ?? J.Bool(e, "perfect") ?? J.Bool(e, "is_perfect_combo") ?? false;
        long legacy = J.Long(e, "legacy_total_score"), old = J.Long(e, "score");
        s.Score = legacy > 0 ? legacy : old > 0 ? old : J.Long(e, "total_score");
        s.Pp = J.Num(e, "pp");
        s.Rank = J.Str(e, "rank");
        if (e.TryGetProperty("mods", out var mods)) s.Mods = ModsOf(mods);
        string version = "";
        if (J.Obj(e, "beatmap") is { } b)
        {
            s.Md5 = J.Str(b, "checksum").ToLowerInvariant();
            s.BeatmapId = J.Int(b, "id");
            s.Objects = J.Int(b, "count_circles") + J.Int(b, "count_sliders") + J.Int(b, "count_spinners");
            version = J.Str(b, "version");
            (s.MapStars, s.MapLength, s.MapBpm) = (J.Num(b, "difficulty_rating"), J.Num(b, "hit_length"), J.Num(b, "bpm"));
            (s.MapCS, s.MapAR, s.MapOD) = (J.Num(b, "cs"), J.Num(b, "ar"), J.Num(b, "accuracy"));
        }
        if (s.BeatmapId == 0) s.BeatmapId = J.Int(e, "beatmap_id");
        s.Title = J.Obj(e, "beatmapset") is { } set ? $"{J.Str(set, "artist")} - {J.Str(set, "title")} [{version}]"
            : version.Length > 0 ? $"[{version}]" : $"beatmap {s.BeatmapId}";
        return s;
    }

    /// <summary>The mods that change a map's star rating in osu!'s calculation.</summary>
    public const int StarMods = Osu.ModEasy | Osu.ModHidden | Osu.ModHardRock | Osu.ModDoubleTime | Osu.ModHalfTime | Osu.ModNightcore | Osu.ModFlashlight;

    /// <summary>
    /// The map's numbers with the mods played: osu!.db's when the map is on this pc (the same as the replays get),
    /// else the server's. Returns true when the star rating with these mods still has to come from the server.
    /// </summary>
    public bool Fill(MapInfo? info)
    {
        double rate = Osu.Rate(Mods);
        bool hr = (Mods & Osu.ModHardRock) != 0, ez = (Mods & Osu.ModEasy) != 0;
        double drain = info is { DrainS: > 0 } ? info.DrainS : MapLength;
        double bpm = info != null && double.IsFinite(info.Bpm) ? info.Bpm : MapBpm;
        double cs = info != null && double.IsFinite(info.CS) ? info.CS : MapCS, od = info != null && double.IsFinite(info.OD) ? info.OD : MapOD;
        double ar = info != null && double.IsFinite(info.AR) ? info.AR : MapAR;
        Length = drain / rate;
        Bpm = bpm * rate;
        (CS, OD) = double.IsFinite(cs) && double.IsFinite(od) ? Osu.Apply(Mods, cs, od) : (cs, od);
        AR = hr ? Math.Min(10, ar * 1.4) : ez ? ar * 0.5 : ar;
        if (Objects == 0 && info != null) Objects = info.Circles + info.Sliders + info.Spinners;
        if (info != null && Title.StartsWith("beatmap ", StringComparison.Ordinal) && info.Title.Length > 0) Title = info.Name;
        Stars = info?.StarsFor(Mods) ?? double.NaN;
        if (double.IsFinite(Stars)) return false;
        if ((Mods & StarMods) == 0)
        {
            Stars = MapStars;
            return false;
        }
        return BeatmapId > 0;
    }
}

/// <summary>A moment of a player's profile on the server (pp, ranks, accuracy, play count, play time in seconds).</summary>
public readonly record struct ProfilePoint(DateTime Time, long User, double Pp, int Rank, int CountryRank, double Accuracy, int PlayCount, long PlayTime)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const string Header = "# nib: the osu! profile over time, a line when something moved (or 6 hours on)\n# time user pp rank country_rank accuracy play_count play_time\n";

    private static string F(double v) => double.IsFinite(v) ? v.ToString("G9", Inv) : "nan";
    private static double D(string s) => s == "nan" ? double.NaN : double.Parse(s, NumberStyles.Float, Inv);

    public string ToLine() => string.Join('\t', Time.Ticks.ToString(Inv), User.ToString(Inv), F(Pp), Rank.ToString(Inv), CountryRank.ToString(Inv),
                                         F(Accuracy), PlayCount.ToString(Inv), PlayTime.ToString(Inv));

    /// <summary>A line of profile.tsv; null for a comment or a line nib cannot read (it stays in the file: the file only grows).</summary>
    public static ProfilePoint? Parse(string line)
    {
        if (line.StartsWith('#')) return null;
        var a = line.Split('\t');
        if (a.Length < 8) return null;
        try
        {
            return new ProfilePoint(new DateTime(long.Parse(a[0], Inv), DateTimeKind.Utc), long.Parse(a[1], Inv), D(a[2]), int.Parse(a[3], Inv),
                                    int.Parse(a[4], Inv), D(a[5]), int.Parse(a[6], Inv), long.Parse(a[7], Inv));
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

/// <summary>The player's osu!standard profile from the server, as nib last saw it.</summary>
public sealed class ServerUser
{
    public long Id;
    public string Name = "", Country = "";
    public DateTime Fetched;
    public double Pp = double.NaN, Accuracy = double.NaN, LevelProgress;
    public int Rank, CountryRank, PlayCount, Level, MaxCombo, PeakRank;
    public long PlayTime, RankedScore, TotalHits;
    public DateTime PeakDate;
    /// <summary>When nib last read the top plays (once a day is enough).</summary>
    public DateTime BestFetched;
    public int SS, SSH, S, SH, A;
    /// <summary>Global rank a day each, oldest first, the last one the day of <see cref="Fetched"/>; 0 = no rank that day.</summary>
    public int[] RankHistory = [];
    /// <summary>Plays per month since the account began (the server counts fails and retries too).</summary>
    public List<(DateTime Month, int Count)> Monthly = [];

    public ProfilePoint Point => new(Fetched, Id, Pp, Rank, CountryRank, Accuracy, PlayCount, PlayTime);

    public static ServerUser? FromJson(JsonElement e, DateTime now)
    {
        if (e.ValueKind != JsonValueKind.Object || J.Long(e, "id") <= 0) return null;
        var u = new ServerUser { Id = J.Long(e, "id"), Name = J.Str(e, "username"), Country = J.Str(e, "country_code"), Fetched = now };
        if (J.Obj(e, "statistics") is { } st)
        {
            u.Pp = J.Num(st, "pp");
            u.Rank = J.Int(st, "global_rank");
            u.CountryRank = J.Int(st, "country_rank");
            if (u.CountryRank == 0 && J.Obj(st, "rank") is { } r) u.CountryRank = J.Int(r, "country");
            double acc = J.Num(st, "accuracy"), hit = J.Num(st, "hit_accuracy");
            u.Accuracy = double.IsFinite(acc) && acc <= 1.0001 ? acc : double.IsFinite(hit) ? hit / 100 : double.NaN;
            u.PlayCount = J.Int(st, "play_count");
            u.PlayTime = J.Long(st, "play_time");
            u.RankedScore = J.Long(st, "ranked_score");
            u.TotalHits = J.Long(st, "total_hits");
            u.MaxCombo = J.Int(st, "maximum_combo");
            if (J.Obj(st, "level") is { } lv)
            {
                u.Level = J.Int(lv, "current");
                u.LevelProgress = J.Num(lv, "progress") is var p && double.IsFinite(p) ? p : 0;
            }
            if (J.Obj(st, "grade_counts") is { } g)
                (u.SS, u.SSH, u.S, u.SH, u.A) = (J.Int(g, "ss"), J.Int(g, "ssh"), J.Int(g, "s"), J.Int(g, "sh"), J.Int(g, "a"));
        }
        if (J.Obj(e, "rank_history") is { } rh && J.Arr(rh, "data") is { } data)
            u.RankHistory = data.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var v) ? Math.Max(0, v) : 0).ToArray();
        if (J.Obj(e, "rank_highest") is { } peak)
        {
            u.PeakRank = J.Int(peak, "rank");
            u.PeakDate = J.Time(peak, "updated_at") ?? default;
        }
        if (J.Arr(e, "monthly_playcounts") is { } months)
            foreach (var m in months.EnumerateArray())
                if (DateTime.TryParseExact(J.Str(m, "start_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
                    u.Monthly.Add((start, J.Int(m, "count")));
        u.Monthly.Sort((a, b) => a.Month.CompareTo(b.Month));
        return u;
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

    public string ToText()
    {
        var sb = new StringBuilder("# nib: the osu! profile as the server sent it last (osu!standard)\n");
        void L(string key, string value) => sb.Append(key).Append(' ').Append(value).Append('\n');
        string F(double v) => double.IsFinite(v) ? v.ToString("G9", Inv) : "nan";
        L("id", Id.ToString(Inv));
        L("name", Name);
        L("country", Country.Length > 0 ? Country : "-");
        L("fetched", Fetched.ToString(TimeFormat, Inv));
        L("pp", F(Pp));
        L("rank", Rank.ToString(Inv));
        L("country_rank", CountryRank.ToString(Inv));
        L("accuracy", F(Accuracy));
        L("play_count", PlayCount.ToString(Inv));
        L("play_time", PlayTime.ToString(Inv));
        L("ranked_score", RankedScore.ToString(Inv));
        L("total_hits", TotalHits.ToString(Inv));
        L("max_combo", MaxCombo.ToString(Inv));
        L("level", string.Create(Inv, $"{Level} {F(LevelProgress)}"));
        L("peak", string.Create(Inv, $"{PeakRank} {(PeakDate == default ? "-" : PeakDate.ToString(TimeFormat, Inv))}"));
        L("grades", string.Create(Inv, $"{SS} {SSH} {S} {SH} {A}"));
        L("rank_history", string.Join(',', RankHistory.Select(r => r.ToString(Inv))));
        L("monthly", string.Join(',', Monthly.Select(m => string.Create(Inv, $"{m.Month:yyyy-MM}:{m.Count}"))));
        L("best_fetched", BestFetched == default ? "-" : BestFetched.ToString(TimeFormat, Inv));
        return sb.ToString();
    }

    public static ServerUser? Parse(string text)
    {
        var u = new ServerUser();
        double D(string s) => s == "nan" ? double.NaN : double.Parse(s, NumberStyles.Float, Inv);
        DateTime T(string s) => DateTime.ParseExact(s, TimeFormat, Inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        try
        {
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int sp = line.IndexOf(' ');
                string key = sp < 0 ? line : line[..sp], v = sp < 0 ? "" : line[(sp + 1)..];
                var parts = v.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                switch (key)
                {
                    case "id": u.Id = long.Parse(v, Inv); break;
                    case "name": u.Name = v; break;
                    case "country": u.Country = v == "-" ? "" : v; break;
                    case "fetched": u.Fetched = T(v); break;
                    case "pp": u.Pp = D(v); break;
                    case "rank": u.Rank = int.Parse(v, Inv); break;
                    case "country_rank": u.CountryRank = int.Parse(v, Inv); break;
                    case "accuracy": u.Accuracy = D(v); break;
                    case "play_count": u.PlayCount = int.Parse(v, Inv); break;
                    case "play_time": u.PlayTime = long.Parse(v, Inv); break;
                    case "ranked_score": u.RankedScore = long.Parse(v, Inv); break;
                    case "total_hits": u.TotalHits = long.Parse(v, Inv); break;
                    case "max_combo": u.MaxCombo = int.Parse(v, Inv); break;
                    case "level": (u.Level, u.LevelProgress) = (int.Parse(parts[0], Inv), D(parts[1])); break;
                    case "peak":
                        u.PeakRank = int.Parse(parts[0], Inv);
                        u.PeakDate = parts[1] == "-" ? default : T(parts[1]);
                        break;
                    case "grades":
                        (u.SS, u.SSH, u.S, u.SH, u.A) = (int.Parse(parts[0], Inv), int.Parse(parts[1], Inv), int.Parse(parts[2], Inv), int.Parse(parts[3], Inv), int.Parse(parts[4], Inv));
                        break;
                    case "best_fetched": u.BestFetched = v == "-" ? default : T(v); break;
                    case "rank_history": u.RankHistory = v.Length == 0 ? [] : v.Split(',').Select(x => int.Parse(x, Inv)).ToArray(); break;
                    case "monthly":
                        u.Monthly = v.Length == 0 ? [] : v.Split(',').Select(x => x.Split(':'))
                            .Select(x => (DateTime.ParseExact(x[0], "yyyy-MM", Inv, DateTimeStyles.None), int.Parse(x[1], Inv))).ToList();
                        break;
                }
            }
        }
        catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException)
        {
            return null;
        }
        return u.Id > 0 ? u : null;
    }
}

/// <summary>A refusal or a failure of the osu! server, said for the player.</summary>
public sealed class ApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>
/// The osu! api v2 with an app of the player's own (client credentials, public scope: their profile and scores are
/// public anyway). One request at a time, at least 1.1 s apart: the api asks for no more than 60 a minute.
/// </summary>
public sealed class OsuApi : IDisposable
{
    public static readonly Uri Site = new("https://osu.ppy.sh/");
    /// <summary>Scores in the current format (ended_at, statistics by hit result, mods as objects).</summary>
    public const string ApiVersion = "20220705";

    private readonly HttpClient http;
    private readonly string clientId, secret;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? token;
    private DateTime tokenUntil, last;

    public TimeSpan Spacing = TimeSpan.FromMilliseconds(1100);
    public int Requests { get; private set; }

    public OsuApi(string clientId, string secret, HttpMessageHandler? handler = null, Uri? site = null)
    {
        this.clientId = clientId.Trim();
        this.secret = secret.Trim();
        http = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        http.BaseAddress = site ?? Site;
        http.Timeout = TimeSpan.FromSeconds(30);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("nib", Version.Number));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public void Dispose() => http.Dispose();

    /// <summary>The player's profile: by id when <paramref name="user"/> is a number, else by name.</summary>
    public async Task<ServerUser> User(string user, DateTime now, CancellationToken ct)
    {
        user = user.Trim();
        if (user.Length == 0) throw new ApiException("no osu! name to look for");
        string key = long.TryParse(user, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? user : "@" + Uri.EscapeDataString(user);
        using var doc = await Get($"api/v2/users/{key}/osu", ct, notFound: $"the server knows no player \"{user}\"");
        return ServerUser.FromJson(doc.RootElement, now) ?? throw new ApiException("the server sent a profile nib cannot read");
    }

    /// <summary>
    /// A player's scores, newest first for recent, by pp for best: up to <paramref name="max"/>, 100 a request.
    /// Stable's only (lazer counts accuracy another way); recent with fails when asked.
    /// </summary>
    public async Task<List<ServerScore>> Scores(long userId, string type, bool fails, int max, CancellationToken ct)
    {
        var list = new List<ServerScore>();
        for (int offset = 0; offset < max; offset += 100)
        {
            int limit = Math.Min(100, max - offset);
            string q = string.Create(CultureInfo.InvariantCulture, $"api/v2/users/{userId}/scores/{type}?mode=osu&legacy_only=1&limit={limit}&offset={offset}") +
                       (fails ? "&include_fails=1" : "");
            using var doc = await Get(q, ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new ApiException("the server sent scores nib cannot read");
            int n = 0;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                n++;
                if (ServerScore.FromJson(e) is { } s) list.Add(s);
            }
            if (n < limit) break;
        }
        return list;
    }

    /// <summary>A map's star rating with these mods, as the server works it out (for maps not on this pc).</summary>
    public async Task<double> Stars(int beatmapId, int mods, CancellationToken ct)
    {
        string body = string.Create(CultureInfo.InvariantCulture, $"{{\"mods\":{mods & ServerScore.StarMods},\"ruleset\":\"osu\"}}");
        using var doc = await Send(() => new HttpRequestMessage(HttpMethod.Post, $"api/v2/beatmaps/{beatmapId}/attributes")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }, ct, null);
        return J.Obj(doc.RootElement, "attributes") is { } a ? J.Num(a, "star_rating") : double.NaN;
    }

    private Task<JsonDocument> Get(string path, CancellationToken ct, string? notFound = null) =>
        Send(() => new HttpRequestMessage(HttpMethod.Get, path), ct, notFound);

    private async Task<JsonDocument> Send(Func<HttpRequestMessage> make, CancellationToken ct, string? notFound)
    {
        for (int attempt = 0; ; attempt++)
        {
            await Token(ct);
            using var req = make();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("x-api-version", ApiVersion);
            using var res = await Raw(req, ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                token = null;  // revoked or expired early: a new one, once
                continue;
            }
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
            {
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(15);
                await Task.Delay(wait < TimeSpan.FromMinutes(2) ? wait : TimeSpan.FromMinutes(2), ct);
                continue;
            }
            if (res.StatusCode == HttpStatusCode.NotFound && notFound != null) throw new ApiException(notFound, res.StatusCode);
            await Fail(res, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                throw new ApiException("the server sent something that is not json");
            }
        }
    }

    private async Task Token(CancellationToken ct)
    {
        if (token != null && DateTime.UtcNow < tokenUntil) return;
        if (clientId.Length == 0 || secret.Length == 0) throw new ApiException("the client id or the client secret is missing");
        using var req = new HttpRequestMessage(HttpMethod.Post, "oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId, ["client_secret"] = secret, ["grant_type"] = "client_credentials", ["scope"] = "public",
            }),
        };
        using var res = await Raw(req, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            throw new ApiException("the server did not take this client id and secret", res.StatusCode);
        await Fail(res, ct);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        token = J.Str(doc.RootElement, "access_token");
        if (token.Length == 0) throw new ApiException("the server sent no token");
        double life = J.Num(doc.RootElement, "expires_in");
        tokenUntil = DateTime.UtcNow + TimeSpan.FromSeconds(double.IsFinite(life) && life > 120 ? life - 60 : 600);
    }

    /// <summary>Sends one request after the spacing; a network failure becomes an <see cref="ApiException"/>.</summary>
    private async Task<HttpResponseMessage> Raw(HttpRequestMessage req, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var wait = last + Spacing - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            try
            {
                return await http.SendAsync(req, ct);
            }
            catch (HttpRequestException e)
            {
                throw new ApiException("no connection to osu.ppy.sh: " + e.Message);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ApiException("osu.ppy.sh did not answer in 30 s");
            }
            finally
            {
                last = DateTime.UtcNow;
                Requests++;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task Fail(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;
        string detail = "";
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            detail = J.Str(doc.RootElement, "error") is { Length: > 0 } err ? err : J.Str(doc.RootElement, "message");
        }
        catch (Exception e) when (e is JsonException or HttpRequestException) { }
        string what = res.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "the server refused nib's token",
            HttpStatusCode.TooManyRequests => "the server asks nib to slow down",
            >= HttpStatusCode.InternalServerError => "the osu! server has a problem",
            _ => "the server answered " + (int)res.StatusCode,
        };
        throw new ApiException(detail.Length > 0 && detail.Length < 160 ? $"{what}: {detail}" : what, res.StatusCode);
    }
}

/// <summary>
/// What nib keeps from the server, next to the replays' stats (%APPDATA%\nib\stats), for good: server.tsv, every score
/// it saw (by id; the server lists recent scores for 24 hours only), profile.tsv, the profile over time (a log, only
/// appended to), rank.tsv, the global rank by day (the server shows 90 days; nib keeps every day it saw), and
/// user.txt, the latest profile. Every line carries the account it belongs to.
/// </summary>
public static class ServerStore
{
    public static string ScoresFile => Path.Combine(StatsStore.Dir, "server.tsv");
    public static string ProfileFile => Path.Combine(StatsStore.Dir, "profile.tsv");
    public static string RankFile => Path.Combine(StatsStore.Dir, "rank.tsv");
    public static string UserFile => Path.Combine(StatsStore.Dir, "user.txt");
    private static readonly object Gate = new();
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The scores, and the lines nib cannot read (a newer nib's, a broken one): those go back into the file as they are.</summary>
    private static (List<ServerScore> Scores, List<string> Unread) ReadScores()
    {
        var scores = new List<ServerScore>();
        var unread = new List<string>();
        var ids = new HashSet<long>();
        foreach (var line in StatsStore.ReadLines(ScoresFile) ?? [])
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (ServerScore.Parse(line) is { } sc && ids.Add(sc.Id)) scores.Add(sc);
            else unread.Add(line);
        }
        return (scores, unread);
    }

    public static List<ServerScore> LoadScores()
    {
        lock (Gate) return ReadScores().Scores;
    }

    /// <summary>Adds the scores not seen before; a score seen again keeps its numbers and gains the flags (recent, best) and pp.</summary>
    public static int Merge(IEnumerable<ServerScore> fresh)
    {
        lock (Gate)
        {
            var (scores, unread) = ReadScores();
            var all = scores.ToDictionary(x => x.Id);
            int added = 0;
            bool changed = false;
            foreach (var sc in fresh)
            {
                if (all.TryGetValue(sc.Id, out var old))
                {
                    bool flags = (sc.Recent && !old.Recent) || (sc.Best && !old.Best) || (double.IsFinite(sc.Pp) && sc.Pp != old.Pp);
                    old.Recent |= sc.Recent;
                    old.Best |= sc.Best;
                    if (double.IsFinite(sc.Pp)) old.Pp = sc.Pp;
                    // A previous sync may have exhausted its map lookup budget.
                    void FillMissing(ref double value, double update)
                    {
                        if (!double.IsFinite(value) && double.IsFinite(update)) { value = update; flags = true; }
                    }
                    FillMissing(ref old.Stars, sc.Stars);
                    FillMissing(ref old.Length, sc.Length);
                    FillMissing(ref old.Bpm, sc.Bpm);
                    FillMissing(ref old.CS, sc.CS);
                    FillMissing(ref old.AR, sc.AR);
                    FillMissing(ref old.OD, sc.OD);
                    if (old.Md5.Length == 0 && sc.Md5.Length > 0) { old.Md5 = sc.Md5; flags = true; }
                    if (old.Objects == 0 && sc.Objects > 0) { old.Objects = sc.Objects; flags = true; }
                    changed |= flags;
                    continue;
                }
                all[sc.Id] = sc;
                added++;
            }
            if (added > 0 || changed)
            {
                var sb = new StringBuilder("# nib: osu! scores from the server (osu!standard, stable), every one nib saw. the server lists recent scores for 24 hours only.\n");
                sb.Append(ServerScore.Header).Append('\n');
                foreach (var sc in all.Values.OrderBy(x => x.Ended).ThenBy(x => x.Id)) sb.Append(sc.ToLine()).Append('\n');
                foreach (var line in unread) sb.Append(line).Append('\n');
                StatsStore.WriteHistory(ScoresFile, sb.ToString());
            }
            return added;
        }
    }

    public static HashSet<long> KnownIds()
    {
        lock (Gate) return ReadScores().Scores.Select(x => x.Id).ToHashSet();
    }

    public static ServerUser? LoadUser()
    {
        lock (Gate) return StatsStore.ReadLines(UserFile) is { } lines ? ServerUser.Parse(string.Join('\n', lines)) : null;
    }

    public static List<ProfilePoint> LoadProfile()
    {
        lock (Gate)
        {
            var list = new List<ProfilePoint>();
            foreach (var line in StatsStore.ReadLines(ProfileFile) ?? [])
                if (ProfilePoint.Parse(line) is { } p) list.Add(p);
            return list;
        }
    }

    /// <summary>rank.tsv: the global rank of an account on a day (utc), oldest first.</summary>
    public static List<(DateTime Day, long User, int Rank)> LoadRank()
    {
        lock (Gate) return ReadRank().Ranks.Select(kv => (kv.Key.Day, kv.Key.User, kv.Value)).OrderBy(x => x.User).ThenBy(x => x.Day).ToList();
    }

    private static (Dictionary<(long User, DateTime Day), int> Ranks, List<string> Unread) ReadRank()
    {
        var ranks = new Dictionary<(long, DateTime), int>();
        var unread = new List<string>();
        foreach (var line in StatsStore.ReadLines(RankFile) ?? [])
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var a = line.Split('\t');
            if (a.Length >= 3 && DateTime.TryParseExact(a[0], "yyyy-MM-dd", Inv, DateTimeStyles.None, out var day) &&
                long.TryParse(a[1], NumberStyles.None, Inv, out var user) && int.TryParse(a[2], NumberStyles.None, Inv, out var rank) &&
                ranks.TryAdd((user, day), rank))
                continue;
            unread.Add(line);
        }
        return (ranks, unread);
    }

    /// <summary>
    /// Keeps the profile: user.txt (the latest), a line more in profile.tsv when something moved or 6 hours passed,
    /// and the server's days of rank (its last 90, today's rank on top) into rank.tsv, where they stay.
    /// </summary>
    public static void Save(ServerUser u)
    {
        lock (Gate)
        {
            StatsStore.WriteAtomic(UserFile, u.ToText());
            var p = u.Point;
            var last = LoadProfile().LastOrDefault(x => x.User == u.Id);
            bool same = last.User == u.Id && last.Pp == p.Pp && last.Rank == p.Rank && last.CountryRank == p.CountryRank &&
                        last.PlayCount == p.PlayCount && last.PlayTime == p.PlayTime;
            if (!same || p.Time - last.Time >= TimeSpan.FromHours(6)) StatsStore.AppendLine(ProfileFile, ProfilePoint.Header, p.ToLine());

            var (ranks, unread) = ReadRank();
            bool changed = false;
            void Set(DateTime day, int rank)
            {
                if (rank <= 0 || (ranks.TryGetValue((u.Id, day), out var old) && old == rank)) return;
                ranks[(u.Id, day)] = rank;
                changed = true;
            }
            var today = u.Fetched.Date;
            int n = u.RankHistory.Length;
            for (int i = 0; i < n; i++) Set(today.AddDays(i - (n - 1)), u.RankHistory[i]);
            Set(today, u.Rank);
            if (!changed) return;
            var sb = new StringBuilder("# nib: global rank a day (utc), from the osu! server's last 90 days at each sync, kept for good\n# day user rank\n");
            foreach (var kv in ranks.OrderBy(kv => kv.Key.User).ThenBy(kv => kv.Key.Day))
                sb.Append(kv.Key.Day.ToString("yyyy-MM-dd", Inv)).Append('\t').Append(kv.Key.User.ToString(Inv)).Append('\t').Append(kv.Value.ToString(Inv)).Append('\n');
            foreach (var line in unread) sb.Append(line).Append('\n');
            StatsStore.WriteHistory(RankFile, sb.ToString());
        }
    }
}

/// <summary>
/// One round with the server: the profile, the recent scores with fails, and once a day the top 200; the maps of new
/// scores are looked up in osu!.db (loaded only then), else asked of the server. Everything new goes to <see cref="ServerStore"/>.
/// </summary>
public static class ServerSync
{
    public sealed record Result(ServerUser User, int Recent, int New, bool Best, int Requests);

    public static async Task<Result> Run(OsuApi api, string user, Func<IReadOnlyDictionary<string, MapInfo>?> maps, DateTime now,
                                         Action<string>? progress, CancellationToken ct)
    {
        progress?.Invoke("profile");
        var u = await api.User(user, now, ct);
        var old = ServerStore.LoadUser();
        var lastBest = old != null && old.Id == u.Id ? old.BestFetched : default;
        bool best = !File.Exists(ServerStore.ScoresFile) || now - lastBest >= TimeSpan.FromHours(20);
        progress?.Invoke("recent plays");
        var recent = await api.Scores(u.Id, "recent", fails: true, max: 500, ct);
        foreach (var s in recent) s.Recent = true;
        var top = new List<ServerScore>();
        if (best)
        {
            progress?.Invoke("top plays");
            top = await api.Scores(u.Id, "best", fails: false, max: 200, ct);
            foreach (var s in top) s.Best = true;
        }
        // one score per id, the flags of both lists
        var fresh = new Dictionary<long, ServerScore>();
        foreach (var s in recent.Concat(top))
        {
            if (fresh.TryGetValue(s.Id, out var x))
            {
                x.Recent |= s.Recent;
                x.Best |= s.Best;
            }
            else fresh[s.Id] = s;
        }
        var known = ServerStore.LoadScores().ToDictionary(s => s.Id);
        var todo = fresh.Values.Where(s => !known.TryGetValue(s.Id, out var previous) ||
            !double.IsFinite(previous.Stars) || previous.Md5.Length == 0 && s.Md5.Length > 0).ToList();
        if (todo.Count > 0)
        {
            progress?.Invoke("maps");
            var db = maps();
            Dictionary<int, string>? md5Of = null;
            var asked = new Dictionary<(int, int), double>();
            int questions = 0;
            foreach (var s in todo)
            {
                if (s.Md5.Length == 0 && db != null && s.BeatmapId > 0)
                {
                    // the server sent no checksum: osu!.db knows the map by its id
                    md5Of ??= db.Where(kv => kv.Value.BeatmapId > 0).GroupBy(kv => kv.Value.BeatmapId).ToDictionary(g => g.Key, g => g.First().Key);
                    if (md5Of.TryGetValue(s.BeatmapId, out var md5)) s.Md5 = md5.ToLowerInvariant();
                }
                var info = db != null && s.Md5.Length > 0 && db.TryGetValue(s.Md5, out var mi) ? mi : null;
                if (!s.Fill(info)) continue;
                var key = (s.BeatmapId, s.Mods & ServerScore.StarMods);
                if (!asked.TryGetValue(key, out var stars) && questions < 30)
                {
                    questions++;
                    try { stars = await api.Stars(s.BeatmapId, s.Mods, ct); }
                    catch (ApiException) { stars = double.NaN; }
                    asked[key] = stars;
                }
                s.Stars = asked.GetValueOrDefault(key, double.NaN);
            }
        }
        int added = ServerStore.Merge(fresh.Values);
        u.BestFetched = best ? now : lastBest;
        ServerStore.Save(u);
        return new Result(u, recent.Count, added, best, api.Requests);
    }
}
