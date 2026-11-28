using System.Diagnostics;
using Luma.Core;
using Luma.Core.Detection;
using Luma.Core.Games;
using Luma.Core.Steam;

namespace Luma.Host;

/// <summary>Where a game's Steam launch option stands after <see cref="ProtonSetup.EnsureLaunchOption"/>.</summary>
public enum LaunchSetup
{
    /// <summary>Not a Steam game, not moddable, or nothing to set up (no mods yet).</summary>
    NotNeeded,

    /// <summary>The launch option was there already.</summary>
    Ready,

    /// <summary>Luma just wrote it.</summary>
    Set,

    /// <summary>Steam is running, so it can't be written now: Luma writes it the next time Steam is closed.</summary>
    WaitingForSteam,

    /// <summary>Writing it failed (see the log).</summary>
    Failed,
}

/// <summary>
/// The Proton side of modding, done for the player: the DLL overrides proxy loaders need (written into
/// the game's prefix, so they hold however the game starts), the Steam launch option that runs the game
/// through `luma run`, and Windows runtimes some loaders need in the prefix (.NET Framework for Script
/// Hook V .NET and IV-SDK .NET), installed with Protontricks.
/// </summary>
public static class ProtonSetup
{
    /// <summary>True when the game runs in a Wine/Proton prefix here (Windows builds on Linux).</summary>
    public static bool UsesPrefix(DetectedGame game) =>
        !Platform.IsWindows && game.Profile.Runtime == "proton";

