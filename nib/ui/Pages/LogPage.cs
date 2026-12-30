using Avalonia.Controls;
using Avalonia.Media;

namespace Nib.Pages;

/// <summary>The core's log, as sent over the pipe. The same text is in %LOCALAPPDATA%\nib\core.log.</summary>
public sealed class LogPage : Section
{
    private const int Max = 600;
    private StackPanel? list;
    private ScrollViewer? scroll;
    private readonly Action<string> onLine;
    private int skip;  // "clear" hides what came before

    public override string Title => "log";

    public LogPage()
    {
        onLine = l =>
        {
            if (!Visible || list == null) return;
            list.Children.Add(Line(l));
            if (list.Children.Count > Max) list.Children.RemoveAt(0);
            scroll?.ScrollToEnd();
        };
        Core.I.Log += onLine;
    }

    public override void ReleaseHidden()
    {
        if (Visible) return;
        list = null;
        scroll = null;
        base.ReleaseHidden();
    }

    public override void Detach()
    {
        base.Detach();
        Core.I.Log -= onLine;
    }

    protected override Control Build()
    {
        list = new StackPanel();
        var lines = Core.I.LogLines;
        skip = Math.Min(skip, lines.Count);
        foreach (var l in lines.Skip(skip)) list.Children.Add(Line(l));
        scroll = new ScrollViewer { Content = list };
        scroll.ScrollToEnd();
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nib", "core.log");
        var top = Ui.Row(Ui.B("clear", () => { skip = Core.I.LogLines.Count; Rebuild(); }),
            SupportReport.ExportButton(message => Core.I.Say(message)), Ui.T(path, "dim"));
        top.Margin = new Avalonia.Thickness(0, 0, 0, 10);
        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        dock.Children.Add(scroll);
        return dock;
    }

    private static SelectableTextBlock Line(string l) => new()
    {
        Text = l,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = Ui.Mono,
        FontSize = 12,
        Foreground = l.Contains(" err ") ? Ui.Err : l.Contains(" wrn ") ? Ui.Warn : l.Contains(" dbg ") ? Ui.Dim : Ui.Fg,
    };
}
