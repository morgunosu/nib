// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Nib;

internal static class LinuxDesktop
{
    internal static readonly string Config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"nib");
    internal static string Autostart => Path.Combine(Path.GetDirectoryName(Config)!, "autostart", "nib.desktop");
    static string ShowFile => Path.Combine(Config,"show-window");
    static TrayIcon? icon;
    internal static bool HasTray => icon != null;
    internal static Process? Child;
    internal static void ShowExisting()
    {
        try { Directory.CreateDirectory(Config); File.WriteAllText(ShowFile,"show"); } catch (Exception) { }
    }
    internal static void SetAutostart(bool on)
    {
        if (!on) { File.Delete(Autostart); return; }
        string path = Environment.ProcessPath!;
        if (path.IndexOfAny(['\n','\r'])>=0) throw new IOException("invalid path");
        path=path.Replace("\\","\\\\\\\\").Replace("\"","\\\\\"").Replace("$","\\\\$").Replace("\u0060","\\\\\u0060").Replace("%","%%");
        Directory.CreateDirectory(Path.GetDirectoryName(Autostart)!);
        File.WriteAllText(Autostart,$"[Desktop Entry]\nType=Application\nName=nib\nExec=\"{path}\" --tray\nTerminal=false\n");
    }
    internal static void Start(App app)
    {
        Directory.CreateDirectory(Config);
        DispatcherTimer.Run(() => {
            if (File.Exists(ShowFile)) try { File.Delete(ShowFile); app.ShowMain(); } catch(IOException) { }
            return true;
        },TimeSpan.FromMilliseconds(500));
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS"))) return;
        try
        {
            using var file=AssetLoader.Open(new Uri("avares://nib/Assets/nib.ico"));
            var menu=new NativeMenu();
            void Add(string label,Action action) {
                var item=new NativeMenuItem(label);
                item.Click+=(_,_)=>action();
                menu.Items.Add(item);
            }
            Add("open nib",app.ShowMain);
            Add("restart driver",async ()=>{await Core.I.StopCore(); Core.I.StartCore();});
            Add("quit nib and driver",()=>app.Quit(true));
            icon=new TrayIcon {Icon=new WindowIcon(file),ToolTipText="nib",Menu=menu,IsVisible=true};
            icon.Clicked+=(_,_)=>app.ShowMain();
        }
        catch(Exception e) { Core.I.Say(e.Message,Level.Warning); }
    }
    internal static void Dispose()
    {
        icon?.Dispose();
        try { Child?.StandardInput.Close(); } catch(Exception) { }
    }
    internal static (int,double,double,string,int,TimeSpan)? Info()
    {
        try {
            if(Child is not {HasExited:false} p) return null;
            p.Refresh();
            return (p.Id,p.WorkingSet64/1048576d,p.PrivateMemorySize64/1048576d,"normal",p.Threads.Count,p.TotalProcessorTime);
        } catch(Exception) { return null; }
    }
    internal static string? Secret(string op,string target,string? payload=null)
    {
        if(!File.Exists("/usr/bin/secret-tool")) {
            if(op=="store") throw new IOException("install libsecret-tools and unlock your keyring");
            return null;
        }
        var info=new ProcessStartInfo("/usr/bin/secret-tool") {UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true};
        info.ArgumentList.Add(op);
        if(op=="store") info.ArgumentList.Add("--label=nib osu! API");
        foreach(var arg in new[]{"application","nib","target",target}) info.ArgumentList.Add(arg);
        using var proc=Process.Start(info)!;
        var result=proc.StandardOutput.ReadToEndAsync();
        if(payload!=null) proc.StandardInput.Write(payload);
        proc.StandardInput.Close();
        if(!proc.WaitForExit(10000)) {proc.Kill();throw new IOException("keyring timeout");}
        if(proc.ExitCode==0) return result.GetAwaiter().GetResult();
        if(op=="store") throw new IOException("unable to store secret in keyring");
        return null;
    }
}

