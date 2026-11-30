using System.Text.Json;
using Luma.Core.Detection;
using Luma.Core.Games;
using Luma.Host;
using Luma.Host.Updates;
using Xunit;

namespace Luma.Core.Tests;

/// <summary>`luma games --json`, `luma open`, `luma install` and the packaged-copy switch.</summary>
public class DesktopIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-desk-" + Guid.NewGuid().ToString("N")[..8]);

    public DesktopIntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static GameProfile Profile(string id, string name, string? notModdable = null) =>
        new() { Id = id, Name = name, Steam = [1], ModsPath = "mods", NotModdable = notModdable, Sites = new SiteIds() };

    private static DetectedGame Game(string id, string name, GameSource source, string sourceId, string packaging = "native", string? notModdable = null) =>
        new()
        {
            Profile = Profile(id, name, notModdable),
            Install = new InstalledGame { Source = source, SourceId = sourceId, Packaging = packaging, InstallDir = "/games/" + id },
            GameDir = "/games/" + id,
        };

    private static readonly DetectedGame Skyrim = Game("skyrimse", "Skyrim Special Edition", GameSource.Steam, "489830");
    private static readonly DetectedGame Valheim = Game("valheim", "Valheim", GameSource.Steam, "892970", packaging: "flatpak");
    private static readonly DetectedGame Cyberpunk = Game("cyberpunk2077", "Cyberpunk 2077", GameSource.Gog, "1423049311");
    private static readonly DetectedGame Witcher = Game("witcher3", "The Witcher 3", GameSource.Lutris, "the-witcher-3");
    private static readonly DetectedGame Online = Game("onlinegame", "Some Online Game", GameSource.Epic, "Fn", notModdable: "anti-cheat bans mods");

    [Fact]
    public void GamesJsonHasExactlyTheAgreedShape()
    {
        var json = DesktopIntegration.GamesJson([Skyrim, Valheim, Cyberpunk, Witcher, Online]);
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, arr.ValueKind);
        Assert.Equal(5, arr.GetArrayLength());
        foreach (var e in arr.EnumerateArray())
        {
            Assert.Equal(["appId", "folder", "key", "moddable", "store", "title"], e.EnumerateObject().Select(p => p.Name).Order().ToArray());
            Assert.Equal(JsonValueKind.String, e.GetProperty("key").ValueKind);
            Assert.Equal(JsonValueKind.String, e.GetProperty("title").ValueKind);
            Assert.Contains(e.GetProperty("store").GetString(), new[] { "steam", "heroic", "lutris", "flatpak" });
            Assert.True(e.GetProperty("appId").ValueKind is JsonValueKind.String or JsonValueKind.Null);
            Assert.True(e.GetProperty("moddable").ValueKind is JsonValueKind.True or JsonValueKind.False);
            Assert.Equal(JsonValueKind.String, e.GetProperty("folder").ValueKind);
        }

        var sky = arr[0];
        Assert.Equal("steam:489830", sky.GetProperty("key").GetString());
        Assert.Equal("Skyrim Special Edition", sky.GetProperty("title").GetString());
        Assert.Equal("steam", sky.GetProperty("store").GetString());
        Assert.Equal("489830", sky.GetProperty("appId").GetString());
        Assert.True(sky.GetProperty("moddable").GetBoolean());
        Assert.Equal("/games/skyrimse", sky.GetProperty("folder").GetString());

        // Flatpak Steam: the store says flatpak, the Steam app id is still there.
        Assert.Equal("flatpak", arr[1].GetProperty("store").GetString());
        Assert.Equal("892970", arr[1].GetProperty("appId").GetString());
        // Heroic (GOG/Epic) and Lutris have no Steam app id.
        Assert.Equal("heroic", arr[2].GetProperty("store").GetString());
        Assert.Equal(JsonValueKind.Null, arr[2].GetProperty("appId").ValueKind);
        Assert.Equal("lutris", arr[3].GetProperty("store").GetString());
        Assert.Equal(JsonValueKind.Null, arr[3].GetProperty("appId").ValueKind);
        Assert.False(arr[4].GetProperty("moddable").GetBoolean());
    }

    [Fact]
    public void GamesJsonOfNothingIsAnEmptyArray()
    {
        Assert.Equal("[]", DesktopIntegration.GamesJson([]).Trim());
    }

    [Fact]
    public void ScanWithoutSaveWritesNothing()
    {
        var home = Path.Combine(_dir, "home");
        Directory.CreateDirectory(home);
        var paths = new AppPaths(v => v == "HOME" ? home : null, windows: false);
        var library = new GameLibrary(paths);
        library.Scan(save: false);
        Assert.Empty(Directory.EnumerateFileSystemEntries(home, "*", SearchOption.AllDirectories));
        library.Scan();
        Assert.True(File.Exists(paths.LibraryCacheFile));
    }

    [Fact]
    public void OpenTakesOneKey()
    {
        Assert.Equal(new DesktopIntegration.Request { Action = "open", Game = "steam:489830" }, DesktopIntegration.ParseOpen(["steam:489830"]));
        Assert.Equal("skyrimse", DesktopIntegration.ParseOpen([" skyrimse "]).Game);
        Assert.Throws<ArgumentException>(() => DesktopIntegration.ParseOpen([]));
        Assert.Throws<ArgumentException>(() => DesktopIntegration.ParseOpen(["a", "b"]));
        Assert.Throws<ArgumentException>(() => DesktopIntegration.ParseOpen(["--game"]));
        Assert.Throws<ArgumentException>(() => DesktopIntegration.ParseOpen([" "]));
    }

    /// <summary>`luma install` is a Linux command: these are Linux paths.</summary>
    [LinuxFact]
    public void InstallTakesAnArchiveAndAnOptionalGame()
    {
        var cwd = "/home/deck/Downloads";
        var plain = DesktopIntegration.ParseInstall(["SkyUI.7z"], cwd);
        Assert.Equal("install", plain.Action);
        Assert.Equal("/home/deck/Downloads/SkyUI.7z", plain.Archive);
        Assert.Null(plain.Game);

        Assert.Equal(new DesktopIntegration.Request { Action = "install", Archive = "/tmp/a.zip", Game = "steam:489830" },
            DesktopIntegration.ParseInstall(["/tmp/a.zip", "--game", "steam:489830"], cwd));
        Assert.Equal("skyrimse", DesktopIntegration.ParseInstall(["--game", "skyrimse", "a.zip"], cwd).Game);
        Assert.Equal("skyrimse", DesktopIntegration.ParseInstall(["a.zip", "--game=skyrimse"], cwd).Game);
        // A name with spaces stays one argument; ../ is resolved.
        Assert.Equal("/home/deck/My Mods/x y.rar", DesktopIntegration.ParseInstall(["../My Mods/x y.rar"], cwd).Archive);
        // From a file manager: a file:// URI, percent-encoded.
        Assert.Equal("/home/deck/My Mods/x y.rar", DesktopIntegration.ParseInstall(["file:///home/deck/My%20Mods/x%20y.rar"], cwd).Archive);
        // -- ends the options, for an archive whose name starts with a dash.
        Assert.Equal("/home/deck/Downloads/-odd.zip", DesktopIntegration.ParseInstall(["--", "-odd.zip"], cwd).Archive);
    }

    [Theory]
    [InlineData]
    [InlineData("--game", "skyrimse")]
    [InlineData("a.zip", "--game")]
    [InlineData("a.zip", "--game", "--x")]
    [InlineData("a.zip", "b.zip")]
    [InlineData("a.zip", "--game", "x", "--game", "y")]
    [InlineData("a.zip", "--game=")]
    [InlineData("a.zip", "--verbose")]
    [InlineData("--", "a.zip", "b.zip")]
    public void InstallRejectsBadArguments(params string[] args)
    {
        var e = Assert.Throws<ArgumentException>(() => DesktopIntegration.ParseInstall(args, "/tmp"));
        Assert.StartsWith("usage: luma install", e.Message);
    }

    [Fact]
    public void CheckArchiveWantsAnExistingArchive()
    {
        var zip = Path.Combine(_dir, "mod.zip");
        File.WriteAllText(zip, "x");
        Assert.Equal(zip, DesktopIntegration.CheckArchive(zip));
        Assert.Throws<ArgumentException>(() => DesktopIntegration.CheckArchive(Path.Combine(_dir, "missing.zip")));
        Assert.Throws<ArgumentException>(() => DesktopIntegration.CheckArchive(_dir));
        var txt = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(txt, "x");
        Assert.Throws<ArgumentException>(() => DesktopIntegration.CheckArchive(txt));
        // A later part of a split archive installs from its first part.
        File.WriteAllText(Path.Combine(_dir, "big.part1.rar"), "x");
        File.WriteAllText(Path.Combine(_dir, "big.part2.rar"), "x");
        Assert.Equal(Path.Combine(_dir, "big.part1.rar"), DesktopIntegration.CheckArchive(Path.Combine(_dir, "big.part2.rar")));
    }

    [Fact]
    public void RequestsGoThroughTheInboxInOrder()
    {
        var paths = new AppPaths(v => v == "HOME" ? Path.Combine(_dir, "home") : null, windows: false);
        Assert.Empty(DesktopIntegration.Take(paths));
        DesktopIntegration.Drop(paths, new DesktopIntegration.Request { Action = "open", Game = "skyrimse" });
        DesktopIntegration.Drop(paths, new DesktopIntegration.Request { Action = "install", Archive = "/tmp/a.zip", Game = null });
        File.WriteAllText(Path.Combine(DesktopIntegration.Inbox(paths), "999-bad.json"), "{ not json");
        File.WriteAllText(Path.Combine(DesktopIntegration.Inbox(paths), "998-odd.json"), """{"action":"format-disk"}""");

        var taken = DesktopIntegration.Take(paths);
        Assert.Equal(["open", "install"], taken.Select(r => r.Action));
        Assert.Equal("skyrimse", taken[0].Game);
        Assert.Equal("/tmp/a.zip", taken[1].Archive);
        Assert.Empty(Directory.EnumerateFiles(DesktopIntegration.Inbox(paths)));
        Assert.Empty(DesktopIntegration.Take(paths));
    }

    [Fact]
    public void ResolveTakesKeysThenProfileIds()
    {
        DetectedGame[] games = [Skyrim, Valheim];
        Assert.Same(Skyrim, GameLibrary.Resolve(games, "steam:489830"));
        Assert.Same(Valheim, GameLibrary.Resolve(games, "valheim"));
        Assert.Null(GameLibrary.Resolve(games, "steam:1"));
        Assert.Null(GameLibrary.Resolve(games, null));
        Assert.Null(GameLibrary.Resolve(games, ""));
    }

    [Fact]
    public void PreselectsTheNamedGameOrTheOnlyModdableOne()
    {
        Assert.Same(Valheim, DesktopIntegration.Preselect([Skyrim, Valheim], "steam:892970"));
        Assert.Same(Skyrim, DesktopIntegration.Preselect([Skyrim, Valheim], "skyrimse"));
        // Several moddable games and none named (or an unknown one): the player picks.
        Assert.Null(DesktopIntegration.Preselect([Skyrim, Valheim], null));
        Assert.Null(DesktopIntegration.Preselect([Skyrim, Valheim], "steam:1"));
        // Only one game can be modded: that one, even when the named one can't be.
        Assert.Same(Skyrim, DesktopIntegration.Preselect([Skyrim, Online], null));
        Assert.Same(Skyrim, DesktopIntegration.Preselect([Skyrim, Online], "onlinegame"));
        Assert.Null(DesktopIntegration.Preselect([Online], null));
    }

    [Fact]
    public void PackagedCopiesHideTheUpdaterOnLinuxOnly()
    {
        static string? Env(string v) => v == "LUMA_PACKAGED" ? "1" : null;
        static string? NoEnv(string v) => null;
        Assert.True(AppUpdater.IsPackaged(Env, _ => false, windows: false));
        Assert.True(AppUpdater.IsPackaged(NoEnv, p => p == "/usr/share/luma/packaged", windows: false));
        Assert.False(AppUpdater.IsPackaged(NoEnv, _ => false, windows: false));
        Assert.False(AppUpdater.IsPackaged(v => v == "LUMA_PACKAGED" ? "0" : null, _ => false, windows: false));
        Assert.False(AppUpdater.IsPackaged(Env, _ => true, windows: true));

        // A writable portable install that would update itself doesn't, once packaged.
        var install = Path.Combine(_dir, "Applications", "Luma");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "Luma.x86_64"), "app");
        File.WriteAllText(Path.Combine(install, "luma"), "cli");
        Assert.True(new AppUpdater(installDir: install, package: UpdatePackage.Linux) { Packaged = false }.CanSelfUpdate);
        var packaged = new AppUpdater(installDir: install, package: UpdatePackage.Linux) { Packaged = true };
        Assert.False(packaged.CanSelfUpdate);
        Assert.True(packaged.IsInstall);
    }
}
