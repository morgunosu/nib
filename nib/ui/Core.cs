using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Avalonia.Threading;

namespace Nib;

public enum Level { Info, Warning, Error }

/// <summary>
/// Client for nib core (\\.\pipe\nib-core). Lines are parsed on the reader thread; every event is raised on the UI thread.
/// Lives as long as nib does (window open or only the tray icon). The core is its own process: closing nib leaves
/// it running, so the pen keeps working while you play.
/// </summary>
public sealed partial class Core
{
    public static Core I { get; } = new();

#if !NIB_LINUX
    private NamedPipeClientStream? pipe;
#endif
    private StreamWriter? writer;
    private Profile? offlineOriginal;
    private long revision, previewId;
    private TaskCompletionSource<bool>? previewAck, saveAck;
    private long savingRevision = -1;
    private readonly List<string> traceParts = [];
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly DispatcherTimer sendTimer, journalTimer;
    private bool wantDebug, previewing;

    private Core()
    {
        sendTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        sendTimer.Tick += async (_, _) =>
        {
            sendTimer.Stop();
            await SendProfile();
        };
        journalTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        journalTimer.Tick += (_, _) => NoteProfile();
        journalTimer.Start();
    }

    /// <summary>
    /// Tells the profile journal which profile drives the pen now (the stats page: which setup each osu! play was made
    /// with). Every minute while connected and on every change; a lab preview or a lost core / tablet pauses it.
    /// </summary>
    private void NoteProfile()
    {
        try
        {
            if (Connected && Tablet != null && Profile != null && !previewing)
                ProfileJournal.Note(Profile.ToText(Tablet.Name), Tablet.Name, DateTime.UtcNow);
            else
                ProfileJournal.Pause(DateTime.UtcNow);
        }
        catch (Exception) { /* the journal never gets in the driver's way */ }
    }

    public bool Connected { get; private set; }
    /// <summary>The user stopped the core (tray / debug page): do not start it again until asked.</summary>
    public bool UserStopped { get; private set; }
    public IReadOnlyList<string> LogLines => logLines;
    private readonly List<string> logLines = [];
    public string CoreVersion { get; private set; } = "";
    public string? HeatStatus { get; private set; }
    public TabletInfo? Tablet { get; private set; }
    public ScreenInfo Screen { get; private set; } = new(0, 0, 1920, 1080, [new Monitor(0, 0, 1920, 1080, true)]);
    public Profile? Profile { get; private set; }
    public bool ProfileSaved { get; private set; }
    public IReadOnlyList<string> Conflicts { get; private set; } = [];
    public bool Dirty { get; private set; }
    /// <summary>Last measured interval between tablet reports (ms), for turning report counts into time.</summary>
    public double ReportMs { get; private set; } = 7.5;

    public event Action? ConnectionChanged;
    public event Action? TabletChanged;
    public event Action? ProfileReplaced;
    public event Action? ScreenChanged;
    public event Action? ConflictsChanged;
    public event Action? DirtyChanged;
    public event Action<StatsInfo>? Stats;
    public event Action<PenInfo>? Pen;
    public event Action<NoiseInfo>? Noise;
    public event Action<HeatInfo>? Heat;
    public event Action<string>? Log;
    public event Action<string, Level>? Status;

    public void Say(string text, Level level = Level.Info,
        [System.Runtime.CompilerServices.CallerMemberName] string source = "")
    {
        if (level != Level.Info)
            SupportReport.Event($"{level} {source} {text.Split(':', '\n', '\r', '\'')[0]}");
        Status?.Invoke(text, level);
    }

    private static void Ui(Action a) => Dispatcher.UIThread.Post(a);

    // ------------------------------------------------------------------------------------------ connection

    private bool running;
    private readonly SemaphoreSlim startRequest = new(0, 1);  // a stopped core waits here, no polling

