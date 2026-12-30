using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Nib;

internal static class ReportArchive
{
    internal static void ProfileSummary(StringBuilder b, Profile p)
    {
        foreach (var line in p.ToText("").Split('\n'))
            if (line.StartsWith("filter.") || line.StartsWith("area.") || line.StartsWith("tablet.area ") ||
                line.StartsWith("display.area ") || line.StartsWith("tip.threshold ")) b.AppendLine(line);
    }

    // Crash messages can contain paths, remote responses and personal data.
    // Keep timestamps, exception types and method names only.
    private static string? Clean(string name, string line)
    {
        if (name == "ui-crash.log")
        {
            var m = Regex.Match(line, @"^(?:\d{4}-\d\d-\d\d \d\d:\d\d:\d\d nib [\d.]+|\s*at [\w.<>+`]+|[\w.]+Exception\b)");
            return m.Success ? m.Value : null;
        }
        if (name.StartsWith("core."))
        {
            int conf = line.IndexOf(" conf ", StringComparison.Ordinal);
            if (conf >= 0 && !Regex.IsMatch(line[conf..], @"^ conf +(?:loaded|default) profile for "))
            {
                var action = Regex.Match(line[conf..], @"^ conf +(?:saved|cannot write|cannot replace)");
                return line[..conf] + (action.Success ? action.Value : " conf warning") + " [details omitted]";
            }
            int hid = line.IndexOf("open failed (", StringComparison.Ordinal);
            if (hid >= 0) return line[..hid] + Regex.Match(line[hid..], @"^open failed \(\d+\)").Value;
            if (line.Contains(" heat ")) return line;
        }
        int path = line.IndexOfAny(['\\', '/']);
        return path < 0 ? line : line[..path] + "[path omitted]";
    }

    internal static void Write(Stream destination, string dir, string summary)
    {
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var name in new[] { "core.log.1", "core.log", "events.log.1", "events.log", "ui-crash.log" })
        {
            try
            {
                using var file = new FileStream(Path.Combine(dir, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long size = file.Length;
                file.Position = Math.Max(0, size - 1024 * 1024);
                bool partial = file.Position > 0;
                var data = new byte[(int)(size - file.Position)];
                int count = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
                using var lines = new StringReader(Encoding.UTF8.GetString(data, 0, count));
                if (partial) lines.ReadLine();
                using var log = new StreamWriter(zip.CreateEntry(name).Open());
                while (lines.ReadLine() is { } line)
                    if (Clean(name, line) is { } safe) log.WriteLine(safe);
            }
            catch (FileNotFoundException) { summary += $"{name} absent\n"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { summary += $"{name} unavailable: {e.GetType().Name}\n"; }
        }
        using var report = new StreamWriter(zip.CreateEntry("summary.txt").Open());
        report.Write(summary);
    }
}
