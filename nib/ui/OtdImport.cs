using System.Text.Json;

namespace Nib;

/// <summary>
/// One-click move from OpenTabletDriver: reads its settings.json and converts the profile of the same tablet
/// (area, rotation, clipping, tip threshold, tip / pen / tablet-key bindings). The filter plugins nib carries a port
/// of (AbstractQbit's Radial Follow, Devocub's antichatter) come over with their exact settings; the rest are listed.
/// </summary>
public static class OtdImport
{
    public sealed record Result(Profile Profile, string Summary, List<string> NotImported);

    public static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTabletDriver", "settings.json");

    public static Result? Find(string tabletName, Profile basis)
    {
        if (!File.Exists(SettingsPath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            var prof = doc.RootElement.GetProperty("Profiles").EnumerateArray()
                .FirstOrDefault(p => p.GetProperty("Tablet").GetString() == tabletName);
            if (prof.ValueKind != JsonValueKind.Object) return null;
            return Convert(prof, basis);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Result Convert(JsonElement prof, Profile basis)
    {
        var p = basis.Clone();
        var skipped = new List<string>();

        var mode = prof.GetProperty("OutputMode").GetProperty("Path").GetString() ?? "";
        if (!mode.EndsWith(".AbsoluteMode")) skipped.Add($"output mode {mode.Split('.').Last()} (nib is absolute only)");

        if (prof.TryGetProperty("AbsoluteModeSettings", out var abs) && abs.ValueKind == JsonValueKind.Object)
        {
            var d = abs.GetProperty("Display");
            var t = abs.GetProperty("Tablet");
            p.Display = new Area { W = F(d, "Width"), H = F(d, "Height"), X = F(d, "X"), Y = F(d, "Y") };
            p.Tablet = new Area { W = F(t, "Width"), H = F(t, "Height"), X = F(t, "X"), Y = F(t, "Y"), Rot = F(t, "Rotation") };
            p.Clip = abs.GetProperty("EnableClipping").GetBoolean();
            p.Limit = abs.GetProperty("EnableAreaLimiting").GetBoolean();
            p.Lock = abs.GetProperty("LockAspectRatio").GetBoolean();
        }

        var b = prof.GetProperty("Bindings");
        p.TipThreshold = F(b, "TipActivationThreshold");
        p.Tip = Binding(b.GetProperty("TipButton"), "tip", skipped);
        if (b.TryGetProperty("EraserButton", out var er)) p.Eraser = Binding(er, "eraser", skipped);
        var pens = b.GetProperty("PenButtons").EnumerateArray().ToList();
        for (int i = 0; i < Math.Min(pens.Count, p.Pen.Length); i++) p.Pen[i] = Binding(pens[i], $"pen button {i + 1}", skipped);
        var aux = b.GetProperty("AuxButtons").EnumerateArray().ToList();
        for (int i = 0; i < Math.Min(aux.Count, p.Aux.Length); i++) p.Aux[i] = Binding(aux[i], $"tablet key {i + 1}", skipped);

        var imported = new List<string>();
        foreach (var f in prof.GetProperty("Filters").EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.Object || !f.GetProperty("Enable").GetBoolean()) continue;
            var path = f.GetProperty("Path").GetString() ?? "";
            var kind = path.Split('.').Last();
            switch (path)
            {
                case "RadialFollow.RadialFollowSmoothingTabletSpace":
                case "RadialFollow.RadialFollowSmoothingScreenSpace":
                {
                    // the screen-space version counts its radii in pixels: to mm through the imported area
                    bool px = path.EndsWith("ScreenSpace", StringComparison.Ordinal);
                    double k = px && p.Display.W > 0 ? p.Tablet.W / p.Display.W : 1;
                    p.RfOn = true;
                    p.RfOuter = Num(f, "OuterRadius", px ? 5 : 1) * k;
                    p.RfInner = Num(f, "InnerRadius", 0) * k;
                    p.RfSmoothing = Num(f, "SmoothingCoefficient", 0.95);
                    p.RfKnee = Num(f, "SoftKneeScale", 1);
                    p.RfLeak = Num(f, "SmoothingLeakCoefficient", 0);
                    imported.Add(px ? "radial follow (screen px -> mm)" : "radial follow");
                    break;
                }
                case "TabletDriverFilters.Devocub.Antichatter":
                    p.DcOn = true;
                    p.RsOn = false;
                    p.DcLatency = Num(f, "Latency", 2);
                    p.DcHz = Math.Clamp(Num(f, "Frequency", 1000), 50, 2000);
                    p.DcStrength = Num(f, "AntichatterStrength", 3);
                    p.DcMultiplier = Num(f, "AntichatterMultiplier", 1);
                    p.DcOffsetX = Num(f, "AntichatterOffsetX", 0);
                    p.DcOffsetY = Num(f, "AntichatterOffsetY", 1);
                    p.DcPredict = Setting(f, "PredictionEnabled").Equals("true", StringComparison.OrdinalIgnoreCase);
                    p.DcPStrength = Num(f, "PredictionStrength", 1.1);
                    p.DcPSharpness = Num(f, "PredictionSharpness", 1);
                    p.DcPOffsetX = Num(f, "PredictionOffsetX", 3);
                    p.DcPOffsetY = Num(f, "PredictionOffsetY", 0.3);
                    imported.Add($"devocub antichatter at {p.DcHz:0} Hz");
                    break;
                default:
                    skipped.Add($"filter {kind} (no port in nib, see the filters page)");
                    break;
            }
        }

        var summary = $"{p.Tablet.W:0.##} x {p.Tablet.H:0.##} mm" + (p.Tablet.Rot != 0 ? $", {p.Tablet.Rot:0}°" : "") +
                      $" -> {p.Display.W:0}x{p.Display.H:0} px, tip: {p.Tip}" + (imported.Count > 0 ? ", " + string.Join(", ", imported) : "");
        return new Result(p, summary, skipped);
    }

    private static double F(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    /// <summary>A plugin setting as a number; missing (never changed in OTD) = the plugin's default.</summary>
    private static double Num(JsonElement store, string property, double fallback) =>
        double.TryParse(Setting(store, property), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v : fallback;

    private static string Setting(JsonElement store, string property) =>
        store.TryGetProperty("Settings", out var settings) && settings.ValueKind == JsonValueKind.Array
            ? settings.EnumerateArray()
                      .Where(s => s.ValueKind == JsonValueKind.Object && s.TryGetProperty("Property", out var n) && n.GetString() == property)
                      .Select(s => s.TryGetProperty("Value", out var v) ? v.ToString() : "").FirstOrDefault() ?? ""
            : "";

    private static string Binding(JsonElement store, string what, List<string> skipped)
    {
        if (store.ValueKind != JsonValueKind.Object) return "none";
        var path = store.GetProperty("Path").GetString() ?? "";
        var kind = path.Split('.').Last();
        switch (kind)
        {
            case "AdaptiveBinding":
                // what OTD's adaptive binding does in plain absolute mode
                return Setting(store, "Binding") switch
                {
                    "Tip" or "Eraser" => "mouse left",
                    "Button 1" => "mouse right",
                    "Button 2" => "mouse middle",
                    _ => "none",
                };
            case "MouseBinding":
                return Setting(store, "Button").ToLowerInvariant() switch
                {
                    "left" => "mouse left",
                    "right" => "mouse right",
                    "middle" => "mouse middle",
                    "backward" => "mouse x1",
                    "forward" => "mouse x2",
                    _ => "none",
                };
            case "KeyBinding":
            case "MultiKeyBinding":
                var keys = Setting(store, kind == "KeyBinding" ? "Key" : "Keys").Split('+').Select(EtoKey).ToList();
                if (keys.Count > 0 && keys.All(k => k != null)) return "key " + string.Join('+', keys);
                break;
        }
        skipped.Add($"{what}: {kind}");
        return "none";
    }

    /// <summary>OTD stores Eto key names.</summary>
    private static string? EtoKey(string eto) => eto.Trim() switch
    {
        var d when d.Length == 2 && d[0] == 'D' && char.IsDigit(d[1]) => d[1].ToString(),
        var k when k.StartsWith("Keypad") && k.Length == 7 && char.IsDigit(k[6]) => "Num" + k[6],
        "LeftShift" or "Shift" => "LShift",
        "RightShift" => "RShift",
        "LeftControl" or "Control" => "LCtrl",
        "RightControl" => "RCtrl",
        "LeftAlt" or "Alt" => "LAlt",
        "RightAlt" => "RAlt",
        "LeftApplication" or "Application" => "LWin",
        "RightApplication" => "RWin",
        "LeftBracket" => "LBracket",
        "RightBracket" => "RBracket",
        "ForwardSlash" => "Slash",
        "Plus" => "Equal",
        "NumberLock" => "NumLock",
        "ContextMenu" => "Menu",
        "Multiply" => "NumMul",
        "Add" => "NumAdd",
        "Subtract" => "NumSub",
        "Divide" => "NumDiv",
        "Decimal" => "NumDecimal",
        var other => KeyNames.Canonical(other),
    };
}
