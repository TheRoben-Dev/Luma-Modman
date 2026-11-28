using System.Net;
using Luma.Core.Games;

namespace Luma.Core.Sources;

/// <summary>
/// GTAinside.com: a GTA mod archive for every GTA. No API and no account: lists, search and mod pages
/// are read from the site's pages; a mod's download page hands out a direct link (files.gtainside.com).
/// Mod ids are the page path ("sanandreas/mods/modifications/222827-cleo4-unofficial-patch").
/// </summary>
public sealed class GtaInsideSource(HttpGate http, string baseUrl = "https://www.gtainside.com") : IModSource
{
    public string Id => "gtainside";
    public string Name => "GTAinside";
    public bool Ready => true;

    public bool Carries(GameProfile game) => game.Sites.GtaInside != null;

    private static string Section(GameProfile game) => game.Sites.GtaInside ?? throw new InvalidOperationException($"{game.Name} isn't on GTAinside.");

    /// <summary>The site's game numbers for its search filter.</summary>
    public static int? GameFilter(string section) => section switch
    {
        "gta5" => 2,
        "gta4" => 3,
        "sanandreas" => 4,
        "vicecity" => 5,
        "gta3" => 6,
        "gta3de" => 11,
        "gtavcde" => 12,
        "gtasade" => 13,
        _ => null,
    };

    /// <summary>Sections that aren't PC mods for the game (phone ports) or not mods at all.</summary>
    private static bool Skip(string slug) => slug is "android-ios" or "featured" or "most-downloaded" or "best-rated" or "mods-of-the-week" || slug.All(char.IsAsciiDigit);

    public async Task<IReadOnlyList<ModCategory>> CategoriesAsync(GameProfile game, CancellationToken ct = default)
    {
        var g = Section(game);
        var html = await http.GetStringAsync($"{baseUrl}/{g}/", ct: ct);
        return ParseCategories(html, g);
    }

    public static List<ModCategory> ParseCategories(string html, string section) =>
        System.Text.RegularExpressions.Regex.Matches(html, $@"<a [^>]*href=""/{System.Text.RegularExpressions.Regex.Escape(section)}/([a-z0-9-]+)""[^>]*>(.*?)</a>",
                System.Text.RegularExpressions.RegexOptions.Singleline)
            .Select(m => (Slug: m.Groups[1].Value, Name: System.Text.RegularExpressions.Regex.Replace(Html.Text(m.Groups[2].Value), @"\s*\(\d+\)$", "")))
            .Where(c => !Skip(c.Slug) && c.Name.Length > 0)
            .DistinctBy(c => c.Slug)
            .Select(c => new ModCategory(c.Slug, c.Name))
            .ToList();

    public string SearchUrl(GameProfile game, ModQuery q)
    {
        var g = Section(game);
        var page = q.Page + 1;
        if (q.Text.Trim().Length > 0)
        {
            var filter = GameFilter(g) is { } n ? $"&filter_game={n}" : "";
            return $"{baseUrl}/search/?q={Uri.EscapeDataString(q.Text.Trim())}{filter}&p={page}";
        }
        var popular = q.Sort == ModSort.Popular;
        return q.Category != null
            ? $"{baseUrl}/{g}/{q.Category}/{(popular ? "downloads/" : "")}{page}"
            : $"{baseUrl}/{g}/{(popular ? "most-downloaded/" : "")}{page}";
    }

    public async Task<IReadOnlyList<ModSummary>> SearchAsync(GameProfile game, ModQuery q, CancellationToken ct = default)
    {
        var html = await http.GetStringAsync(SearchUrl(game, q), ct: ct);
        var g = Section(game);
        // Search covers the whole game; keep the chosen category, and never phone ports.
        return ParseList(html).Where(m => m.Id.StartsWith(g + "/", StringComparison.Ordinal) && !m.Id.Contains("/android-ios/", StringComparison.Ordinal)
            && (q.Text.Trim().Length == 0 || q.Category == null || m.Id.StartsWith($"{g}/{q.Category}/", StringComparison.Ordinal))).ToList();
    }

