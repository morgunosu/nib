using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace Nib;

internal sealed class AboutWindow : Window
{
    private const string Discord = ".morgun.";
    private const string Profile = "https://osu.ppy.sh/users/13017880";
    private readonly TextBlock feedback = Ui.T("", "dim");

    public AboutWindow(Window owner)
    {
        Title = "about nib";
        Icon = owner.Icon;
        Width = 580;
        Height = 646;
        MinWidth = 560;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.Bg;
        FontFamily = Ui.Mono;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var version = $"{Version.Number} {Version.Codename}";
        var name = Ui.T("nib", "big");
        name.Foreground = Ui.Acc;
        var profile = Ui.B("osu! profile", () => Open(Profile));
        ToolTip.SetTip(profile, Profile);
        var author = Ui.Col(
            Ui.Row(name, Ui.T(version, "dim")),
            Ui.T(OperatingSystem.IsLinux() ? "tablet driver for osu! on linux" : "tablet driver for osu! on windows"),
            Ui.Row(Ui.H("created by morgun"), profile));
        var support = Ui.Panel(Ui.Col(
            Ui.H("report a bug"),
            Ui.Row(Ui.T($"discord   {Discord}"), Ui.B("copy username", () => Copy(Discord, "discord username copied"), "primary")),
            Ui.T("send the steps, expected result and what happened.", "dim"),
            Ui.Row(Ui.B("copy bug template", () => Copy(
                $"nib {version}\ntablet: {Core.I.Tablet?.Name ?? "unknown"}\nosu! version: \nsteps: \nexpected: \nactual: ",
                "template copied · paste it into discord")),
                SupportReport.ExportButton(message => feedback.Text = message)),
            Ui.T("local zip · driver logs, errors, tablet, area and filters", "dim")));

        var credits = Ui.Col(Ui.H("licenses & credits"),
            Ui.Field("nib", Ui.T("gpl-3.0-only")),
            Ui.Field("opentabletdriver", Ui.T("tablet data and parsers · lgpl-3.0-or-later")),
            Ui.Field("abstractqbit", Ui.T("radial follow · mpl-2.0")),
            Ui.Field("devocub", Ui.T("antichatter · gpl-3.0-only")),
            Ui.Field("typeface", Ui.T("dejavu sans mono")));
        var docs = Ui.Row(Ui.B("read gpl", ShowLicense));
        foreach (var (file, label) in new[] { ("THIRD-PARTY.txt", "third-party notices"), (OperatingSystem.IsLinux() ? "source.tar.gz" : "nib-source.zip", "source archive") })
        {
            var path = Path.Combine(AppContext.BaseDirectory, file);
            if (File.Exists(path)) docs.Children.Add(Ui.B(label, () => Open(path)));
        }
        credits.Children.Add(docs);
        var body = Ui.Col(author, support, credits);
        body.Spacing = 16;
        body.Margin = new Thickness(20, 12, 20, 8);
        var close = Ui.B("close", Close);
        DockPanel.SetDock(close, Dock.Right);
        feedback.TextWrapping = TextWrapping.Wrap;
        var footer = new DockPanel { Margin = new Thickness(20, 6, 20, 14), Children = { close, feedback } };
        DockPanel.SetDock(footer, Dock.Bottom);
        Content = new DockPanel { Children = { footer, Ui.Scroll(body) } };
    }

    private async void Copy(string text, string message)
    {
        try
        {
            if (Clipboard == null) { feedback.Text = "clipboard unavailable"; return; }
            await Clipboard.SetTextAsync(text);
            feedback.Text = message;
        }
        catch (Exception) { feedback.Text = "could not copy · try again"; }
    }

    private void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { feedback.Text = "could not open " + (target == Profile ? Profile : Path.GetFileName(target)); }
    }

    private void ShowLicense()
    {
        using var reader = new StreamReader(typeof(AboutWindow).Assembly.GetManifestResourceStream("nib.LICENSE")!);
        var text = new SelectableTextBlock { Text = reader.ReadToEnd(), FontFamily = Ui.Mono,
            FontSize = 12, Foreground = Ui.Fg, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
        var window = new Window { Title = "nib · GNU GPL v3", Width = 650, Height = 500, Icon = Icon,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Ui.Bg, Content = Ui.Scroll(text) };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        _ = window.ShowDialog(this);
    }
}
