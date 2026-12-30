using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nib;

/// <summary>
/// What one replay's usable snaps add up to: the sum of their along-the-jump ratios (the lab's gain, untrimmed: the
/// outliers are already out) and the sums of the least-squares map of <see cref="Snap.Matrix"/>. Sums add up across
/// plays, so a day, a week or a setup is fitted from its plays without keeping every jump.
/// </summary>
public readonly record struct SnapSums(int N, double Ratio, double Sxx, double Sxy, double Syy, double AxTx, double AxTy, double AyTx, double AyTy)
{
    public static SnapSums Of(IEnumerable<SnapTrial> trials)
    {
        var s = default(SnapSums);
        foreach (var t in trials)
            s += new SnapSums(1, Snap.Ratio(t), t.Tx * t.Tx, t.Tx * t.Ty, t.Ty * t.Ty, t.Ax * t.Tx, t.Ax * t.Ty, t.Ay * t.Tx, t.Ay * t.Ty);
        return s;
    }

    public static SnapSums operator +(SnapSums a, SnapSums b) =>
        new(a.N + b.N, a.Ratio + b.Ratio, a.Sxx + b.Sxx, a.Sxy + b.Sxy, a.Syy + b.Syy, a.AxTx + b.AxTx, a.AxTy + b.AxTy, a.AyTx + b.AyTx, a.AyTy + b.AyTy);

    /// <summary>Gain (mean ratio), axis gains and rotation; null without jumps in two directions.</summary>
    public (double Gain, double GainX, double GainY, double RotDeg)? Fit()
    {
        if (N == 0 || Snap.Matrix(Sxx, Sxy, Syy, AxTx, AxTy, AyTx, AyTy) is not { } m) return null;
        return (Ratio / N, m.GainX, m.GainY, m.RotDeg);
    }
}

/// <summary>
/// One analysed replay. Played: when the play ended (utc). Length: seconds of play at the played speed. Ur, Early:
/// unstable rate and mean hit error in real ms (dt plays divided by 1.5, like "cv ur"). Aim: the clicks' rms distance
/// from the circle centre, in circle radii.
/// </summary>
public sealed class Play
{
    public int Version;
    public string File = "", Status = "", Md5 = "", Player = "", Title = "";
    public long Size, Stamp, Checked;
    public DateTime Played;
    public int Mods, N300, N100, N50, NMiss, Score, Combo, Notes, Hits;
    public bool Perfect;
    public double Stars = double.NaN, Length = double.NaN, Bpm = double.NaN, CS = double.NaN, AR = double.NaN, OD = double.NaN;
    public double Ur = double.NaN, Early = double.NaN, Aim = double.NaN;
    public SnapSums Snaps;
    public int K1, K2, Switches, Pairs;
    public double K1Ms, K2Ms;
    public string KeySummary => K1 + K2 == 0 ? "" : string.Create(Inv,
        $"k1 {Key(K1,K1Ms)}    k2 {Key(K2,K2Ms)}    alternate {(Pairs > 0 ? (Switches * 100d / Pairs).ToString("0",Inv) + "%" : "-")}");
    private static string Key(int count,double sum) => count == 0 ? "-" : string.Create(Inv,$"{count} hits {sum/count:+0.0;-0.0;0} ms");
    /// <summary>Columns a newer nib wrote after these: kept as they are, so going back to an older nib loses nothing.</summary>
    public string Extra = "";

    public bool Ok => Status == "ok";
    public double Rate => Osu.Rate(Mods);
    public DateTime Start => Played - TimeSpan.FromSeconds(double.IsFinite(Length) && Length > 0 ? Length : 0);

    public double LazerAccuracy = double.NaN;
    public double Accuracy
    {
        get
        {
            if (double.IsFinite(LazerAccuracy)) return LazerAccuracy;
            int n = N300 + N100 + N50 + NMiss;
            return n == 0 ? double.NaN : (300.0 * N300 + 100.0 * N100 + 50.0 * N50) / (300.0 * n);
        }
    }

    private const int Columns = 38;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string F(double v) => double.IsFinite(v) ? v.ToString("G9", Inv) : "nan";
    private static string I(long v) => v.ToString(Inv);
    private static double D(string s) => s == "nan" ? double.NaN : double.Parse(s, NumberStyles.Float, Inv);
    private static int N(string s) => int.Parse(s, NumberStyles.Integer, Inv);
    private static long L(string s) => long.Parse(s, NumberStyles.Integer, Inv);
    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public const string Header = "# version file size stamp checked played status md5 player mods n300 n100 n50 nmiss score combo perfect " +
                                 "stars length bpm cs ar od notes hits ur early aim jumps ratio sxx sxy syy axtx axty aytx ayty title keys-v1 lazer-v1";

