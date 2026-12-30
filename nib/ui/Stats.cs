using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nib;

public sealed record HandFit(double Gain, double GainSe, double GainX, double GainY, double RotDeg, double RotSe, int Jumps, int Plays);

/// <summary>One game day (05:00 to 05:00 local time): what was played and how it went.</summary>
public sealed record DayStat(DateTime Day, int Plays, int Sessions, double Minutes, DateTime First, DateTime Last,
                             double Stars, double LengthS, double Bpm, double DtShare, double HrShare, double HdShare, double NewShare,
                             double Form, int FormN, double Ur, double Aim, HandFit? Hand, string? Unusual)
{
    public bool Best { get; init; }
    public bool Worst { get; init; }
    /// <summary>Mean accuracy of the day's plays.</summary>
    public double Acc { get; init; } = double.NaN;
    /// <summary>The hardest map passed that day (stars with the mods played).</summary>
    public double TopStars { get; init; } = double.NaN;
    public int Fc { get; init; }
    /// <summary>Failed plays the server saw that day, and about how long they lasted (how far into each map they got).</summary>
    public int Fails { get; init; }
    public double FailMinutes { get; init; }
    /// <summary>The most pp of a pass that day (osu!'s pp, from the server; NaN without).</summary>
    public double TopPp { get; init; } = double.NaN;
}

/// <summary>Plays grouped some way (a week, a stretch of a session, a setup). Form: mean accuracy above the player's norm.</summary>
public sealed record GroupStat(string Name, int Plays, int Days, DateTime First, DateTime Last, double Form, double FormSe, int FormN,
                               double Ur, double Aim, HandFit? Hand)
{
    public bool Current { get; init; }
}

/// <summary>A play as the page shows it: its game day, session (counted from the first play), form, first time on its map, grade.</summary>
public sealed record PlayRow(Play P, DateTime Day, int Session, double Form, bool New, string Grade)
{
    /// <summary>osu!'s pp for it, from the server (NaN: not ranked, not submitted, or no server data).</summary>
    public double Pp { get; init; } = double.NaN;
    /// <summary>The server's score id when the server knows the play.</summary>
    public long ScoreId { get; init; }
    /// <summary>Only the server knows it: no replay here, so no ur, aim or snaps.</summary>
    public bool FromServer { get; init; }
    public bool Silver => Osu.Silver(P.Mods);
    public double Minutes => double.IsFinite(P.Length) && P.Length > 0 ? P.Length / 60 : 0;
}

/// <summary>What the numbers of the page are made of, per play (see <see cref="StatsMath.Value"/>).</summary>
public enum Metric { Acc, Ur, Aim, Stars, Form, Time, Plays }

/// <summary>Some days' plays in a few numbers, see <see cref="StatsMath.Aggregate"/>.</summary>
public sealed record Period(int Plays, int Days, double Minutes, double Acc, double Ur, double Aim, double Stars, double Form, int Fc)
{
    public static Period Of(IReadOnlyCollection<PlayRow> rows) => new(rows.Count, rows.Select(r => r.Day).Distinct().Count(),
        StatsMath.Aggregate(rows, Metric.Time), StatsMath.Aggregate(rows, Metric.Acc), StatsMath.Aggregate(rows, Metric.Ur),
        StatsMath.Aggregate(rows, Metric.Aim), StatsMath.Aggregate(rows, Metric.Stars), StatsMath.Aggregate(rows, Metric.Form),
        rows.Count(r => r.P.Perfect));

    /// <summary>Failed plays in the same days (from the server).</summary>
    public int Fails { get; init; }
    public double FailMinutes { get; init; }
    public double TotalMinutes => Minutes + FailMinutes;
}

/// <summary>One Monday to Sunday in game days. The profile counter is independent of the map estimates.</summary>
public sealed record ActivityWeek(DateTime Monday, List<DayStat> Days, int Sessions, int LateFails, int MissingTime,
                                  ProfilePoint? FirstSync, ProfilePoint? LastSync)
{
    public bool HasRecentScores { get; init; }
    public int Passes => Days.Sum(d => d.Plays);
    public int Fails => Days.Sum(d => d.Fails);
    public int Attempts => Passes + Fails;
    public double PassMinutes => Days.Sum(d => d.Minutes);
    public double FailMinutes => Days.Sum(d => d.FailMinutes);
    public int Fc => Days.Sum(d => d.Fc);
    public double TotalMinutes => PassMinutes + FailMinutes;
    public double? ProfileMinutes => FirstSync is { } a && LastSync is { } b && a.User == b.User &&
        b.Time > a.Time && b.PlayTime >= a.PlayTime ? (b.PlayTime - a.PlayTime) / 60.0 : null;
}

/// <summary>A failed play from the server: its game day, about how long it lasted, its session.</summary>
public sealed record FailRow(ServerScore S, DateTime Day, double Minutes, int Session)
{
    public double Stars => S.Stars;
}

