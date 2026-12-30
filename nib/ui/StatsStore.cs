using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nib;

/// <summary>
/// Where the stats live: %APPDATA%\nib\stats (NIB_STATS_DIR moves it, for tests), outside nib's own folder, so a new
/// nib.exe or a rebuilt project never touches them. plays.tsv: one line per analysed replay, kept after osu! deletes
/// the replay; journal.txt + profiles\: which nib profile drove the pen when; the osu! server's files (OsuApi.cs).
/// History files only grow: their columns are only ever added at the end, a line nib cannot read is written back as
/// it is, a write with fewer lines than the file is refused, and backup\ keeps the last 14 days' copies.
/// </summary>
public static class StatsStore
{
    /// <summary>The self test on the player's own store: it reads, it never writes.</summary>
    public static bool ReadOnly;
    public const int BackupDays = 14;
    public static string BackupDir => Path.Combine(Dir, "backup");

    private static string? dir;

    public static string Dir
    {
        get => dir ??= Environment.GetEnvironmentVariable("NIB_STATS_DIR") is { Length: > 0 } d
            ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "stats");
        set => dir = value;
    }

    public static string PlaysFile => Path.Combine(Dir, "plays.tsv");
    public static string JournalFile => Path.Combine(Dir, "journal.txt");
    public static string ProfilesDir => Path.Combine(Dir, "profiles");

    /// <summary>
    /// A file's lines, or null when it is not there (the first run). Any other failure throws: a file that could not
    /// be read must never pass for an empty one and be written over.
    /// </summary>
    public static string[]? ReadLines(string path)
    {
        try { return File.ReadAllLines(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    /// <summary>Lines that hold data (not empty, not a # comment).</summary>
    public static int DataLines(IEnumerable<string> lines) => lines.Count(l => l.TrimEnd('\r').Length > 0 && !l.StartsWith('#'));

    /// <summary>
    /// A history file (plays, the server's scores, rank by day, the journal) through <see cref="WriteAtomic"/>: the
    /// day's first write keeps a copy of the old file in backup\yyyy-MM-dd (14 days kept), and a text with fewer data
    /// lines than the file holds is refused with an IOException: history only grows, so fewer lines can only be a bug.
    /// </summary>
    public static void WriteHistory(string path, string text)
    {
        if (ReadOnly) return;
        if (ReadLines(path) is { } old)
        {
            int before = DataLines(old), after = DataLines(text.Split('\n'));
            if (after < before)
                throw new IOException($"{Path.GetFileName(path)}: nib would write {after} lines over {before} and kept the file as it was");
            Backup(path);
        }
        WriteAtomic(path, text);
    }

    /// <summary>One more line at the end of a log (the header first when the file is new); a cut last line is closed first.</summary>
    public static void AppendLine(string path, string header, string line)
    {
        if (ReadOnly) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var sb = new StringBuilder();
        if (!File.Exists(path)) sb.Append(header);
        else
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length > 0)
            {
                fs.Seek(-1, SeekOrigin.End);
                if (fs.ReadByte() != '\n') sb.Append('\n');
            }
        }
        sb.Append(line).Append('\n');
        File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void Backup(string path)
    {
        try
        {
            var day = Path.Combine(BackupDir, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var copy = Path.Combine(day, Path.GetFileName(path));
            if (File.Exists(copy)) return;  // the day's first copy is the one to keep
            Directory.CreateDirectory(day);
            File.Copy(path, copy);
            foreach (var d in Directory.EnumerateDirectories(BackupDir))
                if (DateTime.TryParseExact(Path.GetFileName(d), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) &&
                    t < DateTime.Now.Date.AddDays(-BackupDays))
                    Directory.Delete(d, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a missing copy is no reason to lose the write */ }
    }

    /// <summary>The whole file through a temporary one: a crash leaves the old file, never half of the new one.</summary>
    public static void WriteAtomic(string path, string text)
    {
        if (ReadOnly) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
