using System.Text.RegularExpressions;
using Luma.Core.Detection;

namespace Luma.Core.Steam;

/// <summary>
/// Writes a game's Steam launch options (localconfig.vdf, every account), so starting the game from
/// Steam goes through `luma run` without the player pasting anything. Steam keeps its own copy of
/// the file in memory and writes it back when it exits, so this only works while Steam is closed.
/// </summary>
public static partial class SteamLaunchOptions
{
    /// <summary>True when the options already start the game through Luma's wrapper.</summary>
    public static bool HasWrapper(string? options) =>
        options != null && Wrapper().IsMatch(options);

    /// <summary>
    /// The player's options with Luma's wrapper (<paramref name="wrapper"/>, as in `"…/luma" run --`) put
    /// in front of %command%. Whatever else is there stays: environment variables before %command%, game
    /// arguments after it. An older wrapper (Luma moved) is replaced. <paramref name="extra"/> are game
    /// arguments the profile wants, added when missing.
    /// </summary>
    public static string Merge(string? existing, string wrapper, string? extra = null)
    {
        var s = (existing ?? "").Trim();
        s = Wrapper().Replace(s, "").Trim();
        s = Regex.Replace(s, @"\s{2,}", " ");
        string result;
        if (s.Contains("%command%", StringComparison.Ordinal))
        {
            var at = s.IndexOf("%command%", StringComparison.Ordinal);
            result = (s[..at] + wrapper + " " + s[at..]).Trim();
        }
        else
        {
            result = (wrapper + " %command% " + s).Trim();
        }
        foreach (var arg in (extra ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!result.Split(' ').Contains(arg))
            {
                result += " " + arg;
            }
        }
        return result;
    }

    /// <summary>
    /// Sets the options of <paramref name="appId"/> to <paramref name="update"/>(current) in every
    /// account's localconfig.vdf. Returns the number of files changed. Throws when Steam is running.
    /// </summary>
    public static int Set(string home, string appId, Func<string?, string> update)
    {
        if (SteamShortcuts.SteamRunning(home))
        {
            throw new InvalidOperationException("Steam is running: it would overwrite the launch options when it exits.");
        }
        var changed = 0;
        foreach (var dir in SteamShortcuts.AccountConfigDirs(home))
        {
            var file = Path.Combine(dir, "localconfig.vdf");
            if (!File.Exists(file))
            {
                continue;
            }
            var doc = KeyValues.ParseFile(file);
            var apps = doc.GetOrAddMap("UserLocalConfigStore").GetOrAddMap("Software").GetOrAddMap("Valve").GetOrAddMap("Steam").GetOrAddMap("apps");
            var app = apps.GetOrAddMap(appId);
            var current = app.Str("LaunchOptions");
            var next = update(current);
            if (next == current)
            {
                continue;
            }
            app.SetStr("LaunchOptions", next);
            var backup = file + ".luma-backup";
            if (!File.Exists(backup))
            {
                File.Copy(file, backup);
            }
            var tmp = file + ".luma-tmp";
            File.WriteAllText(tmp, doc.ToText());
            File.Move(tmp, file, overwrite: true);
            changed++;
        }
        return changed;
    }

    /// <summary>`"/path/to/luma" run --` or `/path/luma-cli.exe run --` (quoted or not), with an optional `--game KEY`.</summary>
    [GeneratedRegex(@"(""[^""]*luma[^""]*""|\S*luma\S*)\s+run(\s+--game\s+\S+)?\s+--(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Wrapper();
}
