using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using Nib.Pages;

namespace Nib;

/// <summary>
/// The osu! server in the background while nib runs (window or tray), when the player turned it on: half a minute
/// after nib starts, every 10 minutes while osu! runs (and half an hour after), every 3 hours otherwise (plays on
/// other pcs), and when they ask. The server lists recent plays (fails too) for 24 hours only, so nib keeps each one
/// as it comes (<see cref="ServerStore"/>). One sync at a time, on a below-normal thread.
/// </summary>
public static class ServerService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10), Idle = TimeSpan.FromHours(3);

    public static string Status { get; private set; } = "";
    public static bool Failed { get; private set; }
    public static bool Running => task is { IsCompleted: false };
    public static event Action? Changed;

    private static DispatcherTimer? timer;
    private static Task? task;
    private static DateTime lastTry, lastOsu;

    /// <summary>nib started (not the self test, which never talks to the server).</summary>
    public static void Start()
    {
        if (timer != null) return;
        lastTry = DateTime.UtcNow;
        DispatcherTimer.RunOnce(() => _ = Sync(asked: false), TimeSpan.FromSeconds(30));
        timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) =>
        {
            if (OsuRuns()) lastOsu = DateTime.UtcNow;
            var every = DateTime.UtcNow - lastOsu < TimeSpan.FromMinutes(30) ? Every : Idle;
            if (DateTime.UtcNow - lastTry >= every) _ = Sync(asked: false);
        };
        timer.Start();
    }

    /// <summary>One sync now. <paramref name="asked"/>: the player pressed a button (runs even with syncing turned off).</summary>
    public static Task Sync(bool asked)
    {
        if (task is { IsCompleted: false }) return task;
        lastTry = DateTime.UtcNow;
        var settings = ApiSettings.Load();
        if (!asked && !settings.Sync) return Task.CompletedTask;
        string secret;
        try { secret = SecretStore.Load() is { } saved && saved.User == settings.ClientId ? saved.Secret : ""; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { secret = ""; }
        if (settings.ClientId.Length == 0 || secret.Length == 0 || settings.User.Length == 0)
        {
            if (asked) Set("fill in the client id, the client secret and your osu! name first.", true);
            return Task.CompletedTask;
        }
        Set("asking the osu! server...", false);
        var done = new TaskCompletionSource();
        task = done.Task;
        var th = new Thread(() =>
        {
            string status;
            bool failed = false, fresh = false;
            try
            {
                using var api = new OsuApi(settings.ClientId, secret);
                var r = ServerSync.Run(api, settings.User, () => OsuLocal.Maps().Maps, DateTime.UtcNow,
                    s => Dispatcher.UIThread.Post(() => Set("asking the osu! server: " + s, false)), CancellationToken.None).GetAwaiter().GetResult();
                status = string.Create(CultureInfo.InvariantCulture, $"synced {DateTime.Now:HH:mm}: {r.User.Name}, {r.Recent} plays in the last 24 h, {r.New} new") +
                         (r.Best ? ", top plays" : "") + $" ({r.Requests} requests)";
                fresh = true;
            }
            catch (ApiException e)
            {
                SupportReport.Event($"osu api failed {e.Status}");
                status = e.Message;
                failed = true;
            }
            catch (Exception e)
            {
                SupportReport.Error("osu sync", e);
                // anything else too (a broken osu!.db, a value the server never sent before): an exception left on
                // this thread would take the whole of nib down, window and tray, for a background sync
                status = "the sync failed: " + e.Message;
                failed = true;
            }
            Dispatcher.UIThread.Post(() =>
            {
                Set(status, failed);
                done.TrySetResult();
                // a sync in the tray (every 10 minutes while osu! runs) leaves its memory behind otherwise
                if (fresh && StatsService.Report != null) StatsService.Refresh().ContinueWith(_ => Dispatcher.UIThread.Post(App.TrimIfHidden), TaskScheduler.Default);
                else App.TrimIfHidden();
            });
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "nib osu! api" };
        th.Start();
        return task;
    }

    internal static bool OsuRuns()
    {
        var ps = Process.GetProcessesByName("osu!");
        foreach (var p in ps) p.Dispose();
        if (ps.Length > 0 || !OperatingSystem.IsLinux()) return ps.Length > 0;
        foreach(var name in new[]{"osu","osu!.exe","osu.Game.Desktop"}) {
            var candidates=Process.GetProcessesByName(name);
            foreach(var p in candidates)p.Dispose();
            if(candidates.Length>0)return true;
        }
        return false;
    }

    /// <summary>A message for the osu! api tab (a form the player has to fix, a secret forgotten).</summary>
    public static void Note(string message, bool failed)
    {
        if (task is { IsCompleted: false }) return;
        Set(message, failed);
    }

    private static void Set(string status, bool failed)
    {
        Status = status;
        Failed = failed;
        Changed?.Invoke();
    }
}
