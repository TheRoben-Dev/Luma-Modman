using System.Text.Json;
using System.Text.Json.Serialization;
using Luma.Core;
using Luma.Core.Detection;

namespace Luma.Host;

/// <summary>
/// What a Linux desktop (a launcher, a file manager's "Open with", a Plasma or GNOME extension)
/// calls Luma with: `luma games --json`, `luma open KEY` and `luma install ARCHIVE [--game KEY]`.
/// The CLI drops a request into an inbox folder, like `luma nxm`; the app picks it up, or is
/// started and picks it up then. Nothing is installed without the player confirming in the window.
/// </summary>
public static class DesktopIntegration
{
    /// <summary>One installed game as `luma games --json` prints it.</summary>
    public sealed record GameEntry(
        [property: JsonPropertyName("key")] string Key,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("store")] string Store,
        [property: JsonPropertyName("appId")] string? AppId,
        [property: JsonPropertyName("moddable")] bool Moddable,
        [property: JsonPropertyName("folder")] string Folder);

    private static readonly JsonSerializerOptions ListJson = new()
    {
        WriteIndented = true,
        // appId is always there, null for games that aren't from Steam.
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// "steam", "heroic" (Epic, GOG, Amazon), "lutris", or "flatpak" when the launcher the game
    /// was found in is the Flatpak one (Steam, Heroic or Lutris from Flathub).
    /// </summary>
    public static string Store(InstalledGame install) =>
        install.Packaging == "flatpak" ? "flatpak" : install.Source switch
        {
            GameSource.Steam => "steam",
            GameSource.Lutris => "lutris",
            _ => "heroic",
        };

    public static GameEntry Entry(DetectedGame g) => new(
        g.Key,
        g.Title,
        Store(g.Install),
        g.Install.Source == GameSource.Steam ? g.Install.SourceId : null,
        g.Profile.Moddable,
        g.GameDir);

    /// <summary>The JSON array `luma games --json` prints, in the scan's order.</summary>
    public static string GamesJson(IEnumerable<DetectedGame> games) =>
        JsonSerializer.Serialize(games.Select(Entry).ToList(), ListJson);

    // ---- requests from the command line to the app ----

    public const string OpenAction = "open";
    public const string InstallAction = "install";

    /// <summary>A request for the app: open a game's mods, or install an archive (after the player confirms).</summary>
    public sealed record Request
    {
        [JsonPropertyName("action")] public string Action { get; init; } = "";

        /// <summary>Game key ("steam:489830") or profile id ("skyrimse"); for install, optional.</summary>
        [JsonPropertyName("game")] public string? Game { get; init; }

        /// <summary>Install only: the archive's absolute path.</summary>
        [JsonPropertyName("archive")] public string? Archive { get; init; }
    }

    /// <summary>`luma open KEY`. Throws <see cref="ArgumentException"/> with a usage line when it's wrong.</summary>
    public static Request ParseOpen(IReadOnlyList<string> args)
    {
        if (args.Count != 1 || args[0].StartsWith('-') || args[0].Trim().Length == 0)
        {
            throw new ArgumentException("usage: luma open <game-key>   (keys: luma games)");
        }
        return new Request { Action = OpenAction, Game = args[0].Trim() };
    }

    /// <summary>
    /// `luma install ARCHIVE [--game KEY]` (the option may come first; `--game=KEY` works too).
    /// The archive is made absolute against <paramref name="cwd"/>, since the app runs elsewhere.
    /// Only the arguments are checked here; <see cref="CheckArchive"/> looks at the file.
    /// </summary>
    public static Request ParseInstall(IReadOnlyList<string> args, string cwd)
    {
        const string usage = "usage: luma install <archive> [--game <game-key>]";
        string? archive = null, game = null;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "--game")
            {
                if (game != null || i + 1 >= args.Count || args[i + 1].StartsWith('-') || args[i + 1].Trim().Length == 0)
                {
                    throw new ArgumentException(usage);
                }
                game = args[++i].Trim();
            }
            else if (a.StartsWith("--game=", StringComparison.Ordinal))
            {
                if (game != null || a.Length == "--game=".Length)
                {
                    throw new ArgumentException(usage);
                }
                game = a["--game=".Length..].Trim();
            }
            else if (a == "--")
            {
                // Everything after -- is the archive (a name that starts with a dash).
                if (archive != null || i + 2 != args.Count)
                {
                    throw new ArgumentException(usage);
                }
                archive = args[++i];
            }
            else if (a.StartsWith('-') || archive != null || a.Length == 0)
            {
                throw new ArgumentException(usage);
            }
            else
            {
                archive = a;
            }
        }
        if (archive == null)
        {
            throw new ArgumentException(usage);
        }
        // A file manager may hand over a file:// URI.
        if (archive.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(archive, UriKind.Absolute, out var uri))
        {
            archive = uri.LocalPath;
        }
        return new Request { Action = InstallAction, Game = game, Archive = Path.GetFullPath(archive, cwd) };
    }

    /// <summary>
    /// The archive to install: it must exist and be one Luma unpacks. A later part of a split
    /// archive (x.part2.rar, x.7z.002) becomes its first part, like a drop on the window.
    /// </summary>
    public static string CheckArchive(string path)
    {
        if (Directory.Exists(path))
        {
            throw new ArgumentException($"{path} is a folder. Drop a mod folder on Luma's window, or pass an archive.");
        }
        if (!File.Exists(path))
        {
            throw new ArgumentException($"no such file: {path}");
        }
        if (!Luma.Core.Mods.Archive.IsArchive(path))
        {
            throw new ArgumentException($"{Path.GetFileName(path)} isn't an archive Luma can unpack ({string.Join(", ", Luma.Core.Mods.Archive.Extensions)}).");
        }
        return Luma.Core.Mods.Archive.IsLaterPart(path) ? Luma.Core.Mods.Archive.FirstPart(path) : path;
    }

    public static string Inbox(AppPaths paths) => Path.Combine(paths.Data, "app-inbox");

    /// <summary>Queues a request for the app (written whole, then renamed, so the app never reads half a file).</summary>
    public static void Drop(AppPaths paths, Request request)
    {
        var dir = Inbox(paths);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{DateTime.UtcNow.Ticks}-{Guid.NewGuid().ToString("N")[..6]}.json");
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(request));
        File.Move(file + ".tmp", file);
    }

    /// <summary>Requests waiting in the inbox, oldest first; each file is removed as it is read. Unreadable ones are dropped.</summary>
    public static List<Request> Take(AppPaths paths)
    {
        var dir = Inbox(paths);
        var list = new List<Request>();
        if (!Directory.Exists(dir))
        {
            return list;
        }
        foreach (var f in Directory.EnumerateFiles(dir, "*.json").Order())
        {
            try
            {
                var r = JsonSerializer.Deserialize<Request>(File.ReadAllText(f));
                File.Delete(f);
                if (r is { Action: OpenAction, Game.Length: > 0 } or { Action: InstallAction, Archive.Length: > 0 })
                {
                    list.Add(r);
                }
                else
                {
                    AppLog.Warn($"app inbox: ignored {Path.GetFileName(f)}");
                }
            }
            catch (JsonException)
            {
                AppLog.Warn($"app inbox: unreadable {Path.GetFileName(f)}");
                TryDelete(f);
            }
            catch (IOException)
            {
            }
        }
        return list;
    }

    private static void TryDelete(string f)
    {
        try
        {
            File.Delete(f);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// The game an archive install starts with: the one asked for (when it's installed and
    /// moddable), else the only moddable game installed; null means the player picks.
    /// </summary>
    public static DetectedGame? Preselect(IReadOnlyList<DetectedGame> games, string? key)
    {
        if (key != null && GameLibrary.Resolve(games, key) is { Profile.Moddable: true } asked)
        {
            return asked;
        }
        var moddable = games.Where(g => g.Profile.Moddable).ToList();
        return moddable.Count == 1 ? moddable[0] : null;
    }
}
