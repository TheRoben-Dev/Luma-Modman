using Godot;
using Luma.App.Desktop;

namespace Luma.App.Ui;

public enum ToastKind
{
    Info,
    Success,
    Error,
}

/// <summary>
/// Stack of short, non-blocking notices. It covers the window but takes no input itself, so the app
/// stays usable while notices show: only the small cards react to the mouse (hover holds one, a click
/// dismisses it). Controller layout: centred above the hint bar. Desktop layout: bottom-right corner,
/// above the status bar. Newest at the bottom; the oldest go when more than <see cref="Max"/> pile up.
/// </summary>
public partial class Toast : Control
{
    public const int Max = 4;

    private readonly bool _desktop;
    private readonly VBoxContainer _col;

    public Toast(bool desktop = false)
    {
        _desktop = desktop;
        Name = "Toasts";
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        _col.AddThemeConstantOverride("separation", desktop ? 8 : 10);
        if (desktop)
        {
            _col.AnchorLeft = 1;
            _col.AnchorRight = 1;
            _col.AnchorTop = 0;
            _col.AnchorBottom = 1;
            _col.OffsetLeft = -404;
            _col.OffsetRight = -14;
            _col.OffsetTop = 80;
            _col.OffsetBottom = -36;  // above the status bar
        }
        else
        {
            _col.AnchorLeft = 0.5f;
            _col.AnchorRight = 0.5f;
            _col.AnchorTop = 0;
            _col.AnchorBottom = 1;
            _col.OffsetLeft = -300;
            _col.OffsetRight = 300;
            _col.OffsetTop = 120;
            _col.OffsetBottom = -86;  // above the hint bar
        }
        AddChild(_col);
    }

    /// <summary>Cards on screen now, oldest first (for the smoke test).</summary>
    internal IEnumerable<ToastCard> Cards => _col.GetChildren().OfType<ToastCard>().Where(c => !c.Leaving);

    /// <summary>Theme changed: notices built with the old one go.</summary>
    public void Restyle()
    {
        foreach (var c in _col.GetChildren())
        {
            c.QueueFree();
        }
    }

    public void Show(string text, ToastKind kind = ToastKind.Info)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        // The same notice again (a second click on Scan) refreshes the one showing instead of piling up.
        if (Cards.LastOrDefault() is { } last && last.Text == text && last.Kind == kind)
        {
            last.Restart();
            return;
        }
        var live = Cards.ToList();
        for (var i = 0; i <= live.Count - Max; i++)
        {
            live[i].Dismiss(quick: true);
        }
        var card = new ToastCard(text, kind, _desktop);
        _col.AddChild(card);
        card.Start();
    }
}
