namespace Nib;

internal sealed record Attempt(DateTime End, DateTime Start, int Session, string Hash, int Mods, string Title,
    int Count, int Total, PlayRow? Pass, FailRow? Fail)
{
    public (string, int) Key => (Hash.Length > 0 ? Hash.ToLowerInvariant() : "score " + (Fail?.S.Id ?? Pass!.ScoreId), Mods);
    public double Done => Pass != null ? 1 : Total > 0 ? Math.Min(1, Count / (double)Total) : -1;
}

internal static class MapReview
{
    // Read only the official local index here. Do not hash the whole Songs folder on every stats refresh.
    static Dictionary<string,string> Paths()
    {
        if (OsuLocal.Dir is not { } dir || !File.Exists(Path.Combine(dir, "osu!.db"))) return [];
        return OsuLocal.ReadDb(Path.Combine(dir, "osu!.db"), OsuLocal.Songs ?? Path.Combine(dir, "Songs"));
    }

    public static Beatmap? Load(string hash)
    {
        var paths = OsuLocal.MapIndex();
        if (!paths.TryGetValue(hash, out var file) || !File.Exists(file))
            file = Lazer.Read().Maps.GetValueOrDefault(hash)?.Path;
        if (!File.Exists(file)) return null;
        var b = Beatmap.Parse(File.ReadAllText(file));
        return b is { Mode: 0, Objects.Count: > 0 } ? b : null;
    }

    public static void EstimateTimes(ServerData data)
    {
        var groups = data.Scores.Where(x => x.Recent && !x.Passed && x.Md5.Length > 0 && x.Judged > 0)
            .GroupBy(x => x.Md5).ToList();
        if (groups.Count == 0) return;
        Dictionary<string,string> paths;
        try { paths = Paths(); } catch { return; }
        foreach (var g in groups)
        {
            if (!paths.TryGetValue(g.Key, out var path)) continue;
            try
            {
                var text = File.ReadAllText(path);
                var b = Beatmap.Parse(text);
                foreach (var s in g)
                {
                    if (s.Objects != b.Objects.Count || s.Judged > s.Objects) continue;
                    double active = b.ElapsedTo(s.Judged, s.Mods);
                    if (active > 0 && double.IsFinite(active)) s.PlayedSeconds = active;
                }
            }
            catch { /* missing or invalid map: retain the object fraction estimate */ }
        }
    }

    public static PlaySet Practice(Beatmap map, int first, int last, int mods, double speed)
    {
        bool hr = (mods & Osu.ModHardRock) != 0, ez = (mods & Osu.ModEasy) != 0;
        var (cs, od) = Osu.Apply(mods, map.CS, map.OD);
        var b = new Beatmap { CS = cs, OD = od, AR = hr ? Math.Min(10, map.AR * 1.4) : ez ? map.AR / 2 : map.AR,
            FormatVersion = map.FormatVersion, Timing = map.Timing, SliderMultiplier = map.SliderMultiplier,
            SliderTickRate = map.SliderTickRate, StackLeniency = map.StackLeniency };
        int start = Math.Clamp(first - 1, 0, map.Objects.Count - 1);
        double lead = map.Objects[start].T - 2000 * Osu.Rate(mods);
        while (start > 0 && map.Objects[start - 1].T >= lead) start--;
        foreach (var o in map.Objects.Skip(start).Take(last - start + 3))
        {
            var curve = o.Curve;
            if (hr && curve != null) curve = curve with { Points = curve.Points.Select(p => (p.X, 384 - p.Y)).ToArray() };
            b.Objects.Add(hr ? o with { Y = 384 - o.Y, Curve = curve } : o);
        }
        return MapPlay.Build(b, speed * Osu.Rate(mods), $"practice   #{first}-{last}   {speed:0%}");
    }

