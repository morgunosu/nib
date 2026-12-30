using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Nib.Controls;

namespace Nib;

/// <summary>
/// The small window behind the tray icon (left or right click):
///
///   [nib] nib 0.6.8-beta 5b
///   core    running   pid 4312   10.6 MB
///   tablet  Wacom CTL-472
///   [ open nib   ]  settings, area, filters
///   [ close nib  ]  the core keeps the pen working
///   [ stop core  ]  the pen goes back to windows
///   [ close all  ]  stop the core and close nib
///
/// Sits right above the icon, closes on esc or when it loses focus.
/// </summary>
public sealed class TrayPopup : Window
{
    private readonly PixelPoint anchor;

    public TrayPopup(PixelPoint anchor)
    {
        this.anchor = anchor;
        Title = "nib";
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Ui.Bg1;
        FontFamily = Ui.Mono;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-32000, -32000);  // moved next to the icon once its size is known
        Content = Build();
        Opened += (_, _) =>
        {
            Place();
            Activate();
            outside.Start();
        };
        Deactivated += (_, _) => Close();
        Closed += (_, _) => outside.Stop();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        // a click anywhere else closes it, also when windows did not let it take the focus
        outside.Tick += (_, _) =>
        {
            if (!OperatingSystem.IsWindows()) return;
            if ((GetAsyncKeyState(0x01) & 0x8000) == 0 && (GetAsyncKeyState(0x02) & 0x8000) == 0) return;  // no button down
            if (!GetCursorPos(out var pt)) return;
            double k = DesktopScaling;
            var r = new PixelRect(Position, new PixelSize((int)(ClientSize.Width * k), (int)(ClientSize.Height * k)));
            if (!r.Contains(new PixelPoint(pt.X, pt.Y))) Close();
        };
    }

    private readonly Avalonia.Threading.DispatcherTimer outside = new() { Interval = TimeSpan.FromMilliseconds(120) };

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint pt);

    private Control Build()
    {
        var c = Core.I;
        var name = Ui.T("nib", null);
        name.FontWeight = FontWeight.Bold;
        name.Foreground = Ui.Strong;
        var head = Ui.Row(new LogoGlyph { Block = 1.5, VerticalAlignment = VerticalAlignment.Center }, name,
                          Ui.T($"{Version.Number} {Version.Codename}", "dim"));
        head.Spacing = 8;
        var header = new Border { Background = Ui.Bg2, Padding = new Thickness(12, 8), Child = head };

        var info = CoreHost.Info();
        var coreState = info is { } i
            ? Ui.T($"running   pid {i.Pid}   {i.PrivateMb:0.0} MB", null)
            : Ui.T(c.UserStopped ? "stopped" : "starting...", null);
        coreState.Foreground = info != null ? Ui.Acc : c.UserStopped ? Ui.Warn : Ui.Dim;
        var tablet = Ui.T(c.Tablet?.Name ?? (info == null ? "-" : "no tablet"), null);
        if (c.Tablet == null) tablet.Foreground = Ui.Dim;

        var status = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 4 };
        Cell(status, Ui.T("core", "dim"), 0, 0);
        Cell(status, coreState, 0, 1);
        Cell(status, Ui.T("tablet", "dim"), 1, 0);
        Cell(status, tablet, 1, 1);

        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*"), RowSpacing = 6, ColumnSpacing = 12, Margin = new Thickness(0, 12, 0, 0) };
        int row = 0;
        void Action(string text, string hint, Action act, string? cls = null)
        {
            actions.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var b = Ui.B(text, () =>
            {
                Close();
                act();
            }, cls);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            Cell(actions, b, row, 0);
            Cell(actions, Ui.T(hint, "dim"), row, 1);
            row++;
        }
        var app = App.Me;
        Action("open nib", "settings, area, filters", app.ShowMain, "primary");
        Action("close nib", "the core keeps the pen working", () => app.Quit(stopCore: false));
        if (info != null || !c.UserStopped)
            Action("stop core", "the pen goes back to windows", () => _ = c.StopCore(), "danger");
        else
            Action("start core", "nib drives the pen again", c.StartCore);
        Action("close all", "stop the core and close nib", () => app.Quit(stopCore: true));

        var body = Ui.Col(status, actions);
        body.Margin = new Thickness(12, 10, 12, 12);
        var root = new DockPanel { MinWidth = 380 };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(body);
        return root;
    }

    private static void Cell(Grid g, Control c, int row, int col)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, col);
        g.Children.Add(c);
    }

    /// <summary>Bottom-right corner on the icon, kept inside the work area (taskbar at any edge).</summary>
    private void Place()
    {
        var screen = Screens.ScreenFromPoint(anchor) ?? Screens.Primary;
        if (screen == null) return;
        var wa = screen.WorkingArea;
        int w = (int)Math.Ceiling(ClientSize.Width * screen.Scaling), h = (int)Math.Ceiling(ClientSize.Height * screen.Scaling);
        int x = Math.Clamp(anchor.X - w, wa.X, Math.Max(wa.X, wa.Right - w));
        int y = Math.Clamp(anchor.Y - h, wa.Y, Math.Max(wa.Y, wa.Bottom - h));
        Position = new PixelPoint(x, y);
    }
}
