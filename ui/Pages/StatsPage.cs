using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nib.Controls;

namespace Nib.Pages;

/// <summary>
/// The player's own osu! plays, from osu!'s replays, on three tabs. days: today, the week, the streak and the totals,
/// a calendar of plays per day, the list of days and the picked one with its plays. progress: the last 7 days against
/// the 7 before, a number by day (accuracy, ur, aim, stars, form, time, plays), personal bests, accuracy by star
/// rating. hand &amp; setups: the setups nib drove the pen with (the profile journal), the hand week by week, how a
/// session wears on. osu! api: the settings for the osu! server, the profile, plays per month and the top plays; with
/// it set up, the days and progress show the server's fails, pp and rank too.
/// </summary>
public sealed partial class StatsPage : Section
{
    public override string Title => "stats";
    public static readonly string[] TabNames = ["days", "progress", "hand & setups", "sources", "maps"];
    private const int ApiTabIndex = 3;
    private static readonly string[] MetricNames = ["accuracy", "timing", "aim", "stars", "form", "time", "attempts"];  // in the order of Metric

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly IBrush PlayDot = Palette.Ink("#5a5a5a","#7893b9");
    private static readonly IBrush Light = Palette.Ink("#ffd787","#955100"), SilverBrush = Palette.Ink("#d0d0d0","#556886"), Purple = Palette.Ink("#af87d7","#783ca4");
    private const int ListedDays = 60;
    // time, grade, map, played, done, mods, stars, acc, combo, miss, ur, form (and pp with the server)
    private const string PlayColumns = "50,26,*,62,52,52,56,66,56,48,42,60";
    private const string PpColumn = ",56";
    private const string DayColumns = "84,58,70,*";

    // what the player looked at last, kept across rebuilds and the window closing
    private static int tab;
    private static Metric metric = Metric.Acc;
    private static DateTime? picked;  // null: the newest day
    private static bool allDays, allTops;
    private static bool compactDays = true;
    private static int profileChart;  // rank or pp
    private static (string Text, bool Warn)? folderNote;  // what the last pick of the osu! folder did
    // the osu! api form as typed: a sync rebuilds the page, what was typed stays
    private static ApiSettings? draft;
    private static string secretDraft = "";

    private readonly Action onChanged, onServer;
    private readonly Action<string> onProgress;
    private TextBlock? statusText, apiText, apiStatus;
    // the days tab: picking a day changes only what shows it
    private StatsReport? shown;
    private DayCalendar? calendar;
    private readonly List<(DateTime Day, Border Row)> dayRows = [];
    private ContentControl? dayHost, weekHost;
    private ScrollViewer? dayScroll, playScroll;
    private DateTime? shownDay;

    public StatsPage()
    {
        onChanged = () =>
        {
            if (folderNote is { Warn: false }) folderNote = null;  // "reading..." is done
            if (Visible) Rebuild();
        };
        onProgress = s => { if (statusText != null) statusText.Text = s; };
        onServer = UpdateApiText;
        StatsService.Changed += onChanged;
        StatsService.Progress += onProgress;
        ServerService.Changed += onServer;
    }

    public override void ReleaseHidden()
    {
        if (Visible) return;
        shown = null;
        calendar = null;
        dayRows.Clear();
        dayHost = weekHost = null;
        dayScroll = playScroll = null;
        statusText = apiText = apiStatus = null;
        StatsService.DropCache();
        base.ReleaseHidden();
    }

    public override void Detach()
    {
        base.Detach();
        StatsService.Changed -= onChanged;
        StatsService.Progress -= onProgress;
        ServerService.Changed -= onServer;
    }

    /// <summary>The by-day chart shows another number (the self test goes through them).</summary>
    public void ShowMetric(int m)
    {
        metric = (Metric)Math.Clamp(m, 0, MetricNames.Length - 1);
        Rebuild();
    }

    public static int MetricCount => MetricNames.Length;

    /// <summary>The progress tab's rank or pp chart (the self test shows both).</summary>
    public void ShowProfileChart(int c)
    {
        profileChart = Math.Clamp(c, 0, 1);
        Rebuild();
    }

    /// <summary>Open a day on the days tab, as a click on the calendar or the list does (the self test).</summary>
    public void PickDay(DateTime day)
    {
        picked = day;
        if (tab == 0 && shown != null) Pick(day);
        else ShowTab(0);
    }

    /// <summary>Another tab, from its top.</summary>
    public void ShowTab(int t)
    {
        tab = Math.Clamp(t, 0, TabNames.Length - 1);
        if (Content is ScrollViewer sv) sv.Offset = default;
        if (dayScroll != null) dayScroll.Offset = default;
        if (playScroll != null) playScroll.Offset = default;
        Rebuild();
    }

    protected override Control Build()
    {
        StatsService.RefreshIfStale();  // the page is being looked at: bring new replays in
        var left = dayScroll?.Offset ?? default;
        var right = playScroll?.Offset ?? default;
        shown = null;
        calendar = null;
        dayHost = weekHost = null;
        dayScroll = playScroll = null;
        dayRows.Clear();
        var root = Ui.Col();
        root.Spacing = 10;
        var r = StatsService.Report;
        root.Children.Add(Header(r));
        if (tab == ApiTabIndex || r is { Days.Count: 0 }) root.Children.Add(OsuFolder());
        var tabs = Ui.Tabs(TabNames, ShowTab, out var setActive);
        setActive(tab);
        root.Children.Add(tabs);
        if (tab == ApiTabIndex) root.Children.Add(ApiTab(r));  // set up even before a replay
        else if (r is { Days.Count: > 0 })
        {
            shown = r;
            if (tab == 0)
            {
                var days = DaysTab(r, left, right, tabs);
                var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
                Grid.SetRow(days, 1);
                layout.Children.Add(root);
                layout.Children.Add(days);
                return layout;
            }
            if (tab == 4) root.Children.Add(Maps(r));
            else if (r.Plays > 0) root.Children.Add(tab == 1 ? ProgressTab(r) : HandTab(r));
            else root.Children.Add(Ui.T("pass a map to see performance and hand stats.", "dim"));
        }
        return Ui.Scroll(root);
    }

    private Control Header(StatsReport? r)
    {
        var title = Head("your plays");
        ToolTip.SetTip(title, "osu!standard replays and synced scores. a pass on both counts once. only unfinished attempts reported by osu! are available.");
        string incomplete = r?.Activity.Any(w => w.HasRecentScores) == true ? $"  /  {r.Fails.Count} unfinished" : "";
        string what = r == null ? (StatsService.Running ? "reading your replays the first time..." : "no numbers yet.")
            : r.Days.Count == 0 ? "no scores found yet"
            : string.Create(Inv, $"{Count(r.Plays, "pass", "passes")}{incomplete}  /  {r.First:dd.MM.yyyy} - {r.Last:dd.MM.yyyy}");
        var summary = Ui.T(what, "dim");
        if (r != null && Skipped(r.Skipped) is { Length: > 0 } left) ToolTip.SetTip(summary, "left out: " + left);
        var rescan = Ui.B(StatsService.Running ? "reading..." : "rescan", () => _ = StatsService.Refresh());
        ToolTip.SetTip(rescan, "read new replays now. nib also does when this page opens, at most once a minute.");
        statusText = Ui.T(StatsService.Status, "dim");
        apiText = Ui.T("", "dim");
        apiText.Cursor = HandCursor;
        apiText.PointerPressed += (_, _) => ShowTab(ApiTabIndex);
        ToolTip.SetTip(apiText, "the osu! server: open its tab");
        UpdateApiText();
        var header = new WrapPanel();
        apiText.Margin = new Thickness(8,0,0,0);
        header.Children.AddRange([Ui.Row(title, summary, rescan), statusText, apiText]);
        return header;
    }

    // ============================================================================================ the osu! folder

    /// <summary>Where nib reads osu! from (replays, osu!.db, Songs), and a way to point it elsewhere.</summary>
    private Control OsuFolder()
    {
        var dir = OsuLocal.Dir;
        var chosen = OsuLocal.Chosen;
        var label = Ui.T("osu!stable", "dim");
        var path = Ui.T(dir ?? "not found", null);
        path.Foreground = dir == null ? Ui.Warn : Ui.Fg;
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.MaxWidth = 600;
        string how = chosen != null && string.Equals(chosen, dir, StringComparison.OrdinalIgnoreCase) ? "the folder you chose."
            : chosen != null ? $"the folder you chose ({chosen}) is not there or holds no osu!: this is the one nib found itself."
            : dir != null ? "found by nib: where osu!'s registry entry points (the one osu:// links open), else %LOCALAPPDATA%\\osu!."
            : "nib looked where osu!'s registry entry points and in %LOCALAPPDATA%\\osu!: no osu!stable there.";
        if (OperatingSystem.IsLinux()) how = "select your osu!stable folder in your Wine prefix.";
        ToolTip.SetTip(path, how + " replays come from its Data\\r, maps from osu!.db and Songs.");
        var change = Ui.B(dir == null ? "choose the osu! folder" : "change", () => _ = PickOsuFolder(), dir == null ? "primary" : null);
        ToolTip.SetTip(change, "the folder osu!stable is in, the one with osu!.exe (its Songs or Data\\r work too)");
        var row = Ui.Row(label, path, change);
        if (chosen != null)
        {
            var auto = Ui.B("auto", () => ChooseOsuFolder(null));
            ToolTip.SetTip(auto, "forget the chosen folder: nib finds osu! by itself again");
            row.Children.Add(auto);
        }
        var col = Ui.Col(row);
        col.Spacing = 4;
        if (Lazer.Installed)
            col.Children.Add(Ui.T("osu!lazer    " + (PlayIndex.LazerStatus.Length == 0 ? "detected" : PlayIndex.LazerStatus), "dim"));
        if (dir == null && !Lazer.Installed && folderNote == null)
            folderNote = ("osu!stable is not where nib looks for it: show nib its folder, the one with osu!.exe.", true);
        if (folderNote is { } note)
        {
            var t = Ui.T(note.Text, null);
            t.Foreground = note.Warn ? Ui.Warn : Ui.Dim;
            t.TextWrapping = TextWrapping.Wrap;
            col.Children.Add(t);
        }
        return col;
    }

