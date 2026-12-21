using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Nib.Controls;

/// <summary>
/// One button slot: [label] [none | mouse | key] [value].
/// "press key" captures the next key, with ctrl/alt/shift held it becomes a combo (LCtrl+Z).
/// </summary>
public sealed class BindingEditor : Grid
{
    private static readonly string[] Kinds = ["none", "mouse", "key"];
    private readonly Func<string> get;
    private readonly Action<string> set;
    private readonly ContentControl valueHost = new() { VerticalAlignment = VerticalAlignment.Center };

    public BindingEditor(string label, Func<string> get, Action<string> set)
    {
        this.get = get;
        this.set = set;
        ColumnDefinitions = new ColumnDefinitions("150,130,*");
        ColumnSpacing = 8;

        var kind = new ComboBox { ItemsSource = Kinds, SelectedItem = Act.Kind(get()), Width = 130 };
        kind.SelectionChanged += (_, _) =>
        {
            var k = kind.SelectedItem as string ?? "none";
            if (k == Act.Kind(this.get())) return;
            Commit(k switch { "mouse" => "mouse left", "key" => "key Z", _ => "none" });
            BuildValue();
        };

        Children.Add(Ui.T(label, "dim"));
        SetColumn(kind, 1);
        Children.Add(kind);
        SetColumn(valueHost, 2);
        Children.Add(valueHost);
        BuildValue();
    }

    private void Commit(string value)
    {
        value = Act.Normalize(value);
        if (value == get()) return;
        set(value);
        Core.I.Changed();
    }

    private void BuildValue()
    {
        var b = get();
        switch (Act.Kind(b))
        {
            case "mouse":
                valueHost.Content = Ui.Combo(Act.MouseButtons, Act.Value(b), v => Commit("mouse " + v), 130);
                break;
            case "key":
                valueHost.Content = KeyEditor(Act.Value(b));
                break;
            default:
                valueHost.Content = null;
                break;
        }
    }

    private StackPanel KeyEditor(string current)
    {
        var box = new TextBox { Text = current, Width = 170, PlaceholderText = "Z or LCtrl+Z" };
        box.LostFocus += (_, _) =>
        {
            Commit("key " + (box.Text ?? "").Trim());
            box.Text = Act.Value(get());
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Commit("key " + (box.Text ?? "").Trim());
            box.Text = Act.Value(get());
        };

        const string idle = "press key", waiting = "[ waiting ]";
        var capture = new Button { Content = idle };
        capture.Click += (_, _) => capture.Content = waiting;
        capture.LostFocus += (_, _) => capture.Content = idle;
        capture.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (capture.Content as string != waiting) return;
            e.Handled = true;
            if (e.Key == Key.Escape) { capture.Content = idle; return; }
            if (KeyNames.IsModifier(e.Key)) return;  // wait for the real key; a lone modifier can be typed in the box
            var name = KeyNames.FromAvalonia(e.Key);
            if (name == null) { capture.Content = $"? {e.Key}"; return; }
            var combo = KeyNames.WithModifiers(e.KeyModifiers, name);
            Commit("key " + combo);
            box.Text = Act.Value(get());
            capture.Content = idle;
        }, RoutingStrategies.Tunnel);

        return Ui.Row(box, capture);
    }
}
