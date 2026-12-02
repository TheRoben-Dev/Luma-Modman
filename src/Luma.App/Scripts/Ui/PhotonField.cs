using Luma.Host;
using Godot;

namespace Luma.App.Ui;

/// <summary>
/// Dossier's wallpaper, the "photon field": a dot-matrix deep-space scene (a halftone sphere struck
/// by a beam that splits into rays, an orbit ring, a far moon, star dots and a faint nebula), all
/// in paper-on-ink dots. The scene is pre-rendered once per window size into one texture on the
/// CPU, so the GPU only draws a single quad. The only motion is one Signal-red ray: a soft pulse
/// drifts along it on an 8 s loop, redrawn at 12 Hz. Nothing moves while a game runs, while the
/// window is in the background, with Animations off, or when the animated background is off.
/// </summary>
public partial class PhotonField : Control
{
    private const double Loop = 8.0;
    private const double Step = 1.0 / 12;

    private static ImageTexture? _cache;
    private static Vector2I _cacheSize;

    private readonly bool _animated;
    private readonly TextureRect _image = new() { MouseFilter = MouseFilterEnum.Ignore, StretchMode = TextureRect.StretchModeEnum.Scale };
    private readonly Color _paper;
    private readonly Color _signal;
    private Vector2I _built;
    private double _time = Loop * 0.35;
    private double _acc;
    private double _resizeIn = -1;
    private bool _paused;

    // Scene geometry, in units of the window height (x runs 0..aspect).
    private const float SphereX = 0.76f;  // fraction of the width
    private const float SphereY = 0.58f;
    private const float SphereR = 0.29f;
    private static readonly Vector2 Toward = new Vector2(-0.78f, -0.62f).Normalized();  // light comes from the top left

