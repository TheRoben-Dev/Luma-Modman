using Luma.Core.Detection;
using Luma.Core.Games;
using Luma.Core.Mods;
using Luma.Core.Sources;
using Luma.Core.Steam;
using Xunit;

namespace Luma.Core.Tests;

/// <summary>
/// GTA support: the three GTA mod sites (markup modelled on their real pages), the Proton setup done for
/// the player (prefix DLL overrides, Steam launch options), and the GTA layouts and loaders.
/// </summary>
public sealed class GtaTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-gta-" + Guid.NewGuid().ToString("N")[..8]);

    public GtaTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly GameCatalog Catalog = GameCatalog.Load();

    private string Unpacked(params string[] files)
    {
        var d = Path.Combine(_dir, "u-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(d);
        foreach (var f in files)
        {
            var p = Path.Combine(d, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, f);
        }
        return d;
    }

    private string Plan(GameProfile p, string folder, params string[] files) =>
        string.Join(",", ModLayout.Plan(Unpacked(files), p, folder).Select(e => $"{e.Root}:{e.Target}").Order(StringComparer.Ordinal));

    // ---- GTA5-Mods.com ----

    private const string G5List = """
        <div class="file-list-obj">
          <a href="/scripts/simple-trainer-for-gtav" title="Simple Trainer for GTA V"><img src="https://img.gta5-mods.com/q75/images/simple-trainer-for-gtav/a.jpg" /></a>
          <div class="name"><a href="/scripts/simple-trainer-for-gtav" title="Simple Trainer for GTA V">Simple Trainer for GTA V</a></div>
          <div class="version" title="18.4">18.4</div>
          <a href="/users/sjaak327" title="sjaak327">sjaak327</a>
          <span title="11,718,064 Downloads">11.7M</span><span title="11,719 Likes">11.7K</span>
          <ul class="categories"><li>Trainer</li><li>Asi</li></ul>
        </div>
        <div class="file-list-obj">
          <a href="/vehicles/police-pack" title="Police &amp; Fire Pack"><img src="/images/p.jpg" /></a>
          <div class="name"><a href="/vehicles/police-pack" title="Police &amp; Fire Pack">Police</a></div>
          <a href="/users/x" title="x">x</a>
          <span title="62,697 Downloads">62K</span><span title="312 Likes">312</span>
        </div>
        """;

    [Fact]
    public void Gta5ModsReadsAListPage()
    {
        var list = new Gta5ModsSource(null!).ParseList(G5List);
        Assert.Equal(2, list.Count);
        var a = list[0];
        Assert.Equal("scripts/simple-trainer-for-gtav", a.Id);
        Assert.Equal("Simple Trainer for GTA V", a.Name);
        Assert.Equal("sjaak327", a.Author);
        Assert.Equal(11_718_064, a.Downloads);
        Assert.Equal(11_719, a.Likes);
        Assert.Equal(["Trainer", "Asi"], a.Categories);
        Assert.Equal("Version 18.4", a.Summary);
        Assert.Equal("Police & Fire Pack", list[1].Name);
        Assert.Equal("https://www.gta5-mods.com/images/p.jpg", list[1].IconUrl);
    }

    [Fact]
    public void Gta5ModsReadsAModPageWithItsVersions()
    {
        const string html = """
            <meta property="og:image" content="https://img.gta5-mods.com/cover.jpg">
            <div id="file" class="x"><div><h1>Simple Trainer for GTA V <span class="version">18.4</span></h1></div>
            <a class="username" href="/users/sjaak327">sjaak327</a>
            <div class="file-downloads"><span class="num-downloads">11,718,064</span></div><span class="num-likes">11,719</span>
            <span class="description-body ">A trainer.<br>With menus.</span></div>
            <div class="file-version-container"><a href="/scripts/simple-trainer-for-gtav/download/198985">
              <i class="fa fa-file"></i>18.4<span class="file-size">4.32 MB</span></a><span class="num-downloads">July 23, 2026</span></div>
            <div class="file-version-container"><a href="/scripts/simple-trainer-for-gtav/download/194358">
              <i class="fa fa-file"></i>18.3<span class="file-size">4.27 MB</span></a><span class="num-downloads">March 22, 2026</span></div>
            <a href="/all/tags/trainer"><span class="label label-default">Trainer</span></a>
            """;
        var d = new Gta5ModsSource(null!).ParseDetails(html, "scripts/simple-trainer-for-gtav");
        Assert.Equal("Simple Trainer for GTA V", d.Mod.Name);
        Assert.Equal("sjaak327", d.Mod.Author);
        Assert.Equal(11_718_064, d.Mod.Downloads);
        Assert.Equal(["198985", "194358"], d.Files.Select(f => f.Id));
        Assert.Equal("18.4", d.Files[0].Version);
        Assert.Equal(new DateTime(2026, 7, 23), d.Files[0].Date);
        Assert.Equal(new DateTime(2026, 7, 23), d.Mod.Updated);
        Assert.Equal(new DateTime(2026, 3, 22), d.Mod.Created);
        Assert.Equal(4_529_848, d.Files[0].Size);
        Assert.Equal("https://img.gta5-mods.com/cover.jpg", d.Mod.IconUrl);
        Assert.Equal(["Trainer"], d.Mod.Categories);
        Assert.Contains("With menus.", d.Description);
    }

    [Fact]
    public void Gta5ModsTakesTheDirectLinkAndKeepsTheAuthorsFileName()
    {
        var t = Gta5ModsSource.Ticket("""<div id="file-download"><a class="btn btn-primary btn-download" href="https://files.gta5-mods.com/uploads/simple-trainer-for-gtav/0cf657-TrainerV.rar">Download</a></div>""", "page", "mod");
        Assert.Equal("https://files.gta5-mods.com/uploads/simple-trainer-for-gtav/0cf657-TrainerV.rar", t.Url);
        Assert.Equal("TrainerV.rar", t.FileName);
        Assert.Equal("page", t.Referer);
        var e = Assert.Throws<DownloadNotAllowedException>(() => Gta5ModsSource.Ticket("""<div id="file-download"><a href="https://mega.nz/file/x">Mega</a></div>""", "page", "mod"));
        Assert.Equal("mod", e.PageUrl);
    }

    [Fact]
    public void Gta5ModsSearchAndListUrls()
    {
        var s = new Gta5ModsSource(null!);
        Assert.Equal("https://www.gta5-mods.com/search/police+car", s.SearchUrl(new ModQuery { Text = "police car" }));
        Assert.Equal("https://www.gta5-mods.com/search/police/3", s.SearchUrl(new ModQuery { Text = "police", Page = 2 }));
        Assert.Equal("https://www.gta5-mods.com/scripts/latest-uploads", s.SearchUrl(new ModQuery { Category = "scripts", Sort = ModSort.New }));
        Assert.Equal("https://www.gta5-mods.com/all/most-downloaded/2", s.SearchUrl(new ModQuery { Sort = ModSort.Popular, Page = 1 }));
    }

    // ---- GTAinside ----

    [Fact]
    public void GtaInsideReadsAListAndFlagsAdultMods()
    {
        const string html = """
            <a class="custombox mod" href="/sanandreas/mods/enb-series/119369-sa-directx-2-0"><div style="background-image: url('/img/201805/s/1.jpg')"></div>
              <h3 class="headline_mod">SA_DirectX 2.0</h3><div><i class="fas fa-user"></i> Makarus</div>
              <div><i class="fas fa-thumbs-up"></i> 647 | <i class="fas fa-calendar-alt"></i> 05/30/2018 | <i class="fas fa-download"></i> 7,127,233</div></a>
            <a class="custombox mod" href="/sanandreas/skins/2-x"><div style="background-image: url('/img/18plus.png')"></div>
              <h3 class="headline_mod">X</h3></a>
            """;
        var list = new GtaInsideSource(null!).ParseList(html);
        Assert.Equal(2, list.Count);
        Assert.Equal("sanandreas/mods/enb-series/119369-sa-directx-2-0", list[0].Id);
        Assert.Equal("Makarus", list[0].Author);
        Assert.Equal(647, list[0].Likes);
        Assert.Equal(7_127_233, list[0].Downloads);
        Assert.Equal(new DateTime(2018, 5, 30), list[0].Updated);
        Assert.Equal("https://www.gtainside.com/img/201805/s/1.jpg", list[0].IconUrl);
        Assert.Equal(["Mods"], list[0].Categories);
        Assert.True(list[1].Adult);
        Assert.Null(list[1].IconUrl);
    }

    [Fact]
    public void GtaInsideTakesTheFilesLinkAndDropsTheUploadStamp()
    {
        var t = GtaInsideSource.Ticket("""<b>Filename:</b><br> <a href="https://files.gtainside.com/201805/1527714240_SA_DirectX 2.0-Final.rar" class="break-word">x</a>""", "p", "m");
        Assert.Equal("SA_DirectX 2.0-Final.rar", t.FileName);
        Assert.StartsWith("https://files.gtainside.com/201805/", t.Url);
        Assert.Throws<DownloadNotAllowedException>(() => GtaInsideSource.Ticket("""<a href="https://www.mediafire.com/x">x</a>""", "p", "m"));
    }

    [Fact]
    public void GtaInsideSearchesTheRightGame()
    {
        var p = Catalog.ById("gtasa")!;
        var s = new GtaInsideSource(null!);
        Assert.Equal("https://www.gtainside.com/search/?q=cleo&filter_game=4&p=1", s.SearchUrl(p, new ModQuery { Text = "cleo" }));
        Assert.Equal("https://www.gtainside.com/sanandreas/cars/downloads/2", s.SearchUrl(p, new ModQuery { Category = "cars", Sort = ModSort.Popular, Page = 1 }));
        Assert.Equal("https://www.gtainside.com/sanandreas/1", s.SearchUrl(p, new ModQuery { Sort = ModSort.New }));
    }

    // ---- LibertyCity ----

    [Fact]
    public void LibertyCityReadsAListWithTheUploadDateNotTheUploader()
    {
        const string html = """
            <div class="fileblock  menup"> <h3><a class="a_title pjx"  href="https://libertycity.net/files/gta-san-andreas/93-gta-sa-crazy-trainer.html">GTA SA Crazy <span class="search_highlight">Trainer</span></a></h3>
            <img src="https://files.libertycity.net/download/gtasa_trainers/thumbs/1.webp">
            <div class="p_value m_value"><a href="/files/gta-san-andreas/">GTA San Andreas</a> / <a href="/files/gta-san-andreas/programs/">Programs</a></div>
            <div class="p_row"><span class="p_title">Author:</span> <div class="p_value" title="CrazyVirus"><a href="/files/search/?author=1">CrazyVirus</a></div> </div>
            <div class="p_row"><span class="p_title">Uploaded:</span> <div class="p_value"><a class="l_ks file_uploader" href="/user/razMAX/"><span class="name">razMAX</span></a></div> </div>
            <div class="p_row"><span class="p_title">Uploaded:</span> <div class="p_value">20 July 2008</div> </div>
            <div class="p_row"><span class="p_title">Downloads:</span> <div class="p_value">89.8K</div> </div>
            <div class="description">One of the best trainers.</div>
            </div>
            """;
        var m = Assert.Single(new LibertyCitySource(null!).ParseList(html, "gta-san-andreas"));
        Assert.Equal("gta-san-andreas/93-gta-sa-crazy-trainer", m.Id);
        Assert.Equal("GTA SA Crazy Trainer", m.Name);
        Assert.Equal("CrazyVirus", m.Author);
        Assert.Equal(new DateTime(2008, 7, 20), m.Updated);
        Assert.Equal(89_800, m.Downloads);
        Assert.Equal(["programs"], m.Categories);
        Assert.Equal("https://libertycity.net/files/gta-san-andreas/93-gta-sa-crazy-trainer.html", m.PageUrl);
    }

    [Fact]
    public async Task LibertyCityReadsAModPageButNeverDownloads()
    {
        const string html = """
            <h1 class="title">GTA-SA Crazy IMG Editor <i class="x">new</i></h1>
            <div class="file_info_table"><div class="gpw"><div class="gp2 cat"><a href="/files/gta-san-andreas/">GTA San Andreas</a> / <a href="/files/gta-san-andreas/programs/">Programs</a></div></div>
            <div class="gpw"> <div class="gp1">Author:</div> <div class="gp2 files_author_parent"> <div class="files_authors_full expandable" title="Author"><a href="#">CrazyVirus</a></div><a href="#" class="l_ks show_more">More details</a> </div> </div>
            <div class="gpw"> <div class="gp1">Uploaded:</div> <div class="gp2"><time datetime="2010-01-08">8 January 2010</time></div> </div>
            <meta itemprop="interactionCount" content="UserDownloads:1578860" />
            </div><div class="rate_file_table"><div class="rate_block" data-plus="1677"></div></div>
            <ul class="download_files_list"> <li class="internal"> <div class="filenote"></div> <span class="filename">1470768845_2950.rar</span>
            <a href="#" data-href="/index.php?do=files&op=showfile&v2=0&lid=2950" title="Download (0.31 MB)">Download</a></li></ul>
            <div id='file-id-2950' class="description_text"><div class="article_block"><p>A tool for installing mods.</p></div>
            <div class="banner_in_news"><ins></ins><a class="lcpro_adslot" href="/pro/">No ads</a></div>
            <div class="article_block"><p>+ Faster than IMG Tool.</p></div></div><div class="share"></div>
            """;
        var src = new LibertyCitySource(null!);
        var d = src.ParseDetails(html, "gta-san-andreas/2950-gta-sa-crazy-img-editor");
        Assert.Equal("GTA-SA Crazy IMG Editor", d.Mod.Name);
        Assert.Equal("CrazyVirus", d.Mod.Author);
        Assert.Equal(1_578_860, d.Mod.Downloads);
        Assert.Equal(1677, d.Mod.Likes);
        Assert.Equal(["Programs"], d.Mod.Categories);
        var f = Assert.Single(d.Files);
        Assert.Equal("1470768845_2950.rar", f.FileName);
        Assert.Equal("2010-01-08", f.Version);
        Assert.Contains("Faster than IMG Tool", d.Description);
        Assert.DoesNotContain("No ads", d.Description);
        var e = await Assert.ThrowsAsync<DownloadNotAllowedException>(() => src.DownloadAsync(Catalog.ById("gtasa")!, "gta-san-andreas/2950-x", f));
        Assert.Equal("https://libertycity.net/files/gta-san-andreas/2950-x.html", e.PageUrl);
    }

    // ---- Proton: prefix overrides and Steam launch options ----

    [Fact]
    public void PrefixOverridesAreAddedOnceAndKeepTheRest()
    {
        var prefix = Path.Combine(_dir, "pfx");
        Directory.CreateDirectory(prefix);
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\DllOverrides] 1700000000\n#time=1\n\"d3d11\"=\"native\"\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        Assert.Equal(["dinput8=native,builtin"], ProtonPrefix.AddDllOverrides(prefix, ["dinput8=n,b", "d3d11=n"]));
        Assert.Empty(ProtonPrefix.AddDllOverrides(prefix, ["dinput8=n,b"]));
        var o = ProtonPrefix.DllOverrides(prefix);
        Assert.Equal("native,builtin", o["dinput8"]);
        Assert.Equal("native", o["d3d11"]);
        Assert.Contains("\"x\"=\"y\"", File.ReadAllText(Path.Combine(prefix, "user.reg")));
    }

    [Fact]
    public void PrefixOverridesStartTheSectionWhenThereIsNone()
    {
        var prefix = Path.Combine(_dir, "pfx2");
        Directory.CreateDirectory(prefix);
        Assert.Equal(["winhttp=native,builtin"], ProtonPrefix.AddDllOverrides(prefix, ["winhttp=n,b"]));
        Assert.Equal("native,builtin", ProtonPrefix.DllOverrides(prefix)["winhttp"]);
        Assert.Equal(("version", "native,builtin"), ProtonPrefix.ParseOverride("version=n,b"));
        Assert.Null(ProtonPrefix.ParseOverride("nonsense"));
    }

    [Theory]
    [InlineData(null, "\"/a/luma\" run -- %command%")]
    [InlineData("", "\"/a/luma\" run -- %command%")]
    [InlineData("-nosplash", "\"/a/luma\" run -- %command% -nosplash")]
    [InlineData("PROTON_LOG=1 %command% -nosplash", "PROTON_LOG=1 \"/a/luma\" run -- %command% -nosplash")]
    [InlineData("\"/old/place/luma\" run -- %command%", "\"/a/luma\" run -- %command%")]
    [InlineData("gamemoderun \"/old/luma\" run --game gta5 -- %command%", "gamemoderun \"/a/luma\" run -- %command%")]
    public void LaunchOptionsGetTheWrapperInFrontOfTheGame(string? existing, string expected) =>
        Assert.Equal(expected, SteamLaunchOptions.Merge(existing, "\"/a/luma\" run --"));

    [Fact]
    public void LaunchOptionsKeepProfileArgumentsOnce()
    {
        Assert.Equal("\"/a/luma\" run -- %command% -nobattleye", SteamLaunchOptions.Merge("%command% -nobattleye", "\"/a/luma\" run --", "-nobattleye"));
        Assert.True(SteamLaunchOptions.HasWrapper("\"/home/deck/Applications/Luma/luma\" run -- %command%"));
        Assert.False(SteamLaunchOptions.HasWrapper("gamemoderun %command%"));
    }

    [LinuxFact]
    public void LaunchOptionsAreWrittenIntoEveryAccount()
    {
        var home = Path.Combine(_dir, "home");
        var cfg = Path.Combine(home, ".local", "share", "Steam", "userdata", "1234", "config");
        Directory.CreateDirectory(cfg);
        var file = Path.Combine(cfg, "localconfig.vdf");
        File.WriteAllText(file, "\"UserLocalConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"12210\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"-norestrictions\"\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n\t\"friends\"\n\t{\n\t\t\"x\"\t\t\"y \\\"q\\\"\"\n\t}\n}\n");
        Assert.Equal(1, SteamLaunchOptions.Set(home, "12210", cur => SteamLaunchOptions.Merge(cur, "\"/a/luma\" run --")));
        Assert.Equal(1, SteamLaunchOptions.Set(home, "271590", cur => SteamLaunchOptions.Merge(cur, "\"/a/luma\" run --")));
        var kv = KeyValues.ParseFile(file);
        var apps = kv.Path("UserLocalConfigStore", "Software", "Valve", "Steam", "apps")!;
        Assert.Equal("\"/a/luma\" run -- %command% -norestrictions", apps.Map("12210")!.Str("LaunchOptions"));
        Assert.Equal("\"/a/luma\" run -- %command%", apps.Map("271590")!.Str("LaunchOptions"));
        Assert.Equal("y \"q\"", kv.Path("UserLocalConfigStore", "friends")!.Str("x"));
    }

    // ---- Profiles, layouts and loaders ----

    [Fact]
    public void TheGtaProfilesUseKnownLoadersAndSites()
    {
        foreach (var id in new[] { "gtasa", "gtasa-de", "gta4", "gta5", "gta5-enhanced" })
        {
            var p = Catalog.ById(id);
            Assert.NotNull(p);
            Assert.All(p!.AllLoaders, l => Assert.True(Catalog.Loaders.ContainsKey(l), $"{id}: {l}"));
            Assert.NotNull(p.Sites.GtaInside);
            Assert.NotNull(p.Sites.LibertyCity);
        }
        Assert.Equal("gta5", Catalog.BySteamId(271590)?.Id);
        Assert.Equal("gta5-enhanced", Catalog.BySteamId(3240220)?.Id);
        Assert.NotNull(Catalog.ById("gta5-enhanced")!.Sites.Gta5Mods);
        Assert.All(new[] { "shvdn", "shvdn-enhanced", "iv-sdk-dotnet" }, l => Assert.Contains("dotnet48", Catalog.Loaders[l].PrefixDeps));
    }

    [Fact]
    public void SanAndreasModsEachGetAModLoaderFolder()
    {
        var p = Catalog.ById("gtasa")!;
        Assert.Equal("Mods:SkinSelector/cleo/skin.cs,Mods:SkinSelector/skin.img/a.dff", Plan(p, "SkinSelector", "cleo/skin.cs", "skin.img/a.dff"));
        Assert.Equal("Mods:Car/infernus.dff,Mods:Car/infernus.txd", Plan(p, "Car", "Car v2/infernus.dff", "Car v2/infernus.txd"));
    }

    [Fact]
    public void GtaVPlacesFlatScriptsAndPlugins()
    {
        var p = Catalog.ById("gta5-enhanced")!;
        Assert.Equal("Game:NativeTrainer.asi,Game:NativeTrainer.ini", Plan(p, "T", "NativeTrainer.asi", "NativeTrainer.ini"));
        Assert.Equal("Game:scripts/Menu.dll,Game:scripts/Menu.ini", Plan(p, "M", "Menu.dll", "Menu.ini"));
        Assert.Equal("Game:scripts/a.cs", Plan(p, "A", "a.cs"));
    }

    [Fact]
    public void GtaIvPluginsGoIntoFusionFixsFolder()
    {
        var p = Catalog.ById("gta4")!;
        Assert.Equal("Game:GTAIV/plugins/x.asi,Game:GTAIV/plugins/x.ini", Plan(p, "X", "x.asi", "x.ini"));
    }

    [Fact]
    public void LoadersLandNextToTheirGame()
    {
        var iv = Catalog.ById("gta4")!;
        var ff = Catalog.Loaders["fusionfix"];
        var dir = Unpacked("dinput8.dll", "plugins/GTAIV.EFLC.FusionFix.asi", "update/x.dat");
        var (root, prefix) = LoaderRules.Locate(dir, iv, ff);
        Assert.Equal(dir, root);
        Assert.Equal("GTAIV", prefix);

        var sa = Catalog.ById("gtasa")!;
        var cleo = Unpacked("CLEO.asi", "bass.dll", "cleo/cleo_plugins/SA.Audio.cleo", "cleo_readme/Changelog.html");
        Assert.Equal((cleo, ""), LoaderRules.Locate(cleo, sa, Catalog.Loaders["cleo5"]));
        Assert.Equal(["asi-loader-x86", "cleo5"], LoaderRules.WithRequired(["cleo5"], Catalog.Loaders));
        Assert.True(LoaderRules.NeededBy(Catalog.Loaders["cleo5"], ["Skin Selector/cleo/skin.cs"]));

        var v = Catalog.ById("gta5")!;
        Assert.Equal(["scripthookv", "shvdn"], LoaderRules.WithRequired(["shvdn"], Catalog.Loaders));
        Assert.True(LoaderRules.NeededBy(Catalog.Loaders["shvdn"], ["scripts/Menu.dll"]));
        Assert.Equal("", LoaderRules.InstallDir(v, Catalog.Loaders["shvdn"]));
    }

    [Fact]
    public void SixtyFourBitAsiLoaderGoesNextToTheProgram()
    {
        var de = Catalog.ById("gtasa-de")!;
        Assert.Equal("Gameface/Binaries/Win64", LoaderRules.InstallDir(de, Catalog.Loaders["asi-loader"]));
        Assert.Equal("Gameface/Binaries/Win64", LoaderRules.InstallDir(de, Catalog.Loaders["cleo-redux"]));
    }

    [Fact]
    public void BundledLoaderFilesAreLeftOutAndTheLoaderIsNeededInstead()
    {
        var p = Catalog.ById("gtasa")!;
        var zip = Path.Combine(_dir, "pack.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(Unpacked("vorbisFile.dll", "CLEO.asi", "scripts/SilentPatchSA.asi", "cleo/a.cs"), zip);
        var store = new ModStore(Path.Combine(_dir, "store"), "steam:12120");
        var loaders = p.AllLoaders.Select(id => Catalog.Loaders[id]).ToList();
        var m = store.Install(zip, new InstalledMod { Id = "local:pack", Site = "local", Name = "Pack" }, p, null, loaders);
        var files = Directory.EnumerateFiles(store.ModDir(m.Id), "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).ToList();
        Assert.DoesNotContain("vorbisFile.dll", files);
        Assert.DoesNotContain("CLEO.asi", files);
        Assert.Contains("SilentPatchSA.asi", files);
        Assert.Contains("cleo5", m.Needs!);
        Assert.Contains("asi-loader-x86", m.Needs!);
    }

    [Fact]
    public void ThePluginTwoModsShareGoesInOnce()
    {
        var p = Catalog.ById("gtasa")!;
        var store = new ModStore(Path.Combine(_dir, "store2"), "steam:12120");
        var loaders = p.AllLoaders.Select(id => Catalog.Loaders[id]).ToList();
        foreach (var name in new[] { "Story", "Gangs" })
        {
            var zip = Path.Combine(_dir, name + ".zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(Unpacked("ExtendedGangWars.asi", name + ".cs"), zip);
            store.Install(zip, new InstalledMod { Id = "local:" + name, Site = "local", Name = name }, p, null, loaders);
        }
        var game = Path.Combine(_dir, "game");
        var mods = Path.Combine(game, "modloader");
        var plan = Deployer.Plan(store, game, mods, p.SameByName);
        Assert.Single(plan.Files.Keys, k => k.EndsWith("ExtendedGangWars.asi", StringComparison.Ordinal));
        Assert.Contains(plan.Files.Keys, k => k.EndsWith("Story.cs", StringComparison.Ordinal));
        var c = Assert.Single(plan.Conflicts);
        Assert.Equal("local:Gangs", c.Winner);
        store.SetWinner([c.Key], "local:Story");
        var picked = Deployer.Plan(store, game, mods, p.SameByName);
        Assert.Equal("local:Story", picked.Files.Single(f => f.Key.EndsWith("ExtendedGangWars.asi", StringComparison.Ordinal)).Value.ModId);
        Assert.Equal(2, Deployer.Plan(store, game, mods).Files.Keys.Count(k => k.EndsWith(".asi", StringComparison.Ordinal)));
    }

    [Fact]
    public void AStandInProfileGivesWayToTheBuiltInOnce()
    {
        var user = Path.Combine(_dir, "games");
        Directory.CreateDirectory(user);
        File.WriteAllText(Path.Combine(user, "gtasa.json"), """{ "id": "gtasa", "name": "San Andreas (mine)", "steam": [12120], "detect": ["gta_sa.exe"], "sites": { "nexus": "gtasanandreas" } }""");
        File.WriteAllText(Path.Combine(user, "skyrimspecialedition.json"), """{ "id": "skyrimspecialedition", "name": "Mine", "steam": [489830], "detect": ["SkyrimSE.exe"], "sites": { "nexus": "x" } }""");
        var c = GameCatalog.Load(user);
        Assert.Equal("modloader", c.ById("gtasa")!.Loader);
        Assert.Equal("Mine", c.ById("skyrimspecialedition")!.Name);
        Assert.True(File.Exists(Path.Combine(user, "gtasa.json.old")));
        Assert.Single(c.Retired);
        File.Move(Path.Combine(user, "gtasa.json.old"), Path.Combine(user, "gtasa.json"));
        File.WriteAllText(Path.Combine(user, "gtasa.json.old"), "");
        Assert.Empty(GameCatalog.Load(user).Retired);
    }

    [Fact]
    public void SanAndreasAsksForTheOneZeroGame()
    {
        var r = Catalog.ById("gtasa")!.Requires!;
        Assert.Equal("gta_sa.exe", r.File);
        Assert.StartsWith("github:", r.Tool);
        Assert.Matches(r.LinuxAsset!, "gtasa-open-downgrader-linux.AppImage");
        Assert.DoesNotMatch(r.LinuxAsset!, "gtasa-open-downgrader-linux-offline.AppImage");
    }
}
