using Godot;

namespace Luma.App.Ui;

/// <summary>
/// Dossier's barcode motif: a real, scannable Code 39 barcode of real data (app, build and
/// platform), never decoration only. Bars in paper, the data under it in tracked mono caps.
/// </summary>
public partial class Barcode : VBoxContainer
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. *";

    // Code 39 patterns: 9 elements (bar, space, bar, ...), 1 = wide.
    private static readonly string[] Patterns =
    [
        "000110100", "100100001", "001100001", "101100000", "000110001", "100110000", "001110000", "000100101", "100100100", "001100100",
        "100001001", "001001001", "101001000", "000011001", "100011000", "001011000", "000001101", "100001100", "001001100", "000011100",
        "100000011", "001000011", "101000010", "000010011", "100010010", "001010010", "000000111", "100000110", "001000110", "000010110",
        "110000001", "011000001", "111000000", "010010001", "110010000", "011010000", "010000101", "110000100", "011000100", "010010100",
    ];

    /// <summary>The build's own record: LUMA-0.27.0-LINUX.</summary>
    public static string BuildRecord()
    {
        var v = Luma.Host.Updates.AppUpdater.DisplayVersion(Luma.Host.Updates.AppUpdater.CurrentAppVersion());
        return $"LUMA-{v}-{(OperatingSystem.IsWindows() ? "WINDOWS" : "LINUX")}";
    }

    public Barcode(string data, Color ink, Color caption, float height = 44, Font? captionFont = null, int captionSize = 12)
    {
        AddThemeConstantOverride("separation", 6);
        var modules = Encode(data.ToUpperInvariant());
        // Two pixels per module keeps every bar crisp and the symbol scannable from a screen.
        var bars = new Bars(modules, ink) { CustomMinimumSize = new Vector2(modules.Sum() * 2, height), SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        AddChild(bars);
        var l = new Label { Text = data.ToUpperInvariant() };
        l.AddThemeColorOverride("font_color", caption);
        l.AddThemeFontSizeOverride("font_size", captionSize);
        if (captionFont != null)
        {
            l.AddThemeFontOverride("font", captionFont);
        }
        AddChild(l);
    }

    /// <summary>Module widths (narrow 1, wide 3) of the whole symbol, bars on even indexes.</summary>
    private static List<int> Encode(string data)
    {
        var modules = new List<int>();
        foreach (var ch in "*" + data + "*")
        {
            var i = Alphabet.IndexOf(ch);
            if (i < 0)
            {
                i = Alphabet.IndexOf('-');
            }
            foreach (var e in Patterns[i])
            {
                modules.Add(e == '1' ? 3 : 1);
            }
            modules.Add(1);  // gap between characters (a space)
        }
        modules.RemoveAt(modules.Count - 1);
        return modules;
    }

    private partial class Bars : Control
    {
        private readonly List<int> _modules;
        private readonly Color _ink;

        public Bars(List<int> modules, Color ink)
        {
            _modules = modules;
            _ink = ink;
            MouseFilter = MouseFilterEnum.Ignore;
            Resized += QueueRedraw;
        }

        public override void _Draw()
        {
            var x = 0f;
            for (var i = 0; i < _modules.Count; i++)
            {
                var w = _modules[i] * 2;
                if (i % 2 == 0)
                {
                    DrawRect(new Rect2(x, 0, w, Size.Y), _ink);
                }
                x += w;
            }
        }
    }
}
