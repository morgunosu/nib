using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Nib.Pages;

public sealed partial class LabPage
{
    private MapReview.Latest? latestPlay;
    private string latestError = "";
    private bool loadingLatest;
    private int selectedMiss;
    private StackPanel? latestPanel;

    internal StackPanel LastReplayCard()
    {
        latestPanel = Ui.Col();
        ShowLatest();
        return latestPanel;
    }

    private async void ReadLatest()
    {
        if (loadingLatest) return;
        loadingLatest = true;
        latestError = "";
        latestPlay = null;
        selectedMiss = 0;
        ShowLatest();
        try { latestPlay = await Task.Run(MapReview.ReadLatest); }
        catch (Exception e) { latestError = e.Message; }
        loadingLatest = false;
        ShowLatest();
    }

    private void ShowLatest()
    {
        if (latestPanel is not { } panel) return;
        panel.Children.Clear();
        var button = Ui.B(loadingLatest ? "reading..." : "last replay", ReadLatest, "primary");
        button.IsEnabled = !loadingLatest;
        ToolTip.SetTip(button, "latest own osu!standard play by score time · stable + lazer · F2 saves failed attempts");
        panel.Children.Add(Ui.Row(button, Ui.T("miss analysis   /   timing + aim", "dim")));
        if (latestError.Length > 0) panel.Children.Add(Line(latestError, Ui.Warn));
        if (latestPlay != null) panel.Children.Add(ReviewCard(latestPlay));
    }

