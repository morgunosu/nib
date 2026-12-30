using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Nib.Controls;

namespace Nib.Pages;

public sealed class AreaPage : Section
{
    public override string Title => "area";
    public override bool Live => true;

    private AreaCanvas? tabletCanvas, displayCanvas;
    private TextBlock? penRead, mappedRead;
    private PenInfo? latest;
    private void RefreshPoint()
    {
        if (latest != null) DrawPoint(latest);
    }
    private TabletInfo? tablet;
    private TextBlock? heatText, chain;
    private static bool showHeat = true;
    internal static bool HeatVisible => showHeat;
    private bool focused;
    private HeatInfo? session;
    private Action? dismissFit;
    // Gameplay and a focused Area window are mutually exclusive. Refresh on
    // return (also in Light UI), never in response to desktop pen movement.
    private readonly Avalonia.Threading.DispatcherTimer retryHeat = new() { Interval = TimeSpan.FromMilliseconds(750) };

    public AreaPage()
    {
        retryHeat.Tick += (_, _) =>
        {
            retryHeat.Stop();
            if (focused && showHeat && tabletCanvas != null) _ = Core.I.RequestHeat();
        };
    }

    private void RefreshHeat(bool reset = false)
    {
        retryHeat.Stop();
        if (!reset && (!focused || !showHeat || tabletCanvas == null)) return;
        _ = Core.I.RequestHeat(reset: reset);
        if (focused && Core.I.Connected) retryHeat.Start();
    }

    public override void Poll(bool visible)
    {
        if (chain != null && Core.I.Profile is { } p) chain.Text = Tuning.Chain(p);
        if (focused == visible) return;
        focused = visible;
        RefreshHeat();
    }

    private void ClearHeat()
    {
        retryHeat.Stop();
        session = null;
        dismissFit?.Invoke();
        tabletCanvas?.SetHeat(null);
        if (heatText != null) heatText.Text = "";
    }

    private void ResetHeat()
    {
        ClearHeat();
        RefreshHeat(reset: true);
    }

    public override void ReleaseHidden()
    {
        if (Visible) return;
        ClearHeat();
        dismissFit = null;
        tabletCanvas = displayCanvas = null;
        chain = heatText = mappedRead = penRead = null;
        base.ReleaseHidden();
    }

    public override void Detach()
    {
        base.Detach();
        ClearHeat();
    }

