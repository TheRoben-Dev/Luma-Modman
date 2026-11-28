using System.Net;
using Luma.Core.Games;

namespace Luma.Core.Sources;

/// <summary>
/// GTA5-Mods.com: the main GTA V mod site. No API and no account: lists, search and mod pages are read
/// from the site's pages; a file's download page hands out a direct link (files.gta5-mods.com).
/// Mod ids are "category/slug" ("scripts/simple-trainer-for-gtav").
/// </summary>
public sealed class Gta5ModsSource(HttpGate http, string baseUrl = "https://www.gta5-mods.com") : IModSource
{
    public string Id => "gta5mods";
    public string Name => "GTA5-Mods.com";
    public bool Ready => true;

    public bool Carries(GameProfile game) => game.Sites.Gta5Mods != null;

    private static readonly ModCategory[] Categories =
    [
        new("scripts", "Scripts"), new("vehicles", "Vehicles"), new("paintjobs", "Paint Jobs"), new("weapons", "Weapons"),
        new("player", "Player"), new("maps", "Maps"), new("tools", "Tools"), new("misc", "Misc"),
    ];

    public Task<IReadOnlyList<ModCategory>> CategoriesAsync(GameProfile game, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ModCategory>>(Categories);

    /// <summary>The page a search shows: the site's search (no sorting there), else a category list in the chosen order.</summary>
    public string SearchUrl(ModQuery q)
    {
        var page = q.Page > 0 ? $"/{q.Page + 1}" : "";
        if (q.Text.Trim().Length > 0)
        {
            return $"{baseUrl}/search/{Html.PathQuery(q.Text)}{page}";
        }
        var sort = q.Sort switch { ModSort.New or ModSort.Updated => "latest-uploads", _ => "most-downloaded" };
        return $"{baseUrl}/{q.Category ?? "all"}/{sort}{page}";
    }

    public async Task<IReadOnlyList<ModSummary>> SearchAsync(GameProfile game, ModQuery q, CancellationToken ct = default)
    {
        var html = await http.GetStringAsync(SearchUrl(q), ct: ct);
        var list = ParseList(html);
        // The site's search covers every category: keep the chosen one.
        return q.Text.Trim().Length > 0 && q.Category != null ? list.Where(m => m.Id.StartsWith(q.Category + "/", StringComparison.Ordinal)).ToList() : list;
    }

    /// <summary>The mods of a list or search page.</summary>
    public List<ModSummary> ParseList(string html)
    {
        var list = new List<ModSummary>();
        foreach (var b in Html.Blocks(html, "<div class=\"file-list-obj\">"))
        {
            var href = Html.Find(b, @"<a href=""/([a-z0-9-]+/[^""/?#]+)""");
            if (href.Length == 0)
            {
                continue;
            }
            var name = WebUtility.HtmlDecode(Html.Find(b, @"<div class=""name"">\s*<a [^>]*title=""([^""]*)"""));
            list.Add(new ModSummary
            {
                Site = Id,
                Id = href,
                Name = name.Length > 0 ? name : WebUtility.HtmlDecode(Html.Find(b, @"title=""([^""]*)""")),
                Author = WebUtility.HtmlDecode(Html.Find(b, @"<a href=""/users/[^""]*"" title=""([^""]*)""")),
                IconUrl = Html.Find(b, @"<img [^>]*src=""([^""]+)""") is { Length: > 0 } img ? Html.Absolute(baseUrl, img) : null,
                Downloads = Html.Number(Html.Find(b, @"title=""([\d,]+) Downloads""")),
                Likes = Html.Number(Html.Find(b, @"title=""([\d,]+) Likes""")),
                Categories = Html.FindAll(Html.Find(b, @"<ul class=""categories"">(.*?)</ul>"), @"<li>(.*?)</li>").Select(Html.Text).ToList(),
                Summary = Html.Find(b, @"<div class=""version""[^>]*>(.*?)</div>") is { Length: > 0 } v ? "Version " + Html.Text(v) : "",
                PageUrl = $"{baseUrl}/{href}",
            });
        }
        return list;
    }

    public async Task<ModDetails> DetailsAsync(GameProfile game, string modId, CancellationToken ct = default)
    {
        var html = await http.GetStringAsync($"{baseUrl}/{modId}", ct: ct);
        return ParseDetails(html, modId);
    }

    public ModDetails ParseDetails(string html, string modId)
    {
        var h1 = Html.Find(html, @"<div id=""file""[^>]*>.*?<h1>(.*?)</h1>");
        var version = Html.Text(Html.Find(h1, @"<span class=""version"">(.*?)</span>"));
        var name = Html.Text(System.Text.RegularExpressions.Regex.Replace(h1, @"<span class=""version"">.*?</span>", "", System.Text.RegularExpressions.RegexOptions.Singleline));
        if (name.Length == 0)
        {
            name = WebUtility.HtmlDecode(Html.Find(html, @"<meta property=""og:title"" content=""([^""]*)"""));
        }
        var files = new List<ModFile>();
        foreach (var b in Html.Blocks(html, "file-version-container"))
        {
            var id = Html.Find(b, @"/download/(\d+)""");
            if (id.Length == 0)
            {
                continue;
            }
            var v = Html.Text(Html.Find(b, @"fa-file""></i>(.*?)(?:<span|<p>)"));
            var dates = Html.FindAll(b, @"<span class=""num-downloads"">([^<]*)</span>");
            files.Add(new ModFile
            {
                Id = id,
                Name = $"{name} {v}".Trim(),
                Version = v,
                Size = Html.Size(Html.Find(b, @"<span class=""file-size"">([^<]*)</span>")),
                Date = dates.Select(Html.Date).FirstOrDefault(d => d != null),
            });
        }
        if (files.Count == 0 && Html.Find(html, @"href=""/" + System.Text.RegularExpressions.Regex.Escape(modId) + @"/download/(\d+)""") is { Length: > 0 } only)
        {
            files.Add(new ModFile { Id = only, Name = $"{name} {version}".Trim(), Version = version });
        }
        var desc = Html.Find(html, @"<span class=""description-body[^""]*""[^>]*>(.*?)(?:<div class=""read-more|</span>\s*</div>)");
        var cover = Html.Find(html, @"<meta property=""og:image"" content=""([^""]*)""");
        var shots = Html.FindAll(html, @"class=""thumbnail mfp-image[^""]*""[^>]*href=""([^""]+)""").Select(s => Html.Absolute(baseUrl, s)).Distinct().ToList();
        var summary = new ModSummary
        {
            Site = Id,
            Id = modId,
            Name = name,
            Author = Html.Text(Html.Find(html, @"<a class=""username""[^>]*>(.*?)</a>")),
            Summary = WebUtility.HtmlDecode(Html.Find(html, @"<meta property=""og:description"" content=""([^""]*)""")),
            IconUrl = cover.Length > 0 ? cover : shots.FirstOrDefault(),
            Downloads = Html.Number(Html.Find(html, @"file-downloads[^""]*"">\s*<span class=""num-downloads"">([^<]*)<")),
            Likes = Html.Number(Html.Find(html, @"<span class=""num-likes"">([^<]*)<")),
            Updated = files.FirstOrDefault()?.Date,
            Created = files.LastOrDefault()?.Date,
            Categories = Html.FindAll(html, @"<a href=""/all/tags/[^""]*"">\s*<span class=""label label-default"">(.*?)</span>\s*</a>").Select(Html.Text).Distinct().ToList(),
            PageUrl = $"{baseUrl}/{modId}",
        };
        return new ModDetails
        {
            Mod = summary,
            Description = Text.Plain(desc.Length > 0 ? desc : summary.Summary),
            Screenshots = shots,
            Files = files,
        };
    }

    public async Task<DownloadTicket> DownloadAsync(GameProfile game, string modId, ModFile file, CancellationToken ct = default)
    {
        var page = $"{baseUrl}/{modId}/download/{file.Id}";
        var html = await http.GetStringAsync(page, cache: false, ct: ct);
        return Ticket(html, page, $"{baseUrl}/{modId}");
    }

    /// <summary>The direct link on a download page; files hosted elsewhere (Mega, Google Drive) are fetched by the player.</summary>
    public static DownloadTicket Ticket(string html, string page, string modPage)
    {
        var area = Html.Find(html, @"<div id=""file-download""(.*)") is { Length: > 0 } a ? a : html;
        var link = Html.Find(area, @"<a class=""btn btn-primary btn-download"" href=""(https?://files\.gta5-mods\.com/[^""]+)""");
        if (link.Length == 0)
        {
            link = Html.Find(area, @"href=""(https?://files\.gta5-mods\.com/[^""]+)""");
        }
        if (link.Length == 0)
        {
            throw new DownloadNotAllowedException("This file is hosted outside GTA5-Mods.com. Download it from the mod's page, then add it with \"Add a mod from a file\".", modPage);
        }
        link = WebUtility.HtmlDecode(link);
        var name = Uri.UnescapeDataString(new Uri(link).Segments[^1]);
        // Uploads are stored as "<6 hex>-<name>": keep the author's name.
        name = System.Text.RegularExpressions.Regex.Replace(name, "^[0-9a-f]{6}-", "");
        return new DownloadTicket(link, Text.SafeFileName(name), 0, page);
    }
}
