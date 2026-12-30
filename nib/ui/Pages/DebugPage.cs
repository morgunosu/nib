using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Nib.Pages;

/// <summary>
/// Report rate as measured inside the core, right where ReadFile returns (not after IPC like most tools),
/// the cursor rate of the output-rate stage, and what the core itself costs: memory and cpu of nib-core.exe.
/// </summary>
public sealed class DebugPage : Section
{
    public override string Title => "debug";
    public override bool Live => true;

    private HzGraph graph = null!, delay = null!, jitter = null!;
    private TextBlock? percentiles;
    private TextBlock? hz, outHz, stats, pen, raw, coreInfo;
    private PenInfo? lastPen;
    private TextBlock? delayHeading;
    private readonly DispatcherTimer procTimer;
    private SelectableTextBlock? heat;
    private HeatInfo? frame;
    private long requested;
    private TimeSpan lastCpu;
    private DateTime lastCpuAt;

    public DebugPage()
    {
        procTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        procTimer.Tick += (_, _) => UpdateCore();
    }

    protected override Control Build()
    {
        lastPen = null;
        graph = new("hz", 100, Ui.Acc);
        delay = new("µs", 10, Ui.Warn);
        jitter = new("ms", 0.2, Ui.Blue);
        hz = Ui.T("   0", "big");
        stats = Ui.T("move the pen over the tablet", null);
        pen = Ui.T("", null);
        raw = Ui.T("", "dim");
        raw.TextWrapping = TextWrapping.Wrap;
        coreInfo = Ui.T("", null);

        outHz = Ui.T("", "dim");
        var hzRow = Ui.Row(hz, Ui.T("Hz", "h"), outHz);
        hzRow.Spacing = 10;
        percentiles = Ui.T("waiting for movement");
        delayHeading = Ui.H("");
        var left = Ui.Col(hzRow, graph, Ui.T("interval jitter  ·  standard deviation", "dim"), jitter,
            delayHeading, delay, percentiles, stats);
        UpdateDelayHeading();
        ToolTip.SetTip(delay, "last second, first successful cursor send per report. includes scheduling, excludes usb, game and display. duplicate or superseded positions may have no send.");
        ToolTip.SetTip(stats, "reader cost includes waiting for the engine lock after hid read. lock wait also includes thread scheduling. p99.9 is noisy below 1000 samples.");
        left.Width = 520;
        heat = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = Ui.Mono, Foreground = Ui.Fg, FontSize = 12 };
        left.Children.Add(Ui.H(OperatingSystem.IsLinux() ? "heatmap   /   tablet activity" : "heatmap   /   last foreground check"));
        left.Children.Add(heat);
        left.Children.Add(Ui.T("play a map, then alt+tab here · select text and ctrl+c", "dim"));
        if (procTimer.IsEnabled) RequestFrame();

        var autostart = Ui.Check("start nib at login (tray icon + core)", () => CoreHost.AutostartEnabled, on =>
        {
            CoreHost.SetAutostart(on);
            Core.I.Say(on ? "nib starts at login, in the tray" : "nib autostart removed");
        });
        var coreButtons = Core.I.UserStopped
            ? Ui.Row(Ui.B("start core", () => { Core.I.StartCore(); Rebuild(); }, "primary"))
            : Ui.Row(Ui.B("restart core", async () =>
            {
                await Core.I.StopCore();
                Core.I.StartCore();
            }), Ui.B("stop core", async () =>
            {
                await Core.I.StopCore();
                Rebuild();
            }, "danger"));
        var note = Ui.T("closing the window keeps nib in the tray; the core keeps running.", "dim");
        note.TextWrapping = TextWrapping.Wrap;
        coreInfo.TextWrapping = TextWrapping.Wrap;
        var right = Ui.Col(
            Ui.H("last report"), pen, raw,
            Ui.H("core"), coreInfo, autostart, coreButtons, note);

