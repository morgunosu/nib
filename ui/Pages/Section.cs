using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Nib.Pages;

/// <summary>
/// A page rebuilds from the model whenever the core pushes a new profile or tablet.
/// Inside a page, controls edit <see cref="Core.Profile"/> directly and call <see cref="Core.Changed"/>.
/// </summary>
public abstract class Section : ContentControl
{
    public abstract string Title { get; }
    /// <summary>Needs live pen data from the core (only streamed while such a page is visible and focused).</summary>
    public virtual bool Live => false;
    public bool Visible { get; private set; }
    private bool stale = true;
    private readonly Action invalidate;

    protected Section()
    {
        Padding = new Thickness(18, 10, 18, 18);
        invalidate = () => { if (Visible) Rebuild(); else stale = true; };
        Core.I.ProfileReplaced += invalidate;
        Core.I.TabletChanged += invalidate;
        Core.I.ScreenChanged += invalidate;
    }

    /// <summary>The window closed (nib went to the tray): let go of the core client and stop timers.</summary>
    public virtual void Detach()
    {
        Visible = false;
        Core.I.ProfileReplaced -= invalidate;
        Core.I.TabletChanged -= invalidate;
        Core.I.ScreenChanged -= invalidate;
    }

    protected abstract Control Build();

    public void Rebuild()
    {
        stale = false;
        // a rebuild (a switch inside the page, a reverted profile, a finished test) keeps the scroll position
        var keep = (Content as ScrollViewer)?.Offset ?? default;
        try { Content = Build(); }
        catch (Exception e)
        {
            SupportReport.Error("page " + Title, e);
            Content = Ui.Col(Ui.T("page failed to build", "h"), Ui.T(e.ToString(), "dim"));
        }
        if (keep.Y <= 0 || Content is not ScrollViewer sv) return;
        // the new page has no size yet: put the offset back after its first layout pass
        int passes = 0;
        EventHandler? restore = null;
        restore = (_, _) =>
        {
            if (sv.Extent.Height <= 0 && ++passes < 5) return;
            sv.LayoutUpdated -= restore;
            sv.Offset = keep;  // the scroll viewer clamps it to the new height
        };
        sv.LayoutUpdated += restore;
    }

    public void Show()
    {
        Visible = true;
        if (stale) Rebuild();
    }

    public void Hide() { Visible = false; Poll(false); }
    public virtual void Poll(bool visible) { }
    public virtual void ReleaseHidden()
    {
        if (Visible) return;
        Content = null;
        stale = true;
    }

    public virtual void OnPen(PenInfo pen) { }
    public virtual void OnStats(StatsInfo stats) { }
    public virtual void OnNoise(NoiseInfo noise) { }
    public virtual void OnHeat(HeatInfo heat) { }

    protected static Control NoTablet()
    {
        var conflicts = Core.I.Conflicts;
        return new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 30, 0, 0),
            Children =
            {
                Ui.T(Core.I.Connected ? "no tablet." : Core.I.UserStopped ? "the core is stopped." : "starting the core...", "h"),
                Core.I.UserStopped
                    ? Ui.B("start core", Core.I.StartCore, "primary")
                    : Ui.B("detect", async () => await Core.I.Detect(), "primary"),
                Ui.T("plug the tablet in and close other tablet drivers (wacom / huion / xp-pen services, opentabletdriver).", "dim"),
                Ui.T(conflicts.Count > 0 ? "running now: " + string.Join(", ", conflicts) : "no other tablet driver is running.", conflicts.Count > 0 ? "h" : "dim"),
                Ui.T("nib knows the 364 tablets of opentabletdriver's list.", "dim"),
            },
        };
    }
}