    public async Task Run()
    {
        if (running) return;
        running = true;
        if (Program.SelfTest && Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1")
        {
            // No live pipe, profile, extraction or device. For UI and play-window tests only.
            CoreVersion = Version.Number + " " + Version.Codename;
            Connected = ProfileSaved = true;
            Tablet = new("056a", "037a", 152, 95, 15200, 9500, 2047, 2, 0, true, "Wacom CTL-472");
            Screen = new(0, 0, 2560, 1440, [new Monitor(0, 0, 2560, 1440, true)]);
            Profile = new Profile
            {
                Tablet = new Area { W = 152, H = 95, X = 76, Y = 47.5, Rot = 180 },
                Display = new Area { W = 2560, H = 1440, X = 1280, Y = 720 },
                QuietOn = true, QuietAuto = true, Lock = false
            };
            if (Environment.GetEnvironmentVariable("NIB_SNAP_AREA") == "1")
            {
                Screen = new(0, 0, 3640, 1920, [new Monitor(1080, 480, 2560, 1440, true), new Monitor(0, 0, 1080, 1920, false)]);
                Profile.Display = new Area { W = 2560, H = 1440, X = 2360, Y = 1200 };
                Profile.Tablet = new Area { W = 74, H = 41.625, X = 108.5, Y = 67.5, Rot = 180 };
                Profile.Lock = Profile.Limit = true;
            }
            ReportMs = 1.0;
            return;
        }
#if NIB_LINUX
        await RunLinux();
        return;
#else
        // older nib's core (nibd.exe) out of the way, this build's core unpacked: off the ui thread, it can take a second
        await Task.Run(() =>
        {
            try { CoreHost.RetireLegacy(); } catch (Exception) { }
            try { CoreHost.Prepare(); } catch (Exception e) { Ui(() => Say($"could not unpack the core: {e.Message}", Level.Error)); }
        });
        while (true)
        {
            if (!CoreHost.IsRunning)
            {
                if (UserStopped)
                {
                    await startRequest.WaitAsync();
                    continue;
                }
                bool started;
                try { started = await Task.Run(CoreHost.Start); }
                catch (Exception e) { Say($"could not start the core: {e.Message}", Level.Error); started = false; }
                if (!started)
                {
                    Say("this nib.exe carries no core (development build without core/build/nib-core.exe)", Level.Error);
                    await Task.Delay(3000);
                    continue;
                }
            }
            try
            {
                using var p = new NamedPipeClientStream(".", "nib-core", PipeDirection.InOut, PipeOptions.Asynchronous);
                await p.ConnectAsync(3000);
                if (!CoreHost.ServerMatches(p)) throw new IOException("unexpected core");
                pipe = p;
                writer = new StreamWriter(p, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                logLines.Clear();
                Connected = true;
                ConnectionChanged?.Invoke();
                // no "hello": the core pushes its whole state on connect by itself (asking again sent it twice)
                if (wantDebug) await Send("debug on");
                await ReadLoop(p);
            }
            catch (Exception e) when (e is IOException or TimeoutException or ObjectDisposedException)
            {
                SupportReport.Error("core connection", e);
            }
            previewAck?.TrySetResult(false);
            saveAck?.TrySetResult(false);
            traceResult?.TrySetException(new IOException("core disconnected"));
            Connected = false;
            HeatStatus = null;
            heatRequests.Cancel();
            previewing = false;
            pipe = null;
            revision++;
            writer = null;
            Tablet = null;
            ConnectionChanged?.Invoke();
            TabletChanged?.Invoke();
            NoteProfile();
            if (UserStopped) Say("core stopped: the pen is back to windows' own handling", Level.Warning);
            else Say("core disconnected, reconnecting", Level.Warning);
            await Task.Delay(UserStopped ? 200 : 800);
        }
#endif
    }

    /// <summary>Stops the core (it saves what it learned first) and keeps it stopped.</summary>
    public async Task StopCore()
    {
        UserStopped = true;
        ConnectionChanged?.Invoke();
        await Send("quit");
        if (OperatingSystem.IsWindows()) await Task.Run(() => CoreHost.Kill(TimeSpan.FromSeconds(3)));
    }

    public void StartCore()
    {
        UserStopped = false;
        ConnectionChanged?.Invoke();
        Say("starting the core");
        if (startRequest.CurrentCount == 0) startRequest.Release();  // the connection loop starts it
    }

    private static async IAsyncEnumerable<string> Lines(StreamReader reader)
    {
        var buf = new char[4096];
        var line = new StringBuilder();
        while (await reader.ReadAsync(buf.AsMemory()).ConfigureAwait(false) is int n && n > 0)
            for (int i = 0; i < n; i++)
            {
                if (buf[i] == '\n')
                {
                    yield return line.ToString().TrimEnd('\r');
                    line.Clear();
                }
                else if (line.Length >= 65536) throw new IOException("oversized core line");
                else line.Append(buf[i]);
            }
    }

    internal async Task ReadLoop(Stream p)
    {
        pendingPen = null;
        traceParts.Clear();
        using var reader = new StreamReader(p, Encoding.UTF8);
        List<string>? block = null;
        string blockKind = "";
        // off the ui thread: a busy ui (a page being built) must not stop the pipe being read; every event below goes
        // to the ui thread through Ui(), in order
        int chars = 0;
        await foreach (var line in Lines(reader).ConfigureAwait(false))
        {
            if (block == null) chars = 0;
            if ((chars += line.Length + 1) > 1048576 || block?.Count > 32768)
                throw new IOException("oversized core block");
            // one line it cannot read (a newer core's format, a cut block) is skipped: a parse error escaping here would
            // end Run(), which nobody awaits, and nib would never reconnect to the core again
            try { HandleLine(line, ref block, ref blockKind); }
            catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException or ArgumentException or InvalidDataException)
            {
                SupportReport.Error("pipe parse", e);
                block = null;
                Ui(() => Log?.Invoke($"ui: skipped a line from the core it could not read ({e.GetType().Name})"));
            }
        }
    }

    private void HandleLine(string line, ref List<string>? block, ref string blockKind)
    {
        {
            if (block != null)
            {
                if (blockKind == "trace" && line == "trace-more")
                {
                    if (traceParts.Count + block.Count > 8192) throw new IOException("trace too long");
                    traceParts.AddRange(block);
                    block = null;
                    return;
                }
                if (line == blockKind + "-end")
                {
                    var lines = block;
                    var kind = blockKind;
                    block = null;
                    if (kind == "profile") OnProfile(lines);
                    else if (kind == "heat") OnHeat(lines);
                    else if (kind == "trace")
                    {
                        var full = traceParts.Concat(lines).ToList();
                        traceParts.Clear();
                        Ui(() => traceResult?.TrySetResult(full));
                    }
                    else OnScreen(lines);
                }
                else block.Add(line);
                return;
            }

            var sp = line.IndexOf(' ');
            var cmd = sp < 0 ? line : line[..sp];
            var rest = sp < 0 ? "" : line[(sp + 1)..];
            // Never move pen data past a profile, device, stats or other IPC event.
            if (cmd != "pen") pendingPen = null;
            switch (cmd)
            {
                case "profile-begin":
                    block = [rest];
                    blockKind = "profile";
                    break;
                case "screen":
                    block = [rest];
                    blockKind = "screen";
                    break;
                case "trace-begin":
                    block = [];
                    blockKind = "trace";
                    break;
                case "heat-status":
                    Ui(() => HeatStatus = rest.Replace('|', '\n'));
                    break;
                case "heat-begin":
                    block = [rest];
                    blockKind = "heat";
                    break;
                case "noise":
                    if (ParseNoise(rest) is { } n) Ui(() => Noise?.Invoke(n));
                    break;
                case "hello":
                    Ui(() =>
                    {
                        CoreVersion = rest.StartsWith("nib-core ", StringComparison.Ordinal) ? rest[9..] : rest;
                        SupportReport.Event("connected " + CoreVersion);
                        ConnectionChanged?.Invoke();
                    });
                    break;
                case "tablet":
                    OnTablet(rest);
                    break;
                case "conflict-none":
                    Ui(() => { Conflicts = []; ConflictsChanged?.Invoke(); });
                    break;
                case "conflict":
                    Ui(() => { Conflicts = Conflicts.Append(rest).Distinct().ToList(); ConflictsChanged?.Invoke(); });
                    break;
                case "stats":
                    if (ParseStats(rest) is { } s)
                        Ui(() =>
                        {
                            if (s.AvgMs > 0) ReportMs = s.AvgMs;
                            SupportReport.Observe(s);
                            Stats?.Invoke(s);
                        });
                    break;
                case "pen":
                    if (ParsePen(rest) is { } pen) QueuePen(pen);
                    break;
                case "log":
                    Ui(() =>
                    {
                        logLines.Add(rest);
                        if (logLines.Count > 600) logLines.RemoveAt(0);
                        Log?.Invoke(rest);
                    });
                    break;
                case "warn":
                    SupportReport.Event("core profile warning");
                    Ui(() => Status?.Invoke(rest, Level.Warning));
                    break;
                case "err":
                    Ui(() =>
                    {
                        if (rest.StartsWith("profile ", StringComparison.Ordinal)) previewAck?.TrySetResult(false);
                        if (rest.StartsWith("save ", StringComparison.Ordinal) || rest.StartsWith("profile ", StringComparison.Ordinal)) saveAck?.TrySetResult(false);
                        Say(rest, Level.Error);
                    });
                    break;
                case "ok":
                    if (rest is "save" or "heat-reset" or "noise-reset" or "preview-end") SupportReport.Event(rest);
                    if (rest == "noise-reset") Ui(() => Say("noise model reset, learning again"));
                    if (rest.StartsWith("profile ", StringComparison.Ordinal) && long.TryParse(rest.AsSpan(8), out var idAck))
                        Ui(() => { if (previewId == idAck) previewAck?.TrySetResult(true); });
                    if (rest.StartsWith("save ", StringComparison.Ordinal) && long.TryParse(rest.AsSpan(5), out var savedRevision))
                        Ui(() =>
                        {
                            if (savingRevision == savedRevision) saveAck?.TrySetResult(true);
                            if (revision != savedRevision || !Connected) return;
                            SupportReport.Event("save");
                            ProfileSaved = true;
                            SetDirty(false);
                            Say("saved");
                        });
                    break;
            }
        }
    }

    private static double D(ReadOnlySpan<char> s) => double.Parse(s, CultureInfo.InvariantCulture);

    private void OnTablet(string rest)
    {
        TabletInfo? t = null;
        var a = rest.Split(' ', 11);
        if (a.Length == 11)
            t = new TabletInfo(a[0], a[1], D(a[2]), D(a[3]), D(a[4]), D(a[5]), D(a[6]), int.Parse(a[7]), int.Parse(a[8]), a[9] == "1", a[10]);
        Ui(() =>
        {
            revision++;
            Tablet = t;
            SupportReport.Event(t == null ? "tablet unavailable" : $"tablet {t.Name} {t.Vid}:{t.Pid}");
            if (t == null) Profile = null;
            TabletChanged?.Invoke();
            NoteProfile();
        });
    }

    private void OnScreen(List<string> lines)
    {
        var h = lines[0].Split(' ').Select(int.Parse).ToArray();
        var mons = lines.Skip(1).Where(l => l.StartsWith("monitor ")).Select(l =>
        {
            var m = l[8..].Split(' ').Select(int.Parse).ToArray();
            return new Monitor(m[0], m[1], m[2], m[3], m[4] == 1);
        }).ToList();
        var s = new ScreenInfo(h[0], h[1], h[2], h[3], mons);
        Ui(() => { Screen = s; ScreenChanged?.Invoke(); });
    }

    private void OnProfile(List<string> lines)
    {
        var saved = lines[0] is "saved" or "modified";
        var modified = lines[0] is "modified" or "modified-default";
        var p = Profile.Parse(string.Join('\n', lines.Skip(1)));
        Ui(() =>
        {
            revision++;
            Profile = p;
            ProfileSaved = saved;
            SetDirty(modified);
            ProfileReplaced?.Invoke();
            NoteProfile();
        });
    }

    // Live updates arrive up to once per UI frame. Keep only the raw hex as a string.
    private readonly ref struct Fields
    {
        private readonly ReadOnlySpan<char> line;
        private readonly ReadOnlySpan<Range> fields;
        public Fields(ReadOnlySpan<char> text, Span<Range> buffer)
        {
            line = text;
            fields = buffer[..text.Split(buffer, ' ')];
        }
        public int Length => fields.Length;
        public ReadOnlySpan<char> this[int i] => line[fields[i]];
    }

    internal static StatsInfo? ParseStats(string s)
    {
        var a = new Fields(s, stackalloc Range[23]);
        if (a.Length < 8) return null;
        return new StatsInfo(D(a[0]), D(a[1]), D(a[2]), D(a[3]), D(a[4]), D(a[5]), D(a[6]), long.Parse(a[7]),
                             a.Length > 8 ? D(a[8]) : 0, a.Length > 9 ? D(a[9]) : 0, a.Length > 10 ? D(a[10]) : 0,
                             a.Length > 11 ? D(a[11]) : 0, a.Length > 12 ? D(a[12]) : 0, a.Length > 13 ? D(a[13]) : 0,
                             a.Length > 14 ? int.Parse(a[14]) : 0, a.Length > 15 ? int.Parse(a[15]) : 0,
                             a.Length > 16 ? D(a[16]) : 0,
                             a.Length >= 22 ? D(a[17]) : null, a.Length >= 22 ? D(a[18]) : 0,
                             a.Length >= 22 ? D(a[19]) : 0, a.Length >= 22 ? D(a[20]) : 0,
                             a.Length >= 22 ? D(a[21]) : 0);
    }

    private static NoiseInfo? ParseNoise(string s)
    {
        // Older and newer cores may expose a different number of hover bands.
        int count = 1 + s.AsSpan().Count(' ');
        var a = new Fields(s, count <= 36 ? stackalloc Range[36] : new Range[count]);
        if (a.Length < 2 || (a.Length - 2) % 2 != 0) return null;
        int bands = (a.Length - 2) / 2;
        var n = new double[bands];
        var sig = new double[bands];
        for (int i = 0; i < bands; i++)
        {
            n[i] = D(a[2 + i * 2]);
            sig[i] = D(a[3 + i * 2]);
        }
        return new NoiseInfo(int.Parse(a[0]), int.Parse(a[1]), n, sig);
    }

    private const string HeatAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_";

    private void OnHeat(List<string> lines)
    {
        var h = lines[0].Split(' ');
        int cols = int.Parse(h[0]), rows = int.Parse(h[1]);
        long total = long.Parse(h[3]);
        uint id = h.Length > 4 ? uint.Parse(h[4]) : 0;
        var levels = new byte[cols * rows];
        for (int r = 0; r < rows && r + 1 < lines.Count; r++)
        {
            var row = lines[r + 1];
            for (int c = 0; c < cols && c < row.Length; c++)
                levels[r * cols + c] = (byte)Math.Max(0, HeatAlphabet.IndexOf(row[c]));
        }
        long[] Sums(string prefix) => lines.FirstOrDefault(l => l.StartsWith(prefix + " "))?[(prefix.Length + 1)..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray() ?? [];
        var trail = lines.Where(l => l.StartsWith("trail ")).Select(l =>
        {
            var t = l.Split(' ');
            return (D(t[1]), D(t[2]), int.Parse(t[3]));
        }).ToList();
        var info = new HeatInfo(cols, rows, total, levels, Sums("colsum"), Sums("rowsum"), trail, long.Parse(h[2]),
            Sums("active-ms").FirstOrDefault(-1L));
        Ui(() => { if (AcceptHeat(id)) Heat?.Invoke(info); });
    }

    // Only the pipe reader owns the pending slot. The dispatcher atomically
    // consumes its value; if it won the race the reader posts a fresh slot.
    private sealed class PenSlot(PenInfo pen)
    {
        public PenInfo? Value = pen;
    }
    private PenSlot? pendingPen;
    internal void QueuePen(PenInfo pen)
    {
        if (pendingPen is { } slot && Volatile.Read(ref slot.Value) is { } old &&
            pen.InRange == old.InRange && pen.Pressure == old.Pressure &&
            pen.Buttons == old.Buttons && pen.Eraser == old.Eraser && pen.Aux == old.Aux &&
            ReferenceEquals(Interlocked.CompareExchange(ref slot.Value, pen, old), old)) return;

        var next = pendingPen = new PenSlot(pen);
        Ui(() =>
        {
            // Drain even if the window closed while this callback was queued.
            var value = Interlocked.Exchange(ref next.Value, null);
            if (value != null) Pen?.Invoke(value);
        });
    }

    private static PenInfo? ParsePen(string s)
    {
        // pen <inrange> <x> <y> <pressure> <buttons> <eraser> <hover> <aux-hex> <rawhex>
        var a = new Fields(s, stackalloc Range[10]);
        if (a.Length < 9) return null;
        return new PenInfo(a[0] is "1", int.Parse(a[1]), int.Parse(a[2]), int.Parse(a[3]), int.Parse(a[4]), a[5] is "1", int.Parse(a[6]),
                           uint.Parse(a[7], NumberStyles.HexNumber, CultureInfo.InvariantCulture), a[8].ToString());
    }

    // ------------------------------------------------------------------------------------------ commands

    private async Task Send(string text)
    {
        if (writer is not { } target) return;
        await writeLock.WaitAsync();
        try
        {
            // read again after the wait: the connection may have dropped meanwhile
            if (writer == target) await target.WriteLineAsync(text);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { SupportReport.Error("pipe write", e); }
        finally { writeLock.Release(); }
    }

    /// <summary>Call after editing <see cref="Profile"/>. Pushed to the core 120 ms later, live.</summary>
    public void Changed()
    {
        revision++;
        SetDirty(true);
        sendTimer.Stop();
        sendTimer.Start();
    }

    /// <summary>Several fields changed at once (preset, import, quick setup): pages rebuild from the model.</summary>
    public void Replaced()
    {
        Changed();
        ProfileReplaced?.Invoke();
    }

    public void Use(Profile p)
    {
        Profile = p;
        Replaced();
    }

    private void SetDirty(bool v)
    {
        if (Dirty == v) return;
        SupportReport.Event(v ? "profile edited" : "profile synced");
        Dirty = v;
        DirtyChanged?.Invoke();
    }

    private async Task SendProfile()
    {
        if (Profile == null || Tablet == null) return;
        await Send("profile-begin\n" + Profile.ToText(Tablet.Name) + "profile-end");
        previewing = false;
        NoteProfile();
    }

    public async Task Save()
    {
        sendTimer.Stop();
        if (Profile == null || Tablet == null) return;
        if (saveAck != null) { Say("save in progress"); return; }
        savingRevision = revision;
        saveAck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Send($"save-begin {savingRevision}\n" + Profile.ToText(Tablet.Name) + "profile-end");
            if (!await saveAck.Task.WaitAsync(TimeSpan.FromSeconds(5))) return;
        }
        catch (TimeoutException) { Say("save not confirmed · check connection", Level.Warning); return; }
        finally { saveAck = null; }
        previewing = false;
        NoteProfile();
    }

    public Task Reload() { sendTimer.Stop(); return Send("reload"); }
    private readonly HeatRequests heatRequests = new();

    private bool AcceptHeat(uint id)
    {
        if (!heatRequests.Accept(id)) return false;
        if (heatRequests.Queued) _ = RequestHeat(incremental: true);
        return true;
    }

    public Task RequestHeat(bool incremental = false, bool reset = false)
    {
        if (writer == null) return Task.CompletedTask;
        var request = heatRequests.Next(Environment.TickCount64, incremental, reset);
        return request == null ? Task.CompletedTask : Send(request);
    }
    private TaskCompletionSource<List<string>>? traceResult;
    public async Task<List<string>> RecordPen()
    {
        if (traceResult != null) throw new InvalidOperationException("already recording");
        traceResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Send("trace-start");
            await Task.Delay(4050);
            await Send("trace-read");
            return await traceResult.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally { traceResult = null; }
    }

    public Task ResetNoise() => Send("noise-reset");

    /// <summary>Apply a profile in the core without touching the edited one (area lab rounds).</summary>
    public async Task<bool> Preview(Profile p)
    {
        if (Tablet == null || previewAck != null) return false;
        if (Program.SelfTest && Environment.GetEnvironmentVariable("NIB_SNAP_OFFLINE") == "1")
        {
            // Offline lab runs the simulated hand with no driver or desktop input.
            offlineOriginal ??= Profile;
            Profile = p.Clone();
            return true;
        }
        sendTimer.Stop();
        previewing = true;
        NoteProfile();  // the lab plays with other areas: not a setup for the stats
        previewAck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Send($"preview-begin {++previewId}\n" + p.ToText(Tablet.Name) + "profile-end");
            return await previewAck.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException) { return false; }
        finally { previewAck = null; }
    }

    /// <summary>Back to the profile being edited.</summary>
    public async Task EndPreview()
    {
        if (offlineOriginal != null)
        {
            Profile = offlineOriginal;
            offlineOriginal = null;
            return;
        }
        if (!previewing) return;
        await Send("preview-end");
        await SendProfile();
        previewing = false;
    }
    public Task Detect() { Say("looking for tablets"); return Send("detect"); }

    public Task SetDebug(bool on)
    {
        if (wantDebug == on) return Task.CompletedTask;
        wantDebug = on;
        return Send(on ? "debug on" : "debug off");
    }
}
