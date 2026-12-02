using Godot;

namespace Luma.App.Ui;

/// <summary>
/// Dossier's "+" marks on the outer corners of a frame (they replace glow and shadows). As a
/// control it marks the corners of whatever it covers; <see cref="Mark"/> marks any rect.
/// </summary>
public partial class Crosshairs : Control
{
    private readonly float _inset;

    public Crosshairs(float inset = 18)
    {
        _inset = inset;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Resized += QueueRedraw;
    }

    public override void _Draw() => Mark(this, new Rect2(Vector2.Zero, Size).Grow(-_inset), UiTheme.Line, 7, 0);

    /// <summary>A 1 px "+" of half-length <paramref name="arm"/> on each corner, pushed out by <paramref name="outset"/>.</summary>
    public static void Mark(CanvasItem ci, Rect2 r, Color color, float arm, float outset)
    {
        var o = outset;
        foreach (var p in new[]
                 {
                     r.Position + new Vector2(-o, -o),
                     new Vector2(r.End.X + o, r.Position.Y - o),
                     new Vector2(r.Position.X - o, r.End.Y + o),
                     r.End + new Vector2(o, o),
                 })
        {
            var c = p.Round() + new Vector2(0.5f, 0.5f);
            ci.DrawLine(c - new Vector2(arm, 0), c + new Vector2(arm + 1, 0), color, 1);
            ci.DrawLine(c - new Vector2(0, arm), c + new Vector2(0, arm + 1), color, 1);
        }
    }
}
