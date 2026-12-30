using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Nib.Controls;
using Nib.Pages;

namespace Nib;

public sealed partial class MainWindow
{
    /// <summary>
    /// Self test: NIB_SNAP=&lt;dir&gt; renders every page to PNG offscreen and quits. With NIB_SNAP_LAB=1 it also plays
    /// the area lab with a simulated hand (exercises live area switching + restore + results) and renders
    /// the noise table / heatmap with synthetic data (ui only, nothing is sent to the core).
    /// </summary>
    private async Task Snapshot(string dir)
    {
        Directory.CreateDirectory(dir);
        await Task.Delay(3500);
#if NIB_LINUX
        if(Environment.GetEnvironmentVariable("NIB_TEST_ENGINE")=="1"){
            await Core.I.VerifyLinux();
            App.Me.Quit(true);
            return;
        }
#endif

        void Save(Visual v, string name, double w, double h)
        {
            using var bmp = new RenderTargetBitmap(new PixelSize((int)w, (int)h));
            bmp.Render(v);
            using var fs = File.Create(Path.Combine(dir, name));
            bmp.Save(fs, PngBitmapEncoderOptions.Default);
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_PEN") == "1")
        {
            SelectPage(0);
            active = true;
            var view = (Control)Content!;
            var canvases = view.GetVisualDescendants().OfType<AreaCanvas>().ToArray();
            if (canvases.Length != 2) throw new Exception("missing area surfaces");
            using var process = Process.GetCurrentProcess();
            var rows = new List<string>();
            int delivered = 0;
            PenInfo? last = null;
            void Received(PenInfo p) { delivered++; last = p; }
            Core.I.Pen += Received;
            var sample = new PenInfo(true, 7600, 4750, 0, 0, false, 0, 0, "");
            foreach (var mode in new[] { "warm", "still", "move", "burst" })
            {
                var batch = mode == "burst" ? 16 : 1;
                var frames = mode == "warm" ? 32 : 144;
                var startCount = canvases.Sum(c => c.SurfaceRenders);
                delivered = 0;
                process.Refresh();
                var cpu = process.TotalProcessorTime;
                long bytes = GC.GetTotalAllocatedBytes(true);
                var watch = Stopwatch.StartNew();
                for (int frame = 0; frame < frames; frame++)
                {
                    for (int j = 0; j < batch; j++)
                    {
                        int x = mode == "still" ? 7600 : 3000 + frame * 54 + j;
                        Core.I.QueuePen(sample with { X = x });
                    }
                    await Task.Delay(16);
                }
                await Task.Delay(80);
                process.Refresh();
                var ms = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
                var renders = canvases.Sum(c => c.SurfaceRenders) - startCount;
                int expected = mode == "still" ? 7600 : 3000 + (frames-1)*54 + batch-1;
                if (delivered != frames || last?.X != expected || !view.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t => t.Text == $"pen     {expected/100.0:0.0} × 47.5 mm"))
                    throw new Exception($"last pen position lost: {mode} active={active} last={last?.X} expected={expected} " +
                        string.Join(" ", view.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text).Where(t=>t?.StartsWith("pen ") == true)));
                rows.Add(FormattableString.Invariant($"{mode} wall={watch.ElapsedMilliseconds} cpu={ms:F2} bytes={allocated} delivered={delivered} surfaces={renders}"));
            }
            var states = new List<PenInfo>();
            Core.I.Pen += states.Add;
            foreach (var p in new[] { sample, sample with { Pressure = 42 }, sample with { Buttons = 1 },
                sample with { Aux = 4 }, sample with { InRange = false } }) Core.I.QueuePen(p);
            await Task.Delay(100);
            Core.I.Pen -= states.Add;
            Core.I.Pen -= Received;
            if (states.Count != 5 || states[1].Pressure != 42 || states[2].Buttons != 1 ||
                states[3].Aux != 4 || states[4].InRange) throw new Exception("pen transitions lost");
            // A real pipe can deliver several lines before the dispatcher runs.
            var order = new List<int>();
            void Track(PenInfo p) => order.Add(p.X);
            void Barrier(StatsInfo _) => order.Add(-1);
            Core.I.Pen += Track;
            Core.I.Stats += Barrier;
            using var input = new MemoryStream("pen 1 1 2 0 0 0 0 0 01\npen 1 3 2 0 0 0 0 0 02\nstats 0 0 0 0 0 0 0 0\npen 1 4 2 0 0 0 0 0 03\n"u8.ToArray());
            await Core.I.ReadLoop(input);
            await Task.Delay(80);
            Core.I.Pen -= Track;
            Core.I.Stats -= Barrier;
            if (!order.SequenceEqual([3, -1, 4])) throw new Exception("pen crossed stats event");
            pages[0].OnPen(sample);
            await Task.Delay(80);
            Save(this, "area-live.png", Bounds.Width, Bounds.Height);
            // Isolate formatting and property updates from layout and rendering.
            var firstPen = sample with { RawHex = "02c0b01db40f00000000" };
            var secondPen = sample with { X = 7601, RawHex = "02c0b11db40f00000000" };
            foreach (var page in pages.Where(p => p is ButtonsPage or DebugPage))
            {
                SelectPage(Array.IndexOf(pages, page));
                await Task.Delay(150);
                foreach (bool moving in new[] { false, true })
                {
                    for (int n=0; n<200; n++) page.OnPen(moving && n%2==0 ? firstPen : secondPen);
                    var bytes = GC.GetAllocatedBytesForCurrentThread();
                    var start = Stopwatch.GetTimestamp();
                    for (int n=0; n<10000; n++) page.OnPen(moving && n%2==0 ? firstPen : secondPen);
                    var elapsed = Stopwatch.GetElapsedTime(start);
                    var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    rows.Add(FormattableString.Invariant($"{page.Title} moving={moving} us={elapsed.TotalMicroseconds:F1} bytes={allocated}"));
                }
                if (page is DebugPage && !page.GetVisualDescendants().OfType<TextBlock>()
                        .Any(t => t.Text == "02 c0 b1 1d b4 0f 00 00 00 00"))
                    throw new Exception("incorrect raw report");
                if (page is ButtonsPage)
                {
                    var bar = page.GetVisualDescendants().OfType<ProgressBar>().Single();
                    page.OnPen(sample with { Pressure = 1000 });
                    if (bar.Value <= 0) throw new Exception("pressure missing");
                    page.OnPen(sample with { InRange = false });
                    if (bar.Value != 0) throw new Exception("pressure stuck");
                }
            }
            File.WriteAllLines(Path.Combine(dir,"pen.txt"),rows);
            App.Me.Quit(stopCore:false);
            return;
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_LATENCY") == "1")
        {
            const string legacy = "1000 1 0.9 1.1 1.05 0.02 1100 12345 3 18 0 2 4 7 1000 1001 1000";
            var sample = Core.ParseStats(legacy + " 0.1 0.2 1.5 8.4 12.6");
            if (Core.ParseStats(legacy) is not { Wait95: null, MoveHz: 1000 } ||
                sample is not { Sent: 1000, Measured: 1001, Wait95: 0.1, Wait99: 0.2,
                    Wait999: 1.5, WaitMax: 8.4, Send999: 12.6 })
                throw new InvalidOperationException("invalid timing metrics");
            var i = Array.FindIndex(pages, page => page is DebugPage);
            SelectPage(i);
            await Task.Delay(200);
            pages[i].OnStats(sample);
            await Task.Delay(200);
            Save(this, "latency.png", Bounds.Width, Bounds.Height);
            App.Me.Quit(stopCore: false);
            return;
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_ABOUT") == "1")
        {
            var about = new AboutWindow(this);
            _ = about.ShowDialog(this);
            await Task.Delay(400);
            Save(about, "about.png", about.Bounds.Width, about.Bounds.Height);
            about.Close();
            App.Me.Quit(stopCore:false);
            return;
        }

        void Wheel(Slider slider, double delta)
        {
            var ev = new PointerWheelEventArgs(slider, new Pointer(1,PointerType.Mouse,true), this, default,
                0, new PointerPointProperties(), KeyModifiers.None, new Vector(0,delta));
            slider.RaiseEvent(ev);
            if (!ev.Handled) throw new InvalidOperationException("wheel escaped slider");
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_TRACE") == "1")
        {
            var points = new List<double[]>();
            double fx = 0, fy = 0;
            for (int i=0;i<800;i++)
            {
                double x = i*.04, y = 4*Math.Sin(i*.03)+.24*Math.Sin(i*.7)+.1*Math.Cos(i*.33);
                fx += (x-fx)*.23;
                fy += (y-fy)*.23;
                points.Add([i,x,y,x,y,x,y,x,y,x,y,x,y,fx,fy,i == 400 ? 1 : 0]);
            }
            foreach (var data in new double[][]?[] { null, points.ToArray() })
            {
                var card = Ui.Panel(PenTrace.Card(data),12);
                host.Content = card;
                await Task.Delay(100);
                foreach (int w in new[]{740,1060})
                {
                    card.Measure(new Size(w,double.PositiveInfinity));
                    int height = (int)Math.Ceiling(card.DesiredSize.Height);
                    card.Arrange(new Rect(0,0,w,height));
                    Save(card,$"trace-{(data==null?"idle":"plot")}-{w}.png",w,height);
                    if (data != null && w == 1060)
                    {
                        var y = card.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "y / time");
                        y.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        Save(card,"trace-time.png",w,height);
                    }
                }
            }
            App.Me.Quit(stopCore:false);
            return;
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_SCORE") == "1")
        {
            try
            {
                var plays = await Task.Run(() => PlayIndex.Update());
                var report = StatsMath.Build(plays, [], _ => null, null, DateTime.UtcNow);
                StatsService.UseOfflineReport(report);
                SelectPage(4);
                var stats = (StatsPage)pages[4];
                stats.ShowTab(1);
                await Task.Delay(150);
                var view = (Control)Content!;
                var toggle = view.GetVisualDescendants().OfType<CheckBox>().First(c => c.Content as string == "individual scores");
                toggle.IsChecked = true;
                await Task.Delay(100);
                var plots = view.GetVisualDescendants().OfType<Chart>().Where(c => c.ClickDot != null).ToList();
                foreach (string kind in new[] { "stable", "lazer", "missing" })
                {
                    var plot = kind == "lazer" ? plots.First() : plots.Last();
                    var score = plot.Dots.Select(d => d.Tag).OfType<PlayRow>()
                        .Where(x => double.IsFinite(x.P.LazerAccuracy) == (kind == "lazer") && x.P.NMiss > 0)
                        .MaxBy(x => x.P.Played);
                    if (score == null) continue;
                    if (kind == "missing")
                    {
                        var copy = Play.Parse(score.P.ToLine())!;
                        copy.File = "missing.osr";
                        copy.Played = copy.Played.AddDays(1);
                        score = score with { P = copy };
                    }
                    plot.ClickDot!(score);
                    var dialog = OwnedWindows.Single();
                    for (int i=0; i<100 && dialog.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="reading replay..."); i++)
                        await Task.Delay(60);
                    await Task.Delay(180);
                    if (kind != "missing" && dialog.GetVisualDescendants().OfType<Slider>().FirstOrDefault() is { } scrub)
                    {
                        double old = scrub.Value;
                        Wheel(scrub,-1);
                        if (scrub.Value >= old) throw new InvalidOperationException("replay wheel did not move");
                        Wheel(scrub,1);
                    }
                    var lines = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text ?? "").ToList();
                    Save((Control)dialog.Content!, $"score-{kind}.png", 868,652);
                    File.WriteAllLines(Path.Combine(dir,$"score-{kind}.txt"),lines);
                    if (kind == "stable")
                    {
                        var play = await Task.Run(() => MapReview.ReadScore(StatsPage.AsAttempt(score),report.Player));
                        if (MapReview.LockChains(play.Data.Misses).MaxBy(g=>g.Count) is { } group)
                        {
                            var test = new ChainPlayer(play,group);
                            dialog.Content = test;
                            await Task.Delay(100);
                            var slider = test.GetVisualDescendants().OfType<Slider>().Single();
                            test.Seek(play.Data.Misses[group[0]].T);
                            test.Step(-1);
                            double before = test.Position;
                            Wheel(slider,1);
                            double after = test.Position;
                            Wheel(slider,-1);
                            File.WriteAllText(Path.Combine(dir,"chain-wheel.txt"),
                                $"forward {after > before} back {test.Position == before} height {slider.Bounds.Height}");
                        }
                    }
                    dialog.Close();
                    await Task.Delay(100);
                }
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(dir,"score-error.txt"),ex.ToString()); }
            App.Me.Quit(stopCore:false);
            return;
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_REPLAY") == "1")
        {
            try
            {
                var play = await Task.Run(MapReview.ReadLatest);
                var lab = pages.OfType<LabPage>().Single();
                var chains = MapReview.LockChains(play.Data.Misses);
                var card = Ui.Panel(lab.ReviewCard(play, chains.MaxBy(g => g.Count)?.Last()));
                host.Content = card;
                foreach (int width in new[] { 760, 1040 })
                {
                    card.Measure(new Size(width, double.PositiveInfinity));
                    double height = Math.Ceiling(card.DesiredSize.Height);
                    card.Arrange(new Rect(0,0,width,height));
                    Save(card, $"last-replay-{width}.png", width, height);
                }
                if (chains.MaxBy(g=>g.Count) is { } longest)
                {
                    var objects = play.Data.Targets.ToDictionary(t => t.Number);
                    File.WriteAllLines(Path.Combine(dir,"numbers.txt"), longest.Select(i =>
                    {
                        var target = objects[play.Data.Misses[i].Number];
                        return $"#{target.Number} circle {target.ComboNumber}";
                    }));
                    var player = new ChainPlayer(play,longest);
                    host.Content = player;
                    await Task.Delay(100);
                    double begin = player.Position;
                    player.Play();
                    await Task.Delay(340);
                    player.Pause();
                    double stopped = player.Position;
                    await Task.Delay(60);
                    if (stopped <= begin || player.Position != stopped) throw new Exception("play/pause");
                    foreach (int index in longest.Take(8))
                    {
                        var miss = play.Data.Misses[index];
                        player.Seek(miss.Tap ?? miss.T);
                        foreach (int w in new[]{864,700})
                        {
                            int h = w==864 ? 654 : 500;
                            player.Measure(new Size(w,h));
                            player.Arrange(new Rect(0,0,w,h));
                            Save(player,$"chain-{miss.Number}-{w}.png",w,h);
                        }
                    }
                    player.Seek(play.Data.Misses[longest[1]].T);
                    player.Step(-1);
                    double before = player.Position;
                    player.Step(1);
                    if (player.Position <= before) throw new Exception("frame step");
                    player.Step(-1);
                    if (player.Position != before) throw new Exception("reverse frame");
                    File.WriteAllText(Path.Combine(dir,"playback.txt"),$"played {stopped-begin:0} ms · pause and frame steps ok");
                }
                File.WriteAllLines(Path.Combine(dir,"chains.txt"), chains.Select(g => string.Join("  ", g.Select(i =>
                    $"{play.Data.Misses[i].Number} {play.Data.Misses[i].Reason} from {play.Data.Misses[i].BlockedBy}"))));
                File.WriteAllText(Path.Combine(dir,"replay-result.txt"),
                    $"recorded={play.Replay.NMiss} estimated={play.Data.Misses.Count} frames={play.Data.Track.Count}");
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(dir,"replay-result.txt"), ex.ToString()); }
            App.Me.Quit(stopCore: false);
            return;
        }

