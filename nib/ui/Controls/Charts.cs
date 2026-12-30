using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nib.Controls;

/// <summary>
/// Plays per day, a column per week (monday on top) like a contribution calendar: as many weeks as fit, a year at
/// most, today in the last column. Brighter = more plays. A day with plays is picked with a click.
/// </summary>
public sealed class DayCalendar : Control
{
    public static readonly IBrush[] Levels = [Ui.Bg2, Palette.Ink("#2f5224","#bdd7ff"), Palette.Ink("#4a7d37","#82b3fc"), Palette.Ink("#68aa4a","#4487e9"), Ui.Acc];
    private static readonly IPen SelectedPen = new Pen(Ui.Strong, 2);
    private static readonly IPen HoverPen = new Pen(Ui.Fg, 2);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double LabelW = 34, Head = 18, Gap = 3;

    private readonly IReadOnlyDictionary<DateTime, int> plays;
    private readonly DateTime today;
    private readonly int max;
    private DateTime? selected, hover;

    /// <summary>A day with plays was clicked.</summary>
    public event Action<DateTime>? Picked;
    /// <summary>The pointer is over a day (null: over none).</summary>
    public event Action<DateTime?>? Hovered;

    public DayCalendar(IReadOnlyDictionary<DateTime, int> plays, DateTime today)
    {
        this.plays = plays;
        this.today = today.Date;
        max = Math.Max(1, plays.Count == 0 ? 1 : plays.Values.Max());
        Cursor = new Cursor(StandardCursorType.Hand);
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    public DateTime? Selected
    {
        get => selected;
        set
        {
            selected = value;
            InvalidateVisual();
        }
    }

    /// <summary>0 for no plays, 1..4 by the share of the busiest day.</summary>
    public static int Level(int n, int max) => n <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(4.0 * n / Math.Max(1, max)), 1, 4);

    private static double Pitch(double width) => Math.Clamp(Math.Floor((width - LabelW) / 53), 13, 20);
    private static int Weeks(double width) => (int)Math.Clamp(Math.Floor((width - LabelW + Gap) / Pitch(width)), 1, 53);
    private static DateTime Monday(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
    private DateTime FirstDay(double width) => Monday(today).AddDays(-7 * (Weeks(width) - 1));

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsFinite(available.Width) ? available.Width : 900;
        return new Size(w, Head + 7 * Pitch(w));
    }

    private Rect? Cell(DateTime d)
    {
        double p = Pitch(Bounds.Width);
        int k = (int)(d.Date - FirstDay(Bounds.Width)).TotalDays;
        if (k < 0 || d.Date > today) return null;
        return new Rect(LabelW + k / 7 * p, Head + k % 7 * p, p - Gap, p - Gap);
    }

    private DateTime? DayAt(Point pt)
    {
        double p = Pitch(Bounds.Width);
        if (pt.X < LabelW || pt.Y < Head) return null;
        int w = (int)Math.Floor((pt.X - LabelW) / p), r = (int)Math.Floor((pt.Y - Head) / p);
        if (w < 0 || w >= Weeks(Bounds.Width) || r < 0 || r > 6) return null;
        var d = FirstDay(Bounds.Width).AddDays(7 * w + r);
        return d > today ? null : d;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var d = DayAt(e.GetPosition(this));
        if (d == hover) return;
        hover = d;
        Hovered?.Invoke(d);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        hover = null;
        Hovered?.Invoke(null);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (DayAt(e.GetPosition(this)) is { } d && plays.GetValueOrDefault(d) > 0) Picked?.Invoke(d);
    }

    public override void Render(DrawingContext ctx)
    {
        try
        {
            ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));  // the gaps answer the pointer too
            double p = Pitch(Bounds.Width), cell = p - Gap;
            int weeks = Weeks(Bounds.Width);
            var first = FirstDay(Bounds.Width);
            foreach (var (row, name) in new[] { (0, "mon"), (2, "wed"), (4, "fri"), (6, "sun") })
                Chart.Text(ctx, name, 0, Head + row * p + cell / 2, Ui.Dim, -1, 0);

