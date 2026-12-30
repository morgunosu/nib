using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Nib
{
    /// <summary>Tiny control factory so pages read top to bottom.</summary>
    public static class Ui
    {
        public static readonly IBrush Strong = Palette.Ink("#ffffff","#0a2043");
        public static readonly IBrush Bg = Palette.Ink("#000000","#ffffff");
        public static readonly IBrush Bg1 = Palette.Ink("#0e0e0e","#f3f7fe");
        public static readonly IBrush Bg2 = Palette.Ink("#1c1c1c","#e3edff");
        public static readonly IBrush Line = Palette.Ink("#303030","#c3d6f1");
        public static readonly IBrush Fg = Palette.Ink("#c6c6c6","#193456");
        public static readonly IBrush Dim = Palette.Ink("#929292","#506788");
        public static readonly IBrush Acc = Palette.Ink("#87d75f","#115cd4");
        public static readonly IBrush Warn = Palette.Ink("#d7af5f","#975300");
        public static readonly IBrush Err = Palette.Ink("#d75f5f","#b32b45");
        public static readonly IBrush Blue = Palette.Ink("#5f87d7","#4350ae");

        public static FontFamily Mono => (FontFamily)Avalonia.Application.Current!.Resources["Mono"]!;

        public static TextBlock T(string text, string? cls = null)
        {
            var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            if (cls != null)
                foreach (var c in cls.Split(' ')) t.Classes.Add(c);
            return t;
        }

        public static TextBlock H(string text) => T(text, "h");

        public static Button B(string text, Action onClick, string? cls = null)
        {
            var b = new Button { Content = text };
            if (cls != null)
                foreach (var c in cls.Split(' ')) b.Classes.Add(c);
            b.Click += (_, _) => onClick();
            return b;
        }

        public static StackPanel Row(params Control[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            p.Children.AddRange(children);
            return p;
        }

        public static StackPanel Col(params Control[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6 };
            p.Children.AddRange(children);
            return p;
        }

        /// <summary>label column of fixed width, then the control.</summary>
        public static Control Field(string label, Control control, double labelWidth = 150)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions($"{labelWidth.ToString(CultureInfo.InvariantCulture)},*") };
            var l = T(label, "dim");
            g.Children.Add(l);
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }

        public static Border Panel(Control child, double pad = 14) => new()
        {
            Background = Bg1,
            Padding = new Thickness(pad),
            Child = child,
        };

        public static ScrollViewer Scroll(Control child) => new()
        {
            Content = child,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        /// <summary>
        /// Numeric text field. Commits on enter / focus loss, mouse wheel nudges by <paramref name="step"/>.
        /// Returns a refresh action so pages can re-read the model.
        /// </summary>
        public static TextBox Num(Func<double> get, Action<double> set, double step = 1, string format = "0.##", double width = 90)
        {
            var box = new TextBox { Width = width, HorizontalContentAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            void Load() => box.Text = get().ToString(format, CultureInfo.InvariantCulture);
            void Commit()
            {
                var s = (box.Text ?? "").Replace(',', '.');
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && Math.Abs(v - get()) > 1e-6)
                    set(v);
                Load();
            }
            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
                if (e.Key == Key.Up) { set(get() + step); Load(); e.Handled = true; }
                if (e.Key == Key.Down) { set(get() - step); Load(); e.Handled = true; }
            };
            box.PointerWheelChanged += (_, e) =>
            {
                if (!box.IsFocused) return;
                set(get() + Math.Sign(e.Delta.Y) * step);
                Load();
                e.Handled = true;
            };
            box.Tag = (Action)Load;
            Load();
            return box;
        }

        // Handle the wheel before a surrounding scroll viewer. Fractional deltas
        // from a touchpad accumulate on this slider only.
        internal static Slider Scrub(double min, double max, double value, double step = 1,
            bool discrete = false, Action<int>? frames = null)
        {
            var slider = new Slider
            {
                Minimum = min, Maximum = max, Value = value, MinHeight = 44,
                SmallChange = step, LargeChange = step * 10,
                TickFrequency = step, IsSnapToTickEnabled = discrete, IsEnabled = max > min
            };
            double carry = 0;
            slider.PointerExited += (_, _) => carry = 0;
            slider.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
            {
                double delta = e.Delta.Y;
                if (delta == 0 || !double.IsFinite(delta) || !slider.IsEffectivelyEnabled) return;
                e.Handled = true;
                if (Math.Sign(delta) != Math.Sign(carry)) carry = 0;
                carry += Math.Clamp(delta, -32, 32);
                int ticks = (int)Math.Truncate(carry);
                carry -= ticks;
                if (ticks == 0) return;
                if (frames != null)
                {
                    frames(ticks);
                    return;
                }
                slider.Value = Math.Clamp(slider.Value + step * ticks, slider.Minimum, slider.Maximum);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            return slider;
        }

        public static void Reload(TextBox numBox) => (numBox.Tag as Action)?.Invoke();

        public static CheckBox Check(string text, Func<bool> get, Action<bool> set)
        {
            var c = new CheckBox { Content = text, IsChecked = get() };
            c.IsCheckedChanged += (_, _) =>
            {
                var v = c.IsChecked == true;
                if (v != get()) set(v);
            };
            return c;
        }

        public static ComboBox Combo<T>(IEnumerable<T> items, T? selected, Action<T?> onChange, double width = 260)
        {
            var c = new ComboBox { ItemsSource = items, SelectedItem = selected, Width = width };
            c.SelectionChanged += (_, _) => onChange((T?)c.SelectedItem);
            return c;
        }

        /// <summary>A pseudo-tab bar of flat buttons; the active one is inverted.</summary>
        public static StackPanel Tabs(IReadOnlyList<string> names, Action<int> onSelect, out Action<int> setActive)
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            var buttons = new List<Button>();
            for (int i = 0; i < names.Count; i++)
            {
                int idx = i;
                var b = B(names[i], () => onSelect(idx), "tab");
                buttons.Add(b);
                bar.Children.Add(b);
            }
            setActive = idx =>
            {
                for (int i = 0; i < buttons.Count; i++)
                    buttons[i].Classes.Set("on", i == idx);
            };
            return bar;
        }
    }
}