/// <summary>
/// What the stats get from the osu! server: its scores, the latest profile, the profile over time and the global rank
/// by day (every day nib saw, beyond the server's 90). Only the account of the latest profile.
/// </summary>
public sealed record ServerData(List<ServerScore> Scores, ServerUser? User, List<ProfilePoint> Profile)
{
    public static readonly ServerData None = new([], null, []);
    public List<(DateTime Day, int Rank)> Ranks { get; init; } = [];
    public bool Any => Scores.Count > 0 || User != null;

    public static ServerData Load()
    {
        var user = ServerStore.LoadUser();
        long id = user?.Id ?? 0;
        bool Mine(long u) => id == 0 || u == 0 || u == id;
        return new ServerData(ServerStore.LoadScores().Where(s => Mine(s.UserId)).ToList(), user, ServerStore.LoadProfile().Where(p => Mine(p.User)).ToList())
        {
            Ranks = ServerStore.LoadRank().Where(r => Mine(r.User)).Select(r => (r.Day, r.Rank)).ToList(),
        };
    }
}

/// <summary>One calendar day of a chart: the plays that day, the day's number and the number of the 7 days ending with it.</summary>
public readonly record struct SeriesPoint(DateTime Day, int Plays, double Value, double Rolling);

/// <summary>A personal best: what it is best at, its value as text, the play (the first one to reach it).</summary>
public sealed record TopPlay(string Name, string Value, PlayRow Row, string Tip);

public sealed record StatsReport(int Plays, int Maps, DateTime First, DateTime Last, IReadOnlyDictionary<string, int> Skipped,
                                 List<DayStat> Days, List<GroupStat> Weeks, List<GroupStat> Fatigue, List<GroupStat> Setups)
{
    /// <summary>Every counted play, oldest first.</summary>
    public List<PlayRow> Rows { get; init; } = [];
    /// <summary>The game day the report was made on.</summary>
    public DateTime Today { get; init; }
    /// <summary>Game days in a row with a play, up to today (or up to yesterday: today may still come), and the longest run.</summary>
    public int Streak { get; init; }
    public int BestStreak { get; init; }
    /// <summary>The 7 game days up to today, and the 7 before them.</summary>
    public Period Last7 { get; init; } = Period.Of([]);
    public Period Prev7 { get; init; } = Period.Of([]);
    public List<ActivityWeek> Activity { get; init; } = [];
    public List<TopPlay> Tops { get; init; } = [];
    /// <summary>Failed plays the server saw, oldest first (none without server data).</summary>
    public List<FailRow> Fails { get; init; } = [];
    public ServerData Server { get; init; } = ServerData.None;
    /// <summary>The name on the player's replays.</summary>
    public string Player { get; init; } = "";
}

/// <summary>
/// The numbers of the stats page, from the plays and the profile journal. Everything is relative to the player's own
/// plays: form = accuracy minus the median accuracy of their plays on maps of the same star rating (±0.5, same speed
/// when there are enough) within 60 days either side.
/// </summary>
public static class StatsMath
{
    // Inclusive, one-based object counts. Only attempts reaching the start enter the denominator.
    public static (int First, int Last, int Reached, int Ended)[] Sections(int total, IEnumerable<int> stops, int passes)
    {
        if (total <= 0) return [];
        int step = Math.Max(1, (int)Math.Ceiling(total / 50d));
        var counts = new int[(total - 1) / step + 1];
        foreach (int s in stops) if (s > 0 && s <= total) counts[(s - 1) / step]++;
        int reached = passes + counts.Sum();
        var result = new List<(int, int, int, int)>();
        for (int i = 0; i < counts.Length; i++)
        {
            result.Add((i * step + 1, Math.Min(total, (i + 1) * step), reached, counts[i]));
            reached -= counts[i];
        }
        return result.ToArray();
    }

    public const double SessionGapMin = 30;
    public const string BeforeJournal = "before the journal", NoNib = "nib's ui not running";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly (double From, double To, string Name)[] Stretches =
        [(0, 20, "0-20 min"), (20, 40, "20-40 min"), (40, 60, "40-60 min"), (60, 90, "60-90 min"), (90, double.MaxValue, "90+ min")];

