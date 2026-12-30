using Nib;

static class ReviewTests
{
    internal static bool UseLibrary => Environment.GetEnvironmentVariable("NIB_TEST_LOCAL_REPLAYS") == "1";

    // A generated LZMA stream, not a player's replay. First press at the CS5
    // edge, no tap on object 2, exact press on object 3. Keep the play length
    // constant while varying the header so it cannot choose the geometry.
    private static void HeaderIndependence()
    {
        // 0|0|0|0,1000|132.008|100|5,10|130|100|0,890|350|100|0,100|350|100|10,10|350|100|0,-12345|0|0|1,
        var data = Convert.FromBase64String("XQAAgAD//////////wAYHx8EWDEQ8Pf9i6o28Ufe2S5TyPvOfediTVFsfnfuEOP8DoI9QFsgHhgAqNtawgxTOaYc/sM6Jv/5WocA");
        var map = new Beatmap { AR=5, Objects = { new(100,100,1000,1), new(220,100,1500,1), new(350,100,2000,1) } };
        string file = Path.GetTempFileName();
        try
        {
            using (var writer = new BinaryWriter(File.Create(file)))
            {
                writer.Write(new byte[8]); // mode, version, three empty strings
                writer.Write((ushort)2);
                writer.Write(new byte[8]); // 100, 50, geki, katu
                writer.Write((ushort)1);
                writer.Write(new byte[20]); // score, combo, perfect, mods, life, timestamp
                writer.Write(data.Length);
                writer.Write(data);
            }
            var rp = Replay.Read(file);
            foreach (bool modern in new[] { false, true })
            foreach (int misses in new[] { 1, 2, 0 })
            {
                rp.ModernLazer = modern;
                rp.N300 = 3-misses;
                rp.NMiss = misses;
                var view = MapReview.Analyze(rp,map,3,stacked:true);
                VerifyFrames(view);
                if (!view.Misses.Select(m => m.Number).SequenceEqual([2]) ||
                    !view.TapKeys.SequenceEqual(["k1","k2"]) || rp.NMiss != misses)
                    throw new Exception($"header changed inferred locations: modern={modern} misses={misses} objects={string.Join(',',view.Misses.Select(m=>m.Number))}");
            }
            // A non-finite coordinate would otherwise pass the outside-circle
            // comparison. This synthetic press must never receive a judgement.
            var broken = Convert.FromBase64String("XQAAgAD//////////wAYjDAPhOMJP4cKJ3JItkkN0aU+W40Zxkr//zjgAAA=");
            using (var stream = new BinaryWriter(File.OpenWrite(file)))
            {
                stream.BaseStream.Position = 40;
                stream.Write(broken.Length);
                stream.Write(broken);
            }
            try
            {
                Replay.Read(file).Frames();
                throw new Exception("non-finite replay coordinates accepted");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("coordinate")) { }
        }
        finally { File.Delete(file); }
    }

