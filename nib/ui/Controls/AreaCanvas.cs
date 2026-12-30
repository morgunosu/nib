using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Nib.Controls
{
    /// <summary>
    /// Draws a full surface (tablet or virtual screen), the mapped area on top, and optionally the live pen.
    /// Drag the area to move it. Everything is solid fills and 2px strokes.
    /// </summary>
    public sealed class AreaCanvas : Control
    {
        private static readonly IPen SurfacePen = new Pen(Palette.Ink("#303030","#c3d6f1"), 2);
        private static readonly IPen AreaPen = new Pen(Ui.Acc, 2);
        private static readonly IPen ScreenPen = new Pen(Ui.Warn, 2);
        private static readonly IBrush ScreenFill = Palette.Ink("#d7af5f","#975300",0.08);
        private static readonly IPen Guides = new Pen(Palette.Ink("#565656","#87a4cb"), 2, DashStyle.Dash);
        private static readonly IBrush AreaFill = Palette.Ink("#87d75f","#115cd4",0.06);
        private static readonly IBrush SurfaceFill = Palette.Ink("#121212","#f9fbff");
        private static readonly IBrush SubFill = Palette.Ink("#1c1c1c","#e3edff");
        // the trail's dots fade from old to new: 32 steps made once, not a brush per dot per frame (60 frames a second
        // while the pen moves)
        private static readonly IBrush[] TrailBrushes = Enumerable.Range(0, 32)
            .Select(k => Palette.Ink("#d7af5f","#975300", 0.35 + 0.65 * k / 31.0)).ToArray();

        public double SurfaceWidth { get; set; } = 1;
        public double SurfaceHeight { get; set; } = 1;
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public List<(Rect rect, string label)> SubRects { get; } = [];
        public Area? Area { get; set; }
        public Area? Suggested { get; set; }
        public bool Clamp { get; set; } = true;
        public string Unit { get; set; } = "mm";

        // A moving marker must not rebuild the grid, heatmap, trail or labels.
        private readonly Marker marker;
        internal Grid WithMarker() => new() { Children = { this, marker } };
        private sealed class Marker(AreaCanvas owner) : Control
        {
            public override void Render(DrawingContext ctx) => owner.DrawMarker(ctx);
        }

        /// <summary>Live pen position in surface units, null when out of range.</summary>
        private Point? Pen { get; set; }
        private bool PenDown { get; set; }
        public void SetPen(Point? point, bool down)
        {
            if (Pen == point && (point == null || PenDown == down)) return;
            Pen = point;
            PenDown = down;
            marker.InvalidateVisual();
        }

        /// <summary>Session heatmap, one pixel per 1 mm cell, drawn as blocks. Null = hidden.</summary>
        public Avalonia.Media.Imaging.WriteableBitmap? HeatBitmap { get; private set; }
        public IReadOnlyList<(double X, double Y, int N)> Trail { get; private set; } = [];
        private HeatInfo? heatSource;
        private (long[] X, long[] Y, bool[] Mask, byte[] Levels)? fitSource;
        private bool white = Palette.White;
        private static readonly int[] DarkHeat = Colors(0x87,0xd7,0x5f), WhiteHeat = Colors(0x11,0x5c,0xd4);
        private static int[] HeatColors => Palette.White ? WhiteHeat : DarkHeat;
        private static int[] Colors(int r, int g, int b) => Enumerable.Range(0, 64).Select(level =>
        {
            if (level == 0) return 0;
            // accent, alpha by log density, premultiplied
            double a = 0.15 + 0.85 * level / 63.0;
            return ((int)(255 * a) << 24) | ((int)(r * a) << 16) | ((int)(g * a) << 8) | (int)(b * a);
        }).ToArray();

        // Freeze the exact selection used for the proposed center. Live patches still
        // update HeatBitmap underneath, so closing the preview immediately restores it.
        private Avalonia.Media.Imaging.WriteableBitmap? fitBitmap;
        private Rect? fitRange;
        internal bool ShowingFit => fitBitmap != null;
        internal static readonly IBrush FitInk = Palette.Ink("#62deef","#006e86");

        public void ClearFit()
        {
            fitBitmap?.Dispose();
            fitBitmap = null;
            fitSource = null;
            fitRange = null;
            InvalidateVisual();
        }

        public void ShowFit(long[] xs, long[] ys, bool[] mask, byte[] levels)
        {
            ClearFit();
            int w = xs.Length, h = ys.Length;
            if (w == 0 || h == 0 || mask.Length != w*h || !mask.Contains(true)) return;
            fitSource = (xs,ys,mask,(byte[])levels.Clone());
            var (l,r) = AreaPlacement.Middle95(xs);
            var (t,b) = AreaPlacement.Middle95(ys);
            fitRange = new Rect(l*SurfaceWidth/w,t*SurfaceHeight/h,(r-l+1)*SurfaceWidth/w,(b-t+1)*SurfaceHeight/h);
            fitBitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(w,h), new Vector(96,96),
                Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using var fb = fitBitmap.Lock();
            var pixels = new int[w];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y*w+x;
                    int level = levels.Length == mask.Length ? levels[i] : 0;
                    if (mask[i])
                    {
                        int v = level == 0 ? 63 : level;
                        pixels[x] = Palette.White
                            ? unchecked((int)0xff000000) | ((188-2*v) << 16) | ((231-v) << 8) | (250-v)
                            : unchecked((int)0xff000000) | ((24+v) << 16) | ((87+2*v) << 8) | (110+2*v);
                    }
                    else pixels[x] = level == 0 ? 0 : unchecked((int)0xff000000) | ((Palette.White ? 221-level : 46+level)*0x010101);
                }
                System.Runtime.InteropServices.Marshal.Copy(pixels,0,fb.Address+y*fb.RowBytes,w);
            }
        }

        public void SetHeat(HeatInfo? heat)
        {
            heatSource = heat;
            if (heat == null || heat.Total == 0 || heat.Cols == 0 || heat.Rows == 0)
            {
                Trail = [];
                HeatBitmap?.Dispose();
                HeatBitmap = null;
                InvalidateVisual();
                return;
            }
            Trail = heat.Trail.Where(t => t.N >= 30).ToList();
            var size = new PixelSize(heat.Cols, heat.Rows);
            if (HeatBitmap == null || HeatBitmap.PixelSize != size)
            {
                HeatBitmap?.Dispose();
                HeatBitmap = new Avalonia.Media.Imaging.WriteableBitmap(size, new Vector(96, 96),
                    Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            }
            using (var fb = HeatBitmap.Lock())
            {
                var row = new int[heat.Cols];
                for (int r = 0; r < heat.Rows; r++)
                {
                    for (int c = 0; c < heat.Cols; c++)
                        row[c] = HeatColors[heat.Levels[r * heat.Cols + c]];
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + r * fb.RowBytes, heat.Cols);
                }
            }
            InvalidateVisual();
        }

        public event Action? AreaMoved;

        private StreamGeometry? dotGrid;
        private Rect previousSurface;
        private Point? dragStart;
        private (double x, double y) dragOrigin;

        internal void RefreshPalette()
        {
            if (white == Palette.White) return;
            white = Palette.White;
            if (heatSource != null) SetHeat(heatSource);
            if (fitSource is { } f) ShowFit(f.X,f.Y,f.Mask,f.Levels);
            InvalidateVisual();
        }

        public AreaCanvas()
        {
            marker = new Marker(this) { IsHitTestVisible = false, ClipToBounds = true };
            AttachedToVisualTree += (_,_) => RefreshPalette();
            ClipToBounds = true;
            // Even at the minimum window width, keep the full 16:10 tablet readable.
            MinHeight = 240;
        }

        private (double scale, double ox, double oy) Fit()
        {
            const double pad = 18;
            var w = Math.Max(1, Bounds.Width - pad * 2);
            var h = Math.Max(1, Bounds.Height - pad * 2);
            var scale = Math.Min(w / SurfaceWidth, h / SurfaceHeight);
            var ox = (Bounds.Width - SurfaceWidth * scale) / 2;
            var oy = (Bounds.Height - SurfaceHeight * scale) / 2;
            return (scale, ox, oy);
        }

        internal int SurfaceRenders { get; private set; }
        public override void Render(DrawingContext ctx)
        {
            SurfaceRenders++;
            ctx.FillRectangle(Ui.Bg, new Rect(Bounds.Size));
            var (s, ox, oy) = Fit();

            var surface = new Rect(ox, oy, SurfaceWidth * s, SurfaceHeight * s);
            ctx.DrawRectangle(SurfaceFill, SurfacePen, surface);
            bool screen = Unit == "px";
            var ink = screen ? Ui.Warn : Ui.Acc;
            if (!screen)
            {
                for (int j = 0; j <= 32; j++)
                    ctx.FillRectangle(Ui.Dim, new Rect(ox + j * surface.Width / 32 - 1, oy - 8, 2, j % 4 == 0 ? 7 : 4));
                for (int j = 0; j <= 20; j++)
                    ctx.FillRectangle(Ui.Dim, new Rect(ox - 8, oy + j * surface.Height / 20 - 1, j % 4 == 0 ? 7 : 4, 2));
                // The grid is stationary while only the crosshair moves.
                if (dotGrid == null || previousSurface != surface)
                {
                    previousSurface = surface;
                    dotGrid = new StreamGeometry();
                    using var grid = dotGrid.Open();
                    for (double u = ox + 14; u < surface.Right - 2; u += 14)
                        for (double v = oy + 14; v < surface.Bottom - 2; v += 14)
                        {
                            grid.BeginFigure(new Point(u, v), true);
                            grid.LineTo(new Point(u + 2, v));
                            grid.LineTo(new Point(u + 2, v + 2));
                            grid.LineTo(new Point(u, v + 2));
                            grid.EndFigure(true);
                        }
                }
                ctx.DrawGeometry(Ui.Line, null, dotGrid);
            }

            if ((fitBitmap ?? HeatBitmap) is { } heat)
            {
                var size = heat.PixelSize;
                using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.None }))
                    ctx.DrawImage(heat, new Rect(0, 0, size.Width, size.Height), surface);
            }
            if (fitRange is { } range)
            {
                var box = new Rect(ox+range.X*s,oy+range.Y*s,range.Width*s,range.Height*s);
                double arm = Math.Min(12,Math.Min(box.Width,box.Height)/3);
                foreach (double x in new[] { box.Left, box.Right })
                    foreach (double y in new[] { box.Top, box.Bottom })
                    {
                        ctx.FillRectangle(FitInk,new Rect(x == box.Left ? x : x-arm,y-1,arm,2));
                        ctx.FillRectangle(FitInk,new Rect(x-1,y == box.Top ? y : y-arm,2,arm));
                    }
            }
            for (int i = 0; fitBitmap == null && i < Trail.Count; i++)
            {
                // the hand's centre every 10 s: dim and old -> bright and new
                var (tx, ty, _) = Trail[i];
                var newest = i == Trail.Count - 1;
                var sz = newest ? 8 : 5;
                IBrush b = newest ? Ui.Strong : TrailBrushes[(int)((TrailBrushes.Length - 1) * (i + 1.0) / Trail.Count)];
                if (newest) ctx.FillRectangle(Ui.Bg, new Rect(ox + tx * s - 6, oy + ty * s - 6, 12, 12));
                ctx.FillRectangle(b, new Rect(ox + tx * s - sz / 2.0, oy + ty * s - sz / 2.0, sz, sz));
            }

            foreach (var (r, label) in SubRects)
            {
                var rr = new Rect(ox + (r.X - OriginX) * s, oy + (r.Y - OriginY) * s, r.Width * s, r.Height * s).Deflate(3);
                ctx.DrawRectangle(SubFill, null, rr);
                if (rr.Width > 145 && rr.Height > 90)
                {
                    Text(ctx, label, new Point(rr.X + 7, rr.Bottom - 22), Ui.Dim, 11);
                    if (Area is { } display && r.Contains(new Point(display.X, display.Y)))
                    {
                        var (x, y, scale) = Osu.Playfield(r.Width, r.Height);
                        var playfield = new Rect(ox + (r.X + x) * s, oy + (r.Y + y) * s, 512 * scale * s, 384 * scale * s);
                        ctx.DrawRectangle(ScreenFill, SurfacePen, playfield);
                        if (playfield.Width > 115) Text(ctx, "osu! playfield", playfield.Center + new Point(-50, 12), Ui.Dim, 11);
                    }
                }
            }

            if (Area is { } a)
            {
                var cx = ox + a.X * s;
                var cy = oy + a.Y * s;
                var w = a.W * s;
                var h = a.H * s;
                using (ctx.PushTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(a.Rot * Math.PI / 180) * Matrix.CreateTranslation(cx, cy)))
                {
                    var r = new Rect(cx - w / 2, cy - h / 2, w, h);
                    ctx.DrawRectangle(screen ? ScreenFill : AreaFill, screen ? ScreenPen : AreaPen, r);
                    void Corner(Point corner) => ctx.FillRectangle(ink, new Rect(corner.X - 3, corner.Y - 3, 6, 6));
                    Corner(r.TopLeft);
                    Corner(r.TopRight);
                    Corner(r.BottomLeft);
                    Corner(r.BottomRight);
                    if (HeatBitmap != null)
                    {
                        ctx.FillRectangle(Ui.Bg, new Rect(cx - 7, cy - 2, 14, 4));
                        ctx.FillRectangle(Ui.Bg, new Rect(cx - 2, cy - 7, 4, 14));
                    }
                    ctx.FillRectangle(ink, new Rect(cx - 6, cy - 1, 12, 2));
                    ctx.FillRectangle(ink, new Rect(cx - 1, cy - 6, 2, 12));
                }
                if (Suggested is { } next)
                {
                    double x = ox + next.X*s, y = oy + next.Y*s;
                    using (ctx.PushTransform(Matrix.CreateRotation(next.Rot * Math.PI / 180) * Matrix.CreateTranslation(x, y)))
                    {
                        ctx.DrawRectangle(null, new Pen(Ui.Warn, 2, DashStyle.Dash),
                            new Rect(-next.W*s/2, -next.H*s/2, next.W*s, next.H*s));
                        ctx.FillRectangle(Ui.Warn, new Rect(-7,-1,14,2));
                        ctx.FillRectangle(Ui.Warn, new Rect(-1,-7,2,14));
                    }
                }
                // label stays upright whatever the rotation
                var label = $"{a.W.ToString("0.#", CultureInfo.InvariantCulture)} x {a.H.ToString("0.#", CultureInfo.InvariantCulture)} {Unit}"
                    + (a.Rot != 0 ? $"  {a.Rot:0}°" : "");
                var top = cy - h / 2;
                var above = HeatBitmap != null && top >= 26;
                Text(ctx, label, new Point(cx - w / 2 + 6, top + (above ? -22 : 4)), ink, 12, HeatBitmap != null);
            }

        }

        private void DrawMarker(DrawingContext ctx)
        {
            if (Pen is { } p)
            {
                var (s, ox, oy) = Fit();
                var surface = new Rect(ox, oy, SurfaceWidth * s, SurfaceHeight * s);
                var pp = new Point(ox + p.X * s, oy + p.Y * s);
                ctx.DrawLine(Guides, new Point(pp.X, surface.Top), new Point(pp.X, surface.Bottom));
                ctx.DrawLine(Guides, new Point(surface.Left, pp.Y), new Point(surface.Right, pp.Y));
                ctx.DrawEllipse(Ui.Bg, null, pp, 8, 8);
                var size = PenDown ? 10 : 7;
                ctx.FillRectangle(PenDown ? Ui.Warn : Ui.Strong, new Rect(pp.X - size / 2.0, pp.Y - size / 2.0, size, size));
            }
        }

        private void Text(DrawingContext ctx, string text, Point at, IBrush brush, double size, bool backing = false)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Ui.Mono), size, brush);
            if (backing)
            {
                at = new Point(Math.Clamp(at.X, 4, Math.Max(4, Bounds.Width - ft.Width - 4)),
                               Math.Clamp(at.Y, 2, Math.Max(2, Bounds.Height - ft.Height - 2)));
                ctx.FillRectangle(Ui.Bg, new Rect(at.X - 4, at.Y - 2, ft.Width + 8, ft.Height + 4));
            }
            ctx.DrawText(ft, at);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (Area == null) return;
            dragStart = e.GetPosition(this);
            dragOrigin = (Area.X, Area.Y);
            e.Pointer.Capture(this);
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (dragStart is not { } start || Area == null) return;
            var (s, _, _) = Fit();
            var d = e.GetPosition(this) - start;
            var x = dragOrigin.x + d.X / s;
            var y = dragOrigin.y + d.Y / s;

            // ctrl: snap to 1 unit, shift: lock axis
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                if (Math.Abs(d.X) > Math.Abs(d.Y)) y = dragOrigin.y; else x = dragOrigin.x;
            }
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                x = Math.Round(x);
                y = Math.Round(y);
            }

            if (Clamp)
            {
                var hw = Area.W / 2;
                var hh = Area.H / 2;
                x = Math.Clamp(x, Math.Min(hw, SurfaceWidth - hw), Math.Max(hw, SurfaceWidth - hw));
                y = Math.Clamp(y, Math.Min(hh, SurfaceHeight - hh), Math.Max(hh, SurfaceHeight - hh));
            }

            Area.X = x;
            Area.Y = y;
            InvalidateVisual();
            AreaMoved?.Invoke();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            dragStart = null;
            e.Pointer.Capture(null);
            Cursor = Cursor.Default;
        }
    }
}