    /// <summary>The game day of a moment: local time, the day turns at 05:00 (a night's playing belongs to its evening).</summary>
    public static DateTime GameDay(DateTime utc) => (utc.ToLocalTime() - TimeSpan.FromHours(5)).Date;
    public static DateTime Monday(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <param name="setupOf">profile hash -> setup label (null: unknown hash)</param>
    /// <param name="server">the osu! server's scores and profile, when nib syncs them</param>
    public static StatsReport Build(IReadOnlyList<Play> all, IReadOnlyList<ProfileJournal.Span> spans, Func<string, string?> setupOf,
                                    string? currentSetup, DateTime nowUtc, ServerData? server = null)
    {
        server ??= ServerData.None;
        var local = all.Where(p => p.Ok && double.IsFinite(p.Accuracy))
            .GroupBy(p => (p.Player.ToUpperInvariant(), p.Md5.ToUpperInvariant(), p.Played, p.Mods, p.Combo, p.NMiss))
            .SelectMany(g => g.Any(p => double.IsFinite(p.LazerAccuracy)) && g.Any(p => !double.IsFinite(p.LazerAccuracy))
                ? g.Where(p => !double.IsFinite(p.LazerAccuracy)) : g.AsEnumerable()).ToList();
        var skipped = all.Where(p => !p.Ok).GroupBy(p => p.Status).ToDictionary(g => g.Key, g => g.Count());
        var today = GameDay(nowUtc);
        string player = local.GroupBy(p => p.Player).MaxBy(g => g.Count())?.Key ?? "";

        // the server's scores: a pass that is a replay here gives it its pp; a recent pass with no replay here (another
        // pc, a deleted replay) is a play of its own; a recent fail counts for its day. top plays alone add no play:
        // a day of top plays only would say nothing about the day.
        var byMd5 = local.GroupBy(p => p.Md5, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var online = new Dictionary<Play, ServerScore>(ReferenceEqualityComparer.Instance);
        var failed = new List<ServerScore>();
        foreach (var sc in server.Scores.Where(x => (x.Mods & PlayIndex.NotOwnPlay) == 0).OrderBy(x => x.Ended))
        {
            if (!sc.Passed)
            {
                if (sc.Recent) failed.Add(sc);
                continue;
            }
            var match = sc.Md5.Length > 0 && byMd5.TryGetValue(sc.Md5, out var same)
                ? same.Where(p => !online.ContainsKey(p) && p.Mods == sc.Mods &&
                    (p.N300, p.N100, p.N50, p.NMiss, p.Combo) == (sc.N300, sc.N100, sc.N50, sc.NMiss, sc.Combo) &&
                    (p.Score <= 0 || sc.Score <= 0 || p.Score == sc.Score) && Math.Abs((p.Played - sc.Ended).TotalMinutes) <= 3).MinBy(p => Math.Abs((p.Played - sc.Ended).Ticks))
                : null;
            if (match != null) online[match] = sc;
            else if (sc.Recent && double.IsFinite(sc.Accuracy))
            {
                var p = FromServer(sc, player);
                online[p] = sc;
                local.Add(p);
            }
        }
        var ps = local.OrderBy(p => p.Played).ToList();
        if (ps.Count == 0 && failed.Count == 0)
            return new StatsReport(0, 0, default, default, skipped, [], [], [], []) { Today = today, Server = server, Player = player };

        var form = Residuals(ps);
        var isNew = new bool[ps.Count];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ps.Count; i++) isNew[i] = seen.Add(ps[i].Md5);

        // sessions: a gap of 30 minutes between plays (the server's fails too) starts a new one
        var minute = new double[ps.Count];
        var sessionOf = new int[ps.Count];
        var failSeconds = failed.Select(f => (f.PlayedSeconds ?? f.Done * f.Length) is var s && double.IsFinite(s) && s > 0 ? s : 0).ToArray();
        var failSession = new int[failed.Count];
        var timeline = ps.Select((p, i) => (Start: p.Start, End: p.Played, Pass: i))
            .Concat(failed.Select((f, k) => (Start: f.Ended - TimeSpan.FromSeconds(failSeconds[k]), End: f.Ended, Pass: -1 - k)))
            .OrderBy(e => e.Start).ToList();
        int session = 0;
        DateTime sessionStart = timeline[0].Start, lastEnd = timeline[0].End;
        for (int t = 0; t < timeline.Count; t++)
        {
            var e = timeline[t];
            if (t > 0 && (e.Start - lastEnd).TotalMinutes > SessionGapMin)
            {
                session++;
                sessionStart = e.Start;
            }
            if (e.Pass >= 0)
            {
                sessionOf[e.Pass] = session;
                minute[e.Pass] = Math.Max(0, (e.Start - sessionStart).TotalMinutes);
            }
            else failSession[-1 - e.Pass] = session;
            if (e.End > lastEnd) lastEnd = e.End;
        }

        var idx = Enumerable.Range(0, ps.Count).ToList();
        var day = ps.Select(p => GameDay(p.Played)).ToArray();
        var fails = failed.Select((f, k) => new FailRow(f, GameDay(f.Ended), failSeconds[k] / 60, failSession[k])).ToList();
        double PpOf(int i) => online.TryGetValue(ps[i], out var sc) ? sc.Pp : double.NaN;

        // ---------------------------------------------------------- days (with a pass, or only fails)
        var days = new List<DayStat>();
        var passesOn = idx.GroupBy(i => day[i]).ToDictionary(g => g.Key, g => g.ToList());
        var failsOn = fails.GroupBy(f => f.Day).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var key in passesOn.Keys.Union(failsOn.Keys).OrderByDescending(k => k))
        {
            var d = passesOn.GetValueOrDefault(key) ?? [];
            var fd = failsOn.GetValueOrDefault(key) ?? [];
            int sessions = d.Select(i => sessionOf[i]).Concat(fd.Select(f => f.Session)).Distinct().Count();
            var first = d.Select(i => ps[i].Start).Concat(fd.Select(f => f.S.Ended - TimeSpan.FromMinutes(f.Minutes))).Min().ToLocalTime();
            var last = d.Select(i => ps[i].Played).Concat(fd.Select(f => f.S.Ended)).Max().ToLocalTime();
            if (d.Count == 0)
            {
                days.Add(new DayStat(key, 0, sessions, 0, first, last, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                    double.NaN, 0, double.NaN, double.NaN, null, null) { Fails = fd.Count, FailMinutes = fd.Sum(f => f.Minutes) });
                continue;
            }
            // Reuse the day index, preserving chronological order.
            var baseline = new List<int>();
            for (int back = 30; back > 0; --back)
                if (passesOn.TryGetValue(key.AddDays(-back), out var prior)) baseline.AddRange(prior);
            var fs = d.Select(i => form[i]).Where(double.IsFinite).ToList();
            days.Add(new DayStat(key, d.Count, sessions, d.Sum(i => double.IsFinite(ps[i].Length) ? ps[i].Length : 0) / 60, first, last,
                Median(d.Select(i => ps[i].Stars)), Median(d.Select(i => ps[i].Length)), Median(d.Select(i => ps[i].Bpm)),
                Share(d, i => (ps[i].Mods & (Osu.ModDoubleTime | Osu.ModNightcore)) != 0), Share(d, i => (ps[i].Mods & Osu.ModHardRock) != 0),
                Share(d, i => (ps[i].Mods & Osu.ModHidden) != 0), Share(d, i => isNew[i]),
                fs.Count > 0 ? fs.Sum() / (fs.Count + 2) : double.NaN, fs.Count,  // a day of few plays is pulled towards normal
                Median(d.Where(i => ps[i].Hits >= 30).Select(i => ps[i].Ur)), Median(d.Where(i => ps[i].Notes >= 30).Select(i => ps[i].Aim)),
                Hand(d.Select(i => ps[i]).ToList()), Unusual(d, baseline, baseline.Select(i => day[i]).Distinct().Count(), ps, isNew))
            {
                Acc = d.Average(i => ps[i].Accuracy),
                TopStars = d.Select(i => ps[i].Stars).Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max(),
                Fc = d.Count(i => ps[i].Perfect),
                Fails = fd.Count,
                FailMinutes = fd.Sum(f => f.Minutes),
                TopPp = d.Select(PpOf).Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max(),
            });
        }
        // best and worst of the last 30 days, among days with enough plays to say
        var recent = days.Where(d => d.Day >= today.AddDays(-30) && d.FormN >= 4).ToList();
        if (recent.Count >= 3)
        {
            var best = recent.MaxBy(d => d.Form)!;
            var worst = recent.MinBy(d => d.Form)!;
            days = days.Select(d => d == best ? d with { Best = true } : d == worst ? d with { Worst = true } : d).ToList();
        }

        // ---------------------------------------------------------- weeks (monday to sunday)
        var weeks = idx.GroupBy(i => Monday(day[i])).OrderByDescending(g => g.Key)
            .Select(g => Group(string.Create(Inv, $"week of {g.Key:dd.MM}"), g.ToList(), ps, form, day)).ToList();

        // ---------------------------------------------------------- stretches of a session
        var fatigue = Stretches.Select(s => Group(s.Name, idx.Where(i => minute[i] >= s.From && minute[i] < s.To).ToList(), ps, form, day))
            .Where(g => g.Plays > 0).ToList();

        // ---------------------------------------------------------- setups, from the journal
        var setups = new List<GroupStat>();
        foreach (var g in idx.GroupBy(i => SetupLabel(ps[i].Played, spans, setupOf)))
        {
            var s = Group(g.Key, g.ToList(), ps, form, day);
            setups.Add(s with { Current = currentSetup != null && g.Key == currentSetup });
        }
        setups = setups.OrderByDescending(s => s.Current).ThenByDescending(s => s.Last).ToList();

        // ---------------------------------------------------------- the plays, streaks, this week against the last, bests
        var rows = idx.Select(i => new PlayRow(ps[i], day[i], sessionOf[i], form[i], isNew[i], Osu.Grade(ps[i].N300, ps[i].N100, ps[i].N50, ps[i].NMiss))
        {
            Pp = PpOf(i),
            ScoreId = online.TryGetValue(ps[i], out var sc) ? sc.Id : 0,
            FromServer = ps[i].File.StartsWith(ServerPrefix, StringComparison.Ordinal),
        }).ToList();
        var (streak, bestStreak) = Streaks(days.Select(d => d.Day), today);
        Period SevenDays(int offset)
        {
            var end = today.AddDays(-offset);
            var start = end.AddDays(-6);
            var active = days.Where(d => d.Day >= start && d.Day <= end).ToList();
            return Period.Of(rows.Where(r => r.Day >= start && r.Day <= end).ToList()) with
            {
                Days = active.Count, Fails = active.Sum(d => d.Fails), FailMinutes = active.Sum(d => d.FailMinutes),
            };
        }

        // Use merged scores so a server pass with a local replay counts once.
        // Sessions can cross 05:00. Count their ids, not the sum of daily counts.
        var passesByWeek = rows.ToLookup(p => Monday(p.Day));
        var failsByWeek = fails.ToLookup(f => Monday(f.Day));
        var syncs = server.Profile.Where(p => p.PlayTime > 0 && p.User == server.User?.Id)
            .OrderBy(p => p.Time).ToLookup(p => Monday(GameDay(p.Time)));
        var syncedWeeks = server.Scores.Where(s => s.Recent && (s.Mods & PlayIndex.NotOwnPlay) == 0)
            .Select(s => Monday(GameDay(s.Ended))).ToHashSet();
        var activity = days.GroupBy(d => Monday(d.Day)).Select(g =>
        {
            var passes = passesByWeek[g.Key];
            var missed = failsByWeek[g.Key];
            var points = syncs[g.Key].ToList();
            return new ActivityWeek(g.Key, g.ToList(), passes.Select(p => p.Session).Concat(missed.Select(f => f.Session)).Distinct().Count(),
                missed.Count(f => f.S.Done >= 0.90), passes.Count(p => p.Minutes <= 0) + missed.Count(f => f.Minutes <= 0),
                points.Count > 1 ? points[0] : null, points.Count > 1 ? points[^1] : null)
                { HasRecentScores = syncedWeeks.Contains(g.Key) };
        }).ToList();
        return new StatsReport(ps.Count, seen.Count, timeline.Min(t => t.End).ToLocalTime(), timeline.Max(t => t.End).ToLocalTime(), skipped, days, weeks, fatigue, setups)
        {
            Rows = rows,
            Today = today,
            Streak = streak,
            BestStreak = bestStreak,
            Last7 = SevenDays(0),
            Prev7 = SevenDays(7),
            Activity = activity,
            Tops = Tops(rows, server.Scores, player),
            Fails = fails,
            Server = server,
            Player = player,
        };
    }

