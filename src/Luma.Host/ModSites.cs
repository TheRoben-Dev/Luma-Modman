using Luma.Core.Games;
using Luma.Core.Sources;
using Luma.Host.Updates;

namespace Luma.Host;

/// <summary>The mod sites, sharing one rate-limited HTTP gate and the player's keys.</summary>
public sealed class ModSites
{
    public HttpGate Http { get; }
    public ThunderstoreSource Thunderstore { get; }
    public ModioSource Modio { get; }
    public CurseForgeSource CurseForge { get; }
    public NexusSource Nexus { get; }
    public Gta5ModsSource Gta5Mods { get; }
    public GtaInsideSource GtaInside { get; }
    public LibertyCitySource LibertyCity { get; }

    /// <summary>In the order Browse lists them.</summary>
    public IReadOnlyList<IModSource> All { get; }

    public ModSites(CredentialStore keys, HttpGate? http = null)
    {
        var version = AppUpdater.DisplayVersion(AppUpdater.CurrentAppVersion());
        HttpGate.UserAgent = $"Luma/{version} (+https://github.com/TheRoben-Dev/Luma-Modman)";
        Http = http ?? new HttpGate();
        // Test hook: the UI smoke test points the sites at a local stand-in (tools/smoke/fake_sites.py).
        var fake = Environment.GetEnvironmentVariable("LUMA_FAKE_SITES");
        Thunderstore = fake == null ? new ThunderstoreSource(Http) : new ThunderstoreSource(Http, fake);
        Modio = new ModioSource(Http, () => keys.Current.Modio);
        CurseForge = new CurseForgeSource(Http, () => keys.Current.CurseForge);
        Nexus = fake == null
            ? new NexusSource(Http, () => keys.Current.Nexus, version)
            : new NexusSource(Http, () => keys.Current.Nexus, version, fake + "/nexus/graphql", fake + "/nexus/v1");
        Gta5Mods = fake == null ? new Gta5ModsSource(Http) : new Gta5ModsSource(Http, fake + "/gta5mods");
        GtaInside = fake == null ? new GtaInsideSource(Http) : new GtaInsideSource(Http, fake + "/gtainside");
        LibertyCity = fake == null ? new LibertyCitySource(Http) : new LibertyCitySource(Http, fake + "/libertycity");
        All = [Thunderstore, Modio, CurseForge, Nexus, Gta5Mods, GtaInside, LibertyCity];
    }

    public IModSource Get(string id) => All.First(s => s.Id == id);

    /// <summary>A site's name for players, by id (installed mods and downloads keep only the id).</summary>
    public static string DisplayName(string id) => id switch
    {
        "thunderstore" => "Thunderstore",
        "nexus" => "Nexus Mods",
        "modio" => "mod.io",
        "curseforge" => "CurseForge",
        "gta5mods" => "GTA5-Mods.com",
        "gtainside" => "GTAinside",
        "libertycity" => "LibertyCity",
        _ => id,
    };

    /// <summary>The credit line each site asks for under its results.</summary>
    public static string Credit(string id) => id switch
    {
        "thunderstore" => "Results from Thunderstore (thunderstore.io). Mods belong to their authors.",
        "nexus" => "Results from Nexus Mods (nexusmods.com). Mods belong to their authors.",
        "modio" => "Results from mod.io. Mods belong to their authors.",
        "curseforge" => "Results from CurseForge. Mods belong to their authors.",
        "gta5mods" => "Results from GTA5-Mods.com. Mods belong to their authors.",
        "gtainside" => "Results from GTAinside.com. Mods belong to their authors.",
        "libertycity" => "Results from LibertyCity.net. Mods belong to their authors; downloads open on the site.",
        _ => "",
    };

    /// <summary>What a site covers, for the Browse page.</summary>
    public static string About(string id) => id switch
    {
        "thunderstore" => "Community mods, mostly for Unity games with BepInEx. No account needed.",
        "modio" => "Mods published through the game's mod.io page. Needs a free mod.io key.",
        "curseforge" => "Mods for many PC games. Needs a free CurseForge key.",
        "nexus" => "The biggest mod site. Browse freely; downloads need a Nexus account.",
        "gta5mods" => "The home of GTA V mods: scripts, cars, maps and tools. No account needed.",
        "gtainside" => "Classic GTA mod archive: cars, skins, scripts and tools for every GTA. No account needed.",
        "libertycity" => "Big GTA mod archive. Browse here; downloads open on the site, then add the file to Luma.",
        _ => "",
    };

    /// <summary>Sites Luma can ask for newer versions of an installed mod.</summary>
    public static bool CanUpdate(string id) => id is "thunderstore" or "nexus" or "modio" or "curseforge" or "gta5mods" or "gtainside" or "libertycity";

    /// <summary>The sites that carry the game; Nexus without an account (browse only) comes after sites that download as they are.</summary>
    public IEnumerable<IModSource> For(GameProfile game) => All.Where(s => s.Carries(game)).OrderBy(s => s is NexusSource { HasKey: false } ? 1 : 0);
}
