using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Luma.Core.Sources;

/// <summary>
/// Small helpers for reading the pages of mod sites that have no API (GTA5-Mods.com, GTAinside,
/// LibertyCity). Each site's markup is read with a few targeted patterns, not a full HTML parser.
/// </summary>
public static partial class Html
{
    /// <summary>The page cut into pieces, each starting where <paramref name="marker"/> appears (the text before the first is dropped).</summary>
    public static List<string> Blocks(string html, string marker)
    {
        var list = new List<string>();
        var at = html.IndexOf(marker, StringComparison.Ordinal);
        while (at >= 0)
        {
            var next = html.IndexOf(marker, at + marker.Length, StringComparison.Ordinal);
            list.Add(next < 0 ? html[at..] : html[at..next]);
            at = next;
        }
        return list;
    }

    /// <summary>The first capture group of <paramref name="pattern"/> (case-insensitive, . matches newlines), or "".</summary>
    public static string Find(string html, string pattern)
    {
        var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>Every first capture group of <paramref name="pattern"/>.</summary>
    public static List<string> FindAll(string html, string pattern) =>
        Regex.Matches(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();

    /// <summary>Markup → one line of text: tags dropped, entities decoded, spaces squeezed.</summary>
    public static string Text(string html)
    {
        var t = Tags().Replace(html, " ");
        t = WebUtility.HtmlDecode(t);
        return Spaces().Replace(t, " ").Trim();
    }

    /// <summary>"11,718,042", "248.3K", "1.2M" → a number; 0 when there's none.</summary>
    public static long Number(string s)
    {
        var m = Regex.Match(s, @"([\d][\d,.\s]*)\s*([KkMm])?");
        if (!m.Success)
        {
            return 0;
        }
        var digits = m.Groups[1].Value.Replace(",", "").Replace(" ", "").Trim('.');
        if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            return 0;
        }
        return m.Groups[2].Value.ToUpperInvariant() switch
        {
            "K" => (long)(v * 1_000),
            "M" => (long)(v * 1_000_000),
            _ => (long)v,
        };
    }

    /// <summary>"4.32 MB", "29.85Mb", "236.89 Kb" → bytes; 0 when it isn't a size.</summary>
    public static long Size(string s)
    {
        var m = Regex.Match(s, @"([\d.,]+)\s*([KMG])i?b", RegexOptions.IgnoreCase);
        if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            return 0;
        }
        return (long)(v * char.ToUpperInvariant(m.Groups[2].Value[0]) switch { 'K' => 1024d, 'M' => 1024d * 1024, _ => 1024d * 1024 * 1024 });
    }

    /// <summary>"July 23, 2026", "10 April 2010", "11/28/2026", "2010-04-10" → a UTC date.</summary>
    public static DateTime? Date(string s)
    {
        s = s.Trim();
        string[] formats = ["MMMM d, yyyy", "MMMM dd, yyyy", "d MMMM yyyy", "dd MMMM yyyy", "MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd"];
        return DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d
            : null;
    }

    /// <summary>A link on the page made absolute against the site.</summary>
    public static string Absolute(string baseUrl, string href)
    {
        href = WebUtility.HtmlDecode(href.Trim());
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            return "https:" + href;
        }
        return Uri.TryCreate(href, UriKind.Absolute, out var abs) && abs.Scheme.StartsWith("http") ? abs.ToString() : baseUrl.TrimEnd('/') + "/" + href.TrimStart('/');
    }

    /// <summary>Words of a search for a URL path segment: "police car" → "police+car".</summary>
    public static string PathQuery(string text) =>
        string.Join('+', text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
