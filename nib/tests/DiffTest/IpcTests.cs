using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// 18. The core's pipe server (core/rust/ipc.rs) as the ui meets it, through core/build/ipctest.exe: the same Ipc on a
/// test pipe around an engine that never starts, so it runs beside the player's own core. Every thread only queues
/// its lines and one writer thread waits on the pipe: a client that stops reading must never hold up a send (the
/// tablet's reader thread sends when a tablet comes or goes), lines must arrive whole and in order, and past the
/// queue's cap lines are dropped, not piled up without end.
/// </summary>
static class IpcTests
{
    public static void Run(string nibtest, Action<string, bool, string> check)
    {
        var exe = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(nibtest))!, "ipctest.exe");
        if (!File.Exists(exe))
        {
            check("ipc harness", false, exe + " missing");
            return;
        }
        var psi = new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        var scratch=Directory.CreateTempSubdirectory("nib-ipc-");
        psi.Environment["APPDATA"]=scratch.FullName;
        psi.Environment["LOCALAPPDATA"]=scratch.FullName;
        psi.Environment["NIB_IPC_FIXTURE"]="1";
        using var p = Process.Start(psi)!;
        try
        {
            string Answer() => p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult() ?? "";
            void Say(string command) => p.StandardInput.WriteLine(command);
            check("ipc ready", Answer() == "ready", "ipctest did not start");

            foreach (var message in new[] { new string('x', 16385), "preview-begin\n" + string.Concat(Enumerable.Repeat(new string('x', 8192) + "\n", 8)) })
            {
                using var bad = new NamedPipeClientStream(".", "nib-core-test", PipeDirection.InOut, PipeOptions.Asynchronous);
                bad.Connect(5000);
                using var timeout = new CancellationTokenSource(5000);
                try
                {
                    bad.WriteAsync(Encoding.ASCII.GetBytes(message), timeout.Token).AsTask().GetAwaiter().GetResult();
                    var buf = new byte[4096];
                    while (bad.ReadAsync(buf, timeout.Token).AsTask().GetAwaiter().GetResult() != 0) { }
                }
                catch (IOException) { } // broken pipe
                catch (OperationCanceledException) { check("ipc limit", false, "client still connected"); }
            }
            using var pipe = new NamedPipeClientStream(".", "nib-core-test", PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(5000);
            Say("connected");
            check("ipc connected", Answer() == "connected", "the server did not see the client");

            // every line the server writes, read on a thread of its own once asked to
            var lines = new BlockingCollection<string>();
            var reading = new ManualResetEventSlim(false);
            var reader = new Thread(() =>
            {
                using var r = new StreamReader(pipe, Encoding.UTF8);
                reading.Wait();
                while (r.ReadLine() is { } l) lines.Add(l);
                lines.CompleteAdding();
            }) { IsBackground = true };
            reader.Start();
            string? Next(int ms) => lines.TryTake(out var l, ms) ? l : null;

            // a client that does not read yet: 20 000 lines of 112 bytes, twice the queue's cap, must not wait for it
            Say("flood 20000");
            var flooded = Answer();
            var slow = Regex.Match(flooded, @"^flooded 20000 slowest (\d+) us$");
            double slowestUs = slow.Success ? double.Parse(slow.Groups[1].Value, CultureInfo.InvariantCulture) : double.NaN;
            check("ipc send never waits", slow.Success && slowestUs < 50_000, flooded);

            // now it reads: the state a new client gets, then the flood whole and in order, cut at the cap
            reading.Set();
            var state = new List<string>();
            string? line;
            while ((line = Next(5000)) != null && !line.StartsWith("flood ", StringComparison.Ordinal))
                state.Add(line);
            check("ipc state", state.Contains("tablet none") && state.Any(l => l.StartsWith("hello nib-core ", StringComparison.Ordinal))
                               && state.Contains("screen-end") && state.Contains("conflict-none"), string.Join(" | ", state.Take(8)));
            int received = 0, broken = 0, last = -1, outOfOrder = 0;
            var floodLine = new Regex(@"^flood (\d+) x{100}$");
            for (; line != null; line = Next(1500))
            {
                if (line.StartsWith("log ", StringComparison.Ordinal)) continue;
                var m = floodLine.Match(line);
                if (!m.Success)
                {
                    broken++;
                    continue;
                }
                int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (i <= last) outOfOrder++;
                last = i;
                received++;
            }
            check("ipc lines whole", broken == 0 && outOfOrder == 0, $"{broken} broken, {outOfOrder} out of order");
            check("ipc cap", received >= 5000 && received < 20000, $"{received} of 20000 flood lines arrived");

            // the queue drained: a log line from any thread reaches the client again
            Say("log after the flood");
            bool logged = false;
            while ((line = Next(5000)) != null)
                if (line.StartsWith("log ", StringComparison.Ordinal) && line.EndsWith("after the flood", StringComparison.Ordinal))
                {
                    logged = true;
                    break;
                }
            check("ipc log after the flood", logged, "the log line never came");

            pipe.Write(Encoding.ASCII.GetBytes("noise-reset\nreload\nsave 42\n"));
            foreach (var cmd in new[] { "noise-reset", "reload", "save" })
                check("ipc without tablet " + cmd, Next(5000)?.StartsWith("err " + cmd + " ") == true, "unexpected success");
            Say("stats");
            while ((line = Next(5000)) != null && !line.StartsWith("stats ", StringComparison.Ordinal)) { }
            check("ipc timing metrics", line?.Split(' ').Length == 23 &&
                line.EndsWith(" 0 0 0.0 0.00 0.00 0.00 0.00 0.00", StringComparison.Ordinal), line ?? "missing stats");

            // Two fast resets before a delayed frame. A queued pen event must still
            // get a fresh request as soon as the current frame arrives.
            var timed = new Nib.HeatInfo(1, 1, 1000, [63], [1000], [1000], [], 1000, 1000);
            check("heat timing", timed.Period(7.5) == 1 && (timed with { ActiveMs = 0 }).Period(7.5) == 0 &&
                (timed with { ActiveMs = -1 }).Period(7.5) == 7.5, "session vs current report rate");
            var heat = new Nib.HeatRequests();
            check("heat initial", heat.Next(0) == "heat 1" && heat.Accept(1), "first frame");
            check("heat live", heat.Next(1, true) == "heat 2 1" && heat.Next(2, true) == null && heat.Queued,
                "movement should coalesce");
            check("heat reset", heat.Next(3, reset: true) == "heat-reset\nheat 3" && !heat.Queued &&
                heat.Next(4, reset: true) == "heat-reset\nheat 4" && !heat.Accept(2) && !heat.Accept(3) && heat.Accept(4),
                "a stale frame survived reset");
            check("heat last report", heat.Next(5, true) == "heat 5 4" && heat.Next(6, true) == null && heat.Accept(5)
                && heat.Queued && heat.Next(7, true) == "heat 6 5" && !heat.Queued, "lost last report");
            check("heat lost reply", heat.Next(550, true) == "heat 7" && !heat.Accept(6), "missing resync");
            heat.Cancel();
            check("heat disconnect", !heat.Accept(7), "survived disconnect");
            pipe.Write(Encoding.ASCII.GetBytes("heat-reset\nheat 42\nheat\n"));
            while ((line = Next(5000)) != null && line != "ok heat-reset") { }
            check("heat idle reset reply", line != null && Next(5000) == "heat-begin 0 0 0 0 42" && Next(5000) == "heat-end"
                && Next(5000) == "heat-begin 0 0 0 0" && Next(5000) == "heat-end", "missing numbered or legacy heat reply");
            Say("fixture");
            check("ipc tablet fixture", Answer()=="attached","missing test tablet");
            while ((line=Next(5000))!=null && line!="conflict-none") { }
            void Request(string text) => pipe.Write(Encoding.UTF8.GetBytes(text+"\n"));
            Request("preview-begin 81\ntablet.area 44 32 76 47 180\nprofile-end\npreview-end");
            check("ipc round acknowledgement", Next(5000)=="ok profile 81" && Next(5000)=="ok preview-end","wrong round tag");
            Request("save-begin 42\ntablet.area 72 44 76 47 180\nbind.aux1 mouse right\nprofile-end");
            check("ipc commit",Next(5000)=="ok save 42","save not acknowledged");
            var path=Path.Combine(scratch.FullName,"nib","tablets","Wacom CTL-472.conf");
            var saved=File.ReadAllText(path);
            Request("save-begin 43\ntablet.area 66 33 76 47 180\nfilter.quiet on bad 3\nprofile-end");
            check("ipc invalid commit",Next(5000)?.StartsWith("err profile")==true && saved==File.ReadAllText(path),"invalid save touched disk");
            Request("save-begin 44\nbind.aux1 none\nprofile-end");
            var cleared = Next(5000) == "ok save 44";
            var aux = File.ReadLines(path).Where(l => l.StartsWith("bind.aux", StringComparison.Ordinal)).ToArray();
            check("ipc clear and save", cleared && aux.Length == 24 &&
                aux.All(l => l.EndsWith(" none", StringComparison.Ordinal)), "stale or omitted aux");
            Say("preview");
            check("ipc preview armed", Answer() == "previewing", "missing preview");
            Say("quit");
            check("ipc quit", p.WaitForExit(5000) && p.ExitCode == 0, "ipctest did not stop or did not clear the preview");
            Console.WriteLine($"ipc     a client that stops reading: 20000 sends, the slowest {slowestUs:0} us; {received} lines arrived whole and in " +
                              $"order, the rest dropped at the 1 MB cap; the server's state and a log line after it");
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException)
        {
            check("ipc", false, e.GetType().Name + ": " + e.Message);
        }
        finally
        {
            if (!p.HasExited) { p.Kill(); p.WaitForExit(); }
            scratch.Delete(recursive:true);
        }
    }
}