            // a month's name over the week that holds its 1st; the first column names the month it shows
            var months = new List<(int Week, DateTime Month)> { (0, first.AddDays(6)) };
            for (int w = 1; w < weeks; w++)
                for (int k = 0; k < 7; k++)
                    if (first.AddDays(7 * w + k).Day == 1)
                    {
                        months.Add((w, first.AddDays(7 * w + k)));
                        break;
                    }
            if (months.Count > 1 && months[1].Week < 3) months.RemoveAt(0);
            foreach (var (w, m) in months)
                Chart.Text(ctx, m.ToString(m.Month == 1 ? "MMM yyyy" : "MMM", Inv).ToLowerInvariant(), LabelW + w * p, Head / 2 - 1, Ui.Dim, -1, 0);

            for (int w = 0; w < weeks; w++)
                for (int r = 0; r < 7; r++)
                {
                    var d = first.AddDays(7 * w + r);
                    if (d > today) break;
                    ctx.FillRectangle(Levels[Level(plays.GetValueOrDefault(d), max)], new Rect(LabelW + w * p, Head + r * p, cell, cell));
                }
            if (hover is { } h && h != selected && Cell(h) is { } hr) ctx.DrawRectangle(null, HoverPen, hr.Inflate(1));
            if (selected is { } s && Cell(s) is { } sr) ctx.DrawRectangle(null, SelectedPen, sr.Inflate(1));
        }
        catch (Exception) { Interlocked.Increment(ref Chart.RenderFailures); /* an exception in a render takes the whole process down */ }
    }
}

/// <summary>
/// A chart in data coordinates: dots, bars and 2-px lines over a grid of y ticks, x labels from a callback (it gets
/// the pixels per x unit). The pointer reads out the nearest tagged dot, or else whatever <see cref="HoverAt"/>
/// says about its x / y, into <see cref="Readout"/>; a click goes to <see cref="ClickDot"/> or <see cref="ClickAt"/>.
/// </summary>
public sealed class Chart : Control
{
    public readonly record struct Dot(double X, double Y, double Size, IBrush Brush, object? Tag = null);
    public readonly record struct Bar(double X0, double X1, double Y, IBrush Brush);
    public sealed record Line(IReadOnlyList<Point> Points, IBrush Brush);

    public double X0, X1 = 1, Y0, Y1 = 1;
    public IReadOnlyList<double> YTicks = [];
    public Func<double, string> YText = v => v.ToString("0.##", CultureInfo.InvariantCulture);
    public Func<double, IEnumerable<(double X, string Text)>>? XLabels;
    /// <summary>A y drawn brighter across the chart (0 for form).</summary>
    public double? Baseline;
    /// <summary>An x range drawn behind everything (the picked day).</summary>
    public (double From, double To)? Band;
    public readonly List<Dot> Dots = [];
    public readonly List<Bar> Bars = [];
    public readonly List<Line> Lines = [];

    /// <summary>Renders that threw (and drew nothing): the self test reports them.</summary>
    public static int RenderFailures;

    public TextBlock? Readout;
    public string Idle = "";
    public Func<double, double, string?>? HoverAt;
    public Func<object, string>? HoverDot;
    public Action<double, double>? ClickAt;
    public Action<object>? ClickDot;

    private const double Left = 58, Right = 10, Top = 8, Bottom = 22;
    private static readonly IBrush GridBrush = Ui.Bg2;
    private static readonly IBrush BaseBrush = Palette.Ink("#3a3a3a","#b6cff4");
    private static readonly IPen RingPen = new Pen(Ui.Strong, 2);
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static Typeface? face;
    private int hoverDot = -1;
    public bool TrackDay;
    private double? hoverDay;
    private void Track(double? x)
    {
        if (!TrackDay) return;
        double? day = x.HasValue ? Math.Clamp(Math.Round(x.Value), Math.Ceiling(X0), Math.Floor(X1)) : null;
        if (day == hoverDay) return;
        hoverDay = day;
        InvalidateVisual();
    }

