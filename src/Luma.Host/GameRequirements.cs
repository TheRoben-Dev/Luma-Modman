using System.Diagnostics;
using Luma.Core;
using Luma.Core.Detection;
using Luma.Core.Games;

namespace Luma.Host;

/// <summary>
/// What a game needs before its mods work (<see cref="GameProfile.Requires"/>): GTA San Andreas' 1.0
/// program. Luma checks it, and can fetch the program that fixes it from its GitHub releases and start it.
/// </summary>
public static class GameRequirements
{
    private static readonly HttpClient Http = MakeClient();

    private static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Luma-Modman");
        return c;
    }

    /// <summary>The game's requirement when it isn't met yet, else null.</summary>
    public static GameRequirement? Missing(DetectedGame game) =>
        game.Profile.Requires is { File.Length: > 0 } r && game.Profile.Moddable && Directory.Exists(game.GameDir) && !File.Exists(Path.Combine(game.GameDir, r.File)) ? r : null;

    /// <summary>The release file of the fixing program for this computer, or null when there's none.</summary>
    public static string? Asset(GameRequirement r) => Platform.IsWindows ? r.WindowsAsset : r.LinuxAsset;

    /// <summary>True when Luma can fetch and start the fixing program itself.</summary>
    public static bool CanFetch(GameRequirement r) => r.Tool?.StartsWith("github:", StringComparison.Ordinal) == true && Asset(r) != null;

    /// <summary>Downloads the newest release of the fixing program (kept for next time). Returns its path.</summary>
    public static async Task<string> FetchAsync(AppHost host, GameRequirement r, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var info = new LoaderInfo { Id = "tool", Name = r.ToolName, Source = r.Tool!, Asset = Asset(r) };
        var (ticket, _, _) = await LoaderInstaller.LatestAsync(host.Sites.Http, info, null, ct);
        var dir = Path.Combine(host.Paths.Data, "tools", Luma.Core.Sources.Text.SafeFileName(r.Tool!["github:".Length..].Replace('/', '-')));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, ticket.FileName);
        if (File.Exists(file) && (ticket.Size <= 0 || new FileInfo(file).Length == ticket.Size))
        {
            return file;
        }
        using var resp = await Http.GetAsync(ticket.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? ticket.Size;
        var tmp = file + ".part";
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(tmp))
        {
            var buf = new byte[1 << 16];
            long got = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                got += n;
                if (total > 0)
                {
                    progress?.Report((double)got / total);
                }
            }
        }
        File.Move(tmp, file, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        AppLog.Info($"requirements: fetched {ticket.FileName} for {r.Title}");
        return file;
    }

    /// <summary>Starts the fixing program on its own (an AppImage runs without FUSE too).</summary>
    public static void Start(string file)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)! };
        psi.Environment["APPIMAGE_EXTRACT_AND_RUN"] = "1";
        Process.Start(psi);
    }
}