    public string ToLine() => string.Join('\t',
        I(Version), Clean(File), I(Size), I(Stamp), I(Checked), I(Played.Ticks), Status, Md5, Clean(Player), I(Mods),
        I(N300), I(N100), I(N50), I(NMiss), I(Score), I(Combo), Perfect ? "1" : "0",
        F(Stars), F(Length), F(Bpm), F(CS), F(AR), F(OD), I(Notes), I(Hits), F(Ur), F(Early), F(Aim),
        I(Snaps.N), F(Snaps.Ratio), F(Snaps.Sxx), F(Snaps.Sxy), F(Snaps.Syy), F(Snaps.AxTx), F(Snaps.AxTy), F(Snaps.AyTx), F(Snaps.AyTy),
        Clean(Title)) + (K1 + K2 == 0 ? "" : "\tkeys1:" + string.Join(",", I(K1), I(K2), F(K1Ms), F(K2Ms), I(Switches), I(Pairs))) +
        (double.IsFinite(LazerAccuracy) ? "\tlazer1:" + F(LazerAccuracy) : "") + (Extra.Length > 0 ? "\t" + Extra : "");

    public static Play? Parse(string line)
    {
        if (line.StartsWith('#')) return null;
        var a = line.Split('\t');
        if (a.Length < Columns) return null;  // more: a newer nib's columns, kept in Extra
        try
        {
            var play = new Play
            {
                Extra = a.Length > Columns ? string.Join('\t', a[Columns..]) : "",
                Version = N(a[0]), File = a[1], Size = L(a[2]), Stamp = L(a[3]), Checked = L(a[4]),
                Played = new DateTime(L(a[5]), DateTimeKind.Utc), Status = a[6], Md5 = a[7], Player = a[8], Mods = N(a[9]),
                N300 = N(a[10]), N100 = N(a[11]), N50 = N(a[12]), NMiss = N(a[13]), Score = N(a[14]), Combo = N(a[15]), Perfect = a[16] == "1",
                Stars = D(a[17]), Length = D(a[18]), Bpm = D(a[19]), CS = D(a[20]), AR = D(a[21]), OD = D(a[22]),
                Notes = N(a[23]), Hits = N(a[24]), Ur = D(a[25]), Early = D(a[26]), Aim = D(a[27]),
                Snaps = new SnapSums(N(a[28]), D(a[29]), D(a[30]), D(a[31]), D(a[32]), D(a[33]), D(a[34]), D(a[35]), D(a[36])),
                Title = a[37],
            };
            if (a.Length > Columns && a[Columns].StartsWith("keys1:", StringComparison.Ordinal) &&
                a[Columns][6..].Split(',') is { Length: 6 } keys)
            {
                (play.K1,play.K2,play.K1Ms,play.K2Ms,play.Switches,play.Pairs) =
                    (N(keys[0]),N(keys[1]),D(keys[2]),D(keys[3]),N(keys[4]),N(keys[5]));
                play.Extra = string.Join('\t', a.Skip(Columns + 1));
            }
            var extra = play.Extra.Split('\t', 2);
            if (extra[0].StartsWith("lazer1:", StringComparison.Ordinal) &&
                double.TryParse(extra[0][7..], NumberStyles.Float, Inv, out double acc) && acc is >= 0 and <= 1)
            {
                play.LazerAccuracy = acc;
                play.Extra = extra.Length == 2 ? extra[1] : "";
            }
            return play;
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

/// <summary>
/// osu!'s replays (Data\r) analysed once each into plays.tsv. osu!stable writes a replay for every pass it keeps
/// a local score of: fails, quits and retries leave none. Read only; osu! is never touched.
/// </summary>
public static class PlayIndex
{
    /// <summary>Raise when the analysis changes: every replay still in Data\r is analysed again.</summary>
    internal static string LazerStatus = "";
    public const int AnalysisVersion = 4; // refresh cached timing after correcting early lazer judgements

    /// <summary>Plays the player did not make with their own hands (auto, autopilot, cinema, target practice, relax).</summary>
    public const int NotOwnPlay = Osu.ModAutoplay | Osu.ModAutopilot | Osu.ModCinema | Osu.ModTarget | Osu.ModRelax;

    public static List<Play> Load() => Read().Plays;

    /// <summary>
    /// plays.tsv: one play per replay file, and the lines nib cannot read (a newer nib's, a broken one, a second line
    /// for a file): those go back into the file as they are. A file that is there but cannot be read throws.
    /// </summary>
    internal static (List<Play> Plays, List<string> Unread) Read()
    {
        var plays = new List<Play>();
        var unread = new List<string>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in StatsStore.ReadLines(StatsStore.PlaysFile) ?? [])
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (Play.Parse(line) is { } p && files.Add(p.File)) plays.Add(p);
            else unread.Add(line);
        }
        return (plays, unread);
    }

    public static void Save(IEnumerable<Play> plays, IEnumerable<string>? unread = null)
    {
        var sb = new StringBuilder();
        sb.Append("# nib stats: osu!'s replays (Data\\r), one analysed play per line. lines stay when osu! deletes a replay.\n");
        sb.Append(Play.Header).Append('\n');
        foreach (var p in plays.OrderBy(p => p.Played)) sb.Append(p.ToLine()).Append('\n');
        foreach (var line in unread ?? []) sb.Append(line).Append('\n');
        StatsStore.WriteHistory(StatsStore.PlaysFile, sb.ToString());
    }

    /// <summary>
    /// plays.tsv brought up to date with Data\r: new and changed replays are analysed, the rest is read back. A replay
    /// whose map was missing is tried again once osu!.db has changed. Every play, oldest first.
    /// </summary>
    public static List<Play> Update(Action<string>? progress = null, CancellationToken ct = default, bool sourceChanged = false)
    {
        var known = new Dictionary<string, Play>(StringComparer.OrdinalIgnoreCase);
        var (loaded, unread) = Read();
        foreach (var p in loaded) known[p.File] = p;
        bool changed = false;
        if (Replays.Folder is { } folder && Directory.Exists(folder))
        {
            long dbStamp = OsuLocal.Dir is { } od && File.Exists(Path.Combine(od, "osu!.db"))
                ? File.GetLastWriteTimeUtc(Path.Combine(od, "osu!.db")).Ticks : 0;
            var todo = new DirectoryInfo(folder).EnumerateFiles("*.osr").Where(f =>
                !known.TryGetValue(f.Name, out var p) || p.Size != f.Length || p.Stamp != f.LastWriteTimeUtc.Ticks ||
                p.Version < AnalysisVersion || sourceChanged ||
                (p.Status is "nomap" or "other" && dbStamp > p.Checked) ||
                (p.Status is "retry" or "bad" && DateTime.UtcNow.Ticks - p.Checked > TimeSpan.FromMinutes(p.Status == "retry" ? 1 : 60).Ticks)).OrderBy(f => f.LastWriteTimeUtc).ToList();
            if (todo.Count > 0)
            {
                progress?.Invoke("reading osu!.db");
                var (player, maps) = OsuLocal.Maps(progress);
                var parsed = new Dictionary<string, Beatmap?>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < todo.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke($"reading replays {i + 1}/{todo.Count}");
                    var p = Analyze(todo[i], player, maps, parsed);
                    if (known.TryGetValue(p.File, out var previous))
                    {
                        // An upgrade must not erase an analysed play when its song is gone.
                        if (previous.Ok && !p.Ok) continue;
                        p.Extra = previous.Extra;
                    }
                    known[p.File] = p;
                }
                changed = true;
            }
        }
        var lazer = Lazer.Read();
        var cache = new Dictionary<string, Beatmap?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in lazer.Scores.Values.Where(x => x.Pass))
        {
            ct.ThrowIfCancellationRequested();
            var f = entry.File;
            if (known.TryGetValue(f.Name, out var old) && old.Version >= AnalysisVersion &&
                old.Stamp == f.LastWriteTimeUtc.Ticks && old.Size == f.Length && old.Ok &&
                Math.Abs(old.LazerAccuracy - entry.Accuracy) < 1e-8) continue;
            progress?.Invoke("reading lazer replays");
            var play = Analyze(f, lazer.Player, lazer.Maps, cache, modernLazer: !entry.Legacy);
            if (!play.Ok) continue;
            play.LazerAccuracy = entry.Accuracy;
            play.Extra = old?.Extra ?? "";
            known[f.Name] = play;
            changed = true;
        }
        LazerStatus = lazer.Error ?? (Lazer.Installed ? $"{lazer.Scores.Count} own replays" : "");
        if (changed) Save(known.Values, unread);
        return known.Values.OrderBy(p => p.Played).ToList();
    }

    /// <summary>One replay: header, map, timing (ur), clicks against the circle centres, snaps at the turns (see <see cref="Replays.Analyze"/>).</summary>
    public static Play Analyze(FileInfo f, string player, IReadOnlyDictionary<string, MapInfo> maps, Dictionary<string, Beatmap?> parsed, bool modernLazer = false)
    {
        var p = new Play { Version = AnalysisVersion, File = f.Name, Size = f.Length, Stamp = f.LastWriteTimeUtc.Ticks, Checked = DateTime.UtcNow.Ticks };
        try
        {
            var rp = Replay.Read(f.FullName);
            p.Played = rp.Played > DateTime.MinValue ? rp.Played : f.LastWriteTimeUtc;
            (p.Md5, p.Player, p.Mods) = (rp.MapMd5, rp.Player, rp.Mods);
            (p.N300, p.N100, p.N50, p.NMiss, p.Score, p.Combo, p.Perfect) = (rp.N300, rp.N100, rp.N50, rp.NMiss, rp.Score, rp.Combo, rp.Perfect);
            if (rp.Mode != 0) return Done(p, "mode");
            if ((rp.Mods & NotOwnPlay) != 0) return Done(p, "auto");
            if (player.Length > 0 && rp.Player.Length > 0 && !rp.Player.Equals(player, StringComparison.OrdinalIgnoreCase)) return Done(p, "other");
            if (!maps.TryGetValue(rp.MapMd5, out var info)) return Done(p, "nomap");
            if (!parsed.TryGetValue(rp.MapMd5, out var bm))
            {
                bm = File.Exists(info.Path) ? Beatmap.Parse(File.ReadAllText(info.Path)) : null;
                parsed[rp.MapMd5] = bm;
            }
            if (bm == null || bm.Objects.Count == 0) return Done(p, "nomap");
            if (bm.Mode != 0) return Done(p, "mode");

            double rate = Osu.Rate(rp.Mods);
            bool hr = (rp.Mods & Osu.ModHardRock) != 0, ez = (rp.Mods & Osu.ModEasy) != 0;
            var (cs, od) = Osu.Apply(rp.Mods, bm.CS, bm.OD);
            p.Title = info.Artist.Length > 0 || info.Title.Length > 0 ? info.Name : bm.Name;
            p.Stars = info.StarsFor(rp.Mods);
            (p.CS, p.OD) = (cs, od);
            p.AR = hr ? Math.Min(10, bm.AR * 1.4) : ez ? bm.AR * 0.5 : bm.AR;
            double drain = double.IsFinite(info.DrainS) && info.DrainS > 0 ? info.DrainS : (bm.Objects[^1].T - bm.Objects[0].T) / 1000;
            p.Length = drain / rate;
            p.Bpm = info.Bpm * rate;

            var notes = Replays.Notes(bm, hr, rate);
            var keys = new List<string>();
            var (track, presses) = rp.Frames(keys);
            double radius = Osu.Radius(cs), window = Osu.Window50(od);
            p.Notes = notes.Count;
            int last = -1, previous = -1;
            var errors = HitErrors(notes, track, presses, radius, window, (i,j) =>
            {
                if (keys[j] is not ("k1" or "k2")) return;
                double error = (presses[j] - notes[i].T) / rate;
                if (keys[j] == "k1") { p.K1++; p.K1Ms += error; }
                else { p.K2++; p.K2Ms += error; }
                if (last >= 0 && last + 1 == i && previous + 1 == j && notes[i].Run == notes[last].Run)
                {
                    p.Pairs++;
                    if (keys[previous] != keys[j]) p.Switches++;
                }
                last = i;
                previous = j;
            }, modernLazer: modernLazer);
            p.Hits = errors.Count;
            if (errors.Count >= 2)
            {
                p.Ur = 10 * Sd(errors) / rate;
                p.Early = errors.Average() / rate;
            }
            var clicks = Aim.Landings(notes, track, presses, radius, window);
            double e2 = 0;
            int en = 0;
            for (int i = 0; i < notes.Count; i++)
                if (clicks[i].Pressed)
                {
                    e2 += Sq(clicks[i].X - notes[i].X) + Sq(clicks[i].Y - notes[i].Y);
                    en++;
                }
            if (en > 0) p.Aim = Math.Sqrt(e2 / en) / radius;
            // the snaps where the cursor turned: a key press comes a little before the turn and would read as undershoot
            var land = Aim.Landings(notes, track, null, radius, window);
            p.Snaps = SnapSums.Of(Snap.Usable(Aim.SnapTrials(notes, land, maxGap: Aim.MaxGap * rate)));
            return Done(p, "ok");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Done(p, "retry");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Done(p, "bad");  // unreadable or cut short (osu! still writing it): tried again when the file changes
        }
    }

    private static Play Done(Play p, string status)
    {
        p.Status = status;
        return p;
    }

    public enum BoundaryOrder { Recorded, PreviousFrame }

    /// <summary>
    /// Key press minus note time (song ms) for each circle / slider head osu! counts as hit. Presses in order, each
    /// against the earliest open note: inside its 50 window with the cursor on the circle = a hit; up to 400 ms early
    /// on the circle = osu!'s early-click miss; off the circle = nothing (the circle shakes). A note whose window
    /// passes without a hit is a miss.
    /// </summary>
    public static List<double> HitErrors(IReadOnlyList<AimNote> notes, IReadOnlyList<TrackPoint> track, IReadOnlyList<double> presses,
                                         double radius, double window, Action<int, int>? judged = null, Action<int, int>? missedTap = null,
                                         Action<int, int>? outside = null, bool modernLazer = false,
                                         IReadOnlyList<double>? notBefore = null, IReadOnlyList<int>? pressFrames = null,
                                         BoundaryOrder boundary = BoundaryOrder.Recorded, IReadOnlyList<double>? sliderEnds = null)
    {
        var errors = new List<double>();
        double r2 = radius * radius;
        // In classic replay review the first integer ms outside the scoring
        // window can still block a following object during that update.
        bool classic = !modernLazer && pressFrames != null;
        int j = 0;
        for (int press = 0; press < presses.Count; press++)
        {
            double t = presses[press];
            int frame = pressFrames?[press] ?? -1;
            // A second frame at the same timestamp has already crossed that boundary.
            bool firstAtTime = frame <= 0 || track[frame-1].T < t;
            bool block = firstAtTime && boundary == BoundaryOrder.Recorded;
            double lockWindow = classic && block ? Math.Ceiling(window) : window;
            int open = j;
            while (j < notes.Count && (t > notes[j].T + lockWindow ||
                sliderEnds != null && t >= sliderEnds[j])) j++;
            if (j >= notes.Count) break;
            if (t < notes[j].T - EarlyMiss) continue;
            if (notBefore != null && t < notBefore[j]) continue;
            // Multiple cursor frames may share the timestamp of a key transition.
            var (x, y) = frame < 0 ? Aim.At(track,t) : (track[frame].X,track[frame].Y);
            // Estimate classic input order at the expiry boundary. If the previous
            // object was still open on the preceding frame, a late tap on it
            // should not also hit an overlapping target in the same update.
            if (classic && j > open && frame > 0 && t > notes[j-1].T + lockWindow &&
                (sliderEnds == null || t < sliderEnds[j-1]))
            {
                var expired = notes[j-1];
                int before = frame-1;
                while (before >= 0 && track[before].T == t) before--;
                // No sample between the expiry and the key transition. Some
                // legacy replays still have the previous note open at input.
                double distance = Sq(x-expired.X)+Sq(y-expired.Y);
                bool sampled = boundary == BoundaryOrder.PreviousFrame;
                if (sampled && track[frame-1].T <= expired.T+window)
                {
                    if (distance <= r2) missedTap?.Invoke(j-1,press);
                    else outside?.Invoke(j-1,press);
                    continue;
                }
                // When cursor motion and input have the same timestamp, use
                // the nearer centre to disambiguate two overlapping circles.
                if (before >= 0 && track[before].T <= expired.T+window && distance <= r2 &&
                    (!sampled && t > expired.T + Math.Ceiling(window) ||
                     distance < Sq(x-notes[j].X)+Sq(y-notes[j].Y)))
                {
                    missedTap?.Invoke(j-1,press);
                    continue;
                }
            }
            // In lazer an overdue object outside the cursor no longer blocks
            // a later judgement, including an early miss on the next target.
            if (modernLazer)
            {
                for (int k = j; k < notes.Count && notes[k].T <= t + EarlyMiss; k++)
                {
                    var target = notes[k];
                    if (Sq(x - target.X) + Sq(y - target.Y) <= r2) { j = k; break; }
                    if (target.T > t) break;
                }
            }
            var n = notes[j];
            if (Sq(x - n.X) + Sq(y - n.Y) > r2) { outside?.Invoke(j, press); continue; }
            if (Math.Abs(t-n.T) <= window) { errors.Add(t - n.T); judged?.Invoke(j, press); }
            else missedTap?.Invoke(j, press);
            j++;
        }
        return errors;
    }

    /// <summary>How early a click on a circle still counts against it (as a miss), ms.</summary>
    public const double EarlyMiss = 400;

    private static double Sq(double v) => v * v;

    internal static double Sd(IReadOnlyCollection<double> v)
    {
        if (v.Count < 2) return double.NaN;
        double m = v.Average();
        return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Count - 1));
    }
}
