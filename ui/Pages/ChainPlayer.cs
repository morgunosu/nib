using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Nib.Pages;

// All positions, frames and taps share the .osr song clock. Speed converts
// wall time only, including DT/HT exactly once.
internal sealed class ChainPlayer : UserControl
{
    readonly MapReview.Review data;
    readonly MapReview.Miss[] chain;
    readonly double rate, start, end;
    readonly Field field;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly TextBlock clock = Ui.T(""), tap = Ui.T(""), status = Ui.T("");
    readonly Button toggle;
    readonly Slider seek;
    readonly List<Button> notes = [];
    readonly List<TextBlock> keys = [];
    double speed = .25, position;
    long last;
    int selected = -1;
    bool updating, loop = true;

    internal static void Open(Window owner, MapReview.Latest play, List<int> group)
    {
        var player = new ChainPlayer(play,group);
        var window = new Window
        {
            Title = "nib  /  note lock", Width = 864, Height = 654, MinWidth = 700, MinHeight = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = player
        };
        window.AddHandler(InputElement.KeyDownEvent, (_,e) =>
        {
            switch (e.Key)
            {
                case Key.Space: player.Toggle(); break;
                case Key.Left: player.Step(-1); break;
                case Key.Right: player.Step(1); break;
                case Key.Escape: window.Close(); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        window.Opened += (_,_) => player.Play();
        window.Deactivated += (_,_) => player.Pause();
        window.Closed += (_,_) => player.Pause();
        _ = window.ShowDialog(owner);
    }

    internal ChainPlayer(MapReview.Latest play, List<int> group)
    {
        data = play.Data;
        chain = group.Select(i => data.Misses[i]).ToArray();
        rate = Osu.Rate(play.Replay.Mods);
        start = chain.Min(m => Math.Min(m.T,m.Tap ?? m.T)) - 380*rate;
        end = chain.Max(m => Math.Max(m.T,m.Tap ?? m.T)) + 280*rate;
        field = new Field(data,chain,start,end,rate);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(14) };
        Content = layout;
        var title = Ui.T(play.Map.Name,"dim");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var head = new DockPanel { Margin = new Thickness(0,0,0,10) };
        var label = Ui.H($"note lock   #{chain[0].Number} – #{chain[^1].Number}   ");
        DockPanel.SetDock(label,Dock.Left);
        head.Children.Add(label);
        head.Children.Add(title);
        layout.Children.Add(head);
        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,214") };
        Grid.SetRow(main,1);
        layout.Children.Add(main);
        main.Children.Add(field);
        var side = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetColumn(side,2);
        main.Children.Add(side);
        side.Children.Add(Ui.T("object  note  /  jump", "dim"));
        var numbers = data.Targets.ToDictionary(o => o.Number, o => o.ComboNumber);
        var list = Ui.Col();
        list.Margin = new Thickness(0,4);
        list.Spacing = 2;
        foreach (var m in chain)
        {
            string why = m.BlockedBy is int id ? $"from #{id}" : "first miss";
            var b = Ui.B($"#{m.Number,-5} {numbers[m.Number],3}  {why}", () => Seek(m.Tap ?? m.T));
            b.MinHeight = 24;
            b.Padding = new Thickness(9,3);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(b,$"object #{m.Number} · circle {numbers[m.Number]} · {m.Evidence}");
            notes.Add(b);
            list.Children.Add(b);
        }
        var scroll = Ui.Scroll(list);
        Grid.SetRow(scroll,1);
        side.Children.Add(scroll);
        var lamps = Ui.Row();
        foreach (string name in new[] { "k1", "k2", "m1", "m2" })
        {
            var k = Ui.T(name);
            k.Padding = new Thickness(10,6);
            keys.Add(k);
            lamps.Children.Add(k);
        }
        status.TextWrapping = TextWrapping.Wrap;
        var footer = Ui.Col(status,Ui.T("held inputs","dim"),lamps,tap);
        Grid.SetRow(footer,2);
        side.Children.Add(footer);
        seek = Ui.Scrub(start, end, start, frames: ticks => Step(Math.Sign(ticks), Math.Abs(ticks)));
        seek.PropertyChanged += (_,e) =>
        {
            if (e.Property == Slider.ValueProperty && !updating) Seek(seek.Value);
        };
        toggle = Ui.B("play",Toggle,"primary");
        toggle.Width = 66;
        var controls = Ui.Row(toggle,Ui.B("restart",()=>{Set(start); Play();}),
            Ui.B("< frame",()=>Step(-1)),Ui.B("frame >",()=>Step(1)));
        var rates = new List<Button>();
        foreach (double value in new[] { .1,.25,.5,1.0 })
        {
            var b = Ui.B(value.ToString("0.##",CultureInfo.InvariantCulture)+"x",() =>
            {
                speed = value;
                last = Stopwatch.GetTimestamp();
                for (int i=0;i<rates.Count;i++) rates[i].Classes.Set("primary", (double)rates[i].Tag! == speed);
            });
            b.Tag = value;
            b.Classes.Set("primary",value==speed);
            rates.Add(b);
            controls.Children.Add(b);
        }
        controls.Children.Add(Ui.Check("loop",()=>loop,v=>loop=v));
        var zoom = Ui.Check("zoom",()=>field.Zoom,v=>{ field.Zoom=v; field.InvalidateVisual(); });
        var caption = Ui.Row(clock, zoom, Ui.T(Palette.White ? "amber start   indigo chain   blue cursor   red tap" : "amber start   blue chain   green cursor   red tap","dim"));
        var bottom = Ui.Col(caption,seek,controls);
        bottom.Margin = new Thickness(0,10,0,0);
        Grid.SetRow(bottom,2);
        layout.Children.Add(bottom);
        timer.Tick += (_,_) => Advance();
        DetachedFromVisualTree += (_,_) => Pause();
        Set(start);
    }

    void Toggle() { if (timer.IsEnabled) Pause(); else Play(); }
    internal void Play()
    {
        if (position >= end) Set(start);
        last = Stopwatch.GetTimestamp();
        toggle.Content = "pause";
        timer.Start();
    }
    internal void Pause() { timer.Stop(); toggle.Content = "play"; }
    void Advance()
    {
        long now = Stopwatch.GetTimestamp();
        double t = position + Stopwatch.GetElapsedTime(last,now).TotalMilliseconds * rate * speed;
        last = now;
        if (t >= end)
        {
            if (loop) t = start + (t-start)%(end-start);
            else Pause();
        }
        Set(t);
    }
    internal double Position => position;
    internal void Seek(double t) { Pause(); Set(t); }
    internal void Step(int direction, int count = 1)
    {
        double t = position;
        for (int n = 0; n < count; n++)
        {
            int i = MapReview.FrameAt(data.Track, direction < 0 ? Math.BitDecrement(t) : t);
            if (direction > 0) i++;
            t = i < 0 ? start : i >= data.Track.Count ? end : data.Track[i].T;
            if (t <= start || t >= end) break;
        }
        Seek(t);
    }

    void Set(double t)
    {
        position = Math.Clamp(t,start,end);
        updating = true;
        seek.Value = position;
        updating = false;
        field.Time = position;
        field.InvalidateVisual();
        var stamp = TimeSpan.FromMilliseconds(Math.Max(0,position));
        clock.Text = $"{(int)stamp.TotalMinutes}:{stamp.Seconds:00}.{stamp.Milliseconds:000}";
        int f = MapReview.FrameAt(data.Track,position);
        int mask = f < 0 || position > data.Track[^1].T ? 0 : data.Held[f];
        for (int i=0;i<keys.Count;i++)
        {
            bool down = (mask & (1<<i)) != 0;
            keys[i].Background = down ? Ui.Acc : Ui.Bg2;
            keys[i].Foreground = down ? Ui.Bg : Ui.Dim;
        }
        int j = data.Presses.BinarySearch(position);
        if (j < 0) j = ~j-1;
        tap.Text = j < 0 || data.Presses[j]<start ? "last tap   –" :
            $"last tap  {data.TapKeys[j]}  {(position-data.Presses[j])/rate:0} ms ago";
        int active = 0;
        for (int i=1;i<chain.Length;i++)
            if (Math.Abs(position-(chain[i].Tap ?? chain[i].T)) < Math.Abs(position-(chain[active].Tap ?? chain[active].T))) active=i;
        if (selected == active) return;
        if (selected >= 0) notes[selected].Classes.Remove("primary");
        selected = active;
        notes[active].Classes.Add("primary");
        Dispatcher.UIThread.Post(() =>
        {
            if (selected == active && VisualRoot != null) notes[active].BringIntoView();
        }, DispatcherPriority.Loaded);
        var m = chain[active];
        status.Text = $"#{m.Number}  {m.Reason}?\n{m.Evidence}";
    }

    sealed class Field : Control
    {
        readonly MapReview.Review data;
        readonly MapReview.Target[] targets;
        readonly HashSet<int> ids;
        readonly int first;
        readonly double rate, cx, cy, width, height;
        public bool Zoom = true;
        readonly Dictionary<int,FormattedText> labels = [];
        readonly Pen trail = new(Ui.Acc,3), pulse = new(Ui.Err,3);
        readonly Pen root = new(Ui.Warn,3), effect = new(Ui.Blue,3), context = new(Ui.Line,2);
        public double Time;
        public Field(MapReview.Review data, MapReview.Miss[] chain, double start, double end, double rate)
        {
            this.data=data;
            this.rate=rate;
            ids=chain.Select(m=>m.Number).ToHashSet();
            first=chain[0].Number;
            targets=data.Targets.Where(o=>o.T>=start-120*rate && o.T<=end+330*rate).ToArray();
            // One fixed view for the whole clip: moving the camera during
            // playback would make a stationary cursor look like a jump.
            double x0=chain.Min(m=>m.X), x1=chain.Max(m=>m.X);
            double y0=chain.Min(m=>m.Y), y1=chain.Max(m=>m.Y);
            void Include(double x,double y)
            {
                if (!double.IsFinite(x+y)) return;
                x0=Math.Min(x0,x); x1=Math.Max(x1,x);
                y0=Math.Min(y0,y); y1=Math.Max(y1,y);
            }
            for (int i=Math.Max(0,MapReview.FrameAt(data.Track,start));i<data.Track.Count && data.Track[i].T<=end;i++)
                Include(data.Track[i].X,data.Track[i].Y);
            var last=Aim.At(data.Track,end);
            Include(last.X,last.Y);
            cx=(x0+x1)/2;
            cy=(y0+y1)/2;
            width=Math.Max(140,x1-x0);
            height=Math.Max(108,y1-y0);
            var face = new Typeface(Ui.Mono);
            foreach (var o in targets)
                labels[o.Number] = new FormattedText(o.ComboNumber.ToString(),CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,face,17,ids.Contains(o.Number) ? Ui.Fg : Ui.Dim);
        }

        public override void Render(DrawingContext c)
        {
            using var clip = c.PushClip(new Rect(Bounds.Size));
            c.FillRectangle(Ui.Bg1,new Rect(Bounds.Size));
            double pad = data.Radius+18;
            double scale = Math.Min(Bounds.Width/((Zoom ? width : 512)+2*pad),Bounds.Height/((Zoom ? height : 384)+2*pad));
            if (scale<=0 || !double.IsFinite(scale)) return;
            Point At(double x,double y) => new(Bounds.Width/2+(x-(Zoom ? cx : 256))*scale,
                Bounds.Height/2+(y-(Zoom ? cy : 192))*scale);
            double radius = data.Radius*scale;
            // Draw the nearest target last so dense stacks stay readable.
            for (int pass=0;pass<2;pass++)
            for (int i=targets.Length-1;i>=0;i--)
            {
                var o=targets[i];
                double dt=(o.T-Time)/rate;
                if (dt < -120 || dt > 330 || !double.IsFinite(o.X+o.Y)) continue;
                if ((pass==1) != (Math.Abs(dt)<45)) continue;
                var pt=At(o.X,o.Y);
                var pen=o.Number==first ? root : ids.Contains(o.Number) ? effect : context;
                using var alpha=c.PushOpacity(Math.Clamp(dt<0 ? 1+dt/120 : (330-dt)/120,.12,1));
                if (dt>0 && pen!=context)
                {
                    double ring=radius*(1+dt/270);
                    using var fade=c.PushOpacity(.4);
                    c.DrawEllipse(null,pen,pt,ring,ring);
                }
                c.DrawEllipse(Ui.Bg,pen,pt,radius,radius);
                if (pass==0 || !ids.Contains(o.Number))
                {
                    var text=labels[o.Number];
                    c.DrawText(text,new Point(pt.X-text.Width/2,pt.Y-text.Height/2));
                }
            }
            int begin=MapReview.FrameAt(data.Track,Time-200*rate);
            Point? prev=null;
            for (int i=Math.Max(0,begin);i<data.Track.Count && data.Track[i].T<=Time;i++)
            {
                var p=data.Track[i];
                if (!double.IsFinite(p.X+p.Y)) continue;
                var pt=At(p.X,p.Y);
                if (prev is {} a) c.DrawLine(trail,a,pt);
                prev=pt;
            }
            var cursor=Aim.At(data.Track,Time);
            if (!double.IsFinite(cursor.X+cursor.Y)) return;
            var pos=At(cursor.X,cursor.Y);
            if (prev is {} last) c.DrawLine(trail,last,pos);
            int j=data.Presses.BinarySearch(Time);
            for (int k=j<0 ? ~j-1 : j;k>=0 && Time-data.Presses[k]<145*rate;k--)
            {
                double age=(Time-data.Presses[k])/(145*rate);
                var p=Aim.At(data.Track,data.Presses[k]);
                if (!double.IsFinite(p.X+p.Y)) continue;
                var pt=At(p.X,p.Y);
                using var fade=c.PushOpacity(1-age);
                c.DrawEllipse(Ui.Err,null,pt,4,4);
                c.DrawEllipse(null,pulse,pt,10+age*17,10+age*17);
            }
            c.DrawEllipse(Ui.Acc,null,pos,6,6);
            c.DrawEllipse(Ui.Bg,null,pos,2,2);
            // Keep the current number readable even when the cursor crosses it.
            foreach (var o in targets)
            {
                if (!ids.Contains(o.Number) || Math.Abs(o.T-Time)>=45*rate || !double.IsFinite(o.X+o.Y)) continue;
                var pt=At(o.X,o.Y);
                var text=labels[o.Number];
                double y=pt.Y-text.Height/2;
                if (Math.Abs(pt.X-pos.X)<text.Width/2+9 && Math.Abs(pt.Y-pos.Y)<text.Height/2+9)
                    y = pos.Y >= pt.Y ? pt.Y-text.Height-10 : pt.Y+10;
                var label = new Point(pt.X-text.Width/2,y);
                c.FillRectangle(Ui.Bg,new Rect(label,new Size(text.Width,text.Height)));
                c.DrawText(text,label);
            }
        }
    }
}
