using System.Globalization;
using SkiaSharp;

namespace Nib;

/// <summary>
/// Draws the lab's playfield with SkiaSharp, like osu!stable lays it out: circles with numbers and closing approach
/// circles, slider bodies that snake in, their ticks, reverse arrows, ball and follow circle, spinners; the hud around
/// it. The same code draws on the gpu in the play window and on a bitmap for the self test's pictures. Nothing is
/// allocated per frame once the objects on screen were seen: the window draws thousands of frames a second.
/// </summary>
public sealed class PlayScene : IDisposable
{
    private static readonly SKColor[] Palette = [new(0x87, 0xd7, 0x5f), new(0x5f, 0x87, 0xd7), new(0xd7, 0xaf, 0x5f), new(0xd7, 0x5f, 0x87)];
    private static readonly SKColor Fg = new(0xc6, 0xc6, 0xc6), Dim = new(0x6c, 0x6c, 0x6c), Err = new(0xd7, 0x5f, 0x5f), Frame = new(0x26, 0x26, 0x26);
    private const double HitFade = 160, MissFade = 300, BodyFade = 200;

    private readonly PlayJudge judge;
    private readonly PlaySet set;
    private readonly IReadOnlyList<PlayObject> objs;
    private readonly string title, difficulty;
    private readonly SKPath?[] paths;
    private readonly SKPathMeasure?[] measures;
    private readonly SKPath partial = new();
    private readonly SKPath arrow = new();
    private readonly SKPaint fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint body = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint text = new() { IsAntialias = true };
    private readonly SKPaint layer = new();
    private readonly SKFont number, big, mid, small, tiny, huge;
    private readonly string[] numbers = new string[1000];
    private float left, top, scale, r, ui = 1;
    private int width, height, drawFrom;
    private (double Value, string Text) acc = (-1, ""), combo = (-1, ""), progress = (-1, ""), fpsText = (-1, "");

    /// <summary>A round break of the area sweep: the size that comes next, shown until <see cref="RoundUntil"/>.</summary>
    public (string Big, string Small)? Round;
    public double RoundUntil;

