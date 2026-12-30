using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;

namespace Nib.Pages;

/// <summary>Presets are plain profile files in %APPDATA%\nib\presets\*.conf.</summary>
public sealed class PresetsPage : Section
{
    public override string Title => "presets";

    public static string Dir
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "presets");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    private static void WritePreset(string path, string text, bool overwrite)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            File.Move(tmp, path, overwrite);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    protected override Control Build()
    {
        var p = Core.I.Profile;
        var t = Core.I.Tablet;
        if (p == null || t == null) return NoTablet();
        var root = Ui.Col();

        // ---------------------------------------------------------- save
        root.Children.Add(Ui.H("save current as"));
        var name = new TextBox { Width = 260, PlaceholderText = "e.g. 65x36 hr" };
        void ChangeFile(Action action)
        {
            try { action(); Rebuild(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { Core.I.Say($"preset unchanged · {e.Message}", Level.Error); }
        }
        void SaveAs()
        {
            var n = (name.Text ?? "").Trim();
            if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            { Core.I.Say("choose a valid preset name", Level.Warning); return; }
            ChangeFile(() =>
            {
                var path = Path.Combine(Dir, n + ".conf");
                if (File.Exists(path)) { Core.I.Say("name in use · choose overwrite to replace", Level.Warning); return; }
                WritePreset(path, p.ToText(t.Name), false);
                Core.I.Say($"saved preset '{n}'");
            });
        }
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveAs(); };
        root.Children.Add(Ui.Row(name, Ui.B("save", SaveAs, "primary")));

        // ---------------------------------------------------------- list
        var files = Directory.GetFiles(Dir, "*.conf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        root.Children.Add(Ui.H($"presets  ({files.Count})"));
        if (files.Count == 0) root.Children.Add(Ui.T("nothing saved yet", "dim"));
        foreach (var file in files)
        {
            var n = Path.GetFileNameWithoutExtension(file);
            Profile preset;
            try { preset = Profile.Parse(File.ReadAllText(file), p, preset: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            { root.Children.Add(Ui.T($"{n} · unreadable preset", "dim")); continue; }
            var a = preset.Tablet;
            var filters = new[]
            {
                preset.UseCursorPos ? "setcursorpos" : null,
                preset.QuietOn ? (preset.QuietAuto ? "quiet auto" : "quiet") : null, preset.AntichatterOn ? "antichatter" : null, preset.SmoothOn ? "smooth" : null,
                preset.RadialOn ? "radial" : null, preset.RfOn ? "radial follow" : null,
                preset.DcOn ? $"devocub {preset.DcHz:0} Hz" : null, preset.RsOn && !preset.DcOn ? $"resample {preset.RsHz:0} Hz{(preset.RsImmediate ? " immediate" : "")}" : null,
            }.Where(x => x != null).ToList();
            var summary = $"{a.W:0.#} x {a.H:0.#} mm @ {a.X:0.#},{a.Y:0.#}" + (a.Rot != 0 ? $" {a.Rot:0}°" : "") +
                          (filters.Count > 0 ? "  + " + string.Join(", ", filters) : "");

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*,auto"), ColumnSpacing = 10 };
            row.Children.Add(Ui.T(n));
            var s = Ui.T(summary, "dim");
            Grid.SetColumn(s, 1);
            row.Children.Add(s);
            var buttons = Ui.Row(
                Ui.B("load", () => { Core.I.Use(preset); Core.I.Say($"loaded '{n}' (not saved as the tablet profile yet)"); }, "primary"),
                Ui.B("overwrite", () => ChangeFile(() => { WritePreset(file, p.ToText(t.Name), true); Core.I.Say($"overwrote '{n}'"); })),
                Ui.B("delete", () => ChangeFile(() => { File.Delete(file); Core.I.Say($"deleted '{n}'"); }), "danger"));
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);
            root.Children.Add(Ui.Panel(row, 8));
        }
        root.Children.Add(Ui.Row(
            Ui.B("open folder", () => Process.Start(new ProcessStartInfo(Dir) { UseShellExecute = true })),
            Ui.B("refresh", Rebuild)));

        // ---------------------------------------------------------- quick setup
        root.Children.Add(Ui.H("quick setup"));
        var otd = OtdImport.Find(t.Name, p);
        if (otd != null)
            root.Children.Add(Ui.Row(Ui.B("import from OpenTabletDriver", () =>
            {
                Core.I.Use(otd.Profile);
                Core.I.Say(otd.NotImported.Count == 0 ? "imported from OpenTabletDriver" : "imported; skipped: " + string.Join(", ", otd.NotImported),
                    otd.NotImported.Count == 0 ? Level.Info : Level.Warning);
            }), Ui.T(otd.Summary, "dim")));
        root.Children.Add(Ui.Row(Ui.B("osu defaults", () => Core.I.Use(OsuDefaults(p, t))),
            Ui.T("whole desktop, full tablet width at screen ratio, centered, tip = left click, no filters", "dim")));
        return Ui.Scroll(root);
    }

    public static Profile OsuDefaults(Profile basis, TabletInfo t)
    {
        var p = basis.Clone();
        var s = Core.I.Screen;
        p.Display = new Area { W = s.W, H = s.H, X = s.W / 2.0, Y = s.H / 2.0 };
        double w = t.WidthMm, h = w * s.H / Math.Max(1, s.W);
        if (h > t.HeightMm) { h = t.HeightMm; w = h * s.W / Math.Max(1, s.H); }
        p.Tablet = new Area { W = w, H = h, X = t.WidthMm / 2, Y = t.HeightMm / 2, Rot = basis.Tablet.Rot };
        p.Clip = true;
        p.Limit = false;
        p.Lock = true;
        p.Tip = "mouse left";
        p.QuietOn = p.AntichatterOn = p.SmoothOn = p.RadialOn = p.RfOn = p.DcOn = p.RsOn = false;  // raw pen
        return p;
    }
}
