using Avalonia.Controls;
using Nib.Controls;

namespace Nib.Pages;

/// <summary>Pen tip, eraser, barrel buttons and tablet keys, with live pressure and button lights.</summary>
public sealed class ButtonsPage : Section
{
    public override string Title => "buttons";
    public override bool Live => true;

    private ProgressBar? pressure;
    private TextBlock? pressureText;
    private readonly List<TextBlock> penLeds = [];
    private readonly List<TextBlock> auxLeds = [];
    private TabletInfo? tablet;
    private (int Pressure, int Buttons, uint Aux, double Threshold)? lastIndicators;

    protected override Control Build()
    {
        var p = Core.I.Profile;
        tablet = Core.I.Tablet;
        penLeds.Clear();
        auxLeds.Clear();
        pressure = null;
        lastIndicators = null;
        if (p == null || tablet == null) return NoTablet();
        var t = tablet;
        var root = Ui.Col();

        root.Children.Add(Ui.H("pen tip"));
        root.Children.Add(new BindingEditor("tip", () => p.Tip, v => p.Tip = v));
        TextBox thr = null!;
        var slider = Ui.Scrub(0, 100, p.TipThreshold, 0.1, discrete:true);
        slider.Width = 300;
        thr = Ui.Num(() => p.TipThreshold, v => { p.TipThreshold = Math.Clamp(v, 0, 100); slider.Value = p.TipThreshold; Core.I.Changed(); }, 1, "0.#", 70);
        slider.ValueChanged += (_, e) =>
        {
            if (Math.Abs(e.NewValue - p.TipThreshold) < 0.05) return;
            p.TipThreshold = Math.Round(e.NewValue, 1);
            Ui.Reload(thr);
            Core.I.Changed();
        };
        root.Children.Add(Ui.Field("press at", Ui.Row(slider, thr, Ui.T("% of pressure", "dim"))));
        pressure = new ProgressBar { Minimum = 0, Maximum = 100, Width = 300, Height = 10, Foreground = Ui.Acc, Background = Ui.Bg2 };
        pressureText = Ui.T("  0.0 %", "dim");
        root.Children.Add(Ui.Field("live pressure", Ui.Row(pressure, pressureText)));

        root.Children.Add(Ui.H($"pen buttons  ({t.PenButtons})"));
        for (int i = 0; i < Math.Min(t.PenButtons, p.Pen.Length); i++)
        {
            int idx = i;
            var led = Led();
            penLeds.Add(led);
            root.Children.Add(Ui.Row(led, new BindingEditor($"button {i + 1}", () => p.Pen[idx], v => p.Pen[idx] = v)));
        }
        if (t.PenButtons == 0) root.Children.Add(Ui.T("this pen has no side buttons", "dim"));

        root.Children.Add(Ui.H("eraser end"));
        root.Children.Add(new BindingEditor("eraser", () => p.Eraser, v => p.Eraser = v));

        root.Children.Add(Ui.H($"tablet keys  ({t.AuxButtons})"));
        if (t.AuxButtons == 0)
            root.Children.Add(Ui.T("this tablet has no express keys.", "dim"));
        else
        {
            root.Children.Add(Ui.T("press a key on the tablet: its light shows which number it is.", "dim"));
            for (int i = 0; i < Math.Min(t.AuxButtons, p.Aux.Length); i++)
            {
                int idx = i;
                var led = Led();
                auxLeds.Add(led);
                root.Children.Add(Ui.Row(led, new BindingEditor($"key {i + 1}", () => p.Aux[idx], v => p.Aux[idx] = v)));
            }
        }

        root.Children.Add(Ui.T("osu: tip = left click, or set the tip to none and click with z/x on the keyboard.", "dim"));
        return Ui.Scroll(root);
    }

    private static TextBlock Led()
    {
        var led = Ui.T("  ", null);
        led.Background = Ui.Bg2;
        led.Width = 14;
        return led;
    }

    public override void OnPen(PenInfo pen)
    {
        if (pressure == null || tablet == null) return;
        var threshold = Core.I.Profile?.TipThreshold ?? 1;
        var value = pen.InRange ? pen.Pressure : 0;
        var buttons = pen.InRange ? pen.Buttons : 0;
        var indicators = (value, buttons, pen.Aux, threshold);
        if (lastIndicators == indicators) return;
        lastIndicators = indicators;
        var pct = value / Math.Max(1, tablet.MaxPressure) * 100;
        pressure.Value = pct;
        pressureText!.Text = $"{pct,5:0.0} %";
        pressureText.Foreground = pct > threshold ? Ui.Acc : Ui.Dim;
        for (int i = 0; i < penLeds.Count; i++)
            penLeds[i].Background = ((buttons >> i) & 1) == 1 ? Ui.Acc : Ui.Bg2;
        for (int i = 0; i < auxLeds.Count; i++)
            auxLeds[i].Background = ((pen.Aux >> i) & 1) == 1 ? Ui.Acc : Ui.Bg2;
    }
}