    public List<ModSummary> ParseList(string html)
    {
        var list = new List<ModSummary>();
        foreach (var b in Html.Blocks(html, "<a class=\"custombox mod"))
        {
            var href = Html.Find(b, @"href=""/([^""]+)""");
            if (href.Length == 0 || !href.Contains('/'))
            {
                continue;
            }
            var img = Html.Find(b, @"url\('([^']*)'\)");
            var votes = Html.Find(b, @"fa-thumbs-up""></i>(.*?)\|");
            var info = Html.Find(b, @"fa-calendar-alt""></i>(.*?)</div>");
            list.Add(new ModSummary
            {
                Site = Id,
                Id = href,
                Name = Html.Text(Html.Find(b, @"<h3 class=""headline_mod"">(.*?)</h3>")),
                Author = Html.Text(Html.Find(b, @"fa-user""></i>(.*?)</div>")),
                IconUrl = img.Length > 0 && !img.EndsWith("/s/", StringComparison.Ordinal) && !img.Contains("18plus") ? Html.Absolute(baseUrl, img) : null,
                Adult = img.Contains("18plus", StringComparison.Ordinal),
                Likes = Html.Number(Html.Text(votes)),
                Updated = Html.Date(Html.Text(info.Split('|')[0])),
                Downloads = Html.Number(Html.Text(Html.Find(info, @"fa-download""></i>(.*)"))),
                Categories = [CategoryOf(href)],
                PageUrl = $"{baseUrl}/{href}",
            });
        }
        return list;
    }

    /// <summary>"sanandreas/cars/ford/225209-x" → "Cars".</summary>
    private static string CategoryOf(string id)
    {
        var parts = id.Split('/');
        return parts.Length > 2 ? char.ToUpperInvariant(parts[1][0]) + parts[1][1..].Replace('-', ' ') : "";
    }

    public async Task<ModDetails> DetailsAsync(GameProfile game, string modId, CancellationToken ct = default)
    {
        var html = await http.GetStringAsync($"{baseUrl}/{modId}", ct: ct);
        return ParseDetails(html, modId);
    }

    public ModDetails ParseDetails(string html, string modId)
    {
        var name = Html.Text(Html.Find(html, @"<h1 class=""margin0[^""]*"">(.*?)</h1>"));
        var dates = Html.Find(html, @"fa-calendar-alt""></i>(.*?)</li>");
        var created = Html.Date(Html.Text(dates.Split('(')[0]));
        var updated = Html.Date(Html.Find(dates, @"Last update:\s*([\d/]+)")) ?? created;
        var by = Html.Text(Html.Find(html, @"<li class=""margintop5""><i class=""fas fa-user""></i>(.*?)(?:\||</li>)"));
        var size = Html.Size(Html.Find(html, @"class=""downloadbutton[^""]*"".*?fa-download""></i>\s*([\d.,]+\s*[KMG]b)"));
        var images = Html.FindAll(html, @"<a data-lightbox=""image-[^""]*""[^>]*href=""([^""]+)""").Select(s => Html.Absolute(baseUrl, s)).Distinct().ToList();
        var desc = Html.Find(html, @"<div id=""moreContentDiv""[^>]*>(.*?)</div>\s*<span class=""width100");
        var version = updated is { } u ? u.ToString("yyyy-MM-dd") : "";
        var summary = new ModSummary
        {
            Site = Id,
            Id = modId,
            Name = name,
            Author = by,
            IconUrl = images.FirstOrDefault(),
            Downloads = Html.Number(Html.Find(html, @"fa-download""></i>\s*([\d,]+) Downloads")),
            Likes = Html.Number(Html.Find(html, @"value=""1""[^>]*><i class=""fa fa-thumbs-up""></i>\s*(\d+)")),
            Created = created,
            Updated = updated,
            Categories = [CategoryOf(modId)],
            Adult = html.Contains("/img/18plus.png", StringComparison.Ordinal) && images.Count == 0,
            PageUrl = $"{baseUrl}/{modId}",
        };
        return new ModDetails
        {
            Mod = summary,
            Description = Text.Plain(desc),
            Screenshots = images,
            Files =
            [
                new ModFile { Id = "main", Name = name, Version = version, Size = size, Date = updated },
            ],
        };
    }

    public async Task<DownloadTicket> DownloadAsync(GameProfile game, string modId, ModFile file, CancellationToken ct = default)
    {
        var page = $"{baseUrl}/{modId}/download";
        var html = await http.GetStringAsync(page, cache: false, ct: ct);
        return Ticket(html, page, $"{baseUrl}/{modId}");
    }

    /// <summary>The direct link on a download page; mods hosted elsewhere are fetched by the player.</summary>
    public static DownloadTicket Ticket(string html, string page, string modPage)
    {
        var link = Html.Find(html, @"href=""(https?://files\.gtainside\.com/[^""]+)""");
        if (link.Length == 0)
        {
            throw new DownloadNotAllowedException("This mod is hosted outside GTAinside. Download it from the mod's page, then add it with \"Add a mod from a file\".", modPage);
        }
        link = WebUtility.HtmlDecode(link);
        var name = Uri.UnescapeDataString(new Uri(link).Segments[^1]);
        name = System.Text.RegularExpressions.Regex.Replace(name, @"^(\d{10}|[A-Za-z0-9]{8})_", "");  // "1527714240_Name.rar", "tj6YYMAh_Name.zip"
        return new DownloadTicket(link, Text.SafeFileName(name), 0, page);
    }
}