    public static void Verify()
    {
        HeaderIndependence();
        if (MapReview.DescribeMisses(0,2) != "0 misses" ||
            MapReview.DescribeMisses(61,60) != "61 misses · 1 unlocated" ||
            MapReview.DescribeMisses(1,3) != "1 miss · 3 possible locations")
            throw new Exception("markers must never replace the recorded miss count");
        var slider = new PlayObject { T = 900, End = 950, X=50, Y=50, EndX=50, EndY=50,
            Events = [new SliderEvent(950,50,50,SliderEventKind.Tail,0)] };
        List<TrackPoint> frames = [new(1000,50,50),new(1050,50,50),new(1075,50,50)];
        if (!MapReview.CollectedPart(slider,1000,1.5,30,frames,[0,0,1]) ||
            MapReview.CollectedPart(slider,1000,1.5,30,frames,[1,1,0]))
            throw new Exception("slider tail and DT");
        List<TrackPoint> heldStart = [new(1000,50,50),new(1040,90,50),new(1050,90,50)];
        if (!MapReview.CollectedPart(slider,1000,1,30,heldStart,[1,1,1]) ||
            MapReview.CollectedPart(slider,1000,1,30,heldStart,[0,1,1]))
            throw new Exception("held input on the first slider frame");
        slider.Events = [new SliderEvent(949.2,50,50,SliderEventKind.Tail,0)];
        if (MapReview.CollectedPart(slider,1000,1,30,frames,[0,1,0]) ||
            !MapReview.CollectedPart(slider,1000,1,30,frames,[1,0,0]))
            throw new Exception("fractional tick on the replay clock");
        List<TrackPoint> between = [new(1000,150,50),new(1040,100,50),new(1050,50,50)];
        if (!MapReview.CollectedPart(slider,1000,1,30,between,[0,1,1]))
            throw new Exception("cursor moves across a tick between two recorded samples");
        if (MapReview.ReviewWindow(10) != 99.5 || MapReview.ReviewWindow(8.25) != 116.5)
            throw new Exception("hit window rounding");
        double replayRadius = Osu.Radius(5)*MapReview.ReplayScale;
        if (replayRadius <= 32.01 || replayRadius >= 32.02) throw new Exception("replay radius");
        AimNote[] pair = [new(100,0,0,0), new(300,100,100,0)];
        TrackPoint[] taps = [new(110,100,100), new(300,100,100)];
        if (PlayIndex.HitErrors(pair,taps,[110,300],30,99.5,modernLazer:true).Count != 0 ||
            PlayIndex.HitErrors(pair,taps,[110,300],30,99.5).Count != 1)
            throw new Exception("early tap after previous start");
        var stream = new List<AimNote> { new(100,0,0,0), new(175,100,0,0), new(250,200,0,0) };
        var objects = new PlayObject[] { new(), new(), new() };
        MapReview.Judgements JudgeStream(int combo, int limit = 3) =>
            MapReview.Judge(new Replay { Combo=combo },stream,[new(175,100,0),new(250,200,0)],
                [175,250],30,10,objects,limit);
        var recovered = JudgeStream(2);
        if (!recovered.Recovered || !recovered.HitBy.SequenceEqual([0,1,2]) ||
            JudgeStream(3).Recovered || !JudgeStream(3).ComboImpossible || recovered.ComboImpossible ||
            JudgeStream(2,2).Recovered || JudgeStream(0).Recovered)
            throw new Exception("impossible note lock and independent combo check");
        AimNote[] separated = [new(100,0,0,0),new(175,100,0,0)];
        if (PlayIndex.HitErrors(separated,[new(195,0,0),new(202,100,0)],[202],30,99.5,pressFrames:[1],
                boundary:PlayIndex.BoundaryOrder.PreviousFrame).Count!=0 ||
            PlayIndex.HitErrors(separated,[new(201,0,0),new(202,100,0)],[202],30,99.5,pressFrames:[1],
                boundary:PlayIndex.BoundaryOrder.PreviousFrame).Count!=1)
            throw new Exception("an intermediate replay frame ends the classic lock");
        if (PlayIndex.HitErrors(separated,[new(200,100,0)],[200],30,99.5,pressFrames:[0]).Count != 0 ||
            PlayIndex.HitErrors(separated,[new(200,100,0),new(200,100,0)],[200],30,99.5,pressFrames:[1]).Count != 1 ||
            PlayIndex.HitErrors(separated,[new(201,100,0)],[201],30,99.5,pressFrames:[0]).Count != 1 ||
            PlayIndex.HitErrors(separated,[new(200,0,0)],[200],30,99.5,pressFrames:[0]).Count != 0)
            throw new Exception("first non-scoring millisecond of a classic hit window");
        AimNote[] close = [new(100,0,0,0),new(175,10,0,0)];
        MapReview.Judgements Overlap(double x) => MapReview.Judge(new Replay(),close,
            [new(199,0,0),new(202,0,0),new(202,x,0)],[202],30,10,[new(),new()],2,[2]);
        if (!Overlap(8).HitBy.SequenceEqual([0,1]) || !Overlap(2).MissedTaps.ContainsKey(0))
            throw new Exception("same-ms cursor update must release the previous lock before an overlapping tap");
        var late = MapReview.Judge(new Replay(),close,[new(199,0,0),new(202,8,0)],[202],30,10,[new(),new()],2,[1]);
        if (!late.MissedTaps.ContainsKey(0) || late.Outside.Count != 0)
            throw new Exception("late press on the previous note is not an off-target press");
        int received = -1;
        PlayIndex.HitErrors(close,[new(140,0,0),new(175,10,0)],[175],30,99.5,(i,_)=>received=i,
            pressFrames:[1],sliderEnds:[160,double.PositiveInfinity]);
        if(received!=1) throw new Exception("finished slider consumed the next circle's tap");
        if (PlayIndex.HitErrors(close,[new(199,0,0),new(201,0,0)],[201],30,99.5,pressFrames:[1],
                sliderEnds:[160,double.PositiveInfinity]).Count!=1)
            throw new Exception("an expired slider head blocked a later circle");
        var shortSlider = new PlayObject { Kind=ObjectKind.Slider,T=100,End=175.2 };
        var afterTail = MapReview.Judge(new Replay(),close,[new(175,10,0)],[175],30,10,
            [shortSlider,new() { T=175 }],2,[0]);
        if (!afterTail.HitBy.SequenceEqual([0,1])) throw new Exception("end of a short slider on the beat");
        if (!MapReview.Judge(new Replay(),close,[new(175,0,0),new(180,10,0)],[180],30,10,
                [shortSlider,new() { T=175 }],2,[1]).HitBy.SequenceEqual([0,1]))
            throw new Exception("tap after the slider end was consumed by its head");
        if (PlayIndex.HitErrors(close,[new(190,0,0),new(200,0,0),new(200,8,0)],
                [200],30,99.5,pressFrames:[2]).Count != 1 ||
            PlayIndex.HitErrors(close,[new(190,0,0),new(200,0,0),new(200,2,0)],
                [200],30,99.5,pressFrames:[2]).Count != 0)
            throw new Exception("two samples on an overlapping boundary");
        if (PlayIndex.HitErrors(close,[new(199,0,0),new(201,0,0)],[201],30,99.5,pressFrames:[1]).Count != 0 ||
            PlayIndex.HitErrors(close,[new(199,0,0),new(201,0,0),new(201,0,0)],[201],30,99.5,pressFrames:[2]).Count != 0 ||
            PlayIndex.HitErrors(close,[new(200,0,0),new(201,0,0)],[201],30,99.5,pressFrames:[1]).Count != 1 ||
            PlayIndex.HitErrors(close,[new(199,0,0),new(201,0,0)],[201],30,99.5,modernLazer:true,pressFrames:[1]).Count != 1)
            throw new Exception("late press cannot be reused in an overlapping stream");
        PlayObject[] crossing = [new() { Kind=ObjectKind.Slider,T=100,End=200 }, new() {T=250}];
        var lockEnds = MapReview.LockEnds(crossing,pair,1.5);
        if (lockEnds[1] != 225 ||
            PlayIndex.HitErrors(pair,[new(100,0,0),new(150,100,100),new(300,100,100)],
                [100,150,300],30,99.5,notBefore:lockEnds).Count != 2)
            throw new Exception("held classic slider blocks early tap");
        crossing[1].T=202;
        if (!double.IsNegativeInfinity(MapReview.LockEnds(crossing,pair,1.5)[1]))
            throw new Exception("adjacent objects may overlap");
        crossing[1].T=250;
        crossing[0].Events=[new(176,0,0,SliderEventKind.Tail,0)];
        if(MapReview.LockEnds(crossing,pair,1.5)[1]!=189) throw new Exception("slider tail release");
        List<TrackPoint> duplicate = [new(50,200,200),new(100,0,0),new(100,100,100)];
        if (PlayIndex.HitErrors(pair,duplicate,[100],30,99.5,pressFrames:[1]).Count != 1 ||
            PlayIndex.HitErrors(pair,duplicate,[100],30,99.5,pressFrames:[2]).Count != 0)
            throw new Exception("key press and cursor movement in the same millisecond");
        var spin = new HitObject(256,192,0,8,SpinEnd:500);
        var path = Enumerable.Range(0,11).Select(i => new TrackPoint(50*i,
            256+100*Math.Cos(i*Math.PI/4),192+100*Math.Sin(i*Math.PI/4))).ToList();
        if (MapReview.SpinnerMiss(1,spin,10,true,path,new byte[11].ToList()) == null ||
            MapReview.SpinnerMiss(1,spin,10,true,path,Enumerable.Repeat((byte)1,11).ToList()) != null ||
            MapReview.SpinnerMiss(1,spin with { SpinEnd=80 },10,true,path,new byte[11].ToList()) != null)
            throw new Exception("spinner on release, held and very short");
    }