    public Chart()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Height = 240;
    }

    private Rect Area => new(Left, Top, Math.Max(10, Bounds.Width - Left - Right), Math.Max(10, Bounds.Height - Top - Bottom));
    private double Sx(double x) => Area.Left + (x - X0) / (X1 - X0) * Area.Width;
    private double Sy(double y) => Area.Bottom - (y - Y0) / (Y1 - Y0) * Area.Height;

    /// <summary>Text with its anchor at x (h: -1 left, 0 centre, 1 right) and y (v: -1 top, 0 middle).</summary>
    public static void Text(DrawingContext ctx, string text, double x, double y, IBrush brush, int h, int v, double size = 11)
    {
        if (text.Length == 0) return;
        face ??= new Typeface(Ui.Mono);
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face.Value, size, brush);
        double dx = h < 0 ? 0 : h == 0 ? -ft.Width / 2 : -ft.Width;
        double dy = v < 0 ? 0 : -ft.Height / 2;
        ctx.DrawText(ft, new Point(x + dx, y + dy));
    }

    /// <summary>About <paramref name="n"/> round values from lo to hi: steps of 1, 2, 2.5 or 5 times a power of ten.</summary>
    public static List<double> NiceTicks(double lo, double hi, int n)
    {
        if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi <= lo) return double.IsFinite(lo) ? [lo] : [];
        double raw = (hi - lo) / Math.Max(1, n), mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = new[] { 1, 2, 2.5, 5, 10 }.Select(f => f * mag).First(s => s >= raw * 0.999);
        var list = new List<double>();
        for (double v = Math.Ceiling(lo / step - 1e-9) * step; v <= hi + step * 1e-9; v += step)
        {
            double t = Math.Round(v / step) * step;
            list.Add(t == 0 ? 0 : t);  // not -0
        }
        return list;
    }

    private int NearestDot(Point pt)
    {
        int best = -1;
        double bestD = 12 * 12;
        for (int i = 0; i < Dots.Count; i++)
        {
            var d = Dots[i];
            if (d.Tag == null || !double.IsFinite(d.X) || !double.IsFinite(d.Y) || d.Y < Y0 || d.Y > Y1) continue;
            double dx = Sx(d.X) - pt.X, dy = Sy(d.Y) - pt.Y, dd = dx * dx + dy * dy;
            if (dd < bestD)
            {
                bestD = dd;
                best = i;
            }
        }
        return best;
    }

    private (double X, double Y)? Data(Point pt)
    {
        var a = Area;
        if (pt.X < a.Left - 4 || pt.X > a.Right + 4 || pt.Y < a.Top - 4 || pt.Y > a.Bottom + 4) return null;
        return (X0 + (pt.X - a.Left) / a.Width * (X1 - X0), Y0 + (a.Bottom - pt.Y) / a.Height * (Y1 - Y0));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pt = e.GetPosition(this);
        Track(Data(pt)?.X);
        int dot = HoverDot != null ? NearestDot(pt) : -1;
        string? text = null;
        if (dot >= 0) text = HoverDot!(Dots[dot].Tag!);
        else if (HoverAt != null && Data(pt) is { } d) text = HoverAt(d.X, d.Y);
        if (Readout != null) Readout.Text = text ?? Idle;
        Cursor = (dot >= 0 && ClickDot != null) || (dot < 0 && ClickAt != null && text != null) ? Hand : Cursor.Default;
        if (dot != hoverDot)
        {
            hoverDot = dot;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Track(null);
        if (Readout != null) Readout.Text = Idle;
        if (hoverDot >= 0)
        {
            hoverDot = -1;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetPosition(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (ClickDot != null && NearestDot(pt) is var i and >= 0) ClickDot(Dots[i].Tag!);
        else if (ClickAt != null && Data(pt) is { } d) ClickAt(d.X, d.Y);
    }

    public override void Render(DrawingContext ctx)
    {
        try
        {
            ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            if (!(X1 > X0) || !(Y1 > Y0)) return;
            var a = Area;
            if (Band is { } band)
            {
                double l = Math.Max(a.Left, Sx(band.From)), r = Math.Min(a.Right, Sx(band.To));
                if (r > l) ctx.FillRectangle(Ui.Bg2, new Rect(l, a.Top, r - l, a.Height));
            }
            foreach (var t in YTicks)
            {
                double y = Sy(t);
                if (y < a.Top - 1 || y > a.Bottom + 1) continue;
                ctx.FillRectangle(GridBrush, new Rect(a.Left, y - 1, a.Width, 2));
                Text(ctx, YText(t), a.Left - 8, y, Ui.Dim, 1, 0);
            }
            if (hoverDay is double day) ctx.FillRectangle(BaseBrush, new Rect(Sx(day)-1, a.Top, 2, a.Height));
            if (Baseline is { } b0 && b0 > Y0 && b0 < Y1) ctx.FillRectangle(BaseBrush, new Rect(a.Left, Sy(b0) - 1, a.Width, 2));
            if (XLabels != null)
            {
                double lastRight = double.NegativeInfinity;
                foreach (var (x, s) in XLabels(a.Width / (X1 - X0)))
                {
                    double sx = Sx(x);
                    if (sx < a.Left - 1 || sx > a.Right + 1) continue;
                    double half = s.Length * 3.4;
                    if (sx - half < lastRight + 8) continue;  // no labels on top of each other
                    Text(ctx, s, sx, a.Bottom + 5, Ui.Dim, 0, -1);
                    lastRight = sx + half;
                }
            }
            using (ctx.PushClip(new Rect(a.Left - 4, a.Top - 4, a.Width + 8, a.Height + 8)))
            {
                foreach (var bar in Bars)
                {
                    if (!double.IsFinite(bar.Y) || bar.Y <= 0) continue;
                    double top = Math.Max(a.Top, Sy(bar.Y)), bottom = Sy(Math.Max(Y0, 0));
                    if (bottom > top) ctx.FillRectangle(bar.Brush, new Rect(Sx(bar.X0), top, Math.Max(2, Sx(bar.X1) - Sx(bar.X0)), bottom - top));
                }
                foreach (var line in Lines)
                {
                    var pen = new Pen(line.Brush, 2, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round);
                    StreamGeometry? geo = null;
                    StreamGeometryContext? g = null;
                    bool open = false;
                    void Close()
                    {
                        if (g == null) return;
                        if (open) g.EndFigure(false);
                        g.Dispose();
                        ctx.DrawGeometry(null, pen, geo!);
                        (g, geo, open) = (null, null, false);
                    }
                    foreach (var pt in line.Points)
                    {
                        if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                        {
                            Close();
                            continue;
                        }
                        var sp = new Point(Sx(pt.X), Sy(pt.Y));
                        if (g == null)
                        {
                            geo = new StreamGeometry();
                            g = geo.Open();
                        }
                        if (!open)
                        {
                            g.BeginFigure(sp, false);
                            open = true;
                        }
                        else g.LineTo(sp);
                    }
                    Close();
                }
                foreach (var d in Dots)
                {
                    if (!double.IsFinite(d.X) || !double.IsFinite(d.Y)) continue;
                    ctx.FillRectangle(d.Brush, new Rect(Sx(d.X) - d.Size / 2, Sy(d.Y) - d.Size / 2, d.Size, d.Size));
                }
                if (hoverDot >= 0 && hoverDot < Dots.Count)
                {
                    var d = Dots[hoverDot];
                    double s = d.Size + 6;
                    ctx.DrawRectangle(null, RingPen, new Rect(Sx(d.X) - s / 2, Sy(d.Y) - s / 2, s, s));
                }
            }
        }
        catch (Exception) { Interlocked.Increment(ref RenderFailures); /* an exception in a render takes the whole process down */ }
    }
}