    /// <summary>Writes the overrides into the game's prefix (Linux, Windows builds, prefix created). Returns the ones it added.</summary>
    public static List<string> ApplyDllOverrides(DetectedGame game, IEnumerable<string> overrides)
    {
        if (!UsesPrefix(game) || game.Install.Prefix is not { } prefix || !Directory.Exists(prefix))
        {
            return [];
        }
        try
        {
            var changed = ProtonPrefix.AddDllOverrides(prefix, overrides);
            if (changed.Count > 0)
            {
                AppLog.Info($"proton: {game.Key} prefix now overrides {string.Join(", ", changed)}");
            }
            return changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"proton: couldn't write DLL overrides for {game.Key}: {e.Message}");
            return [];
        }
    }

    /// <summary>The wrapper part of the launch option, in front of %command%.</summary>
    public static string Wrapper(string cliPath) => $"\"{cliPath}\" run --";

    /// <summary>
    /// Makes sure starting the game from Steam goes through Luma: writes the launch option (keeping the
    /// player's own options) when the game has mods and Steam is closed.
    /// </summary>
    public static LaunchSetup EnsureLaunchOption(string home, DetectedGame game, string cliPath, bool hasMods)
    {
        if (game.Install.Source != GameSource.Steam || !game.Profile.Moddable || !hasMods || !File.Exists(cliPath))
        {
            return LaunchSetup.NotNeeded;
        }
        var wanted = SteamLaunchOptions.Merge(game.Install.LaunchOptions, Wrapper(cliPath), game.Profile.LaunchOptions);
        if (SteamLaunchOptions.HasWrapper(game.Install.LaunchOptions) && game.Install.LaunchOptions!.Contains(cliPath, StringComparison.Ordinal) &&
            (game.Profile.LaunchOptions == null || wanted == game.Install.LaunchOptions.Trim()))
        {
            return LaunchSetup.Ready;
        }
        if (Luma.Core.Steam.SteamShortcuts.SteamRunning(home))
        {
            return LaunchSetup.WaitingForSteam;
        }
        try
        {
            var n = SteamLaunchOptions.Set(home, game.Install.SourceId, current => SteamLaunchOptions.Merge(current, Wrapper(cliPath), game.Profile.LaunchOptions));
            AppLog.Info($"proton: Steam launch option for {game.Key} set in {n} account(s)");
            return LaunchSetup.Set;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            AppLog.Warn($"proton: couldn't set the launch option for {game.Key}: {e.Message}");
            return LaunchSetup.Failed;
        }
    }

    private static string DepsMarker(string prefix) => Path.Combine(prefix, "luma-runtimes.txt");

    /// <summary>The runtimes ("dotnet48") Luma already put in the prefix.</summary>
    public static HashSet<string> InstalledRuntimes(string prefix)
    {
        try
        {
            return File.Exists(DepsMarker(prefix))
                ? File.ReadAllLines(DepsMarker(prefix)).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The runtimes the game's installed loaders need that Luma hasn't put in its prefix yet.</summary>
    public static List<string> MissingRuntimes(DetectedGame game, IEnumerable<LoaderInfo> loaders)
    {
        if (!UsesPrefix(game) || game.Install.Prefix is not { } prefix || !Directory.Exists(prefix))
        {
            return [];
        }
        var have = InstalledRuntimes(prefix);
        return loaders.SelectMany(l => l.PrefixDeps).Distinct(StringComparer.OrdinalIgnoreCase).Where(d => !have.Contains(d)).ToList();
    }

    /// <summary>
    /// How to run winetricks verbs in the game's prefix: Protontricks (native or Flatpak) for Steam games,
    /// winetricks with WINEPREFIX for the others. Null when neither is installed.
    /// </summary>
    public static (string File, List<string> Args, Dictionary<string, string> Env)? TricksCommand(DetectedGame game, IReadOnlyList<string> verbs)
    {
        var quiet = new List<string> { "-q" };
        quiet.AddRange(verbs);
        if (game.Install.Source == GameSource.Steam)
        {
            if (Which("protontricks") is { } pt)
            {
                return (pt, new List<string> { "--no-bwrap", game.Install.SourceId }.Concat(quiet).ToList(), new());
            }
            if (Which("flatpak") is { } fp && FlatpakHas(fp, "com.github.Matoking.protontricks"))
            {
                return (fp, new List<string> { "run", "com.github.Matoking.protontricks", "--no-bwrap", game.Install.SourceId }.Concat(quiet).ToList(), new());
            }
        }
        if (Which("winetricks") is { } wt && game.Install.Prefix is { } prefix)
        {
            return (wt, quiet, new() { ["WINEPREFIX"] = prefix });
        }
        return null;
    }

    /// <summary>
    /// Installs the runtimes into the game's prefix (this takes minutes for .NET). Returns null when it
    /// worked, else what went wrong in words for the player. Run it while the game isn't running.
    /// </summary>
    public static string? InstallRuntimes(DetectedGame game, IReadOnlyList<string> verbs, CancellationToken ct = default)
    {
        if (verbs.Count == 0 || game.Install.Prefix is not { } prefix)
        {
            return null;
        }
        if (TricksCommand(game, verbs) is not { } cmd)
        {
            return $"{game.Title} needs {string.Join(" and ", verbs.Select(RuntimeName))} in its Proton prefix. Install Protontricks (it's in Bazzite and on Flathub) and Luma adds it by itself next time.";
        }
        AppLog.Info($"proton: installing {string.Join(", ", verbs)} into {game.Key}'s prefix ({cmd.File} {string.Join(' ', cmd.Args)})");
        try
        {
            var psi = new ProcessStartInfo(cmd.File) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in cmd.Args)
            {
                psi.ArgumentList.Add(a);
            }
            foreach (var (k, v) in cmd.Env)
            {
                psi.Environment[k] = v;
            }
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync(ct);
            _ = p.StandardOutput.ReadToEndAsync(ct);
            p.WaitForExitAsync(ct).GetAwaiter().GetResult();
            if (p.ExitCode != 0)
            {
                var tail = string.Join(' ', (err.IsCompleted ? err.Result : "").Split('\n').Where(l => l.Trim().Length > 0).TakeLast(3));
                AppLog.Warn($"proton: runtimes for {game.Key} failed ({p.ExitCode}): {tail}");
                return $"Adding {string.Join(" and ", verbs.Select(RuntimeName))} to {game.Title}'s Proton prefix failed. Start the game once from Steam (so its prefix is complete), then Luma tries again.";
            }
            var have = InstalledRuntimes(prefix);
            have.UnionWith(verbs);
            File.WriteAllLines(DepsMarker(prefix), have.Order());
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            AppLog.Warn($"proton: runtimes for {game.Key}: {e.Message}");
            return $"Couldn't add {string.Join(" and ", verbs.Select(RuntimeName))} to {game.Title}'s Proton prefix: {e.Message}";
        }
    }

    /// <summary>"dotnet48" → ".NET Framework 4.8".</summary>
    public static string RuntimeName(string verb) => verb.ToLowerInvariant() switch
    {
        "dotnet48" => ".NET Framework 4.8",
        "dotnet472" => ".NET Framework 4.7.2",
        "vcrun2022" => "the Visual C++ runtime",
        "vcrun2019" => "the Visual C++ runtime",
        "d3dx9" => "DirectX 9 extras",
        "xact" => "XAudio (XACT)",
        _ => verb,
    };

    private static string? Which(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var f = Path.Combine(dir, name);
            if (File.Exists(f))
            {
                return f;
            }
        }
        return null;
    }

    private static bool FlatpakHas(string flatpak, string app)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(flatpak, ["info", app]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(5000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