    internal record Latest(Beatmap Map, Replay Replay, Review Data, int Count)
    {
        public string MissSummary => DescribeMisses(Replay.NMiss, Data.Misses.Count) +
            (Data.Recovered ? " · alternative note lock" : "");
        public string MissTip => "miss count from the score · locations inferred from replay frames" +
            (Data.Recovered ? "\nstrict note lock could not produce the recorded combo · estimated using object start times" : "");
    }

    // The score is authoritative. Frames can suggest locations, never change the total.
    internal static string DescribeMisses(int recorded, int markers)
    {
        string total = $"{recorded} {(recorded == 1 ? "miss" : "misses")}";
        if (recorded == 0) return total;
        if (markers < recorded) return $"{total} · {recorded-markers} unlocated";
        if (markers > recorded) return $"{total} · {markers} possible locations";
        return total + " · estimated locations";
    }
    internal static string Newest(IEnumerable<string> files, string player)
    {
        if (string.IsNullOrWhiteSpace(player)) throw new InvalidDataException("no player in osu!.db · sign in to osu!stable first");
        string? path = null;
        DateTime newest = DateTime.MinValue;
        foreach (var file in files)
        {
            try
            {
                var r = Replay.Read(file, headerOnly: true);
                if (r.Mode != 0 || r.Played <= newest || !player.Equals(r.Player, StringComparison.OrdinalIgnoreCase) ||
                    (r.Mods & (Osu.ModAutoplay | Osu.ModAutopilot | Osu.ModCinema | Osu.ModTarget)) != 0) continue;
                newest = r.Played;
                path = file;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return path ?? throw new InvalidDataException("no own osu!standard replay found · F2 on game over saves a copy");
    }

    internal static bool Matches(Replay rp, Attempt x, string player)
    {
        var p = x.Pass?.P;
        var s = x.Fail?.S;
        return player.Length > 0 && rp.Mode == 0 && rp.Player.Equals(player, StringComparison.OrdinalIgnoreCase)
            && rp.MapMd5.Equals(x.Hash, StringComparison.OrdinalIgnoreCase) && rp.Mods == x.Mods
            && rp.Combo == (p?.Combo ?? s!.Combo)
            && rp.N300 == (p?.N300 ?? s!.N300) && rp.N100 == (p?.N100 ?? s!.N100)
            && rp.N50 == (p?.N50 ?? s!.N50) && rp.NMiss == (p?.NMiss ?? s!.NMiss)
            && (x.Pass is { FromServer: false } ? rp.Played == x.End : Math.Abs((rp.Played-x.End).TotalSeconds) < 10);
    }

    // A score, never the latest play of its difficulty. A second matching
    // export with a different timestamp is ambiguous for a server result.
    internal static Latest ReadScore(Attempt x, string serverPlayer, CancellationToken ct = default)
    {
        var local = x.Pass is { FromServer: false } pass ? pass.P : null;
        string player = local?.Player ?? serverPlayer;
        Replay? replay = null;
        MapInfo? map = null;
        if (local != null && double.IsFinite(local.LazerAccuracy))
        {
            var data = Lazer.Read();
            if (data.Scores.TryGetValue(local.File, out var entry))
            {
                replay = Replay.Read(entry.File.FullName);
                replay.LazerAccuracy = entry.Accuracy;
                replay.ModernLazer = !entry.Legacy;
                map = data.Maps.GetValueOrDefault(x.Hash);
            }
            else throw new InvalidDataException(data.Error ?? "this lazer replay is no longer available locally");
        }
        else
        {
            if (local != null && Replays.Folder is { } folder)
            {
                var path = Path.Combine(folder, Path.GetFileName(local.File));
                if (File.Exists(path)) replay = Replay.Read(path);
            }
            if (replay == null && OsuLocal.Dir is { } dir && Directory.Exists(Path.Combine(dir,"Replays")))
            {
                string? found = null;
                DateTime time = default;
                foreach (string path in Directory.EnumerateFiles(Path.Combine(dir,"Replays"), "*.osr"))
                {
                    ct.ThrowIfCancellationRequested();
                    Replay candidate;
                    try { candidate = Replay.Read(path, headerOnly:true); }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
                    if (!Matches(candidate, x, player)) continue;
                    if (found != null && candidate.Played != time)
                        throw new InvalidDataException("multiple matching exports · cannot identify this attempt");
                    found = path;
                    time = candidate.Played;
                }
                if (found != null) replay = Replay.Read(found);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (replay == null) throw new InvalidDataException("no matching local replay · a score alone has no cursor or tap data");
        if (!Matches(replay,x,player)) throw new InvalidDataException("replay does not match this score");
        if (map == null || !File.Exists(map.Path)) map = OsuLocal.Maps().Maps.GetValueOrDefault(x.Hash);
        if (map == null || !File.Exists(map.Path)) map = Lazer.Read().Maps.GetValueOrDefault(x.Hash);
        ct.ThrowIfCancellationRequested();
        return ReviewReplay(replay, map);
    }

    public static Latest ReadLatest()
    {
        var lazer = Lazer.Read();
        var (player, maps) = OsuLocal.Maps();
        Replay? rp = null;
        if (OsuLocal.Dir is { } dir && player.Length > 0)
        {
            var files = new[] { Path.Combine(dir, "Data", "r"), Path.Combine(dir, "Replays") }
                .Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.osr"));
            try { rp = Replay.Read(Newest(files, player)); }
            catch (InvalidDataException) when (lazer.Scores.Count > 0) { }
        }
        foreach (var entry in lazer.Scores.Values.OrderByDescending(x => x.Time))
        {
            if (rp != null && entry.Time <= rp.Played) break;
            try
            {
                var candidate = Replay.Read(entry.File.FullName);
                if (candidate.Mode != 0 || (candidate.Mods & (PlayIndex.NotOwnPlay & ~Osu.ModRelax)) != 0 ||
                    !lazer.Player.Equals(candidate.Player, StringComparison.OrdinalIgnoreCase)) continue;
                rp = candidate;
                rp.ModernLazer = !entry.Legacy;
                rp.LazerAccuracy = entry.Accuracy;
                player = lazer.Player;
                maps = lazer.Maps;
                break;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        if (rp == null) throw new InvalidDataException(lazer.Error ?? "no own standard replay found in stable or lazer");
        if (!player.Equals(rp.Player, StringComparison.OrdinalIgnoreCase)) throw new IOException("replay changed · try again");
        return ReviewReplay(rp, maps.GetValueOrDefault(rp.MapMd5));
    }

    private static Latest ReviewReplay(Replay rp, MapInfo? info)
    {
        if ((rp.Mods & Osu.ModRelax) != 0) throw new InvalidDataException("relax replay · no manual taps to judge");
        if (info == null || !File.Exists(info.Path))
            throw new InvalidDataException("replay found · matching difficulty missing locally");
        var bytes = File.ReadAllBytes(info.Path);
        if (!Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes)).Equals(rp.MapMd5, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("map changed since this play · restore the matching difficulty");
        var map = Beatmap.Parse(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
        int count = rp.N300 + rp.N100 + rp.N50 + rp.NMiss;
        if (map.Mode != 0 || count <= 0 || count > map.Objects.Count) throw new InvalidDataException("invalid play length");
        var review = Analyze(rp, map, count, stacked: true);
        if (review.Track.Count == 0) throw new InvalidDataException("replay contains no cursor frames");
        // A clean score can still have missed slider heads. Never present those as misses.
        if (rp.NMiss == 0) review.Misses.Clear();
        return new(map, rp, review, count);
    }

    internal record Miss(int Number, double T, double X, double Y, string Reason, string Evidence, double? Tap, int? BlockedBy = null,
        double Duration = 0)
    {
        public double SeekEnd => Math.Max(Math.Max(180,Duration), (Tap ?? T)-T);
    }

    // Nodes are in map order. Follow only observed in-window taps on target
    // while an earlier object was open. A blocker hit later is not a root miss.
    internal static List<List<int>> LockChains(IReadOnlyList<Miss> misses)
    {
        var seen = new Dictionary<int,int>();
        var groups = new Dictionary<int,List<int>>();
        for (int i = 0; i < misses.Count; ++i)
        {
            var m = misses[i];
            int root = i;
            if (m.BlockedBy is int parent && parent < m.Number && seen.TryGetValue(parent, out root))
            {
                if (!groups.TryGetValue(root, out var chain)) groups[root] = chain = [root];
                chain.Add(i);
            }
            else root = i;
            seen[m.Number] = root;
        }
        return groups.OrderBy(g => g.Key).Select(g => g.Value).ToList();
    }

    internal static Miss Diagnose(int number, AimNote n, AimNote? previous, List<TrackPoint> track,
        double? tap, double radius, double window, double rate, int? blocker = null, int? tapFrame = null)
    {
        Miss Result(string reason, string detail) => new(number, n.T, n.X, n.Y, reason, detail, tap);
        if (tap is not double t)
        {
            if (track.Count == 0 || n.T < track[0].T || n.T > track[^1].T)
                return Result("unclear", "no frames around this object");
            var pos = Aim.At(track, n.T);
            double distance = Math.Sqrt(Math.Pow(pos.X-n.X,2) + Math.Pow(pos.Y-n.Y,2));
            return Result("no separate tap", $"no unassigned press nearby · cursor {distance/radius:0.00} radii from centre on the beat");
        }
        var (x,y) = tapFrame is int f ? (track[f].X,track[f].Y) : Aim.At(track,t);
        double dx = x-n.X, dy = y-n.Y, d = Math.Sqrt(dx*dx+dy*dy);
        string detail = $"tap {(t-n.T)/rate:+0;-0;0} ms · window ±{window/rate:0} ms";
        if (d <= radius)
        {
            detail += " · cursor inside the circle";
            if (Math.Abs(t-n.T) > window) return Result(t < n.T ? "early tap" : "late tap",detail);
            if (blocker is not int id) return Result("unclear",detail);
            return Result("possible note lock",detail + $" · #{id} still open") with { BlockedBy = id };
        }
        string why = Math.Abs(t-n.T) > window ? "aim and timing" : "off target";
        if (why == "off target" && previous is { } p && p.Run == n.Run)
        {
            double a = n.X-p.X, b = n.Y-p.Y, length = Math.Sqrt(a*a+b*b);
            double along = (a*dx+b*dy)/Math.Max(1,length);
            if (length > 2*radius && Math.Abs(along) > .75*d) why = along > 0 ? "overshoot" : "undershoot";
        }
        string direction = Math.Abs(dx) >= Math.Abs(dy) ? dx < 0 ? "left" : "right" : dy < 0 ? "above" : "below";
        return Result(why, detail + $" · {d-radius:0.#} osu px outside the edge ({direction})");
    }
    internal record Target(int Number, int ComboNumber, double T, double X, double Y);
    internal record Review(List<TrackPoint> Track, List<Miss> Misses, double Radius, string Keys, List<double> Presses,
        List<byte> Held, List<string> TapKeys, List<Target> Targets, List<int> PressFrames, bool Recovered = false)
    {
        public TrackPoint TapAt(int i) => Track[PressFrames[i]];
    }
    // Last frame at or before a song timestamp. Use the same index when seeking
    // backwards, so a key released later cannot stay pressed on the new frame.
    internal static int FrameAt(List<TrackPoint> track, double t)
    {
        int lo = 0, hi = track.Count;
        while (lo < hi)
        {
            int mid = (lo+hi)/2;
            if (track[mid].T <= t) lo = mid+1;
            else hi = mid;
        }
        return lo-1;
    }
    // osu!'s last hittable integer offset is one millisecond below the OD limit.
    internal static double ReviewWindow(double od) => Math.Floor(Osu.Window50(od)) - 0.5;

    // osu! LegacyRulesetExtensions.CalculateScaleFromCircleSize: compatibility
    // for historical playfield rounding. Scale the stack displacement as well.
    internal const double ReplayScale = 1.00041;

    // A classic slider can still score after missing its head. Walk the replay
    // in song time, translating each event from the lab's scaled clock.
    internal static bool CollectedPart(PlayObject slider, double start, double rate, double radius,
        List<TrackPoint> track, List<byte> held)
    {
        int frame = FrameAt(track, start);
        bool tracking = false;
        bool Inside(double x, double y, double bx, double by)
        {
            double r = radius * (tracking ? PlayJudge.Follow : 1);
            return (x-bx)*(x-bx) + (y-by)*(y-by) <= r*r;
        }
        // The pen may already be held inside the slider at its start, even
        // without a fresh press. FrameAt includes an exact start sample.
        if (frame >= 0 && held[frame] != 0)
        {
            var pos = Aim.At(track,start);
            tracking = Inside(pos.X,pos.Y,slider.X,slider.Y);
        }
        foreach (var part in slider.Events)
        {
            double time = start + (part.T - slider.T) * rate;
            while (frame + 1 < track.Count && track[frame+1].T <= time)
            {
                var p = track[++frame];
                var ball = slider.BallAt(slider.T + (p.T-start)/rate);
                tracking = held[frame] != 0 && Inside(p.X,p.Y,ball.X,ball.Y);
            }
            if (frame < 0 || held[frame] == 0 || time > track[^1].T) continue;
            var pos = Aim.At(track,time);
            if (Inside(pos.X,pos.Y,part.X,part.Y)) return true;
        }
        return false;
    }

    // Replay samples give an estimate of rotation, not the game's smoothed
    // spinner velocity. Skip incomplete recordings and auto-spin.
    internal static Miss? SpinnerMiss(int number, HitObject spinner, double od, bool modern,
        List<TrackPoint> track, List<byte> held)
    {
        double start = spinner.T, end = spinner.SpinEnd;
        double required = Math.Floor((end-start) / 1000 * MapPlay.DifficultyRange(od,1.5,2.5,3.75) + .0001);
        if (!(required > 0) || track.Count == 0 || track[0].T > start || track[^1].T < end) return null;
        double turns = 0;
        int samples = 0;
        for (int i = FrameAt(track,start)+1; i < track.Count && track[i].T <= end; i++)
        {
            var p = track[i-1];
            var q = track[i];
            if (q.T-p.T > 100) return null;
            samples++;
            if (held[i-1] == 0 || p.T < start) continue;
            double angle = Math.Atan2(q.Y-192,q.X-256) - Math.Atan2(p.Y-192,p.X-256);
            turns += Math.Abs(Math.IEEERemainder(angle, Math.Tau)) / Math.Tau;
        }
        // Stable has a different scoring model. Flag only a completely idle spinner there.
        if (samples < 2 || turns > (modern ? .75 * required : 0)) return null;
        return new(number,start,256,192,"low rotation",$"~{turns:0.0} turns while held · {end-start:0} ms spinner",null,Duration:end-start);
    }

    internal sealed class Judgements(int count)
    {
        public readonly int[] HitBy = new int[count]; // one-based press index, zero if missed
        public readonly Dictionary<int,int> MissedTaps = [];
        public readonly Dictionary<int,int> Outside = [];
        public bool Recovered;
        public bool ComboImpossible;
    }

    // Classic note lock also covers a slider after its head was tapped.
    // Compare object times on the map clock. Objects touching within 3 ms
    // can overlap and should not block one another (osu! LegacyHitPolicy).
    internal static double[] LockEnds(IReadOnlyList<PlayObject> objects, IReadOnlyList<AimNote> notes, double rate)
    {
        var ends = new double[notes.Count];
        int note = 0;
        for (int i = 0; i < objects.Count && note < notes.Count; i++)
        {
            var obj = objects[i];
            if (obj.IsSpinner) continue;
            ends[note] = double.NegativeInfinity;
            if (i > 0)
            {
                var prev = objects[i-1];
                double gap = (obj.T-prev.End)*rate;
                if ((prev.IsSlider || prev.IsSpinner) && gap > 3)
                {
                    // Stable checks the last slider tick before the visual end.
                    double release = prev.IsSlider && prev.Events.Length > 0 ? prev.Events[^1].T : prev.End;
                    ends[note] = notes[note].T - (obj.T-release)*rate;
                }
            }
            note++;
        }
        return ends;
    }

    internal static Judgements Judge(Replay rp, IReadOnlyList<AimNote> notes, List<TrackPoint> track,
        List<double> presses, double radius, double od, IReadOnlyList<PlayObject>? objects, int limit,
        List<int>? pressFrames = null)
    {
        double window = objects == null ? Osu.Window50(od) : ReviewWindow(od);
        var lockEnds = objects != null && !rp.ModernLazer && notes.Count > 0
            ? LockEnds(objects,notes,Osu.Rate(rp.Mods))
            : null;
        // A short classic slider may already be over while its head's
        // timing window is still open. Let the next object receive that tap.
        double[]? sliderEnds = null;
        if (objects != null && !rp.ModernLazer)
        {
            int i = 0;
            foreach (var obj in objects)
            {
                if (i >= notes.Count) break;
                if (obj.IsSpinner) continue;
                double duration = (obj.End-obj.T)*Osu.Rate(rp.Mods);
                if (obj.IsSlider && duration < window)
                {
                    if (sliderEnds == null)
                    {
                        sliderEnds = new double[notes.Count];
                        Array.Fill(sliderEnds,double.PositiveInfinity);
                    }
                    sliderEnds[i] = notes[i].T + Math.Floor(duration + 1e-7);
                }
                i++;
            }
        }
        Judgements Run(bool loose)
        {
            var result = new Judgements(notes.Count);
            PlayIndex.HitErrors(notes,track,presses,radius,window,
                (i,j) => result.HitBy[i] = j+1, (i,j) => result.MissedTaps[i] = j,
                (i,j) => result.Outside[j] = i, modernLazer:loose,notBefore:loose ? null : lockEnds,
                pressFrames:pressFrames,boundary:PlayIndex.BoundaryOrder.PreviousFrame,sliderEnds:sliderEnds);
            return result;
        }
        var normal = Run(rp.ModernLazer);
        if (rp.ModernLazer || objects == null || limit != objects.Count || rp.Combo <= 0) return normal;

        // A missed circle resets combo. Credit every slider part and spinner,
        // even when tracking is uncertain, to get an upper bound on the streak.
        // A strict lock chain below the recorded max combo cannot describe this play.
        (int Combo, int Fifties) Bounds(Judgements result)
        {
            int streak = 0, max = 0, fifties = 0, i = 0;
            double good = Math.Floor(Osu.Window100(od));
            foreach (var obj in objects)
            {
                if (!obj.IsSpinner)
                {
                    int press = result.HitBy[i++] - 1;
                    if (!obj.IsSlider)
                    {
                        if (press < 0) { streak = 0; continue; }
                        if (Math.Abs(presses[press]-notes[i-1].T) >= good) fifties++;
                    }
                }
                streak += 1 + obj.Events.Length;
                max = Math.Max(max,streak);
            }
            return (max,fifties);
        }
        if (Bounds(normal).Combo >= rp.Combo) return normal;
        normal.ComboImpossible = true;
        // Try start-time ordering with the same tap coordinates and classic sliders.
        // Never pick a policy by fitting the number of misses.
        var alternative = Run(true);
        var bounds = Bounds(alternative);
        if (bounds.Combo != rp.Combo || bounds.Fifties > rp.N50) return normal;
        alternative.Recovered = true;
        return alternative;
    }

    public static Review Analyze(Replay rp, Beatmap map, int limit, bool stacked = false)
    {
        var keys = new List<string>();
        var held = new List<byte>();
        var targets = new List<Target>();
        var pressFrames = new List<int>();
        var (track, presses) = rp.Frames(keys, stacked ? held : null, pressFrames);
        if (track.Count == 0) throw new InvalidDataException("no cursor frames");
        double rate = Osu.Rate(rp.Mods);
        var (cs, od) = Osu.Apply(rp.Mods, map.CS, map.OD);
        double radius = Osu.Radius(cs), window = stacked ? ReviewWindow(od) : Osu.Window50(od);
        var notes = Replays.Notes(map, (rp.Mods & Osu.ModHardRock) != 0, rate);
        var numbers = map.Objects.Take(limit).Select((o,i) => (o,i)).Where(x => !x.o.Spinner).Select(x => x.i + 1).ToArray();
        IReadOnlyList<PlayObject>? objects = null;
        if (stacked)
        {
            radius *= ReplayScale;
            // A failed play can have cursor frames past the last judged object.
            // Later notes must not consume presses from the played section.
            if (numbers.Length < notes.Count) notes.RemoveRange(numbers.Length,notes.Count-numbers.Length);
            objects = Practice(map, 1, map.Objects.Count, rp.Mods, 1).Objects!;
            for (int i = 0; i < numbers.Length; i++)
            {
                var o = objects[numbers[i]-1];
                var n = notes[i];
                double x = n.X + (o.X-n.X)*ReplayScale, y = n.Y + (o.Y-n.Y)*ReplayScale;
                notes[i] = n with { X = x, Y = y };
                targets.Add(new(numbers[i],o.Number,n.T,x,y));
            }
        }
        var used = new bool[presses.Count];
        var judgement = Judge(rp,notes,track,presses,radius,od,objects,limit,stacked ? pressFrames : null);
        const int spunOut = 4096;
        var spins = new List<Miss>();
        if (stacked && (rp.Mods & spunOut) == 0)
            for (int i = 0; i < Math.Min(limit,map.Objects.Count); i++)
                if (map.Objects[i].Spinner && SpinnerMiss(i+1,map.Objects[i],od,rp.ModernLazer,track,held) is { } m)
                    spins.Add(m);

        // The score supplies the total for the UI. Never use it to select a
        // radius, an event order or a different set of estimated locations.
        var hits = new bool[numbers.Length];
        for (int i = 0; i < hits.Length; i++)
        {
            hits[i] = judgement.HitBy[i] > 0;
            if (!hits[i] && !rp.ModernLazer && objects != null && objects[numbers[i]-1] is { IsSlider:true } slider)
                hits[i] = CollectedPart(slider,notes[i].T,rate,radius,track,held);
        }
        var matched = judgement.MissedTaps;
        foreach (int j in matched.Values) used[j] = true;
        var openAtPress = judgement.Outside;
        var paths = new List<double>();
        var arrivals = new List<double>();
        int lastNote = -2, lastPress = -1;
        var offsets = new List<(string Key,double Error)>();
        for (int i = 0; i < numbers.Length; i++)
        {
            int j = judgement.HitBy[i]-1;
            if (j < 0) continue;
            used[j] = true;
            // Click-to-click path and continuous residence inside the target before the hit.
            // Skip short taps, slider exits, sparse samples and jumps across a missed object.
            var n = notes[i];
            if (lastNote + 1 == i && lastPress + 1 == j && notes[lastNote].Run == n.Run &&
                presses[j] - presses[lastPress] <= Aim.MaxGap * rate)
            {
                double Dist(double x, double y) => Math.Sqrt(x*x + y*y);
                var from = track[pressFrames[lastPress]];
                var to = track[pressFrames[j]];
                var (x0,y0) = (from.X,from.Y);
                var (x1,y1) = (to.X,to.Y);
                double chord = Dist(x1-x0,y1-y0);
                if (chord > 3*radius)
                {
                    double length = 0, entered = double.NaN, previousTime = presses[lastPress];
                    bool gap = false;
                    for (int k = pressFrames[lastPress]+1; k <= pressFrames[j]; k++)
                    {
                        var f = track[k];
                        if (f.T-previousTime > 40*rate) gap = true;
                        previousTime = f.T;
                        length += Dist(f.X-x0,f.Y-y0);
                        (x0,y0) = (f.X,f.Y);
                        if (Dist(f.X-n.X,f.Y-n.Y) > radius) entered = double.NaN;
                        else if (!double.IsFinite(entered)) entered = f.T;
                    }
                    if (!gap && length > 0 && double.IsFinite(length))
                    {
                        paths.Add(chord/length);
                        if (double.IsFinite(entered)) arrivals.Add((presses[j]-entered)/rate);
                    }
                }
            }
            (lastNote,lastPress) = (i,j);
            offsets.Add((keys[j], (presses[j] - notes[i].T) / rate));
        }
        // A successful tap cannot also explain a neighbouring miss. Reserve actual
        // early and late judgements first, then pair the closest remaining taps once.
        var candidates = new List<(double Delta,int Note,int Press)>();
        var misses = new List<Miss>();
        for (int i = 0; i < numbers.Length; i++)
        {
            if (hits[i] || matched.ContainsKey(i)) continue;
            var n = notes[i];
            int j = presses.BinarySearch(n.T - 2*window);
            for (j = j < 0 ? ~j : j; j < presses.Count && presses[j] <= n.T + 2*window; j++)
            {
                if (used[j]) continue;
                double delta = Math.Abs(presses[j]-n.T);
                if (delta > window)
                {
                    var pos = track[pressFrames[j]];
                    if (Math.Pow(pos.X-n.X,2)+Math.Pow(pos.Y-n.Y,2) > radius*radius) continue;
                }
                candidates.Add((delta,i,j));
            }
        }
        candidates.Sort();
        foreach (var (_,i,j) in candidates)
            if (!used[j] && matched.TryAdd(i,j)) used[j] = true;
        for (int i = 0; i < numbers.Length; i++)
        {
            if (hits[i]) continue;
            bool found = matched.TryGetValue(i, out int j);
            int? blocker = !rp.ModernLazer && !judgement.Recovered && found && openAtPress.TryGetValue(j, out int open) && open < i &&
                numbers[i]-numbers[open] == i-open ? numbers[open] : null; // no spinner in between
            misses.Add(Diagnose(numbers[i], notes[i], i > 0 ? notes[i-1] : null, track,
                found ? presses[j] : null, radius, window, rate, blocker, found ? pressFrames[j] : null));
        }
        if (spins.Count > 0)
        {
            misses.AddRange(spins);
            misses.Sort((a,b) => a.Number.CompareTo(b.Number));
        }
        string summary = string.Join("   ", offsets.GroupBy(x => x.Key).OrderBy(g => g.Key)
            .Select(g => $"{g.Key} {g.Count()} hits {g.Average(x=>x.Error):+0.0;-0.0;0} ms"));
        if (paths.Count >= 5)
            summary += $"\n{paths.Count} jumps   path efficiency {StatsMath.Median(paths):0.0%}";
        if (arrivals.Count >= 5)
            summary += $"   on target before tap ~{StatsMath.Median(arrivals):0} ms";
        return new(track, misses, radius, summary, presses, held, keys, targets, pressFrames, judgement.Recovered);
    }
}
