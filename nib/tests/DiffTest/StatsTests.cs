using System.Diagnostics;
using System.Globalization;
using Nib;

/// <summary>
/// 15. the stats page: plays.tsv, snap sums, hit errors, the profile journal, form / days / sessions / setups on
/// made-up plays, then this pc's replays (when there are any) indexed into a temporary folder.
/// </summary>
static class StatsTests
{
    public static void Run(Action<string, bool, string> check)
    {
        var inv = CultureInfo.InvariantCulture;
        var temp = Path.Combine(Path.GetTempPath(), $"nib-stats-test-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        var oldDir = StatsStore.Dir;
        StatsStore.Dir = temp;
        ProfileJournal.Unload();
        try
        {
            Placement(check);
            Tsv(check);
            Sums(check);
            Hits(check);
            Journal(check);
            Numbers(check);
            Progress(check);
            Durable(check);
            OsuFolder(check);
            var stable = new Play { Played = DateTime.UtcNow, Status = "ok", File = "copy.osr", N300 = 5, Player = "tester", Md5 = "test" };
            var copy = Play.Parse(stable.ToLine())!;
            copy.File = new string('a',64);
            copy.LazerAccuracy = 1;
            check("lazer import", StatsMath.Build([stable,copy], [], _ => null, null, DateTime.UtcNow).Plays == 1, "one pass across clients");
            var row = new PlayRow(stable, stable.Played.Date, 0, double.NaN, false, "A");
            var attempt = new Attempt(stable.Played, stable.Start, 0, stable.Md5, 0, "", 5, 5, row, null);
            var replay = new Replay { Played = stable.Played, MapMd5 = stable.Md5, Player = stable.Player, N300 = 5 };
            check("specific score", MapReview.Matches(replay,attempt,stable.Player)
                && !MapReview.Matches(replay,attempt with { End = stable.Played.AddSeconds(1) },stable.Player)
                && !MapReview.Matches(replay,attempt,"other"), "match player and exact local time");
            replay.N300--; replay.NMiss++;
            check("different score", !MapReview.Matches(replay,attempt,stable.Player), "same object count but different misses");
            var root = Lazer.Root;
            try
            {
                Lazer.Root = temp;
                if (ReviewTests.UseLibrary) ThisPc(check);
            }
            finally { Lazer.Root = root; }
            var sample = new Play { LazerAccuracy = .88934789, K1 = 10, Extra = "future" };
            check("lazer accuracy", Play.Parse(sample.ToLine()) is { Accuracy: .88934789, K1: 10, Extra: "future" } &&
                Lazer.FilePath(new string('.',64)) == null, "cache and hash validation");
            if (ReviewTests.UseLibrary && Lazer.Installed)
            {
                var data = Lazer.Read();
                var combined = PlayIndex.Update();
                var indexed = combined.Where(p => double.IsFinite(p.LazerAccuracy)).ToList();
                int unique = StatsMath.Build(combined, [], _ => null, null, DateTime.UtcNow).Plays;
                Console.WriteLine($"local   {combined.Count(p => p.Ok)} usable, {unique} distinct");
                Console.WriteLine($"lazer   {data.Scores.Count} replays, {indexed.Count} indexed, {indexed.Sum(p => p.Hits)} hits   {data.Error}");
                check("lazer cache", indexed.All(p => p.Ok && p.Accuracy is >= 0 and <= 1 &&
                    Math.Abs(Play.Parse(p.ToLine())!.Accuracy - p.Accuracy) < 1e-8), "lazer score round trip");
            }
        }
        finally
        {
            ProfileJournal.Unload();
            StatsStore.Dir = oldDir;
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static double Gauss(Random g) => Math.Sqrt(-2 * Math.Log(1 - g.NextDouble())) * Math.Cos(2 * Math.PI * g.NextDouble());

    private static void Placement(Action<string, bool, string> check)
    {
        var area = new Area { W = 74, H = 40, Rot = 180, X = 76, Y = 47.5 };
        var basis = new Profile { Tablet = area, Display = new Area { W=1920,H=1080,X=960,Y=540 }, Limit=true };
        basis.Aux[0] = "mouse right";
        var unset = basis.Clone();
        unset.Aux[0] = "none";
        var text = unset.ToText("test");
        check("aux slot cleared", text.Contains("bind.aux1 ") && Profile.Parse(text,basis).Aux[0]=="none" &&
            Profile.Parse("bind.tip none",basis,preset:true).Aux[0]=="none","explicit and old presets");
        bool rejected=false;
        try { Profile.Parse("tablet.area 50 wrong 70 40 180",basis,preset:true); }
        catch(InvalidDataException){rejected=true;}
        check("preset columns validated", rejected && basis.Tablet.W==74, "bad token shifted the columns");
        check("ui exact boundary", Tuning.Map(basis,39,27.5)!=null && Tuning.Map(basis,38.99,27.5)==null,"limit");
        foreach (var (w,h) in new[]{(256,160),(346,195),(180,100)})
        {
            var big = new Area { X=173,Y=97,W=200,H=110 };
            var grid = new byte[w*h];
            for(int i=0;i<grid.Length;i++)
            {
                double x=(i%w+.5)*345.46/w-189, y=(i/w+.5)*194.86/h-95;
                if(Math.Pow((x*.9848+y*.17365)/42,2)+Math.Pow((y*.9848-x*.17365)/16,2)<1)grid[i]=63;
            }
            var patch=AreaPlacement.Active(big,new HeatInfo(w,h,0,grid,[],[],[],100),345.46,194.86);
            var proposal=AreaPlacement.Fit(big,345.46,194.86,patch.X,patch.Y,1,patch.Mask);
            var inconsistent = AreaPlacement.Fit(big,345.46,194.86,patch.X,patch.Y,1,patch.Mask,
                [patch.Mask,new bool[patch.Mask.Length]]);
            check("unstable calibration preserves rotation", inconsistent.Preview is { Rot:0 } &&
                inconsistent.Message.Contains("tilt varied"), inconsistent.Message);
            check($"physical heat {w}x{h}",proposal.Preview is {} b && Math.Abs(b.X-189)<2 &&
                Math.Abs(b.Y-95)<2 && Math.Abs(b.Rot-10)<2,proposal.Message);
        }
        var levels = new byte[152*95];
        void Fill(int x0, int y0, int w, int h, byte level)
        {
            for (int y = y0; y < y0+h; y++) Array.Fill(levels, level, y*152+x0, w);
        }
        Fill(72,38,24,20,32);
        var heat = new HeatInfo(152,95,0,levels,[],[],[],10000);
        var clean = AreaPlacement.Active(area,heat);
        Fill(0,32,35,30,63);   // larger than the playing patch, outside the left edge
        Fill(48,45,5,5,63);    // parked pen inside
        Fill(53,47,19,1,2);    // a thin approach
        Fill(75,42,2,2,63);    // long pause in the playing patch
        var active = AreaPlacement.Active(area,heat);
        var filtered = AreaPlacement.Fit(area,152,95,active.X,active.Y,1);
        check("fit mask matches counted patch", active.Mask[48*152+83] && !active.Mask[45*152+48] &&
            !active.Mask[47*152+58] && !active.Mask[45*152+20], "exclude pen rest, transit, out-of-area");
        check("active heat only", filtered.Preview is { X:84,Y:48 } && active.X[20]==0 && active.X[49]==0 &&
            Math.Abs(active.X[75]-clean.X[75]) < 1 && levels[45*152+48]==63, filtered.Message);
        var rotated = new Area { W=60,H=20,Rot=45,X=76,Y=47 };
        check("active heat rotated", AreaPlacement.Inside(rotated,93,64) && !AreaPlacement.Inside(rotated,93,30),
            "test in tablet coordinates, rotated around area center");
        long[] xs = new long[152], ys = new long[95];
        for (int i = 80; i < 120; i++) xs[i] = 100;
        for (int i = 40; i < 60; i++) ys[i] = 200;
        xs[1] = xs[150] = ys[94] = 10;
        var result = AreaPlacement.Fit(area,152,95,xs,ys,1);
        check("heat center 1 kHz", result.Preview is { X:100, Y:50, W:74, H:40, Rot:180 } && area.X == 76, result.Message);
        check("heat short", AreaPlacement.Fit(area,152,95,xs,ys,.25).Preview == null, "short capture");
        (Area? Preview, string Message) Oval(double start, double tilt, double minor, bool full = false)
        {
            var a = new Area { W=full ? 152 : 74, H=full ? 95 : 40, X=76, Y=47.5, Rot=start };
            var mask = new bool[152*95];
            long[] xbins = new long[152], ybins = new long[95];
            var (sn,cs) = Math.SinCos(tilt*Math.PI/180);
            for (int y=0; y<95; y++)
                for (int x=0; x<152; x++)
                {
                    double dx=x+.5-76, dy=y+.5-47.5;
                    if (Math.Pow((dx*cs+dy*sn)/19,2)+Math.Pow((dy*cs-dx*sn)/minor,2)>1) continue;
                    mask[y*152+x]=true;
                    xbins[x]+=20;
                    ybins[y]+=20;
                }
            return AreaPlacement.Fit(a,152,95,xbins,ybins,1,mask);
        }
        foreach (var (start,tilt,expected) in new[] { (180,12,192), (180,-9,171), (2,-7,353), (350,5,5) })
        {
            var fit = Oval(start,tilt,8);
            check($"rotation {start} to {expected}", fit.Preview is { W:74,H:40,X:76,Y:47.5 } target &&
                Math.Abs(target.Rot-expected)<2,fit.Message);
        }
        var fullFit = Oval(180,10,8,true);
        check("full tablet tilt warning", fullFit.Preview is { W:152,H:95,Rot:>188 and <192 } &&
            fullFit.Message.Contains("corners outside"),fullFit.Message);
        check("ambiguous tilt", Oval(180,10,19).Preview == null && Oval(180,60,8).Preview == null,
            "round or implausible patch");
        area.W = 130;
        check("heat edge", AreaPlacement.Fit(area,152,95,xs,ys,1).Preview?.X == 87, "right margin");
        area.W = 152; area.H = 95;
        check("heat full area", AreaPlacement.Fit(area,152,95,xs,ys,1).Preview == null, "no room");
        area.Rot = 45;
        check("heat rotation", AreaPlacement.Fit(area,152,95,xs,ys,1).Preview == null, "rotated corners");
        area.W = 74; area.H = 40;
        Array.Clear(xs); xs[91] = 4000;
        check("stationary hover", AreaPlacement.Fit(area,152,95,xs,ys,1).Preview == null, "no x motion");
    }

    private static void Tsv(Action<string, bool, string> check)
    {
        var p = new Play
        {
            Version = 1, File = "a b.osr", Size = 10, Stamp = 20, Checked = 30, Played = new DateTime(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc),
            Status = "ok", Md5 = new string('a', 32), Player = "x", Title = "A - T [V]\tx", Mods = 64 | 8, N300 = 500, N100 = 12, N50 = 1,
            NMiss = 2, Score = 1234567, Combo = 600, Stars = 5.4321, Length = 120.5, Bpm = 270, CS = 4, AR = 9.5, OD = 8, Notes = 515,
            Hits = 510, Ur = 98.7, Early = -3.2, Aim = 0.41, Snaps = new SnapSums(3, 2.9, 1, 2, 3, 4, 5, 6, 7),
        };
        var back = Play.Parse(p.ToLine());
        check("plays.tsv round trip", back != null && back.ToLine() == p.ToLine() && back.Played == p.Played &&
              back.Played.Kind == DateTimeKind.Utc && back.Title == "A - T [V] x", back?.ToLine() ?? "not read back");
        p.K1 = 100; p.K2 = 200; p.K1Ms = -22.2; p.K2Ms = 33; p.Pairs = 120; p.Switches = 60;
        p.Extra = "later1\tlater2";
        var keys = Play.Parse(p.ToLine());
        check("keyboard + future fields", keys != null && keys.ToLine() == p.ToLine() && keys.KeySummary.Contains("50%") &&
            keys.Extra == p.Extra && keys.K1 == 100 && keys.K2 == 200, "keyboard round trip");
        var timed = Beatmap.Parse("[Events]\n2,2000,3000\n[HitObjects]\n2,300,1000,1\n102,200,5000,1");
        check("active map time", timed.ElapsedTo(2,Osu.ModDoubleTime) == 2 && double.IsNaN(timed.ElapsedTo(0,0)), "breaks and speed");
        var map = new Beatmap { AR = 9, CS = 4, OD = 7 };
        for (int i = 0; i < 80; i++) map.Objects.Add(new HitObject(i*5,100,i*200,1));
        var goal = new AimNote(1000,200,100,0);
        MapReview.Miss Inspect(double x, double? time) => MapReview.Diagnose(2,goal,new AimNote(750,50,100,0),
            [new(700,x,100),new(1300,x,100)],time,30,100,1.5);
        check("miss diagnosis", Inspect(240,1020).Reason=="overshoot" && Inspect(160,980).Reason=="undershoot" &&
            Inspect(200,800).Reason=="early tap" && Inspect(200,1200).Reason=="late tap" &&
            Inspect(200,null).Reason=="no separate tap" && Inspect(200,1020).Reason=="unclear" &&
            MapReview.Diagnose(2,goal,null,[new(1000,200,100)],1000,30,100,1,1).Evidence.Contains("#1 still open"),
            "timing, jump projection, unassigned press");
        List<TrackPoint> frames = [new(1,0,0),new(7,1,2),new(7,3,4),new(14,5,6)];
        check("replay seek", MapReview.FrameAt(frames,0)==-1 && MapReview.FrameAt(frames,7)==2 &&
            MapReview.FrameAt(frames,13)==2 && MapReview.FrameAt(frames,15)==3, "duplicate frames and boundaries");
        var origin = Inspect(160,980) with { Number = 10 };
        var chain = MapReview.LockChains([origin, origin with { Number=11, BlockedBy=10 },
            origin with { Number=12, BlockedBy=11 }, origin with { Number=13, BlockedBy=11 },
            origin with { Number=14 }, origin with { Number=15, BlockedBy=14 },
            origin with { Number=18, BlockedBy=17 }]);
        check("note lock families", chain.Count == 2 && chain[0].SequenceEqual([0,1,2,3]) &&
            chain[1].SequenceEqual([4,5]) && Inspect(160,980).BlockedBy == null,
            "indirect, shared, separate and missing blockers");
        var section = MapReview.Practice(map, 30, 40, Osu.ModDoubleTime | Osu.ModHardRock, .8);
        check("section practice", section.Notes.Count == 29 && section.Notes[0].Y == 284 && map.Objects[0].Y == 100 &&
            Math.Abs(section.Rate - 1.2) < 1e-8 && section.AR == 10, "lead-in, HR, DT and speed");
        var empty = Play.Parse(new Play { File = "n.osr", Status = "nomap" }.ToLine());
        check("plays.tsv nan", empty != null && double.IsNaN(empty.Stars) && empty.Status == "nomap", empty?.ToLine() ?? "not read back");
        check("plays.tsv junk", Play.Parse("garbage") == null && Play.Parse(Play.Header) == null, "junk read as a play");
    }

    private static void Sums(Action<string, bool, string> check)
    {
        // the snap test's hand (x 1.12, y 1.06, 4 degrees, 4 % scatter), split over three plays
        var g = new Random(12);
        var trials = new List<SnapTrial>();
        double th = 4 * Math.PI / 180, c = Math.Cos(th), s = Math.Sin(th);
        for (int rep = 0; rep < 6; rep++)
            for (int a = 0; a < 8; a++)
                foreach (var d in new[] { 130.0, 200, 270 })
                {
                    double ang = a * 45 * Math.PI / 180, tx = Math.Cos(ang) * d * 2.25, ty = Math.Sin(ang) * d * 2.25;
                    double hx = tx * 1.12, hy = ty * 1.06, len = Math.Sqrt(hx * hx + hy * hy);
                    trials.Add(new SnapTrial(a * 45, d, tx, ty, c * hx - s * hy + Gauss(g) * len * 0.04, s * hx + c * hy + Gauss(g) * len * 0.04));
                }
        var parts = new[] { trials.Take(50), trials.Skip(50).Take(50), trials.Skip(100) }.Select(SnapSums.Of).ToList();
        var pooled = (parts[0] + parts[1] + parts[2]).Fit();
        var whole = SnapSums.Of(trials).Fit();
        check("snap sums add up", pooled is { } q && whole is { } w && Math.Abs(q.Gain - w.Gain) < 1e-9 && Math.Abs(q.RotDeg - w.RotDeg) < 1e-9,
              $"{pooled} vs {whole}");
        check("snap sums fit", pooled is { } f && Math.Abs(f.GainX - 1.12) < 0.03 && Math.Abs(f.GainY - 1.06) < 0.03 && Math.Abs(f.RotDeg - 4) < 1,
              $"{pooled}");
        var lab = Snap.Analyze(trials);
        check("snap sums vs the lab", pooled is { } h && Math.Abs(h.Gain - lab.Gain) < 0.02, $"sums {pooled?.Gain:0.000}, lab {lab.Gain:0.000}");
        check("snap sums empty", default(SnapSums).Fit() == null && SnapSums.Of(trials.Where(t => t.AngleDeg == 0)).Fit() == null, "fitted without two directions");
    }

    private static void Hits(Action<string, bool, string> check)
    {
        AimNote[] close = [new(1000,100,100,0), new(1080,250,100,0)];
        TrackPoint[] tap = [new(1080,250,100)];
        check("lazer timing", PlayIndex.HitErrors(close, tap, [1080], 30, 100, modernLazer:true).Count == 1 &&
            PlayIndex.HitErrors(close, tap, [1080], 30, 100).Count == 0, "on-target after a miss");
        // 400 notes left and right, the cursor on each from 125 ms before it; presses N(+4, 10) ms, every 50th missed
        var notes = Enumerable.Range(0, 400).Select(i => new AimNote(1000 + i * 250.0, i % 2 == 0 ? 100 : 400, 100, 0)).ToList();
        var track = notes.Select((n, i) => i == 200 ? new TrackPoint(n.T - 125, 250, 300) : new TrackPoint(n.T - 125, n.X, n.Y)).ToList();
        var g = new Random(3);
        var presses = new List<double>();
        for (int i = 0; i < notes.Count; i++)
            if (i % 50 != 7) presses.Add(notes[i].T + 4 + 10 * Gauss(g));
        presses.Add(notes[100].T + 100);  // a stray tap, the cursor still on the last circle: nothing
        presses.Add(notes[300].T - 125);  // a tap too early with the cursor on the circle: osu!'s early miss
        presses.Sort();
        // note 200: the cursor is off the circle, its tap only shakes it
        var errors = PlayIndex.HitErrors(notes, track, presses, Osu.Radius(4), Osu.Window50(8));
        double mean = errors.Average(), ur = 10 * PlayIndex.Sd(errors);
        check("hit errors", errors.Count == 390 && Math.Abs(mean - 4) < 1.5 && Math.Abs(ur - 100) < 10,
              $"{errors.Count} errors (want 390), mean {mean:0.0} ms, ur {ur:0}");
    }

    private static void Journal(Action<string, bool, string> check)
    {
        var a = new Profile();
        a.Tablet = new Area { W = 65, H = 36.56, X = 76, Y = 47, Rot = 180 };
        var a2 = a.Clone();
        a2.Pen[0] = "key X";  // a binding: not a different setup
        var b = a.Clone();
        b.SmoothOn = true;
        string ta = a.ToText("tab"), tb = b.ToText("tab");
        check("journal hash", ProfileJournal.Hash(ta, "tab") == ProfileJournal.Hash(a2.ToText("tab"), "tab") &&
                              ProfileJournal.Hash(ta, "tab") != ProfileJournal.Hash(tb, "tab") &&
                              ProfileJournal.Hash(ta, "tab") != ProfileJournal.Hash(ta, "other tablet"), "bindings split or filters do not");

        var t0 = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);
        ProfileJournal.Note(ta, "tab", t0);
        ProfileJournal.Note(ta, "tab", t0.AddMinutes(1));
        ProfileJournal.Note(ta, "tab", t0.AddMinutes(2));
        ProfileJournal.Note(tb, "tab", t0.AddMinutes(3));    // smoothing turned on
        ProfileJournal.Pause(t0.AddMinutes(5));               // core gone
        ProfileJournal.Note(ta, "tab", t0.AddMinutes(30));   // back, smoothing off again
        ProfileJournal.Note(ta, "tab", t0.AddMinutes(40));   // after a gap (sleep): a new span
        ProfileJournal.Flush();
        ProfileJournal.Unload();  // read back from the file
        var spans = ProfileJournal.Snapshot();
        string ha = ProfileJournal.Hash(ta, "tab"), hb = ProfileJournal.Hash(tb, "tab");
        var want = new[] { (t0, t0.AddMinutes(3), ha), (t0.AddMinutes(3), t0.AddMinutes(5), hb), (t0.AddMinutes(30), t0.AddMinutes(30), ha), (t0.AddMinutes(40), t0.AddMinutes(40), ha) };
        check("journal spans", spans.Count == 4 && spans.Zip(want).All(x => x.First.From == x.Second.Item1 && x.First.To == x.Second.Item2 && x.First.Hash == x.Second.Item3),
              string.Join(" | ", spans.Select(x => $"{x.From:HH:mm}-{x.To:HH:mm} {x.Hash}")));
        check("journal profiles", ProfileJournal.ProfileText(ha) is { } pa && Profile.Parse(pa).Tablet.W == 65 && ProfileJournal.ProfileText(hb) is { } pb && Profile.Parse(pb).SmoothOn,
              "profile files");
        string? Name(string h) => h == ha ? "A" : h == hb ? "B" : null;
        check("journal lookup",
              StatsMath.SetupLabel(t0.AddMinutes(1.5), spans, Name) == "A" && StatsMath.SetupLabel(t0.AddMinutes(4), spans, Name) == "B" &&
              StatsMath.SetupLabel(t0.AddMinutes(7), spans, Name) == "B" &&  // a play ending just after the span: within 3 minutes
              StatsMath.SetupLabel(t0.AddMinutes(15), spans, Name) == StatsMath.NoNib &&
              StatsMath.SetupLabel(t0.AddHours(-1), spans, Name) == StatsMath.BeforeJournal,
              "setup of a moment");
        ProfileJournal.ReadOnly = true;
        ProfileJournal.Note(tb, "tab", t0.AddMinutes(41));
        ProfileJournal.Flush();
        ProfileJournal.ReadOnly = false;
        ProfileJournal.Unload();
        check("journal read only", ProfileJournal.Snapshot().Count == 4, "the self test wrote the journal");
    }

    private static void Numbers(Action<string, bool, string> check)
    {
        // six evenings of 20 plays, 4 minutes apart; day 3 plays 2 % better than usual, day 5 is mostly dt
        var g = new Random(5);
        var plays = new List<Play>();
        var start = new DateTime(2026, 11, 2, 18, 0, 0, DateTimeKind.Local).ToUniversalTime();
        for (int d = 0; d < 6; d++)
            for (int k = 0; k < 20; k++)
            {
                double stars = 4 + 0.5 * (k % 4);
                bool dt = d == 5 && k % 10 < 7;
                double acc = Math.Clamp(0.99 - 0.02 * (stars - 4) + (d == 3 ? 0.02 : 0) - (dt ? 0.01 : 0) + 0.004 * Gauss(g), 0.5, 1);
                int n = 600, n100 = (int)Math.Round(n * (1 - acc) * 3 / 2);
                plays.Add(new Play
                {
                    Status = "ok", File = $"{d}-{k}.osr", Md5 = $"map{d}-{k}", Played = start.AddDays(d).AddMinutes(4 * k + 2.5), Length = 150,
                    Mods = dt ? Osu.ModDoubleTime : 0, Stars = stars + (dt ? 1.4 : 0), Bpm = 180, N300 = n - n100, N100 = n100,
                });
            }
        var spans = new List<ProfileJournal.Span>
        {
            new(start.AddDays(2).AddHours(-1), start.AddDays(3).AddHours(3), "aaaa"),
            new(start.AddDays(4).AddHours(-1), start.AddDays(5).AddHours(3), "bbbb"),
        };
        var r = StatsMath.Build(plays, spans, h => h == "aaaa" ? "setup A" : h == "bbbb" ? "setup B" : null, "setup B", start.AddDays(6));
        var day3 = r.Days.FirstOrDefault(x => x.Day == StatsMath.GameDay(start.AddDays(3)));
        check("stats days", r.Plays == 120 && r.Days.Count == 6 && r.Days.All(x => x.Plays == 20 && x.Sessions == 1), $"{r.Plays} plays, {r.Days.Count} days");
        check("stats best day", day3 is { Best: true } && day3.Form > 0.012 && day3.Form < 0.022, $"day 3: form {day3?.Form:0.0000} best {day3?.Best}");
        check("stats worst day", r.Days.Count(x => x.Worst) == 1 && !r.Days.Single(x => x.Worst).Best, "one worst day, not the best one");
        var day5 = r.Days.FirstOrDefault(x => x.Day == StatsMath.GameDay(start.AddDays(5)));
        check("stats unusual", day5?.Unusual is { } why && why.StartsWith("dt 70%", StringComparison.Ordinal) && r.Days.Count(x => x.Unusual != null) == 1,
              string.Join(" | ", r.Days.Where(x => x.Unusual != null).Select(x => $"{x.Day:dd.MM}: {x.Unusual}")));
        check("stats sessions", r.Fatigue.Select(x => x.Name).SequenceEqual(new[] { "0-20 min", "20-40 min", "40-60 min", "60-90 min" }) && r.Fatigue.Sum(x => x.Plays) == 120,
              string.Join(", ", r.Fatigue.Select(x => $"{x.Name} {x.Plays}")));
        check("stats setups", r.Setups.Count == 3 && r.Setups[0] is { Name: "setup B", Current: true, Plays: 40 } &&
                              r.Setups.Any(x => x is { Name: "setup A", Plays: 40 }) && r.Setups.Any(x => x.Name == StatsMath.BeforeJournal && x.Plays == 40),
              string.Join(", ", r.Setups.Select(x => $"{x.Name} {x.Plays}{(x.Current ? " now" : "")}")));
        check("stats setup form", r.Setups.First(x => x.Name == "setup A").Form > 0.005, $"setup A (day 3 inside) form {r.Setups.First(x => x.Name == "setup A").Form:0.0000}");
        check("stats weeks", r.Weeks.Sum(x => x.Plays) == 120 && r.Weeks.All(x => x.Hand == null), $"{r.Weeks.Count} weeks");
    }

    private static void Progress(Action<string, bool, string> check)
    {
        check("grades", Osu.Grade(100, 0, 0, 0) == "SS" && Osu.Grade(95, 5, 0, 0) == "S" && Osu.Grade(95, 4, 1, 0) == "A" &&
                        Osu.Grade(95, 4, 0, 1) == "A" && Osu.Grade(85, 15, 0, 0) == "A" && Osu.Grade(85, 14, 0, 1) == "B" &&
                        Osu.Grade(75, 25, 0, 0) == "B" && Osu.Grade(65, 34, 0, 1) == "C" && Osu.Grade(50, 50, 0, 0) == "D" &&
                        Osu.Grade(0, 0, 0, 0) == "D",
              string.Join(" ", new[] { (100, 0, 0, 0), (95, 5, 0, 0), (95, 4, 1, 0), (95, 4, 0, 1), (85, 15, 0, 0), (85, 14, 0, 1), (75, 25, 0, 0), (65, 34, 0, 1), (50, 50, 0, 0) }
                  .Select(g => Osu.Grade(g.Item1, g.Item2, g.Item3, g.Item4))));

        var d0 = new DateTime(2026, 11, 1);
        DateTime[] played = [d0, d0.AddDays(1), d0.AddDays(2), d0.AddDays(5), d0.AddDays(6), d0.AddDays(9)];  // runs of 3, 2 and 1
        check("streaks", StatsMath.Streaks(played, d0.AddDays(9)) == (1, 3) && StatsMath.Streaks(played, d0.AddDays(10)) == (1, 3) &&
                         StatsMath.Streaks(played, d0.AddDays(11)) == (0, 3) && StatsMath.Streaks(played, d0.AddDays(7)) == (2, 3) &&
                         StatsMath.Streaks([], d0) == (0, 0),
              $"{StatsMath.Streaks(played, d0.AddDays(9))} {StatsMath.Streaks(played, d0.AddDays(10))} {StatsMath.Streaks(played, d0.AddDays(11))} {StatsMath.Streaks(played, d0.AddDays(7))}");

        // two weeks of 3 passes an evening, days 4 and 10 off: 95 % the first week, 97 % the second; the first pass of a day a full combo
        var start = new DateTime(2026, 11, 2, 18, 0, 0, DateTimeKind.Local).ToUniversalTime();
        var plays = new List<Play>();
        for (int d = 0; d < 14; d++)
        {
            if (d == 4 || d == 10) continue;
            for (int k = 0; k < 3; k++)
            {
                int n100 = d < 7 ? 45 : 27;  // of 600: 95 % and 97 %
                plays.Add(new Play
                {
                    Status = "ok", File = $"p{d}-{k}.osr", Md5 = $"m{d}-{k}", Played = start.AddDays(d).AddMinutes(5 * k + 2), Length = 120,
                    Stars = 5 + 0.1 * k, Bpm = 180, N300 = 600 - n100, N100 = n100, Perfect = k == 0, Combo = 700 + d,
                });
            }
        }
        var r = StatsMath.Build(plays, [], _ => null, null, start.AddDays(13).AddHours(1));
        DateTime Day(int d) => StatsMath.GameDay(start.AddDays(d));
        check("stats rows", r.Rows.Count == 36 && r.Rows.All(x => x.Grade == "S") && r.Today == Day(13) &&
                            r.Days[0].Day == Day(13) && Math.Abs(r.Days[0].Acc - 0.97) < 1e-9 && Math.Abs(r.Days[0].TopStars - 5.2) < 1e-9 && r.Days[0].Fc == 1,
              $"{r.Rows.Count} rows, grades {string.Join("", r.Rows.Select(x => x.Grade).Distinct())}, newest day {r.Days[0].Day:dd.MM} acc {r.Days[0].Acc:0.0000} top {r.Days[0].TopStars} fc {r.Days[0].Fc}");
        check("stats streak", (r.Streak, r.BestStreak) == (3, 5), $"streak {r.Streak}, record {r.BestStreak}");
        check("stats 7 days", r.Last7 is { Plays: 18, Days: 6, Fc: 6 } && Math.Abs(r.Last7.Acc - 0.97) < 1e-9 && Math.Abs(r.Last7.Minutes - 36) < 1e-9 &&
                              r.Prev7 is { Plays: 18, Days: 6 } && Math.Abs(r.Prev7.Acc - 0.95) < 1e-9 && Math.Abs(r.Last7.Stars - 5.1) < 1e-9 &&
                              double.IsNaN(Period.Of([]).Acc) && Period.Of([]).Plays == 0,
              $"last {r.Last7}, before {r.Prev7}");

        var acc = StatsMath.Series(r.Rows, Metric.Acc, Day(0), Day(13));
        var count = StatsMath.Series(r.Rows, Metric.Plays, Day(0), Day(13));
        check("stats series", acc.Count == 14 && acc[4].Plays == 0 && double.IsNaN(acc[4].Value) && Math.Abs(acc[13].Value - 0.97) < 1e-9 &&
                              Math.Abs(acc[8].Rolling - (12 * 0.95 + 6 * 0.97) / 18) < 1e-9 && count[4].Value == 0 && count[13].Value == 3 &&
                              Math.Abs(count[13].Rolling - 18.0 / 7) < 1e-9,
              $"day 4 {acc[4]}, day 8 {acc[8]}, day 13 {acc[13]} / {count[13]}");

        var tops = r.Tops.ToDictionary(t => t.Name);
        check("stats top plays", tops.Count == 5 && !tops.ContainsKey("lowest ur") /* no play has 100 hits */ &&
                                 tops["hardest pass"].Value == "5.20*" && tops["hardest pass"].Row.Day == Day(0) &&
                                 tops["hardest fc"].Value == "5.00*" && tops["longest combo"].Value == "713x" &&
                                 tops["best accuracy"].Row.Day == Day(7) && tops["best accuracy"].Value == "97.00%",
              string.Join(" | ", r.Tops.Select(t => $"{t.Name} {t.Value} {t.Row.Day:dd.MM}")));
    }

    /// <summary>History survives: lines nib cannot read stay, writes never shrink a file, copies are kept, a failed read is no empty file.</summary>
    private static void Durable(Action<string, bool, string> check)
    {
        var inv = CultureInfo.InvariantCulture;
        var outer = StatsStore.Dir;
        StatsStore.Dir = Path.Combine(outer, "durable");  // its own folder: the replays of this pc come next
        Directory.CreateDirectory(StatsStore.Dir);
        ProfileJournal.Unload();
        try
        {
            var stale = Path.Combine(StatsStore.BackupDir, DateTime.Now.AddDays(-20).ToString("yyyy-MM-dd", inv));
            Directory.CreateDirectory(stale);
            File.WriteAllText(Path.Combine(stale, "plays.tsv"), "old");

            // plays.tsv as a newer nib left it: two columns more on a line, a line nib cannot read, a second line for a replay
            var good = new Play { Version = 2, File = "a.osr", Status = "ok", Md5 = "m", Played = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc), N300 = 10 };
            var other = new Play { Version = 2, File = "b.osr", Status = "nomap", Played = new DateTime(2026, 12, 2, 18, 0, 0, DateTimeKind.Utc) };
            var again = new Play { Version = 2, File = "a.osr", Status = "ok", Size = 99, Played = new DateTime(2026, 12, 3, 18, 0, 0, DateTimeKind.Utc) };
            string newer = other.ToLine() + "\tlater1\tlater2", broken = "not\ta play";
            string original = "# header\n" + good.ToLine() + "\n" + newer + "\n" + broken + "\n" + again.ToLine() + "\n";
            File.WriteAllText(StatsStore.PlaysFile, original);
            var (plays, unread) = PlayIndex.Read();
            PlayIndex.Save(plays, unread);
            var lines = File.ReadAllLines(StatsStore.PlaysFile).Where(l => !l.StartsWith('#')).ToList();
            check("plays.tsv keeps what it cannot read", plays.Count == 2 && plays.Single(p => p.File == "b.osr").Extra == "later1\tlater2" &&
                                                         lines.Count == 4 && lines.Contains(newer) && lines.Contains(broken) && lines.Contains(again.ToLine()),
                  string.Join(" | ", lines));
            var copy = Path.Combine(StatsStore.BackupDir, DateTime.Now.ToString("yyyy-MM-dd", inv), "plays.tsv");
            check("stats backup", File.Exists(copy) && File.ReadAllText(copy) == original && !Directory.Exists(stale),
                  $"copy {File.Exists(copy)}, the 20 days old one {(Directory.Exists(stale) ? "still there" : "gone")}");

            bool refused = false;
            try { PlayIndex.Save([good]); }
            catch (IOException) { refused = true; }
            check("plays.tsv never shrinks", refused && StatsStore.DataLines(File.ReadAllLines(StatsStore.PlaysFile)) == 4, "a save of 1 line went through");

            bool threw = false;
            using (new FileStream(StatsStore.PlaysFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { PlayIndex.Read(); }
                catch (IOException) { threw = true; }
            }
            File.Move(StatsStore.PlaysFile, StatsStore.PlaysFile + ".moved");
            bool missingIsEmpty = PlayIndex.Read().Plays.Count == 0;
            File.Move(StatsStore.PlaysFile + ".moved", StatsStore.PlaysFile);
            check("a locked plays.tsv is no empty one", threw && missingIsEmpty, $"locked read threw {threw}, missing file read as empty {missingIsEmpty}");

            // a log only grows: a cut last line is closed before the next one
            var log = Path.Combine(StatsStore.Dir, "log.tsv");
            File.WriteAllText(log, "# h\nline1\npartial");
            StatsStore.AppendLine(log, "# h\n", "line2");
            StatsStore.AppendLine(Path.Combine(StatsStore.Dir, "new.tsv"), "# h\n", "first");
            check("stats log", File.ReadAllText(log) == "# h\nline1\npartial\nline2\n" && File.ReadAllText(Path.Combine(StatsStore.Dir, "new.tsv")) == "# h\nfirst\n",
                  File.ReadAllText(log).Replace('\n', '|'));

            // the journal keeps a line it cannot read
            File.WriteAllText(StatsStore.JournalFile, "# journal\n2026-12-01T18:00:00Z 2026-12-01T18:05:00Z aaaa\nsomething a newer nib wrote\n");
            var a = new Profile();
            ProfileJournal.Note(a.ToText("tab"), "tab", new DateTime(2026, 12, 2, 18, 0, 0, DateTimeKind.Utc));
            ProfileJournal.Flush();
            var j = File.ReadAllLines(StatsStore.JournalFile);
            check("journal keeps what it cannot read", j.Contains("something a newer nib wrote") && StatsStore.DataLines(j) == 3 && ProfileJournal.Snapshot().Count == 2,
                  string.Join(" | ", j));

            // the self test on the player's own store writes nothing
            StatsStore.ReadOnly = true;
            try
            {
                PlayIndex.Save(plays, unread.Append("x").ToList());  // more lines: allowed, but not here
                StatsStore.WriteAtomic(Path.Combine(StatsStore.Dir, "ro.txt"), "y");
                StatsStore.AppendLine(Path.Combine(StatsStore.Dir, "ro.tsv"), "# h\n", "z");
            }
            finally
            {
                StatsStore.ReadOnly = false;
            }
            check("stats read only", StatsStore.DataLines(File.ReadAllLines(StatsStore.PlaysFile)) == 4 && !File.Exists(Path.Combine(StatsStore.Dir, "ro.txt")) &&
                                     !File.Exists(Path.Combine(StatsStore.Dir, "ro.tsv")), "something was written");
        }
        finally
        {
            ProfileJournal.Unload();
            StatsStore.ReadOnly = false;
            StatsStore.Dir = outer;
        }
    }

    /// <summary>The osu! folder a player points nib to: what counts as osu!'s, the choice kept, auto again.</summary>
    private static void OsuFolder(Action<string, bool, string> check)
    {
        var root = Path.Combine(StatsStore.Dir, "folders");
        var osu = Path.GetFullPath(Path.Combine(root, "Games", "osu!"));
        Directory.CreateDirectory(Path.Combine(osu, "Data", "r"));
        Directory.CreateDirectory(Path.Combine(osu, "Songs"));
        File.WriteAllText(Path.Combine(osu, "osu!.exe"), "");
        var copy = Path.GetFullPath(Path.Combine(root, "copy"));  // osu!.db and Data, no game
        Directory.CreateDirectory(Path.Combine(copy, "Data"));
        File.WriteAllText(Path.Combine(copy, "osu!.db"), "");
        var empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(empty);
        string? Of(params string[] parts) => OsuLocal.OsuFolderOf(Path.Combine([root, .. parts]));
        check("osu! folder of a pick", Of("Games", "osu!") == osu && Of("Games", "osu!", "Songs") == osu && Of("Games", "osu!", "Data", "r") == osu &&
                                       Of("Games") == osu && Of("copy") == copy && Of("empty") == null && Of("not there") == null,
              $"{Of("Games", "osu!", "Songs")} | {Of("Games")} | {Of("copy")} | {Of("empty")}");

        var settings = OsuLocal.SettingsFile;
        OsuLocal.SettingsFile = Path.Combine(root, "osu.conf");
        OsuLocal.Forget();
        try
        {
            var found = OsuLocal.Found;  // this pc's own osu!, or none
            bool ok = OsuLocal.Choose(Path.Combine(osu, "Songs"), out var chosen);
            bool used = OsuLocal.Dir == osu && OsuLocal.Chosen == osu && Replays.Folder == Path.Combine(osu, "Data", "r");
            bool refused = !OsuLocal.Choose(empty, out _) && OsuLocal.Chosen == osu && OsuLocal.Dir == osu;
            Directory.Delete(osu, true);  // the drive is gone: nib finds osu! itself, the choice stays for when it is back
            OsuLocal.Forget();
            bool fallback = OsuLocal.Dir == found && OsuLocal.Chosen == osu;
            bool auto = OsuLocal.Choose(null, out var none) && none == null && OsuLocal.Chosen == null && OsuLocal.Dir == found;
            check("osu! folder choice", ok && chosen == osu && used && refused && fallback && auto,
                  $"chose {ok} ({chosen}), used {used}, refused an empty folder {refused}, back to the found one when gone {fallback}, auto {auto}");
        }
        finally
        {
            OsuLocal.SettingsFile = settings;
            OsuLocal.Forget();
        }
    }

    private static void ThisPc(Action<string, bool, string> check)
    {
        if (Replays.Folder is not { } dir || !Directory.Exists(dir))
        {
            Console.WriteLine("stats   this pc's replays skipped: no osu!stable here");
            return;
        }
        var sw = Stopwatch.StartNew();
        var plays = PlayIndex.Update();
        long first = sw.ElapsedMilliseconds;
        var files = new DirectoryInfo(dir).GetFiles("*.osr");
        check("stats replays", plays.Count == files.Length, $"{plays.Count} lines for {files.Length} replays");
        var ok = plays.Where(p => p.Ok).ToList();
        var statuses = string.Join(", ", plays.GroupBy(p => p.Status).Select(x => $"{x.Key} {x.Count()}"));
        check("stats replays usable", files.Length < 5 || ok.Count >= files.Length * 0.6, statuses);
        var odd = ok.Where(p => !(p.Accuracy is > 0 and <= 1) || p.Notes == 0 || !(p.Length > 0) || (p.Hits >= 30 && !(p.Ur is > 20 and < 400))).ToList();
        check("stats replays sane", odd.Count <= ok.Count / 20,
              string.Join(" | ", odd.Take(4).Select(p => $"{p.Title} mods {p.Mods}: acc {p.Accuracy:0.000} length {p.Length:0} ur {p.Ur:0} hits {p.Hits}/{p.Notes}")));

        // replay times: utc, the end of the play (the file is written right after it)
        var byFile = files.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var offsets = ok.OrderByDescending(p => p.Played).Take(20)
            .Select(p => (byFile[p.File].LastWriteTimeUtc - p.Played).TotalMinutes).ToList();
        double off = StatsMath.Median(offsets);
        check("replay times are utc", offsets.Count == 0 || Math.Abs(off) < 10, $"file written {off:+0.0;-0.0} min after the replay's time (median)");

        // a second run reads plays.tsv back
        sw.Restart();
        var again = PlayIndex.Update();
        long second = sw.ElapsedMilliseconds;
        check("plays.tsv reused", again.Count == plays.Count && again.Zip(plays.OrderBy(p => p.Played)).All(x => x.First.ToLine() == x.Second.ToLine()),
              $"{again.Count} back, {second} ms");

        // the hand of the newest 30 against the lab's replay analysis of the newest 30
        var lab = Replays.Analyze(30, _ => { });
        var newest = ok.OrderByDescending(p => byFile[p.File].LastWriteTimeUtc).Take(30).ToList();
        var index = OsuLocal.MapIndex();
        var own = OsuLocal.Maps().Player;
        if (own.Length > 0 && ok.Count > 0)
        {
            var latest = Replay.Read(MapReview.Newest(files.Select(f=>f.FullName),own));
            check("own last replay", latest.Player.Equals(own,StringComparison.OrdinalIgnoreCase) &&
                latest.Played >= ok.Max(x=>x.Played), "player and score timestamp");
        }
        int inspected = 0;
        foreach (var p in newest)
        {
            if (!index.TryGetValue(p.Md5,out var file) || !File.Exists(file)) continue;
            var bm = Beatmap.Parse(File.ReadAllText(file));
            var rp = Replay.Read(byFile[p.File].FullName);
            var review = MapReview.Analyze(rp,bm,bm.Objects.Count);
            var held = new List<byte>();
            var (track, inputTaps) = rp.Frames(null,held);
            check("replay input frames", held.Count==track.Count && held.All(k=>(k&5)!=5 && (k&10)!=10) &&
                inputTaps.SequenceEqual(review.Presses), "frame count, keyboard/mouse bits or tap timestamps");
            check("replay inspection", review.Misses.Count + p.Hits == p.Notes && p.K1 + p.K2 <= p.Hits &&
                review.Misses.All(m=>m.Number>0 && m.Number<=bm.Objects.Count), "notes, keys and misses");
            var taps = review.Misses.Where(m=>m.Tap.HasValue).Select(m=>m.Tap).ToList();
            check("miss evidence", taps.Distinct().Count()==taps.Count && review.Misses.All(m=>m.Evidence.Length>0),
                "unassigned taps must not explain two misses");
            inspected++;
        }
        Console.WriteLine($"review  {inspected} plays inspected, keyboard data on {ok.Count(p=>p.K1+p.K2>0)} local plays");
        var hand = StatsMath.Hand(newest);
        if (lab != null && hand != null)
            check("stats hand vs the lab", Math.Abs(hand.Gain - lab.Result.Gain) < Math.Max(0.04, 3 * lab.Result.GainSe),
                  $"stats {hand.Gain:0.000} ±{hand.GainSe:0.000}, lab {lab.Result.Gain:0.000} ±{lab.Result.GainSe:0.000}");

        var report = StatsMath.Build(plays, [], _ => null, null, DateTime.UtcNow);
        check("stats report", report.Plays == ok.Count(p => double.IsFinite(p.Accuracy)) && report.Days.Count > 0, $"{report.Plays} plays, {report.Days.Count} days");
        var inv = CultureInfo.InvariantCulture;
        Console.WriteLine(string.Create(inv, $"stats   {files.Length} replays -> {ok.Count} plays ({statuses}) in {first} ms, again {second} ms; ") +
                          string.Create(inv, $"files written {off:+0.0;-0.0} min after the replay time; ur {StatsMath.Median(ok.Select(p => p.Ur)):0}, ") +
                          string.Create(inv, $"aim {StatsMath.Median(ok.Select(p => p.Aim)) * 100:0}% r; hand of the newest 30 {hand?.Gain:0.000} ±{hand?.GainSe:0.000}, lab {lab?.Result.Gain:0.000}"));
    }
}