    /// <summary>What a play nib knows only from the server is called in its file field (no replay file).</summary>
    public const string ServerPrefix = "server ";

    /// <summary>A pass that only the server knows, as a play: no frames, so no ur, aim or snaps.</summary>
    public static Play FromServer(ServerScore s, string player) => new()
    {
        Version = PlayIndex.AnalysisVersion, File = ServerPrefix + s.Id.ToString(Inv), Status = "ok", Player = player, Title = s.Title,
        Md5 = s.Md5.Length > 0 ? s.Md5 : "beatmap " + s.BeatmapId.ToString(Inv),  // a map is a map, also without its md5
        Played = s.Ended, Mods = s.Mods, N300 = s.N300, N100 = s.N100, N50 = s.N50, NMiss = s.NMiss, Score = (int)Math.Min(s.Score, int.MaxValue),
        Combo = s.Combo, Perfect = s.Perfect, Stars = s.Stars, Length = s.Length, Bpm = s.Bpm, CS = s.CS, AR = s.AR, OD = s.OD,
    };

    /// <summary>Days in a row with a play: the run that reaches today, or yesterday (today's playing may still come), and the longest run.</summary>
    public static (int Current, int Best) Streaks(IEnumerable<DateTime> played, DateTime today)
    {
        var set = played.Select(d => d.Date).ToHashSet();
        int best = 0;
        foreach (var d in set)
        {
            if (set.Contains(d.AddDays(-1))) continue;  // not where a run starts
            int n = 1;
            while (set.Contains(d.AddDays(n))) n++;
            best = Math.Max(best, n);
        }
        var end = set.Contains(today.Date) ? today.Date : today.Date.AddDays(-1);
        int current = 0;
        while (set.Contains(end.AddDays(-current))) current++;
        return (current, best);
    }