    private static TextBlock Line(string text, IBrush color)
    {
        var label = Ui.T(text);
        label.Foreground = color;
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    internal Control ReviewCard(MapReview.Latest play, int? initial = null) =>
        ScoreCard(play, initial ?? selectedMiss, i => selectedMiss = i);

    internal static Control ScoreCard(MapReview.Latest play, int initial = 0, Action<int>? remember = null)
    {
        int selectedMiss = initial;
        var (map, rp, data, count) = play;
        var misses = data.Misses;
        var mods = StatsPage.ModText(rp.Mods);
        var root = Ui.Col(Line(map.Name, Ui.Fg),
            Line($"{rp.Played.ToLocalTime():dd.MM HH:mm}   {(double.IsFinite(rp.LazerAccuracy) ? "lazer" : "stable")}   {rp.Player}   {(mods.Length == 0 ? "nm" : mods)}   {rp.Accuracy:0.00%}   max {rp.Combo}x   {count}/{map.Objects.Count} objects", Ui.Dim));
        if (rp.NMiss == 0)
        {
            root.Children.Add(Line("0 misses recorded · slider breaks may still affect combo", Ui.Acc));
            if (data.Keys.Length > 0) root.Children.Add(Line(data.Keys, Ui.Dim));
            return root;
        }
        var total = Line(play.MissSummary, Ui.Warn);
        ToolTip.SetTip(total, play.MissTip);
        root.Children.Add(total);
        if (misses.Count == 0)
        {
            root.Children.Add(Line("no reliable locations in the replay frames", Ui.Fg));
            return root;
        }
        root.Children.Add(Line(string.Join("   ", misses.GroupBy(m => m.Reason).OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key.Replace(' ', '\u00a0')}\u00a0×{g.Count()}")), Ui.Fg));
        // A short burst is more useful to revisit than a whole third of the map.
        int best = 0, size = 1;
        for (int i = 0, j = 0; i < misses.Count; i++)
        {
            while (j < misses.Count && misses[j].T-misses[i].T <= 10000) j++;
            if (j-i > size) (best,size) = (i,j-i);
        }
        var chains = MapReview.LockChains(misses);
        var strip = new MissStrip(map, misses) { Height = 44 };
        ToolTip.SetTip(strip, "map time · grey bars show object density · select the nearest marker");
        var detail = Ui.Col();
        if (size > 1)
        {
            string stamp = StatsMath.Clock(misses[best].T/1000);
            root.Children.Add(Ui.Row(Ui.B($"jump to {stamp}", () => Select(best)),
                Ui.T($"{size} moments within 10 s of map time", "dim")));
        }
        if (chains.Count > 0)
        {
            var links = new WrapPanel();
            links.Children.Add(Line("possible note locks   ", Ui.Blue));
            foreach (var chain in chains)
            {
                int first = chain[0];
                var start = misses[first];
                var link = Ui.B($"{StatsMath.Clock(start.T/1000)}  #{start.Number}  +{chain.Count-1}", () => Select(first));
                link.Margin = new Thickness(0,0,6,3);
                ToolTip.SetTip(link, $"first miss · {start.Reason} · {chain.Count-1} possible follow-up misses");
                links.Children.Add(link);
            }
            root.Children.Add(links);
        }
        root.Children.Add(strip);
        root.Children.Add(detail);
        void Select(int index)
        {
            selectedMiss = (index + misses.Count) % misses.Count;
            var group = chains.FirstOrDefault(c => c.Contains(selectedMiss));
            remember?.Invoke(selectedMiss);
            strip.Chain = group;
            strip.Selected = selectedMiss;
            strip.InvalidateVisual();
            detail.Children.Clear();
            var m = misses[selectedMiss];
            var obj = map.Objects[m.Number-1];
            var time = TimeSpan.FromMilliseconds(m.T);
            var stamp = $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds:000}";
            var pos = strip.Fraction(m.T);
            var part = pos < 1d/3 ? "opening" : pos < 2d/3 ? "middle" : "ending";
            string kind = obj.Spinner ? "spinner" : obj.Slider ? (rp.ModernLazer ? "slider head" : "slider") : "circle";
            detail.Children.Add(Ui.Row(Ui.B("<", () => Select(selectedMiss-1)), Ui.T($"marker {selectedMiss+1}/{misses.Count}"),
                Ui.B(">", () => Select(selectedMiss+1)), Ui.T($"{stamp}   {part} {pos:0%}   #{m.Number}   {kind}")));
            if (group != null)
            {
                var start = misses[group[0]];
                var chainBar = new WrapPanel();
                var watch = Ui.B("watch chain", () =>
                {
                    if (TopLevel.GetTopLevel(root) is Window owner) ChainPlayer.Open(owner,play,group);
                }, "primary");
                watch.Margin = new Thickness(0,0,10,3);
                ToolTip.SetTip(watch,"slow motion · numbered circles, cursor and recorded inputs · space to pause");
                chainBar.Children.Add(watch);
                foreach (int k in group)
                {
                    var note = misses[k];
                    bool first = k == group[0];
                    var pick = Ui.B(first ? $"start  #{note.Number}  {start.Reason}?" : $"#{note.Number}",
                        () => Select(k), k == selectedMiss ? "primary" : null);
                    pick.Margin = new Thickness(0,0,5,3);
                    ToolTip.SetTip(pick, first ? "possible first miss" : $"#{note.BlockedBy} was still open at this tap");
                    chainBar.Children.Add(pick);
                    if (first) chainBar.Children.Add(Line("  possible effects   ", Ui.Blue));
                }
                detail.Children.Add(chainBar);
            }
            var frame = new StatsPage.ReplayView(data,m) { Height = 186 };
            var facts = Ui.Col(Line(m.Reason + "?", Ui.Warn), Line(m.Evidence, Ui.Fg), Line(m.Reason switch
            {
                "overshoot" => "cursor went past the target along the jump",
                "undershoot" => "cursor was still short of the target at the tap",
                "early tap" => "press landed before the hit window opened",
                "late tap" => "press landed after the hit window closed",
                "possible note lock" => group == null ? "earlier object was hit later · no starting miss identified" :
                    $"first miss #{misses[group[0]].Number} · tap may have been blocked by #{m.BlockedBy}",
                "no separate tap" => "check the previous note and your key release",
                "low rotation" => "check the held input and rotation around the centre",
                _ => "check the cursor path against the circle at the tap"
            }, Ui.Dim));
            ToolTip.SetTip(frame, "amber target · red taps · cursor dot");
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,12,*") };
            grid.Children.Add(frame);
            Grid.SetColumn(facts,2);
            grid.Children.Add(facts);
            detail.Children.Add(grid);
            double rate = Osu.Rate(rp.Mods);
            double offset = (m.Tap ?? m.T)-m.T;
            var slider = Ui.Scrub(Math.Min(-300,offset), m.SeekEnd, offset, rate);
            var read = Ui.T("");
            void Seek(double value)
            {
                frame.Offset = value;
                frame.InvalidateVisual();
                read.Text = $"{value/rate:+0;-0;0} ms from beat";
            }
            slider.PropertyChanged += (_,e) => { if (e.Property == Slider.ValueProperty) Seek(slider.Value); };
            Seek(offset);
            detail.Children.Add(slider);
            var bar = Ui.Row(read, Ui.B("beat", () => slider.Value = 0));
            if (m.Tap != null) bar.Children.Add(Ui.B("tap", () => slider.Value = offset));
            if (Core.I.Tablet != null && Core.I.Profile != null)
            {
                var status = Line("", Ui.Dim);
                var practice = Ui.B("practice 80%", async () =>
                {
                    try
                    {
                        if (Core.I.Profile is not {} p || Core.I.Tablet is not {} t) return;
                        int first = group == null ? m.Number : misses[group[0]].Number;
                        int last = group == null ? m.Number : misses[group[^1]].Number;
                        var set = await Task.Run(() => MapReview.Practice(map, Math.Max(1,first-5),
                            Math.Min(map.Objects.Count,last+5), rp.Mods, .8));
                        if (!bar.IsEffectivelyVisible || !bar.IsAttachedToVisualTree() || t != Core.I.Tablet) return;
                        var window = new PlayWindow(set,p.Clone(),t);
                        window.Finished += result => status.Text = result.Completed ? $"aim {result.Accuracy:0.0%}" : "stopped";
                        window.Show();
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
                });
                ToolTip.SetTip(practice, "aim only · nearby objects at 80% of replay speed · esc to stop");
                bar.Children.Add(practice);
                facts.Children.Add(status);
            }
            detail.Children.Add(bar);
        }
        strip.PointerPressed += (_,e) =>
        {
            double x = e.GetPosition(strip).X / Math.Max(1,strip.Bounds.Width);
            Select(Enumerable.Range(0,misses.Count).MinBy(i => Math.Abs(strip.Fraction(misses[i].T)-x)));
        };
        Select(initial);
        return root;
    }

    private sealed class MissStrip(Beatmap map, List<MapReview.Miss> misses) : Control
    {
        public int Selected;
        public List<int>? Chain;
        public double Fraction(double t) => Math.Clamp((t-map.Objects[0].T)/Math.Max(1,map.Objects[^1].T-map.Objects[0].T),0,1);
        public override void Render(DrawingContext c)
        {
            double w = Bounds.Width;
            if (w < 8) return;
            c.FillRectangle(Ui.Bg,new Rect(Bounds.Size));
            Span<int> bins = stackalloc int[112];
            bins.Clear();
            int peak = 1;
            foreach (var o in map.Objects)
                peak = Math.Max(peak,++bins[(int)(Fraction(o.T)*(bins.Length-1))]);
            for (int i=0; i<bins.Length; ++i)
            {
                double h = 2 + 26d*bins[i]/peak;
                c.FillRectangle(Ui.Line,new Rect(i*w/bins.Length,40-h,Math.Max(1,w/bins.Length-2),h));
            }
            double X(double t) => 3 + (w-6)*Fraction(t);
            foreach (var m in misses) c.FillRectangle(Ui.Err,new Rect(X(m.T)-1,10,3,30));
            if (Chain is { } group)
            {
                double start = X(misses[group[0]].T), end = X(misses[group[^1]].T);
                c.FillRectangle(Ui.Blue,new Rect(Math.Max(0,start-3),1,end-start+6,6));
            }
            c.FillRectangle(Ui.Warn,new Rect(X(misses[Selected].T)-3,2,6,40));
        }
    }
}
