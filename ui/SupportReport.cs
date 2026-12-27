using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Nib;

// Only driver events belong here. Never pass raw IPC, API responses or bindings.
internal static class SupportReport
{
    private static readonly object Gate = new();
    private static string? failure;
    private static string? lastStats;
    private static long lastAt;

    public static void Event(string message)
    {
        if (Program.SelfTest) return;
        lock (Gate)
        {
            try
            {
                var dir = CoreHost.StateDir;
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "events.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                    File.Move(path, path + ".1", true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message.ReplaceLineEndings(" ")}\n");
            }
            catch (Exception e) { failure = e.GetType().Name; }
        }
    }

    public static void Error(string area, Exception e) =>
        Event($"{area} {e.GetType().Name} 0x{e.HResult:X8} {e.TargetSite?.Name}");

    public static void Observe(StatsInfo s)
    {
        if (s.AvgMs <= 0 || (lastStats != null && Environment.TickCount64 - lastAt < 10000)) return;
        lastAt = Environment.TickCount64;
        lastStats = FormattableString.Invariant($"{DateTime.Now:s} input {s.Hz:F1} Hz jitter {s.JitterMs:F3} ms p99 {s.P99Ms:F3} ms moves {s.MoveHz:F1}/s ticks {s.OutHz:F1}/s send p99 {s.Send99:F1} us sent {s.Sent}/{s.Measured}");
    }

    private static string Summary()
    {
        var c = Core.I;
        var b = new StringBuilder();
        b.AppendLine($"nib {Version.Number} {Version.Codename}  {DateTimeOffset.Now:O}");
        b.AppendLine($"{Environment.OSVersion}  {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}  .NET {Environment.Version}");
        b.AppendLine($"core {c.CoreVersion} connected={c.Connected} stopped={c.UserStopped} unsaved={c.Dirty}");
        b.AppendLine(c.Tablet is { } t ? $"tablet {t.Name} {t.Vid}:{t.Pid} verified={t.Verified}" : "no tablet");
        b.AppendLine($"desktop {c.Screen.W}x{c.Screen.H} monitors={c.Screen.Monitors.Count} conflicts={string.Join(", ", c.Conflicts)}");
        b.AppendLine(lastStats ?? "no live rate measurement");
        b.AppendLine(c.HeatStatus ?? "no live heatmap status");
        if (failure != null) b.AppendLine("event log write failed: " + failure);
        if (c.Profile is { } p)
            ReportArchive.ProfileSummary(b, p);
        return b.ToString();
    }

    public static Button ExportButton(Action<string> notify)
    {
        var button = new Button { Content = "save diagnostics" };
        ToolTip.SetTip(button, "choose a folder for a local zip · driver logs, errors, tablet, area and filters · nothing is sent");
        button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(button) is not { } owner) return;
            button.IsEnabled = false;
            try
            {
                var pick = await owner.StorageProvider.OpenFolderPickerAsync(new() { Title = "save nib diagnostics zip · driver logs, tablet and settings", AllowMultiple = false });
                if (pick.Count == 0 || pick[0].TryGetLocalPath() is not { } folder) return;
                var name = $"nib-report-{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip";
                var summary = Summary();
                await Task.Run(() =>
                {
                    using var buffer = new MemoryStream();
                    ReportArchive.Write(buffer, CoreHost.StateDir, summary);
                    using var output = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
                    buffer.WriteTo(output);
                });
                notify("saved " + name + " · review before sending");
            }
            catch (Exception e) { Error("export", e); notify("could not save report · " + e.GetType().Name); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
}