    /// <summary>One play's number: accuracy, ur and aim (of plays with 30 hits / notes or more), stars, form, minutes, 1.</summary>
    public static double Value(PlayRow r, Metric m) => m switch
    {
        Metric.Acc => r.P.Accuracy,
        Metric.Ur => r.P.Hits >= 30 ? r.P.Ur : double.NaN,
        Metric.Aim => r.P.Notes >= 30 ? r.P.Aim : double.NaN,
        Metric.Stars => r.P.Stars,
        Metric.Form => r.Form,
        Metric.Time => r.Minutes,
        _ => 1,
    };

    /// <summary>
    /// Some plays in one number: the mean accuracy; ur, aim and stars the median; form the sum over plays + 2 (a few
    /// plays are pulled towards normal, like a day's form); time and plays the sum. NaN without a play to count.
    /// </summary>
    public static double Aggregate(IEnumerable<PlayRow> rows, Metric m)
    {
        var v = rows.Select(r => Value(r, m)).Where(double.IsFinite).ToList();
        return m switch
        {
            Metric.Time or Metric.Plays => v.Sum(),
            Metric.Acc => v.Count > 0 ? v.Average() : double.NaN,
            Metric.Form => v.Count > 0 ? v.Sum() / (v.Count + 2) : double.NaN,
            _ => Median(v),
        };
    }

