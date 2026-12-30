using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Nib;

/// <summary>
/// 16. the osu! api: scores and profiles in the api's two json formats, the files nib keeps, the client against a
/// made-up osu! server (token, headers, pages, a revoked token, refusals), a whole sync, the server's scores in the
/// stats (pp for replays, passes from elsewhere, fails), and the secret in windows' credential manager.
/// </summary>
static class ApiTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string Md5 = "abcdef0123456789abcdef0123456789";

    public static void Run(Action<string, bool, string> check)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"nib-api-test-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        var oldDir = StatsStore.Dir;
        StatsStore.Dir = temp;
        try
        {
            Json(check);
            Files(check);
            Client(check).GetAwaiter().GetResult();
            Sync(check).GetAwaiter().GetResult();
            Kept(check);
            Merge(check);
            Secret(check);
        }
        finally
        {
            StatsStore.Dir = oldDir;
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------------------------------------------ json

    /// <summary>A score in the current format (x-api-version 20220705), as the api documents it.</summary>
    private static string NewScore(long id, string ended, bool passed, string md5, int beatmap, string mods, int great, int ok, int meh, int miss,
                                   string pp = "312.5", int objects = 700) => $$"""
        {"accuracy":0.9641,"beatmap_id":{{beatmap}},"best_id":null,"build_id":null,"classic_total_score":0,"ended_at":"{{ended}}",
         "has_replay":true,"id":{{id}},"is_perfect_combo":false,"legacy_perfect":false,"legacy_score_id":{{id + 1000}},"legacy_total_score":1234567,
         "max_combo":612,"maximum_statistics":{"great":{{objects}} },"mods":{{mods}},"passed":{{(passed ? "true" : "false")}},"pp":{{pp}},
         "preserve":true,"processed":true,"rank":"{{(passed ? "A" : "F")}}","ranked":true,"replay":true,"ruleset_id":0,"started_at":null,
         "statistics":{"great":{{great}},"ok":{{ok}},"meh":{{meh}},"miss":{{miss}} },"total_score":800000,"type":"solo_score","user_id":42,
         "beatmap":{"beatmapset_id":77,"difficulty_rating":5.5,"id":{{beatmap}},"mode":"osu","status":"ranked","total_length":200,"user_id":1,
                    "version":"Insane","accuracy":8,"ar":9,"bpm":180,"convert":false,"count_circles":{{objects - 300}},"count_sliders":290,
                    "count_spinners":10,"cs":4,"drain":5,"hit_length":180,"mode_int":0,"ranked":1,"checksum":"{{md5}}"},
         "beatmapset":{"artist":"Artist","title":"Song","creator":"mapper","id":77} }
        """;

    private const string OldScore = """
        {"accuracy":0.95,"best_id":1,"created_at":"2026-12-07T15:10:00+00:00","id":4002,"max_combo":300,"mode":"osu","mode_int":0,
         "mods":["HR","NC"],"passed":false,"perfect":false,"pp":null,"rank":"F","replay":false,"score":100000,
         "statistics":{"count_100":10,"count_300":200,"count_50":1,"count_geki":0,"count_katu":0,"count_miss":5},"type":"score_osu","user_id":42,
         "beatmap":{"difficulty_rating":4.2,"id":9,"mode":"osu","version":"Hard","checksum":"0123","count_circles":300,"count_sliders":100,"count_spinners":2,
                    "hit_length":120,"bpm":150,"cs":4,"ar":8,"accuracy":7},
         "beatmapset":{"artist":"A","title":"T"}}
        """;

    private const string UserJson = """
        {"id":42,"username":"morgun","country_code":"RU",
         "statistics":{"pp":4512.34,"global_rank":45123,"country_rank":1234,"accuracy":0.9734,"hit_accuracy":97.34,"play_count":12345,
                       "play_time":345678,"ranked_score":123456789,"total_hits":1234567,"maximum_combo":1810,"level":{"current":98,"progress":45},
                       "grade_counts":{"ss":1,"ssh":2,"s":30,"sh":4,"a":500}},
         "rank_history":{"mode":"osu","data":[50000,49000,0,48000]},
         "rank_highest":{"rank":40000,"updated_at":"2026-11-01T00:00:00Z"},
         "monthly_playcounts":[{"start_date":"2026-11-01","count":300},{"start_date":"2026-10-01","count":100}]}
        """;

    private static void Json(Action<string, bool, string> check)
    {
        using var a = JsonDocument.Parse(NewScore(5001, "2026-12-07T15:00:00Z", true, Md5.ToUpperInvariant(), 123, """[{"acronym":"HD"},{"acronym":"DT"},{"acronym":"CL"}]""", 650, 40, 2, 8));
        var s = ServerScore.FromJson(a.RootElement);
        check("api score, current format", s is { Id: 5001, Passed: true, N300: 650, N100: 40, N50: 2, NMiss: 8, Combo: 612, Score: 1234567, Rank: "A", BeatmapId: 123, Objects: 700 } &&
                                           s.Ended == new DateTime(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc) && s.Ended.Kind == DateTimeKind.Utc &&
                                           s.Mods == (Osu.ModHidden | Osu.ModDoubleTime) && s.Md5 == Md5 && s.Pp == 312.5 && s.Title == "Artist - Song [Insane]",
              s == null ? "not read" : $"{s.ToLine()}");
        using var b = JsonDocument.Parse(OldScore);
        var o = ServerScore.FromJson(b.RootElement);
        check("api score, old format", o is { Id: 4002, Passed: false, N300: 200, N100: 10, N50: 1, NMiss: 5, Combo: 300, Score: 100000, Rank: "F", Objects: 402 } &&
                                       o.Mods == (Osu.ModHardRock | Osu.ModNightcore | Osu.ModDoubleTime) && double.IsNaN(o.Pp) &&
                                       o.Ended == new DateTime(2026, 12, 7, 15, 10, 0, DateTimeKind.Utc) && Math.Abs(o.Done - 216.0 / 402) < 1e-9,
              o == null ? "not read" : o.ToLine());
        using var c = JsonDocument.Parse("""{"id":7,"ruleset_id":3,"ended_at":"2026-12-07T15:00:00Z"}""");
        using var d = JsonDocument.Parse("""{"ruleset_id":0}""");
        check("api score, not osu!standard or broken", ServerScore.FromJson(c.RootElement) == null && ServerScore.FromJson(d.RootElement) == null, "read anyway");

        using var u = JsonDocument.Parse(UserJson);
        var user = ServerUser.FromJson(u.RootElement, new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc));
        check("api user", user is { Id: 42, Name: "morgun", Country: "RU", Rank: 45123, CountryRank: 1234, PlayCount: 12345, PlayTime: 345678, Level: 98, PeakRank: 40000, SS: 1, A: 500 } &&
                          user.Pp == 4512.34 && Math.Abs(user.Accuracy - 0.9734) < 1e-9 && user.RankHistory.SequenceEqual([50000, 49000, 0, 48000]) &&
                          user.Monthly.Count == 2 && user.Monthly[0].Month == new DateTime(2026, 10, 1) && user.Monthly[1].Count == 300,
              user == null ? "not read" : user.ToText().Replace('\n', '|'));
    }

    // ------------------------------------------------------------------------------------------ files

    private static void Files(Action<string, bool, string> check)
    {
        var s = new ServerScore
        {
            Id = 77, Ended = new DateTime(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc), Passed = false, Recent = true, Md5 = Md5, BeatmapId = 5, Mods = 72,
            N300 = 1, N100 = 2, N50 = 3, NMiss = 4, Combo = 5, Objects = 99, Score = 3_000_000_000, Title = "A - T [V]\tx", Stars = 6.5, Length = 120,
        };
        var back = ServerScore.Parse(s.ToLine());
        check("server.tsv round trip", back != null && back.ToLine() == s.ToLine() && back.Ended.Kind == DateTimeKind.Utc && double.IsNaN(back.Pp) &&
                                       back.Title == "A - T [V] x" && back.Score == 3_000_000_000, back?.ToLine() ?? "not read back");
        check("server.tsv junk", ServerScore.Parse("x") == null && ServerScore.Parse(ServerScore.Header) == null, "junk read");

        using var doc = JsonDocument.Parse(UserJson);
        var u = ServerUser.FromJson(doc.RootElement, new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc))!;
        u.BestFetched = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);
        var again = ServerUser.Parse(u.ToText());
        check("user.txt round trip", again != null && again.ToText() == u.ToText(), again?.ToText() ?? "not read back");

        var settingsFile = Path.Combine(StatsStore.Dir, "osu-api.conf");
        new ApiSettings { ClientId = " 123 ", User = "morgun", Sync = false }.Save(settingsFile);
        var st = ApiSettings.Load(settingsFile);
        check("osu-api.conf", st is { ClientId: "123", User: "morgun", Sync: false } && !File.ReadLines(settingsFile).Any(l => l.StartsWith("client_secret", StringComparison.Ordinal) || l.StartsWith("secret", StringComparison.Ordinal)) &&
                              ApiSettings.Load(Path.Combine(StatsStore.Dir, "none.conf")) is { ClientId: "", Sync: true },
              File.ReadAllText(settingsFile).Replace('\n', '|'));
    }

    // ------------------------------------------------------------------------------------------ the client

    /// <summary>A made-up osu! server: answers by path, logs every request.</summary>
    private sealed class FakeOsu : HttpMessageHandler
    {
        public readonly List<(string Method, string Path, string Query, string? Auth, string? Version, string Body)> Log = [];
        public Func<string, string, string, (HttpStatusCode, string)> Answer = (_, _, _) => (HttpStatusCode.NotFound, "{}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string body = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : "";
            string path = req.RequestUri!.AbsolutePath, query = req.RequestUri.Query;
            Log.Add((req.Method.Method, path, query, req.Headers.Authorization?.ToString(),
                     req.Headers.TryGetValues("x-api-version", out var v) ? v.First() : null, body));
            var (code, json) = Answer(req.Method.Method, path, query);
            return new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static string Query(string query, string key) =>
        query.TrimStart('?').Split('&').Select(p => p.Split('=')).FirstOrDefault(p => p[0] == key) is { Length: 2 } kv ? Uri.UnescapeDataString(kv[1]) : "";

    /// <summary>120 recent scores of 3 maps (the first one on this pc), every 10th a fail, and 2 top plays.</summary>
    private static (HttpStatusCode, string) Server(string method, string path, string query, ref int tokens)
    {
        if (method == "POST" && path == "/oauth/token")
        {
            tokens++;
            return (HttpStatusCode.OK, $$"""{"token_type":"Bearer","expires_in":86400,"access_token":"T{{tokens}}"}""");
        }
        if (path == "/api/v2/users/@morgun/osu" || path == "/api/v2/users/42/osu") return (HttpStatusCode.OK, UserJson);
        if (path.StartsWith("/api/v2/users/", StringComparison.Ordinal) && path.EndsWith("/osu", StringComparison.Ordinal))
            return (HttpStatusCode.NotFound, """{"error":null}""");
        if (path == "/api/v2/users/42/scores/recent")
        {
            int offset = int.Parse(Query(query, "offset"), Inv), limit = int.Parse(Query(query, "limit"), Inv);
            var scores = Enumerable.Range(1, 120).Skip(offset).Take(limit).Select(i =>
            {
                string md5 = i % 3 == 0 ? Md5 : $"{i % 3:x32}";
                string mods = i % 3 == 1 ? """[{"acronym":"DT"}]""" : i % 3 == 0 ? """[{"acronym":"HD"},{"acronym":"DT"}]""" : "[]";
                return NewScore(i, new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc).AddMinutes(4 * i).ToString("yyyy-MM-ddTHH:mm:ssZ", Inv),
                                i % 10 != 0, md5, 100 + i % 3, mods, 650, 40, 2, 8, i % 10 != 0 ? "100" : "null");
            });
            return (HttpStatusCode.OK, "[" + string.Join(",", scores) + "]");
        }
        if (path == "/api/v2/users/42/scores/best")
            return (HttpStatusCode.OK, "[" + NewScore(1, "2026-12-07T12:04:00Z", true, "00000000000000000000000000000001", 101, """[{"acronym":"DT"}]""", 650, 40, 2, 8, "500") + "," +
                                       NewScore(999, "2024-05-01T10:00:00Z", true, "ffff", 7, "[]", 690, 10, 0, 0, "450") + "," +
                                       NewScore(998, "2024-04-01T10:00:00Z", true, "", 100, "[]", 690, 10, 0, 0, "440") + "]");
        if (method == "POST" && path.EndsWith("/attributes", StringComparison.Ordinal))
            return (HttpStatusCode.OK, """{"attributes":{"star_rating":7.77,"max_combo":900}}""");
        return (HttpStatusCode.NotFound, "{}");
    }

    private static async Task Client(Action<string, bool, string> check)
    {
        var fake = new FakeOsu();
        int tokens = 0;
        bool revoked = false;
        fake.Answer = (m, p, q) =>
        {
            // the first scores request finds the token revoked: nib gets a new one, once
            if (p.EndsWith("/scores/recent", StringComparison.Ordinal) && !revoked)
            {
                revoked = true;
                return (HttpStatusCode.Unauthorized, """{"authentication":"basic"}""");
            }
            return Server(m, p, q, ref tokens);
        };
        using var api = new OsuApi("123", "secret", fake, new Uri("https://osu.test/")) { Spacing = TimeSpan.Zero };
        var user = await api.User("morgun", DateTime.UtcNow, CancellationToken.None);
        var recent = await api.Scores(user.Id, "recent", fails: true, max: 500, CancellationToken.None);
        var tokenCall = fake.Log.First(x => x.Path == "/oauth/token");
        var userCall = fake.Log.First(x => x.Path.Contains("/users/@", StringComparison.Ordinal));
        var pages = fake.Log.Where(x => x.Path.EndsWith("/scores/recent", StringComparison.Ordinal)).ToList();
        check("api token", tokenCall.Method == "POST" && tokenCall.Body.Contains("grant_type=client_credentials", StringComparison.Ordinal) &&
                           tokenCall.Body.Contains("scope=public", StringComparison.Ordinal) && tokenCall.Body.Contains("client_id=123", StringComparison.Ordinal) &&
                           tokenCall.Auth == null,
              tokenCall.Body);
        check("api headers", userCall.Auth == "Bearer T1" && userCall.Version == OsuApi.ApiVersion && user.Name == "morgun",
              $"{userCall.Auth} / {userCall.Version}");
        check("api revoked token", tokens == 2 && pages.Count == 3 && pages[0].Auth == "Bearer T1" && pages[1].Auth == "Bearer T2",
              $"{tokens} tokens, {pages.Count} requests: {string.Join(" ", pages.Select(x => x.Auth))}");
        check("api pages", recent.Count == 120 && Query(pages[1].Query, "offset") == "0" && Query(pages[2].Query, "offset") == "100" &&
                           Query(pages[1].Query, "include_fails") == "1" && Query(pages[1].Query, "legacy_only") == "1" && Query(pages[1].Query, "mode") == "osu" &&
                           recent.Count(s => !s.Passed) == 12,
              $"{recent.Count} scores, queries {string.Join(" ", pages.Select(x => x.Query))}");

        // refusals said for the player
        string Refusal(Func<Task> act)
        {
            try
            {
                act().GetAwaiter().GetResult();
                return "";
            }
            catch (ApiException e)
            {
                return e.Message;
            }
        }
        var wrong = new FakeOsu { Answer = (_, p, _) => p == "/oauth/token" ? (HttpStatusCode.Unauthorized, """{"error":"invalid_client","message":"Client authentication failed"}""") : (HttpStatusCode.OK, "{}") };
        using var bad = new OsuApi("123", "wrong", wrong, new Uri("https://osu.test/")) { Spacing = TimeSpan.Zero };
        string badSecret = Refusal(() => bad.User("morgun", DateTime.UtcNow, CancellationToken.None));
        string noUser = Refusal(() => api.User("nobody here", DateTime.UtcNow, CancellationToken.None));
        var down = new FakeOsu { Answer = (_, p, _) => p == "/oauth/token" ? (HttpStatusCode.OK, """{"access_token":"X","expires_in":86400}""") : (HttpStatusCode.BadGateway, "<html>") };
        using var broken = new OsuApi("1", "2", down, new Uri("https://osu.test/")) { Spacing = TimeSpan.Zero };
        string serverDown = Refusal(() => broken.User("morgun", DateTime.UtcNow, CancellationToken.None));
        check("api refusals", badSecret.Contains("did not take", StringComparison.Ordinal) && noUser.Contains("knows no player", StringComparison.Ordinal) &&
                              serverDown.Contains("problem", StringComparison.Ordinal),
              $"{badSecret} | {noUser} | {serverDown}");

        // the spacing: a second request waits
        var slow = new FakeOsu();
        int t2 = 0;
        slow.Answer = (m, p, q) => Server(m, p, q, ref t2);
        using var spaced = new OsuApi("1", "2", slow, new Uri("https://osu.test/")) { Spacing = TimeSpan.FromMilliseconds(300) };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await spaced.User("42", DateTime.UtcNow, CancellationToken.None);  // a token and the user: 2 requests
        await spaced.User("42", DateTime.UtcNow, CancellationToken.None);
        check("api spacing", sw.ElapsedMilliseconds >= 550 && spaced.Requests == 3 && slow.Log.Count(x => x.Path == "/oauth/token") == 1,
              $"{sw.ElapsedMilliseconds} ms for {spaced.Requests} requests");
    }

    // ------------------------------------------------------------------------------------------ a whole sync

    private static async Task Sync(Action<string, bool, string> check)
    {
        foreach (var f in new[] { ServerStore.ScoresFile, ServerStore.UserFile, ServerStore.ProfileFile })
            if (File.Exists(f)) File.Delete(f);
        // the first map is on this pc: osu!.db's stars for hd dt
        var info = new MapInfo("x.osu", "Artist", "Song", "Insane", "mapper", 100, 77, 4, 400, 290, 10, 9, 4, 5, 8, 170, 200000, 175,
                               new Dictionary<int, double> { [0] = 5.5, [Osu.ModHidden | Osu.ModDoubleTime] = 7.1 });
        var maps = new Dictionary<string, MapInfo>(StringComparer.OrdinalIgnoreCase) { [Md5] = info };
        int dbReads = 0;
        var fake = new FakeOsu();
        int tokens = 0;
        fake.Answer = (m, p, q) => Server(m, p, q, ref tokens);
        var now = new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc);
        using (var api = new OsuApi("123", "secret", fake, new Uri("https://osu.test/")) { Spacing = TimeSpan.Zero })
        {
            var r = await ServerSync.Run(api, "morgun", () => { dbReads++; return maps; }, now, null, CancellationToken.None);
            var kept = ServerStore.LoadScores().ToDictionary(s => s.Id);
            var onPc = kept[3];       // map 3 % 3 == 0: on this pc, hd dt
            var asked = kept[1];      // not on this pc, dt: the server's stars with dt
            var plain = kept[2];      // not on this pc, no mods: the server's own stars
            check("sync scores", r is { Recent: 120, New: 122, Best: true } && kept.Count == 122 && kept[1].Recent && kept[1].Best && kept[999] is { Best: true, Recent: false } &&
                                 kept[998].Md5 == Md5 && Math.Abs(kept[998].Stars - 5.5) < 1e-9 && dbReads == 1,
                  $"recent {r.Recent}, new {r.New}, best {r.Best}, kept {kept.Count}, osu!.db read {dbReads}x");
            check("sync maps", Math.Abs(onPc.Stars - 7.1) < 1e-9 && Math.Abs(onPc.Length - 170 / 1.5) < 1e-6 && Math.Abs(onPc.Bpm - 175 * 1.5) < 1e-6 &&
                               Math.Abs(asked.Stars - 7.77) < 1e-9 && Math.Abs(plain.Stars - 5.5) < 1e-9 && Math.Abs(plain.Length - 180) < 1e-9 &&
                               fake.Log.Count(x => x.Path.EndsWith("/attributes", StringComparison.Ordinal)) == 1,  // one map with dt, asked once
                  $"on pc {onPc.Stars} {onPc.Length:0.0} s, asked {asked.Stars}, plain {plain.Stars}, {fake.Log.Count(x => x.Path.EndsWith("/attributes", StringComparison.Ordinal))} questions");
            check("sync profile", ServerStore.LoadUser() is { Name: "morgun", Rank: 45123 } u && u.BestFetched == now && ServerStore.LoadProfile().Count == 1,
                  File.Exists(ServerStore.UserFile) ? File.ReadAllText(ServerStore.UserFile).Replace('\n', '|') : "no user.txt");
        }
        fake.Log.Clear();
        using (var api = new OsuApi("123", "secret", fake, new Uri("https://osu.test/")) { Spacing = TimeSpan.Zero })
        {
            var r = await ServerSync.Run(api, "morgun", () => { dbReads++; return maps; }, now.AddMinutes(10), null, CancellationToken.None);
            check("sync again", r is { New: 0, Best: false } && ServerStore.LoadScores().Count == 122 && dbReads == 1 && ServerStore.LoadProfile().Count == 1 &&
                                !fake.Log.Any(x => x.Path.EndsWith("/scores/best", StringComparison.Ordinal)),
                  $"new {r.New}, best {r.Best}, {ServerStore.LoadScores().Count} kept, {fake.Log.Count} requests");
        }
    }

    // ------------------------------------------------------------------------------------------ the server's scores in the stats

    private static void Merge(Action<string, bool, string> check)
    {
        var t0 = new DateTime(2026, 11, 10, 18, 0, 0, DateTimeKind.Local).ToUniversalTime();
        Play Local(string md5, DateTime end) => new()
        {
            Status = "ok", File = md5 + ".osr", Md5 = md5, Player = "morgun", Played = end, Length = 60, Stars = 5, Bpm = 180, N300 = 580, N100 = 20, Combo = 700,
        };
        ServerScore Score(long id, string md5, DateTime end, bool passed, bool recent, bool best, double pp) => new()
        {
            Id = id, Md5 = md5, Ended = end, Passed = passed, Recent = recent, Best = best, Pp = pp, N300 = passed ? 580 : 45, N100 = passed ? 20 : 5,
            Combo = 700, Objects = 100, Stars = 5.2, Length = 120, Title = "S - " + md5,
        };
        var zones = StatsMath.Sections(100, [1, 2, 50, 50, 0, 101], 1);
        check("conditional stops", zones[0] == (1, 2, 5, 2) && zones[24] == (49, 50, 3, 2) &&
            zones[^1].Reached == 1, "only count attempts reaching a section");
        var first = Score(10, "same", t0, true, true, false, 60);
        first.Combo = 224;
        var later = Score(11, "same", t0.AddSeconds(149), true, true, false, 80);
        var pair = StatsMath.Build([Local("same", later.Ended)], [], _ => null, null, later.Ended, new ServerData([first, later], null, []));
        check("close retries", pair.Rows.Count == 2 && pair.Rows[0].FromServer && pair.Rows[0].P.Combo == 224 &&
            !pair.Rows[1].FromServer && pair.Rows[1].ScoreId == 11, "a previous pass must not steal a later replay");
        var plays = new List<Play> { Local("aaa", t0), Local("bbb", t0.AddMinutes(10)) };
        var scores = new List<ServerScore>
        {
            Score(1, "aaa", t0.AddSeconds(20), true, true, false, 200),                 // the replay "aaa": its pp
            Score(2, "ccc", t0.AddMinutes(15), true, true, false, 150),                 // a pass with no replay here
            Score(3, "ddd", t0.AddMinutes(20), false, true, false, double.NaN),         // a fail, half the map: a minute
            Score(4, "eee", t0.AddDays(2), false, true, false, double.NaN),             // a day of only a fail
            Score(5, "bbb", t0.AddMinutes(10).AddSeconds(30), true, false, true, 400),  // a top play that is a replay here
            Score(6, "fff", t0.AddDays(-300), true, false, true, 500),                  // an old top play: no day of its own
            Score(7, "", t0.AddMinutes(25), true, true, false, 90),                     // a pass whose map the server did not name by md5
        };
        var r = StatsMath.Build(plays, [], _ => null, null, t0.AddDays(2).AddHours(1), new ServerData(scores, null, []));
        var day = r.Days.Single(d => d.Day == StatsMath.GameDay(t0));
        var only = r.Days.SingleOrDefault(d => d.Day == StatsMath.GameDay(t0.AddDays(2)));
        var a = r.Rows.Single(x => x.P.Md5 == "aaa");
        var b = r.Rows.Single(x => x.P.Md5 == "bbb");
        var c = r.Rows.SingleOrDefault(x => x.P.Md5 == "ccc");
        check("merge rows", r.Rows.Count == 4 && a is { Pp: 200, ScoreId: 1, FromServer: false } && b.Pp == 400 && c is { FromServer: true, Pp: 150 } &&
                            r.Rows.All(x => x.P.Md5 != "fff") && r.Rows.Any(x => x is { FromServer: true, Pp: 90 }),
              string.Join(" | ", r.Rows.Select(x => $"{x.P.Md5} pp {x.Pp} server {x.FromServer}")));
        check("merge days", r.Days.Count == 2 && day is { Plays: 4, Fails: 1, Sessions: 1, TopPp: 400 } && Math.Abs(day.FailMinutes - 1) < 1e-9 &&
                            only is { Plays: 0, Fails: 1 } && double.IsNaN(only.Acc) && r.Fails.Count == 2,
              string.Join(" | ", r.Days.Select(d => $"{d.Day:dd.MM}: {d.Plays} passes, {d.Fails} fails ({d.FailMinutes:0.00} min), {d.Sessions} sessions, top {d.TopPp}")));
        check("merge top pp", r.Tops.Count > 0 && r.Tops[0] is { Name: "top pp", Value: "500pp" } && r.Tops[0].Row.FromServer && r.Player == "morgun",
              string.Join(" | ", r.Tops.Select(t => $"{t.Name} {t.Value}")));
        check("merge streak", (r.Streak, r.BestStreak) == (1, 1) && r.Last7.Fails == 2, $"streak {r.Streak}, record {r.BestStreak}, fails in 7 days {r.Last7.Fails}");
        var week = r.Activity.Single();
        check("week includes fails", week is { Passes: 4, Fails: 2, Attempts: 6, Sessions: 2, TotalMinutes: 8, FailMinutes: 2 }
            && r.Last7 is { Days: 2, TotalMinutes: 8 } && week.Monday.DayOfWeek == DayOfWeek.Monday, week.ToString());
        var times = StatsMath.Series(r.Rows, Metric.Time, week.Monday, week.Monday.AddDays(6), activity: r.Days);
        var attempts = StatsMath.Series(r.Rows, Metric.Plays, week.Monday, week.Monday.AddDays(6), activity: r.Days);
        check("week and charts agree", times.Sum(p => p.Value) == week.TotalMinutes && attempts.Sum(p => p.Value) == 6 &&
            Math.Abs(times[^1].Rolling - 8.0 / 7) < 1e-8 && times[3].Plays == 1, "missing fail-only day");
        var boundary = new DateTime(2026, 11, 16, 5, 0, 0, DateTimeKind.Local).ToUniversalTime();
        var late = Score(8, "late", boundary, false, true, false, double.NaN);
        late.N300 = 85;
        var unknown = Score(9, "no length", boundary.AddMinutes(1), false, true, false, double.NaN);
        unknown.Length = double.NaN;
        var owner = new ServerUser { Id = 42, PlayTime = 600, Fetched = boundary };
        var point = owner.Point;
        var fails = StatsMath.Build([], [], _ => null, null, boundary.AddDays(1), new ServerData(
            [Score(10, "sun", boundary.AddSeconds(-1), false, true, false, double.NaN), late, unknown], owner,
            [point, point with { Time = boundary.AddHours(1), PlayTime = 900 }, point with { Time = boundary.AddHours(2), User = 43, PlayTime = 15000 }]));
        check("fail-only weeks and 05:00", fails.Plays == 0 && fails.Days.Count == 2 && fails.Activity.Count == 2 &&
            fails.Activity[0] is { Passes: 0, Fails: 2, LateFails: 1, MissingTime: 1, ProfileMinutes: 5 } &&
            Math.Abs(fails.Activity[0].TotalMinutes - 1.8) < 1e-8 && fails.Activity[1].Fails == 1, "boundary, missing time or account mixing");
        var split = StatsMath.Build([Local("a", t0.AddHours(10.99)), Local("b", t0.AddHours(11.01))], [], _ => null, null, t0.AddDays(1));
        check("midnight session", split.Activity.Single() is { Days.Count: 2, Sessions: 1 }, "session duplicated at 05:00");
        var none = StatsMath.Build(plays, [], _ => null, null, t0.AddDays(2));
        check("merge without the server", none.Rows.Count == 2 && none.Fails.Count == 0 && none.Rows.All(x => double.IsNaN(x.Pp)) && !none.Server.Any,
              $"{none.Rows.Count} rows, {none.Fails.Count} fails");
    }

    // ------------------------------------------------------------------------------------------ what nib keeps

    private static void Kept(Action<string, bool, string> check)
    {
        foreach (var f in new[] { ServerStore.ScoresFile, ServerStore.RankFile, ServerStore.ProfileFile, ServerStore.UserFile })
            if (File.Exists(f)) File.Delete(f);
        var t = new DateTime(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);
        var a = new ServerScore { Id = 1, UserId = 42, Ended = t, Md5 = "m", Title = "a" };
        string newer = a.ToLine() + "\tlater";
        File.WriteAllText(ServerStore.ScoresFile, ServerScore.Header + "\n" + newer + "\nbroken line\n");
        ServerStore.Merge([new ServerScore { Id = 2, UserId = 42, Ended = t.AddMinutes(5), Md5 = "n", Title = "b" }]);
        var lines = File.ReadAllLines(ServerStore.ScoresFile).Where(l => !l.StartsWith('#')).ToList();
        check("server.tsv keeps what it cannot read", lines.Count == 3 && lines.Contains(newer) && lines.Contains("broken line") && ServerStore.LoadScores().Count == 2,
              string.Join(" | ", lines));

        ServerStore.Merge([new ServerScore { Id=1, Stars=5.5, Bpm=200, Objects=100 }]);
        var enriched=ServerStore.LoadScores().Single(x=>x.Id==1);
        check("fill missing score fields", enriched.Stars==5.5 && enriched.Bpm==200 && enriched.Objects==100 &&
            enriched.Md5=="m" && enriched.Extra=="later","missing data or lost future fields");

        // the server shows 90 days of rank: two syncs 100 days apart keep 180
        int[] Days(int from) => Enumerable.Range(0, 90).Select(i => from - i).ToArray();
        var u1 = new ServerUser { Id = 42, Name = "a", Fetched = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc), Rank = 30000, RankHistory = Days(31000) };
        var u2 = new ServerUser { Id = 42, Name = "a", Fetched = u1.Fetched.AddDays(100), Rank = 20000, RankHistory = Days(21000) };
        ServerStore.Save(u1);
        ServerStore.Save(u2);
        var ranks = ServerStore.LoadRank();
        check("rank kept past 90 days", ranks.Count == 180 && ranks[0].Day == u1.Fetched.Date.AddDays(-89) && ranks[^1] is { Rank: 20000 } &&
                                        ranks.Single(r => r.Day == u1.Fetched.Date).Rank == 30000 && ServerStore.LoadProfile().Count == 2 &&
                                        ServerData.Load() is { Ranks.Count: 180, Profile.Count: 2, Scores.Count: 2 },
              $"{ranks.Count} days, {ranks[0].Day:dd.MM.yyyy} - {ranks[^1].Day:dd.MM.yyyy}, {ServerStore.LoadProfile().Count} profile points");
        // another account on this pc does not mix in
        var u3 = new ServerUser { Id = 7, Name = "b", Fetched = u2.Fetched, Rank = 500, RankHistory = Days(600) };
        ServerStore.Save(u3);
        var mine = ServerData.Load();
        check("server data of one account", mine is { User.Id: 7, Ranks.Count: 90, Profile.Count: 1, Scores.Count: 0 } && ServerStore.LoadRank().Count == 270,
              $"user {mine.User?.Id}, {mine.Ranks.Count} days, {mine.Profile.Count} points, {mine.Scores.Count} scores");
        foreach (var f in new[] { ServerStore.ScoresFile, ServerStore.RankFile, ServerStore.ProfileFile, ServerStore.UserFile })
            File.Delete(f);
    }

    // ------------------------------------------------------------------------------------------ the secret

    private static void Secret(Action<string, bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        string target = $"nib test {Environment.ProcessId}";
        try
        {
            SecretStore.Save("123", "s3cr3t-ÿ", target);
            var back = SecretStore.Load(target);
            bool deleted = SecretStore.Delete(target);
            SecretStore.DeleteChecked(target);
            check("secret in the credential manager", back is ("123", "s3cr3t-ÿ") && deleted && SecretStore.Load(target) == null,
                  back == null ? "not read back" : $"user {back.Value.User}, {back.Value.Secret.Length} chars, deleted {deleted}");
        }
        finally
        {
            SecretStore.Delete(target);
        }
    }
}
