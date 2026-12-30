using Avalonia;
using Avalonia.Controls;

namespace Nib;

internal static class Program
{
    private const string InstanceName = @"Local\nib-ui";
    private const string ShowName = @"Local\nib-ui-show";

    /// <summary>--tray: start with only the tray icon (autostart). The core comes up either way.</summary>
    public static bool StartInTray { get; private set; }

    /// <summary>Set by a second nib.exe start: the running one shows its window.</summary>
    public static EventWaitHandle? ShowRequest { get; private set; }

    /// <summary>
    /// The self test (NIB_SNAP): it runs beside an installed nib under its own instance name, without a tray icon,
    /// leaves the autostart entry alone and writes no profile journal.
    /// </summary>
    public static bool SelfTest { get; } = Environment.GetEnvironmentVariable("NIB_SNAP") is { Length: > 0 };

    /// <summary>Where an exception that ends nib is written down (next to core.log), so a vanished window leaves a trace.</summary>
    public static string CrashLog => Path.Combine(CoreHost.StateDir, "ui-crash.log");

    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => NoteCrash(e.ExceptionObject);
        var suffix = SelfTest ? "-snap" : "";
        // one nib per user session: starting it again (desktop icon, autostart) brings up the running one
        using var single = new Mutex(true, (OperatingSystem.IsWindows() ? InstanceName : "nib-"+Environment.UserName) + suffix, out bool first);
        if (!first)
        {
            if (!args.Contains("--tray") && OperatingSystem.IsWindows() && EventWaitHandle.TryOpenExisting(ShowName + suffix, out var show))
            {
                show.Set();
                show.Dispose();
            }
#if NIB_LINUX
            if (!args.Contains("--tray")) LinuxDesktop.ShowExisting();
#endif
            return 0;
        }
#if NIB_LINUX
        ProfileJournal.ReadOnly = SelfTest;
        StatsStore.ReadOnly = SelfTest && Environment.GetEnvironmentVariable("NIB_STATS_DIR") is not { Length: > 0 };
        StartInTray = args.Contains("--tray");
        return AppBuilder.Configure<App>().UseX11().UseSkia().UseHarfBuzz()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
#else
        ShowRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName + suffix);
        ProfileJournal.ReadOnly = SelfTest;
        StatsStore.ReadOnly = SelfTest && Environment.GetEnvironmentVariable("NIB_STATS_DIR") is not { Length: > 0 };  // a test store of its own may be written
        StartInTray = args.Contains("--tray");
        // software rendering: the window is text and flat blocks. the gpu path (angle / d3d11) keeps ~75 MB more
        // in the process, also while nib only sits in the tray. NIB_RENDER=gpu switches it back for comparison.
        var gpu = Environment.GetEnvironmentVariable("NIB_RENDER") == "gpu";
        SupportReport.Event($"start nib {Version.Number} tray={StartInTray} gpu={gpu}");
        TaskScheduler.UnobservedTaskException += (_, e) => SupportReport.Error("unobserved task", e.Exception.GetBaseException());
        return AppBuilder.Configure<App>()
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
            .With(new Win32PlatformOptions { RenderingMode = [gpu ? Win32RenderingMode.AngleEgl : Win32RenderingMode.Software] })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
#endif
    }

    private static void NoteCrash(object error)
    {
        try
        {
            var path = CrashLog;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);  // the latest crashes are what count
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} nib {Version.Number} {Version.Codename}{(SelfTest ? " (self test)" : "")}\n{error}\n\n");
        }
        catch (Exception) { /* nothing left to tell it to */ }
    }
}
