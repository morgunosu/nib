using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nib.Controls;

namespace Nib.Pages;

/// <summary>Setup names for the journal's profile hashes: area and filters, the screen part when not the whole desktop, a matching preset.</summary>
internal sealed class SetupNames(int screenW, int screenH)
{
    private readonly Dictionary<string, string?> byHash = [];
    private Dictionary<string, string>? presets;

    public string? OfHash(string hash)
    {
        if (!byHash.TryGetValue(hash, out var name))
        {
            name = ProfileJournal.ProfileText(hash) is { } text ? Of(Profile.Parse(text), text) : null;
            byHash[hash] = name;
        }
        return name;
    }

    public string Of(Profile p, string? text = null)
    {
        var name = ProfileJournal.Label(p);
        if (Math.Abs(p.Display.W - screenW) > 0.5 || Math.Abs(p.Display.H - screenH) > 0.5) name += ", " + ProfileJournal.ScreenLabel(p);
        if (Preset(ProfileJournal.AimText(text ?? p.ToText(""))) is { } preset) name += $" ({preset})";
        return name;
    }

    private string? Preset(string aimText)
    {
        if (presets == null)
        {
            presets = [];
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nib", "presets");
            try
            {
                if (Directory.Exists(dir))
                    foreach (var f in Directory.EnumerateFiles(dir, "*.conf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        presets.TryAdd(ProfileJournal.AimText(File.ReadAllText(f)), Path.GetFileNameWithoutExtension(f));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return presets.GetValueOrDefault(aimText);
    }
}