    /// <summary>
    /// A chart's points, one per calendar day from..to: the day's number and the number of the <paramref name="window"/>
    /// days that end with it, its plays pooled (time and plays: per day). NaN where nothing counts.
    /// </summary>
    public static List<SeriesPoint> Series(IReadOnlyList<PlayRow> rows, Metric m, DateTime from, DateTime to, int window = 7,
                                           IReadOnlyList<DayStat>? activity = null)
    {
        if (activity != null && m is Metric.Time or Metric.Plays)
        {
            var days = activity.ToDictionary(d => d.Day);
            double Amount(DateTime day) => days.TryGetValue(day, out var d)
                ? m == Metric.Time ? d.Minutes + d.FailMinutes : d.Plays + d.Fails : 0;
            var series = new List<SeriesPoint>();
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            {
                var current = days.GetValueOrDefault(d);
                double total = 0;
                for (int i = 0; i < window; i++) total += Amount(d.AddDays(-i));
                series.Add(new SeriesPoint(d, current == null ? 0 : current.Plays + current.Fails, Amount(d), total / window));
            }
            return series;
        }
        var byDay = rows.GroupBy(r => r.Day).ToDictionary(g => g.Key, g => g.ToList());
        bool sum = m is Metric.Time or Metric.Plays;
        var points = new List<SeriesPoint>();
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
        {
            var that = byDay.GetValueOrDefault(d) ?? [];
            var pooled = new List<PlayRow>();
            for (int k = 0; k < window; k++)
                if (byDay.TryGetValue(d.AddDays(-k), out var x)) pooled.AddRange(x);
            double value = sum ? Aggregate(that, m) : that.Count == 0 ? double.NaN : Aggregate(that, m);
            double rolling = sum ? Aggregate(pooled, m) / window : pooled.Count == 0 ? double.NaN : Aggregate(pooled, m);
            points.Add(new SeriesPoint(d, that.Count, value, rolling));
        }
        return points;
    }

    /// <summary>
    /// Personal bests, each the first play to reach it: the hardest pass and full combo, the best accuracy on maps of the
    /// player's median star rating or harder, the lowest ur (100 hits or more), the longest combo, the best form.
    /// </summary>
    public static List<TopPlay> Tops(IReadOnlyList<PlayRow> rows, IReadOnlyList<ServerScore>? server = null, string player = "")
    {
        var tops = new List<TopPlay>();
        // the most pp: the server's top plays reach further back than the replays
        var ppRow = rows.Where(r => double.IsFinite(r.Pp)).MaxBy(r => r.Pp);
        var ppScore = server?.Where(s => s.Passed && double.IsFinite(s.Pp) && (s.Mods & PlayIndex.NotOwnPlay) == 0).MaxBy(s => s.Pp);
        if (ppScore != null && (ppRow == null || ppScore.Pp > ppRow.Pp + 1e-6))
        {
            var p = FromServer(ppScore, player);
            ppRow = new PlayRow(p, GameDay(p.Played), -1, double.NaN, false, Osu.Grade(p.N300, p.N100, p.N50, p.NMiss))
            {
                Pp = ppScore.Pp, ScoreId = ppScore.Id, FromServer = true,
            };
        }
        if (ppRow != null)
            tops.Add(new TopPlay("top pp", string.Create(Inv, $"{ppRow.Pp:0}pp"), ppRow, "your play worth the most pp on the osu! server"));
        void Add(string name, IEnumerable<PlayRow> from, Func<PlayRow, double> key, bool lowest, Func<PlayRow, string> value, string tip)
        {
            var list = from.Where(r => double.IsFinite(key(r))).ToList();
            if (list.Count == 0) return;
            var best = lowest ? list.MinBy(key)! : list.MaxBy(key)!;  // the first of equals: rows are oldest first
            tops.Add(new TopPlay(name, value(best), best, tip));
        }
        double usual = Median(rows.Select(r => r.P.Stars));
        Add("hardest pass", rows, r => r.P.Stars, false, r => string.Create(Inv, $"{r.P.Stars:0.00}*"),
            "the highest star rating you passed, with the mods you played");
        Add("hardest fc", rows.Where(r => r.P.Perfect), r => r.P.Stars, false, r => string.Create(Inv, $"{r.P.Stars:0.00}*"),
            "the highest star rating you passed without a miss or a slider break");
        if (double.IsFinite(usual))
            Add("best accuracy", rows.Where(r => r.P.Stars >= usual), r => r.P.Accuracy, false, r => string.Create(Inv, $"{r.P.Accuracy * 100:0.00}%"),
                string.Create(Inv, $"on maps of {usual:0.0}* or more (the median of your plays)"));
        Add("lowest ur", rows.Where(r => r.P.Hits >= 100), r => r.P.Ur, true, r => string.Create(Inv, $"ur {r.P.Ur:0}"),
            "unstable rate in real time (dt divided by 1.5), plays of 100 hits or more");
        Add("longest combo", rows, r => r.P.Combo > 0 ? r.P.Combo : double.NaN, false, r => string.Create(Inv, $"{r.P.Combo}x"), "the longest combo of a pass");
        Add("best form", rows, r => r.Form, false, r => string.Create(Inv, $"{r.Form * 100:+0.0;-0.0}%"),
            "the most your accuracy beat your norm on maps of the same star rating");
        return tops;
    }