    // Read-only, no stats index or server. Use the same stacked geometry as the score window.
    public static int Compare()
    {
        Verify();
        var (player, maps) = OsuLocal.Maps();
        var dir = Replays.Folder ?? throw new Exception("no replay folder");
        int exact = 0, total = 0, error = 0, delta = 0, skipped = 0;
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*.osr").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var rp = Replay.Read(file.FullName);
            if (rp.Mode != 0 || !rp.Player.Equals(player, StringComparison.OrdinalIgnoreCase) ||
                (rp.Mods & PlayIndex.NotOwnPlay) != 0 || !maps.TryGetValue(rp.MapMd5, out var info) || !File.Exists(info.Path)) continue;
            var bytes = File.ReadAllBytes(info.Path);
            if (!Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes)).Equals(rp.MapMd5, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
            var map = Beatmap.Parse(File.ReadAllText(info.Path));
            int n = rp.N300 + rp.N100 + rp.N50 + rp.NMiss;
            if (n != map.Objects.Count) continue;
            var review = MapReview.Analyze(rp, map, n, stacked:true);
            VerifyFrames(review);
            int d = review.Misses.Count - rp.NMiss;
            total++;
            if (review.Recovered) Console.WriteLine($"recovered {total} combo={rp.Combo} positions={string.Join(',',review.Misses.Select(m=>m.Number))}");
            if (d == 0) exact++;
            error += Math.Abs(d);
            delta += d;
            Console.WriteLine($"{total} mods={rp.Mods} n={n} sliders={map.Objects.Count(o=>o.Slider)} spinners={map.Objects.Count(o=>o.Spinner)} recorded={rp.NMiss} found={review.Misses.Count} sliderCandidates={review.Misses.Count(m=>map.Objects[m.Number-1].Slider)} delta={d}");
        }
        Console.WriteLine($"plays={total} exact={exact} absolute={error} delta={delta} changedMaps={skipped}");
        var latest = MapReview.ReadLatest();
        var data = Lazer.Read();
        int samples = 0, errors = 0, matches = 0;
        foreach (var entry in data.Scores.Values.Where(e => !e.Legacy && e.Pass).OrderByDescending(e => e.Time).Take(300))
        {
            var r = Replay.Read(entry.File.FullName);
            if (r.Mode != 0 || (r.Mods & PlayIndex.NotOwnPlay) != 0 ||
                !data.Maps.TryGetValue(r.MapMd5,out var info) || !File.Exists(info.Path)) continue;
            var bytes = File.ReadAllBytes(info.Path);
            if (!Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes)).Equals(r.MapMd5, StringComparison.OrdinalIgnoreCase)) continue;
            var b = Beatmap.Parse(File.ReadAllText(info.Path));
            if (b.Objects.Count != r.NMiss+r.N300+r.N100+r.N50) continue;
            r.ModernLazer = true;
            var v = MapReview.Analyze(r,b,b.Objects.Count,true);
            VerifyFrames(v);
            if (samples == 0 && b.Objects.Count > 1)
            {
                int limit = b.Objects.Count / 2;
                var partial = MapReview.Analyze(r,b,limit,true);
                if (partial.Targets.Count != b.Objects.Take(limit).Count(o => !o.Spinner) ||
                    partial.Misses.Any(m => m.Number > limit))
                    throw new Exception("review continued past last judged object");
            }
            samples++;
            int diff = v.Misses.Count-r.NMiss;
            errors += Math.Abs(diff);
            if (diff == 0) matches++;
            Console.WriteLine($"lazer {samples} recorded={r.NMiss} found={v.Misses.Count} delta={diff} spinners={b.Objects.Count(o=>o.Spinner)}");
        }
        Console.WriteLine($"lazer plays={samples} exact={matches} absolute={errors}");
        Console.WriteLine($"latest modern={latest.Replay.ModernLazer} mods={latest.Replay.Mods} count={latest.Count}/{latest.Map.Objects.Count} recorded={latest.Replay.NMiss} found={latest.Data.Misses.Count} sliders={latest.Data.Misses.Count(m=>latest.Map.Objects[m.Number-1].Slider)} spinners={latest.Map.Objects.Count(o=>o.Spinner)}");
        return 0;
    }

    private static void VerifyFrames(MapReview.Review review)
    {
        if (review.PressFrames.Count != review.Presses.Count ||
            review.Presses.Where((t,i) => review.TapAt(i).T != t).Any() ||
            review.Misses.Select(m => m.Number).Distinct().Count() != review.Misses.Count)
            throw new Exception("inconsistent press frames or duplicate markers");
    }
}
