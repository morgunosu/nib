using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nib.Pages;

// Each column pair describes the same physical pen sample, in tablet mm.
internal sealed class PenTrace(double[][] samples) : Control
{
    private static readonly string[] Names = ["quiet auto 3", "quiet auto 5", "quiet auto 8", "radial follow 1 mm", "predict .7 at +0.5 ms", "current profile"];
    private static readonly IBrush Raw = Palette.Ink("#c3c8d2","#56647d");
    private static readonly IBrush Smooth = Palette.Ink("#ffb654","#c0500d");
    private int column = samples[0].Length >= 15 ? 13 : 5, index = samples.Length - 1;
    private double zoom = 1;
    private int axis;
    private bool raw = true, filtered = true, smooth = true;
    private readonly Point[] curve = new Point[samples.Length];
    private readonly double minX = samples.Min(p=>p[1]), minY = samples.Min(p=>p[2]);
    private readonly double maxX = samples.Max(p=>p[1]), maxY = samples.Max(p=>p[2]);

    // Older cores had only timestamps. New captures also mark short lifts.
    private bool StartsStroke(int i) => i == 0 || (samples[i].Length >= 16 && samples[i][15] != 0)
        || samples[i][0] - samples[i - 1][0] >= 30;

    private void SmoothRaw(int ms)
    {
        for (int i=0; i<samples.Length; i++)
        {
            var p = samples[i];
            double dt = i == 0 ? 0 : p[0]-samples[i-1][0];
            var pos = new Point(p[1],p[2]);
            if (StartsStroke(i)) curve[i] = pos;
            else
            {
                var prev = curve[i-1];
                double a = 1-Math.Exp(-Math.Max(0,dt)/ms);
                curve[i] = new Point(prev.X+(pos.X-prev.X)*a,prev.Y+(pos.Y-prev.Y)*a);
            }
        }
    }

    public static Control Card(double[][]? preview = null)
    {
        var result = Ui.Col();
        var title = Ui.H("filter replay");
        title.Margin = default;
        title.VerticalAlignment = VerticalAlignment.Center;
        var hint = Ui.T("press record, then move the cursor with your pen for 4 seconds", "dim");
        hint.TextWrapping = TextWrapping.Wrap;
        var status = Ui.T("", "dim");
        var button = Ui.B("record", () => { }, "primary");
        var header = Ui.Row(title, button, status);
        header.Spacing = 14;
        void Show(double[][] points)
        {
            if (points.Length < 2) { status.Text = "no pen movement recorded"; return; }
            var trace = new PenTrace(points) { Height = 260 };
            if (trace.maxX-trace.minX < .01 && trace.maxY-trace.minY < .01)
            {
                status.Text = "pen stayed still · try a wider stroke";
                return;
            }
            status.Text = $"{points.Length} reports   /   simulation";
            trace.SmoothRaw(10);
            var read = Ui.T("");
            read.TextWrapping = TextWrapping.Wrap;
            var slider = Ui.Scrub(0,points.Length-1,points.Length-1,discrete:true);
            var offsets = new Dictionary<int,(double Mean,double Max)>();
            void Refresh()
            {
                int k = trace.column;
                var p = points[trace.index];
                double Offset(double[] v) => Math.Sqrt(Math.Pow(v[k]-v[1],2)+Math.Pow(v[k+1]-v[2],2))*1000;
                if (!offsets.TryGetValue(k, out var stats))
                    offsets[k] = stats = (points.Average(Offset), points.Max(Offset));
                read.Text = $"{p[0]:0.0} ms    filter shift {Offset(p):0.0} µm    mean {stats.Mean:0.0} µm    max {stats.Max:0.0} µm";
                trace.InvalidateVisual();
            }
            slider.ValueChanged += (_,_) => { trace.index = (int)slider.Value; Refresh(); };
            var names = points[0].Length >= 15 ? Names : Names[..^1];
            var filter = Ui.Combo(names, Names[(trace.column-3)/2], v =>
            {
                int i = Array.IndexOf(Names,v);
                if (i >= 0) { trace.column = 3+2*i; Refresh(); }
            },210);
            var amount = Ui.Combo(new[]{2,5,10,20,40},10,ms =>
            {
                if (ms > 0) { trace.SmoothRaw(ms); trace.InvalidateVisual(); }
            },76);
            var mag = Ui.Combo(new[]{1,4,16,64},1,z => { trace.zoom=z; trace.InvalidateVisual(); },76);
            var clear = Ui.B("clear", () => { result.Children.Clear(); status.Text = ""; });
            var options = new WrapPanel();
            foreach (var group in new Control[] { Ui.Row(Ui.T("filter","dim"),filter),
                Ui.Row(Ui.T("smooth","dim"),amount,Ui.T("ms","dim")), Ui.Row(Ui.T("zoom","dim"),mag),clear })
            {
                group.Margin = new Thickness(0,0,16,4);
                options.Children.Add(group);
            }
            Control Key(string text, IBrush color, Func<bool> get, Action<bool> set)
            {
                var check = Ui.Check(text,get,on => { set(on); trace.InvalidateVisual(); });
                return Ui.Row(new Border { Background=color, Width=24, Height=3, VerticalAlignment=VerticalAlignment.Center },check);
            }
            var legend = Ui.Row(Key("raw pen",Raw,()=>trace.raw,v=>trace.raw=v),
                Key("filtered",Ui.Acc,()=>trace.filtered,v=>trace.filtered=v),
                Key("smooth only",Smooth,()=>trace.smooth,v=>trace.smooth=v));
            legend.Spacing = 22;
            Action<int> active = _ => { };
            var views = Ui.Tabs(["path","x / time","y / time"], i =>
            {
                trace.axis = i;
                active(i);
                trace.InvalidateVisual();
            },out active);
            active(0);
            var key = new WrapPanel();
            views.Margin = new Thickness(0,0,20,0);
            key.Children.AddRange([views,legend]);
            result.Children.AddRange([options,key,trace,slider,read]);
            Refresh();
        }
        if (preview != null) Show(preview);
        button.Click += async (_,_) =>
        {
            button.IsEnabled = false;
            result.Children.Clear();
            try
            {
                status.Text = "recording · move your pen now";
                var rows = await Core.I.RecordPen();
                var points = await Task.Run(() => rows.Select(r => r.Split(' ').Select(v => double.Parse(v,CultureInfo.InvariantCulture)).ToArray())
                    .Where(a => a.Length is 13 or 15 or 16 && a.All(double.IsFinite)).ToArray());
                if (points.Any(p => p.Length != points[0].Length)) throw new InvalidDataException("incomplete capture");
                Show(points);
            }
            catch (Exception ex) { status.Text = ex is TimeoutException ? "no response · check core version" : ex.Message; }
            finally { button.IsEnabled = true; }
        };
        var card = Ui.Col(header,hint,result);
        return card;
    }

