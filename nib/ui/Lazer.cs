using Realms;

namespace Nib;

// Only materialised values leave the Realm thread. The files store is content-addressed.
internal sealed class Lazer
{
    internal static string Root = Path.Combine(Environment.GetFolderPath(OperatingSystem.IsLinux() ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.ApplicationData), "osu");
    static string Database => Path.Combine(Root, "client.realm");
    internal static bool Installed => File.Exists(Database);
    internal static string? FilePath(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigit)
        ? Path.Combine(Root, "files", hash[..1], hash[..2], hash) : null;

    internal record Entry(FileInfo File, DateTime Time, double Accuracy, bool Legacy, bool Pass);
    internal readonly Dictionary<string, MapInfo> Maps = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, Entry> Scores = new(StringComparer.OrdinalIgnoreCase);
    internal string Player = "";
    internal string? Error;
    internal static Lazer Read()
    {
        var result = new Lazer();
        if (!Installed) return result;
        try
        {
            foreach (string line in File.ReadLines(Path.Combine(Root, "game.ini")))
            {
                var pair = line.Split('=', 2);
                if (pair.Length == 2 && pair[0].Trim() == "Username") { result.Player = pair[1].Trim(); break; }
            }
            if (result.Player.Length == 0) { result.Error = "sign in to lazer and save username"; return result; }
            using var db = Realm.GetInstance(new RealmConfiguration(Database) { IsDynamic = true, IsReadOnly = true });
            foreach (dynamic score in db.DynamicApi.All("Score"))
            {
                try
                {
                    if (score.DeletePending || score.Ruleset.ShortName != "osu" || score.User == null ||
                        !result.Player.Equals((string)score.User.Username, StringComparison.OrdinalIgnoreCase)) continue;
                    dynamic map = score.BeatmapInfo;
                    if (map is null) continue;
                    if (map.Hash != score.BeatmapHash) continue;
                    string md5 = map.MD5Hash;
                    if (FilePath((string)map.Hash) is not string path || !File.Exists(path)) continue;
                    if (!result.Maps.ContainsKey(md5))
                    {
                        dynamic meta = map.Metadata;
                        result.Maps[md5] = MapInfo.PathOnly(path) with {
                            Artist = meta.Artist, Title = meta.Title, Version = map.DifficultyName,
                            BeatmapId = (int)map.OnlineID, SetId = (int)map.BeatmapSet.OnlineID,
                            Bpm = (double)map.BPM, TotalMs = (double)map.Length,
                            Stars = new Dictionary<int,double> { [0] = (double)map.StarRating }
                        };
                    }
                    foreach (dynamic usage in score.Files)
                    {
                        if (!((string)usage.Filename).EndsWith(".osr", StringComparison.OrdinalIgnoreCase) || FilePath((string)usage.File.Hash) is not string replay || !File.Exists(replay)) continue;
                        var file = new FileInfo(replay);
                        result.Scores[file.Name] = new Entry(file, ((DateTimeOffset)score.Date).UtcDateTime,
                            (double)score.Accuracy, (bool)score.IsLegacyScore, (long)score.Rank >= 0);
                    }
                }
                catch (Exception) { result.Error = "some lazer scores could not be read"; }
            }
        }
        catch (Exception) { result.Error = "lazer database unavailable · retry after closing lazer"; }
        return result;
    }
}
