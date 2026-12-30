using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Nib.Controls;
using Nib.Pages;

namespace Nib;

/// <summary>
///  [nib] nib 0.6.8-beta 5b | Wacom CTL-472 [detect] 133 Hz -> 1000           core 0.5.0 4b
///  ! OpenTabletDriver.Daemon.exe also drives the tablet  [stop it] [no autostart]
///  [1 area] 2 buttons 3 filters 4 lab 5 stats 6 debug 7 presets 8 log
///  ...
///  status                                                  * unsaved [revert] [save]
/// Closing it only closes the window: nib stays in the tray and the core keeps driving the pen.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly Section[] pages = [new AreaPage(), new ButtonsPage(), new FiltersPage(), new LabPage(), new StatsPage(), new DebugPage(), new PresetsPage(), new LogPage()];
    private readonly ContentControl host = new();
    private readonly TextBlock tabletLabel = Ui.T("", null);
    private readonly TextBlock hzLabel = Ui.T("", null);
    private readonly TextBlock coreLabel = Ui.T("core ...", "dim");
    private readonly TextBlock statusLabel = Ui.T("", "dim");
    private readonly TextBlock dirtyLabel = Ui.T("", null);
    private readonly Border conflictBar = new() { IsVisible = false };
    private Action<int> setTab = _ => { };
    private int current = -1;
    private bool active = true;
    public static bool Light { get; private set; }
    private readonly Avalonia.Threading.DispatcherTimer gameCheck = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Button lightButton = new();
    private bool checking, game;

    private async void CheckGame()
    {
        if (checking || active || Program.SelfTest || game) return;
        checking = true;
        try
        {
            var running = await Task.Run(ServerService.OsuRuns);
            if (running && !active && gameCheck.IsEnabled)
            {
                game = true;
                gameCheck.Stop();
                ReleaseHidden();
                UpdateCoreLabel();
            }
        }
        catch (Exception) { /* optional memory saving */ }
        finally { checking = false; }
    }

    private void ReleaseHidden()
    {
        foreach (var page in pages)
            if (!page.Visible && page is AreaPage or StatsPage or LabPage or LogPage) page.ReleaseHidden();
    }
    private readonly List<Action> unsubscribe = [];

    public MainWindow()
    {
        Title = "nib";
        if (Program.SelfTest && Environment.GetEnvironmentVariable("NIB_SNAP_PEN") == "1")
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(-6000, -6000);
        }
        Width = 1120;
        Height = 840;
        MinWidth = 820;
        MinHeight = 560;
        Background = Ui.Bg;
        FontFamily = Ui.Mono;
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://nib/Assets/nib.ico"))); } catch { /* cosmetic */ }

        Content = BuildChrome();
        SelectPage(0);

        // the core client outlives this window: every handler is removed again when it closes
        var c = Core.I;
        Action onConnection = () =>
        {
            UpdateCoreLabel();
            UpdateDebug();
        };
        Action onTablet = () =>
        {
            tabletLabel.Text = c.Tablet?.Name ?? (c.Connected ? "no tablet" : "-");
            tabletLabel.Foreground = c.Tablet == null ? Ui.Warn : Ui.Fg;
            if (c.Tablet is { Verified: false }) c.Say($"{c.Tablet.Name}: from OpenTabletDriver's list, not tested with nib on this model yet", Level.Warning);
            UpdateCoreLabel();
        };
        Action onDirty = () => dirtyLabel.Text = c.Dirty ? "* unsaved " : "";
        Action<string, Level> onStatus = (text, level) =>
        {
            statusLabel.Text = text;
            statusLabel.Foreground = level switch { Level.Error => Ui.Err, Level.Warning => Ui.Warn, _ => Ui.Dim };
        };
        Action<StatsInfo> onStats = s =>
        {
            // report rate, and the cursor rate when devocub / resample drive the cursor in between
            hzLabel.Text = s.Hz < 1 ? "" : s.MoveHz >= 1 ? $"{s.Hz:0} Hz -> {s.MoveHz:0} moves/s" : $"{s.Hz:0} Hz";
            if (current >= 0) pages[current].OnStats(s);
        };
        Action<PenInfo> onPen = p => { if (active && current >= 0 && !(Light && pages[current] is AreaPage)) pages[current].OnPen(p); };
        Action<NoiseInfo> onNoise = n => { if (current >= 0) pages[current].OnNoise(n); };
        Action<HeatInfo> onHeat = h => { if (current >= 0) pages[current].OnHeat(h); };
        c.ConnectionChanged += onConnection;
        c.TabletChanged += onTablet;
        c.ConflictsChanged += BuildConflictBar;
        c.DirtyChanged += onDirty;
        c.Status += onStatus;
        c.Stats += onStats;
        c.Pen += onPen;
        c.Noise += onNoise;
        c.Heat += onHeat;
        unsubscribe.Add(() =>
        {
            c.ConnectionChanged -= onConnection;
            c.TabletChanged -= onTablet;
            c.ConflictsChanged -= BuildConflictBar;
            c.DirtyChanged -= onDirty;
            c.Status -= onStatus;
            c.Stats -= onStats;
            c.Pen -= onPen;
            c.Noise -= onNoise;
            c.Heat -= onHeat;
        });
        onConnection();
        onTablet();
        onDirty();
        BuildConflictBar();

        gameCheck.Tick += (_, _) => CheckGame();
        Activated += (_, _) =>
        {
            gameCheck.Stop();
            active = true;
            game = false;
            UpdateCoreLabel();
            UpdateDebug();
        };
        Deactivated += (_, _) =>
        {
            active = false;
            UpdateDebug();
            if (Program.SelfTest) return;
            gameCheck.Start();
            CheckGame();
        };
        KeyDown += OnKey;
        Opened += async (_, _) =>
        {
            if (Environment.GetEnvironmentVariable("NIB_SNAP") is not { Length: > 0 } dir) return;
            try { await Snapshot(dir); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
                App.Me.Quit(stopCore: false);
            }
        };
        Closed += (_, _) =>
        {
            active = false;
            gameCheck.Stop();
            UpdateDebug();
            foreach (var u in unsubscribe) u();
            foreach (var p in pages) p.Detach();
        };
    }

    private void UpdateCoreLabel()
    {
        var c = Core.I;
        coreLabel.Text = game ? "osu!   /   light ui" : c.Connected ? $"core {c.CoreVersion}" : c.UserStopped ? "core: stopped" : "core: starting";
        coreLabel.Foreground = c.Connected ? Ui.Dim : c.UserStopped ? Ui.Warn : Ui.Err;
    }

    private Control BuildChrome()
    {
        var logo = new LogoGlyph { Block = 2, VerticalAlignment = VerticalAlignment.Center };
        var ver = Ui.T($"{Version.Number} {Version.Codename}", "dim");
        ver.Margin = new Thickness(0, 0, 12, 0);
        hzLabel.Foreground = Ui.Acc;
        hzLabel.FontWeight = FontWeight.Bold;
        hzLabel.MinWidth = 70;

        void ReflectLight()
        {
            lightButton.Content = Light ? "light ui  on" : "light ui";
            lightButton.Classes.Set("primary", Light);
        }
        ReflectLight();
        ToolTip.SetTip(lightButton, "pause live area updates and release hidden charts. debug stays live. automatic in the background while osu! runs.");
        lightButton.Click += (_, _) =>
        {
            Light = !Light;
            ReflectLight();
            if (Light) ReleaseHidden();
            UpdateDebug();
            if (current >= 0 && pages[current] is AreaPage area)
            {
                area.OnPen(new PenInfo(false, 0, 0, 0, 0, false, 0, 0, ""));
            }
        };
        var left = Ui.Row(logo, ver, tabletLabel, Ui.B("detect", async () => await Core.I.Detect()), hzLabel, lightButton);
        left.Spacing = 10;
        left.Margin = new Thickness(12, 0, 0, 0);
        var header = new DockPanel { Background = Ui.Bg1, Height = 46 };
        coreLabel.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(coreLabel, Dock.Right);
        header.Children.Add(coreLabel);
        header.Children.Add(left);

        var tabs = Ui.Tabs(pages.Select((p, i) => $"{i + 1} {p.Title}").ToList(), SelectPage, out setTab);
        tabs.Margin = new Thickness(10, 8, 10, 0);

        var save = Ui.B("save", async () => await Core.I.Save(), "primary");
        var revert = Ui.B("revert", async () => await Core.I.Reload());
        dirtyLabel.Foreground = Ui.Warn;
        var right = Ui.Row(dirtyLabel, revert, save);
        right.Margin = new Thickness(0, 0, 10, 0);
        var status = new DockPanel { Background = Ui.Bg1, Height = 46 };
        DockPanel.SetDock(right, Dock.Right);
        status.Children.Add(right);
        statusLabel.Margin = new Thickness(14, 0);
        statusLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        var themeName = Ui.T(Palette.White ? "theme  white" : "theme  dark");
        var chip = new Border { Width = 12, Height = 12, Background = Ui.Acc };
        var theme = Ui.B("", () =>
        {
            Palette.Toggle();
            themeName.Text = Palette.White ? "theme  white" : "theme  dark";
            foreach (var visual in this.GetVisualDescendants())
            {
                if (visual is AreaCanvas area) area.RefreshPalette();
                visual.InvalidateVisual();
            }
        });
        theme.Name = "ThemeSwitch";
        theme.Content = Ui.Row(chip,themeName);
        theme.Margin = new Thickness(12,0,0,0);
        ToolTip.SetTip(theme,"switch between white / blue and black / green · saved automatically");
        DockPanel.SetDock(theme,Dock.Left);
        status.Children.Add(theme);
        var author = Ui.B("by morgun", () => _ = new AboutWindow(this).ShowDialog(this));
        author.Margin = new Thickness(8, 0, 0, 0);
        ToolTip.SetTip(author, "about nib · report a bug · licenses");
        DockPanel.SetDock(author, Dock.Left);
        status.Children.Add(author);
        status.Children.Add(statusLabel);

        var root = new DockPanel { Background = Ui.Bg };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(conflictBar, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(conflictBar);
        root.Children.Add(tabs);
        root.Children.Add(status);
        root.Children.Add(host);
        return root;
    }

    // ------------------------------------------------------------------------------------------ other tablet drivers

    private static string StartupDir => Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    private void BuildConflictBar()
    {
        var conflicts = Core.I.Conflicts;
        conflictBar.IsVisible = conflicts.Count > 0;
        if (conflicts.Count == 0) return;

        var text = Ui.T($"! {string.Join(", ", conflicts)} also drives the tablet: two drivers = fighting cursor", null);
        text.Foreground = Ui.Bg;
        text.FontWeight = FontWeight.Bold;
        var row = Ui.Row(text, Ui.B("stop it", StopConflicts));
        var otdLinks = Directory.Exists(StartupDir)
            ? Directory.GetFiles(StartupDir, "*.lnk").Where(f => Path.GetFileName(f).Contains("OpenTablet", StringComparison.OrdinalIgnoreCase)).ToList()
            : [];
        if (otdLinks.Count > 0)
            row.Children.Add(Ui.B("remove it from autostart", () => DisableAutostart(otdLinks)));
        conflictBar.Background = Ui.Warn;
        conflictBar.Padding = new Thickness(12, 4);
        conflictBar.Child = row;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint flags);

    private static void StopConflicts()
    {
        foreach (var exe in Core.I.Conflicts)
        {
            if (exe.ToLowerInvariant() is not ("opentabletdriver.daemon.exe" or "wtabletservicepro.exe" or
                "wtabletservicecon.exe" or "wacom_tablet.exe" or "pen_tablet.exe" or "tabletdriverservice.exe" or
                "huiontablet.exe" or "pentabletservice.exe" or "pentablet.exe" or "tabletdriver.exe" or "tabletdrivergui.exe")) continue;
            var name = Path.GetFileNameWithoutExtension(exe);
            var related = name.StartsWith("OpenTabletDriver", StringComparison.OrdinalIgnoreCase)
                ? new[] { "OpenTabletDriver.UX.Wpf", name } // otd's ui would restart its daemon
                : new[] { name };
            foreach (var n in related)
                foreach (var p in Process.GetProcessesByName(n))
                    using (p)
                    try
                    {
                        var path = p.MainModule?.FileName;
                        if (path == null || !string.Equals(Path.GetFileName(path), n + ".exe", StringComparison.OrdinalIgnoreCase)
                            || !CoreHost.Matches(p, path)) continue;
                        if (MessageBoxW(IntPtr.Zero, $"stop process {p.Id}?\n{path}", "nib", 0x124) == 6 &&
                            CoreHost.Matches(p, path)) p.Kill();
                    } catch (Exception e) { Core.I.Say($"could not stop {n}: {e.Message}", Level.Error); }
        }
        Core.I.Say("the core re-checks in a few seconds");
        _ = Core.I.Detect();
    }

    private static void DisableAutostart(List<string> links)
    {
        // moved, not deleted: put the file back into shell:startup to undo
        var keep = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "disabled-autostart");
        Directory.CreateDirectory(keep);
        foreach (var l in links)
        {
            var dest = Path.Combine(keep, Path.GetFileName(l));
            File.Move(l, dest, overwrite: true);
        }
        Core.I.Say($"moved {links.Count} autostart shortcut(s) to {keep}");
    }

    // ------------------------------------------------------------------------------------------ pages

    private void SelectPage(int idx)
    {
        if (idx == current) return;
        var previous = current;
        current = idx;
        setTab(idx);
        host.Content = pages[idx];
        pages[idx].Show();
        if (previous >= 0) pages[previous].Hide();
        if (Light || game) ReleaseHidden();
        UpdateDebug();
    }

    /// <summary>Live pen data costs the core a little: only stream it while someone is looking.</summary>
    private void UpdateDebug()
    {
        bool show = active && current >= 0 && !(Light && pages[current] is AreaPage);
        if (current >= 0) pages[current].Poll(active);
        if (!show) hzLabel.Text = "";
        _ = Core.I.SetDebug(Core.I.Connected && show && pages[current].Live);
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S)
        {
            e.Handled = true;
            await Core.I.Save();
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key >= Key.D1 && e.Key < Key.D1 + pages.Length)
        {
            e.Handled = true;
            SelectPage(e.Key - Key.D1);
        }
    }
}