        // what sits after the core: the monitor and osu!'s own settings (read only)
        right.Children.Add(Ui.H("game"));
        var (w, h, nowHz, maxHz) = Display.Mode();
        Line(right, nowHz > 0 ? $"display {w} x {h} at {nowHz} Hz" : "display: unknown", true);
        if (maxHz > nowHz) Line(right, $"the monitor can do {maxHz} Hz at this resolution: set it in windows display settings.", false);
        var osu = OsuLocal.Check();
        if (osu.Count == 0) Line(right, "osu!stable not found (or never started)", true);
        foreach (var (text, ok) in osu) Line(right, "osu! " + text, ok);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("540,*"), ColumnSpacing = 20 };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        UpdateCore();
        return Ui.Scroll(grid);
    }

    private static void Line(Panel host, string text, bool ok)
    {
        var t = Ui.T((ok ? "ok  " : "!   ") + text, ok ? "dim" : null);
        if (!ok) t.Foreground = Ui.Warn;
        t.TextWrapping = TextWrapping.Wrap;
        host.Children.Add(t);
    }

    private void UpdateDelayHeading()
    {
        var text = OperatingSystem.IsLinux() ? "evdev read to uinput   /   p99" :
            $"hid read to {Core.I.Profile?.OutputMethod ?? "sendinput"}   /   p99";
        if (delayHeading != null && delayHeading.Text != text) delayHeading.Text = text;
    }

    public override void OnStats(StatsInfo s)
    {
        UpdateDelayHeading();
        if (hz == null) return;
        graph.Push(s.Hz);
        jitter.Push(s.Hz > 0 ? s.JitterMs : 0);
        delay.Push(s.Send99);
        percentiles!.Text = s.Sent == 0 ? "move the pen to measure latency" :
            $"p50 {s.Send50:0.0}   p95 {s.Send95:0.0}   p99 {s.Send99:0.0}" +
            (s.Wait95.HasValue && s.Sent >= 1000 ? $"   p99.9 {s.Send999:0.0}" : "") + " µs\n" +
            $"{s.Sent} / {s.Measured} pen reports sent separately   ·   last 1 s";
        hz.Text = s.Hz.ToString("0", CultureInfo.InvariantCulture).PadLeft(4);
        hz.Foreground = s.Hz < 1 ? Ui.Dim : Ui.Strong;
        stats!.Text = s.AvgMs <= 0
            ? $"move the pen over the tablet\npeak          {s.PeakHz,8:0} Hz\nreports       {s.Total,8}"
            : $"avg interval  {s.AvgMs,8:0.000} ms   ({1000 / s.AvgMs:0} Hz)\n" +
              $"min / max     {s.MinMs,8:0.000} / {s.MaxMs:0.000} ms\n" +
              $"p99           {s.P99Ms,8:0.000} ms\n" +
              $"jitter (sd)   {s.JitterMs,8:0.000} ms\n" +
              $"peak          {s.PeakHz,8:0} Hz\n" +
              $"reports       {s.Total,8}\n" +
              $"reader cost   {s.CoreAvgUs,8:0.0} us avg, {s.CoreMaxUs:0.0} us max" +
              (s.Wait95 is double w ? $"\nlock wait µs  p95 {w:0.0}  p99 {s.Wait99:0.0}" +
                  (s.Measured >= 1000 ? $"  p99.9 {s.Wait999:0.0}" : "") + $"  max {s.WaitMax:0.0}" : "");
        var p = Core.I.Profile;
        var stage = p is { DcOn: true } ? "devocub" : p is { RsOn: true } ? "resample" : null;
        outHz!.Text = stage == null ? $"{s.MoveHz:0} moves/s" : $"{s.MoveHz:0} moves/s | {s.OutHz:0} ticks/s ({stage})";
    }

    public override void OnPen(PenInfo p)
    {
        if (pen == null || p == lastPen) return;
        var previous = lastPen;
        lastPen = p;
        var t = Core.I.Tablet;
        var mm = t == null ? "" : $"   ({p.X / t.MaxX * t.WidthMm:0.00}, {p.Y / t.MaxY * t.HeightMm:0.00} mm)";
        static string TabletKeys(uint bits) => "\ntablet keys " +
            string.Join(' ', Enumerable.Range(0, 32).Where(i => ((bits >> i) & 1) == 1).Select(i => i + 1));
        var keys = p.Aux == 0 ? "" : TabletKeys(p.Aux);
        pen.Text = (!p.InRange ? "pen out of range" :
            $"x {p.X,6}  y {p.Y,6}{mm}\npressure {p.Pressure,5}   buttons {Convert.ToString(p.Buttons, 2).PadLeft(2, '0')}   eraser {(p.Eraser ? 1 : 0)}   hover {p.Hover}") + keys;
        if (previous?.RawHex == p.RawHex) return;
        int count = p.RawHex.Length / 2;
        raw!.Text = count == 0 ? "" : string.Create(count * 3 - 1, p.RawHex, static (dst, hex) =>
        {
            for (int i = 0; i < hex.Length / 2; i++)
            {
                if (i != 0) dst[3*i-1] = ' ';
                dst[3*i] = hex[2*i];
                dst[3*i+1] = hex[2*i+1];
            }
        });
    }

    public override void Poll(bool visible)
    {
        if (visible && !procTimer.IsEnabled) { RequestFrame(); procTimer.Start(); }
        else if (!visible) procTimer.Stop();
    }

    private void RequestFrame()
    {
        frame = null;
        if (heat != null) heat.SelectionStart = heat.SelectionEnd = 0;
        requested = Environment.TickCount64;
        _ = Core.I.RequestHeat();
        UpdateHeat();
    }

    public override void OnHeat(HeatInfo info)
    {
        frame = info;
        UpdateHeat();
    }

    private void UpdateHeat()
    {
        if (heat == null || heat.SelectionStart != heat.SelectionEnd) return;
        var core = Core.I;
        bool timeout = Environment.TickCount64 - requested >= 3000;
        string status = OperatingSystem.IsLinux() ? "all pen activity · no foreground check" : core.HeatStatus ?? (timeout ? "no status from core · check core version" : "waiting for game status");
        string result = frame is { } f ? $"received   {f.Cols} x {f.Rows}   {f.Total} samples   peak {f.Peak}" :
            timeout ? "heatmap request timed out" : "requesting heatmap";
        heat.Text = !core.Connected ? "core disconnected" :
            $"core {core.CoreVersion}   tablet {(core.Tablet == null ? "missing" : "connected")}   overlay {(AreaPage.HeatVisible ? "on" : "off")}\n" +
            status + "\n" + result;
    }

    public override void Detach()
    {
        base.Detach();
        procTimer.Stop();
    }

    private void UpdateCore()
    {
        if (!Visible || coreInfo == null) return;
        UpdateHeat();
        if (CoreHost.Info() is not { } info)
        {
            coreInfo.Text = Core.I.UserStopped ? "the core is stopped" : "the core is not running";
            return;
        }
        var now = DateTime.UtcNow;
        var pct = lastCpuAt == default ? 0 : (info.Cpu - lastCpu).TotalMilliseconds / (now - lastCpuAt).TotalMilliseconds / Environment.ProcessorCount * 100;
        lastCpu = info.Cpu;
        lastCpuAt = now;
        coreInfo.Text = $"nib core {Core.I.CoreVersion}   pid {info.Pid}   {info.Priority} priority\n" +
                        $"memory {info.WorkingSetMb:0.0} MB ({info.PrivateMb:0.0} MB private)   threads {info.Threads}   cpu {pct:0.00} %\n" +
                        $"{CoreHost.ExePath}";
    }
}

