using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace Nib;

/// <summary>
/// What a run of the play window recorded. Landings and notes in osu px on the test clock. Fps: frames a second over
/// the whole run, FrameP99Ms: the slowest 1 % of frames; SamplerHz: how often the cursor was read.
/// </summary>
public sealed record PlayOutcome(PlaySet Set, int SampleCount, Landing[] Landings, bool Completed,
                                 double Fps, double[] Scales, Func<double, double, bool> AtEdge,
                                 double Accuracy = 1, int MaxCombo = 0, string Renderer = "", double FrameP99Ms = 0, double SamplerHz = 0,
                                 int N300 = 0, int N100 = 0, int N50 = 0, int Misses = 0, JumpAccuracy? Jumps = null,
                                 int[]? Grades = null);

/// <summary>
/// The lab's playfield, laid out like osu!stable full screen: 512 x 384 osu px, 4:3, 80 % of the height, 8 osu px below
/// the centre. It plays like osu! (<see cref="PlayJudge"/>, <see cref="PlayScene"/>): no clicking, a circle counts when
/// the cursor is on it in time. Its own window on its own thread draws as fast as it can, like osu! with an unlimited
/// frame limiter (Avalonia draws only as often as the screen refreshes): SkiaSharp on the gpu through ANGLE, else on
/// the cpu. Another thread reads the cursor a thousand times a second, so the analysis does not depend on the frames.
/// With round scales, each round runs with another tablet area (applied live in the core, restored on close).
/// </summary>
public sealed class PlayWindow
{
    private static readonly Lazy<SKTypeface> Face = new(() =>
    {
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://nib/Assets/DejaVuSansMono-Bold.ttf"));
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            using var data = SKData.CreateCopy(ms.ToArray());
            return SKTypeface.FromData(data) ?? SKTypeface.Default;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or FileNotFoundException)
        {
            return SKTypeface.Default;
        }
    });

    private readonly PlaySet set;
    private readonly Profile basis;
    private readonly TabletInfo tablet;
    private readonly double[] scales;
    private readonly TestSetup[] setups;
    private static bool busy;
    private bool Previewing => scales.Length > 0 || setups.Length > 0;
    private void CheckTablet()
    {
        if (!Core.I.Connected || !ReferenceEquals(Core.I.Tablet, tablet)) Stop();
    }
    private readonly Func<double, (double X, double Y)>? hand;
    private readonly double timeScale;
    private readonly PlayJudge judge;
    private readonly SKTypeface face;
    private readonly ScreenInfo screen;
    private readonly Area display;
    private readonly Stopwatch watch = new();
    private readonly Stopwatch real = new();
    private readonly object shotGate = new();
    private (string Path, TaskCompletionSource<bool> Done)? shot;
    private Thread? thread;
    private volatile bool stop, running;
    private bool completed;
    private int round = -1;

    // the playfield in physical screen px
    private double pxLeft, pxTop, pxScale = 1;

    public event Action<PlayOutcome>? Finished;

    public PlayWindow(PlaySet set, Profile basis, TabletInfo tablet, double[]? roundScales = null,
                      Func<double, (double X, double Y)>? simulatedHand = null, double timeScale = 1, TestSetup[]? roundSetups = null)
    {
        this.set = set;
        this.basis = basis;
        this.tablet = tablet;
        scales = roundScales ?? [];
        setups = roundSetups ?? [];
        if (Previewing && (scales.Length + setups.Length != set.RoundStart.Length || (scales.Length > 0 && setups.Length > 0)))
            throw new ArgumentException("round count mismatch");
        hand = simulatedHand;
        this.timeScale = timeScale;
        judge = new PlayJudge(set);
        face = Face.Value;
        screen = Core.I.Screen;
        display = basis.Display.Clone();
    }

    /// <summary>True from the first frame until the window closed.</summary>
    public bool IsVisible => running;

    public void Show()
    {
        if (thread != null || busy) return;
        busy = true;
        Core.I.TabletChanged += CheckTablet;
        Core.I.ConnectionChanged += CheckTablet;
        thread = new Thread(Run) { IsBackground = true, Name = "nib lab render" };
        thread.Start();
    }

    /// <summary>Ends the run early (as esc does).</summary>
    public void Stop() => stop = true;

    /// <summary>The self test: the next frame as a png (false when the window is gone).</summary>
    public Task<bool> SaveFrame(string path)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (shotGate)
        {
            if (!running) return Task.FromResult(false);
            shot = (path, done);
        }
        return done.Task;
    }

    private double Now() => watch.Elapsed.TotalMilliseconds * timeScale;

    public static Area ScaledArea(Area a, double s, TabletInfo t)
    {
        double w = Math.Min(a.W * s, t.WidthMm), h = Math.Min(a.H * s, t.HeightMm);
        return new Area
        {
            W = w,
            H = h,
            X = Math.Clamp(a.X, w / 2, t.WidthMm - w / 2),
            Y = Math.Clamp(a.Y, h / 2, t.HeightMm - h / 2),
            Rot = a.Rot,
        };
    }

    // ------------------------------------------------------------------------------------------ the render thread

    private void Run()
    {
        Sampler? sampler = null;
        ILabSurface? surface = null;
        PlayScene? scene = null;
        nint hwnd = 0;
        string? error = null, renderer = "";
        long frames = 0;
        var frameHist = new int[5001];  // frame times in 20 us steps, up to 100 ms
        PlayOutcome? outcome = null;
        try
        {
#if NIB_LINUX
            var mon=screen.Monitors.FirstOrDefault(m=>display.X>=m.X && display.X<m.X+m.W && display.Y>=m.Y && display.Y<m.Y+m.H)
                ?? screen.Monitors.First();
            int w=mon.W,h=mon.H;
            int leftPx=screen.X+mon.X, topPx=screen.Y+mon.Y;
            var linux=new LinuxLab(leftPx,topPx,w,h);
            surface=linux;
            renderer=linux.Name;
            scene=new PlayScene(judge,face,set.Title);
            scene.Layout(w,h,1);
            var (left,top,scale)=Osu.Playfield(w,h);
            (pxLeft,pxTop,pxScale)=(leftPx+left,topPx+top,scale);
#else
            Win.SetThreadDpiAwarenessContext(-4);  // per monitor v2: physical px everywhere
            var at = new Win.Point { X = (int)(screen.X + display.X), Y = (int)(screen.Y + display.Y) };
            var mi = new Win.MonitorInfo { Size = Marshal.SizeOf<Win.MonitorInfo>() };
            Win.GetMonitorInfoW(Win.MonitorFromPoint(at, 1), ref mi);
            var rect = mi.Monitor;
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            hwnd = Win.Create(this, rect.Left, rect.Top, w, h);
            surface = GlLabSurface.Create(hwnd, w, h, out var why) as ILabSurface ?? new SoftLabSurface(hwnd, w, h);
            renderer = surface.Name == "cpu" ? "cpu" : "";
            if (surface.Name == "cpu") Post(() => Core.I.Say($"lab: drawing on the cpu ({why})", Level.Warning));
            scene = new PlayScene(judge, face, set.Title);
            scene.Layout(w, h, Math.Max(1, Win.GetDpiForWindow(hwnd) / 96f));
            var (left, top, scale) = Osu.Playfield(w, h);
            (pxLeft, pxTop, pxScale) = (rect.Left + left, rect.Top + top, scale);
            Win.Show(hwnd);
#endif

            watch.Start();
            real.Start();
            int capacity = (int)(set.End / Math.Max(1, timeScale)) + 60_000;
            sampler = new Sampler(capacity, Now, hand == null ? null : t =>
            {
                var (x, y) = hand(t);
                return (pxLeft + x * pxScale, pxTop + y * pxScale);
            });
            running = true;
            int fed = 0, fpsFrames = 0;
            double fps = 0, fpsSince = 0, lastFrame = 0;
            while (!stop)
            {
#if NIB_LINUX
                if (linux.Cancelled()) { if (Program.SelfTest) Console.Error.WriteLine("lab lost focus"); break; }
#else
                Win.Pump();
#endif
                double now = Now();
                Rounds(now, scene);
                int count = sampler.Count;
                for (; fed < count; fed++)
                {
                    var p = sampler.Buf[fed];
                    judge.Feed(new TrackPoint(p.T, (p.X - pxLeft) / pxScale, (p.Y - pxTop) / pxScale));
                }
                judge.Advance(now);
                scene.Draw(surface.Canvas, now, fps, renderer);
                surface.Present();
                Shot(scene, w, h, now, fps, renderer);

                frames++;
                fpsFrames++;
                double sec = real.Elapsed.TotalSeconds, ms = sec * 1000;
                if (frames > 1) frameHist[Math.Min(frameHist.Length - 1, (int)((ms - lastFrame) / 0.02))]++;
                lastFrame = ms;
                if (sec - fpsSince >= 1)
                {
                    fps = fpsFrames / (sec - fpsSince);
                    fpsFrames = 0;
                    fpsSince = sec;
                }
                if (now >= set.End)
                {
                    completed = true;
                    break;
                }
            }
        }
        catch (Exception e)
        {
            // a bug here ends the test, never nib
            if (Program.SelfTest) Console.Error.WriteLine(e);
            error = e.Message;
        }
        finally
        {
            lock (shotGate)
            {
                running = false;
                shot?.Done.TrySetResult(false);
                shot = null;
            }
            sampler?.Dispose();
            double seconds = real.Elapsed.TotalSeconds;
            try
            {
                scene?.Dispose();
                surface?.Dispose();
            }
            catch (Exception e)
            {
                error ??= e.Message;
            }
            if (hwnd != 0) Win.Destroy(hwnd);
            if (sampler != null)
            {
                try
                {
                    outcome = Outcome(sampler, frames / Math.Max(1e-9, seconds), P99(frameHist), surface?.Name ?? "", sampler.Wakes / Math.Max(1e-9, seconds));
                }
                catch (Exception e)
                {
                    error ??= e.Message;
                }
            }
        }
        Post(async () =>
        {
            Core.I.TabletChanged -= CheckTablet;
            Core.I.ConnectionChanged -= CheckTablet;
            try
            {
                if (Previewing) await Core.I.EndPreview();
            }
            finally { busy = false; }
            if (error != null) Core.I.Say($"lab window failed: {error}", Level.Error);
            if (outcome != null) Finished?.Invoke(outcome);
        });
    }

    private static void Post(Action a) => Dispatcher.UIThread.Post(a);

    private static double P99(int[] hist)
    {
        long total = hist.Sum(v => (long)v), seen = 0;
        if (total == 0) return 0;
        for (int i = 0; i < hist.Length; i++)
        {
            seen += hist[i];
            if (seen >= total * 0.99) return (i + 1) * 0.02;
        }
        return hist.Length * 0.02;
    }

    /// <summary>Area sweep: a new round gets its area in the core and shows which size comes next.</summary>
    private void Rounds(double now, PlayScene scene)
    {
        if (!Previewing) return;
        int r = -1;
        for (int i = 0; i < set.RoundStart.Length; i++)
            if (set.RoundStart[i] <= now) r = i;
        if (r == round || r < 0) return;
        round = r;
        var p = setups.Length > 0 ? setups[r].Settings : basis.Clone();
        if (scales.Length > 0) p.Tablet = ScaledArea(basis.Tablet, scales[r], tablet);
        var a = p.Tablet;
        // The render thread owns the round clock. Do not score a round on the old area.
        watch.Stop();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try { ready.TrySetResult(!stop && ReferenceEquals(Core.I.Tablet, tablet) && await Core.I.Preview(p)); }
            catch (Exception e) { ready.TrySetException(e); }
        });
        if (!ready.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult())
            throw new IOException("round cancelled · tablet profile not confirmed");
        watch.Start();
        int first = set.Notes.FindIndex(n => n.Round == r);
        scene.Round = setups.Length > 0 ? ($"round {r + 1} / {setups.Length}", "same jumps") : (string.Create(CultureInfo.InvariantCulture, $"size {r + 1} / {scales.Length}"),
                       string.Create(CultureInfo.InvariantCulture, $"{a.W:0.0} x {a.H:0.0} mm"));
        scene.RoundUntil = first >= 0 ? set.Notes[first].T - set.Preempt : 0;
    }

    /// <summary>The self test's picture: this frame drawn again on a bitmap.</summary>
    private void Shot(PlayScene scene, int w, int h, double now, double fps, string renderer)
    {
        (string Path, TaskCompletionSource<bool> Done)? s;
        lock (shotGate)
        {
            s = shot;
            shot = null;
        }
        if (s is not { } req) return;
        try
        {
            using var bmp = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            scene.Draw(bmp.Canvas, now, fps, renderer);
            using var img = bmp.Snapshot();
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(req.Path, data.ToArray());
            req.Done.TrySetResult(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            req.Done.TrySetResult(false);
        }
    }

    private PlayOutcome Outcome(Sampler sampler, double fps, double p99, string renderer, double samplerHz)
    {
        var buf = sampler.Buf;
        int count = sampler.Count;
        // The sampler has stopped. Convert its occupied prefix in place and release the
        // full track after analysis instead of copying it into the result on the UI thread.
        for (int i = 0; i < count; i++)
            buf[i] = new TrackPoint(buf[i].T, (buf[i].X - pxLeft) / pxScale, (buf[i].Y - pxTop) / pxScale);
        var track = new ArraySegment<TrackPoint>(buf, 0, count);
        var land = Aim.Landings(set.Notes, track, null, set.Radius, set.Window, set.Objects != null ? set.Shift : null);

        // the display area in osu px: a landing on its edge is the cursor stopped by the edge, not the hand
        var s = screen;
        var d = display;
        double ex0 = (s.X + d.X - d.W / 2 - pxLeft) / pxScale, ey0 = (s.Y + d.Y - d.H / 2 - pxTop) / pxScale;
        double ex1 = ex0 + d.W / pxScale, ey1 = ey0 + d.H / pxScale;
        bool AtEdge(double x, double y) => x <= ex0 + 1 || y <= ey0 + 1 || x >= ex1 - 1 || y >= ey1 - 1;
        return new PlayOutcome(set, count, land, completed, fps, scales, AtEdge, judge.Accuracy, judge.MaxCombo, renderer, p99, samplerHz,
                               judge.N300, judge.N100, judge.N50, judge.Misses, judge.JumpScores(), setups.Length == 0 ? null : judge.Result);
    }

    private void OnKey(int vk)
    {
        if (vk == 0x1B) stop = true;  // esc; z / x and the rest do nothing here: only the aim counts
    }

    // ------------------------------------------------------------------------------------------ cursor sampling

    /// <summary>
    /// Reads the cursor on a high-resolution timer, on a 1 ms grid (a late wake shortens the next wait); keeps a sample
    /// when it moved (or every 20 ms).
    /// </summary>
    private sealed class Sampler : IDisposable
    {
        public readonly TrackPoint[] Buf;
        private volatile int count;
        private volatile bool stop;
        private long wakes;
        private readonly Thread thread;
        private readonly Func<double> now;
        private readonly Func<double, (double X, double Y)>? fake;

        public int Count => count;
        public long Wakes => Interlocked.Read(ref wakes);

        public Sampler(int capacity, Func<double> now, Func<double, (double X, double Y)>? fake)
        {
            Buf = new TrackPoint[capacity];
            this.now = now;
            this.fake = fake;
            thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "nib cursor" };
            thread.Start();
        }

        private void Loop()
        {
#if NIB_LINUX
            var xd=LinuxLab.XOpenDisplay(0);
            if (xd==0) return;
#else
            Win.SetThreadDpiAwarenessContext(-4);
            nint timer = CreateWaitableTimerExW(0, null, 2 /* high resolution */, 0x1F0003);
            bool coarse = timer == 0;
            if (coarse) timeBeginPeriod(1);
#endif
            var clock = Stopwatch.StartNew();
            double next = 1, lastX = double.NaN, lastY = double.NaN, lastT = double.MinValue;
            try
            {
                while (!stop)
                {
                    double wait = next - clock.Elapsed.TotalMilliseconds;
#if NIB_LINUX
                    if(wait>0) Thread.Sleep(1);
#else
                    if (coarse) Thread.Sleep(1);
                    else if (wait > 0.02)
                    {
                        long due = -(long)(wait * 10_000);  // 100 ns units, relative
                        SetWaitableTimer(timer, ref due, 0, 0, 0, false);
                        WaitForSingleObject(timer, 20);
                    }
#endif
                    next = Math.Max(next + 1, clock.Elapsed.TotalMilliseconds + 0.2);
                    Interlocked.Increment(ref wakes);
                    double t = now(), x, y;
                    if (fake != null) (x, y) = fake(t);
                    else
                    {
#if NIB_LINUX
                        if (!LinuxLab.Position(xd,out x,out y)) continue;
#else
                        if (!GetCursorPos(out var p)) continue;
                        x = p.X;
                        y = p.Y;
#endif
                    }
                    if (x == lastX && y == lastY && t - lastT < 20) continue;
                    int i = count;
                    if (i >= Buf.Length) break;
                    Buf[i] = new TrackPoint(t, x, y);
                    count = i + 1;
                    (lastX, lastY, lastT) = (x, y, t);
                }
            }
            finally
            {
#if NIB_LINUX
                LinuxLab.XCloseDisplay(xd);
#else
                if (timer != 0) CloseHandle(timer);
                if (coarse) timeEndPeriod(1);
#endif
            }
        }

        public void Dispose()
        {
            stop = true;
            thread.Join(200);
        }

        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Win.Point p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(nint timer, ref long due, int period, nint routine, nint arg, bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint ms);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
    }

    // ------------------------------------------------------------------------------------------ the win32 window

    /// <summary>A borderless topmost window over one monitor, on the render thread; a white dot as the hardware cursor.</summary>
    private static unsafe class Win
    {
        private const string Class = "nib-lab";
        private static bool registered;
        private static nint dot;
        [ThreadStatic] private static PlayWindow? owner;

        [StructLayout(LayoutKind.Sequential)]
        public struct Point
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MonitorInfo
        {
            public int Size;
            public Rect Monitor, Work;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg
        {
            public nint Hwnd;
            public uint Message;
            public nint WParam, LParam;
            public uint Time;
            public Point Pt;
            public uint Private;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WndClassEx
        {
            public uint Size, Style;
            public nint WndProc;
            public int ClsExtra, WndExtra;
            public nint Instance, Icon, Cursor, Background, MenuName, ClassName, IconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo
        {
            public int IsIcon, HotX, HotY;
            public nint Mask, Color;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public int Size, Width, Height;
            public short Planes, BitCount;
            public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        }

        public static nint Create(PlayWindow w, int x, int y, int width, int height)
        {
            nint instance = GetModuleHandleW(0);
            if (!registered)
            {
                fixed (char* name = Class)
                {
                    var wc = new WndClassEx
                    {
                        Size = (uint)sizeof(WndClassEx),
                        WndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc,
                        Instance = instance,
                        ClassName = (nint)name,
                    };
                    if (RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* already there */)
                        throw new InvalidOperationException("could not register the lab window");
                }
                registered = true;
            }
            if (dot == 0) dot = DotCursor();
            owner = w;
            nint hwnd = CreateWindowExW(0x8 /* topmost */ | 0x40000 /* taskbar */, Class, "nib lab", 0x80000000 /* popup */,
                                        x, y, width, height, 0, 0, instance, 0);
            if (hwnd == 0) throw new InvalidOperationException("could not open the lab window");
            return hwnd;
        }

        public static void Show(nint hwnd)
        {
            ShowWindow(hwnd, 1);
            SetForegroundWindow(hwnd);
            SetFocus(hwnd);
            SetCursor(dot);
        }

        public static void Destroy(nint hwnd)
        {
            DestroyWindow(hwnd);
            Pump();
            owner = null;
        }

        public static void Pump()
        {
            while (PeekMessageW(out var m, 0, 0, 0, 1))
            {
                TranslateMessage(ref m);
                DispatchMessageW(ref m);
            }
        }

        [UnmanagedCallersOnly]
        private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
        {
            switch (msg)
            {
                case 0x0020 when (lParam & 0xFFFF) == 1:  // WM_SETCURSOR over the client area
                    SetCursor(dot);
                    return 1;
                case 0x0100:  // WM_KEYDOWN
                case 0x0104:  // WM_SYSKEYDOWN
                    owner?.OnKey((int)wParam);
                    return 0;
                case 0x0010:  // WM_CLOSE: the render loop ends, then the window goes
                    owner?.OnKey(0x1B);
                    return 0;
                case 0x0014:  // WM_ERASEBKGND: every frame paints all of it
                    return 1;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        /// <summary>A white dot as the system cursor (a hardware cursor: no frame of latency), like most osu! skins.</summary>
        private static nint DotCursor()
        {
            const int size = 48;
            var bi = new BitmapInfoHeader { Size = sizeof(BitmapInfoHeader), Width = size, Height = -size, Planes = 1, BitCount = 32 };
            nint screenDc = GetDC(0);
            nint color = CreateDIBSection(screenDc, ref bi, 0, out nint bits, 0, 0);
            ReleaseDC(0, screenDc);
            if (color == 0) return LoadCursorW(0, 32512);
            var px = (uint*)bits;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double d = Math.Sqrt(Math.Pow(x + 0.5 - size / 2.0, 2) + Math.Pow(y + 0.5 - size / 2.0, 2));
                    double core = Math.Clamp(10.5 - d, 0, 1), glow = d < 17 ? 0.22 * (1 - Math.Max(0, d - 10) / 7) : 0;
                    uint a = (uint)(Math.Max(core, glow) * 255);
                    px[y * size + x] = a << 24 | a << 16 | a << 8 | a;  // premultiplied white
                }
            var maskBits = new byte[size * size / 8];
            nint mask;
            fixed (byte* m = maskBits) mask = CreateBitmap(size, size, 1, 1, (nint)m);
            var ii = new IconInfo { IsIcon = 0, HotX = size / 2, HotY = size / 2, Mask = mask, Color = color };
            nint cursor = CreateIconIndirect(ref ii);
            DeleteObject(color);
            DeleteObject(mask);
            return cursor != 0 ? cursor : LoadCursorW(0, 32512);
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern nint CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
        [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
        [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
        [DllImport("user32.dll")] private static extern nint SetFocus(nint hwnd);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
        [DllImport("user32.dll")] private static extern bool PeekMessageW(out Msg m, nint hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg m);
        [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Msg m);
        [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
        [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint name);
        [DllImport("user32.dll")] private static extern nint CreateIconIndirect(ref IconInfo info);
        [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
        [DllImport("user32.dll")] public static extern nint MonitorFromPoint(Point p, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
        [DllImport("user32.dll")] public static extern nint SetThreadDpiAwarenessContext(nint context);
        [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader bi, uint usage, out nint bits, nint section, uint offset);
        [DllImport("gdi32.dll")] private static extern nint CreateBitmap(int w, int h, uint planes, uint bitCount, nint bits);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
        [DllImport("kernel32.dll")] private static extern nint GetModuleHandleW(nint name);
    }
}
