using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nib.Pages;

public sealed partial class StatsPage
{
    private (string, int)? selectedMap;
    internal static Attempt AsAttempt(PlayRow x) => new(x.P.Played, x.P.Start, x.Session, x.P.Md5, x.P.Mods, x.P.Title,
        x.P.N300+x.P.N100+x.P.N50+x.P.NMiss, x.P.N300+x.P.N100+x.P.N50+x.P.NMiss, x, null);

    private static List<Attempt> Attempts(List<PlayRow> plays, List<FailRow> fails) =>
        plays.Select(AsAttempt)
            .Concat(fails.Select(f => new Attempt(f.S.Ended, f.S.Ended.AddMinutes(-f.Minutes), f.Session, f.S.Md5,
                f.S.Mods, f.S.Title, f.S.Judged, f.S.Objects, null, f))).OrderBy(x=>x.End).ToList();

    private Control Maps(StatsReport r)
    {
        var groups = Attempts(r.Rows, r.Fails).GroupBy(x=>x.Key).OrderByDescending(g=>g.Count())
            .ThenByDescending(g=>g.Last().End).ToList();
        if (groups.Count == 0) return Ui.T("no attempts yet", "dim");
        var list = Ui.Col();
        list.Spacing = 3;
        var detail = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        TextBlock? active = null;
        var labels = new Dictionary<(string, int),TextBlock>();
        var search = new TextBox { PlaceholderText = "find map or difficulty" };
        var left = Ui.Col(search, new ScrollViewer { Content = list, Height = 415 });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("220,12,*") };
        grid.Children.Add(left);
        Grid.SetColumn(detail,2);
        grid.Children.Add(detail);