/// <summary>Report-rate history as solid 3px bars, newest on the right.</summary>
public sealed class HzGraph : Control
{
    private readonly double[] samples = new double[170];
    private int head;

    private readonly string unit;
    private readonly double floor;
    private readonly IBrush ink;
    public HzGraph(string unit, double floor, IBrush ink)
    {
        this.unit = unit;
        this.floor = floor;
        this.ink = ink;
        Height = 78;
        Width = 510;
    }

    public void Push(double v)
    {
        samples[head] = v;
        head = (head + 1) % samples.Length;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Ui.Bg1, new Rect(Bounds.Size));
        var max = Math.Max(floor, samples.Max() * 1.15);
        for (int i = 0; i < samples.Length; i++)
        {
            var v = samples[(head + i) % samples.Length];
            if (v <= 0) continue;
            var h = v / max * (Bounds.Height - 4);
            ctx.FillRectangle(ink, new Rect(i * 3, Bounds.Height - h, 2, h));
        }
        ctx.DrawText(new FormattedText($"{max:0.##} {unit}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Ui.Mono), 11, Ui.Dim), new Point(4, 2));
    }
}

/// <summary>The primary monitor's current mode and the highest refresh rate it offers at that resolution.</summary>
public static class Display
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct DevMode
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? device, int mode, ref DevMode dm);

    public static (int W, int H, int Hz, int MaxHz) Mode()
    {
        if (!OperatingSystem.IsWindows()) return (Core.I.Screen.W, Core.I.Screen.H, 0, 0);
        var cur = new DevMode { Size = (short)System.Runtime.InteropServices.Marshal.SizeOf<DevMode>() };
        if (!EnumDisplaySettingsW(null, -1, ref cur)) return (0, 0, 0, 0);  // ENUM_CURRENT_SETTINGS
        int max = cur.DisplayFrequency;
        var dm = new DevMode { Size = cur.Size };
        for (int i = 0; EnumDisplaySettingsW(null, i, ref dm); i++)
            if (dm.PelsWidth == cur.PelsWidth && dm.PelsHeight == cur.PelsHeight && dm.DisplayFrequency > max) max = dm.DisplayFrequency;
        return (cur.PelsWidth, cur.PelsHeight, cur.DisplayFrequency, max);
    }
}
