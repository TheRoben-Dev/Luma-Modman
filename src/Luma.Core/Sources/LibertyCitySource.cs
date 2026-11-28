using System.Collections.Concurrent;
using System.Net;
using Luma.Core.Games;

namespace Luma.Core.Sources;

/// <summary>
/// LibertyCity.net: a big GTA mod archive. Lists, search and mod pages are read from the site's pages.
/// The site hands out files only on its own page (a wait, a browser check and sometimes a queue), so
/// downloads open there and the player adds the file to Luma; Luma never works around that.
/// Mod ids are the page path without ".html" ("gta-san-andreas/4485-skin-selector-v2.1").
/// </summary>
public sealed class LibertyCitySource(HttpGate http, string baseUrl = "https://libertycity.net") : IModSource
{
    public string Id => "libertycity";
    public string Name => "LibertyCity";
    public bool Ready => true;

    /// <summary>Downloads happen on the site itself, in the player's browser.</summary>
    public static bool BrowserDownloads => true;

    public bool Carries(GameProfile game) => game.Sites.LibertyCity != null;

    private static string Section(GameProfile game) => game.Sites.LibertyCity ?? throw new InvalidOperationException($"{game.Name} isn't on LibertyCity.");

    private readonly ConcurrentDictionary<string, string> _searchCat = new();

    public async Task<IReadOnlyList<ModCategory>> CategoriesAsync(GameProfile game, CancellationToken ct = default)
    {
        var g = Section(game);
        var html = await http.GetStringAsync($"{baseUrl}/files/{g}/", ct: ct);
        RememberSearchCat(g, html);
        return ParseCategories(html, g);
    }

    private void RememberSearchCat(string section, string html)
    {
        var cat = Html.Find(html, @"<input[^>]*name=""cat""[^>]*value=""(\d+)""");
        if (cat.Length == 0)
        {
            cat = Html.Find(html, @"<input[^>]*value=""(\d+)""[^>]*name=""cat""");
        }
        if (cat.Length > 0)
        {
            _searchCat[section] = cat;
        }
    }

    public static List<ModCategory> ParseCategories(string html, string section) =>
        System.Text.RegularExpressions.Regex.Matches(html, $@"<a [^>]*href=""/files/{System.Text.RegularExpressions.Regex.Escape(section)}/([a-z0-9-]+)/""[^>]*>(.*?)</a>",
                System.Text.RegularExpressions.RegexOptions.Singleline)
            .Select(m => (Slug: m.Groups[1].Value, Name: Html.Text(m.Groups[2].Value)))
            .Where(c => c.Slug is not ("top-files" or "authors" or "modlists" or "video" or "multiplayer") && !c.Slug.StartsWith("page-") && !c.Slug.StartsWith("sort-") && c.Name.Length > 0)
            .DistinctBy(c => c.Slug)
            .Select(c => new ModCategory(c.Slug, c.Name))
            .ToList();

    public string ListUrl(GameProfile game, ModQuery q)
    {
        var g = Section(game);
        var sort = q.Sort == ModSort.Popular ? "sort-hitsD/" : "sort-dateD/";
        var page = q.Page > 0 ? $"page-{q.Page + 1}/" : "";
        return $"{baseUrl}/files/{g}/{(q.Category != null ? q.Category + "/" : "")}{sort}{page}";
    }

    public async Task<IReadOnlyList<ModSummary>> SearchAsync(GameProfile game, ModQuery q, CancellationToken ct = default)
    {
        var g = Section(game);
        string url;
        if (q.Text.Trim().Length > 0)
        {
            if (!_searchCat.ContainsKey(g))
            {
                RememberSearchCat(g, await http.GetStringAsync($"{baseUrl}/files/{g}/", ct: ct));
            }
            var cat = _searchCat.TryGetValue(g, out var c) ? "&cat=" + c : "";
            url = $"{baseUrl}/files/search/?search_text={Uri.EscapeDataString(q.Text.Trim())}{cat}&cstart={q.Page + 1}";
        }
        else
        {
            url = ListUrl(game, q);
        }
        var list = ParseList(await http.GetStringAsync(url, ct: ct), g);
        return q.Text.Trim().Length > 0 && q.Category != null ? list.Where(m => m.Categories.Contains(q.Category) || m.Id.StartsWith($"{g}/{q.Category}/", StringComparison.Ordinal)).ToList() : list;
    }

    public List<ModSummary> ParseList(string html, string section)
    {
        var list = new List<ModSummary>();
        foreach (var b in Html.Blocks(html, "<div class=\"fileblock"))
        {
            var href = Html.Find(b, @"<a class=""a_title[^""]*""\s+href=""([^""]+)\.html""");
            if (href.Length == 0)
            {
                continue;
            }
            var id = PathId(href);
            var name = Html.Text(Html.Find(b, @"<a class=""a_title[^""]*""[^>]*>(.*?)</a>"));
            var cats = Html.FindAll(b, $@"href=""/files/{System.Text.RegularExpressions.Regex.Escape(section)}/([a-z0-9-]+)/""");
            list.Add(new ModSummary
            {
                Site = Id,
                Id = id,
                Name = name,
                Author = Html.Text(Html.Find(b, @"Author:</span>\s*<div class=""p_value""[^>]*>(.*?)</div>")),
                Summary = Html.Text(Html.Find(b, @"<div class=""description""[^>]*>(.*?)</div>")),
                IconUrl = Html.Find(b, @"<img [^>]*src=""(https?://[^""]+)""") is { Length: > 0 } img ? img : null,
                Downloads = Html.Number(Html.Find(b, @"Downloads:</span>\s*<div class=""p_value"">([^<]*)<")),
                Updated = Html.FindAll(b, @"Uploaded:</span>\s*<div class=""p_value"">([^<]+)<").Select(Html.Date).FirstOrDefault(d => d != null),
                Categories = cats.Distinct().ToList(),
                PageUrl = $"{baseUrl}/files/{id}.html",
            });
        }
        return list;
    }

