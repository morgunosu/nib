using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Nib;

/// <summary>
/// nib is one exe: the window, the tray icon and (unpacked from inside it) the core. Closing the window keeps nib in
/// the tray and the core driving the pen; the tray icon opens the window again, closes nib, or stops the core.
/// </summary>
public partial class App : Application
{
    public static App Me => (App)Current!;

    private IClassicDesktopStyleApplicationLifetime? desktop;
    private MainWindow? main;
    private Tray? tray;
    private TrayPopup? popup;
    private DateTime popupClosedAt;
    private bool quitting;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Palette.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            desktop = d;
            d.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!Program.SelfTest)
            {
                CoreHost.RefreshAutostart();
                StartTray();
                ServerService.Start();  // the osu! api, when the player set it up
            }
#if NIB_LINUX
            if (!Program.SelfTest) LinuxDesktop.Start(this);
#endif
            ListenForShowRequests();
            _ = Core.I.Run();  // connects to (and if needed starts) the core, window or not
            if (!Program.StartInTray
#if NIB_LINUX
                || !LinuxDesktop.HasTray
#endif
            ) ShowMain();
            else if (!Program.SelfTest) DispatcherTimer.RunOnce(TrimIfHidden, TimeSpan.FromSeconds(20));  // autostart: start-up's memory back
        }
        base.OnFrameworkInitializationCompleted();
    }

    // ------------------------------------------------------------------------------------------ window

    public void ShowMain()
    {
        if (quitting) return;
        popup?.Close();
        if (main == null)
        {
            main = new MainWindow();
            main.Closed += (_, _) =>
            {
                main = null;
                if (quitting) return;
#if NIB_LINUX
                if (!LinuxDesktop.HasTray) { Quit(true); return; }
#endif
                HintTrayOnce();
                // pages, bitmaps, fonts: hand them back, nib idles in the tray
                DispatcherTimer.RunOnce(TrimIfHidden, TimeSpan.FromSeconds(2));
            };
            main.Show();
        }
        else
        {
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            main.Show();
        }
        main.Activate();
    }

    /// <summary>
    /// nib is only in the tray: hand back what start-up or a background job (osu! api sync, stats) left in memory, as
    /// after closing the window. Nothing while the window is open: it would only fault the pages back in.
    /// </summary>
    public static void TrimIfHidden()
    {
        if (Current is App { main: null, quitting: false })
        {
            Pages.StatsService.DropCache();
            CoreHost.TrimSelf();
        }
    }

    /// <summary>Closes nib (window + tray). The core keeps running unless <paramref name="stopCore"/>.</summary>
    public async void Quit(bool stopCore)
    {
        if (quitting) return;
        quitting = true;
        SupportReport.Event($"quit stopCore={stopCore}");
        ProfileJournal.Pause(DateTime.UtcNow);  // from here on the stats cannot know the profile
        popup?.Close();
        main?.Close();
        if (stopCore)
        {
            try { await Core.I.StopCore(); } catch (Exception) { }
        }
        tray?.Dispose();
        tray = null;
#if NIB_LINUX
        LinuxDesktop.Dispose();
#endif
        desktop?.Shutdown(Program.SelfTest ? Environment.ExitCode : 0);
    }

    private void ListenForShowRequests()
    {
        if (Program.ShowRequest is not { } ev) return;
        var t = new Thread(() =>
        {
            while (ev.WaitOne()) Dispatcher.UIThread.Post(ShowMain);
        })
        { IsBackground = true, Name = "nib show requests" };
        t.Start();
    }

    // ------------------------------------------------------------------------------------------ tray

    private void StartTray()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            tray = new Tray(IconFile(), TrayTip());
        }
        catch (Exception e)
        {
            Core.I.Say($"no tray icon: {e.Message}", Level.Warning);
            return;
        }
        tray.Clicked += at =>
        {
            if (popup != null)
            {
                popup.Close();  // second click on the icon closes it
                return;
            }
            if ((DateTime.UtcNow - popupClosedAt).TotalMilliseconds < 250) return;  // this very click closed it
            popup = new TrayPopup(at);
            popup.Closed += (_, _) =>
            {
                popup = null;
                popupClosedAt = DateTime.UtcNow;
            };
            popup.Show();
        };
        Core.I.ConnectionChanged += () => tray?.SetTip(TrayTip());
        Core.I.TabletChanged += () => tray?.SetTip(TrayTip());
    }

    private static string TrayTip()
    {
        var c = Core.I;
        var state = c.Connected ? c.Tablet?.Name ?? "no tablet" : c.UserStopped ? "core stopped" : "core starting";
        return $"nib {Version.Number} {Version.Codename}\n{state}";
    }

    /// <summary>The tray needs the icon as a file; it is unpacked next to the core.</summary>
    private static string IconFile()
    {
        var path = Path.Combine(CoreHost.StateDir, "nib.ico");
        using var s = AssetLoader.Open(new Uri("avares://nib/Assets/nib.ico"));
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var bytes = ms.ToArray();
        try
        {
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                Directory.CreateDirectory(CoreHost.StateDir);
                File.WriteAllBytes(path, bytes);
            }
        }
        catch (IOException) { }
        return path;
    }

    /// <summary>The first time the window is closed, say where nib went.</summary>
    private void HintTrayOnce()
    {
        var marker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "tray-hint-shown");
        if (File.Exists(marker) || tray == null) return;
        tray.Notify("nib is in the tray", "the core keeps the pen working. click the nib icon to open nib, close it or stop the core.");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, DateTime.Now.ToString("s"));
        }
        catch (IOException) { }
    }
}