    private async Task PickOsuFolder()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        IStorageFolder? start = OsuLocal.Dir is { } d && Directory.Exists(d) ? await top.StorageProvider.TryGetFolderFromPathAsync(d) : null;
        var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "the osu! folder (the one with osu!.exe)",
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;
        ChooseOsuFolder(path);
    }

    /// <summary>A folder the player picked (null: auto). A folder that is no osu! changes nothing.</summary>
    private void ChooseOsuFolder(string? picked)
    {
        try
        {
            if (!OsuLocal.Choose(picked, out var folder))
                folderNote = ($"{picked}: no osu!.exe there (nor osu!.db with a Data folder), so nothing changed. pick the folder osu!.exe is in.", true);
            else
            {
                folderNote = folder == null ? ($"nib finds osu! by itself again: {OsuLocal.Dir ?? "not found"}.", OsuLocal.Dir == null)
                    : ($"reading the replays of {folder}...", false);
                _ = StatsService.Refresh();  // the new folder's replays and maps
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            folderNote = ("could not keep the choice: " + e.Message, true);
        }
        Rebuild();
    }

    /// <summary>The sync's state in the header (short) and on the osu! api tab (whole).</summary>
    private void UpdateApiText()
    {
        var user = StatsService.Report?.Server.User;
        if (apiText != null)
        {
            apiText.Text = ServerService.Running ? "osu! api: syncing..."
                : ServerService.Failed ? "osu! api: " + ServerService.Status
                : user != null ? string.Create(Inv, $"osu! api: synced {user.Fetched.ToLocalTime():HH:mm}")
                : "";
            apiText.Foreground = ServerService.Failed ? Ui.Warn : Ui.Dim;
            apiText.TextTrimming = TextTrimming.CharacterEllipsis;
            apiText.MaxWidth = 360;
        }
        if (apiStatus != null)
        {
            apiStatus.Text = ServerService.Status.Length > 0 ? ServerService.Status
                : user != null ? string.Create(Inv, $"{user.Name} (id {user.Id}), synced {user.Fetched.ToLocalTime():dd.MM.yyyy HH:mm}")
                : ApiSettings.Load().ClientId.Length == 0 ? "not set up: the stats come from this pc's replays only."
                : "set up, not synced yet.";
            apiStatus.Foreground = ServerService.Failed ? Ui.Warn : Ui.Fg;
        }
    }

    private static string Skipped(IReadOnlyDictionary<string, int> s)
    {
        var parts = new List<string>();
        void Add(string key, string text)
        {
            if (s.TryGetValue(key, out var n) && n > 0) parts.Add($"{n} {text}");
        }
        Add("nomap", "maps not in songs");
        Add("mode", "other modes");
        Add("auto", "auto / relax");
        Add("other", "other players");
        Add("bad", "unreadable");
        return string.Join(", ", parts);
    }

    // ============================================================================================ days

    private const int DaySidebar = 300;
    // Measure both panes at the current window size, including the very first layout.
    private sealed class DaysLayout(ScrollViewer overview, ContentControl scores) : Grid
    {
        protected override Size MeasureOverride(Size available)
        {
            overview.MaxHeight = Math.Max(78, available.Height - 210);
            scores.Width = double.IsFinite(available.Width) ? Math.Max(730, available.Width - DaySidebar - 10 - 24) : double.NaN;
            return base.MeasureOverride(available);
        }
    }

    private Control DaysTab(StatsReport r, Vector left, Vector right, StackPanel tabs)
    {
        var col = Ui.Col();
        col.Spacing = 10;
        var byDay = r.Days.ToDictionary(d => d.Day);
        var day = picked is { } p && byDay.ContainsKey(p) ? p : r.Days[0].Day;

        var now = byDay.GetValueOrDefault(r.Today);
        var tiles = new List<Control>();
        if (r.Server.User is { } user) tiles.Add(PpTile(user));
        bool synced = r.Server.Scores.Any(s => s.Recent);
        string TimeAndFails(double m, int n) => Dur(m) + (synced ? $"  /  {n} F" : "");
        string todaySub = now == null ? "last " + DayName(r.Days[0].Day) : TimeAndFails(now.Minutes + now.FailMinutes, now.Fails);
        tiles.AddRange([
            Tile("today", now is { Plays: > 0 } ? Count(now.Plays, "pass", "passes") : "no passes", todaySub,
                 "a day runs from 05:00 to 05:00: a night's playing counts for its evening." + (r.Fails.Count > 0 ? " fails: from the osu! server." : "")),
            Tile("last 7 days", Count(r.Last7.Plays, "pass", "passes"), TimeAndFails(r.Last7.TotalMinutes, r.Last7.Fails),
                 "today and the 6 days before. estimated map time includes unfinished attempts recorded by osu!."),
            Tile("streak", Count(r.Streak, "day"), "record " + Count(r.BestStreak, "day"),
                 (r.Fails.Count > 0 ? "days in a row you played (a pass, or a fail the server saw)." : "days in a row with a pass.") +
                 " a streak lives on through today until 05:00 tomorrow."),
            Tile("all time", Count(r.Plays, "pass", "passes"), $"{Dur(r.Days.Sum(d => d.Minutes + d.FailMinutes))}  {r.Maps} maps",
                 string.Create(Inv, $"since {r.First:dd.MM.yyyy}. estimated map time includes recorded fails. maps counts distinct maps passed."), width: 166),
            GradesTile(r.Rows, r.Fails.Count)]);
        col.Children.Add(Tiles([.. tiles]));

        // ---------------------------------------------------------- the calendar
        bool withFails = r.Fails.Count > 0;
        var most = r.Days.MaxBy(d => d.Plays + d.Fails)!;
        string idle = $"most in a day: {(withFails ? Count(most.Plays + most.Fails, "play") : Count(most.Plays, "pass", "passes"))} on {DayName(most.Day)}. click a day to open it.";
        var readout = Ui.T(idle, "dim");
        calendar = new DayCalendar(r.Days.ToDictionary(d => d.Day, d => d.Plays + d.Fails), r.Today) { Selected = day };
        calendar.Picked += Pick;
        calendar.Hovered += d => readout.Text = d is { } x ? CalendarLine(x, byDay.GetValueOrDefault(x)) : idle;
        var head = Head(withFails ? "plays per day" : "passes per day");
        ToolTip.SetTip(head, "a square a day, a column a week, monday on top. the brighter, the more you " + (withFails
            ? "played that day: passes from the replays and the osu! server, fails from the server."
            : "passed that day."));
        readout.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(readout, idle);
        var calendarPanel = Ui.Panel(Ui.Col(Ui.Row(head, Legend()), calendar, readout), 12);
        weekHost = new ContentControl { Content = WeekCard(r, day), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var overview = Cols("*,*", calendarPanel, Ui.Panel(weekHost, 12));
        overview.ColumnSpacing = 10;
        overview.ColumnDefinitions[0].MaxWidth = 1120;
        col.Children.Add(overview);

        // ---------------------------------------------------------- the days, and the picked one
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{DaySidebar},10,*") };
        if (r.Days.FindIndex(d => d.Day == day) >= ListedDays) allDays = true;
        dayScroll = Ui.Scroll(DayList(r, day));
        dayScroll.Name = "gameDays";
        dayHost = new ContentControl { Content = DayCard(r, day), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        playScroll = Ui.Scroll(dayHost);
        playScroll.Name = "dayScores";
        playScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        // Keep long titles trimmed. On narrow windows the score table can pan sideways.
        var scores = playScroll;
        var card = Ui.Panel(scores, 12);
        Grid.SetColumn(card, 2);
        grid.Children.Add(Ui.Panel(dayScroll, 8));
        grid.Children.Add(card);
        var summary = Ui.Scroll(col);
        var layout = new DaysLayout(summary, dayHost) { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
        summary.IsVisible = !compactDays;
        var toggle = new Button { Content = compactDays ? "show overview" : "hide overview", Margin = new Thickness(16, 0, 0, 0) };
        toggle.Click += (_, _) =>
        {
            compactDays = !compactDays;
            summary.IsVisible = !compactDays;
            toggle.Content = compactDays ? "show overview" : "hide overview";
        };
        tabs.Children.Add(toggle);
        layout.Children.Add(summary);
        Grid.SetRow(grid, 1);
        layout.Children.Add(grid);
        var dates = dayScroll;
        bool same = shownDay == day;
        shownDay = day;
        layout.Loaded += (_, _) =>
        {
            dates.Offset = left;
            if (same) scores.Offset = right;
            else RevealDay(day);
        };
        return layout;
    }

    private Control WeekCard(StatsReport r, DateTime selected)
    {
        int index = r.Activity.FindIndex(w => w.Monday == StatsMath.Monday(selected));
        var week = r.Activity[index];
        bool hasScores = week.HasRecentScores;
        var previous = Ui.B("<", () => Pick(r.Activity[index + 1].Days[0].Day));
        var next = Ui.B(">", () => Pick(r.Activity[index - 1].Days[0].Day));
        previous.IsEnabled = index + 1 < r.Activity.Count;
        next.IsEnabled = index > 0;
        ToolTip.SetTip(previous, "previous week with activity");
        ToolTip.SetTip(next, "next week with activity");
        var dates = Value(string.Create(Inv, $"{week.Monday:dd.MM} - {week.Monday.AddDays(6):dd.MM.yyyy}"), 14, null);
        var title = Ui.Row(Head("week"), previous, dates, next);
        ToolTip.SetTip(dates, "monday 05:00 to the following monday 05:00, local time. pick a day below to see its scores.");

        static Control Stat(string label, string value, string detail, IBrush color, string tip)
        {
            var name = Ui.T(label, "dim");
            var sub = Ui.T(detail, "dim");
            sub.TextTrimming = name.TextTrimming = TextTrimming.CharacterEllipsis;
            sub.FontSize = name.FontSize = 11;
            var content = Ui.Col(name, Value(value, 17, color), sub);
            content.Spacing = 2;
            var tile = new Border { Child = content, Background = Ui.Bg2, Padding = new Thickness(6, 5) };
            ToolTip.SetTip(tile, tip);
            return tile;
        }
        string timeTip = "estimated time on maps at the speed played. unfinished attempts use the fraction of objects played. excludes menus and gaps.";
        if (week.MissingTime > 0) timeTip += $" duration missing for {Count(week.MissingTime, "attempt")}.";
        if (week.ProfileMinutes is { } minutes && week.FirstSync is { } first && week.LastSync is { } last)
            timeTip += string.Create(Inv, $"\nosu! profile gained {Dur(minutes)} between {first.Time.ToLocalTime():dd.MM HH:mm} and {last.Time.ToLocalTime():dd.MM HH:mm}. this is a separate counter.");
        var stats = Cols("*,*,*,*",
            Stat("map time", week.TotalMinutes > 0 ? "~" + Dur(week.TotalMinutes) : "—", Count(week.Days.Count, "day"), Ui.Strong, timeTip),
            Stat("passes", week.Passes.ToString(Inv), Dur(week.PassMinutes), Ui.Acc, "completed plays from replays and synced scores, counted once"),
            Stat("unfinished", hasScores ? week.Fails.ToString(Inv) : "—", hasScores ? week.Fails > 0 && week.FailMinutes == 0 ? "unknown" : Dur(week.FailMinutes) : "no sync", Ui.Err,
                "only attempts reported by osu! as failed. unreported retries and quits are missing."),
            Stat("pass rate", hasScores ? string.Create(Inv, $"{100.0 * week.Passes / week.Attempts:0.#}%") : "—",
                Count(week.Attempts, "play"), Ui.Fg, "passes divided by all recorded attempts this week"));
        stats.ColumnSpacing = 6;

        var strip = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*"), ColumnSpacing = 4 };
        for (int i = 0; i < 7; i++)
        {
            var date = week.Monday.AddDays(i);
            var d = week.Days.Find(x => x.Day == date);
            var label = Ui.T(date.ToString("ddd", Inv).ToLowerInvariant(), "dim");
            label.FontSize = 11;
            int mins = d == null ? 0 : (int)Math.Round(d.Minutes + d.FailMinutes);
            var time = Value(d == null || d.Minutes + d.FailMinutes <= 0 ? "—" : mins > 0 ? $"{mins / 60}:{mins % 60:00}" : "<1m", 12, d == null ? Ui.Dim : Ui.Fg);
            label.HorizontalAlignment = time.HorizontalAlignment = HorizontalAlignment.Center;
            var bar = new Grid { Height = 4, Background = Ui.Line };
            if (d != null)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition(d.Plays, GridUnitType.Star));
                bar.ColumnDefinitions.Add(new ColumnDefinition(d.Fails, GridUnitType.Star));
                var fails = new Border { Background = Ui.Err };
                Grid.SetColumn(fails, 1);
                bar.Children.Add(new Border { Background = Ui.Acc });
                bar.Children.Add(fails);
            }
            var box = new Border
            {
                Background = date == selected ? Ui.Line : Ui.Bg2, Child = Ui.Col(label, time, bar),
                Padding = new Thickness(2, 4, 2, 2), BorderThickness = new Thickness(0, 0, 0, 2),
                BorderBrush = date == selected ? Ui.Acc : Brushes.Transparent,
            };
            if (d != null)
            {
                box.Cursor = HandCursor;
                box.PointerPressed += (_, _) => Pick(date);
            }
            ToolTip.SetTip(box, CalendarLine(date, d));
            Grid.SetColumn(box, i);
            strip.Children.Add(box);
        }
        var detail = Ui.T($"{Count(week.Sessions, "session")}   {week.Fc} fc   " +
            (hasScores ? $"{week.LateFails} fails at 90%+" : "sync osu! for fails"), "dim");
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(detail, "a 30 minute gap starts a session. a late fail reached at least 90% of the objects. daily cells show hours and minutes, passes in the accent colour and red fails.");
        var panel = Ui.Col(title, stats, strip, detail);
        panel.Spacing = 8;
        return panel;
    }

    private void RevealDay(DateTime day)
    {
        var row = dayRows.FirstOrDefault(x => x.Day == day).Row;
        if (row != null && dayScroll is { } sv && sv.Viewport.Height > 0)
        {
            if (row.Bounds.Y < sv.Offset.Y) sv.Offset = new Vector(0, row.Bounds.Y);
            else if (row.Bounds.Bottom > sv.Offset.Y + sv.Viewport.Height)
                sv.Offset = new Vector(0, row.Bounds.Bottom - sv.Viewport.Height);
        }
    }

    /// <summary>Show another day: the calendar, the list and the card follow, nothing else is rebuilt.</summary>
    private void Pick(DateTime day)
    {
        if (shown == null || shown.Days.All(d => d.Day != day)) return;
        picked = day;
        if (!allDays && !dayRows.Any(x => x.Day == day)) { allDays = true; Rebuild(); return; }
        shownDay = day;
        if (calendar != null) calendar.Selected = day;
        foreach (var (d, row) in dayRows) row.Background = d == day ? Ui.Bg2 : Brushes.Transparent;
        RevealDay(day);
        if (weekHost != null) weekHost.Content = WeekCard(shown, day);
        if (playScroll != null) playScroll.Offset = default;
        if (dayHost != null) dayHost.Content = DayCard(shown, day);
    }

    private static string CalendarLine(DateTime day, DayStat? d) => d == null
        ? DayName(day) + ": no plays"
        : $"{DayName(day)}: {Count(d.Plays, "pass", "passes")}" + (d.Fails > 0 ? ", " + Count(d.Fails, "fail") : "") +
          $", {Dur(d.Minutes + d.FailMinutes)}" + (d.Plays > 0 ? $", acc {Acc(d.Acc)}" : "") +
          (d.FormN > 0 ? ", form " + Pct(d.Form) : "") + (double.IsFinite(d.TopPp) ? string.Create(Inv, $", top {d.TopPp:0}pp") : "") +
          (d.Best ? ", best day" : d.Worst ? ", worst day" : "");

    private static Control Legend()
    {
        var row = Ui.Row(Ui.T("less", "dim"));
        row.Spacing = 4;
        row.Margin = new Thickness(18, 0, 0, 0);
        foreach (var b in DayCalendar.Levels)
            row.Children.Add(new Border { Width = 11, Height = 11, Background = b, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Ui.T("more", "dim"));
        return row;
    }

    private Control DayList(StatsReport r, DateTime day)
    {
        var col = Ui.Col();
        col.Spacing = 0;
        var head = Ui.T("form", "dim");
        head.Margin = new Thickness(4, 0, 0, 0);
        col.Children.Add(new Border
        {
            Padding = new Thickness(6, 0, 6, 4),
            Child = Cols(DayColumns, Ui.T("day", "dim"), Num("passes", "dim"), Num("acc", "dim"), head),
        });
        foreach (var d in allDays ? r.Days : r.Days.Take(ListedDays))
        {
            var date = Ui.T(DayName(d.Day), null);
            if (d.Best) date.Foreground = Ui.Acc;
            else if (d.Worst) date.Foreground = Ui.Warn;
            var bar = new FormBar(d.Form, d.FormN > 0, double.NaN) { Margin = new Thickness(4, 0, 0, 0) };
            var row = new Border
            {
                Child = Cols(DayColumns, date, PassesAndFails(d.Plays, d.Fails), Num(Acc(d.Acc), "dim"), bar),
                Padding = new Thickness(6, 4),
                Background = d.Day == day ? Ui.Bg2 : Brushes.Transparent,
                Cursor = HandCursor,
            };
            var dd = d.Day;
            row.PointerPressed += (_, _) => Pick(dd);
            ToolTip.SetTip(row, DayTip(d));
            dayRows.Add((dd, row));
            col.Children.Add(row);
        }
        if (!allDays && r.Days.Count > ListedDays)
            col.Children.Add(Ui.B($"{r.Days.Count - ListedDays} older days", () =>
            {
                allDays = true;
                Rebuild();
            }));
        return col;
    }

    /// <summary>"6", or "6 +3" with the fails in red.</summary>
    private static TextBlock PassesAndFails(int passes, int fails)
    {
        var t = Num("", null);
        t.Inlines = [new Avalonia.Controls.Documents.Run(passes.ToString(Inv))];
        if (fails > 0) t.Inlines.Add(new Avalonia.Controls.Documents.Run(" +" + fails.ToString(Inv)) { Foreground = Ui.Err });
        return t;
    }

    private Control DayCard(StatsReport r, DateTime day)
    {
        int i = r.Days.FindIndex(x => x.Day == day);
        var d = r.Days[i];
        var plays = r.Rows.Where(x => x.Day == day).ToList();
        var fails = r.Fails.Where(f => f.Day == day).ToList();
        bool pp = r.Server.Any;
        var col = Ui.Col();
        col.Spacing = 10;

        var older = Ui.B("<", () => Pick(r.Days[i + 1].Day));
        older.IsEnabled = i + 1 < r.Days.Count;
        ToolTip.SetTip(older, "the day before");
        var newer = Ui.B(">", () => Pick(r.Days[i - 1].Day));
        newer.IsEnabled = i > 0;
        ToolTip.SetTip(newer, "the day after");
        var title = Value(day.ToString("dddd dd.MM.yyyy", Inv).ToLowerInvariant(), 15, null);
        var top = Ui.Row(older, title, newer, Ui.T(string.Create(Inv, $"{d.First:HH:mm} - {d.Last:HH:mm}, {Count(d.Sessions, "session")}"), "dim"));
        if (d.Best) top.Children.Add(Note("best day of the last 30", Ui.Acc));
        else if (d.Worst) top.Children.Add(Note("worst day of the last 30", Ui.Warn));
        col.Children.Add(top);

        var small = new List<Control>
        {
            Small("passes", d.Plays.ToString(Inv), d.Fails > 0 ? "+" + Count(d.Fails, "fail") : null,
                  d.Fails > 0 ? "passes, and the fails the osu! server saw" : null),
            Small("time", Dur(d.Minutes + d.FailMinutes), d.FailMinutes >= 0.5 ? Dur(d.FailMinutes) + " F" : null,
                  "the length of the maps passed, at the speed played" + (d.Fails > 0 ? "; a fail: how far into its map it got" : "")),
            Small("acc", Acc(d.Acc), null, "the mean accuracy of the day's passes"),
            Small("ur", UrNum(d.Ur), null, "the median unstable rate of the day's plays with 30 hits or more, in real time (dt divided by 1.5)"),
            Small("aim", AimPct(d.Aim), null, "how far your clicks land from the circle centre, in % of its radius (median of the plays)"),
            Small("form", d.FormN > 0 ? Pct(d.Form) : "-", null,
                  "how much your accuracy beat your own norm on maps of the same star rating. a day of few plays is pulled towards 0.",
                  d.FormN > 0 ? (d.Form >= 0 ? Ui.Acc : Ui.Warn) : null),
            Small("fc", d.Fc.ToString(Inv), null, "passes without a miss or a slider break"),
        };
        if (pp) small.Add(Small("top pp", double.IsFinite(d.TopPp) ? d.TopPp.ToString("0", Inv) : "-", null,
                                "the most pp of the day's passes on the osu! server (ranked and loved maps)"));
        col.Children.Add(Tiles([.. small]));

        col.Children.Add(GradeLine(plays, fails.Count));
        var maps = Ui.T(MapsLine(d), "dim");
        maps.TextWrapping = TextWrapping.Wrap;
        col.Children.Add(maps);
        if (d.Unusual != null) col.Children.Add(Ui.T("unusual for you: " + d.Unusual, "dim"));
        if (d.Hand is { } h)
            col.Children.Add(Ui.T(string.Create(Inv, $"hand: gain {h.Gain:0.00} (x {h.GainX:0.00}, y {h.GainY:0.00}, turned {h.RotDeg:+0.0;-0.0;0.0}°), {h.Jumps} jumps"), "dim"));
        col.Children.Add(PlayList(plays, fails, pp));
        return col;
    }

    private static string MapsLine(DayStat d)
    {
        if (d.Plays == 0) return "no completed maps on this day.";
        var parts = new List<string> { string.Create(Inv, $"maps: {Stars1(d.Stars)} median, hardest {Stars2(d.TopStars)}, {d.Bpm:0} bpm, {StatsMath.Clock(d.LengthS)} long") };
        void Share(double v, string name)
        {
            if (v > 0) parts.Add(string.Create(Inv, $"{name} {v * 100:0}%"));
        }
        Share(d.DtShare, "dt");
        Share(d.HrShare, "hr");
        Share(d.HdShare, "hd");
        int fresh = (int)Math.Round(d.NewShare * d.Plays);
        if (fresh > 0) parts.Add($"{fresh} new to you");
        return string.Join(", ", parts);
    }

    private static Control GradeLine(IReadOnlyList<PlayRow> plays, int fails)
    {
        var row = Ui.Row(Ui.T("grades", "dim"));
        row.Spacing = 6;
        foreach (var g in new[] { "SS", "S", "A", "B", "C", "D" })
        {
            int n = plays.Count(x => x.Grade == g);
            if (n == 0) continue;
            var t = Ui.T(g, null);
            t.FontWeight = FontWeight.Bold;
            t.Foreground = GradeBrush(g, false);
            t.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(t);
            row.Children.Add(Ui.T(n.ToString(Inv), null));
        }
        if (fails > 0)
        {
            var f = Ui.T("F", null);
            f.FontWeight = FontWeight.Bold;
            f.Foreground = Ui.Err;
            f.Margin = new Thickness(8, 0, 0, 0);
            ToolTip.SetTip(f, "failed plays the osu! server saw (ranked and loved maps)");
            row.Children.Add(f);
            row.Children.Add(Ui.T(fails.ToString(Inv), null));
        }
        return row;
    }

    private Control PlayList(List<PlayRow> plays, List<FailRow> fails, bool pp)
    {
        string columns = pp ? PlayColumns + PpColumn : PlayColumns;
        var col = Ui.Col();
        col.Spacing = 0;
        var head = new List<Control> { Ui.T("time", "dim"), Ui.T("", null), Ui.T("map", "dim"), Num("played", "dim"), Num("done", "dim"), Ui.T("mods", "dim"), Num("stars", "dim"),
                                        Num("acc", "dim"), Num("combo", "dim"), Num("miss", "dim"), Num("ur", "dim"), Num("form", "dim") };
        if (pp) head.Add(Num("pp", "dim"));
        col.Children.Add(new Border { Padding = new Thickness(6, 0, 6, 4), Child = Cols(columns, [.. head]) });
        var items = Attempts(plays, fails);
        int session = -1;
        for (int i = 0; i < items.Count;)
        {
            var e = items[i];
            if (session >= 0 && e.Session != session)
                col.Children.Add(Ui.T($"a break, then from {e.Start.ToLocalTime():HH:mm}", "dim"));
            session = e.Session;
            int end = i + 1;
            while (end < items.Count && items[end].Session == session && items[end].Key == e.Key) end++;
            var group = items.GetRange(i, end - i);
            i = end;
            void Fill(StackPanel host)
            {
                foreach (var x in group)
                {
                    var row = x.Pass is { } pass ? PlayLine(pass, columns, pp) : FailLine(x.Fail!, columns, pp);
                    row.Cursor = HandCursor;
                    row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) OpenScore(x); };
                    host.Children.Add(row);
                }
            }
            if (group.Count < 3) Fill(col);
            else
            {
                var rows = Ui.Col();
                rows.Spacing = 0;
                var best = group.Max(x => x.Done);
                string label = $"{e.End.ToLocalTime():HH:mm}  {group.Count} tries   best {(best >= 0 ? best.ToString("0.#%", Inv) : "-")}   {ModText(e.Mods)}  {e.Title}";
                var toggle = Ui.B("+ " + label, () => { });
                toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
                toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
                toggle.Click += (_, _) =>
                {
                    if (rows.Children.Count == 0) { Fill(rows); toggle.Content = "- " + label; }
                    else { rows.Children.Clear(); toggle.Content = "+ " + label; }
                };
                col.Children.Add(toggle);
                col.Children.Add(rows);
            }
        }
        return col;
    }

    private async void OpenScore(Attempt attempt, MapReview.Latest? loaded = null)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var body = Ui.Col();
        var status = Ui.T("reading replay...", "dim");
        status.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(status);
        var dialog = new Window
        {
            Title = "nib  /  replay analysis", Width = 896, Height = 680, MinWidth = 680, MinHeight = 440,
            FontFamily = Ui.Mono, Background = Ui.Bg, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var details = Ui.T(attempt.Pass is { } row ? PlayTip(row) : FailTip(attempt.Fail!), "dim");
        details.TextWrapping = TextWrapping.Wrap;
        var summary = new Expander { Header = "score details", Content = details, HorizontalAlignment = HorizontalAlignment.Stretch };
        var close = Ui.B("back", dialog.Close);
        var history = Ui.B("map history", () => { dialog.Close(); selectedMap = attempt.Key; ShowTab(4); });
        var header = Ui.Row(close, history, Head("replay analysis"), Ui.T($"{attempt.End.ToLocalTime():dd.MM.yyyy HH:mm:ss}", "dim"));
        var layout = new DockPanel { Margin = new Thickness(14), Background = Ui.Bg };
        DockPanel.SetDock(header, Dock.Top);
        header.Margin = new Thickness(0,0,0,10);
        layout.Children.Add(header);
        layout.Children.Add(Ui.Scroll(Ui.Col(Ui.Panel(body,12),summary)));
        dialog.Content = layout;
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        using var cancel = new CancellationTokenSource();
        dialog.Closed += (_,_) => cancel.Cancel();
        var player = StatsService.Report?.Server.User?.Name ?? StatsService.Report?.Player ?? "";
        history.IsVisible = attempt.Pass is not { FromServer: true } || StatsService.Report?.Rows.Contains(attempt.Pass) == true;
        var closed = dialog.ShowDialog(owner);
        try
        {
            var play = loaded ?? await Task.Run(() => MapReview.ReadScore(attempt, player, cancel.Token));
            if (cancel.IsCancellationRequested) return;
            var card = LabPage.ScoreCard(play);
            body.Children.Clear();
            body.Children.Add(card);
        }
        catch (Exception ex)
        {
            if (cancel.IsCancellationRequested) return;
            status.Foreground = Ui.Warn;
            status.Text = ex.Message;
            summary.IsExpanded = true;
        }
        await closed;
    }

    private static Control FailLine(FailRow f, string columns, bool pp)
    {
        var s = f.S;
        var grade = Ui.T("F", null);
        grade.FontWeight = FontWeight.Bold;
        grade.Foreground = Ui.Err;
        var title = Ui.T(s.Title, "dim");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var miss = Num(s.NMiss.ToString(Inv), null);
        miss.Foreground = Ui.Warn;
        var cells = new List<Control>
        {
            Ui.T(s.Ended.ToLocalTime().ToString("HH:mm", Inv), "dim"), grade, title,
            Num(f.Minutes > 0 ? StatsMath.Clock(f.Minutes * 60) : "-", "dim"),
            Num(double.IsFinite(s.Done) ? string.Create(Inv, $"{Math.Floor(s.Done * 100):0}%") : "-", null),
            Ui.T(ModText(s.Mods), "dim"), Num(Stars2(s.Stars), "dim"),
            Num(Acc(s.Accuracy), "dim"), Num(string.Create(Inv, $"{s.Combo}x"), "dim"), miss, Num("", null), Num("", null),
        };
        if (pp) cells.Add(Num("", null));
        var row = new Border { Padding = new Thickness(6, 3), Background = Brushes.Transparent, Child = Cols(columns, [.. cells]) };
        return row;
    }

    private static string FailTip(FailRow f)
    {
        var s = f.S;
        var lines = new List<string>
        {
            s.Title,
            string.Create(Inv, $"{(ModText(s.Mods) is { Length: > 0 } m ? m : "no mods")}, {Stars2(s.Stars)}, cs {s.CS:0.#} ar {s.AR:0.#} od {s.OD:0.#}, {s.Bpm:0} bpm, {StatsMath.Clock(s.Length)}"),
            double.IsFinite(s.Done) ? string.Create(Inv, $"failed {s.Done * 100:0}% into the map, about {StatsMath.Clock(f.Minutes * 60)} in") : "failed",
            string.Create(Inv, $"300 x{s.N300}, 100 x{s.N100}, 50 x{s.N50}, miss x{s.NMiss} so far: {Acc(s.Accuracy)}, combo {s.Combo}x"),
            string.Create(Inv, $"set {s.Ended.ToLocalTime():dd.MM.yyyy HH:mm}, from osu! api · F2 on game over exports a replay"),
        };
        return string.Join("\n", lines);
    }

    private static Control PlayLine(PlayRow x, string columns, bool pp)
    {
        var p = x.P;
        var grade = Ui.T(x.Grade, null);
        grade.FontWeight = FontWeight.Bold;
        grade.Foreground = GradeBrush(x.Grade, x.Silver);
        var title = Ui.T(p.Title, null);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        // no miss and no full combo: a slider break
        var miss = Num(p.Perfect ? "fc" : p.NMiss > 0 ? p.NMiss.ToString(Inv) : "sb", null);
        miss.Foreground = p.Perfect ? Ui.Acc : p.NMiss > 0 ? Ui.Warn : Ui.Dim;
        var form = Num(Pct(x.Form), null);
        if (double.IsFinite(x.Form)) form.Foreground = x.Form >= 0 ? Ui.Acc : Ui.Warn;
        var cells = new List<Control>
        {
            Ui.T(p.Played.ToLocalTime().ToString("HH:mm", Inv), "dim"), grade, title,
            Num(p.Length > 0 ? StatsMath.Clock(p.Length) : "-", "dim"), Num("100%", "dim"), Ui.T(ModText(p.Mods), "dim"),
            Num(Stars2(p.Stars), null), Num(Acc(p.Accuracy), null), Num(string.Create(Inv, $"{p.Combo}x"), "dim"), miss,
            Num(p.Hits >= 30 ? UrNum(p.Ur) : "", "dim"), form,
        };
        if (pp) cells.Add(Num(double.IsFinite(x.Pp) ? x.Pp.ToString("0", Inv) : "", null));
        var row = new Border
        {
            Padding = new Thickness(6, 3),
            Background = Brushes.Transparent,
            Child = Cols(columns, [.. cells]),
        };
        return row;
    }

    private static string PlayTip(PlayRow x)
    {
        var p = x.P;
        var lines = new List<string>
        {
            p.Title,
            string.Create(Inv, $"{(ModText(p.Mods) is { Length: > 0 } m ? m : "no mods")}, {Stars2(p.Stars)}, cs {p.CS:0.#} ar {p.AR:0.#} od {p.OD:0.#}, {p.Bpm:0} bpm, {StatsMath.Clock(p.Length)}"),
            string.Create(Inv, $"300 x{p.N300}, 100 x{p.N100}, 50 x{p.N50}, miss x{p.NMiss}: {Acc(p.Accuracy)}, grade {x.Grade}"),
            string.Create(Inv, $"combo {p.Combo}x") + (p.Perfect ? ", full combo" : p.NMiss == 0 ? ", a slider break" : "") + string.Create(Inv, $", score {p.Score:N0}"),
        };
        if (p.Hits >= 30 && double.IsFinite(p.Ur))
            lines.Add(string.Create(Inv, $"ur {p.Ur:0}, your hits {Math.Abs(p.Early):0.0} ms {(p.Early >= 0 ? "late" : "early")} on average"));
        if (p.KeySummary.Length > 0) lines.Add(p.KeySummary);
        if (double.IsFinite(p.Aim)) lines.Add(string.Create(Inv, $"aim: your clicks {p.Aim * 100:0}% of a circle's radius off its centre"));
        if (double.IsFinite(x.Form)) lines.Add($"form {Pct(x.Form)}: your accuracy against your norm on maps of this star rating");
        if (double.IsFinite(x.Pp)) lines.Add(string.Create(Inv, $"{x.Pp:0.#}pp on the osu! server"));
        if (x.New) lines.Add("your first pass of this map");
        lines.Add(string.Create(Inv, $"set {p.Played.ToLocalTime():dd.MM.yyyy HH:mm}"));
        return string.Join("\n", lines);
    }

    private static string DayTip(DayStat d)
    {
        var lines = new List<string>
        {
            string.Create(Inv, $"{d.Sessions} session(s), {d.First:HH:mm} - {d.Last:HH:mm}, {Dur(d.Minutes)} in passes"),
            string.Create(Inv, $"maps: {Stars1(d.Stars)}, {StatsMath.Clock(d.LengthS)} long, {d.Bpm:0} bpm (medians)"),
            string.Create(Inv, $"dt {d.DtShare * 100:0}%, hr {d.HrShare * 100:0}%, hd {d.HdShare * 100:0}%, new maps {d.NewShare * 100:0}%"),
            d.FormN > 0 ? string.Create(Inv, $"form {Pct(d.Form)} from {d.FormN} plays") : "form: no plays of the same difficulty to compare with",
        };
        if (d.Unusual != null) lines.Add("unusual: " + d.Unusual);
        return string.Join("\n", lines);
    }

    // ============================================================================================ progress

    private int trendRange = 1;
    private bool showScores;
    private static readonly int[] TrendDays = [14, 30, 90, 0];

    private Control ProgressTab(StatsReport r)
    {
        var col = Ui.Col();
        col.Spacing = 10;
        var readout = Ui.T("", "dim");
        readout.TextTrimming = TextTrimming.CharacterEllipsis;
        var host = new ContentControl();
        var description = Ui.T("");
        description.TextWrapping = TextWrapping.Wrap;
        var dates = Ui.T("", "dim");
        var legend = Ui.Row();
        CheckBox scores = null!;
        scores = Ui.Check("individual scores", () => showScores, on => { showScores = on; Refresh(); });
        void Refresh()
        {
            bool total = metric is Metric.Time or Metric.Plays;
            scores.IsVisible = !total;
            description.Text = metric switch
            {
                Metric.Acc => "mean accuracy on passed maps",
                Metric.Ur => "timing spread (ur)   /   lower means more consistent taps",
                Metric.Aim => "distance from centre as % of circle radius   /   lower is closer",
                Metric.Stars => "median difficulty of passed maps with mods",
                Metric.Form => "accuracy vs your usual on similar maps   /   above zero is better",
                Metric.Time => "time on maps, including recorded unfinished attempts",
                _ => "passes and recorded unfinished attempts"
            };
            var end = r.Days[0].Day;
            int days = TrendDays[trendRange];
            var start = days == 0 ? r.Days[^1].Day : end.AddDays(1-days);
            dates.Text = $"{start:dd.MM.yy} - {end:dd.MM.yy}";
            legend.Children.Clear();
            Border Mark(IBrush brush, double w, double h) => new() { Background = brush, Width = w, Height = h, VerticalAlignment = VerticalAlignment.Center };
            legend.Children.AddRange([Mark(total ? Ui.Dim : Ui.Fg, 8, total ? 13 : 8), Ui.T(total ? "daily total" : "day"),
                Mark(Ui.Acc, 25, 3), Ui.T(total ? "7-day average" : "7-day trend")]);
            if (showScores && !total) legend.Children.AddRange([Mark(PlayDot, 5, 5), Ui.T("score")]);
            readout.Text = "";
            host.Content = DayChart(r, readout, start, end);
        }
        Action<int> setMetric = _ => { }, setRange = _ => { };
        var metrics = Ui.Tabs(MetricNames, m => { metric = (Metric)m; setMetric(m); Refresh(); }, out setMetric);
        var ranges = Ui.Tabs(["14d", "30d", "90d", "all"], i => { trendRange = i; setRange(i); Refresh(); }, out setRange);
        setMetric((int)metric);
        setRange(trendRange);
        Refresh();
        var switches = new WrapPanel();
        switches.Children.AddRange([Ui.Row(Head("score trends"), ranges, dates), scores]);
        scores.Margin = new Thickness(16,0,0,0);
        col.Children.Add(Ui.Panel(Ui.Col(switches, metrics, description, host, legend, readout), 12));
        col.Children.Add(WeekComparison(r));
        if (r.Server.User is { } user) col.Children.Add(ProfilePanel(r.Server, user));

        // ---------------------------------------------------------- bests
        var tops = Head("top plays");
        ToolTip.SetTip(tops, "your bests among the passes nib has read, each the first pass to reach it. click one for replay analysis.");
        col.Children.Add(Ui.Panel(Ui.Col(tops, TopCards(r)), 12));

        // ---------------------------------------------------------- accuracy by star rating
        var readout2 = Ui.T("", "dim");
        var accHead = Head("accuracy by star rating");
        ToolTip.SetTip(accHead, "every pass by its star rating (with the mods played) and its accuracy. accent: the last 7 days, grey: " +
                                "before. the lines: the median of each half star with 3 passes or more. accent above grey: you play " +
                                "maps of that difficulty better than you did.");
        col.Children.Add(Ui.Panel(Ui.Col(Ui.Row(accHead, RecentLegend()), AccByStars(r, readout2), readout2), 12));
        return col;
    }

    private static Control WeekComparison(StatsReport r)
    {
        var (a,b) = (r.Last7, r.Prev7);
        var tables = new UniformGrid { Columns = 2 };
        tables.SizeChanged += (_, e) => tables.Columns = e.NewSize.Width < 920 ? 1 : 2;
        Grid Row(string label, string prev, string now, string delta, IBrush color, bool header = false)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("1.5*,*,*,1.15*"), Height = 25 };
            int i = 0;
            foreach (string value in new[] { label, prev, now, delta })
            {
                var cell = Ui.T(value);
                cell.Foreground = header || i == 1 ? Ui.Dim : i == 3 ? color : i == 2 ? Ui.Strong : Ui.Fg;
                if (!header && i == 2) cell.FontWeight = FontWeight.Bold;
                if (i > 0) cell.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(cell, i++);
                row.Children.Add(cell);
            }
            return row;
        }
        StackPanel Group(string label)
        {
            var group = Ui.Col(Row(label, "previous", "last 7d", "change", Ui.Dim, true));
            group.Spacing = 1;
            group.Margin = new Thickness(14, 3);
            tables.Children.Add(group);
            return group;
        }
        void Add(StackPanel group, string name, double prev, double now, Func<double,string> format,
            Func<double,string> delta, string tip, int direction = 0)
        {
            bool prevOk = b.Plays + b.Fails > 0 && double.IsFinite(prev);
            bool nowOk = double.IsFinite(now);
            double d = now - prev;
            var change = !prevOk || !nowOk ? "-" : format(prev) == format(now) ? "same" : delta(d);
            var color = change == "-" || change == "same" || direction == 0 ? Ui.Dim : Math.Sign(d) == direction ? Ui.Acc : Ui.Warn;
            var row = Row(name, prevOk ? format(prev) : "-", nowOk ? format(now) : "-", change, color);
            if (group.Children.Count % 2 == 1) row.Background = Ui.Bg2;
            ToolTip.SetTip(row, tip);
            group.Children.Add(row);
        }
        string Num(double n) => n.ToString("0", Inv);
        string Diff(double n) => n.ToString("+0;-0;0", Inv);
        string Points(double n) => (n*100).ToString("+0.##;-0.##;0", Inv) + " pts";
        var skill = Group("passed maps");
        Add(skill,"accuracy", b.Acc,a.Acc,Acc,Points,"mean accuracy, change in percentage points",1);
        Add(skill,"timing (ur)", b.Ur,a.Ur,UrNum,Diff,"median unstable rate, lower is better. minimum 30 hits per score",-1);
        Add(skill,"aim error", b.Aim,a.Aim,AimPct,Points,"median click distance as a percentage of circle radius, lower is better",-1);
        Add(skill,"vs usual", b.Form,a.Form,Pct,Points,"accuracy relative to your usual on similar maps",1);
        var volume = Group("activity");
        Add(volume,"passes", b.Plays,a.Plays,Num,Diff,"completed maps");
        Add(volume,"unfinished", b.Fails,a.Fails,Num,Diff,"recorded failed attempts");
        Add(volume,"map time", b.TotalMinutes,a.TotalMinutes,Dur,TimeDiff,"passes and recorded unfinished attempts");
        Add(volume,"difficulty", b.Stars,a.Stars,Stars2,v => v.ToString("+0.00;-0.00;0",Inv)+"*","median stars on passes");
        return Ui.Panel(Ui.Col(Head($"weekly comparison    {r.Today.AddDays(-13):dd.MM} - {r.Today.AddDays(-7):dd.MM}    /    {r.Today.AddDays(-6):dd.MM} - {r.Today:dd.MM}"), tables), 12);
    }

    private Control DayChart(StatsReport r, TextBlock readout, DateTime from, DateTime to)
    {
        var m = metric;
        bool sum = m is Metric.Time or Metric.Plays;
        var points = StatsMath.Series(r.Rows, m, from, to, activity: r.Days);
        double X(DateTime d) => (d - from).TotalDays;
        var chart = new Chart { Height = 250, X0 = -0.6, X1 = X(to) + 0.6, Readout = readout };

        var ys = points.SelectMany(p => new[] { p.Value, p.Rolling }).Where(double.IsFinite).ToList();
        if (!sum && showScores)
        {
            // every pass a grey dot, spread over its day in the order played
            foreach (var g in r.Rows.Where(x => x.Day >= from).GroupBy(x => x.Day))
            {
                var list = g.ToList();
                for (int k = 0; k < list.Count; k++)
                {
                    double x = X(g.Key) + (list.Count == 1 ? 0 : -0.32 + 0.64 * k / (list.Count - 1));
                    chart.Dots.Add(new Chart.Dot(x, StatsMath.Value(list[k], m), 5, PlayDot, list[k]));
                }
            }
            ys.AddRange(chart.Dots.Select(d => d.Y).Where(double.IsFinite));
            chart.HoverDot = tag =>
            {
                var row = (PlayRow)tag;
                return $"{row.P.Played.ToLocalTime():dd.MM HH:mm}   {ValueText(m, StatsMath.Value(row,m))}   {row.P.NMiss} misses   {row.P.Title}";
            };
            chart.ClickDot = tag => OpenScore(AsAttempt((PlayRow)tag));
        }
        if (ys.Count == 0) return Ui.T(m switch
        {
            Metric.Ur => "timing needs a replay with at least 30 hits. try a longer range.",
            Metric.Aim => "aim needs a replay with at least 30 notes. try a longer range.",
            _ => "no data for this period. try a longer range."
        }, "dim");
        double lo = sum ? 0 : ys.Min(), hi = ys.Max();
        double pad = Math.Max((hi - lo) * 0.08, MinPad(m));
        if (!sum) lo -= pad;
        if (m == Metric.Acc) lo = Math.Max(0,lo);
        hi += pad;
        if (m == Metric.Acc) hi = hi > 0.97 ? 1.002 : Math.Min(hi, 1.002);
        if (m is Metric.Ur or Metric.Aim or Metric.Stars) lo = Math.Max(lo, 0);
        (chart.Y0, chart.Y1) = (lo, hi);
        chart.YTicks = Chart.NiceTicks(lo, hi, 6);
        chart.YText = v => YLabel(m, v);
        if (m == Metric.Form) chart.Baseline = 0;
        chart.XLabels = ppu => DateLabels(from, to, ppu);
        chart.TrackDay = true;

        foreach (var p in points)
        {
            if (!double.IsFinite(p.Value) || (sum && p.Value <= 0)) continue;
            if (sum) chart.Bars.Add(new Chart.Bar(X(p.Day) - 0.3, X(p.Day) + 0.3, p.Value, Ui.Dim));
            else chart.Dots.Add(new Chart.Dot(X(p.Day), p.Value, 7, Ui.Fg));
        }
        chart.Lines.Add(new Chart.Line(points.Select(p => new Point(X(p.Day), p.Rolling)).ToList(), Ui.Acc));

        string Describe(SeriesPoint p) => $"{p.Day:dd.MM.yyyy}    " +
            (sum ? ValueText(m,p.Value) : p.Plays == 0 ? "no passes" : !double.IsFinite(p.Value) ? "no measurement" : $"{ValueText(m,p.Value)}   /   {Count(p.Plays,"pass","passes")}") +
            (double.IsFinite(p.Rolling) ? $"    7d   {RollingText(m,p.Rolling)}" : "");
        chart.Idle = Describe(points[^1]) + (showScores && !sum ? "    click a score for replay" : "    click a day for scores");
        readout.Text = chart.Idle;
        chart.HoverAt = (x, _) =>
        {
            int k = (int)Math.Round(x);
            return k < 0 || k >= points.Count ? null : Describe(points[k]);
        };
        chart.ClickAt = (x, _) =>
        {
            int k = (int)Math.Round(x);
            if (k < 0 || k >= points.Count || points[k].Plays == 0) return;
            picked = points[k].Day;
            ShowTab(0);
        };
        return chart;
    }

    private static double MinPad(Metric m) => m switch
    {
        Metric.Acc or Metric.Form => 0.004,
        Metric.Ur => 5,
        Metric.Aim => 0.02,
        Metric.Stars => 0.2,
        Metric.Time => 5,
        _ => 1,
    };

    private static string YLabel(Metric m, double v) => m switch
    {
        Metric.Acc => string.Create(Inv, $"{v * 100:0.#}%"),
        Metric.Aim => string.Create(Inv, $"{v * 100:0}%"),
        Metric.Stars => string.Create(Inv, $"{v:0.#}*"),
        Metric.Form => string.Create(Inv, $"{v * 100:+0.#;-0.#;0}%"),
        Metric.Time => Dur(v),
        _ => v.ToString("0.#", Inv),
    };

    private static string ValueText(Metric m, double v) => m switch
    {
        Metric.Acc => "acc " + Acc(v),
        Metric.Ur => "ur " + UrNum(v),
        Metric.Aim => "aim " + AimPct(v),
        Metric.Stars => Stars2(v) + " (median)",
        Metric.Form => "form " + Pct(v),
        Metric.Time => Dur(v),
        _ => Count((int)Math.Round(v), "attempt"),
    };

    private static string RollingText(Metric m, double v) =>
        !double.IsFinite(v) ? "no passes"
        : m == Metric.Time ? Dur(v) + " a day"
        : m == Metric.Plays ? string.Create(Inv, $"{v:0.#} attempts a day")
        : ValueText(m, v);

    /// <summary>Day labels as dense as fit: every day, every 2nd (ending today), mondays, every 2nd monday, months.</summary>
    private static IEnumerable<(double, string)> DateLabels(DateTime from, DateTime to, double pxPerDay)
    {
        int step = new[] { 1, 2, 7, 14 }.FirstOrDefault(s => s * pxPerDay >= 54);
        if (step == 0)
        {
            int every = new[] { 1, 2, 3, 6 }.FirstOrDefault(k => k * 30 * pxPerDay >= 54, 12);
            for (var d = new DateTime(from.Year, from.Month, 1).AddMonths(1); d <= to; d = d.AddMonths(every))
                yield return ((d - from).TotalDays, d.ToString(d.Month == 1 ? "MMM yyyy" : "MMM", Inv).ToLowerInvariant());
            yield break;
        }
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            bool at = step < 7 ? (to - d).Days % step == 0 : d.DayOfWeek == DayOfWeek.Monday && (d - from).Days / 7 % (step / 7) == 0;
            if (at) yield return ((d - from).TotalDays, d.ToString("dd.MM", Inv));
        }
    }

    private Control TopCards(StatsReport r)
    {
        if (r.Tops.Count == 0) return Ui.T("no passes to compare yet.", "dim");
        var grid = new UniformGrid { Columns = 3 };
        foreach (var t in r.Tops)
        {
            var label = Ui.T(t.Name, "dim");
            label.FontSize = 12;
            var title = Ui.T(t.Row.P.Title, null);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var mods = ModText(t.Row.P.Mods);
            var sub = Ui.T(string.Create(Inv, $"{Acc(t.Row.P.Accuracy)}, {(mods.Length > 0 ? mods : "no mods")}, {DayName(t.Row.Day)} {t.Row.Day:yyyy}"), "dim");
            sub.FontSize = 12;
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            var body = Ui.Col(label, Value(t.Value, 18, null), title, sub);
            body.Spacing = 2;
            var card = new Border { Background = Ui.Bg2, Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 8, 8), Child = body, Cursor = HandCursor };
            card.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) OpenScore(AsAttempt(t.Row));
            };
            grid.Children.Add(card);
        }
        return grid;
    }

    private Control AccByStars(StatsReport r, TextBlock readout)
    {
        var rows = r.Rows.Where(x => double.IsFinite(x.P.Stars)).ToList();
        if (rows.Count < 5) return Ui.T("not enough passes yet.", "dim");
        var recent = r.Today.AddDays(-6);
        var stars = rows.Select(x => x.P.Stars).OrderBy(v => v).ToList();
        var accs = rows.Select(x => x.P.Accuracy).OrderBy(v => v).ToList();
        double sLo = Math.Floor(stars[(int)(stars.Count * 0.01)] * 2) / 2, sHi = Math.Ceiling(stars[(int)Math.Min(stars.Count - 1, stars.Count * 0.99)] * 2) / 2;
        if (sHi - sLo < 1) (sLo, sHi) = (sLo - 0.5, sHi + 0.5);
        double aLo = Math.Max(0, Math.Floor(accs[(int)(accs.Count * 0.03)] * 100) / 100 - 0.005);
        var chart = new Chart { Height = 240, X0 = sLo - 0.1, X1 = sHi + 0.1, Y0 = aLo, Y1 = 1.004, Readout = readout };
        chart.YTicks = Chart.NiceTicks(aLo, 1, 4);
        chart.YText = v => string.Create(Inv, $"{v * 100:0.#}%");
        chart.XLabels = ppu => StarLabels(sLo, sHi, ppu);
        foreach (var x in rows.Where(x => x.Day < recent)) chart.Dots.Add(new Chart.Dot(x.P.Stars, x.P.Accuracy, 4, PlayDot, x));
        foreach (var x in rows.Where(x => x.Day >= recent)) chart.Dots.Add(new Chart.Dot(x.P.Stars, x.P.Accuracy, 5, Ui.Acc, x));
        chart.Lines.Add(new Chart.Line(BinMedians(rows.Where(x => x.Day < recent)), Ui.Dim));
        chart.Lines.Add(new Chart.Line(BinMedians(rows.Where(x => x.Day >= recent)), Ui.Acc));
        chart.Idle = "hover a score for details, click for replay analysis.";
        readout.Text = chart.Idle;
        chart.HoverDot = o => o is PlayRow x ? $"{Stars2(x.P.Stars)}  {Acc(x.P.Accuracy)}  {x.P.Title}  ({DayName(x.Day)})" : "";
        chart.ClickDot = o => OpenScore(AsAttempt((PlayRow)o));
        return chart;
    }

    /// <summary>The median accuracy of each half star with 3 passes or more; a gap where one has fewer.</summary>
    private static List<Point> BinMedians(IEnumerable<PlayRow> rows)
    {
        var points = new List<Point>();
        double? last = null;
        foreach (var g in rows.GroupBy(x => Math.Floor(x.P.Stars * 2) / 2).OrderBy(g => g.Key))
        {
            if (last is { } l && g.Key - l > 0.5 + 1e-9) points.Add(new Point(double.NaN, double.NaN));
            points.Add(g.Count() >= 3 ? new Point(g.Key + 0.25, StatsMath.Median(g.Select(x => x.P.Accuracy))) : new Point(double.NaN, double.NaN));
            last = g.Key;
        }
        return points;
    }

    private static IEnumerable<(double, string)> StarLabels(double lo, double hi, double pxPerStar)
    {
        double step = pxPerStar * 0.5 >= 44 ? 0.5 : pxPerStar >= 44 ? 1 : 2;
        for (double s = Math.Ceiling(lo / step) * step; s <= hi + 1e-9; s += step)
            yield return (s, string.Create(Inv, $"{s:0.#}*"));
    }

    private static Control RecentLegend()
    {
        var row = Ui.Row(new Border { Width = 11, Height = 11, Background = Ui.Acc, VerticalAlignment = VerticalAlignment.Center },
                         Ui.T("last 7 days", "dim"),
                         new Border { Width = 11, Height = 11, Background = PlayDot, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) },
                         Ui.T("before", "dim"));
        row.Spacing = 6;
        row.Margin = new Thickness(18, 0, 0, 0);
        return row;
    }

    // ============================================================================================ rank and pp

    private Control ProfilePanel(ServerData server, ServerUser u)
    {
        var readout = Ui.T("", "dim");
        readout.TextWrapping = TextWrapping.Wrap;
        var host = new ContentControl();
        Action<int> set = _ => { };
        var switcher = Ui.Tabs(["rank", "pp"], i =>
        {
            profileChart = i;
            set(i);
            readout.Text = "";
            host.Content = ProfileChart(server, u, readout);
        }, out set);
        set(profileChart);
        host.Content = ProfileChart(server, u, readout);
        switcher.Margin = new Thickness(18, 0, 0, 0);
        var head = Head("rank and pp");
        ToolTip.SetTip(head, "from the osu! server. rank: a point a day, up is better; the server shows 90 days, nib keeps every day it " +
                             "saw, so this grows past 90. pp: what nib saw at each sync, from the first one on.");
        return Ui.Panel(Ui.Col(Ui.Row(head, switcher), host, readout), 12);
    }

    private static Control ProfileChart(ServerData server, ServerUser u, TextBlock readout) =>
        profileChart == 0 ? RankChart(server, u, readout) : PpChart(server.Profile, readout);

    private static Control RankChart(ServerData server, ServerUser u, TextBlock readout)
    {
        // every day nib kept (rank.tsv), else the server's 90 days as they came
        var kept = server.Ranks.Count >= 2 ? server.Ranks
            : u.RankHistory.Select((r, i) => (Day: u.Fetched.Date.AddDays(i - (u.RankHistory.Length - 1)), Rank: r)).Where(x => x.Rank > 0).ToList();
        if (kept.Count < 2) return Ui.T("the server has no rank history for you yet.", "dim");
        var first = kept[0].Day;
        int n = (kept[^1].Day - first).Days + 1;
        var byDay = kept.GroupBy(x => x.Day).ToDictionary(g => g.Key, g => g.Last().Rank);
        var h = Enumerable.Range(0, n).Select(i => byDay.GetValueOrDefault(first.AddDays(i))).ToArray();
        var ranked = h.Where(v => v > 0).ToList();
        DateTime DayOf(int i) => first.AddDays(i);
        double lo = -ranked.Max(), hi = -ranked.Min(), pad = Math.Max((hi - lo) * 0.08, 5);
        var chart = new Chart { Height = 180, X0 = -0.6, X1 = n - 0.4, Y0 = lo - pad, Y1 = hi + pad, Readout = readout };
        chart.YTicks = Chart.NiceTicks(chart.Y0, chart.Y1, 5);
        chart.YText = v => string.Create(Inv, $"#{-v:#,0}");
        chart.XLabels = ppu => DateLabels(DayOf(0), DayOf(n - 1), ppu);
        chart.Lines.Add(new Chart.Line(Enumerable.Range(0, n).Select(i => h[i] > 0 ? new Point(i, -h[i]) : new Point(double.NaN, double.NaN)).ToList(), Ui.Acc));
        if (h[^1] > 0) chart.Dots.Add(new Chart.Dot(n - 1, -h[^1], 7, Ui.Fg));
        chart.TrackDay = true;
        int gain = ranked[0] - ranked[^1];
        chart.Idle = string.Create(Inv, $"{first:dd.MM.yy}   #{ranked[0]:#,0}     {kept[^1].Day:dd.MM.yy}   #{ranked[^1]:#,0}     ") +
            (gain == 0 ? "unchanged" : $"{(gain > 0 ? "up" : "down")} {Math.Abs(gain)} places") +
            (u.PeakRank > 0 ? string.Create(Inv, $"     peak   #{u.PeakRank:#,0} on {u.PeakDate.ToLocalTime():dd.MM.yy}") : "");
        readout.Text = chart.Idle;
        chart.HoverAt = (x, _) =>
        {
            int k = (int)Math.Round(x);
            if (k < 0 || k >= n || h[k] <= 0) return null;
            string change = k > 0 && h[k - 1] > 0 && h[k - 1] != h[k] ? string.Create(Inv, $", {h[k - 1] - h[k]:+#,0;-#,0} that day") : "";
            return string.Create(Inv, $"{DayName(DayOf(k))}: #{h[k]:#,0}") + change;
        };
        return chart;
    }

    private static Control PpChart(List<ProfilePoint> profile, TextBlock readout)
    {
        var points = profile.Where(p => double.IsFinite(p.Pp) && p.Pp > 0).OrderBy(p => p.Time).ToList();
        if (points.Count < 2 || points[^1].Time - points[0].Time < TimeSpan.FromHours(12))
        {
            readout.Text = "";
            return Ui.T("pp over time starts with nib's first sync and fills in as it syncs (a point when something moved, or every 6 hours).", "dim");
        }
        var t0 = points[0].Time.ToLocalTime().Date;
        var t1 = points[^1].Time.ToLocalTime().Date;
        double X(DateTime t) => (t.ToLocalTime() - t0).TotalDays;
        double lo = points.Min(p => p.Pp), hi = points.Max(p => p.Pp), pad = Math.Max((hi - lo) * 0.1, 2);
        var chart = new Chart { Height = 220, X0 = -0.3, X1 = Math.Max(1, X(points[^1].Time)) + 0.3, Y0 = lo - pad, Y1 = hi + pad, Readout = readout };
        chart.YTicks = Chart.NiceTicks(chart.Y0, chart.Y1, 5);
        chart.YText = v => string.Create(Inv, $"{v:#,0}");
        chart.XLabels = ppu => DateLabels(t0, t1, ppu);
        chart.Lines.Add(new Chart.Line(points.Select(p => new Point(X(p.Time), p.Pp)).ToList(), Ui.Acc));
        foreach (var p in points) chart.Dots.Add(new Chart.Dot(X(p.Time), p.Pp, 5, Ui.Fg));
        chart.Idle = string.Create(Inv, $"pp at each sync since {t0:dd.MM.yyyy}: {points[0].Pp:#,0} then, {points[^1].Pp:#,0} now ({points[^1].Pp - points[0].Pp:+#,0.#;-#,0.#;0}).");
        readout.Text = chart.Idle;
        chart.HoverAt = (x, _) =>
        {
            var p = points.MinBy(q => Math.Abs(X(q.Time) - x));
            return string.Create(Inv, $"{p.Time.ToLocalTime():dd.MM HH:mm}: {p.Pp:#,0.#}pp, #{p.Rank:#,0}, {p.PlayCount:#,0} plays");
        };
        return chart;
    }

    // ============================================================================================ osu! api

    private Control ApiTab(StatsReport? r)
    {
        var col = Ui.Col();
        col.Spacing = 10;
        ServerData server;
        try { server = r?.Server ?? ServerData.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { server = ServerData.None; }
        col.Children.Add(ApiForm(r));
        if (server.User is { } u)
        {
            col.Children.Add(ProfileTiles(u));
            if (u.Monthly.Count > 0) col.Children.Add(MonthlyPanel(u));
        }
        var best = server.Scores.Where(s => s.Best && s.Passed && double.IsFinite(s.Pp)).OrderByDescending(s => s.Pp).ToList();
        if (best.Count > 0) col.Children.Add(BestPanel(best));
        if (server.Scores.Count > 0) col.Children.Add(KeptLine(server));
        return col;
    }

    private Control ApiForm(StatsReport? r)
    {
        bool hasSecret = HasSecret();
        if (draft == null)
        {
            var saved = ApiSettings.Load();
            draft = new ApiSettings { ClientId = saved.ClientId, User = saved.User.Length > 0 ? saved.User : r?.Player ?? "", Sync = saved.Sync };
        }
        var form = draft;
        var head = Head("osu! api");
        ToolTip.SetTip(head, "with an app of your own on osu.ppy.sh, nib asks the osu! server for your profile and your scores: the fails " +
                             "too, plays from other pcs, pp and rank. public data only, read only, nothing goes anywhere else.");
        apiStatus = Ui.T("", null);
        apiStatus.TextWrapping = TextWrapping.Wrap;
        UpdateApiText();

        var id = new TextBox { Text = form.ClientId, Width = 200, PlaceholderText = "a number", HorizontalAlignment = HorizontalAlignment.Left };
        id.TextChanged += (_, _) => form.ClientId = id.Text ?? "";
        var secret = new TextBox { Text = secretDraft, Width = 380, PasswordChar = '*', PlaceholderText = hasSecret ? "saved; paste a new one to replace it" : "paste it here" };
        var secretRow = Ui.Row(secret, Ui.T(hasSecret ? "saved" : "", "dim"));
        secretRow.HorizontalAlignment = HorizontalAlignment.Left;
        secret.TextChanged += (_, _) => secretDraft = secret.Text ?? "";
        ToolTip.SetTip(secret, OperatingSystem.IsLinux() ? "stored in the desktop keyring with secret-tool" : "windows' credential manager keeps it (\"" + SecretStore.Target + "\"), not a file. nib never shows it again.");
        var user = new TextBox { Text = form.User, Width = 200, PlaceholderText = r?.Player is { Length: > 0 } p ? p : "your osu! name", HorizontalAlignment = HorizontalAlignment.Left };
        user.TextChanged += (_, _) => form.User = user.Text ?? "";
        ToolTip.SetTip(user, "your osu! name or your user id" + (r?.Player is { Length: > 0 } pl ? $" (your replays say \"{pl}\")" : ""));
        var sync = Ui.Check("keep syncing while nib runs", () => form.Sync, v =>
        {
            form.Sync = v;
            if (File.Exists(ApiSettings.DefaultFile))
            {
                var s = ApiSettings.Load();
                s.Sync = v;
                s.Save();
            }
        });
        ToolTip.SetTip(sync, "every 10 minutes while osu! runs, every 3 hours otherwise (plays on other pcs). the server lists your " +
                             "recent plays, fails too, for 24 hours only: nib keeps them as they come while it runs (the tray counts). " +
                             "a day nib does not run loses that day's fails.");

        var save = Ui.B("save and sync", SaveAndSync, "primary");
        var now = Ui.B(ServerService.Running ? "syncing..." : "sync now", () => _ = ServerService.Sync(asked: true));
        var forget = Ui.B("forget", Forget, "danger");
        ToolTip.SetTip(forget, "removes the client id and the secret. the scores nib kept stay.");

        var help = Ui.T("1. on osu.ppy.sh: settings, oauth, \"new oauth application\". any name (nib), callback url http://localhost (not used).\n" +
                        "2. copy its client id and client secret here, check your osu! name, save.", "dim");
        help.TextWrapping = TextWrapping.Wrap;
        var fields = Ui.Col(
            Ui.Field("client id", id),
            Ui.Field("client secret", secretRow),
            Ui.Field("your osu! name", user),
            sync,
            Ui.Row(save, now, forget));
        fields.Spacing = 8;
        var col = Ui.Col(head, apiStatus, fields, help);
        col.Spacing = 10;
        return Ui.Panel(col, 12);
    }

    private static bool HasSecret()
    {
        try { return SecretStore.Load() is { Secret.Length: > 0 }; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private void SaveAndSync()
    {
        if (draft == null) return;
        string id = draft.ClientId.Trim(), user = draft.User.Trim(), secret = secretDraft.Trim();
        if (!long.TryParse(id, NumberStyles.None, Inv, out _))
        {
            ServerService.Note("the client id is a number: copy it from your oauth app on osu.ppy.sh.", true);
            return;
        }
        if (user.Length == 0)
        {
            ServerService.Note("type your osu! name (or your user id).", true);
            return;
        }
        try
        {
            if (secret.Length > 0) SecretStore.Save(id, secret);
            else if (!HasSecret())
            {
                ServerService.Note("paste the client secret too.", true);
                return;
            }
            new ApiSettings { ClientId = id, User = user, Sync = draft.Sync }.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ServerService.Note("could not save: " + e.Message, true);
            return;
        }
        secretDraft = "";
        Rebuild();  // the secret box empties and says it is saved
        _ = ServerService.Sync(asked: true);
    }

    private void Forget()
    {
        try { SecretStore.Delete(); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        var s = ApiSettings.Load();
        try { new ApiSettings { ClientId = "", User = s.User, Sync = s.Sync }.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        draft = null;
        secretDraft = "";
        ServerService.Note("forgot the client id and the secret. the scores nib kept stay in %APPDATA%\\nib\\stats.", false);
        Rebuild();
    }

    private static Control ProfileTiles(ServerUser u)
    {
        var head = Head("your profile on the server");
        ToolTip.SetTip(head, string.Create(Inv, $"osu!standard, as the server said at {u.Fetched.ToLocalTime():dd.MM.yyyy HH:mm}."));
        var grid = new UniformGrid { Columns = 4 };
        void Add(string label, string value, string sub, string tip)
        {
            var t = Tile(label, value, sub, tip, width: double.NaN);
            t.Margin = new Thickness(0, 0, 8, 8);
            grid.Children.Add(t);
        }
        Add("pp", string.Create(Inv, $"{u.Pp:#,0.#}"), "performance points", "osu!'s pp: your top plays, weighted");
        Add("global rank", u.Rank > 0 ? string.Create(Inv, $"#{u.Rank:#,0}") : "-", u.PeakRank > 0 ? string.Create(Inv, $"peak #{u.PeakRank:#,0}") : "",
            u.PeakRank > 0 ? string.Create(Inv, $"your best rank: #{u.PeakRank:#,0} on {u.PeakDate.ToLocalTime():dd.MM.yyyy}") : "");
        Add("country rank", u.CountryRank > 0 ? string.Create(Inv, $"#{u.CountryRank:#,0}") : "-", u.Country.ToLowerInvariant(), "");
        Add("accuracy", Acc(u.Accuracy), "weighted like your pp", "osu!'s profile accuracy: of your top plays, weighted like pp");
        Add("play count", string.Create(Inv, $"{u.PlayCount:#,0}"), "fails and retries too", "every play the server counted, failed and quit ones too");
        Add("play time", string.Create(Inv, $"{u.PlayTime / 3600.0:#,0} h"), string.Create(Inv, $"{u.TotalHits:#,0} hits"), "time played, as the server counts it");
        Add("level", u.Level.ToString(Inv), string.Create(Inv, $"{u.LevelProgress:0}% to {u.Level + 1}"), "");
        Add("ranked score", Big(u.RankedScore), string.Create(Inv, $"SS {u.SS + u.SSH}, S {u.S + u.SH}, A {u.A}"), "the score of your best play on each ranked map, summed; and your grades there");
        var col = Ui.Col(head, grid);
        col.Spacing = 8;
        return col;
    }

    private static string Big(long v) => v >= 1_000_000_000 ? string.Create(Inv, $"{v / 1e9:0.##}b") : v >= 1_000_000 ? string.Create(Inv, $"{v / 1e6:0.#}m") : v.ToString("#,0", Inv);

    private static Control MonthlyPanel(ServerUser u)
    {
        var first = new DateTime(u.Monthly[0].Month.Year, u.Monthly[0].Month.Month, 1);
        var last = new DateTime(u.Monthly[^1].Month.Year, u.Monthly[^1].Month.Month, 1);
        var byMonth = u.Monthly.GroupBy(m => new DateTime(m.Month.Year, m.Month.Month, 1)).ToDictionary(g => g.Key, g => g.Sum(m => m.Count));
        var months = new List<(DateTime Month, int Count)>();
        for (var m = first; m <= last; m = m.AddMonths(1)) months.Add((m, byMonth.GetValueOrDefault(m)));
        int max = Math.Max(1, months.Max(m => m.Count));
        var readout = Ui.T("", "dim");
        var chart = new Chart { Height = 170, X0 = -0.7, X1 = months.Count - 0.3, Y0 = 0, Y1 = max * 1.1, Readout = readout };
        chart.YTicks = Chart.NiceTicks(0, max * 1.1, 4);
        chart.YText = v => v.ToString("#,0", Inv);
        for (int i = 0; i < months.Count; i++)
            chart.Bars.Add(new Chart.Bar(i - 0.38, i + 0.38, months[i].Count, i == months.Count - 1 ? Ui.Acc : Ui.Dim));
        chart.XLabels = ppu => MonthLabels(months, ppu);
        chart.Idle = string.Create(Inv, $"plays a month since {first:MMM yyyy}, as the server counts them (fails and retries too). this month highlighted.").ToLowerInvariant();
        readout.Text = chart.Idle;
        chart.HoverAt = (x, _) =>
        {
            int k = (int)Math.Round(x);
            return k < 0 || k >= months.Count ? null : string.Create(Inv, $"{months[k].Month:MMM yyyy}: {months[k].Count:#,0} plays").ToLowerInvariant();
        };
        var head = Head("plays per month");
        return Ui.Panel(Ui.Col(head, chart, readout), 12);
    }

    private static IEnumerable<(double, string)> MonthLabels(List<(DateTime Month, int Count)> months, double pxPerMonth)
    {
        int every = new[] { 1, 3, 6, 12, 24 }.FirstOrDefault(k => k * pxPerMonth >= 54, 48);
        for (int i = 0; i < months.Count; i++)
        {
            var m = months[i].Month;
            bool at = every < 12 ? (m.Month - 1) % every == 0 : m.Month == 1 && m.Year % (every / 12) == 0;
            if (at) yield return (i, (every < 12 && m.Month != 1 ? m.ToString("MMM", Inv) : m.ToString("yyyy", Inv)).ToLowerInvariant());
        }
    }

    private Control BestPanel(List<ServerScore> best)
    {
        const string columns = "36,62,*,56,58,66,62,48,92";
        var head = Head("your top plays on the server");
        ToolTip.SetTip(head, "your 200 plays worth the most pp, as the server keeps them (it updates once a day).");
        var col = Ui.Col(head);
        col.Spacing = 0;
        col.Children.Add(new Border
        {
            Padding = new Thickness(6, 6, 6, 4),
            Child = Cols(columns, Num("", null), Num("pp", "dim"), Ui.T("map", "dim"), Ui.T("mods", "dim"), Num("stars", "dim"), Num("acc", "dim"),
                         Num("combo", "dim"), Num("miss", "dim"), Num("set", "dim")),
        });
        int n = 0;
        foreach (var s in best.Take(allTops ? best.Count : 20))
        {
            n++;
            var pp = Num(s.Pp.ToString("0", Inv), null);
            pp.FontWeight = FontWeight.Bold;
            var title = Ui.T(s.Title, null);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var miss = Num(s.Perfect ? "fc" : s.NMiss > 0 ? s.NMiss.ToString(Inv) : "sb", null);
            miss.Foreground = s.Perfect ? Ui.Acc : s.NMiss > 0 ? Ui.Warn : Ui.Dim;
            var row = new Border
            {
                Padding = new Thickness(6, 3),
                Background = Brushes.Transparent,
                Child = Cols(columns, Num(n.ToString(Inv), "dim"), pp, title, Ui.T(ModText(s.Mods), "dim"), Num(Stars2(s.Stars), null),
                             Num(Acc(s.Accuracy), null), Num(string.Create(Inv, $"{s.Combo}x"), "dim"), miss,
                             Num(s.Ended.ToLocalTime().ToString("dd.MM.yyyy", Inv), "dim")),
            };
            row.Cursor = HandCursor;
            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || StatsService.Report is not { } report) return;
                var score = report.Rows.FirstOrDefault(x => s.Id > 0 && x.ScoreId == s.Id) ??
                    new PlayRow(StatsMath.FromServer(s,report.Player), StatsMath.GameDay(s.Ended), 0, double.NaN, false, s.Rank)
                        { FromServer = true, ScoreId = s.Id, Pp = s.Pp };
                OpenScore(AsAttempt(score));
            };
            col.Children.Add(row);
        }
        if (!allTops && best.Count > 20)
        {
            var more = Ui.B($"all {best.Count}", () =>
            {
                allTops = true;
                Rebuild();
            });
            more.Margin = new Thickness(6, 6, 0, 0);
            col.Children.Add(more);
        }
        return Ui.Panel(col, 12);
    }

    private static Control KeptLine(ServerData server)
    {
        var recent = server.Scores.Where(s => s.Recent).ToList();
        int passes = recent.Count(s => s.Passed);
        string Since(DateTime t) => string.Create(Inv, $" since {t.ToLocalTime():dd.MM.yyyy}");
        var parts = new List<string>
        {
            $"{Count(recent.Count, "play")} ({Count(passes, "pass", "passes")}, {Count(recent.Count - passes, "fail")})" + (recent.Count > 0 ? Since(recent.Min(s => s.Ended)) : ""),
            Count(server.Scores.Count(s => s.Best), "top play"),
        };
        if (server.Ranks.Count > 0) parts.Add($"rank for {Count(server.Ranks.Count, "day")}" + string.Create(Inv, $" since {server.Ranks[0].Day:dd.MM.yyyy}"));
        if (server.Profile.Count > 0) parts.Add($"pp at {Count(server.Profile.Count, "point")}" + Since(server.Profile[0].Time));
        var t = Ui.T("nib keeps for good: " + string.Join(", ", parts) + ". in %APPDATA%\\nib\\stats, outside nib's folder (a new nib.exe does not touch it), " +
                     "with a copy of each file for each of the last 14 days in stats\\backup.", "dim");
        t.TextWrapping = TextWrapping.Wrap;
        ToolTip.SetTip(t, "files: server.tsv (scores), profile.tsv (pp and ranks at each sync), rank.tsv (rank by day), user.txt (the latest profile). " +
                          "they only grow: a newer nib adds columns at the end, a line nib cannot read stays as it is, and a write with fewer lines " +
                          "than the file holds is refused.");
        return t;
    }

    // ============================================================================================ hand & setups

    private static Control HandTab(StatsReport r)
    {
        var taps = Ui.Col(Ui.H("keyboard   last 14 game days with replay data"));
        foreach (var day in r.Rows.Where(x=>x.P.K1 + x.P.K2 > 0).GroupBy(x=>x.Day).OrderByDescending(g=>g.Key).Take(14))
        {
            var sums = new Play
            {
                K1 = day.Sum(x=>x.P.K1), K2 = day.Sum(x=>x.P.K2),
                K1Ms = day.Sum(x=>x.P.K1Ms), K2Ms = day.Sum(x=>x.P.K2Ms),
                Pairs = day.Sum(x=>x.P.Pairs), Switches = day.Sum(x=>x.P.Switches)
            };
            taps.Children.Add(Ui.T(DayName(day.Key) + "   " + sums.KeySummary));
        }
        var col = Ui.Col();
        if (taps.Children.Count > 1)
        {
            taps.Children.Add(Ui.T("negative = early · alternate = key changes between consecutive hits in a run", "dim"));
            col.Children.Add(Ui.Panel(taps));
        }
        col.Children.Add(Setups(r));
        col.Children.Add(Weeks(r));
        col.Children.Add(Fatigue(r));
        col.Spacing = 10;
        return col;
    }

    private static Control Weeks(StatsReport r)
    {
        var title = Ui.H("your hand, week by week");
        ToolTip.SetTip(title, "the snap analysis of the lab on every jump of the week's plays: gain = how far your snaps go against the " +
                              "jumps (1.00 = the area fits), x / y per axis, turned = how far your snaps are rotated. ± is the standard " +
                              "error over the plays. a change of area changes it too: see the setups above.");
        var col = Ui.Col(title);
        var shown = r.Weeks.Where(w => w.Hand != null).Take(12).ToList();
        if (shown.Count == 0) col.Children.Add(Ui.T("not enough jumps yet (30 per week).", "dim"));
        foreach (var w in shown)
        {
            var h = w.Hand!;
            var row = Line(
                (w.Name, 130, null),
                (Count(h.Jumps, "jump"), 100, "dim"),
                (string.Create(Inv, $"gain {h.Gain:0.00}") + Se(h.GainSe, "0.00"), 150, null),
                (string.Create(Inv, $"x {h.GainX:0.00}"), 70, "dim"),
                (string.Create(Inv, $"y {h.GainY:0.00}"), 70, "dim"),
                (string.Create(Inv, $"turned {h.RotDeg:+0.0;-0.0;0.0}°") + Se(h.RotSe, "0.0"), 170, "dim"));
            ((TextBlock)row.Children[2]).Foreground = Math.Abs(h.Gain - 1) >= Math.Max(0.02, 2 * (double.IsFinite(h.GainSe) ? h.GainSe : 0)) ? Ui.Warn : Ui.Acc;
            ToolTip.SetTip(row, string.Create(Inv, $"{Count(w.Plays, "pass", "passes")} on {Count(w.Days, "day")}, {h.Plays} with jumps"));
            col.Children.Add(row);
        }
        return Ui.Panel(col, 12);
    }

    private static Control Fatigue(StatsReport r)
    {
        var title = Ui.H("over a session");
        ToolTip.SetTip(title, "every play by how long you had been playing when it started (a pause of 30 minutes starts a new " +
                              "session). form as in days. passes only: if you fail more when tired, the passes left look better than " +
                              "the playing was.");
        var col = Ui.Col(title);
        foreach (var g in r.Fatigue) col.Children.Add(GroupRow(g, 110));
        return Ui.Panel(col, 12);
    }

    private static Control Setups(StatsReport r)
    {
        var title = Ui.H("your setups");
        ToolTip.SetTip(title, "every play is matched to the profile nib drove the pen with when it ended (nib keeps a journal while it " +
                              "runs, window or tray; lab rounds are left out). form, ur and gain compare setups on your own norm. a " +
                              "difference counts when it is bigger than about twice its ±. different setups often meet different " +
                              "maps and days: let each run for a few days.");
        var col = Ui.Col(title);
        foreach (var g in r.Setups)
        {
            var row = GroupRow(g, 0);
            var name = Ui.T((g.Current ? "now   " : "      ") + g.Name, g.Current ? "h" : null);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var line = Ui.Col(name, row);
            line.Spacing = 2;
            col.Children.Add(line);
        }
        if (r.Setups.Count(s => s.Name != StatsMath.BeforeJournal && s.Name != StatsMath.NoNib) <= 1)
        {
            var hint = Ui.T("the journal starts with this version: plays from now on are matched to the setup nib drove the pen with. " +
                            "change a setting, play a few days, and the setups compare here.", "dim");
            hint.TextWrapping = TextWrapping.Wrap;
            col.Children.Add(hint);
        }
        return Ui.Panel(col, 12);
    }

    private static StackPanel GroupRow(GroupStat g, double nameWidth)
    {
        var row = Ui.Row();
        if (nameWidth > 0) row.Children.Add(Cell(g.Name, nameWidth, null));
        else row.Margin = new Thickness(54, 0, 0, 0);
        row.Children.Add(Cell(Count(g.Plays, "pass", "passes"), 100, null));
        row.Children.Add(Cell(Count(g.Days, "day"), 70, "dim"));
        row.Children.Add(new FormBar(g.Form, g.FormN > 0));
        row.Children.Add(Cell(g.FormN > 0 ? Pct(g.Form) + Se(g.FormSe * 100, "0.0") : "", 120, null));
        row.Children.Add(Cell(g.Ur is var u && double.IsFinite(u) ? "ur " + UrNum(u) : "", 70, "dim"));
        row.Children.Add(Cell(double.IsFinite(g.Aim) ? "aim " + AimPct(g.Aim) : "", 80, "dim"));
        row.Children.Add(Cell(g.Hand is { } h ? string.Create(Inv, $"gain {h.Gain:0.00}") + Se(h.GainSe, "0.00") : "", 150, "dim"));
        ToolTip.SetTip(row, string.Create(Inv, $"{g.First:dd.MM HH:mm} - {g.Last:dd.MM HH:mm}") +
                            (g.FormN > 0 ? string.Create(Inv, $"\nform from {g.FormN} plays") : "") +
                            (g.Hand is { } hh ? string.Create(Inv, $"\nhand: {hh.Jumps} jumps, x {hh.GainX:0.00}, y {hh.GainY:0.00}, turned {hh.RotDeg:+0.0;-0.0;0.0}°") : ""));
        return row;
    }

    // ============================================================================================ pieces

    /// <summary>A heading inside a row (no margin above, unlike "h" on its own).</summary>
    private static TextBlock Head(string text)
    {
        var t = Ui.H(text);
        t.Margin = new Thickness(0);
        return t;
    }

    private static WrapPanel Tiles(params Control[] tiles)
    {
        var w = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        w.Children.AddRange(tiles);
        return w;
    }

    private static TextBlock Value(string text, double size, IBrush? brush)
    {
        var t = Ui.T(text, null);
        t.FontSize = size;
        t.FontWeight = FontWeight.Bold;
        t.Foreground = brush ?? Ui.Strong;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    /// <summary>osu!'s pp and ranks, from the server; a click opens its tab.</summary>
    private Border PpTile(ServerUser u)
    {
        string ranks = u.Rank > 0 ? string.Create(Inv, $"#{u.Rank:#,0}") + (u.CountryRank > 0 ? string.Create(Inv, $", {u.Country.ToLowerInvariant()} #{u.CountryRank:#,0}") : "") : "no rank yet";
        var t = Tile("osu! pp", string.Create(Inv, $"{u.Pp:#,0}pp"), ranks,
                     string.Create(Inv, $"from the osu! server, {u.Fetched.ToLocalTime():dd.MM HH:mm}. click: the osu! api tab."), width: 172);
        t.Cursor = HandCursor;
        t.PointerPressed += (_, _) => ShowTab(ApiTabIndex);
        return t;
    }

    /// <summary>A number on its own: a label, the value big, a line under it.</summary>
    private static Border Tile(string label, string value, string sub, string? tip, IBrush? subBrush = null, double width = 148)
    {
        var l = Ui.T(label, "dim");
        l.FontSize = 12;
        var s = Ui.T(sub, null);
        s.FontSize = 12;
        s.Foreground = subBrush ?? Ui.Dim;
        s.TextTrimming = TextTrimming.CharacterEllipsis;
        var col = Ui.Col(l, Value(value, 20, null), s);
        col.Spacing = 2;
        var b = new Border { Background = Ui.Bg1, Padding = new Thickness(12, 8), Child = col };
        if (double.IsFinite(width)) b.Width = width;
        if (tip is { Length: > 0 }) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>A small tile inside a panel.</summary>
    private static Border Small(string label, string value, string? sub, string? tip, IBrush? valueBrush = null)
    {
        var l = Ui.T(label, "dim");
        l.FontSize = 11;
        var col = Ui.Col(l, Value(value, 16, valueBrush));
        col.Spacing = 1;
        if (sub != null)
        {
            var s = Ui.T(sub, "dim");
            s.FontSize = 11;
            col.Children.Add(s);
        }
        var b = new Border { Background = Ui.Bg2, Padding = new Thickness(10, 6), Width = 86, Child = col };
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    private static Border GradesTile(IReadOnlyList<PlayRow> rows, int fails)
    {
        var l = Ui.T("grades", "dim");
        l.FontSize = 12;
        var row = Ui.Row();
        row.Spacing = 12;
        foreach (var g in new[] { "SS", "S", "A", "B", "C", "D" })
        {
            var letter = Value(g, 16, GradeBrush(g, false));
            var n = Ui.T(rows.Count(x => x.Grade == g).ToString(Inv), "dim");
            n.FontSize = 12;
            var c = Ui.Col(letter, n);
            c.Spacing = 2;
            row.Children.Add(c);
        }
        void Extra(string name, IBrush brush, int count)
        {
            var c = Ui.Col(Value(name, 16, brush), Ui.T(count.ToString(Inv), "dim"));
            c.Spacing = 2;
            ((TextBlock)c.Children[1]).FontSize = 12;
            c.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(c);
        }
        Extra("fc", Ui.Strong, rows.Count(x => x.P.Perfect));
        if (fails > 0) Extra("F", Ui.Err, fails);
        var col = Ui.Col(l, row);
        col.Spacing = 4;
        var b = new Border { Background = Ui.Bg1, Padding = new Thickness(12, 8), Child = col };
        ToolTip.SetTip(b, "osu!'s grades of your passes. SS: every hit a 300. S: over 90 % 300s, under 1 % 50s, no miss. A: over 80 % " +
                          "300s and no miss, or over 90 %. B: over 70 % and no miss, or over 80 %. C: over 60 %. hd / fl make SS and S silver. " +
                          "fc: no miss and no slider break." + (fails > 0 ? " F: fails the osu! server saw." : ""));
        return b;
    }

    private static IBrush GradeBrush(string g, bool silver) => g switch
    {
        "SS" => silver ? Ui.Strong : Light,
        "S" => silver ? SilverBrush : Ui.Warn,
        "A" => Ui.Acc,
        "B" => Ui.Blue,
        "C" => Purple,
        _ => Ui.Err,
    };

    /// <summary>Cells in the columns of a grid ("50,30,*,..."), one per column.</summary>
    private static Grid Cols(string columns, params Control[] cells)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        for (int i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }

    /// <summary>A number, right-aligned in its column.</summary>
    private static TextBlock Num(string text, string? cls)
    {
        var t = Ui.T(text, cls);
        t.TextAlignment = TextAlignment.Right;
        t.Margin = new Thickness(0, 0, 10, 0);
        return t;
    }

    private static StackPanel Line(params (string Text, double Width, string? Cls)[] cells)
    {
        var row = Ui.Row();
        foreach (var (text, width, cls) in cells) row.Children.Add(Cell(text, width, cls));
        return row;
    }

    private static TextBlock Cell(string text, double width, string? cls)
    {
        var t = Ui.T(text, cls);
        t.Width = width;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    private static TextBlock Note(string text, IBrush brush)
    {
        var t = Ui.T(text, null);
        t.Foreground = brush;
        t.FontWeight = FontWeight.Bold;
        t.Margin = new Thickness(8, 0, 0, 0);
        return t;
    }

    /// <summary>osu!'s mods as short lowercase names: nc stands for dt, pf for sd.</summary>
    internal static string ModText(int mods)
    {
        var parts = new List<string>();
        void M(int flag, string name)
        {
            if ((mods & flag) != 0) parts.Add(name);
        }
        M(1, "nf");
        M(Osu.ModEasy, "ez");
        M(4, "td");
        M(4096, "so");
        M(Osu.ModHidden, "hd");
        M(Osu.ModHardRock, "hr");
        if ((mods & Osu.ModNightcore) != 0) parts.Add("nc");
        else M(Osu.ModDoubleTime, "dt");
        M(Osu.ModHalfTime, "ht");
        M(Osu.ModFlashlight, "fl");
        if ((mods & 16384) != 0) parts.Add("pf");
        else M(32, "sd");
        return string.Join(" ", parts);
    }

    private static string DayName(DateTime d) => d.ToString("ddd dd.MM", Inv).ToLowerInvariant();
    private static string Count(int n, string what, string? many = null) => $"{n} {(n == 1 ? what : many ?? what + "s")}";
    private static string Stars1(double v) => double.IsFinite(v) ? string.Create(Inv, $"{v:0.0}*") : "-";
    private static string Stars2(double v) => double.IsFinite(v) ? string.Create(Inv, $"{v:0.00}*") : "-";
    private static string Acc(double v) => double.IsFinite(v) ? string.Create(Inv, $"{v * 100:0.00}%") : "-";
    private static string Pct(double v) => double.IsFinite(v) ? string.Create(Inv, $"{v * 100:+0.0;-0.0;0.0}%") : "";
    private static string UrNum(double v) => double.IsFinite(v) ? v.ToString("0", Inv) : "-";
    private static string AimPct(double v) => double.IsFinite(v) ? string.Create(Inv, $"{v * 100:0}%") : "-";

    /// <summary>A difference of minutes, short: "+12 min", "-1:14" (hours).</summary>
    private static string TimeDiff(double minutes)
    {
        int m = (int)Math.Round(Math.Abs(minutes));
        string sign = minutes < 0 ? "-" : "+";
        return m < 60 ? string.Create(Inv, $"{sign}{m} min") : string.Create(Inv, $"{sign}{m / 60}:{m % 60:00}");
    }

    /// <summary>Minutes as "18 min", "1:19 h", "123 h".</summary>
    private static string Dur(double minutes)
    {
        if (!double.IsFinite(minutes) || minutes < 0.5) return "0 min";
        if (minutes < 59.5) return string.Create(Inv, $"{minutes:0} min");
        int m = (int)Math.Round(minutes);
        return m >= 6000 ? string.Create(Inv, $"{m / 60} h") : string.Create(Inv, $"{m / 60}:{m % 60:00} h");
    }

    /// <summary>" ±0.02"; one more digit when the error would round to zero (thousands of jumps: ±0.004, not ±0.00).</summary>
    private static string Se(double v, string format) =>
        !double.IsFinite(v) || v <= 0 ? "" : " ±" + v.ToString(v.ToString(format, Inv).Trim('0', '.').Length == 0 ? format + "0" : format, Inv);
}

/// <summary>Form as a thick bar from the middle: right and green above your norm, left and amber below. Full width = 5 %.</summary>
public sealed class FormBar : Control
{
    private const double Full = 0.05;
    private readonly double value;
    private readonly bool has;

    public FormBar(double value, bool has, double width = 120)
    {
        this.value = value;
        this.has = has && double.IsFinite(value);
        if (double.IsFinite(width)) Width = width;  // NaN: as wide as its column
        Height = 12;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public override void Render(DrawingContext ctx)
    {
        double mid = Bounds.Width / 2;
        ctx.FillRectangle(Ui.Bg2, new Rect(0, 0, Bounds.Width, Bounds.Height));
        if (has)
        {
            double len = Math.Min(1, Math.Abs(value) / Full) * mid;
            var rect = value >= 0 ? new Rect(mid, 0, len, Bounds.Height) : new Rect(mid - len, 0, len, Bounds.Height);
            ctx.FillRectangle(value >= 0 ? Ui.Acc : Ui.Warn, rect);
        }
        ctx.FillRectangle(Ui.Line, new Rect(mid - 1, 0, 2, Bounds.Height));
    }
}

/// <summary>
/// Reads the replays and works out the numbers off the ui thread, at below-normal priority (osu! may be running).
/// One run at a time; the page asks again when it is opened, at most once a minute.
/// </summary>
public static class StatsService
{
    public static StatsReport? Report { get; private set; }
    internal static void UseOfflineReport(StatsReport sample)
    {
        if (!Program.SelfTest || Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") != "1") return;
        Report = sample;
        lastRun = DateTime.UtcNow;
    }
    public static string Status { get; private set; } = "";
    public static bool Running => task is { IsCompleted: false };
    public static event Action? Changed;
    public static event Action<string>? Progress;

    private static Task? task;
    private static DateTime lastRun;

    public static void DropCache() { if (!Running) Report = null; }

    public static void RefreshIfStale()
    {
        if (Running || (Report != null && DateTime.UtcNow - lastRun < TimeSpan.FromMinutes(1))) return;
        _ = Refresh();
    }

    public static Task Refresh()
    {
        if (task is { IsCompleted: false }) return task;
        lastRun = DateTime.UtcNow;
        // what the core drives the pen with now, and the screen: read on the ui thread
        var c = Core.I;
        var screen = (c.Screen.W, c.Screen.H);
        var profileNow = c.Connected && c.Tablet != null ? c.Profile?.Clone() : null;
        var done = new TaskCompletionSource();
        task = done.Task;
        Status = "reading replays...";
        var th = new Thread(() =>
        {
            StatsReport? rep = null;
            string status = "";
            try
            {
                var plays = PlayIndex.Update(s => Dispatcher.UIThread.Post(() =>
                {
                    Status = s;
                    Progress?.Invoke(s);
                }));
                var names = new SetupNames(screen.W, screen.H);
                var current = profileNow != null ? names.Of(profileNow) : null;
                var server = ServerData.Load();
                MapReview.EstimateTimes(server);
                rep = StatsMath.Build(plays, ProfileJournal.Snapshot(), names.OfHash, current, DateTime.UtcNow, server);
            }
            catch (Exception e)
            {
                SupportReport.Error("stats", e);
                status = "the stats could not be read or kept: " + e.Message;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (rep != null) Report = rep;
                Status = status;
                Changed?.Invoke();
                done.TrySetResult();
            });
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "nib stats" };
        th.Start();
        return task;
    }

    /// <summary>What the self test writes next to its screenshots (stats-result.txt).</summary>
    public static IEnumerable<string> Summary(long ms)
    {
        var r = Report;
        if (r == null)
        {
            yield return $"stats: no report ({Status})";
            yield break;
        }
        var inv = CultureInfo.InvariantCulture;
        yield return string.Create(inv, $"stats: {r.Plays} plays, {r.Maps} maps, {r.First:dd.MM.yyyy HH:mm} - {r.Last:dd.MM.yyyy HH:mm}, {ms} ms; left out: ") +
                     string.Join(", ", r.Skipped.Select(kv => $"{kv.Key} {kv.Value}"));
        foreach (var d in r.Days.Take(14))
            yield return string.Create(inv, $"day {d.Day:ddd dd.MM}: {d.Plays} plays, {d.Minutes:0} min, {d.Stars:0.00}*, form {d.Form * 100:+0.00;-0.00} ({d.FormN}), " +
                                            $"ur {d.Ur:0}, aim {d.Aim * 100:0}%, gain {d.Hand?.Gain:0.000}{(d.Best ? " best" : "")}{(d.Worst ? " worst" : "")}") +
                         (d.Unusual != null ? " unusual: " + d.Unusual : "");
        foreach (var w in r.Weeks)
            yield return string.Create(inv, $"{w.Name}: {w.Plays} plays, hand {w.Hand?.Jumps} jumps gain {w.Hand?.Gain:0.000} ±{w.Hand?.GainSe:0.000} " +
                                            $"x {w.Hand?.GainX:0.000} y {w.Hand?.GainY:0.000} rot {w.Hand?.RotDeg:0.00} ±{w.Hand?.RotSe:0.00}");
        foreach (var g in r.Fatigue)
            yield return string.Create(inv, $"session {g.Name}: {g.Plays} plays, form {g.Form * 100:+0.00;-0.00} ±{g.FormSe * 100:0.00} ({g.FormN}), ur {g.Ur:0}, gain {g.Hand?.Gain:0.000}");
        foreach (var g in r.Setups)
            yield return string.Create(inv, $"setup {(g.Current ? "(now) " : "")}{g.Name}: {g.Plays} plays, {g.Days} days, form {g.Form * 100:+0.00;-0.00}, gain {g.Hand?.Gain:0.000}");
    }
}

/// <summary>Setup names for the journal's profile hashes: area and filters, the screen part when not the whole desktop, a matching preset.</summary>
internal sealed class SetupNames(int screenW, int screenH)
{
    private readonly Dictionary<string, string?> byHash = [];
    private Dictionary<string, string>? presets;

    public string? OfHash(string hash)
    {
        if (!byHash.TryGetValue(hash, out var name))
        {
            name = ProfileJournal.ProfileText(hash) is { } text ? Of(Profile.Parse(text), text) : null;
            byHash[hash] = name;
        }
        return name;
    }

    public string Of(Profile p, string? text = null)
    {
        var name = ProfileJournal.Label(p);
        if (Math.Abs(p.Display.W - screenW) > 0.5 || Math.Abs(p.Display.H - screenH) > 0.5) name += ", " + ProfileJournal.ScreenLabel(p);
        if (Preset(ProfileJournal.AimText(text ?? p.ToText(""))) is { } preset) name += $" ({preset})";
        return name;
    }

    private string? Preset(string aimText)
    {
        if (presets == null)
        {
            presets = [];
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "presets");
            try
            {
                if (Directory.Exists(dir))
                    foreach (var f in Directory.EnumerateFiles(dir, "*.conf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        presets.TryAdd(ProfileJournal.AimText(File.ReadAllText(f)), Path.GetFileNameWithoutExtension(f));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return presets.GetValueOrDefault(aimText);
    }
}