    /// <summary>"https://libertycity.net/files/gta-san-andreas/4485-x" → "gta-san-andreas/4485-x".</summary>
    private static string PathId(string href)
    {
        var at = href.IndexOf("/files/", StringComparison.Ordinal);
        return (at >= 0 ? href[(at + "/files/".Length)..] : href.TrimStart('/')).TrimEnd('/');
    }

    public async Task<ModDetails> DetailsAsync(GameProfile game, string modId, CancellationToken ct = default)
    {
        var html = await http.GetStringAsync($"{baseUrl}/files/{modId}.html", ct: ct);
        return ParseDetails(html, modId);
    }

    public ModDetails ParseDetails(string html, string modId)
    {
        var name = Html.Text(System.Text.RegularExpressions.Regex.Replace(Html.Find(html, @"<h1 class=""title""[^>]*>(.*?)</h1>"), "<i[^>]*>.*?</i>", "", System.Text.RegularExpressions.RegexOptions.Singleline));
        var info = Html.Find(html, @"<div class=""file_info_table"">(.*?)<div class=""rate_file_table");
        string Row(string label) => Html.Text(Html.Find(info, $@"<div class=""gp1"">{label}:</div>\s*<div class=""gp[23][^""]*"">(.*?)</div>\s*</div>"));
        var uploaded = Html.Date(Html.Find(info, @"<time datetime=""([\d-]+)""")) ?? Html.Date(Row("Uploaded"));
        var updated = Html.Date(Row("Updated")) ?? uploaded;
        var files = new List<ModFile>();
        foreach (var b in Html.Blocks(html, "<li class=\"internal\">"))
        {
            var v2 = Html.Find(b, @"v2=(\d+)&(?:amp;)?lid=");
            if (v2.Length == 0)
            {
                continue;
            }
            var note = Html.Text(Html.Find(b, @"<div class=""filenote"">(.*?)</div>"));
            var date = Html.Date(Html.Text(Html.Find(b, @"<div class=""fdate"">(.*?)</div>"))) ?? updated;
            files.Add(new ModFile
            {
                Id = v2,
                Name = note.Length > 0 ? $"{name} {note}" : name,
                Version = note.Length > 0 ? note : date?.ToString("yyyy-MM-dd") ?? "",
                FileName = Html.Text(Html.Find(b, @"class=""filename"">(.*?)</span>")),
                Size = Html.Size(Html.Find(b, @"title=""Download \(([^)]*)\)""")),
                Date = date,
            });
        }
        if (files.Count == 0)
        {
            files.Add(new ModFile { Id = "0", Name = name, Version = updated?.ToString("yyyy-MM-dd") ?? "", Size = Html.Size(Row("Size")), Date = updated });
        }
        var shots = Html.FindAll(html, @"<ul class=""slideGallery""[^>]*>(.*?)</ul>").SelectMany(g => Html.FindAll(g, @"data-src=""([^""]+)""")).Distinct().ToList();
        // The description runs until the share box; ad slots inside it are dropped.
        var desc = Html.Find(html, @"<div id=['""]file-id-\d+['""] class=""description_text"">(.*?)<div class=""share""");
        desc = System.Text.RegularExpressions.Regex.Replace(desc, @"<div class=""banner_in_news"">.*?</a></div>", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        var votes = Html.Find(html, @"data-plus=""(\d+)""");
        var summary = new ModSummary
        {
            Site = Id,
            Id = modId,
            Name = name,
            Author = Html.Text(Html.Find(info, @"<div class=""files_authors_full[^""]*""[^>]*>(.*?)</div>")) is { Length: > 0 } a ? a : Row("Author"),
            Summary = WebUtility.HtmlDecode(Html.Find(html, @"<meta name=""description"" content=""([^""]*)""")),
            IconUrl = shots.FirstOrDefault(),
            Downloads = Html.Number(Html.Find(html, @"UserDownloads:(\d+)")),
            Likes = Html.Number(votes),
            Created = uploaded,
            Updated = updated,
            Categories = Html.FindAll(Html.Find(html, @"<div class=""gp2 cat"">(.*?)</div>"), @"<a [^>]*>(.*?)</a>").Skip(1).Select(Html.Text).ToList(),
            PageUrl = $"{baseUrl}/files/{modId}.html",
        };
        return new ModDetails
        {
            Mod = summary,
            Description = Text.Plain(desc.Length > 0 ? desc : summary.Summary),
            Screenshots = shots,
            Files = files,
        };
    }

    public Task<DownloadTicket> DownloadAsync(GameProfile game, string modId, ModFile file, CancellationToken ct = default) =>
        throw new DownloadNotAllowedException(
            "LibertyCity hands out files only on its own page. Download it there, then add the file to Luma with \"Add a mod from a file\".",
            $"{baseUrl}/files/{modId}.html");
}
