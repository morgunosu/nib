using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Nib;

// Keep shared brushes alive: page controls, chart pens and templates can all
// retain references without rebuilding the page or losing an edit in progress.
internal static class Palette
{
    private static readonly List<(SolidColorBrush Brush, Color Dark, Color White)> brushes = [];
    internal static bool White { get; private set; }
    private static string FileName => Path.Combine(Program.SelfTest
        ? Environment.GetEnvironmentVariable("NIB_SNAP")!
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib"), "theme.conf");

    internal static IBrush Ink(string dark, string light, double opacity = 1)
    {
        var a = Color.Parse(dark);
        var b = Color.Parse(light);
        var brush = new SolidColorBrush(White ? b : a, opacity);
        brushes.Add((brush,a,b));
        return brush;
    }

    internal static void Initialize(Application app)
    {
        // Resolve deferred template brushes before registering the pair.
        foreach (var key in app.Resources.Keys.ToArray())
        {
            if (app.Resources[key] is not SolidColorBrush brush) continue;
            string? light = brush.Color.ToUInt32() switch
            {
                0xff000000 => "#ffffff",
                0xff0e0e0e => "#f3f7fe",
                0xff141414 => "#eaf2ff",
                0xff1c1c1c => "#e3edff",
                0xff303030 => "#c3d6f1",
                0xff3a3a3a => "#b6cff4",
                0xff4e4e4e => "#809ac2",
                0xff929292 => "#506788",
                0xffc6c6c6 => "#193456",
                0xffffffff => "#0a2043",
                0xff87d75f => "#115cd4",
                0xffa8e080 => "#0746aa",
                0xffd75f5f => "#b32b45",
                _ => null
            };
            if (light != null) brushes.Add((brush,brush.Color,Color.Parse(light)));
        }
        try { if (File.Exists(FileName) && File.ReadAllText(FileName).Trim()=="white") Apply(true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Apply(bool white)
    {
        White = white;
        foreach (var entry in brushes) entry.Brush.Color = white ? entry.White : entry.Dark;
        Application.Current!.RequestedThemeVariant = white ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    internal static void Toggle()
    {
        Apply(!White);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(FileName,White ? "white" : "dark");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Core.I.Say("theme changed for this session only · could not save theme.conf", Level.Warning);
        }
    }
}