    /// <summary>True while a game runs or the app isn't focused: nothing redraws.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            SetProcess(!value && (_animated || _resizeIn >= 0));
        }
    }

    public PhotonField(ThemeSpec spec, bool animated)
    {
        _animated = animated;
        _paper = spec.Text;
        _signal = spec.Signal;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _image.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_image);
        Resized += () =>
        {
            // Window drags resize many times a second: rebuild once it settles.
            _resizeIn = _built == Vector2I.Zero ? 0 : 0.25;
            SetProcess(true);
        };
        SetProcess(animated);
    }

    public override void _Ready() => Rebuild();

    public override void _Process(double delta)
    {
        if (_resizeIn >= 0)
        {
            _resizeIn -= delta;
            if (_resizeIn < 0)
            {
                Rebuild();
                SetProcess(_animated && !_paused);
            }
        }
        if (!_animated || _paused || !Anim.Enabled)
        {
            return;
        }
        _time += delta;
        _acc += delta;
        if (_acc >= Step)
        {
            _acc %= Step;
            QueueRedraw();
        }
    }

    private int Cell => Mathf.Max(5, Mathf.RoundToInt(Size.Y / 128f));

    private void Rebuild()
    {
        var size = new Vector2I(Mathf.RoundToInt(Size.X), Mathf.RoundToInt(Size.Y));
        if (size.X < 16 || size.Y < 16 || size == _built)
        {
            return;
        }
        _built = size;
        if (_cache == null || _cacheSize != size)
        {
            var start = Time.GetTicksMsec();
            _cache?.Dispose();
            _cache = ImageTexture.CreateFromImage(Render(size, Cell, _paper));
            _cacheSize = size;
            AppLog.Info($"photon field {size.X}x{size.Y} rendered in {Time.GetTicksMsec() - start} ms");
        }
        _image.Texture = _cache;
        QueueRedraw();
    }

    /// <summary>Drops the cached wallpaper (theme change or quit).</summary>
    public static void ReleaseCache()
    {
        _cache?.Dispose();
        _cache = null;
        _cacheSize = Vector2I.Zero;
    }

    // ---------- the red ray (live overlay) ----------

    /// <summary>The Signal ray: leaves the sphere's lower-right limb and runs off screen.</summary>
    private static (Vector2 From, Vector2 Dir) RedRay(float aspect)
    {
        var c = new Vector2(SphereX * aspect, SphereY);
        var exit = c + new Vector2(0.62f, 0.78f).Normalized() * SphereR * 1.02f;
        return (exit, new Vector2(0.55f, 0.84f).Normalized());
    }

    public override void _Draw()
    {
        if (Size.Y < 16)
        {
            return;
        }
        var cell = (float)Cell;
        var h = Size.Y;
        var (from, dir) = RedRay(Size.X / h);
        var phase = (float)(_time % Loop / Loop);
        var steps = (int)(h * 0.9f / cell);
        for (var i = 0; i < steps; i++)
        {
            var p = (from + dir * (i * cell / h)) * h;
            if (p.X > Size.X + cell || p.Y > h + cell)
            {
                break;
            }
            // Snap to the dot grid so the ray reads as part of the matrix.
            var snapped = new Vector2(Mathf.Floor(p.X / cell) * cell + cell / 2, Mathf.Floor(p.Y / cell) * cell + cell / 2);
            var s = i / (float)steps;
            var fade = 1f - s * 0.75f;
            var pulse = _animated ? Mathf.Exp(-Mathf.Pow((s - phase * 1.3f + 0.15f) / 0.09f, 2)) : 0f;
            var a = (0.34f + 0.5f * pulse) * fade;
            DrawCircle(snapped, cell * (0.3f + 0.12f * pulse), _signal with { A = a }, true, -1, true);
        }
    }

    // ---------- the pre-rendered scene ----------

    private static float Hash(int x, int y)
    {
        var h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xffffff) / 16777216f;
    }

    private static float Noise(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        var a = Mathf.Lerp(Hash(xi, yi), Hash(xi + 1, yi), fx);
        var b = Mathf.Lerp(Hash(xi, yi + 1), Hash(xi + 1, yi + 1), fx);
        return Mathf.Lerp(a, b, fy);
    }

    private static float Fbm(float x, float y) => Noise(x, y) * 0.55f + Noise(x * 2.1f + 7, y * 2.1f + 3) * 0.3f + Noise(x * 4.3f + 1, y * 4.3f + 9) * 0.15f;

    private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = Mathf.Clamp((p - a).Dot(ab) / ab.LengthSquared(), 0, 1);
        return p.DistanceTo(a + ab * t);
    }

    /// <summary>Brightness (0..1) of the scene at a dot's centre (units of the window height).</summary>
    internal static float Scene(Vector2 p, float aspect, float cellUnits, int cx, int cy)
    {
        var c = new Vector2(SphereX * aspect, SphereY);
        var d = p - c;
        var r = d.Length() / SphereR;
        var v = 0f;

        // Orbit ring: a tilted, dotted ellipse with degree ticks; hidden where the sphere is in front.
        var ang = -0.32f;
        var q = new Vector2(d.X * MathF.Cos(ang) - d.Y * MathF.Sin(ang), d.X * MathF.Sin(ang) + d.Y * MathF.Cos(ang));
        var e = new Vector2(q.X / (SphereR * 1.75f), q.Y / (SphereR * 0.42f));
        var ringDist = MathF.Abs(e.Length() - 1) * SphereR * 0.42f;
        var behind = q.Y < 0 && r < 1;
        if (ringDist < cellUnits * 0.55f && !behind)
        {
            var theta = MathF.Atan2(e.Y, e.X);
            var tick = MathF.Abs(MathF.IEEERemainder(theta, MathF.Tau / 36)) < 0.03f;
            v = Mathf.Max(v, tick ? 0.55f : (((cx + cy) & 1) == 0 ? 0.28f : 0f));
        }

        if (r < 1)
        {
            // Halftone sphere lit by the beam: lambert term, a few latitude bands, a soft terminator.
            var n = new Vector3(d.X / SphereR, d.Y / SphereR, MathF.Sqrt(1 - r * r));
            var l = new Vector3(Toward.X, Toward.Y, 0.62f).Normalized();
            var lambert = Mathf.Max(0, n.Dot(l));
            var bands = 0.86f + 0.14f * MathF.Sin(n.Y * 15f + Fbm(n.X * 3, n.Y * 7) * 4f);
            var lit = MathF.Pow(lambert, 1.35f) * bands;
            var rim = MathF.Pow(r, 6) * 0.25f;  // a thin limb so the dark side still has an edge
            var body = Mathf.Clamp(0.05f + lit * 0.82f + rim, 0, 1);
            // The ring's front arc crosses the sphere: drawn dark-on-light there so it reads as in front.
            return v > 0 ? Mathf.Max(0.04f, body * 0.35f + v * 0.5f) : body;
        }

        // Atmosphere: a faint halo just outside the limb, brighter on the lit side.
        if (r < 1.12f)
        {
            var side = Mathf.Max(0, (d / Mathf.Max(d.Length(), 1e-4f)).Dot(Toward));
            v = Mathf.Max(v, (1.12f - r) / 0.12f * (0.12f + 0.3f * side));
        }

        // The beam: a dotted leader line coming in from the top left and striking the lit limb.
        var hit = c + Toward * SphereR;
        var src = hit + Toward * 2.4f;
        var bd = SegmentDistance(p, src, hit);
        if (bd < cellUnits * 0.7f)
        {
            var along = p.DistanceTo(hit);
            v = Mathf.Max(v, 0.62f * Mathf.Clamp(1.15f - along * 0.9f, 0.18f, 1));
        }

        // Split rays: four paper rays fan out from the far limb (the fifth, red one is drawn live).
        var exit = c + new Vector2(0.62f, 0.78f).Normalized() * SphereR * 1.02f;
        float[] angles = [0.18f, 0.42f, 1.32f, 1.6f];
        foreach (var a in angles)
        {
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var rd = SegmentDistance(p, exit, exit + dir * 1.6f);
            if (rd < cellUnits * 0.5f)
            {
                var along = p.DistanceTo(exit);
                v = Mathf.Max(v, 0.38f * Mathf.Clamp(1 - along * 1.1f, 0.1f, 1));
            }
        }

        // A far moon, upper left: small, shaded from the same light.
        var m = new Vector2(0.2f * aspect, 0.24f);
        var md = (p - m) / 0.045f;
        if (md.Length() < 1)
        {
            var mn = new Vector3(md.X, md.Y, MathF.Sqrt(1 - md.LengthSquared()));
            var lm = Mathf.Max(0, mn.Dot(new Vector3(Toward.X, Toward.Y, 0.62f).Normalized()));
            v = Mathf.Max(v, 0.06f + lm * 0.36f);
        }

        // Nebula: a faint diagonal drift of dust, only the smallest dots.
        var band = MathF.Exp(-MathF.Pow((p.Y - 0.82f + p.X * 0.38f) * 2.6f, 2));
        var dust = Mathf.Clamp((Fbm(p.X * 3.2f, p.Y * 3.2f) - 0.42f) * 1.9f, 0, 1) * band;
        v = Mathf.Max(v, dust * 0.2f);

        // Stars: sparse dots, a few bright ones.
        var h = Hash(cx * 3 + 11, cy * 7 + 5);
        if (h < 0.016f)
        {
            var b = Hash(cx + 101, cy + 37);
            v = Mathf.Max(v, 0.18f + b * b * b * 0.75f);
        }

        // The whole field sits on a barely-there base grid: the matrix is always visible.
        return Mathf.Max(v, 0.035f);
    }

    /// <summary>Renders the scene as round paper dots on transparent, one per <paramref name="cell"/> px.</summary>
    internal static Image Render(Vector2I size, int cell, Color paper)
    {
        var w = size.X;
        var h = size.Y;
        var data = new byte[w * h * 4];
        var aspect = w / (float)h;
        var cellUnits = cell / (float)h;
        byte pr = (byte)(paper.R * 255), pg = (byte)(paper.G * 255), pb = (byte)(paper.B * 255);
        var cols = (w + cell - 1) / cell;
        var rows = (h + cell - 1) / cell;
        for (var cy = 0; cy < rows; cy++)
        {
            for (var cx = 0; cx < cols; cx++)
            {
                var center = new Vector2(cx * cell + cell * 0.5f, cy * cell + cell * 0.5f);
                var v = Scene(center / h, aspect, cellUnits, cx, cy);
                if (v <= 0.01f)
                {
                    continue;
                }
                // Halftone: brighter dots are bigger and more opaque. Overall kept faint for text on top.
                var radius = cell * (0.16f + 0.3f * MathF.Sqrt(v));
                var alpha = Mathf.Clamp(0.1f + v * 0.36f, 0, 0.44f);
                var x0 = cx * cell;
                var y0 = cy * cell;
                for (var y = y0; y < Math.Min(h, y0 + cell); y++)
                {
                    for (var x = x0; x < Math.Min(w, x0 + cell); x++)
                    {
                        var dist = new Vector2(x + 0.5f, y + 0.5f).DistanceTo(center);
                        var cover = Mathf.Clamp(radius - dist + 0.5f, 0, 1);
                        if (cover <= 0)
                        {
                            continue;
                        }
                        var i = (y * w + x) * 4;
                        data[i] = pr;
                        data[i + 1] = pg;
                        data[i + 2] = pb;
                        data[i + 3] = (byte)(alpha * cover * 255);
                    }
                }
            }
        }
        return Image.CreateFromData(w, h, false, Image.Format.Rgba8, data);
    }
}
