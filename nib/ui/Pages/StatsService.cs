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

    private static bool refreshQueued, sourceQueued;
    public static Task Refresh(bool sourceChanged = false)
    {
        if (task is { IsCompleted: false })
        {
            refreshQueued = true;
            sourceQueued |= sourceChanged;
            return task;
        }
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
                long nextProgress = 0;
                var plays = PlayIndex.Update(s =>
                {
                    long now = Environment.TickCount64;
                    if (now < nextProgress) return;
                    nextProgress = now + 125;
                    Dispatcher.UIThread.Post(() => { Status = s; Progress?.Invoke(s); });
                }, sourceChanged: sourceChanged);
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
                if (refreshQueued)
                {
                    bool changed = sourceQueued;
                    refreshQueued = sourceQueued = false;
                    task = null;
                    _ = Refresh(changed).ContinueWith(_ => done.TrySetResult(), TaskScheduler.Default);
                    return;
                }
                if (rep != null) Report = rep;
                Status = status;
                try { Changed?.Invoke(); }
                finally { done.TrySetResult(); }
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
