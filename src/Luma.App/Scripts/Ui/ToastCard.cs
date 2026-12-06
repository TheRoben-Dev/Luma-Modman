using Godot;
using Luma.App.Desktop;

namespace Luma.App.Ui;

/// <summary>One notice in a <see cref="Toast"/> stack: fades in, stays a moment (longer for errors and long text), fades out.</summary>
public partial class ToastCard : PanelContainer
{
    private readonly bool _desktop;
    private readonly Label _label;
    private double _left;
    private bool _hovered;
    private Tween? _tween;

    public string Text { get; }
    public ToastKind Kind { get; }
    internal bool Leaving { get; private set; }

    public ToastCard(string text, ToastKind kind, bool desktop)
    {
        Text = text;
        Kind = kind;
        _desktop = desktop;
        SizeFlagsHorizontal = SizeFlags.Fill;
        // Desktop: hover holds the notice, a click dismisses it. Controller: never in the way of touch.
        MouseFilter = desktop ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
        if (desktop)
        {
            TooltipText = "Click to dismiss";
            MouseDefaultCursorShape = CursorShape.PointingHand;
            MouseEntered += () => _hovered = true;
            MouseExited += () => _hovered = false;
        }
        AddThemeStyleboxOverride("panel", Style());

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 12);
        AddChild(row);
        if (UiTheme.Dossier)
        {
            // Dossier: a tracked mono caps tag instead of an icon.
            var tag = new Label { Text = kind switch { ToastKind.Error => "ERR", ToastKind.Success => "OK", _ => "NOTE" }, MouseFilter = MouseFilterEnum.Ignore };
            tag.AddThemeFontOverride("font", UiTheme.MonoLabel);
            tag.AddThemeFontSizeOverride("font_size", desktop ? DesktopTheme.SmallSize : UiTheme.FontSize - 4);
            tag.AddThemeColorOverride("font_color", Tone());
            tag.CustomMinimumSize = new Vector2(desktop ? 40 : 56, 0);
            tag.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(tag);
        }
        _label = desktop ? DesktopTheme.Label(text, wrap: true) : UiTheme.Label(text, wrap: true);
        _label.MouseFilter = MouseFilterEnum.Ignore;
        _label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _label.VerticalAlignment = VerticalAlignment.Center;
        if (!desktop && !UiTheme.Dossier)
        {
            _label.HorizontalAlignment = HorizontalAlignment.Center;
        }
        row.AddChild(_label);
    }

    private Color Tone() => (_desktop, Kind) switch
    {
        (true, ToastKind.Error) => DesktopTheme.Bad,
        (true, ToastKind.Success) => DesktopTheme.Good,
        (true, _) => DesktopTheme.Accent,
        (false, ToastKind.Error) => UiTheme.Bad,
        (false, ToastKind.Success) => UiTheme.Good,
        _ => UiTheme.Accent,
    };

    private StyleBox Style()
    {
        if (!_desktop)
        {
            return UiTheme.Box(UiTheme.PanelHi, 2, 12, Tone());
        }
        var b = DesktopTheme.Frame(10);
        b.BgColor = DesktopTheme.Header;
        b.ContentMarginLeft = 14;
        if (UiTheme.Dossier)
        {
            // One coloured mark per notice (the stripe drawn in _Draw); the frame stays a 1 px hairline.
            b.BorderColor = DesktopTheme.Line;
        }
        else
        {
            b.BorderWidthLeft = 4;
            b.BorderColor = Tone();
        }
        b.ShadowColor = new Color(0, 0, 0, 0.35f);
        b.ShadowSize = UiTheme.Spec.Flat ? 0 : 8;
        return b;
    }

    public override void _Draw()
    {
        if (UiTheme.Dossier)
        {
            // Crosshair corners instead of a shadow, and a 2 px tone stripe on the left edge.
            Crosshairs.Mark(this, new Rect2(Vector2.Zero, Size), _desktop ? DesktopTheme.Dim : UiTheme.Dim, 4, 3);
            DrawRect(new Rect2(0, 0, 2, Size.Y), Tone());
        }
    }

    private double Duration() => Math.Clamp(Text.Length / 18.0, Kind == ToastKind.Error ? 6 : 3, Kind == ToastKind.Error ? 10 : 8);

    public void Start()
    {
        _left = Duration();
        Modulate = Anim.Enabled ? Colors.Transparent : Colors.White;
        if (Anim.Enabled)
        {
            _tween = CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
            _tween.TweenProperty(this, "modulate", Colors.White, Anim.Slow);
        }
    }

    /// <summary>Shown again: full time on the clock.</summary>
    public void Restart()
    {
        _left = Duration();
        if (Anim.Enabled)
        {
            // A small blink says "again" without adding a card.
            _tween?.Kill();
            _tween = CreateTween();
            _tween.TweenProperty(this, "modulate:a", 0.55f, Anim.Fast);
            _tween.TweenProperty(this, "modulate:a", 1f, Anim.Normal);
        }
    }

    public override void _Process(double delta)
    {
        if (Leaving || _hovered)
        {
            return;
        }
        _left -= delta;
        if (_left <= 0)
        {
            Dismiss();
        }
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right })
        {
            AcceptEvent();
            Dismiss(quick: true);
        }
    }

    public void Dismiss(bool quick = false)
    {
        if (Leaving)
        {
            return;
        }
        Leaving = true;
        MouseFilter = MouseFilterEnum.Ignore;
        _tween?.Kill();
        if (!Anim.Enabled || !IsInsideTree())
        {
            QueueFree();
            return;
        }
        _tween = CreateTween();
        _tween.TweenProperty(this, "modulate:a", 0f, quick ? Anim.Normal : 0.4);
        _tween.TweenCallback(Callable.From(QueueFree));
    }
}
