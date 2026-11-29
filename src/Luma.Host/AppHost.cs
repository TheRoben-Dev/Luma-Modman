using System.Text.Json;
using System.Text.Json.Serialization;
using Luma.Core;
using Luma.Core.Games;
using Luma.Host.Updates;

namespace Luma.Host;

/// <summary>Luma's own app settings.</summary>
public sealed record AppSettings
{
    /// <summary>UI theme id (see the app's theme list); unknown ids fall back to "dark".</summary>
    public string Theme { get; init; } = "dark";

    /// <summary>Accent colour per theme id (a swatch id from the app's list); missing = the theme's own.</summary>
    public Dictionary<string, string> Accents { get; init; } = new();

    /// <summary>Screen layout: "auto" (controller in Game Mode, desktop elsewhere), "controller" or "desktop".</summary>
    public string Layout { get; init; } = "auto";

    /// <summary>UI language code ("sv", "de"…); empty follows the system's language when Luma has it.</summary>
    public string Language { get; init; } = "";

    /// <summary>Turns off UI animations.</summary>
    public bool ReduceMotion { get; init; }

    /// <summary>CRT scanlines over the UI in any theme.</summary>
    public bool Crt { get; init; }

    /// <summary>CRT effect strength when <see cref="Crt"/> is on: 1 subtle, 2 medium, 3 strong.</summary>
    public int CrtLevel { get; init; } = 2;

    /// <summary>The theme's slow animated background behind the menus.</summary>
    public bool AnimatedBackground { get; init; } = true;

    /// <summary>Menu sounds, 0 (off) to 100.</summary>
    public int SoundVolume { get; init; } = 50;

    /// <summary>A light rumble on the pad for menu moves, presses and errors.</summary>
    public bool Haptics { get; init; } = true;

    /// <summary>Install the mod loaders and script extenders a mod needs by itself, when Luma can fetch them.</summary>
    public bool AutoLoaders { get; init; } = true;

    /// <summary>
    /// Set up Steam and Proton without asking: the Steam launch option that runs games through Luma (written
    /// while Steam is closed), DLL overrides in the game's prefix and runtimes loaders need there.
    /// </summary>
    public bool AutoSteamSetup { get; init; } = true;

    /// <summary>Check GitHub Releases for a new Luma version at startup.</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Last app version whose "What's new" was shown; null on a fresh install.</summary>
    public string? LastSeenVersion { get; init; }

    /// <summary>The game every tab works on ("steam:489830"); null = the first moddable one found.</summary>
    public string? ActiveGame { get; init; }
}

