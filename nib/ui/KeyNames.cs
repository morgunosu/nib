using Avalonia.Input;

namespace Nib;

/// <summary>Key names understood by nib core (core/rust/keys.rs). Keep both lists in sync.</summary>
public static class KeyNames
{
    public static readonly string[] All =
    [
        .. Enumerable.Range('A', 26).Select(c => ((char)c).ToString()),
        .. Enumerable.Range(0, 10).Select(d => d.ToString()),
        .. Enumerable.Range(1, 24).Select(f => "F" + f),
        "Space", "Enter", "Escape", "Tab", "Backspace", "Insert", "Delete", "Home", "End", "PageUp", "PageDown",
        "Up", "Down", "Left", "Right", "LShift", "RShift", "LCtrl", "RCtrl", "LAlt", "RAlt", "LWin", "RWin", "Menu",
        "CapsLock", "ScrollLock", "NumLock", "PrintScreen", "Pause",
        "Minus", "Equal", "LBracket", "RBracket", "Backslash", "Semicolon", "Quote", "Comma", "Period", "Slash", "Grave",
        .. Enumerable.Range(0, 10).Select(d => "Num" + d),
        "NumMul", "NumAdd", "NumSub", "NumDecimal", "NumDiv",
        "VolumeMute", "VolumeDown", "VolumeUp", "MediaNext", "MediaPrev", "MediaStop", "MediaPlay",
    ];

    public static string? Canonical(string name) =>
        All.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static readonly Dictionary<Key, string> Map = new()
    {
        [Key.Space] = "Space", [Key.Enter] = "Enter", [Key.Escape] = "Escape", [Key.Tab] = "Tab",
        [Key.Back] = "Backspace", [Key.Insert] = "Insert", [Key.Delete] = "Delete", [Key.Home] = "Home",
        [Key.End] = "End", [Key.PageUp] = "PageUp", [Key.PageDown] = "PageDown",
        [Key.Up] = "Up", [Key.Down] = "Down", [Key.Left] = "Left", [Key.Right] = "Right",
        [Key.LeftShift] = "LShift", [Key.RightShift] = "RShift", [Key.LeftCtrl] = "LCtrl", [Key.RightCtrl] = "RCtrl",
        [Key.LeftAlt] = "LAlt", [Key.RightAlt] = "RAlt", [Key.LWin] = "LWin", [Key.RWin] = "RWin", [Key.Apps] = "Menu",
        [Key.CapsLock] = "CapsLock", [Key.Scroll] = "ScrollLock", [Key.NumLock] = "NumLock",
        [Key.PrintScreen] = "PrintScreen", [Key.Pause] = "Pause",
        [Key.OemMinus] = "Minus", [Key.OemPlus] = "Equal", [Key.OemOpenBrackets] = "LBracket",
        [Key.OemCloseBrackets] = "RBracket", [Key.OemPipe] = "Backslash", [Key.OemBackslash] = "Backslash",
        [Key.OemSemicolon] = "Semicolon", [Key.OemQuotes] = "Quote", [Key.OemComma] = "Comma",
        [Key.OemPeriod] = "Period", [Key.OemQuestion] = "Slash", [Key.OemTilde] = "Grave",
        [Key.Multiply] = "NumMul", [Key.Add] = "NumAdd", [Key.Subtract] = "NumSub", [Key.Decimal] = "NumDecimal",
        [Key.Divide] = "NumDiv", [Key.VolumeMute] = "VolumeMute", [Key.VolumeDown] = "VolumeDown",
        [Key.VolumeUp] = "VolumeUp", [Key.MediaNextTrack] = "MediaNext", [Key.MediaPreviousTrack] = "MediaPrev",
        [Key.MediaStop] = "MediaStop", [Key.MediaPlayPause] = "MediaPlay",
    };

    public static string? FromAvalonia(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return ((char)('A' + (key - Key.A))).ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + (key - Key.NumPad0);
        if (key >= Key.F1 && key <= Key.F24) return "F" + (key - Key.F1 + 1);
        return Map.GetValueOrDefault(key);
    }

    public static bool IsModifier(Key key) =>
        key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    /// <summary>"LCtrl+Z" for ctrl held while pressing Z.</summary>
    public static string WithModifiers(KeyModifiers mods, string key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(KeyModifiers.Control) && !key.EndsWith("Ctrl")) parts.Add("LCtrl");
        if (mods.HasFlag(KeyModifiers.Alt) && !key.EndsWith("Alt")) parts.Add("LAlt");
        if (mods.HasFlag(KeyModifiers.Shift) && !key.EndsWith("Shift")) parts.Add("LShift");
        parts.Add(key);
        return string.Join('+', parts.Take(4));
    }
}