public sealed partial class Core
{
    internal void LinuxScreens(Window window)
    {
        var all=window.Screens.All;
        if(all.Count==0) return;
        int x=all.Min(s=>s.Bounds.X), y=all.Min(s=>s.Bounds.Y);
        Screen = new(x,y,all.Max(s=>s.Bounds.Right)-x,all.Max(s=>s.Bounds.Bottom)-y,
            all.Select(s=>new Monitor(s.Bounds.X-x,s.Bounds.Y-y,s.Bounds.Width,s.Bounds.Height,s.IsPrimary)).ToList());
        ScreenChanged?.Invoke();
        if (writer!=null) _=Send($"desktop {Screen.W} {Screen.H}");
    }
    internal async Task VerifyLinux()
    {
        if(!Program.SelfTest||Environment.GetEnvironmentVariable("NIB_TEST_ENGINE")!="1")return;
        if(Profile==null || Tablet?.Name!="test pen") throw new Exception("test core not connected");
        Profile.Tablet.Rot=180;
        Profile.RsOn=Profile.RsImmediate=true;
        Profile.RsHz=2000;
        await Save();
        await Task.Delay(250);
        if(!ProfileSaved)throw new Exception("save failed");
        Profile.Tablet.Rot=0;
        await Reload();
        await Task.Delay(250);
        if(Profile?.Tablet.Rot!=180)throw new Exception("reload failed");
        var edited=Profile.Clone();
        edited.Tablet.Rot=0;
        await Preview(edited);
        await EndPreview();
        var trace=RecordPen();
        await Send("simulate");
        var result=await trace;
        if(result.Count!=1000) throw new Exception($"trace length {result.Count}");
        var got=new TaskCompletionSource<long>();
        void Check(HeatInfo h)=>got.TrySetResult(h.Total);
        Heat+=Check;
        try {
            await RequestHeat();
            if(await got.Task.WaitAsync(TimeSpan.FromSeconds(3))!=1000)throw new Exception("heat failed");
        } finally {Heat-=Check;}
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("NIB_SNAP")!,"engine-ok.txt"),"profile save/reload, preview, trace and heat passed");
    }
    private async Task RunLinux()
    {
        var simulated=Program.SelfTest && Environment.GetEnvironmentVariable("NIB_TEST_ENGINE")=="1";
        var config=simulated ? Path.Combine(Environment.GetEnvironmentVariable("NIB_SNAP")!,"test-config") : LinuxDesktop.Config;
        Directory.CreateDirectory(config);
        // Keep one invisible screen observer alive through tray starts and window recreation.
        var observer = new Window();
        LinuxScreens(observer);
        observer.Screens.Changed += (_,_) => LinuxScreens(observer);
        while(true)
        {
            if(UserStopped) {await startRequest.WaitAsync();continue;}
            using var p=new Process();
            p.StartInfo=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"nib-linux")) {
                UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
                ArgumentList={simulated?"--gui-test":"--gui",config,Screen.W.ToString(),Screen.H.ToString()} };
            p.ErrorDataReceived+=(_,a)=>{if(a.Data is { } msg) Ui(()=>Say(msg,Level.Warning));};
            try {
                p.Start();
                LinuxDesktop.Child=p;
                p.BeginErrorReadLine();
                writer=p.StandardInput; writer.AutoFlush=true;
                Connected=true;
                ConnectionChanged?.Invoke();
                if(wantDebug) await Send("debug on");
                await ReadLoop(p.StandardOutput.BaseStream);
            } catch(Exception e) { Say("linux driver: "+e.Message,Level.Error); }
            finally {
                writer=null;
                LinuxDesktop.Child=null;
                try {p.StandardInput.Close(); if(!p.HasExited) await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));}
                catch(TimeoutException) { if(!p.HasExited)p.Kill(); }
                catch(Exception ex) when(ex is InvalidOperationException or IOException) { }
                Connected=false; Tablet=null; Profile=null; previewing=false; heatRequests.Cancel();
                TabletChanged?.Invoke(); ConnectionChanged?.Invoke(); NoteProfile();
            }
            await Task.Delay(1000);
        }
    }
}