    public override void Render(DrawingContext c)
    {
        try
        {
            double w = Math.Max(.2,maxX-minX), h = Math.Max(.2,maxY-minY);
            double duration = Math.Max(1,samples[^1][0]-samples[0][0])/zoom;
            double from = Math.Clamp(samples[index][0]-duration/2,samples[0][0],
                Math.Max(samples[0][0],samples[^1][0]-duration));
            double scale = zoom*.9*Math.Min(Bounds.Width/w,Bounds.Height/h);
            double x = zoom == 1 ? (minX+maxX)/2 : samples[index][1];
            double y = zoom == 1 ? (minY+maxY)/2 : samples[index][2];
            using var clip = c.PushClip(new Rect(Bounds.Size));
            c.FillRectangle(Ui.Bg,new Rect(Bounds.Size));
            if (axis != 0)
            {
                double extent = axis == 1 ? w : h;
                double bottom = axis == 1 ? minX : minY;
                for (int i=0; i<=4; i++)
                {
                    double t = i/4.0;
                    double xx = 74+t*(Bounds.Width-124);
                    double yy = Bounds.Height-34-t*(Bounds.Height-52);
                    c.DrawLine(new Pen(Ui.Bg2,1),new Point(74,yy),new Point(Bounds.Width-50,yy));
                    Controls.Chart.Text(c,$"{from+t*duration:0} ms",xx,Bounds.Height-14,Ui.Dim,0,0);
                    Controls.Chart.Text(c,$"{bottom+t*extent:0.##} mm",66,yy,Ui.Dim,1,0);
                }
            }
            if (!raw && !filtered && !smooth)
                Controls.Chart.Text(c,"select a line above",Bounds.Width/2,Bounds.Height/2,Ui.Dim,0,0,13);
            void Draw(int k, IBrush brush, double width, double radius)
            {
                var path = new StreamGeometry();
                Point at = default;
                using (var g = path.Open())
                {
                    for (int i=0; i<=index; i++)
                    {
                        var p = samples[i];
                        var pos = k == 0 ? curve[i] : new Point(p[k],p[k+1]);
                        at = axis == 0
                            ? new Point(Bounds.Width/2+(pos.X-x)*scale,Bounds.Height/2+(pos.Y-y)*scale)
                            : new Point(74+(p[0]-from)/duration*(Bounds.Width-124),
                                Bounds.Height-34-(axis == 1 ? (pos.X-minX)/w : (pos.Y-minY)/h)*(Bounds.Height-52));
                        if (StartsStroke(i))
                        {
                            if (i > 0) g.EndFigure(false);
                            g.BeginFigure(at,false);
                        }
                        else g.LineTo(at);
                    }
                    g.EndFigure(false);
                }
                var pen = new Pen(brush,width,k == 1 ? DashStyle.Dash : null, lineJoin:PenLineJoin.Round);
                using var plot = c.PushClip(axis == 0 ? new Rect(Bounds.Size) :
                    new Rect(67,4,Math.Max(1,Bounds.Width-110),Math.Max(1,Bounds.Height-30)));
                c.DrawGeometry(null,pen,path);
                c.DrawEllipse(brush,null,at,radius,radius);
            }
            if (raw) Draw(1,Raw,4,6);
            if (smooth) Draw(0,Smooth,2.5,4.5);
            if (filtered) Draw(column,Ui.Acc,1.7,3);
        }
        catch { /* a damaged trace must not close the driver window */ }
    }
}