        void Open(IGrouping<(string,int), Attempt> g)
        {
            if (active != null) active.Foreground = Ui.Fg;
            if (labels.TryGetValue(g.Key,out active)) active.Foreground = Ui.Acc;
            selectedMap = g.Key;
            detail.Content = MapCard(g.ToList(), r.Server.User?.Name ?? r.Player);
        }
        void Fill()
        {
            list.Children.Clear();
            labels.Clear();
            active = null;
            foreach (var g in groups.Where(g=>g.Last().Title.Contains(search.Text?.Trim() ?? "",StringComparison.OrdinalIgnoreCase)))
            {
                var a = g.Last();
                var name = Ui.T(a.Title);
                labels[g.Key] = name;
                if (g.Key == selectedMap) { active = name; name.Foreground = Ui.Acc; }
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                var summary = Ui.T($"{(a.Mods==0?"nm":ModText(a.Mods))}  {g.Count()} tries  {g.Count(x=>x.Pass!=null)} clear", "dim");
                var b = Ui.B("", ()=>Open(g));
                b.HorizontalAlignment = HorizontalAlignment.Stretch;
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.Content = Ui.Col(name,summary);
                ToolTip.SetTip(b,a.Title);
                list.Children.Add(b);
            }
        }
        search.TextChanged += (_,_)=>Fill();
        Fill();
        Open(groups.FirstOrDefault(g=>g.Key==selectedMap) ?? groups[0]);
        return grid;
    }

    private Control MapCard(List<Attempt> rows,string player)
    {
        var a = rows[^1];
        int total = rows.Max(x=>x.Total), passed = rows.Count(x=>x.Pass!=null);
        var heading = Ui.H(a.Title);
        heading.TextWrapping = TextWrapping.Wrap;
        var col = Ui.Col(heading,Ui.T($"{(ModText(a.Mods) is {Length:>0} m ? m : "nm")}   {total} objects   {passed}/{rows.Count} passes   ~{Dur(rows.Sum(x=>(x.End-x.Start).TotalMinutes))}", "dim"));
        if (total <= 0) { col.Children.Add(Ui.T("missing object count")); return col; }
        var zones = StatsMath.Sections(total,rows.Where(x=>x.Fail!=null).Select(x=>x.Count),passed);
        var pick = zones.OrderByDescending(z=>z.Ended).ThenByDescending(z=>z.Ended/(double)Math.Max(1,z.Reached)).First();
        var best = rows.Max(x=>x.Done);
        int firstPass = rows.FindIndex(x=>x.Pass!=null);
        var overview = Ui.T($"best {(best<0?"-":best.ToString("0.0%",Inv))}   {(firstPass<0?"no clear yet":$"first clear on try {firstPass+1}")}   {rows.Select(x=>x.Session).Distinct().Count()} sessions");
        overview.TextWrapping = TextWrapping.Wrap;
        var summary = Ui.T("");
        var chart = Ui.Col();
        chart.Spacing = 2;
        var controls = Ui.Col();
        var inspection = Ui.Col();
        var strip = new WrapPanel();
        var legend = Ui.T("objects judged · amber = ended here · accent = farther", "dim");
        legend.TextWrapping = TextWrapping.Wrap;
        col.Children.Add(overview);
        col.Children.Add(legend);
        col.Children.Add(strip);
        col.Children.Add(summary);
        col.Children.Add(controls);
        col.Children.Add(inspection);
        col.Children.Add(Ui.T("newest first · select a play for replay analysis", "dim"));
        col.Children.Add(new ScrollViewer { Content=chart, MaxHeight=340 });
        var select = Ui.Scrub(0,zones.Length-1,Array.IndexOf(zones,pick),discrete:true);
        strip.Children.Add(Ui.T("sections   ","dim"));
        foreach (var z in zones.Where(z=>z.Ended>0).OrderByDescending(z=>z.Ended).Take(4).OrderBy(z=>z.First))
            strip.Children.Add(Ui.B($"#{z.First}–{z.Last}",()=>select.Value=Array.IndexOf(zones,z)));
        col.Children.Insert(5,select);
        Beatmap? map = null;
        async Task<Beatmap> LocalMap()
        {
            map ??= await Task.Run(()=>MapReview.Load(a.Hash));
            if (map==null || map.Objects.Count!=total) throw new InvalidDataException("matching .osu missing from Songs");
            return map;
        }

        async Task Practice(int first,int last,double speed,TextBlock status, int rounds)
        {
            try
            {
                status.IsVisible=true;
                status.Text="loading map";
                var source=await LocalMap();
                var set=await Task.Run(()=>MapReview.Practice(source,first,last,a.Mods,speed));
                if (!status.IsAttachedToVisualTree() || !Visible) return;
                if (Core.I.Profile is not {} p || Core.I.Tablet is not {} t) {status.Text="connect a tablet first";return;}
                var scores = new List<string>();
                void Run()
                {
                    if (!status.IsAttachedToVisualTree() || !Visible || t != Core.I.Tablet) return;
                    var win = new PlayWindow(set,p.Clone(),t);
                    win.Finished += o =>
                    {
                        if (!o.Completed) { status.Text = "stopped"; return; }
                        scores.Add($"{o.Accuracy:0.0%}");
                        status.Text = $"aim {string.Join(" → ",scores)}   {o.Misses} misses   {o.MaxCombo}x";
                        if (scores.Count < rounds) Run();
                    };
                    status.Text = $"playing {scores.Count+1}/{rounds}";
                    win.Show();
                }
                Run();
            }
            catch(Exception ex){status.Text=ex.Message;}
        }
        var sectionLabel = Ui.T("");
        Control PracticeBar(int first,int last, bool section = false)
        {
            var status=Ui.T("", "dim");
            status.IsVisible=false;
            status.TextWrapping=TextWrapping.Wrap;
            var bar=new WrapPanel();
            bar.Children.Add(section ? sectionLabel : Ui.T($"aim #{first}–{last}  "));
            bool repeat=false;
            foreach(double speed in new[]{0.8,0.9,1.0})
                bar.Children.Add(Ui.B($"{speed*100:0}%",()=>_ = Practice(section ? pick.First : first,section ? pick.Last : last,speed,status,repeat ? 3 : 1)));
            bar.Children.Add(Ui.Check("3 runs",()=>repeat,v=>repeat=v));
            return Ui.Col(bar,status);
        }

        int request=0;
        async Task Inspect(Attempt x)
        {
            int id=++request;
            inspection.Children.Clear();
            var msg=Ui.T("reading replay", "dim");
            msg.TextWrapping=TextWrapping.Wrap;
            inspection.Children.Add(msg);
            try
            {
                var play = await Task.Run(() => MapReview.ReadScore(x,player));
                var report = play.Data;
                if(id!=request)return;
                msg.Text=$"{x.End.ToLocalTime():dd.MM HH:mm}   {report.Misses.Count} estimated misses   {x.Pass?.P.NMiss ?? x.Fail!.S.NMiss} recorded\n"+report.Keys;
                ToolTip.SetTip(msg,"estimated from frame positions and presses · slider heads only · timing in real ms · path efficiency = straight distance / path length");
                inspection.Children.Add(Ui.B("full replay analysis", () => OpenScore(x, play)));
                if(report.Misses.Count==0)return;
                int current=Math.Max(0,report.Misses.FindIndex(m=>m.Number>=pick.First && m.Number<=pick.Last));
                var body=Ui.Col();
                inspection.Children.Add(body);
                void Draw()
                {
                    var miss=report.Misses[current];
                    body.Children.Clear();
                    var frame=new ReplayView(report,miss) { Height=180 };
                    var time=Ui.Scrub(Math.Min(-300,(miss.Tap ?? miss.T)-miss.T),Math.Max(180,(miss.Tap ?? miss.T)-miss.T),0);
                    var read=Ui.T("0 ms");
                    time.PropertyChanged+=(_,e)=>{if(e.Property==Slider.ValueProperty){frame.Offset=time.Value;frame.InvalidateVisual();read.Text=$"{time.Value:0} ms";}};
                    body.Children.Add(Ui.Row(Ui.B("<",()=>{current=(current+report.Misses.Count-1)%report.Misses.Count;Draw();}),
                        Ui.T($"#{miss.Number}   {miss.Reason}?   {current+1}/{report.Misses.Count}"),
                        Ui.B(">",()=>{current=(current+1)%report.Misses.Count;Draw();}),read));
                    body.Children.Add(frame);
                    body.Children.Add(Ui.T("target in amber · taps in red · cursor dot · map time","dim"));
                    body.Children.Add(time);
                    body.Children.Add(PracticeBar(Math.Max(1,miss.Number-4),Math.Min(total,miss.Number+4)));
                }
                Draw();
            }
            catch(Exception ex){msg.Text=ex.Message;}
        }
        controls.Children.Add(PracticeBar(pick.First,pick.Last,section:true));
        var lanes = new List<AttemptLane>();
        void Update()
        {
            pick=zones[Math.Clamp((int)Math.Round(select.Value),0,zones.Length-1)];
            string chance = pick.Reached == 0 ? "-" : (1 - pick.Ended/(double)pick.Reached).ToString("0%",Inv);
            summary.Text=$"#{pick.First}–{pick.Last}   reached {pick.Reached}   ended {pick.Ended}   cleared {chance}";
            summary.Foreground = Ui.Warn;
            summary.TextWrapping=TextWrapping.Wrap;
            sectionLabel.Text = $"aim #{pick.First}\u2013{pick.Last}  ";
            foreach (var lane in lanes) lane.SetZone((pick.First-1d)/total,pick.Last/(double)total);
        }
        void BuildLanes()
        {
            foreach(var x in rows.AsEnumerable().Reverse())
            {
                var label=Ui.T($"{x.End.ToLocalTime():dd.MM HH:mm}  {(x.Pass?.Grade ?? "F"),2}");
                label.Foreground = x.Pass!=null ? Ui.Acc : Ui.Dim;
                var lane=new AttemptLane(x.Done,(pick.First-1d)/total,pick.Last/(double)total,x.Pass!=null) {Height=18};
                lanes.Add(lane);
                var row=Cols("124,*,64,57",label,lane,Num(x.Done<0?"-":x.Done.ToString("0.0%",Inv),null),Num($"{x.Count}",null));
                var b=Ui.B("",()=>_ = Inspect(x));
                b.Content=row;
                b.MinHeight=22;
                b.Padding=new Thickness(6,2);
                b.Background=Ui.Bg1;
                b.HorizontalAlignment=HorizontalAlignment.Stretch;
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                chart.Children.Add(b);
            }
        }
        BuildLanes();
        select.PropertyChanged+=(_,e)=>{if(e.Property==Slider.ValueProperty)Update();};
        Update();
        return Ui.Panel(col,10);
    }

    sealed class AttemptLane(double done,double start,double end,bool pass):Control
    {
        public void SetZone(double first, double last)
        {
            start = first;
            end = last;
            InvalidateVisual();
        }
        public override void Render(DrawingContext c)
        {
            double w=Math.Max(0,Bounds.Width-6);
            c.FillRectangle(Ui.Line,new Rect(3+start*w,0,Math.Max(2,(end-start)*w),18));
            if(done<0)return;
            var brush=pass||done>end?Ui.Acc:done>start?Ui.Warn:Ui.Dim;
            c.FillRectangle(brush,new Rect(3,7,w*done,4));
            c.FillRectangle(brush,new Rect(w*done,5,6,8));
        }
    }

    internal sealed class ReplayView(MapReview.Review data,MapReview.Miss miss):Control
    {
        public double Offset;
        private readonly double start = Math.Min(miss.T-300, (miss.Tap ?? miss.T)-60);
        private static int First<T>(List<T> values, double t, Func<T,double> time)
        {
            int lo=0, hi=values.Count;
            while(lo<hi)
            {
                int mid=(lo+hi)/2;
                if(time(values[mid])<t)lo=mid+1;
                else hi=mid;
            }
            return lo;
        }
        public override void Render(DrawingContext c)
        {
            try
            {
                using var clip=c.PushClip(new Rect(Bounds.Size));
                double pad=data.Radius+18;
                double s=Math.Min(Bounds.Height/(384+2*pad),Bounds.Width/(512+2*pad));
                Point At(double x,double y)=>new(Bounds.Width/2+(x-256)*s,Bounds.Height/2+(y-192)*s);
                c.FillRectangle(Ui.Bg,new Rect(Bounds.Size));
                c.DrawEllipse(null,new Pen(Ui.Warn,2),At(miss.X,miss.Y),data.Radius*s,data.Radius*s);
                var pen=new Pen(Ui.Acc,2);
                Point? last=null;
                for(int i=First(data.Track,start,p=>p.T);i<data.Track.Count;i++)
                {
                    var p=data.Track[i];
                    if(p.T>miss.T+Offset)break;
                    var pt=At(p.X,p.Y);
                    if(last is {} prev)c.DrawLine(pen,prev,pt);
                    last=pt;
                }
                for(int i=First(data.Presses,start,t=>t);i<data.Presses.Count;i++)
                {
                    double t=data.Presses[i];
                    if(t>miss.T+Offset)break;
                    var p=Aim.At(data.Track,t);
                    c.DrawEllipse(Ui.Err,null,At(p.X,p.Y),t==miss.Tap?6:3,t==miss.Tap?6:3);
                }
                var pos=Aim.At(data.Track,miss.T+Offset);
                c.DrawEllipse(Ui.Fg,null,At(pos.X,pos.Y),4,4);
            }
            catch { /* damaged replay */ }
        }
    }
}
