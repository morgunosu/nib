using System.IO.Compression;
using System.Text;
using Nib;

internal static class ReportTests
{
    public static void Run(Action<string, bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("nib-report-");
        try
        {
            void Put(string name, string data) => File.WriteAllText(Path.Combine(dir.FullName, name), data);
            Put("core.log.1", "inf hid   connected\n");
            Put("core.log", "inf conf  saved C:\\Users\\PRIVATE\\nib.conf\nerr hid   open failed (5): PRIVATE\nwrn conf  bad binding 'PRIVATE'\n");
            Put("events.log", "pipe write IOException\n");
            Put("ui-crash.log", "System.IO.IOException: PRIVATE\n   at Nib.Core.ReadLoop() in C:\\PRIVATE\n");
            Put("osu-api.conf", "PRIVATE");
            var summary = new StringBuilder();
            ReportArchive.ProfileSummary(summary, new Profile { Tip = "PRIVATE", QuietOn = true });
            using var stream = new MemoryStream();
            ReportArchive.Write(stream, dir.FullName, summary.ToString());
            stream.Position = 0;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            string all = string.Join("\n", zip.Entries.Select(entry =>
            {
                using var r = new StreamReader(entry.Open());
                return r.ReadToEnd();
            }));
            check("diagnostic privacy", !all.Contains("PRIVATE") && !all.Contains("bind.") && zip.Entries.Count == 5, "unexpected file or private field");
            check("diagnostic history", new[] { "connected", "open failed (5)", "pipe write", "Nib.Core.ReadLoop", "filter.quiet" }.All(all.Contains), "missing diagnostic event");
            Console.WriteLine("report    local zip, rotation history, redacted paths, crash frames and binding exclusion");
        }
        finally { dir.Delete(true); }
    }
}
