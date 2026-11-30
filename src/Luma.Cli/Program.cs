using Luma.Host;
using Luma.Host.Updates;

// Headless entry point (`luma`), including the Steam launch wrapper (`luma run -- %command%`)
// that links a game's enabled mods in before it starts and takes them out again after it exits.

return Cli.Run(args);

internal static class Cli
{
    private const string Usage = """
        Luma command line

          luma version                 show the installed version
          luma settings                print the settings file path and contents
          luma games                   scan for installed games Luma supports
          luma games --all             list every supported game (profiles)
          luma nxm <nxm://link>        hand a Nexus "Mod Manager Download" link to the app
          luma run [--game KEY] -- CMD start a game with its mods linked in, removed after it exits
                                       (Steam launch options: luma run -- %command%)
          luma deploy KEY              link a game's enabled mods in and leave them there
          luma undeploy KEY            take a game's mods out again
          luma mods KEY                list a game's mods in load order
          luma tool KEY [NAME]         run a tool (xEdit, LOOT…) with the mods in; no NAME lists them
          luma pack export KEY FILE [--full]
                                       save the active profile as a modpack (.lumapack): a
                                       download list, or --full with the mods that may be
                                       passed on inside
          luma pack import FILE        import a modpack into a new profile (downloads the rest)
          luma steam-add [--wait|--restart]
                                       add Luma to Steam with its art (--wait does it the
                                       moment you close or restart Steam yourself;
                                       --restart closes and restarts Steam around it)
          luma steam-setup [--wait|--restart]
                                       set Steam launch options and Proton prefixes up for
                                       every game with mods (--wait and --restart as above)

        Luma never downloads games, DRM bypasses or pirated content.
        """;

    /// <summary>The desktop integration commands (Linux): `games --json`, `open`, `install`.</summary>
    private const string LinuxUsage = """
        For desktops, launchers and file managers (Linux):

          luma games --json            the installed games as JSON: key, title, store
                                       (steam, heroic, lutris, flatpak), appId, moddable, folder
          luma open KEY                show that game's mods in Luma (starts it if needed)
          luma install ARCHIVE [--game KEY]
                                       hand a mod archive to Luma: it asks which game (preselected
                                       with --game, or when only one can be modded) and installs
                                       it only once you confirm in the window
        """;

    private const string Disclaimer = "Luma never downloads games, DRM bypasses or pirated content.";

    private static string FullUsage => Luma.Core.Platform.IsWindows ? Usage : Usage.Replace(Disclaimer, LinuxUsage.Trim('\n') + "\n\n" + Disclaimer);

    /// <summary>The --wait helpers log to logs/steam-helper.log next to the app's own log.</summary>
    private static void OpenHelperLog(AppHost host) => AppLog.Open(Path.Combine(host.Paths.Data, "logs"), "steam-helper.log");

    /// <summary>How long a --wait helper waits for the player to close or restart Steam.</summary>
    private static readonly TimeSpan WaitLimit = TimeSpan.FromHours(6);