    /// <summary>The setup label of the span holding this moment; before the first span or between spans: unknown.</summary>
    public static string SetupLabel(DateTime utc, IReadOnlyList<ProfileJournal.Span> spans, Func<string, string?> setupOf)
    {
        if (spans.Count == 0 || utc < spans[0].From) return BeforeJournal;
        int lo = 0, hi = spans.Count - 1, k = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (spans[mid].From <= utc)
            {
                k = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        if (k < 0 || utc > spans[k].To + TimeSpan.FromMinutes(3)) return NoNib;
        return setupOf(spans[k].Hash) ?? $"profile {spans[k].Hash}";
    }

    /// <summary>
    /// Accuracy minus the median accuracy of the player's plays on maps of about the same star rating within 60 days
    /// either side: same speed and ±0.5 stars first, then ±1 star, then any speed. NaN when fewer than 6 compare.
    /// </summary>
    public static double[] Residuals(IReadOnlyList<Play> ps)
    {
        var res = new double[ps.Count];
        var buf = new List<double>(128);
        var limit = TimeSpan.FromDays(60);
        (double Band, bool SameRate)[] tiers = [(0.5, true), (1.0, true), (1.0, false)];
        for (int i = 0; i < ps.Count; i++)
        {
            res[i] = double.NaN;
            var p = ps[i];
            if (!double.IsFinite(p.Stars)) continue;
            foreach (var (band, sameRate) in tiers)
            {
                buf.Clear();
                bool Near(Play q) => double.IsFinite(q.Stars) && Math.Abs(q.Stars - p.Stars) <= band && (!sameRate || q.Rate == p.Rate);
                int lo = i - 1, hi = i + 1;
                bool goLo = true, goHi = true;
                while ((goLo || goHi) && buf.Count < 100)
                {
                    if (goLo)
                    {
                        if (lo < 0 || p.Played - ps[lo].Played > limit) goLo = false;
                        else if (Near(ps[lo--])) buf.Add(ps[lo + 1].Accuracy);
                    }
                    if (goHi)
                    {
                        if (hi >= ps.Count || ps[hi].Played - p.Played > limit) goHi = false;
                        else if (Near(ps[hi++])) buf.Add(ps[hi - 1].Accuracy);
                    }
                }
                if (buf.Count >= 6)
                {
                    res[i] = p.Accuracy - Median(buf);
                    break;
                }
            }
        }
        return res;
    }

    private static GroupStat Group(string name, List<int> g, List<Play> ps, double[] form, DateTime[] day)
    {
        if (g.Count == 0) return new GroupStat(name, 0, 0, default, default, double.NaN, double.NaN, 0, double.NaN, double.NaN, null);
        var fs = g.Select(i => form[i]).Where(double.IsFinite).ToList();
        return new GroupStat(name, g.Count, g.Select(i => day[i]).Distinct().Count(), ps[g[0]].Played.ToLocalTime(), ps[g[^1]].Played.ToLocalTime(),
            fs.Count > 0 ? fs.Average() : double.NaN, fs.Count >= 2 ? PlayIndex.Sd(fs) / Math.Sqrt(fs.Count) : double.NaN, fs.Count,
            Median(g.Where(i => ps[i].Hits >= 30).Select(i => ps[i].Ur)), Median(g.Where(i => ps[i].Notes >= 30).Select(i => ps[i].Aim)),
            Hand(g.Select(i => ps[i]).ToList()));
    }

    /// <summary>The hand from the snaps of these plays; standard errors by resampling the plays. Null under 30 jumps.</summary>
    public static HandFit? Hand(IReadOnlyList<Play> ps)
    {
        var sum = default(SnapSums);
        foreach (var p in ps) sum += p.Snaps;
        if (sum.N < 30 || sum.Fit() is not { } f) return null;
        var with = ps.Where(p => p.Snaps.N > 0).ToList();
        double gainSe = double.NaN, rotSe = double.NaN;
        if (with.Count >= 3)
        {
            var rng = new Random(7);
            var gains = new List<double>();
            var rots = new List<double>();
            for (int b = 0; b < 200; b++)
            {
                var s = default(SnapSums);
                for (int i = 0; i < with.Count; i++) s += with[rng.Next(with.Count)].Snaps;
                if (s.Fit() is { } r)
                {
                    gains.Add(r.Gain);
                    rots.Add(r.RotDeg);
                }
            }
            gainSe = PlayIndex.Sd(gains);
            rotSe = PlayIndex.Sd(rots);
        }
        return new HandFit(f.Gain, gainSe, f.GainX, f.GainY, f.RotDeg, rotSe, sum.N, with.Count);
    }

    /// <summary>
    /// What made a day's playing unlike the 30 days before it, the strongest reason only: star rating, length, bpm,
    /// dt / hr / hd, maps never played before. Needs 4 plays that day and a usual to compare with: 30 plays on 5 days.
    /// </summary>
    private static string? Unusual(List<int> d, List<int> baseline, int baselineDays, List<Play> ps, bool[] isNew)
    {
        if (d.Count < 4 || baseline.Count < 30 || baselineDays < 5) return null;
        var found = new List<(double Z, string Why)>();
        void Num(Func<Play, double> f, double minDiff, bool relative, Func<double, string> show, string more, string less)
        {
            var a = d.Select(i => f(ps[i])).Where(double.IsFinite).ToList();
            var b = baseline.Select(i => f(ps[i])).Where(double.IsFinite).ToList();
            if (a.Count < 4 || b.Count < 30) return;
            double ma = Median(a), mb = Median(b);
            double sb = Math.Max(1e-9, 1.4826 * Median(b.Select(v => Math.Abs(v - mb))));
            double z = (ma - mb) / (1.25 * sb / Math.Sqrt(a.Count));
            bool big = relative ? ma >= mb * (1 + minDiff) || ma * (1 + minDiff) <= mb : Math.Abs(ma - mb) >= minDiff;
            if (Math.Abs(z) >= 3 && big) found.Add((Math.Abs(z), $"{(ma > mb ? more : less)}: {show(ma)}, usually {show(mb)}"));
        }
        void Part(Func<int, bool> f, string name)
        {
            double pa = Share(d, f), pb = Share(baseline, f);
            double z = (pa - pb) / Math.Sqrt(Math.Max(pb * (1 - pb), 0.02) / d.Count);
            if (Math.Abs(z) >= 3 && Math.Abs(pa - pb) >= 0.3)
                found.Add((Math.Abs(z), string.Create(Inv, $"{name} {pa * 100:0}%, usually {pb * 100:0}%")));
        }
        Num(p => p.Stars, 0.5, false, v => string.Create(Inv, $"{v:0.0}*"), "harder maps", "easier maps");
        Num(p => p.Length, 0.4, true, Clock, "longer maps", "shorter maps");
        Num(p => p.Bpm, 20, false, v => string.Create(Inv, $"{v:0} bpm"), "faster maps", "slower maps");
        Part(i => (ps[i].Mods & (Osu.ModDoubleTime | Osu.ModNightcore)) != 0, "dt");
        Part(i => (ps[i].Mods & Osu.ModHardRock) != 0, "hr");
        Part(i => (ps[i].Mods & Osu.ModHidden) != 0, "hd");
        Part(i => isNew[i], "new maps");
        return found.Count == 0 ? null : found.MaxBy(x => x.Z).Why;
    }

    public static string Clock(double seconds) =>
        double.IsFinite(seconds) ? string.Create(Inv, $"{(int)(seconds / 60)}:{(int)(seconds % 60):00}") : "-";

    private static double Share(List<int> g, Func<int, bool> f) => g.Count == 0 ? double.NaN : g.Count(f) / (double)g.Count;

    public static double Median(IEnumerable<double> values)
    {
        var s = values.Where(double.IsFinite).OrderBy(v => v).ToList();
        if (s.Count == 0) return double.NaN;
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }
}