    protected override Control Build()
    {
        var p = Core.I.Profile;
        tablet = Core.I.Tablet;
        ClearHeat();
        dismissFit = null;
        tabletCanvas = displayCanvas = null;
        latest = null;
        heatText = null;
        if (p == null || tablet == null) return NoTablet();

        var t = tablet;
        var scr = Core.I.Screen;
        var root = new DockPanel();

        // ---------------------------------------------------------- import banner on first run
        if (!Core.I.ProfileSaved && OtdImport.Find(t.Name, p) is { } found)
        {
            var banner = Ui.Col(
                Ui.T("found your OpenTabletDriver settings for this tablet", "h"),
                Ui.T(found.Summary, null),
                Ui.Row(Ui.B("import", () =>
                {
                    Core.I.Use(found.Profile);
                    Core.I.Say(found.NotImported.Count == 0 ? "imported from OpenTabletDriver (not saved yet)"
                        : "imported; skipped: " + string.Join(", ", found.NotImported), found.NotImported.Count == 0 ? Level.Info : Level.Warning);
                }, "primary"), Ui.T("then save", "dim")));
            banner.Margin = new Thickness(0, 0, 0, 8);
            var import = Ui.Panel(banner, 12);
            DockPanel.SetDock(import, Dock.Top);
            root.Children.Add(import);
        }

        // ---------------------------------------------------------- tablet
        // Share the header, drawing and control rows. Only the drawing row stretches.
        // Wrapping monitor buttons or heat details should keep both surfaces aligned.
        var pair = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12,
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 8
        };
        void Place(Control child, int column, int row)
        {
            Grid.SetColumn(child, column);
            Grid.SetRow(child, row);
            child.Margin = new Thickness(12, row == 0 ? 12 : 0, 12, row == 3 ? 12 : 0);
            pair.Children.Add(child);
        }
        for (int column = 0; column < 2; column++)
        {
            var panel = new Border { Background = Ui.Bg1 };
            Grid.SetColumn(panel, column);
            Grid.SetRowSpan(panel, 4);
            pair.Children.Add(panel);
        }
        var input = Ui.Col();
        var output = Ui.Col();
        Place(input, 0, 2);
        Place(output, 1, 2);
        root.Children.Add(pair);
        static Control TitleRow(string label, string info, IBrush ink, TextBlock live)
        {
            var title = Ui.H(label);
            title.Margin = default;
            title.Foreground = ink;
            var text = Ui.T(info, "dim");
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(live, 2);
            head.Children.AddRange([title, text, live]);
            return head;
        }
        static Control Fields(params (string Name, TextBox Field)[] items)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 6 };
            for (int i = 0; i < items.Length; ++i)
            {
                var (name, field) = items[i];
                field.Width = double.NaN;
                var c = Ui.Col(Ui.T(name, "dim"), field);
                c.Spacing = 4;
                Grid.SetColumn(c, i);
                g.Children.Add(c);
            }
            return g;
        }
        penRead = Ui.T("pen     —");
        mappedRead = Ui.T("mapped  —");
        Place(TitleRow("tablet", $"{t.WidthMm:0.#} × {t.HeightMm:0.#} mm", Ui.Acc, penRead), 0, 0);
        Place(TitleRow("desktop", $"{scr.W} × {scr.H} px", Ui.Warn, mappedRead), 1, 0);
        tabletCanvas = new AreaCanvas
        {
            SurfaceWidth = t.WidthMm,
            SurfaceHeight = t.HeightMm,
            Area = p.Tablet,
            Clamp = true,
        };

        TextBox tw = null!, th = null!, tx = null!, ty = null!, tr = null!;
        void TabletChanged(bool fromW = false, bool fromH = false)
        {
            dismissFit?.Invoke();
            var ratio = p.Display.H / Math.Max(1, p.Display.W);
            if (p.Lock && (fromW || fromH))
            {
                p.Tablet.W = Math.Min(Math.Min(fromW ? p.Tablet.W : p.Tablet.H / ratio, t.WidthMm), t.HeightMm / ratio);
                p.Tablet.H = p.Tablet.W * ratio;
            }
            p.Tablet.W = Math.Min(p.Tablet.W, t.WidthMm);
            p.Tablet.H = Math.Min(p.Tablet.H, t.HeightMm);
            p.Tablet.X = Math.Clamp(p.Tablet.X, p.Tablet.W / 2, t.WidthMm - p.Tablet.W / 2);
            p.Tablet.Y = Math.Clamp(p.Tablet.Y, p.Tablet.H / 2, t.HeightMm - p.Tablet.H / 2);
            foreach (var b in new[] { tw, th, tx, ty, tr }) Ui.Reload(b);
            tabletCanvas.InvalidateVisual();
            RefreshPoint();
            Core.I.Changed();
        }
        tabletCanvas.AreaMoved += () => { dismissFit?.Invoke(); Ui.Reload(tx); Ui.Reload(ty); RefreshPoint(); Core.I.Changed(); };

        tw = Ui.Num(() => p.Tablet.W, v => { p.Tablet.W = Math.Max(1, v); TabletChanged(fromW: true); }, 1);
        th = Ui.Num(() => p.Tablet.H, v => { p.Tablet.H = Math.Max(1, v); TabletChanged(fromH: true); }, 1);
        tx = Ui.Num(() => p.Tablet.X, v => { p.Tablet.X = v; TabletChanged(); }, 1);
        ty = Ui.Num(() => p.Tablet.Y, v => { p.Tablet.Y = v; TabletChanged(); }, 1);
        tr = Ui.Num(() => p.Tablet.Rot, v => { p.Tablet.Rot = ((v % 360) + 360) % 360; TabletChanged(); }, 90, "0.#", 70);

        Place(tabletCanvas.WithMarker(), 0, 1);
        input.Children.Add(Fields(("width", tw), ("height", th), ("center x", tx), ("center y", ty)));
        input.Children.Add(Ui.Row(Ui.T("rot", "dim"), tr,
            Ui.B("+180°", () => { p.Tablet.Rot = (p.Tablet.Rot + 180) % 360; TabletChanged(); }),
            Ui.B("full", () => { p.Lock = false; p.Tablet.W = t.WidthMm; p.Tablet.H = t.HeightMm; p.Tablet.X = t.WidthMm / 2; p.Tablet.Y = t.HeightMm / 2; TabletChanged(); Rebuild(); }),
            Ui.B("center", () => { p.Tablet.X = t.WidthMm / 2; p.Tablet.Y = t.HeightMm / 2; TabletChanged(); })));
        input.Children.Add(Ui.Row(
            Ui.B("−5%", () => { p.Tablet.W = Math.Max(1, p.Tablet.W * 0.95); p.Tablet.H = Math.Max(1, p.Tablet.H * 0.95); TabletChanged(fromW: p.Lock); }),
            Ui.B("+5%", () => { p.Tablet.W *= 1.05; p.Tablet.H *= 1.05; TabletChanged(fromW: p.Lock); }),
            Ui.Check("lock ratio", () => p.Lock, v => { p.Lock = v; TabletChanged(fromW: v); })));
        var switches = Ui.Row(
            Ui.Check("clip", () => p.Clip, v => { p.Clip = v; RefreshPoint(); Core.I.Changed(); }),
            Ui.Check("ignore outside", () => p.Limit, v => { p.Limit = v; RefreshPoint(); Core.I.Changed(); }));
        ToolTip.SetTip(switches, "clip keeps the cursor inside the display area. ignore outside drops moves beyond the tablet area.");

        // ---------------------------------------------------------- where you actually play
        heatText = Ui.T("", "dim");
        heatText.TextWrapping = TextWrapping.Wrap;
        var canvas = tabletCanvas;
        var message = Ui.T("");
        message.Foreground = Ui.Warn;
        message.TextWrapping = TextWrapping.Wrap;
        var key = Ui.T("cyan: used   grey: ignored   corners: 95%");
        key.Foreground = AreaCanvas.FitInk;
        key.TextWrapping = TextWrapping.Wrap;
        ToolTip.SetTip(key, "snapshot at fit time · corners show the middle 95% on each axis · amber dashes show the suggested area");
        var fitPanel = Ui.Col();
        fitPanel.IsVisible = false;
        var fit = Ui.B("fit position", () => { });
        fit.IsVisible = showHeat;
        ToolTip.SetTip(fit, "preview center and rotation from your movement patch. reset before a session or calibrate with wide oval loops.");
        int generation = 0;
        bool rotation = true;
        Action? recalc = null;
        dismissFit = () =>
        {
            generation++;
            recalc = null;
            fitPanel.IsVisible = false;
            canvas.Suggested = null;
            canvas.ClearFit();
        };
        var apply = Ui.B("apply", () =>
        {
            if (canvas.Suggested is not { } next || Core.I.Profile != p || Core.I.Tablet != t) return;
            (p.Tablet.X, p.Tablet.Y, p.Tablet.Rot) = (next.X, next.Y, next.Rot);
            TabletChanged();
            Core.I.Say("area applied · save to keep it");
        }, "primary");
        void Preview(long[] xs, long[] ys, double period, bool[] mask, byte[] levels, bool[][]? halves = null)
        {
            recalc = () =>
            {
                var (area, text) = AreaPlacement.Fit(p.Tablet, t.WidthMm, t.HeightMm, xs, ys, period, rotation ? mask : null, halves);
                canvas.Suggested = area;
                apply.IsVisible = area != null;
                message.Text = text;
                canvas.InvalidateVisual();
            };
            recalc();
            canvas.ShowFit(xs, ys, mask, levels);
            key.IsVisible = canvas.ShowingFit;
            fitPanel.IsVisible = true;
        }
        var calibrate = Ui.B("calibrate", () => { });
        ToolTip.SetTip(calibrate, "after 2 s, draw wide oval loops for 4 s along your natural horizontal axis.");
        calibrate.Click += async (_, _) =>
        {
            int run = ++generation;
            recalc = null;
            bool Current() => run == generation && Visible && canvas == tabletCanvas && Core.I.Tablet == t;
            calibrate.IsEnabled = false;
            apply.IsVisible = false;
            canvas.Suggested = null;
            canvas.ClearFit();
            key.IsVisible = false;
            try
            {
                message.Text = "relax your hand · start in 2 s";
                await Task.Delay(2000);
                if (!Current()) return;
                message.Text = "draw wide ovals for 4 s · ignore the cursor";
                var frames = await Core.I.RecordPen();
                if (!Current()) return;
                long[] xs = new long[(int)Math.Ceiling(t.WidthMm)], ys = new long[(int)Math.Ceiling(t.HeightMm)];
                var mask = new bool[xs.Length * ys.Length];
                bool[][] halves = [new bool[mask.Length], new bool[mask.Length]];
                double active = 0, last = -1;
                int n = 0;
                foreach (var frame in frames)
                {
                    var part = frame.Split(' ');
                    if (part.Length < 3) continue;
                    double ms = double.Parse(part[0], System.Globalization.CultureInfo.InvariantCulture);
                    double px = double.Parse(part[1], System.Globalization.CultureInfo.InvariantCulture);
                    double py = double.Parse(part[2], System.Globalization.CultureInfo.InvariantCulture);
                    if (!AreaPlacement.Inside(p.Tablet, px, py)) { last = -1; continue; }
                    int x = Math.Min(xs.Length-1,(int)(px*xs.Length/t.WidthMm));
                    int y = Math.Min(ys.Length-1,(int)(py*ys.Length/t.HeightMm));
                    if ((uint)x >= xs.Length || (uint)y >= ys.Length) continue;
                    if (part.Length >= 16 && part[15] == "1") last = -1;
                    if (last >= 0 && ms-last is > 0 and < 30) active += ms-last;
                    last = ms;
                    mask[y*xs.Length+x] = true;
                    halves[ms < 2000 ? 0 : 1][y*xs.Length+x] = true;
                    xs[x]++;
                    ys[y]++;
                    n++;
                }
                Preview(xs, ys, active / Math.Max(1,n), mask, [], halves);
            }
            catch (Exception ex) { if (Current()) message.Text = ex is TimeoutException ? "core not responding" : ex.Message; }
            finally
            {
                calibrate.IsEnabled = true;
                if (run == generation && !Current()) fitPanel.IsVisible = false;
            }
        };
        fitPanel.Children.Add(key);
        fitPanel.Children.Add(message);
        var angle = Ui.Check("rotation", () => rotation, v => { rotation = v; recalc?.Invoke(); });
        ToolTip.SetTip(angle, "estimate within ±30°. a diagonal map can bias the angle. compare with calibrate or lab before saving.");
        fitPanel.Children.Add(new WrapPanel { Children = { apply, calibrate, Ui.B("cancel", () => dismissFit?.Invoke()), angle } });
        fit.Click += (_, _) =>
        {
            if (!calibrate.IsEnabled) return;
            if (session == null) Preview([], [], Core.I.ReportMs, [], []);
            else
            {
                var (xs,ys,mask) = AreaPlacement.Active(p.Tablet, session, t.WidthMm, t.HeightMm);
                Preview(xs, ys, session.Period(Core.I.ReportMs), mask, session.Levels);
            }
        };
        var heatRow = new WrapPanel();
        ToolTip.SetTip(heatRow, OperatingSystem.IsLinux() ? "heatmap and drift include all pen activity since reset" : "heatmap and drift use only foreground gameplay · stable window title or lazer runtime log");
        var resetHeat = Ui.B("reset", ResetHeat);
        resetHeat.Margin = new Thickness(12, 0, 0, 0);
        heatRow.Children.AddRange([
            Ui.Check(OperatingSystem.IsLinux() ? "pen heat + drift" : "osu! heat + drift", () => showHeat, v =>
            {
                showHeat = fit.IsVisible = v;
                if (!v) ClearHeat();
                else RefreshHeat();
            }),
            resetHeat, fit]);
        fit.Margin = new Thickness(6,0,0,0);
        Place(Ui.Col(heatRow, heatText), 0, 3);
        RefreshHeat();

        displayCanvas = new AreaCanvas
        {
            SurfaceWidth = Math.Max(1, scr.W),
            SurfaceHeight = Math.Max(1, scr.H),
            Area = p.Display,
            Unit = "px",
            Clamp = true,
        };
        for (int i = 0; i < scr.Monitors.Count; i++)
        {
            var m = scr.Monitors[i];
            displayCanvas.SubRects.Add((new Rect(m.X, m.Y, m.W, m.H), $"{i + 1}{(m.Primary ? "*" : "")}  {m.W}x{m.H}"));
        }

        TextBox dw = null!, dh = null!, dx = null!, dy = null!;
        void DisplayChanged()
        {
            p.Display.W = Math.Min(Math.Max(1, scr.W), p.Display.W);
            p.Display.H = Math.Min(Math.Max(1, scr.H), p.Display.H);
            p.Display.X = Math.Clamp(p.Display.X, p.Display.W / 2, Math.Max(1, scr.W) - p.Display.W / 2);
            p.Display.Y = Math.Clamp(p.Display.Y, p.Display.H / 2, Math.Max(1, scr.H) - p.Display.H / 2);
            if (p.Lock) TabletChanged(fromW: true);
            foreach (var b in new[] { dw, dh, dx, dy, th }) Ui.Reload(b);
            displayCanvas.InvalidateVisual();
            tabletCanvas.InvalidateVisual();
            RefreshPoint();
            Core.I.Changed();
        }
        displayCanvas.AreaMoved += () => { Ui.Reload(dx); Ui.Reload(dy); RefreshPoint(); Core.I.Changed(); };

        dw = Ui.Num(() => p.Display.W, v => { p.Display.W = Math.Max(1, v); DisplayChanged(); }, 10, "0");
        dh = Ui.Num(() => p.Display.H, v => { p.Display.H = Math.Max(1, v); DisplayChanged(); }, 10, "0");
        dx = Ui.Num(() => p.Display.X, v => { p.Display.X = v; DisplayChanged(); }, 10, "0");
        dy = Ui.Num(() => p.Display.Y, v => { p.Display.Y = v; DisplayChanged(); }, 10, "0");
        Place(displayCanvas.WithMarker(), 1, 1);
        ToolTip.SetTip(mappedRead, "tablet position projected to the desktop before filters, including rotation and clip.");
        output.Children.Add(Fields(("width", dw), ("height", dh), ("center x", dx), ("center y", dy)));

        var buttons = new WrapPanel();
        buttons.Children.Add(Ui.B("desktop", () =>
        {
            p.Display.W = scr.W; p.Display.H = scr.H; p.Display.X = scr.W / 2.0; p.Display.Y = scr.H / 2.0;
            DisplayChanged();
        }));
        for (int i = 0; i < scr.Monitors.Count; i++)
        {
            var m = scr.Monitors[i];
            if (scr.Monitors.Count == 1 && m.X == 0 && m.Y == 0 && m.W == scr.W && m.H == scr.H) continue;
            buttons.Children.Add(Ui.B($"screen {i + 1}", () =>
            {
                p.Display.W = m.W; p.Display.H = m.H; p.Display.X = m.X + m.W / 2.0; p.Display.Y = m.Y + m.H / 2.0;
                DisplayChanged();
            }));
        }
        buttons.Children.Add(Ui.B("screen ratio", () =>
        {
            p.Tablet.W = Math.Min(t.WidthMm, Math.Min(p.Tablet.W, t.HeightMm * p.Display.W / p.Display.H));
            p.Tablet.H = p.Tablet.W * p.Display.H / p.Display.W;
            TabletChanged();
        }));
        foreach (Control b in buttons.Children) b.Margin = new Thickness(0, 0, 6, 0);
        output.Children.Add(buttons);
        output.Children.Add(switches);
        chain = Ui.T(Tuning.Chain(p));
        chain.TextWrapping = TextWrapping.Wrap;
        var hint = Ui.T("drag to move · shift locks axis · ctrl snaps", "dim");
        hint.TextWrapping = TextWrapping.Wrap;
        var help = Ui.Col(chain, hint);
        fitPanel.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) help.IsVisible = !fitPanel.IsVisible;
        };
        Place(Ui.Col(help, fitPanel), 1, 3);
        var scroll = Ui.Scroll(root);
        scroll.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        return scroll;
    }

    public override void OnHeat(HeatInfo heat)
    {
        if (tabletCanvas == null || heatText == null || !showHeat) return;
        retryHeat.Stop();
        session = heat;
        tabletCanvas.SetHeat(heat);
        heatText.Text = Describe(heat, Core.I.Profile, Core.I.Tablet);
    }

    /// <summary>The middle 95 % of where the pen was, per axis, compared with the configured area; plus how far the hand wandered.</summary>
    public static string Describe(HeatInfo heat, Profile? p, TabletInfo? t)
    {
        if (heat.Total == 0) return OperatingSystem.IsLinux() ? "waiting for pen input" : "waiting for osu! gameplay";
        double duration = heat.Total * heat.Period(Core.I.ReportMs);
        if (duration < 2000 || heat.ColSum.Length == 0 || heat.RowSum.Length == 0)
            return OperatingSystem.IsLinux() ? "collecting pen movement" : "collecting osu! movement";

        var (x0, x1) = AreaPlacement.Middle95(heat.ColSum);
        var (y0, y1) = AreaPlacement.Middle95(heat.RowSum);
        double usedW = (x1-x0+1)*(t?.WidthMm ?? heat.Cols)/heat.ColSum.Length;
        double usedH = (y1-y0+1)*(t?.HeightMm ?? heat.Rows)/heat.RowSum.Length;
        var minutes = duration / 60000.0;
        var text = $"~{minutes:0.#} min {(OperatingSystem.IsLinux() ? "of pen input" : "in osu!")}: 95 % within {usedW:0} x {usedH:0} mm";

        if (p != null && (p.Tablet.Rot % 90) == 0)
        {
            bool sideways = (p.Tablet.Rot % 180) != 0;
            double areaW = sideways ? p.Tablet.H : p.Tablet.W, areaH = sideways ? p.Tablet.W : p.Tablet.H;
            text += $", {usedW / areaW * 100:0} % x {usedH / areaH * 100:0} % of your area";
        }
        text += ".";

        var trail = heat.Trail.Where(c => c.N >= 30).ToList();
        if (trail.Count >= 6)
        {
            int k = Math.Min(3, trail.Count / 2);
            double ax = trail.Take(k).Average(c => c.X), ay = trail.Take(k).Average(c => c.Y);
            double bx = trail.TakeLast(k).Average(c => c.X), by = trail.TakeLast(k).Average(c => c.Y);
            double drift = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            text += $" hand drift {drift:0.0} mm" +
                    (drift >= 0.5 ? $" ({(bx - ax >= 0 ? "right" : "left")} {Math.Abs(bx - ax):0.0}, {(by - ay >= 0 ? "down" : "up")} {Math.Abs(by - ay):0.0})" : "") +
                    $" in {trail.Count * 10 / 60.0:0.#} min.";
        }
        return text;
    }

    public override void OnPen(PenInfo pen)
    {
        // Editing the mapping calls DrawPoint directly, even for a stationary pen.
        if (latest is { } prev && pen.InRange == prev.InRange &&
            (!pen.InRange || (prev.X == pen.X && prev.Y == pen.Y &&
                (prev.Pressure > 0) == (pen.Pressure > 0)))) return;
        DrawPoint(pen);
    }

    private void DrawPoint(PenInfo pen)
    {
        if (tabletCanvas == null || displayCanvas == null || tablet == null || Core.I.Profile is not { } profile) return;
        latest = pen;
        Point? tabletPoint = null, desktopPoint = null;
        string input = "pen     —", output = "mapped  —";
        if (pen.InRange)
        {
            var pos = new Point(pen.X / tablet.MaxX * tablet.WidthMm, pen.Y / tablet.MaxY * tablet.HeightMm);
            tabletPoint = pos;
            input = $"pen     {pos.X:0.0} × {pos.Y:0.0} mm";
            if (Tuning.Map(profile, pos.X, pos.Y) is { } m)
            {
                desktopPoint = new Point(m.X, m.Y);
                output = $"mapped  {m.X:0} × {m.Y:0} px";
            }
            else output = "outside active area";
        }
        if (penRead!.Text != input) penRead.Text = input;
        if (mappedRead!.Text != output) mappedRead.Text = output;
        tabletCanvas.SetPen(tabletPoint, pen.Pressure > 0);
        displayCanvas.SetPen(desktopPoint, pen.Pressure > 0);
    }
}