/// <summary>
/// Composition root shared by the Godot UI and the headless CLI (`luma`), so a game started from
/// Steam with Luma's launch wrapper goes through exactly the same code as the UI.
/// </summary>
public sealed class AppHost
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public AppPaths Paths { get; }
    public AppSettings Settings { get; private set; }
    public AppUpdater Updater { get; }
    public GameLibrary Games { get; }
    public CredentialStore Keys { get; }

    private readonly Lazy<ModSites> _sites;
    private readonly Lazy<DownloadQueue> _downloads;

    /// <summary>The mod sites (created on first use).</summary>
    public ModSites Sites => _sites.Value;

    /// <summary>The download queue (created on first use; the CLI never starts it).</summary>
    public DownloadQueue Downloads => _downloads.Value;

    /// <summary>Installed mods and deploying them, for every game.</summary>
    public ModManager Mods { get; }

    public AppHost(AppPaths? paths = null, HttpClient? http = null)
    {
        Paths = paths ?? new AppPaths();
        Directory.CreateDirectory(Paths.Config);
        Directory.CreateDirectory(Paths.Data);
        Settings = LoadJson<AppSettings>(Paths.SettingsFile) ?? new AppSettings();
        Updater = new AppUpdater(http);
        Games = new GameLibrary(Paths);
        Keys = new CredentialStore(Path.Combine(Paths.Config, "credentials.json"));
        _sites = new Lazy<ModSites>(() => new ModSites(Keys));
        _downloads = new Lazy<DownloadQueue>(() => new DownloadQueue(Paths));
        Mods = new ModManager(Paths, Games.Catalog);
    }

    /// <summary>The app's pid file, so `luma nxm` knows whether to start the app.</summary>
    public string PidFile => Path.Combine(Paths.Runtime, "luma-app.pid");

    /// <summary>The game the player is working on: the one they picked, else the first moddable one found.</summary>
    public Luma.Core.Detection.DetectedGame? ActiveGame =>
        Games.Find(Settings.ActiveGame) ?? Games.Games.FirstOrDefault(g => g.Profile.Moddable) ?? Games.Games.FirstOrDefault();

    public void SetActiveGame(string key) => SaveSettings(Settings with { ActiveGame = key });

    public void SaveSettings(AppSettings settings)
    {
        Settings = settings;
        SaveJson(Paths.SettingsFile, settings);
    }

    internal static T? LoadJson<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static void SaveJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, path, overwrite: true);
    }

    private bool _autoInstall;

    /// <summary>Installs each finished download for its game (the app turns this on at start).</summary>
    public void StartAutoInstall()
    {
        if (_autoInstall)
        {
            return;
        }
        _autoInstall = true;
        Downloads.Changed += item =>
        {
            if (item is { State: DownloadState.Done, Installed: false, InstallError: null, Path: not null })
            {
                Task.Run(() => InstallDownload(item));
            }
        };
    }

    /// <summary>Raised when Luma queues a loader by itself: the loader, and the mod that needs it (null when the game does).</summary>
    public event Action<LoaderInfo, string?>? LoaderQueued;

    /// <summary>
    /// Queues the newest official release of a loader (it installs like a mod). Returns null when
    /// it's already on its way or can't be fetched by Luma (installed from its website).
    /// </summary>
    public DownloadItem? QueueLoader(Luma.Core.Detection.DetectedGame game, LoaderInfo l)
    {
        if (!l.AutoInstall || Downloads.Items.Any(i => i.Site == "loader" && i.ModId == l.Id && i.Game == game.Key && i.State is DownloadState.Queued or DownloadState.Downloading))
        {
            return null;
        }
        var item = new DownloadItem
        {
            Site = "loader",
            Game = game.Key,
            ModId = l.Id,
            ModName = l.Name,
            PageUrl = LoaderPage(l),
        };
        return Downloads.Add(item, async ct =>
        {
            var (ticket, version, _) = await LoaderInstaller.LatestAsync(Sites.Http, l, game.Profile, ct);
            item.Version = version;
            return ticket;
        });
    }

    /// <summary>Queues every loader the game's mods need that isn't installed yet and Luma can fetch; returns them.</summary>
    public List<LoaderInfo> QueueMissingLoaders(Luma.Core.Detection.DetectedGame game, string? forMod = null)
    {
        var queued = new List<LoaderInfo>();
        foreach (var s in Mods.LoaderStatus(game).Where(s => s.Missing && s.Loader.AutoInstall))
        {
            if (QueueLoader(game, s.Loader) != null)
            {
                queued.Add(s.Loader);
                AppLog.Info($"{s.Loader.Name} queued for {game.Key}{(forMod != null ? $" ({forMod} needs it)" : "")}");
                LoaderQueued?.Invoke(s.Loader, s.NeededBy.FirstOrDefault() ?? forMod);
            }
        }
        return queued;
    }

    /// <summary>Something Luma did (or couldn't do) by itself for Steam or Proton: the message and whether it went well.</summary>
    public event Action<string, bool>? SetupNotice;

    private readonly HashSet<string> _runtimesBusy = new();

    /// <summary>False in short-lived processes (the CLI), which would end before a runtime install finishes.</summary>
    public bool RuntimesInBackground { get; set; } = true;

    /// <summary>
    /// Adds the Windows runtimes the game's installed loaders need (.NET Framework for Script Hook V .NET)
    /// to its Proton prefix, in the background. Returns true when it started.
    /// </summary>
    public bool SetUpRuntimes(Luma.Core.Detection.DetectedGame game)
    {
        if (!Settings.AutoSteamSetup || !RuntimesInBackground)
        {
            return false;
        }
        var state = Mods.Store(game).State;
        var installed = Mods.Loaders(game).Where(l => LoaderInstaller.Installed(game, l, state)).ToList();
        var missing = ProtonSetup.MissingRuntimes(game, installed);
        lock (_runtimesBusy)
        {
            if (missing.Count == 0 || !_runtimesBusy.Add(game.Key))
            {
                return false;
            }
        }
        var names = string.Join(" and ", missing.Select(ProtonSetup.RuntimeName));
        SetupNotice?.Invoke($"Adding {names} to {game.Title}'s Proton prefix. This takes a few minutes: leave the game closed.", true);
        Task.Run(() =>
        {
            try
            {
                var problem = ProtonSetup.InstallRuntimes(game, missing);
                SetupNotice?.Invoke(problem ?? $"{game.Title}'s Proton prefix has {names} now.", problem == null);
            }
            finally
            {
                lock (_runtimesBusy)
                {
                    _runtimesBusy.Remove(game.Key);
                }
            }
        });
        return true;
    }

    /// <summary>The `luma` helper Steam starts games through (luma-cli.exe on Windows); set by the app and the CLI.</summary>
    public string? CliPath { get; set; }

    private readonly HashSet<string> _steamWaiting = new();
    private readonly HashSet<string> _steamSet = new();

    /// <summary>True when starting the game from Steam goes through Luma (its launch option is set, or Luma just set it).</summary>
    public bool LaunchReady(Luma.Core.Detection.DetectedGame game)
    {
        lock (_steamWaiting)
        {
            return Luma.Core.Steam.SteamLaunchOptions.HasWrapper(game.Install.LaunchOptions) || _steamSet.Contains(game.Key);
        }
    }

    /// <summary>
    /// A game's launch option now waits for Steam to close. The app starts a helper then that writes it
    /// the moment the player closes or restarts Steam (Luma never closes Steam itself).
    /// </summary>
    public event Action<Luma.Core.Detection.DetectedGame>? SteamSetupWaiting;

    /// <summary>Games whose Steam launch option Luma writes the next time Steam is closed (game keys).</summary>
    public IReadOnlyCollection<string> SteamWaiting
    {
        get
        {
            lock (_steamWaiting)
            {
                return _steamWaiting.ToList();
            }
        }
    }

    /// <summary>
    /// For every game with mods: makes sure starting it from Steam runs it through Luma (the launch option,
    /// written while Steam is closed) and that its Proton prefix has what the loaders need. Returns how many
    /// launch options it wrote.
    /// </summary>
    public int SetUpSteam()
    {
        var set = Games.Games.Count(g => SetUpGame(g, notify: false) == LaunchSetup.Set);
        if (set > 0)
        {
            SetupNotice?.Invoke(set == 1 ? "Steam now starts your modded game through Luma." : $"Steam now starts {set} modded games through Luma.", true);
        }
        return set;
    }

    /// <summary>The Steam and Proton setup for one game (after its mods change).</summary>
    public LaunchSetup SetUpGame(Luma.Core.Detection.DetectedGame game, bool notify = true)
    {
        if (!Settings.AutoSteamSetup || CliPath == null)
        {
            return LaunchSetup.NotNeeded;
        }
        var hasMods = game.Profile.Moddable && Mods.Store(game).State.Mods.Count > 0;
        var result = ProtonSetup.EnsureLaunchOption(Paths.Home, game, CliPath, hasMods);
        var waitingNow = false;
        lock (_steamWaiting)
        {
            if (result == LaunchSetup.Set)
            {
                _steamSet.Add(game.Key);
            }
            if (result == LaunchSetup.WaitingForSteam)
            {
                if (_steamWaiting.Add(game.Key))
                {
                    waitingNow = true;
                }
            }
            else
            {
                _steamWaiting.Remove(game.Key);
            }
        }
        if (hasMods)
        {
            ProtonSetup.ApplyDllOverrides(game, Mods.DllOverrides(game));
            SetUpRuntimes(game);
        }
        if (waitingNow)
        {
            SteamSetupWaiting?.Invoke(game);
        }
        if (result == LaunchSetup.Set && notify)
        {
            SetupNotice?.Invoke($"Steam now starts {game.Title} through Luma, with your mods.", true);
        }
        return result;
    }

    /// <summary>A loader's download page: GitHub releases, its Nexus page or its homepage.</summary>
    public static string? LoaderPage(LoaderInfo l)
    {
        var (kind, rest) = l.Source.IndexOf(':') is var i and > 0 && !l.Source.StartsWith("http") ? (l.Source[..i], l.Source[(i + 1)..]) : ("url", l.Source);
        return kind switch
        {
            "github" => $"https://github.com/{rest}/releases/latest",
            "page" => rest,
            "nexus" when rest.Split('/') is [var domain, var id] => $"https://www.nexusmods.com/{domain}/mods/{id}",
            "thunderstore" => $"https://thunderstore.io/package/{rest}/",
            _ => l.Source.StartsWith("http") ? l.Source : null,
        };
    }

    private readonly object _installLock = new();

    /// <summary>Installs a finished download for the game it was fetched for.</summary>
    public void InstallDownload(DownloadItem item)
    {
        lock (_installLock)
        {
            if (item.Installed || item.Path == null)
            {
                return;
            }
            var game = Games.Find(item.Game);
            if (game == null)
            {
                item.InstallError = "Downloaded. Luma hasn't found the game it's for on this device, so it wasn't installed.";
                Downloads.Update(item);
                return;
            }
            try
            {
                Mods.Install(game, item.Path, new Luma.Core.Mods.InstalledMod
                {
                    Id = $"{item.Site}:{item.ModId}",
                    Site = item.Site,
                    ModId = item.ModId,
                    Name = item.ModName,
                    Author = item.Author,
                    Version = item.Version,
                    FileId = item.FileId,
                    PageUrl = item.PageUrl,
                    Dependencies = item.Dependencies,
                    Fomod = item.Fomod,
                }, onlyProfile: item.Profile);
                item.Installed = true;
                item.InstallError = null;
                item.NeedsOptions = false;
                if (item.Site != "loader" && Settings.AutoLoaders)
                {
                    QueueMissingLoaders(game, item.ModName);
                }
                SetUpGame(game);
            }
            catch (Luma.Core.Mods.FomodNeededException)
            {
                item.NeedsOptions = true;
                item.InstallError = "Has install options: choose them to install it.";
                AppLog.Info($"{item.ModName} has a FOMOD installer; waiting for the player's options");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                item.InstallError = e.Message;
                AppLog.Warn($"install failed: {item.ModName}: {e.Message}");
            }
            Downloads.Update(item);
        }
    }
}