    public PlayScene(PlayJudge judge, SKTypeface face, string title)
    {
        this.judge = judge;
        set = judge.Set;
        objs = judge.Objects;
        this.title = title;
        difficulty = set.Difficulty + "   esc stops";
        paths = new SKPath?[objs.Count];
        measures = new SKPathMeasure?[objs.Count];
        number = new SKFont(face, 20) { Edging = SKFontEdging.Antialias, Subpixel = true };
        big = new SKFont(face, 30);
        huge = new SKFont(face, 34);
        mid = new SKFont(face, 18);
        small = new SKFont(face, 14);
        tiny = new SKFont(face, 12);
        for (int i = 0; i < numbers.Length; i++) numbers[i] = i.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The window's size in px and how many px a 96 dpi px is.</summary>
    public void Layout(int w, int h, float uiScale)
    {
        (width, height, ui) = (w, h, uiScale);
        var (l, t, s) = Osu.Playfield(w, h);
        (left, top, scale) = ((float)l, (float)t, (float)s);
        r = (float)(set.Radius * s);
        number.Size = Math.Max(10, r * 0.85f);
        big.Size = 30 * ui;
        huge.Size = 34 * ui;
        mid.Size = 18 * ui;
        small.Size = 14 * ui;
        tiny.Size = 12 * ui;
        for (int i = 0; i < paths.Length; i++)
        {
            paths[i]?.Dispose();
            paths[i] = null;
            measures[i]?.Dispose();
            measures[i] = null;
        }
    }

    private float X(double x) => left + (float)(x * scale);
    private float Y(double y) => top + (float)(y * scale);

    public void Draw(SKCanvas c, double now, double fps, string renderer)
    {
        c.Clear(SKColors.Black);
        double preempt = set.Preempt, fadeIn = Osu.FadeIn(preempt);
        stroke.Color = Frame;
        stroke.StrokeWidth = 2;
        c.DrawRect(left - r, top - r, 512 * scale + 2 * r, 384 * scale + 2 * r, stroke);

        // on screen: from the first object not yet faded out to the last one already fading in; later ones below
        while (drawFrom < objs.Count && Gone(drawFrom, now)) drawFrom++;
        int last = drawFrom - 1;
        while (last + 1 < objs.Count && objs[last + 1].T - preempt <= now) last++;
        for (int k = last; k >= drawFrom; k--)
            if (objs[k].IsSpinner) Spinner(c, k, objs[k], now);
        for (int k = last; k >= drawFrom; k--)
        {
            var o = objs[k];
            if (o.IsSpinner || Gone(k, now)) continue;
            double alpha = Math.Clamp((now - (o.T - preempt)) / fadeIn, 0, 1);
            if (o.IsSlider) Slider(c, k, o, now, alpha, preempt);
            if (o.Note >= 0) Head(c, o, o.Note, now, alpha, preempt, fadeIn);
        }
        if (last < drawFrom && drawFrom < objs.Count && objs[drawFrom].T - preempt - now > 2000)
        {
            // a break: how long until the map goes on
            Text(c, "break", width / 2f, height / 2f - 6 * ui, mid, Dim, SKTextAlign.Center);
            Text(c, Number((int)((objs[drawFrom].T - preempt - now) / 1000) + 1), width / 2f, height / 2f + 22 * ui, small, Dim, SKTextAlign.Center);
        }
        Hud(c, now, fps, renderer);
    }

    /// <summary>Faded out completely: judged, and its fade is over.</summary>
    private bool Gone(int k, double now)
    {
        var o = objs[k];
        if (judge.Result[k] == 0) return false;
        double wait = o.IsSlider ? Math.Max(BodyFade, judge.Result[k] < 0 ? MissFade : 0) : o.IsSpinner ? 300 : MissFade;
        return now - judge.ResultAt[k] > wait;
    }

    // ------------------------------------------------------------------------------------------ circles and slider heads

    private void Head(SKCanvas c, PlayObject o, int note, double now, double alpha, double preempt, double fadeIn)
    {
        float cx = X(o.X), cy = Y(o.Y);
        var col = Palette[o.Color % Palette.Length];
        sbyte state = judge.NoteState[note];
        if (state == 1)
        {
            double k = (now - judge.NoteAt[note]) / HitFade;
            if (k >= 1) return;
            float grow = (float)(1 + 0.35 * k);
            Disc(c, cx, cy, r * grow, col, 1 - k);
            return;
        }
        if (state == -1)
        {
            double k = (now - judge.NoteAt[note]) / MissFade;
            if (k < 1) Cross(c, cx, cy, 1 - k);
            return;
        }
        Disc(c, cx, cy, r * 0.95f, col, alpha);
        Text(c, Number(o.Number), cx, cy, number, SKColors.White.WithAlpha(A(alpha)), SKTextAlign.Center, middle: true);
        if (now < o.T)
        {
            double appear = o.T - preempt;
            float ar = r * (float)(1 + 3 * (o.T - now) / preempt);
            stroke.Color = col.WithAlpha(A(0.9 * Math.Clamp((now - appear) / Math.Min(2 * fadeIn, preempt), 0, 1)));
            stroke.StrokeWidth = Math.Max(2, r * 0.09f);
            c.DrawCircle(cx, cy, ar, stroke);
        }
    }

    /// <summary>A hit circle: the combo colour darkened inside a white rim.</summary>
    private void Disc(SKCanvas c, float cx, float cy, float radius, SKColor col, double alpha)
    {
        byte a = A(alpha);
        fill.Color = new SKColor((byte)(col.Red * 0.55), (byte)(col.Green * 0.55), (byte)(col.Blue * 0.55), a);
        c.DrawCircle(cx, cy, radius, fill);
        stroke.Color = SKColors.White.WithAlpha(a);
        stroke.StrokeWidth = Math.Max(2, r * 0.11f);
        c.DrawCircle(cx, cy, radius, stroke);
    }

    private void Cross(SKCanvas c, float cx, float cy, double alpha)
    {
        stroke.Color = Err.WithAlpha(A(alpha));
        stroke.StrokeWidth = Math.Max(3, r * 0.14f);
        float a = r * 0.45f;
        c.DrawLine(cx - a, cy - a, cx + a, cy + a, stroke);
        c.DrawLine(cx - a, cy + a, cx + a, cy - a, stroke);
    }

    // ------------------------------------------------------------------------------------------ sliders

    private void Slider(SKCanvas c, int k, PlayObject o, double now, double alpha, double preempt)
    {
        var path = PathOf(k, o);
        var measure = measures[k]!;
        var col = Palette[o.Color % Palette.Length];
        double bodyAlpha = alpha;
        if (judge.Result[k] != 0) bodyAlpha = Math.Min(alpha, 1 - (now - judge.ResultAt[k]) / BodyFade);
        if (bodyAlpha > 0)
        {
            // snaking in: the body grows from the head over the first third of the approach
            double grow = Math.Clamp((now - (o.T - preempt)) / (preempt / 3), 0, 1);
            var shape = path;
            if (grow < 1)
            {
                partial.Reset();
                measure.GetSegment(0, (float)(measure.Length * grow), partial, true);
                shape = partial;
            }
            bool fade = bodyAlpha < 1;
            if (fade)
            {
                layer.Color = SKColors.White.WithAlpha(A(bodyAlpha));
                var b = shape.Bounds;
                b.Inflate(r + 2, r + 2);
                c.SaveLayer(b, layer);
            }
            body.Color = new SKColor(0xe0, 0xe0, 0xe0);
            body.StrokeWidth = 2 * r;
            c.DrawPath(shape, body);
            body.Color = new SKColor((byte)(col.Red * 0.22), (byte)(col.Green * 0.22), (byte)(col.Blue * 0.22));
            body.StrokeWidth = 2 * r * 0.86f;
            c.DrawPath(shape, body);
            if (fade) c.Restore();
        }
        if (judge.Result[k] != 0)
        {
            if (judge.Result[k] < 0 && now - judge.ResultAt[k] < MissFade) Cross(c, X(o.EndX), Y(o.EndY), 1 - (now - judge.ResultAt[k]) / MissFade);
            return;
        }
        // ticks still ahead on this run, reverse arrows where the ball turns next
        int span = o.SpanAt(now);
        fill.Color = SKColors.White.WithAlpha(A(alpha * 0.9));
        foreach (var e in o.Events)
            if (e.Kind == SliderEventKind.Tick && e.Span == span && e.T > now) c.DrawCircle(X(e.X), Y(e.Y), Math.Max(2, r * 0.13f), fill);
        if (span < o.Spans - 1 && o.Path != null)
        {
            bool back = (span & 1) == 1;
            Arrow(c, o.Path, atEnd: !back, alpha);
            if (span + 2 < o.Spans && now >= o.T) Arrow(c, o.Path, atEnd: back, alpha);
        }
        // the ball and, while the cursor is on it, the follow circle
        if (now >= o.T && now <= o.End)
        {
            var (bx, by) = o.BallAt(now);
            float x = X(bx), y = Y(by);
            if (judge.Tracking[k])
            {
                double k2 = Math.Clamp((now - judge.TrackingAt[k]) / 80, 0, 1);
                stroke.Color = SKColors.White.WithAlpha(A(0.55 * k2));
                stroke.StrokeWidth = Math.Max(2, r * 0.08f);
                c.DrawCircle(x, y, r * (float)(PlayJudge.Follow * (0.8 + 0.2 * k2)), stroke);
            }
            fill.Color = col;
            c.DrawCircle(x, y, r * 0.82f, fill);
            stroke.Color = SKColors.White;
            stroke.StrokeWidth = Math.Max(2, r * 0.1f);
            c.DrawCircle(x, y, r * 0.82f, stroke);
        }
    }

    /// <summary>The slider's body in px, made once when it first shows.</summary>
    private SKPath PathOf(int k, PlayObject o)
    {
        if (paths[k] is { } p) return p;
        p = new SKPath();
        var sp = o.Path!;
        p.MoveTo(X(sp.Point(0).X), Y(sp.Point(0).Y));
        for (int i = 1; i < sp.Count; i++) p.LineTo(X(sp.Point(i).X), Y(sp.Point(i).Y));
        if (sp.Count == 1) p.LineTo(X(sp.Point(0).X) + 0.01f, Y(sp.Point(0).Y));
        paths[k] = p;
        measures[k] = new SKPathMeasure(p, false);
        return p;
    }

    /// <summary>A reverse arrow at one end of the path, pointing back along it.</summary>
    private void Arrow(SKCanvas c, SliderPath path, bool atEnd, double alpha)
    {
        var (px, py) = atEnd ? path.End : path.Start;
        var (dx, dy) = path.Direction(atEnd);
        if (atEnd) (dx, dy) = (-dx, -dy);  // back into the slider
        float x = X(px), y = Y(py), s = r * 0.5f;
        float ux = (float)dx, uy = (float)dy;
        arrow.Reset();
        arrow.MoveTo(x - ux * s * 0.6f - uy * s, y - uy * s * 0.6f + ux * s);
        arrow.LineTo(x + ux * s * 0.6f, y + uy * s * 0.6f);
        arrow.LineTo(x - ux * s * 0.6f + uy * s, y - uy * s * 0.6f - ux * s);
        stroke.Color = SKColors.White.WithAlpha(A(alpha));
        stroke.StrokeWidth = Math.Max(3, r * 0.16f);
        stroke.StrokeCap = SKStrokeCap.Round;
        stroke.StrokeJoin = SKStrokeJoin.Round;
        c.DrawPath(arrow, stroke);
        stroke.StrokeCap = SKStrokeCap.Butt;
        stroke.StrokeJoin = SKStrokeJoin.Miter;
    }

    // ------------------------------------------------------------------------------------------ spinners

    private void Spinner(SKCanvas c, int k, PlayObject o, double now)
    {
        double appear = o.T - set.Preempt, alpha = Math.Clamp((now - appear) / Math.Min(300, set.Preempt), 0, 1);
        if (judge.Result[k] != 0) alpha = Math.Min(alpha, 1 - (now - judge.ResultAt[k]) / 300);
        if (alpha <= 0) return;
        var col = Palette[o.Color % Palette.Length];
        float cx = X(o.X), cy = Y(o.Y), rr = (float)(170 * scale);
        double need = Math.Max(1, o.SpinsNeeded), turns = Math.Abs(judge.Spin[k]) / (2 * Math.PI);
        stroke.Color = Dim.WithAlpha(A(alpha * 0.8));
        stroke.StrokeWidth = Math.Max(2, 3 * ui);
        c.DrawCircle(cx, cy, rr, stroke);
        // how much of the turns it needs: an arc round the outside
        stroke.Color = col.WithAlpha(A(alpha));
        stroke.StrokeWidth = Math.Max(4, 8 * ui);
        c.DrawArc(new SKRect(cx - rr, cy - rr, cx + rr, cy + rr), -90, (float)(360 * Math.Min(1, turns / need)), false, stroke);
        // the approach ring closes over the spinner's time
        if (now >= o.T && now <= o.End)
        {
            float ar = rr * (float)(1 - (now - o.T) / Math.Max(1, o.End - o.T));
            stroke.Color = SKColors.White.WithAlpha(A(alpha * 0.8));
            stroke.StrokeWidth = Math.Max(2, 3 * ui);
            c.DrawCircle(cx, cy, Math.Max(1, ar), stroke);
        }
        // three spokes turning with the cursor
        stroke.Color = SKColors.White.WithAlpha(A(alpha * 0.6));
        stroke.StrokeWidth = Math.Max(2, 4 * ui);
        for (int i = 0; i < 3; i++)
        {
            double a = judge.Spin[k] + i * 2 * Math.PI / 3;
            c.DrawLine(cx + (float)Math.Cos(a) * rr * 0.15f, cy + (float)Math.Sin(a) * rr * 0.15f,
                       cx + (float)Math.Cos(a) * rr * 0.55f, cy + (float)Math.Sin(a) * rr * 0.55f, stroke);
        }
        bool clear = turns >= need;
        Text(c, clear ? "clear" : now < o.T ? "spin" : Number((int)turns) + "/" + Number((int)need), cx, cy - 14 * ui, mid,
             (clear ? col : SKColors.White).WithAlpha(A(alpha)), SKTextAlign.Center, middle: true);
        if (now >= o.T) Text(c, Number((int)Math.Min(999, judge.Rpm[k])) + " rpm", cx, cy + 16 * ui, small, Dim.WithAlpha(A(alpha)), SKTextAlign.Center, middle: true);
    }

    // ------------------------------------------------------------------------------------------ hud

    private void Hud(SKCanvas c, double now, double fps, string renderer)
    {
        Text(c, title, 24 * ui, 18 * ui + 15 * ui, small, Fg, SKTextAlign.Left);
        Text(c, difficulty, 24 * ui, 40 * ui + 13 * ui, small, Fg, SKTextAlign.Left);
        double a = Math.Round(judge.Accuracy * 1000);
        if (acc.Value != a) acc = (a, (a / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%");
        Text(c, acc.Text, width - 24 * ui, 14 * ui + 30 * ui, big, SKColors.White, SKTextAlign.Right);
        double prog = judge.Judged * 100000.0 + objs.Count;
        if (progress.Value != prog) progress = (prog, $"{judge.Judged}/{objs.Count}");
        Text(c, progress.Text, width - 24 * ui, 54 * ui + 14 * ui, small, Dim, SKTextAlign.Right);
        if (combo.Value != judge.Combo) combo = (judge.Combo, judge.Combo.ToString(CultureInfo.InvariantCulture) + "x");
        Text(c, combo.Text, 24 * ui, height - 22 * ui, huge, SKColors.White, SKTextAlign.Left);
        // fps counts whole seconds: nothing before the first one ("0 fps" read as a stall)
        if (fps > 0)
        {
            double f = Math.Round(fps);
            if (fpsText.Value != f) fpsText = (f, f.ToString("0", CultureInfo.InvariantCulture) + " fps" + (renderer.Length > 0 ? "  " + renderer : ""));
            Text(c, fpsText.Text, width - 12 * ui, height - 10 * ui, tiny, Dim, SKTextAlign.Right);
        }
        if (Round is { } round && now < RoundUntil)
        {
            Text(c, round.Big, width / 2f, height / 2f - 8 * ui, big, SKColors.White, SKTextAlign.Center);
            Text(c, round.Small, width / 2f, height / 2f + 22 * ui, mid, Dim, SKTextAlign.Center);
        }
    }

    private string Number(int n) => n >= 0 && n < numbers.Length ? numbers[n] : n.ToString(CultureInfo.InvariantCulture);

    private void Text(SKCanvas c, string s, float x, float y, SKFont font, SKColor color, SKTextAlign align, bool middle = false)
    {
        text.Color = color;
        if (middle)
        {
            var m = font.Metrics;
            y -= (m.Ascent + m.Descent) / 2;
        }
        c.DrawText(s, x, y, align, font, text);
    }

    private static byte A(double alpha) => (byte)Math.Clamp(alpha * 255, 0, 255);

    public void Dispose()
    {
        foreach (var p in paths) p?.Dispose();
        foreach (var m in measures) m?.Dispose();
        partial.Dispose();
        arrow.Dispose();
        fill.Dispose();
        stroke.Dispose();
        body.Dispose();
        text.Dispose();
        layer.Dispose();
        number.Dispose();
        big.Dispose();
        huge.Dispose();
        mid.Dispose();
        small.Dispose();
        tiny.Dispose();
    }
}