    /// <summary>Starts Luma (next to this binary) unless it's already running; it picks up the link from its inbox.</summary>
    /// <param name="detach">Linux desktop requests: the app gets its own session and no stdio of ours, so a launcher
    /// that waits for this command's output isn't held until Luma closes.</param>
    private static void StartAppIfNeeded(AppHost host, bool detach = false, string saved = "Link saved. Luma picks it up the next time it starts.")
    {
        if (AppRunning(host))
        {
            return;
        }
        var app = Path.Combine(AppContext.BaseDirectory, Luma.Core.Platform.AppBinary);
        if (!File.Exists(app))
        {
            Console.WriteLine(saved);
        }
        else if (detach && !Luma.Core.Platform.IsWindows)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("""
                if command -v setsid >/dev/null 2>&1; then setsid -f "$0" </dev/null >/dev/null 2>&1; else "$0" </dev/null >/dev/null 2>&1 & fi
                """);
            psi.ArgumentList.Add(app);
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
        }
        else
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app) { UseShellExecute = false });
        }
    }

    private static bool AppRunning(AppHost host) =>
        File.Exists(host.PidFile) && int.TryParse(File.ReadAllText(host.PidFile).Trim(), out var pid) && Luma.Core.Platform.ProcessAlive(pid);

    /// <summary>A game key or profile id from the last scan, else a fresh scan that writes nothing.</summary>
    private static Luma.Core.Detection.DetectedGame? Known(AppHost host, string key) =>
        GameLibrary.Resolve(host.Games.Games, key) ?? GameLibrary.Resolve(host.Games.Scan(save: false), key);

    /// <summary>A detected game by key ("steam:489830") or profile id ("skyrimse").</summary>
    public static Luma.Core.Detection.DetectedGame FindGame(AppHost host, string key)
    {
        var games = host.Games.Games.Count > 0 ? host.Games.Games : host.Games.Scan();
        return GameLibrary.Resolve(games, key)
            ?? throw new ArgumentException($"no installed game \"{key}\" (see `luma games`)");
    }

    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(FullUsage);
            return args.Length == 0 ? 2 : 0;
        }
        try
        {
            if (!Luma.Core.Platform.IsWindows && args is ["games", "--json"])
            {
                // Same scan as `luma games`, but nothing is written: not even the cached list or Luma's folders.
                var library = new GameLibrary(new Luma.Core.AppPaths());
                Console.WriteLine(DesktopIntegration.GamesJson(library.Scan(save: false)));
                return 0;
            }
            var host = new AppHost { RuntimesInBackground = false };
            switch (args[0])
            {
                case "version":
                    Console.WriteLine(AppUpdater.DisplayVersion(AppUpdater.CurrentAppVersion()));
                    return 0;
                case "settings":
                    Console.WriteLine(host.Paths.SettingsFile);
                    Console.WriteLine(File.Exists(host.Paths.SettingsFile) ? File.ReadAllText(host.Paths.SettingsFile) : "(defaults)");
                    return 0;
                case "nxm" when args.Length > 1:
                    GameProcess.HideOwnConsole();
                    if (!NxmHandler.Drop(host.Paths, args[1]))
                    {
                        Console.Error.WriteLine("error: not a Nexus Mods download link");
                        return 1;
                    }
                    StartAppIfNeeded(host);
                    return 0;
                case "open" when !Luma.Core.Platform.IsWindows:
                {
                    var request = DesktopIntegration.ParseOpen(args[1..]);
                    var known = Known(host, request.Game!) != null;
                    if (!known)
                    {
                        Console.Error.WriteLine($"luma: no installed game \"{request.Game}\" (see `luma games`); opening the game list.");
                    }
                    DesktopIntegration.Drop(host.Paths, request);
                    StartAppIfNeeded(host, detach: true, saved: "Saved: Luma opens it the next time it starts.");
                    return known ? 0 : 1;
                }
                case "install" when !Luma.Core.Platform.IsWindows:
                {
                    var request = DesktopIntegration.ParseInstall(args[1..], Environment.CurrentDirectory);
                    request = request with { Archive = DesktopIntegration.CheckArchive(request.Archive!) };
                    if (request.Game != null && Known(host, request.Game) is not { Profile.Moddable: true })
                    {
                        Console.Error.WriteLine($"luma: \"{request.Game}\" isn't an installed game Luma can mod; Luma asks which game it's for.");
                    }
                    DesktopIntegration.Drop(host.Paths, request);
                    StartAppIfNeeded(host, detach: true, saved: "Saved: Luma asks about it the next time it starts.");
                    Console.WriteLine($"{Path.GetFileName(request.Archive)} handed to Luma: confirm the install in its window.");
                    return 0;
                }
                case "games" when args.Length > 1 && args[1] == "--all":
                    foreach (var g in host.Games.Catalog.Games)
                    {
                        var status = g.Moddable ? g.Loader ?? "no loader needed" : "not moddable";
                        Console.WriteLine($"{g.Id,-34} {g.Name}  [{status}; {string.Join(", ", g.Sites.Names())}]");
                    }
                    Console.WriteLine($"{host.Games.Catalog.Games.Count} games");
                    foreach (var p in host.Games.Catalog.Problems)
                    {
                        Console.Error.WriteLine("problem: " + p);
                    }
                    return 0;
                case "games":
                    foreach (var g in host.Games.Scan())
                    {
                        Console.WriteLine($"{g.Key,-24} {g.Title}");
                        Console.WriteLine($"    folder  {g.GameDir}");
                        if (!Luma.Core.Platform.IsWindows)
                        {
                            Console.WriteLine($"    prefix  {g.Install.Prefix ?? (g.Profile.Runtime == "native" ? "(native Linux build)" : "(not created yet: start the game once)")}");
                        }
                        if (!g.Profile.Moddable)
                        {
                            Console.WriteLine($"    not moddable: {g.Profile.NotModdable}");
                        }
                    }
                    return 0;
                case "steam-add":
                {
                    var dir = AppContext.BaseDirectory.TrimEnd('/', '\\');
                    var restart = args.Contains("--restart") && Luma.Core.Steam.SteamShortcuts.SteamRunning(host.Paths.Home);
                    using var waitLock = args.Contains("--wait") ? SteamSetup.TakeWaitLock(host.Paths.Runtime, "steam-add") : null;
                    if (args.Contains("--wait"))
                    {
                        if (waitLock == null)
                        {
                            return 0;
                        }
                        OpenHelperLog(host);
                        host.Games.Scan();
                        AppLog.Info("steam-add: waiting for Steam to close");
                        if (!SteamSetup.WaitForSteamToClose(host.Paths.Home, WaitLimit))
                        {
                            AppLog.Warn("steam-add: Steam didn't close in time; gave up");
                            return 1;
                        }
                        AppLog.Info("steam-add: Steam closed");
                    }
                    if (restart && !SteamSetup.CloseSteam(host.Paths.Home, TimeSpan.FromSeconds(30)))
                    {
                        Console.Error.WriteLine("error: Steam didn't close. Exit it yourself, then run this again.");
                        return 1;
                    }
                    var n = SteamSetup.Add(host.Paths.Home, dir);
                    Console.WriteLine($"Luma added to Steam ({n} account{(n == 1 ? "" : "s")}).");
                    // Steam is closed now: the moment to set the launch options of games with mods too.
                    if (waitLock == null)
                    {
                        host.Games.Scan();
                    }
                    host.CliPath = Path.Combine(dir, Luma.Core.Platform.CliBinary);
                    host.SetUpSteam();
                    if (restart)
                    {
                        SteamSetup.StartSteam();
                    }
                    return 0;
                }
                case "steam-setup":
                {
                    var dir = AppContext.BaseDirectory.TrimEnd('/', '\\');
                    host.CliPath = Path.Combine(dir, Luma.Core.Platform.CliBinary);
                    var restart = args.Contains("--restart") && Luma.Core.Steam.SteamShortcuts.SteamRunning(host.Paths.Home);
                    using var waitLock = args.Contains("--wait") ? SteamSetup.TakeWaitLock(host.Paths.Runtime, "steam-setup") : null;
                    host.SetupNotice += (text, _) => Console.WriteLine(text);
                    // Scan first, so the launch options go in within moments of Steam closing, before it's back.
                    host.Games.Scan();
                    if (args.Contains("--wait"))
                    {
                        // Another helper is already waiting for Steam: it does the same setup.
                        if (waitLock == null)
                        {
                            return 0;
                        }
                        OpenHelperLog(host);
                        AppLog.Info("steam-setup: waiting for Steam to close");
                        if (!SteamSetup.WaitForSteamToClose(host.Paths.Home, WaitLimit))
                        {
                            AppLog.Warn("steam-setup: Steam didn't close in time; gave up");
                            return 1;
                        }
                        AppLog.Info("steam-setup: Steam closed, writing launch options");
                    }
                    if (restart && !SteamSetup.CloseSteam(host.Paths.Home, TimeSpan.FromSeconds(60)))
                    {
                        Console.Error.WriteLine("error: Steam didn't close. Exit it yourself, then run this again.");
                        return 1;
                    }
                    var set = host.SetUpSteam();
                    foreach (var key in host.SteamWaiting)
                    {
                        Console.WriteLine($"{key}: Steam is running; close or restart Steam, or run `luma steam-setup --wait` and then restart it.");
                    }
                    Console.WriteLine($"Launch options set for {set} game{(set == 1 ? "" : "s")}.");
                    AppLog.Info($"steam-setup: launch options set for {set} game(s)");
                    if (restart && !Luma.Core.Steam.SteamShortcuts.SteamRunning(host.Paths.Home))
                    {
                        SteamSetup.StartSteam();
                    }
                    return 0;
                }
                case "clip-serve" when args.Length > 1:
                {
                    // Started by the app's copy: holds stdin's text as the clipboard on one X display.
                    var text = Console.In.ReadToEnd();
                    return X11Clipboard.Serve(args[1], text, TimeSpan.FromMinutes(30)) ? 0 : 1;
                }
                case "run":
                    GameProcess.HideOwnConsole();
                    return Launch.Run(host, args[1..]);
                case "deploy" when args.Length > 1:
                {
                    var g = FindGame(host, args[1]);
                    var m = host.Mods.Deploy(g);
                    Console.WriteLine($"{m.Files.Count} mod files linked into {g.Title}.");
                    return 0;
                }
                case "undeploy" when args.Length > 1:
                {
                    var g = FindGame(host, args[1]);
                    host.Mods.Undeploy(g);
                    Console.WriteLine($"Mods taken out of {g.Title}.");
                    return 0;
                }
                case "tool" when args.Length > 1:
                {
                    var g = FindGame(host, args[1]);
                    var tools = host.Mods.Store(g).State.Tools;
                    if (args.Length < 3)
                    {
                        foreach (var t in tools)
                        {
                            Console.WriteLine($"  {t.Name}: {t.Exe} {t.Args}");
                        }
                        return 0;
                    }
                    var tool = tools.FirstOrDefault(t => t.Name.Equals(args[2], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"No tool called {args[2]} for {g.Title}. Add it in the app (Mods → Tools).");
                    return ToolRunner.Run(host, g, tool);
                }
                case "mods" when args.Length > 1:
                {
                    var g = FindGame(host, args[1]);
                    var state = host.Mods.Store(g).State;
                    Console.WriteLine($"{g.Title}, profile {state.Active}{(host.Mods.IsDeployed(g) ? " (deployed)" : "")}");
                    foreach (var e in state.Order)
                    {
                        var mod = state.Find(e.Id);
                        Console.WriteLine($"  [{(e.Enabled ? "x" : " ")}] {mod?.Name ?? e.Id} {mod?.Version}");
                    }
                    return 0;
                }
                case "pack" when args.Length > 3 && args[1] == "export":
                {
                    var g = FindGame(host, args[2]);
                    var file = args[3].EndsWith(Luma.Core.Mods.ModPack.Extension, StringComparison.OrdinalIgnoreCase) ? args[3] : args[3] + Luma.Core.Mods.ModPack.Extension;
                    var r = PackImporter.Export(host, g, host.Mods.Store(g).State.Active, args.Contains("--full"), file);
                    Console.WriteLine($"Saved {r.File}: {r.Bundled} mods inside, {r.Listed} to download.");
                    foreach (var n in r.NotBundled)
                    {
                        Console.WriteLine($"  not inside (its site doesn't allow passing it on): {n}");
                    }
                    return 0;
                }
                case "pack" when args.Length > 2 && args[1] == "import":
                    return ImportPack(host, args[2]);
                default:
                    Console.Error.WriteLine(FullUsage);
                    return 2;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 1;
        }
    }

    private static int ImportPack(AppHost host, string file)
    {
        var pack = Luma.Core.Mods.ModPack.Read(file);
        var g = FindGame(host, pack.Game);
        host.StartAutoInstall();
        var r = PackImporter.Import(host, g, file);
        Console.WriteLine($"Profile \"{r.Profile}\" for {g.Title}: {r.Summary}.");
        // Wait for the queued downloads and their installs.
        var queued = host.Downloads.Items.Where(i => i.Profile == r.Profile).ToList();
        while (queued.Any(i => i.State is DownloadState.Queued or DownloadState.Downloading || (i.State == DownloadState.Done && !i.Installed && i.InstallError == null)))
        {
            Thread.Sleep(250);
        }
        foreach (var i in queued)
        {
            Console.WriteLine($"  {i.ModName}: {(i.Installed ? "installed" : i.InstallError ?? i.Error ?? i.State.ToString())}");
        }
        foreach (var m in r.Mods.Where(m => m.Outcome is PackModOutcome.Manual or PackModOutcome.Failed))
        {
            Console.WriteLine($"  {m.Mod.Name}: {m.Note}{(m.Mod.PageUrl != null ? $" ({m.Mod.PageUrl})" : "")}");
        }
        return r.Mods.Any(m => m.Outcome == PackModOutcome.Failed) || queued.Any(i => !i.Installed) ? 1 : 0;
    }
}
