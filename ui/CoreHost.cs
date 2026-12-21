using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Nib;

/// <summary>
/// The C++ core travels inside nib.exe (an embedded resource) and is unpacked to %LOCALAPPDATA%\nib\core\nib-core.exe
/// whenever it is missing or not byte-identical. It runs as its own small process ("nib core" in task manager), so
/// the pen keeps working while nib's window is closed, and nib can quit without taking the pen with it.
/// </summary>
public static class CoreHost
{
    public const string ProcessName = "nib-core";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly object Gate = new();

    public static string StateDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nib");
    public static string ExePath { get; private set; } = Path.Combine(StateDir, "core", "nib-core.exe");

    /// <summary>Unpacks the core if needed and returns its path; null when this build carries none.</summary>
    public static string? Prepare()
    {
        lock (Gate)
        {
            using var res = typeof(CoreHost).Assembly.GetManifestResourceStream("nib-core.exe");
            if (res == null)
            {
                // development build without the embedded core: use core/build
                var dev = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "core", "build", "nib-core.exe"));
                if (File.Exists(dev)) ExePath = dev;
                return File.Exists(ExePath) ? ExePath : null;
            }
            var bytes = new byte[res.Length];
            res.ReadExactly(bytes);
            try
            {
                if (File.Exists(ExePath) && File.ReadAllBytes(ExePath).AsSpan().SequenceEqual(bytes)) return ExePath;
            }
            catch (IOException) { }

            // another build of the core sits there (nib was updated): stop it, then swap the file. not the self test: it
            // runs beside the player's nib and talks to whatever core drives their pen
            if (Program.SelfTest && IsRunning) return ExePath;
            Stop(ProcessName, "nib-core", TimeSpan.FromSeconds(3));
            Directory.CreateDirectory(Path.GetDirectoryName(ExePath)!);
            var tmp = ExePath + ".new";
            File.WriteAllBytes(tmp, bytes);
            try
            {
                File.Move(tmp, ExePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // still locked by a process that would not quit: a running exe can be renamed, not overwritten
                var old = ExePath + ".old";
                try { File.Delete(old); } catch (Exception) { }
                File.Move(ExePath, old);
                File.Move(tmp, ExePath);
            }
            return ExePath;
        }
    }

    public static bool IsRunning
    {
        get
        {
            var ps = Process.GetProcessesByName(ProcessName);
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
    }

    public static bool Start()
    {
        if (IsRunning) return true;
        var exe = Prepare();
        if (exe == null) return false;
        // shell-execute: the core must not belong to nib's process tree or job, it outlives the ui
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
        return true;
    }

    /// <summary>pid and memory of the running core, for the tray window and the debug page.</summary>
    public static (int Pid, double WorkingSetMb, double PrivateMb, string Priority, int Threads, TimeSpan Cpu)? Info()
    {
        var ps = Process.GetProcessesByName(ProcessName);
        try
        {
            if (ps.Length == 0) return null;
            var p = ps[0];
            string prio;
            try { prio = p.PriorityClass.ToString().ToLowerInvariant(); } catch (Exception) { prio = "?"; }
            return (p.Id, p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0, prio, p.Threads.Count, p.TotalProcessorTime);
        }
        catch (Exception)
        {
            return null;  // exited between the two calls
        }
        finally
        {
            foreach (var p in ps) p.Dispose();
        }
    }

    /// <summary>Hard stop, for when the core does not answer "quit" over the pipe.</summary>
    public static void Kill(TimeSpan grace)
    {
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            try
            {
                if (!p.WaitForExit(grace)) p.Kill();
            }
            catch (Exception) { }
            p.Dispose();
        }
    }

    /// <summary>Asks a core to quit over its pipe (it saves the learned noise first), kills it if it does not.</summary>
    private static void Stop(string processName, string pipeName, TimeSpan timeout)
    {
        var procs = Process.GetProcessesByName(processName);
        if (procs.Length == 0) return;
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            pipe.Connect(600);
            pipe.Write(Encoding.ASCII.GetBytes("quit\n"));
            pipe.Flush();
        }
        catch (Exception) { /* busy with another client or hung: the kill below */ }
        foreach (var p in procs)
        {
            try
            {
                if (!p.WaitForExit(timeout)) p.Kill();
            }
            catch (Exception) { }
            p.Dispose();
        }
    }

    // ------------------------------------------------------------------------------------------ older nib versions

    /// <summary>
    /// nib 0.1 / 0.2 ran the core as nibd.exe next to nib.exe and could autostart it directly. Two cores would
    /// fight over the tablet, so the old one is stopped, and its autostart becomes nib's own (tray + core).
    /// </summary>
    public static void RetireLegacy()
    {
        Stop("nibd", "nibd", TimeSpan.FromSeconds(2));
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue("nibd") == null) return;
        key.DeleteValue("nibd", throwOnMissingValue: false);
        SetAutostart(true);
    }

    // ------------------------------------------------------------------------------------------ autostart

    public static bool AutostartEnabled =>
        OperatingSystem.IsWindows() && Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("nib") != null;

    /// <summary>Starts nib.exe --tray with windows: the tray icon comes up and starts the core.</summary>
    public static void SetAutostart(bool on)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key == null) return;
        if (on && Environment.ProcessPath is { } exe)
        {
            var command = $"\"{exe}\" --tray";
            if (key.GetValue("nib") as string != command) key.SetValue("nib", command);  // written only when it changes
        }
        else key.DeleteValue("nib", throwOnMissingValue: false);
    }

    /// <summary>The folder may have moved since autostart was set: point it at the nib.exe running now.</summary>
    public static void RefreshAutostart()
    {
        if (AutostartEnabled) SetAutostart(true);
    }

    // ------------------------------------------------------------------------------------------ memory

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    /// <summary>After the window closes: give the pages and textures back, nib then idles in the tray at a few MB.</summary>
    public static void TrimSelf()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (OperatingSystem.IsWindows())
            SetProcessWorkingSetSize(new IntPtr(-1), -1, -1);  // -1 = this process
    }
}