        static void SimulateHeat(Section page, TabletInfo t, Random r)
        {
            int cols = (int)Math.Ceiling(t.WidthMm), rows = (int)Math.Ceiling(t.HeightMm);
            var cells = new long[cols * rows];
            double G() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
            for (int k = 0; k < 200_000; k++)
            {
                int cx = (int)(110 + G() * 9), cy = (int)(62 + G() * 6);
                if (Environment.GetEnvironmentVariable("NIB_SNAP_AREA") == "1")
                    cy = (int)(65 + (cx-110)*.21 + G()*3.5);
                if (cx >= 0 && cy >= 0 && cx < cols && cy < rows) cells[cy * cols + cx]++;
            }
            if (Environment.GetEnvironmentVariable("NIB_SNAP_AREA") == "1")
            {
                for (int i = 0; i < 65; i++) cells[(rows-1-i/3)*cols+i] += 4;
                for (int i = 0; i < 6; i++) cells[74*cols+55+i] += 100;
            }
            long max = cells.Max();
            var levels = cells.Select(v => v == 0 ? (byte)0 : (byte)Math.Min(63, 1 + (int)(62 * Math.Log(1 + v) / Math.Log(1 + max)))).ToArray();
            var colSum = Enumerable.Range(0, cols).Select(c => Enumerable.Range(0, rows).Sum(y => cells[y * cols + c])).ToArray();
            var rowSum = Enumerable.Range(0, rows).Select(y => Enumerable.Range(0, cols).Sum(c => cells[y * cols + c])).ToArray();
            var trail = Enumerable.Range(0, 30).Select(k => (106 + k * 0.25, 60 + k * 0.1, 900)).ToList();
            page.OnHeat(new HeatInfo(cols, rows, 200_000, levels, colSum, rowSum, trail, max));
            page.OnPen(new PenInfo(true, 9420, 7140, 0, 0, false, 0, 0, ""));
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_STATS") == "1")
        {
            // Synthetic scores only. No user history, sync, replay scan or profile writes.
            var today = new DateTime(2026, 12, 19, 23, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var sample = new List<ServerScore>();
            for (int d = 0; d < 90; d++)
            {
                if (d % 7 == 3) continue;
                int count = d == 0 ? 113 : d == 1 ? 72 : 8 + d % 10;
                for (int i = 0; i < count; i++)
                {
                    int okCount = 9 + (i*13 + d*3) % 29 + (int)(9 * Math.Sin(d*.8)) + Math.Min(24, d);
                    bool pass = d != 2 && (d == 0 ? i % 25 == 0 : (i+d) % 3 == 0);
                    sample.Add(new ServerScore
                    {
                        Id = sample.Count + 1, UserId = 1, Ended = today.AddDays(-d).AddMinutes(-2 * i),
                        Passed = pass, Recent = true, Perfect = pass && i % 11 == 0, Md5 = $"map-{i}", Title = $"sample track {i + 1} [expert]",
                        N300 = pass ? 500 - okCount : 25 + (i * 83 + d * 23) % 460, N100 = pass ? okCount : 8, NMiss = pass ? 0 : 2, Combo = 60 + i,
                        Objects = 500, Length = 108, Bpm = 190, Stars = 5.6 + i % 7 * .2, Pp = pass ? 135 + i : double.NaN
                    });
                }
            }
            var user = new ServerUser { Name = "sample", Id = 1, Fetched = today, Pp = 7850, Rank = 85000, Country = "ua", CountryRank = 1000 };
            StatsService.UseOfflineReport(StatsMath.Build([], [], _ => null, null, today, new ServerData(sample, user, [])));
            SelectPage(4);
            await Task.Delay(250);
            var view = (Control)Content!;
            var stats = (StatsPage)pages[4];
            var checks = new List<string>();
            foreach (var (w, h) in new[] { (2560, 1369), (1920, 1080), (820, 560), (1120, 840) })
            {
                void ArrangeSample()
                {
                    view.Measure(new Size(w, h));
                    view.Arrange(new Rect(0, 0, w, h));
                }
                ArrangeSample();
                await Task.Delay(120);
                ArrangeSample();
                var panes = view.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.Name is "gameDays" or "dayScores").ToList();
                Save(view, $"stats-{w}x{h}.png", w, h);
                if (panes.Count != 2) { checks.Add("missing panes"); break; }
                var left = panes.Single(s => s.Name == "gameDays");
                var right = panes.Single(s => s.Name == "dayScores");
                bool fits = right.Extent.Width <= right.Viewport.Width + 1;
                if (w == 820)
                {
                    var toggle = right.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "dayDetails");
                    void ToggleDay()
                    {
                        toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        view.UpdateLayout();
                        ArrangeSample();
                    }
                    double collapsed = right.Extent.Height;
                    ToggleDay();
                    bool expanded = right.Extent.Height > collapsed && toggle.Content?.ToString() == "less";
                    Save(view, "stats-details.png", w, h);
                    ToggleDay();
                    checks.Add($"details {expanded && Math.Abs(right.Extent.Height-collapsed) < 1}");
                }
                static double ContentY(ScrollViewer sv) => ((Control)sv.Content!).TranslatePoint(default, sv)?.Y ?? double.NaN;
                double y1 = ContentY(left), y2 = ContentY(right);
                left.Offset = new Vector(0, 110);
                view.UpdateLayout();
                ArrangeSample();
                bool a = left.Offset.Y == 110 && right.Offset.Y == 0 && ContentY(left) < y1 - 100 && ContentY(right) == y2;
                right.Offset = new Vector(0, 215);
                view.UpdateLayout();
                ArrangeSample();
                bool b = left.Offset.Y == 110 && right.Offset.Y == 215 && ContentY(left) < y1 - 100 && ContentY(right) < y2 - 200;
                if (w == 1120) Save(view, "stats-scrolled.png", w, h);
                checks.Add($"{w}x{h} left={a} right={b} fits={fits} heights={left.Viewport.Height},{right.Viewport.Height} moved={y1-ContentY(left)},{y2-ContentY(right)}");
                left.Offset = right.Offset = default;
                view.UpdateLayout();
            }
            stats.PickDay(StatsMath.GameDay(today).AddDays(-2));
            await Task.Delay(120);
            Save(view, "stats-fails.png", 1120, 840);
            stats.ShowTab(4);
            await Task.Delay(150);
            Save(view, "stats-maps.png", 1120, 840);
            if (view.GetVisualDescendants().OfType<Slider>().FirstOrDefault(x=>x.Maximum>0) is { } sections)
            {
                sections.Value = 0;
                Wheel(sections,.5);
                double half = sections.Value;
                Wheel(sections,.5);
                double one = sections.Value;
                Wheel(sections,-3);
                checks.Add($"wheel sections {half == 0 && one == 1 && sections.Value == 0} height {sections.Bounds.Height}");
            }
            else checks.Add("missing sections slider");
            stats.ShowTab(1);
            await Task.Delay(120);
            foreach (var (w,h) in new[] { (820,560), (1120,840), (2560,1369) })
            {
                view.Measure(new Size(w,h));
                view.Arrange(new Rect(0,0,w,h));
                await Task.Delay(80);
                view.Measure(new Size(w,h));
                view.Arrange(new Rect(0,0,w,h));
                Save(view, $"progress-{w}.png", w,h);
            }
            for (int m = 1; m < StatsPage.MetricCount; m++)
            {
                stats.ShowMetric(m);
                await Task.Delay(60);
                view.Measure(new Size(1120,840));
                view.Arrange(new Rect(0,0,1120,840));
                Save(view, $"trend-{m}.png", 1120,840);
            }
            checks.Add($"chart errors {Chart.RenderFailures}");
            File.WriteAllLines(Path.Combine(dir, "stats-panes.txt"), checks);
            App.Me.Quit(stopCore: false);
            return;
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_FILTERS") == "1" && Core.I.Profile is { } demo)
        {
            demo.QuietOn = demo.AntichatterOn = demo.RadialOn = demo.RfOn = demo.SmoothOn = demo.DcOn = true;
            SelectPage(Array.FindIndex(pages, page => page is FiltersPage));
            await Task.Delay(250);
            var view = (Control)Content!;
            foreach (int width in new[] { 1120, 820 })
            {
                view.Measure(new Size(width, 840));
                view.Arrange(new Rect(0, 0, width, 840));
                Save(view, $"filters-{width}.png", width, 840);
                if (OperatingSystem.IsWindows())
                {
                    var buttons = view.GetVisualDescendants().OfType<Button>().ToList();
                    var standard = buttons.Single(b => b.Content as string == "sendinput");
                    var alternate = buttons.Single(b => b.Content as string == "setcursorpos");
                    if (demo.UseCursorPos || !standard.Classes.Contains("on")) throw new Exception("wrong cursor default");
                    alternate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    if (!demo.UseCursorPos || !alternate.Classes.Contains("on") || standard.Classes.Contains("on"))
                        throw new Exception("cursor selection failed");
                    await Task.Delay(100);
                    Save(view, $"filters-alt-{width}.png", width, 840);
                    standard.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    if (demo.UseCursorPos || !standard.Classes.Contains("on") || alternate.Classes.Contains("on"))
                        throw new Exception("cursor restore failed");
                }
            }
            App.Me.Quit(stopCore: false);
            return;
        }

        // Resize the same view offscreen so the test also catches stale layout after a resize.
        if (Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1" &&
            Environment.GetEnvironmentVariable("NIB_SNAP_AREA") == "1" && Core.I.Tablet is { } tablet)
        {
            var view = (Control)Content!;
            SimulateHeat(pages[0], tablet, new Random(9));
            // Let the live window measure the new, wrapping heat summary before the first capture.
            view.UpdateLayout();
            var sizes = new List<string>();
            foreach (var (w, h) in new[] { (1120, 840), (2560, 1369), (1920, 1080), (820, 560), (1120, 840) })
            {
                view.Measure(new Size(w, h));
                view.Arrange(new Rect(0, 0, w, h));
                Save(view, $"area-{w}x{h}.png", w, h);
                var surfaces = view.GetVisualDescendants().OfType<AreaCanvas>().Select(c => c.Bounds.Size);
                sizes.Add($"{w}x{h}   {string.Join(" / ", surfaces)}");
            }
            File.WriteAllLines(Path.Combine(dir, "area-sizes.txt"), sizes);
            // Exercise the real button and bitmap in the offline fixture only.
            var canvas = view.GetVisualDescendants().OfType<AreaCanvas>().Single(c => c.Unit == "mm");
            var reset = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "reset");
            bool filled = canvas.HeatBitmap != null && canvas.Trail.Count > 0;
            var fit = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "fit position");
            var original = canvas.Area!.Clone();
            fit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            view.UpdateLayout();
            bool preview = canvas.ShowingFit && canvas.Suggested != null && canvas.Area.X == original.X && canvas.Area.Y == original.Y && canvas.Area.Rot == original.Rot && canvas.Suggested.Rot != original.Rot;
            Save(view, "heat-position.png", 1120, 840);
            if (Environment.GetEnvironmentVariable("NIB_SNAP_THEME") == "1")
            {
                var toggle = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ThemeSwitch");
                foreach (var state in new[] { "start", "switch", "back" })
                {
                    if (state != "start") toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(120);
                    view.UpdateLayout();
                    Save(view, $"theme-{state}-{Palette.White}.png", 1120,840);
                    if (!canvas.ShowingFit || canvas.Suggested == null) throw new Exception("preview lost after theme switch");
                }
            }
            view.Measure(new Size(820, 730));
            view.Arrange(new Rect(0,0,820,730));
            Save(view, "heat-position-small.png", 820, 730);
            view.Measure(new Size(1120, 840));
            view.Arrange(new Rect(0,0,1120,840));
            var use = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "apply");
            var suggestion = canvas.Suggested;
            use.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            bool applied = !canvas.ShowingFit && canvas.Area.X == suggestion?.X && canvas.Area.Y == suggestion.Y &&
                canvas.Area.W == original.W && canvas.Area.H == original.H && canvas.Area.Rot == suggestion.Rot;
            fit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            reset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            bool cleared = !canvas.ShowingFit && canvas.HeatBitmap == null && canvas.Trail.Count == 0 && canvas.Suggested == null;
            Save(view, "heat-reset.png", 1120, 840);
            var levels = new byte[152 * 95];
            levels[35 * 152 + 40] = 63;
            pages[0].OnHeat(new HeatInfo(152, 95, 1, levels, [], [], []));
            var first = canvas.HeatBitmap;
            Save(view, "heat-first.png", 1120, 840);
            Array.Fill(levels, (byte)63, 35 * 152 + 41, 30);
            pages[0].OnHeat(new HeatInfo(152, 95, 31, levels, [], [], []));
            Save(view, "heat-movement.png", 1120, 840);
            bool updated = first != null && first == canvas.HeatBitmap;
            File.WriteAllText(Path.Combine(dir, "heat-result.txt"), $"preview={preview} applied={applied} filled={filled} cleared={cleared} first={first != null} reused={updated}");
            App.Me.Quit(stopCore: false);
            return;
        }

        if (Environment.GetEnvironmentVariable("NIB_SNAP_LAB") == "1" && Core.I.Profile is { } prof && Core.I.Tablet is { } tab)
        {
            LabPage.ForTablet(tab);
            var before = prof.Tablet.Clone();
            var report = Path.Combine(dir, "snap-result.txt");
            File.WriteAllText(report, "");
            void Report(string line) => File.AppendAllText(report, line + Environment.NewLine);

            // plays a set with a simulated hand at 4x speed (the window, its render thread, the 1 kHz sampler, the judgement
            // and the analysis all run for real); pictures of the frames at the given test times
            TestSetup[]? setups = null;
            async Task<PlayOutcome?> Play(PlaySet set, double[]? scales, params (string Name, double At)[] shots)
            {
                PlayOutcome? res = null;
                var done = new TaskCompletionSource();
                var hand = Aim.SimulatedHand(set, new Random(5), 1.12, 1.06, 4);
                var win = new PlayWindow(set, prof.Clone(), tab, scales, hand, 4, setups);
                win.Finished += o =>
                {
                    res = o;
                    done.TrySetResult();
                };
                var shown = Stopwatch.StartNew();
                win.Show();
                foreach (var (name, at) in shots)
                {
                    var wait = TimeSpan.FromMilliseconds(at / 4) - shown.Elapsed;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait);
                    if (win.IsVisible) await win.SaveFrame(Path.Combine(dir, name));
                }
                await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMilliseconds(set.End / 4 + 20_000)));
                return res;
            }
            void Snaps(string name, PlayOutcome? o)
            {
                if (o == null)
                {
                    Report($"{name}: no outcome");
                    return;
                }
                var trials = Aim.SnapTrials(o.Set.Notes, o.Landings, o.AtEdge);
                var r = Snap.Analyze(trials);
                int hit = o.Landings.Count(l => l.Hit), ok = o.Landings.Count(l => l.Ok);
                Report($"{name}: simulated x 1.12 y 1.06 rotation 4.0 -> gain {r.Gain:0.000} (se {r.GainSe:0.000}) x {r.GainX:0.000} " +
                       $"y {r.GainY:0.000} rotation {r.RotationDeg:0.00} (se {r.RotationSe:0.00}), {r.Used} used, {r.Dropped} dropped; " +
                       $"{o.Set.Notes.Count} notes ({o.Set.Count(ObjectKind.Slider)} sliders, {o.Set.Count(ObjectKind.Spinner)} spinners), " +
                       $"{o.Set.Jumps} jumps, {ok} clear landings, {hit} hit, accuracy {o.Accuracy * 100:0.0}%, max combo {o.MaxCombo}; " +
                       $"{o.SampleCount} cursor samples, cursor read {o.SamplerHz:0} times a second; " +
                       $"{o.Fps:0} fps on the {o.Renderer} (slowest 1 % of frames {o.FrameP99Ms:0.00} ms){(o.Completed ? "" : ", stopped early")}");
                LabPage.SetLastSnap(r, before, $"self test   {o.Fps:0} fps", o.Jumps, Tuning.Heat(o.Set, o.Landings));
            }

            var nib = Aim.Build("snap test   nib jumps", [Aim.NibJumps(72, 11)], 4, 9, 8, 1, false);
            Snaps("nib jumps", await Play(nib, null, ("play-window.png", 2600)));
            if (MapLibrary.All().FirstOrDefault() is { } map)
            {
                // the whole map as osu! plays it; pictures at its first slider, a repeat slider and a spinner
                var set = MapPlay.Build(map.Map, 1, $"snap test   {map.Map.Name}");
                var objs = set.Objects!;
                var shots = new List<(string, double)>();
                if (objs.FirstOrDefault(o => o.IsSlider) is { } s1) shots.Add(("play-map.png", s1.T + 0.4 * (s1.End - s1.T)));
                if (objs.FirstOrDefault(o => o.IsSlider && o.Spans > 1) is { } s2) shots.Add(("play-map-repeat.png", s2.T + 0.3 * (s2.End - s2.T)));
                if (objs.FirstOrDefault(o => o.IsSpinner) is { } sp) shots.Add(("play-map-spinner.png", sp.T + 0.6 * (sp.End - sp.T)));
                if (shots.Count == 0) shots.Add(("play-map.png", 5200));
                Snaps(map.Map.Name, await Play(set, null, shots.OrderBy(x => x.Item2).ToArray()));
            }

            // area sweep: 3 sizes, live area switching and restore
            double[] scales = [1.1, 0.9, 1.0];
            var rounds = scales.Select((_, r) => (IReadOnlyList<IReadOnlyList<(double X, double Y, double T)>>)Aim.NibJumps(30, 7000 + r)).ToList();
            var sweepSet = Aim.Build("area sweep   nib jumps", rounds, 4, 9, 8, 1, true);
            var sweep = await Play(sweepSet, scales, ("play-sweep.png", 1600));
            if (sweep != null)
            {
                var rr = scales.Select((s, r) => Fitts.Evaluate(s, Aim.FittsTrials(sweep.Set.Notes, sweep.Landings, sweep.Set.Radius, r))).ToList();
                foreach (var r in rr.OrderBy(r => r.Scale))
                    Report($"sweep {r.Scale:0.00}: {r.Trials} jumps, {r.Throughput:0.00} bit/s, spread {r.EffectiveWidth:0.0} osu px, off {r.ErrorRate * 100:0}%");
                LabPage.SetLastSweep(rr, before, "self test", sweep.Jumps, Tuning.Heat(sweep.Set, sweep.Landings));
            }
            await Task.Delay(500);
            Report($"area after the sweep: {Core.I.Profile?.Tablet.W:0.##} x {Core.I.Profile?.Tablet.H:0.##} mm (before {before.W:0.##} x {before.H:0.##})");

            // Matched rounds exercise the same rendering, sampling and restoration path as a live test.
            setups = Tuning.Choices(prof).Take(2).ToArray();
            var matched = Tuning.Matched(2, 9, 8, 1, 91);
            var pair = await Play(matched, null);
            if (pair is { Completed: true, Grades: { } marks })
            {
                var scores = Tuning.Evaluate(setups, matched, pair.Landings, marks);
                LabPage.SetComparison(scores);
                Report($"matched rounds: {string.Join(", ", scores.Scores.Select(s => s.Jumps.Count))} jumps, {scores.Reason}");
            }
            else Report("matched rounds: failed");

            // the player's own replays, when osu!stable is here
            if (Replays.Folder is { } rf && Directory.Exists(rf))
            {
                var sw = Stopwatch.StartNew();
                var rep = await Task.Run(() => Replays.Analyze(30, _ => { }));
                if (rep == null) Report("replays: none usable");
                else
                {
                    LabPage.SetLastReplays(rep, before);
                    var r = rep.Result;
                    Report($"replays: {rep.Replays} plays, {rep.Maps} maps, {rep.Jumps} jumps, {rep.Skipped} skipped, {sw.ElapsedMilliseconds} ms; " +
                           $"gain {r.Gain:0.000} (se {r.GainSe:0.000}) x {r.GainX:0.000} y {r.GainY:0.000} rotation {r.RotationDeg:0.00} " +
                           $"(se {r.RotationSe:0.00}); clicks {rep.ErrorRms:0.0} osu px rms from the centre, radius {rep.Radius:0.0}");
                }
            }

            var popup = new TrayPopup(new PixelPoint(1900, 1040));
            popup.Show();
            await Task.Delay(700);
            if (popup.IsVisible) Save(popup, "tray-popup.png", popup.Bounds.Width, popup.Bounds.Height);
            popup.Close();
        }

        // the stats page with the player's own replays (read only; NIB_STATS_DIR keeps the test's plays.tsv elsewhere)
        var statsWatch = Stopwatch.StartNew();
        await Task.WhenAny(StatsService.Refresh(), Task.Delay(TimeSpan.FromMinutes(3)));
        File.WriteAllLines(Path.Combine(dir, "stats-result.txt"), StatsService.Summary(statsWatch.ElapsedMilliseconds));

        for (int i = 0; i < pages.Length; i++)
        {
            SelectPage(i);
            await Task.Delay(900);
            if (Environment.GetEnvironmentVariable("NIB_SNAP_LAB") == "1")
            {
                // synthetic data, rendering only
                var r = new Random(9);
                if (pages[i] is FiltersPage)
                    pages[i].OnNoise(new NoiseInfo(3, 74,
                        [5200, 0, 3100, 9800, 2400, 600, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                        [11.2, 0, 13.0, 14.8, 17.9, 22.5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
                if (pages[i] is AreaPage && Core.I.Tablet is { } t) SimulateHeat(pages[i], t, r);
                if (pages[i] is DebugPage)
                {
                    for (int j = 0; j < 170; ++j)
                        pages[i].OnStats(new StatsInfo(700 + r.Next(-7, 8), 1.43, 0.98, 2.1, 2.04,
                            0.49 + r.NextDouble() * 0.03, 708, 20123, 2.2, 13.4, 0, 3, 6, 9 + r.NextDouble() * 5, 690, 700));
                }
                await Task.Delay(300);
            }
            Save(this, $"{i + 1}-{pages[i].Title}.png", Bounds.Width, Bounds.Height);
            // long pages: the lower half too
            if (pages[i].Content is ScrollViewer sv && sv.Extent.Height > sv.Viewport.Height + 4)
            {
                sv.ScrollToEnd();
                await Task.Delay(400);
                Save(this, $"{i + 1}-{pages[i].Title}-end.png", Bounds.Width, Bounds.Height);
                if (pages[i] is LabPage)
                {
                    sv.Offset = new Vector(0, 580);
                    await Task.Delay(400);
                    Save(this, "4-lab-heat.png", Bounds.Width, Bounds.Height);
                    sv.ScrollToEnd();
                    await Task.Delay(250);
                }
                // a rebuild (what a switch inside the page does) must not jump back to the top
                var before = sv.Offset.Y;
                pages[i].Rebuild();
                await Task.Delay(500);
                var after = (pages[i].Content as ScrollViewer)?.Offset.Y ?? -1;
                File.AppendAllText(Path.Combine(dir, "scroll-check.txt"),
                    $"{pages[i].Title}: scrolled to {before:0}, after rebuild {after:0}{Environment.NewLine}");
                (pages[i].Content as ScrollViewer)?.ScrollToHome();
            }
            // the stats page's other tabs, and every number of its by-day chart
            if (pages[i] is StatsPage stats)
            {
                for (int t = 1; t < StatsPage.TabNames.Length; t++)
                {
                    stats.ShowTab(t);
                    await Task.Delay(700);
                    string name = $"{i + 1}-{pages[i].Title}-{StatsPage.TabNames[t].Split(' ')[0]}";
                    Save(this, name + ".png", Bounds.Width, Bounds.Height);
                    if (t == 1)
                    {
                        // the chart is near the top: before scrolling down
                        for (int m = 1; m < StatsPage.MetricCount; m++)
                        {
                            stats.ShowMetric(m);
                            await Task.Delay(400);
                            Save(this, $"{name}-{m}.png", Bounds.Width, Bounds.Height);
                        }
                        stats.ShowMetric(0);
                        stats.ShowProfileChart(1);  // pp over time (rank is the default)
                        await Task.Delay(400);
                        Save(this, $"{name}-pp.png", Bounds.Width, Bounds.Height);
                        stats.ShowProfileChart(0);
                        await Task.Delay(300);
                    }
                    if (stats.Content is ScrollViewer ssv && ssv.Extent.Height > ssv.Viewport.Height + 4)
                    {
                        ssv.ScrollToEnd();
                        await Task.Delay(400);
                        Save(this, name + "-end.png", Bounds.Width, Bounds.Height);
                    }
                }
                stats.ShowTab(0);
                await Task.Delay(400);
                if (StatsService.Report?.Days.FirstOrDefault(d => d.Best) is { } best)
                {
                    stats.PickDay(best.Day);  // what a click on the calendar does
                    await Task.Delay(500);
                    Save(this, $"{i + 1}-{pages[i].Title}-picked.png", Bounds.Width, Bounds.Height);
                }
                File.AppendAllLines(Path.Combine(dir, "stats-result.txt"), [$"chart renders that failed: {Chart.RenderFailures}"]);
            }
            // the output-rate modes, rendered from a copy of the settings (nothing is sent to the core)
            if (pages[i] is FiltersPage && Environment.GetEnvironmentVariable("NIB_SNAP_LAB") == "1" && Core.I.Profile is { } fp)
            {
                var (dc, pr, rs, im) = (fp.DcOn, fp.DcPredict, fp.RsOn, fp.RsImmediate);
                fp.RsImmediate = true;
                foreach (var (name, d, r) in new[] { ("devocub", true, false), ("resample", false, true) })
                {
                    (fp.DcOn, fp.DcPredict, fp.RsOn) = (d, d, r);
                    (pages[i].Content as ScrollViewer)?.ScrollToHome();  // the output-rate card is the first one
                    pages[i].Rebuild();
                    await Task.Delay(500);
                    Save(this, $"{i + 1}-{pages[i].Title}-{name}.png", Bounds.Width, Bounds.Height);
                }
                (fp.DcOn, fp.DcPredict, fp.RsOn, fp.RsImmediate) = (dc, pr, rs, im);
                pages[i].Rebuild();
            }
        }
        App.Me.Quit(stopCore: false);
    }
}
