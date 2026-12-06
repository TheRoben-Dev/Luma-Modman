using Luma.App.Desktop;
using Luma.App.Ui;
using Godot;

namespace Luma.App;

/// <summary>
/// `Luma -- --smoke &lt;dir&gt;`: drives the UI with scripted input, saves a screenshot after
/// each step and quits. Used by CI (under Xvfb) to catch startup and navigation regressions,
/// and to publish screenshots of each build. Exit code 1 if any step throws.
/// </summary>
public partial class SmokeTest : Node
{
    private readonly string _outDir;
    private readonly Queue<(string Name, Action Act, double Wait, string? Expect, string? Tab, Func<string?>? Check)> _steps = new();
    private double _wait = 1.0;
    private int _shot;
    private int _failures;

    public SmokeTest(string outDir)
    {
        _outDir = outDir;
        Directory.CreateDirectory(outDir);
        if (UiLayout.Desktop)
        {
            DesktopSteps();
            return;
        }
        // The animated background costs a lot under software rendering (CI); it would skew the
        // hold-to-repeat timing. It is switched on for the theme screenshots further down.
        // The first scan runs in the background; the run script sets up a fake Steam library.
        Step("mods-after-scan", () => SetAnimatedBackground(false), wait: 2.5, expect: "Browse mods", tab: "Mods");
        // Notices are toasts above the hint bar: the page stays usable, nothing to dismiss.
        Step("scan-toast", () => Main.Instance.ScanGames(), wait: 1.5, check: () => ToastShowing("supported game") ?? HasText("Browse mods"));
        // Real joypad and keyboard events (not actions), through Pad's translation layer.
        Step("joy-dpad-down", () => { Joy(JoyButton.DpadDown, true); Joy(JoyButton.DpadDown, false); }, expect: "BepInEx 5");
        Step("joy-dpad-up", () => { Joy(JoyButton.DpadUp, true); Joy(JoyButton.DpadUp, false); }, expect: "Browse mods");
        // View / Select opens the game switcher, focused on the game being worked on.
        Step("joy-view-switcher", () => Tap(JoyButton.Back), expect: "Lethal Company");
        Step("switcher-down", () => Joy(JoyButton.DpadDown, true), wait: 0.25, expect: "Marvel Rivals");
        Step("switcher-release", () => Joy(JoyButton.DpadDown, false), expect: "Marvel Rivals");
        Step("switcher-stick", () => Stick(0f, 1f), wait: 0.25, expect: "Stardew Valley");
        Step("switcher-stick-center", () => Stick(0f, 0f), expect: "Stardew Valley");
        // Holding a direction auto-repeats after a short delay and stops at the end of the list.
        Step("switcher-hold-down", () => Joy(JoyButton.DpadDown, true), wait: 1.2, expect: "Supported games");
        Step("switcher-hold-release", () => Joy(JoyButton.DpadDown, false), expect: "Supported games");
        Step("supported-games", () => Tap(JoyButton.A), expect: "Lethal Company");
        Step("supported-scroll", () =>
        {
            for (var i = 0; i < 6; i++)
            {
                Press("ui_down");
            }
        });
        Step("supported-back", () => Tap(JoyButton.B), expect: "Supported games");
        Step("pick-skyrim", () =>
        {
            FindFocusable(GetTree().Root, "The Elder Scrolls V")?.GrabFocus();
            Tap(JoyButton.A);
        }, wait: 1.2, expect: "Browse mods", tab: "Mods");
        // Bethesda plugins: a mod with a master and a plugin shows up in the Plugins page, and A turns one off.
        Step("skyrim-plugin-mod", InstallPluginMod, wait: 1.2, tab: "Mods");
        Step("plugins-open", () =>
        {
            FindFocusable(GetTree().Root, "The plugin load order")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, expect: "Sort plugins", check: () =>
            Main.Instance.Host!.Mods.PluginProblems(Main.Instance.Host.ActiveGame!).Any(p => p.Text.Contains("needs Smoke Missing.esm")) ? null : "the missing master isn't flagged");
        Step("plugins-sort", () => Press(Pad.Accept), wait: 0.8, check: () =>
            Main.Instance.Host!.Mods.PluginProblems(Main.Instance.Host.ActiveGame!).Any(p => p.Text.Contains("loads before")) ? "Sort left a master after its plugin" : null);
        Step("plugins-row", () => FindFocusable(GetTree().Root, "Smoke Master.esm")?.GrabFocus(), wait: 0.5, expect: "Smoke Master.esm");
        Step("plugins-options", () => Press(Pad.Accept), wait: 0.8, expect: "Turn it off");
        Step("plugins-toggle", () => Press(Pad.Accept), wait: 0.8, expect: "Smoke Master.esm", check: () =>
            Main.Instance.Host!.Mods.Store(Main.Instance.Host.ActiveGame!).State.IsPluginOn("Smoke Master.esm") ? "A didn't turn the plugin off" : null);
        Step("plugins-back", () => Press(Pad.Back), wait: 0.8, tab: "Mods");
        // FOMOD installer: pick CBBE (which shows a second step), pick an extra, install.
        bool FomodOpen() => All(GetTree().Root).OfType<Luma.App.Screens.FomodPage>().Any(p => p.IsVisibleInTree());
        Step("fomod-open", () => Luma.App.Screens.FomodSession.InstallFile(Main.Instance.Host!.ActiveGame!, FomodZip()), wait: 2.0,
            expect: "Vanilla: A to unpick", check: () => FomodOpen() ? null : "the installer didn't open");
        Step("fomod-pick", () =>
        {
            Press("ui_down");
            Press(Pad.Accept);
        }, wait: 0.8, expect: "CBBE: A to unpick");
        Step("fomod-next", () =>
        {
            FindFocusable(GetTree().Root, "On to the next step")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 0.8, expect: "Physics: A to pick");
        Step("fomod-extra", () => Press(Pad.Accept), wait: 0.6, expect: "Physics: A to unpick");
        Step("fomod-install", () =>
        {
            FindFocusable(GetTree().Root, "Installs the mod with these options")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 2.5, tab: "Mods", check: () => FomodInstalled("cbbe", physics: true));
        // Conflicts: a later mod replaces Smoke Armor's mesh; picking Smoke Armor makes its copy go in instead.
        Step("conflict-mod", InstallConflictMod, wait: 1.2, tab: "Mods");
        Step("conflicts-open", () =>
        {
            FindFocusable(GetTree().Root, "Files in more than one mod")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, expect: "meshes/armor.nif: A picks");
        Step("conflicts-pick", () => Press(Pad.Accept), wait: 0.8, expect: "Smoke Armor");
        Step("conflicts-choose", () => Press(Pad.Accept), wait: 0.8, expect: "meshes/armor.nif: A picks", check: () => ArmorWinner("Smoke Armor"));
        Step("conflicts-back", () => Press(Pad.Back), wait: 0.8, tab: "Mods");
        // Overwrite: a file the game makes while mods are in is kept out of the game folder and listed.
        Step("overwrite-made", GameMakesAFile, wait: 1.2, tab: "Mods");
        Step("overwrite-open", () =>
        {
            FindFocusable(GetTree().Root, "Files the game or a tool made")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, expect: "Make a mod from these files", check: () => All(GetTree().Root).OfType<Luma.App.Screens.OverwritePage>().Any(p => p.IsVisibleInTree()) ? null : "Overwrite didn't open");
        Step("overwrite-back", () => Press(Pad.Back), wait: 0.8, tab: "Mods");
        // Tools: BodySlide inside a mod is found and added; a tool run with the mods in leaves its output in Overwrite.
        Step("tools-mod", InstallToolMod, wait: 1.2, tab: "Mods");
        Step("tools-open", () =>
        {
            FindFocusable(GetTree().Root, "Run xEdit, LOOT, BodySlide")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.2, expect: "Adds BodySlide", check: () => All(GetTree().Root).OfType<Luma.App.Screens.ToolsPage>().Any(p => p.IsVisibleInTree()) ? null : "Tools didn't open");
        Step("tools-add-found", () => Press(Pad.Accept), wait: 1.0, check: () =>
            Main.Instance.Host!.Mods.Store(Main.Instance.Host.ActiveGame!).State.Tools.Any(t => t.Name == "BodySlide") ? null : "BodySlide wasn't added");
        Step("tools-run", RunScriptTool, wait: 4.0, check: () =>
            Main.Instance.Host!.Mods.OverwriteFiles(Main.Instance.Host.ActiveGame!).Contains("mods/tool-output.txt") ? null
            : "the tool's output isn't in Overwrite: " + string.Join(", ", Main.Instance.Host.Mods.OverwriteFiles(Main.Instance.Host.ActiveGame!)));
        Step("tools-back", () =>
        {
            Main.Instance.Host!.Mods.ClearOverwrite(Main.Instance.Host.ActiveGame!);
            Press(Pad.Back);
        }, wait: 0.8, tab: "Mods");
        // Mod loaders: a mod with SKSE plugins shows SKSE64 as needed; the Mod loaders page lists it.
        Step("loader-needed", InstallSksePluginMod, wait: 1.2, tab: "Mods");
        Step("loader-row", () => FindFocusable(GetTree().Root, "Mods here need these")?.GrabFocus(), wait: 0.6, expect: "Mods here need these to work.");
        Step("loaders-open", () =>
        {
            FindFocusable(GetTree().Root, "Script extenders and loaders")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, expect: "Install what's needed", check: () =>
            All(GetTree().Root).OfType<Luma.App.Screens.LoadersPage>().Any(p => p.IsVisibleInTree()) ? null : "Mod loaders didn't open");
        Step("loaders-back", () => Press(Pad.Back), wait: 0.8, tab: "Mods");
        // Touch reorder: hold a mod row still to pick it up, drag it above the one before it, lift.
        Luma.App.Ui.ListRow? ModRow(string name) =>
            All(GetTree().Root).OfType<Luma.App.Ui.ListRow>().FirstOrDefault(r => r.IsVisibleInTree() && r.HasMeta("mod") && r.TooltipText.StartsWith(name + ":", StringComparison.Ordinal));
        Step("touch-reorder-focus", () => ModRow("Smoke Retexture")?.GrabFocus(), wait: 0.8, expect: "Smoke Retexture", check: () =>
            All(GetTree().Root).OfType<Luma.App.Screens.ModsScreen>().FirstOrDefault(m => m.IsVisibleInTree()) is { } page && page.Size.Y > GetViewport().GetVisibleRect().Size.Y
                ? $"the Mods page is taller than the window ({page.Size.Y}), so it can't scroll" : null);
        Step("touch-hold", () =>
        {
            if (ModRow("Smoke Retexture") is { } r)
            {
                var at = r.GetGlobalRect().GetCenter();
                Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });
                Mouse(at, true);
            }
        }, wait: 1.0, check: () => Luma.App.Ui.TouchScroll.Reordering ? null : "holding the row didn't pick it up");
        Step("touch-reorder", () =>
        {
            if (ModRow("Smoke Armor") is { } target)
            {
                var at = target.GetGlobalRect().GetCenter();
                Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at, ButtonMask = MouseButtonMask.Left });
                Mouse(at, false);
            }
        }, wait: 1.0, tab: "Mods", expect: "Smoke Retexture", check: () =>
        {
            var order = Main.Instance.Host!.Mods.Store(Main.Instance.Host.ActiveGame!).State.Order.Select(e => e.Id).ToList();
            return order.IndexOf("local:smoke-retexture") < order.IndexOf("local:Smoke_Armor") ? null : "dragging didn't move Smoke Retexture above Smoke Armor: " + string.Join(", ", order);
        });
        // Find and sort the load order, like the desktop table's filter box and column headers.
        List<string> ShownMods() => All(GetTree().Root).OfType<Luma.App.Ui.ListRow>().Where(r => r.IsVisibleInTree() && r.HasMeta("mod")).Select(r => (string)r.GetMeta("mod")).ToList();
        Step("mods-find", () =>
        {
            FindFocusable(GetTree().Root, "Filters the load order by name")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 0.8);
        Step("mods-find-typed", () =>
        {
            TypeText("armor");
            Key(Godot.Key.Enter);
        }, wait: 1.0, tab: "Mods", check: () => ShownMods() is ["local:Smoke_Armor"] ? null : "the filter shows " + string.Join(", ", ShownMods()));
        Step("mods-sort-name", () =>
        {
            Luma.App.Screens.ModsScreen._filter = "";
            Luma.App.Screens.ModsScreen._sort = "name";
            Main.Instance.Host!.Mods.NotifyChanged(Main.Instance.Host.ActiveGame!);
        }, wait: 1.0, tab: "Mods", check: () => ShownMods().FirstOrDefault() == "local:Smoke_Armor" && ShownMods().Count >= 3 ? null : "sorted by name: " + string.Join(", ", ShownMods()));
        Step("mods-sort-reset", () =>
        {
            Luma.App.Screens.ModsScreen._sort = "order";
            Main.Instance.Host!.Mods.NotifyChanged(Main.Instance.Host.ActiveGame!);
        }, wait: 0.8, tab: "Mods");
        // A separator: added from the load order, typed with the keyboard, shown as a heading row.
        Step("separator-add", () =>
        {
            FindFocusable(GetTree().Root, "A heading at the end of the load order")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 0.8);
        Step("separator-typed", () =>
        {
            TypeText("Visuals");
            Key(Godot.Key.Enter);
        }, wait: 1.0, tab: "Mods", check: () =>
            All(GetTree().Root).OfType<Luma.App.Ui.ListRow>().Any(r => r.IsVisibleInTree() && r.HasMeta("mod") && ((string)r.GetMeta("mod")).StartsWith("sep:", StringComparison.Ordinal))
                ? null : "the separator row isn't in the load order");
        // Own saves per profile: the toggle asks how to start; with the mods in, the save folder is the profile's.
        Step("profile-saves", () =>
        {
            Directory.CreateDirectory(SavesDir());
            File.WriteAllText(Path.Combine(SavesDir(), "global.ess"), "the game's own save");
            FindFocusable(GetTree().Root, "This profile gets its own save folder")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, expect: "Copy my current saves");
        Step("profile-saves-empty", () =>
        {
            Press("ui_down");
            Press(Pad.Accept);
        }, wait: 1.0, tab: "Mods", check: () => Host().Mods.Store(Host().ActiveGame!).State.HasLocalSaves ? null : "the profile doesn't have its own saves");
        Step("profile-saves-in", () => Host().Mods.Deploy(Host().ActiveGame!), wait: 0.8, check: () =>
            File.Exists(Path.Combine(SavesDir(), "global.ess")) ? "the game's own save is still there with the profile's mods in" : null);
        Step("profile-saves-out", () => Host().Mods.Undeploy(Host().ActiveGame!), wait: 0.8, tab: "Mods", check: () =>
            File.Exists(Path.Combine(SavesDir(), "global.ess")) ? null : "the game's own save didn't come back");
        // A mod's files: open a folder, hide a file; it stays out of the deploy plan.
        Step("mod-files", () => Main.Instance.Push(new Luma.App.Screens.ModFilesPage(Host().ActiveGame!, "local:Smoke_Armor", "mods/")), wait: 1.0, expect: "Opens the folder");
        Step("mod-files-folder", () => Press(Pad.Accept), wait: 1.0, expect: "Hide this whole folder");
        Step("mod-files-hide", () =>
        {
            Press("ui_down");
            Press(Pad.Accept);
        }, wait: 1.0, check: () => Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Armor")?.Hidden.Contains("mods/meshes/armor.nif") == true
            && !Host().Mods.Plan(Host().ActiveGame!).Files.Values.Any(f => f.ModId == "local:Smoke_Armor" && f.Source.EndsWith("armor.nif", StringComparison.Ordinal))
            ? null : "armor.nif isn't hidden");
        Step("mod-files-back", () =>
        {
            Press(Pad.Back);
            Press(Pad.Back);
        }, wait: 0.8, tab: "Mods");
        // Mods left in from a run that was stopped: offered to be taken out at start.
        Step("left-in", LeaveModsIn, wait: 1.0, expect: "Take them out");
        Step("left-in-out", () => Press(Pad.Accept), wait: 1.5, tab: "Mods", check: () => Host().Mods.IsDeployed(Host().ActiveGame!) ? "the mods are still in" : null);
        // An unpacked mod folder, picked while browsing Downloads.
        Step("add-folder", () =>
        {
            UnpackedMod();
            Main.Instance.Push(new Luma.App.Screens.AddFilePage(Host().ActiveGame!));
        }, wait: 1.0);
        Step("add-folder-downloads", () =>
        {
            FindFocusable(GetTree().Root, "Look for mod files in " + Path.Combine(Host().Paths.Home, "Downloads"))?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0);
        Step("add-folder-open", () =>
        {
            FindFocusable(GetTree().Root, "Open Smoke Unpacked")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0);
        Step("add-folder-install", () =>
        {
            FindFocusable(GetTree().Root, "Installs Smoke Unpacked as it is")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 2.5, tab: "Mods", check: () => Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Unpacked") is { Files: 2 } ? null : "the folder wasn't installed as a mod");
        // A mod archive dropped on the window installs like one picked from a file.
        Step("drop-file", () => Main.Instance.DropFiles([DroppedZip()]), wait: 2.5, tab: "Mods", check: () =>
            Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Dropped") != null ? null : "the dropped archive wasn't installed");
        // From the desktop: `luma open KEY` shows that game's mods, an unknown key the game list,
        // `luma install ARCHIVE --game KEY` asks first and installs only after the confirm.
        Step("cli-open", () => Request("open", "steam:1966720"), wait: 2.0, tab: "Mods", check: () =>
            Host().ActiveGame?.Key == "steam:1966720" ? null : "luma open didn't switch to Lethal Company");
        Step("cli-open-unknown", () => Request("open", "steam:999999"), wait: 3.0, check: () => HasText("Pick a game"));
        Step("cli-open-unknown-back", () => Press(Pad.Back), wait: 0.8, tab: "Mods");
        Step("cli-install-ask", () => Request("install", "skyrimspecialedition", CliZip()), wait: 2.0, check: () =>
            HasText("as a mod for The Elder Scrolls V: Skyrim Special Edition?")
            ?? (Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Cli") == null ? null : "installed before the confirm"));
        Step("cli-install", () => Press(Pad.Accept), wait: 2.5, tab: "Mods", check: () =>
            Host().ActiveGame?.Key == "steam:489830" && Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Cli") != null ? null : "the archive wasn't installed for Skyrim");
        // A Nexus collection: the link is asked for; a collection (here from a fixture, no network) imports into a new profile.
        Step("collection-ask", () =>
        {
            FindFocusable(GetTree().Root, "Paste the link of a collection")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0);
        Step("collection-bad-link", () =>
        {
            TypeText("not a link");
            Key(Godot.Key.Enter);
        }, wait: 1.0, tab: "Mods");
        Step("collection-show", () => Luma.App.Screens.CollectionActions.Show(SmokeCollection()), wait: 1.0, expect: "Import (2 mods)");
        Step("collection-import", () => Press(Pad.Accept), wait: 2.0, check: () =>
            Host().Mods.Store(Host().ActiveGame!).State is var st && st.Active.Contains("(collection)") && st.Order.Any(e => e.Id == "nexus:12604")
                ? null : "the collection's profile wasn't made");
        Step("collection-result", () => Press(Pad.Back), wait: 1.0, tab: "Mods");
        // A game with anti-cheat shows why it can't be modded instead of mod actions.
        // GTA San Andreas from Steam (3.0, not downgraded): the Mods tab offers the 1.0 downgrader, and
        // Browse has the GTA sites (offline stand-ins).
        Step("gta-add", AddFakeGta, wait: 2.5, tab: "Mods");
        Step("gta-pick", () => Main.Instance.SetActiveGame("steam:12120"), wait: 1.5, tab: "Mods", check: () => HasText("San Andreas needs version 1.0"));
        Step("gta-fix-row", () => FindFocusable(GetTree().Root, "Script mods, CLEO and Mod Loader")?.GrabFocus(), wait: 0.6, expect: "Script mods, CLEO");
        Step("gta-fix", () => Press(Pad.Accept), wait: 0.8, check: () => HasText("GTA SA Open Downgrader"));
        Step("gta-fix-later", () => Press(Pad.Back), wait: 0.6, tab: "Mods");
        // Luma never restarts Steam: it asks the player to, and B dismisses the prompt.
        Step("steam-restart-prompt", () => Luma.App.Screens.ModActions.PromptSteamRestart("Luma has set GTA San Andreas up. Steam only takes the launch option while it's closed, so one step is left: restart Steam."),
            wait: 0.8, check: () => HasText("restart Steam") ?? HasText("Got it"));
        Step("steam-restart-dismiss", () => Press(Pad.Back), wait: 0.6, tab: "Mods");
        Step("gta-browse", () => Main.Instance.SwitchTab("Browse"), wait: 1.0, tab: "Browse", check: () => HasText("GTAinside"));
        Step("gta-site", () =>
        {
            FindFocusable(GetTree().Root, "GTAinside")?.GrabFocus();  // first now: Nexus without an account comes last
            Press(Pad.Accept);
        }, wait: 2.0, check: () => HasText("SA_DirectX 2.0"));
        Step("gta-site-back", () => Press(Pad.Back), wait: 0.8, tab: "Browse");
        Step("pick-not-moddable", () =>
        {
            Key(Godot.Key.G);
            FindFocusable(GetTree().Root, "Marvel Rivals")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.2, expect: "Switch game", tab: "Mods");
        // A finger tap on a row in the switcher picks that game.
        Step("switch-button", () => Press(Pad.Accept), expect: "Marvel Rivals");
        Step("touch-pick", () => TouchTap(FindFocusable(GetTree().Root, "The Elder Scrolls V")), wait: 1.4, expect: "Browse mods", tab: "Mods");
        // Bumpers switch tabs; Browse lists the sites that carry the game.
        Step("joy-rb-browse", () => Tap(JoyButton.RightShoulder), expect: "Nexus Mods", tab: "Browse");
        // Nexus search answers with an error from the stand-in site: the page says so and keeps the search box.
        Step("joy-a-site", () => Tap(JoyButton.A), wait: 1.5, expect: "Search");
        Step("site-back", () => Tap(JoyButton.B), expect: "Nexus Mods", tab: "Browse");
        Step("joy-rb-downloads", () => Tap(JoyButton.RightShoulder), expect: "Browse mods", tab: "Downloads");
        Step("joy-rb-settings", () => Tap(JoyButton.RightShoulder), expect: "Games", tab: "Settings");
        Step("key-tab-wraps", () => Key(Godot.Key.Tab), expect: "Browse mods", tab: "Mods");
        Step("key-shift-tab", () => Key(Godot.Key.Tab, shift: true), expect: "Games", tab: "Settings");
        Step("joy-lb-downloads", () => Tap(JoyButton.LeftShoulder), expect: "Browse mods", tab: "Downloads");
        // A on an empty tab's button jumps to that tab.
        Step("downloads-browse", () => Press(Pad.Accept), expect: "Nexus Mods", tab: "Browse");
        Step("settings", () =>
        {
            Tap(JoyButton.RightShoulder);
            Tap(JoyButton.RightShoulder);
        }, expect: "Games", tab: "Settings");
        Step("games-pane", () => Press(Pad.Accept), expect: "Scan again");
        Step("games-rescan", () => Press(Pad.Accept), wait: 1.5, expect: "Scan again");
        Step("games-back", () => Press(Pad.Back), expect: "Games");
        Step("settings-sites", () => Press("ui_down"), expect: "Mod sites");
        Step("sites-pane", () => Press(Pad.Accept), expect: "Not set up yet");
        Step("sites-back", () => Press(Pad.Back), expect: "Mod sites");
        Step("settings-appearance", () => Press("ui_down"), expect: "Appearance");
        Step("settings-sound", () => Press("ui_down"), expect: "Sound & feel");
        Step("sound-pane", () => Press(Pad.Accept), expect: "Short sounds when you move");
        // Inside a pane, left stays in the pane; only B goes back to the categories.
        Step("sound-level", () => Press("ui_right"), expect: "Short sounds when you move");
        Step("sound-back", () => Press(Pad.Back), expect: "Sound & feel");
        // Finger drag over the options pane scrolls it and must not press the row it started on.
        Step("touch-drag-scroll", () =>
        {
            Mouse(new Vector2(800, 600), true);
            for (var y = 580; y >= 260; y -= 40)
            {
                Input.ParseInputEvent(new InputEventMouseMotion { Position = new Vector2(800, y), GlobalPosition = new Vector2(800, y), ButtonMask = MouseButtonMask.Left, Relative = new Vector2(0, -40) });
            }
            Mouse(new Vector2(800, 260), false);
        }, expect: "Sound & feel");
        Step("about", () => FindFocusable(GetTree().Root, "Where Luma keeps its files")?.GrabFocus(), expect: "About");
        Step("about-pane", () => Press(Pad.Accept), expect: "Open the app log");
        Step("log-page", () => Press(Pad.Accept), expect: "Log lines");
        Step("log-scroll", () =>
        {
            for (var i = 0; i < 3; i++)
            {
                Press("ui_down");
            }
        });
        Step("log-back", () => Press(Pad.Back), expect: "Open the app log");
        Step("about-back", () => Press(Pad.Back), expect: "About");
        Step("appearance", () => FindFocusable(GetTree().Root, "Theme, accent colour")?.GrabFocus(), expect: "Appearance");
        Step("theme-focus", () =>
        {
            SetAnimatedBackground(true);
            FindFocusable(GetTree().Root, "Pick a theme, then choose Restart")?.GrabFocus();
        }, expect: "Pick a theme, then choose Restart");
        for (var i = 1; i <= UiTheme.Themes.Count; i++)
        {
            Step($"theme-{i}", () => Press("ui_right"), wait: 0.8, expect: "Pick a theme, then choose Restart");
        }
        // Themes apply by restarting: picking another one offers the restart, picking the current one doesn't.
        Step("theme-pick", () => Press("ui_right"), wait: 0.5, expect: "Pick a theme, then choose Restart");
        Step("theme-restart-offered", () => FindFocusable(GetTree().Root, "Saves the theme and restarts")?.GrabFocus(), expect: "Restart to apply");
        Step("theme-unpick", () =>
        {
            FindFocusable(GetTree().Root, "Pick a theme, then choose Restart")?.GrabFocus();
            Press("ui_left");
        }, wait: 0.5, expect: "Pick a theme, then choose Restart");
        // Accent colour: pick one, then back to the theme's own.
        Step("accent-focus", () => FindFocusable(GetTree().Root, "The highlight colour for this theme")?.GrabFocus(), expect: "The highlight colour for this theme");
        Step("accent-pick", () => Press("ui_right"), wait: 0.8, expect: "The highlight colour for this theme");
        Step("accent-reset", () => Press("ui_left"), wait: 0.8, expect: "The highlight colour for this theme");
        Step("crt-strong", () =>
        {
            FindFocusable(GetTree().Root, "Makes the whole screen")?.GrabFocus();
            for (var i = 0; i < 3; i++)
            {
                Press("ui_right");
            }
        }, expect: "Makes the whole screen");
        Step("crt-off", () => Press("ui_right"), expect: "Makes the whole screen");
        // Every theme, live: Browse tiles and the Settings panes, by pad and by touch.
        foreach (var t in UiTheme.Themes)
        {
            var id = t.Id;
            Step($"theme-{id}-mods", () =>
            {
                SetTheme(id);
                Tap(JoyButton.RightShoulder);  // Settings -> Mods (wraps)
            }, wait: 1.2, expect: "Browse mods", tab: "Mods");
            Step($"theme-{id}-switcher", () => Tap(JoyButton.Back), wait: 1.0, expect: "The Elder Scrolls V");
            Step($"theme-{id}-browse", () =>
            {
                Tap(JoyButton.B);
                Tap(JoyButton.RightShoulder);  // -> Browse
            }, wait: 1.0, expect: "Nexus Mods", tab: "Browse");
            Step($"theme-{id}-settings", () =>
            {
                Tap(JoyButton.LeftShoulder);  // -> Mods
                Tap(JoyButton.LeftShoulder);  // -> Settings (wraps)
            }, wait: 1.0, tab: "Settings");
        }
        Step("theme-restore", () => SetTheme("dark"), wait: 1.0);
        Step("changelog", () =>
        {
            FindFocusable(GetTree().Root, "Version, changelog")?.GrabFocus();
            Press(Pad.Accept);  // into Updates: first row is Changelog
            Press(Pad.Accept);
        });
        Step("changelog-back", () => Press(Pad.Back), expect: "Changelog");
        // Thunderstore through the stand-in site: results with icons, search with the on-screen
        // keyboard (typed with a real keyboard here), a mod's page and a download.
        Step("pick-lethal", () =>
        {
            Key(Godot.Key.G);
            FindFocusable(GetTree().Root, "Lethal Company")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.2, expect: "Browse mods", tab: "Mods");
        Step("ts-sites", () => Tap(JoyButton.RightShoulder), expect: "Thunderstore", tab: "Browse");
        Step("ts-results", () => Tap(JoyButton.A), wait: 2.0, expect: "A stable lobby");
        Step("ts-search", () => Press(Pad.Secondary), expect: "q");
        Step("ts-type", () => TypeText("more"), expect: "q");
        Step("ts-search-done", () => Key(Godot.Key.Enter), wait: 2.0, expect: "A stable lobby");
        Step("ts-details", () => Tap(JoyButton.A), wait: 2.0, expect: "Download 1.14.0");
        Step("ts-download", () => Tap(JoyButton.A), wait: 2.0, expect: "Download 1.14.0");
        Step("ts-downloads-tab", () =>
        {
            if (Main.Instance.Host!.Downloads.Items.FirstOrDefault() is not { State: Luma.Host.DownloadState.Done, Path: { } path } || !File.Exists(path))
            {
                throw new InvalidOperationException("the download didn't finish: " + Main.Instance.Host.Downloads.Items.FirstOrDefault()?.Error);
            }
            Tap(JoyButton.B);
            Tap(JoyButton.B);
            Tap(JoyButton.RightShoulder);
        }, wait: 1.2, expect: "MoreCompany from Thunderstore", tab: "Downloads");
        Step("download-options", () => Tap(JoyButton.A), expect: "Show the file");
        Step("download-options-back", () => Tap(JoyButton.B), expect: "MoreCompany from Thunderstore");
        // The finished download was installed for Lethal Company: it's in the Mods tab's load order.
        Step("mods-installed", () =>
        {
            Tap(JoyButton.LeftShoulder);
            Tap(JoyButton.LeftShoulder);
            FindFocusable(GetTree().Root, "MoreCompany:")?.GrabFocus();
        }, wait: 1.2, expect: "MoreCompany: A for options", tab: "Mods");
        Step("mod-toggle-off", () => Press(Pad.Secondary), expect: "MoreCompany: A for options, Y turns it on");
        Step("mod-page", () => Press(Pad.Accept), expect: "Turn on");
        Step("mod-turn-on", () => Press(Pad.Accept), expect: "Turn off");
        Step("mod-page-back", () => Press(Pad.Back), expect: "MoreCompany: A for options, Y turns it off");
        Step("deploy", () => FindFocusable(GetTree().Root, "For starting the game from another launcher")?.GrabFocus(), expect: "Put the mods in the game now");
        Step("deploy-run", () => Press(Pad.Accept), wait: 1.5);
        Step("deployed-check", () =>
        {
            var game = Main.Instance.Host!.ActiveGame!;
            var plugin = Directory.EnumerateFiles(Path.Combine(game.GameDir, "BepInEx", "plugins"), "*.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (plugin == null || new FileInfo(plugin).LinkTarget == null)
            {
                throw new InvalidOperationException("the mod wasn't linked into the game folder");
            }
            FindFocusable(GetTree().Root, "Puts the game folder back")?.GrabFocus();
        }, expect: "Take the mods out of the game");
        Step("undeploy", () => Press(Pad.Accept), wait: 1.2);
        Step("undeployed-check", () =>
        {
            var game = Main.Instance.Host!.ActiveGame!;
            if (Directory.Exists(Path.Combine(game.GameDir, "BepInEx")))
            {
                throw new InvalidOperationException("mod files were left in the game folder");
            }
        });
        Step("add-file", () =>
        {
            FindFocusable(GetTree().Root, "Install a mod you downloaded yourself")?.GrabFocus();
            Press(Pad.Accept);
        }, expect: "Look for mod files in");
        // Browsing a folder (home here), then B back to the start and B again out of the page.
        Step("add-file-browse", () => Press(Pad.Accept), wait: 0.8, expect: "Up one folder");
        Step("add-file-browse-back", () => Press(Pad.Back), wait: 0.8, expect: "Look for mod files in");
        Step("add-file-back", () => Press(Pad.Back), expect: "Add a mod from a file");
        // Modpacks: export this profile (full), then import it again into a new profile.
        bool PackPage() => All(GetTree().Root).OfType<Luma.App.Screens.ModPackPage>().Any(p => p.IsVisibleInTree());
        string Packs() => Luma.App.Screens.PackActions.Folder;
        Step("modpack-export", () =>
        {
            FindFocusable(GetTree().Root, "A file others can import")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, check: () => PackPage() ? null : "the export page didn't open");
        Step("modpack-export-full", () => Press("ui_right"), check: () =>
            All(GetTree().Root).OfType<Label>().Any(l => l.Text == "Inside the pack" && l.IsVisibleInTree()) ? null : "no mod marked as inside the pack");
        Step("modpack-export-run", () =>
        {
            FindFocusable(GetTree().Root, "Saves the modpack file")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 2.0, check: () =>
            Directory.Exists(Packs()) && Directory.EnumerateFiles(Packs(), "*.lumapack").Any() ? ToastShowing("Saved Lethal Company") : "no modpack file was written");
        Step("modpack-export-done", () => Press(Pad.Back), wait: 0.8, expect: "Export this profile", tab: "Mods");
        Step("modpack-import", () =>
        {
            FindFocusable(GetTree().Root, "Installs a .lumapack")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 1.0, expect: "Import Lethal Company - Default (full).lumapack");
        Step("modpack-import-confirm", () => Press(Pad.Accept), wait: 0.8, expect: "Cancel");
        Step("modpack-import-run", () =>
        {
            FindButton("Import")?.GrabFocus();
            Press(Pad.Accept);
        }, wait: 2.5, check: () =>
            Main.Instance.Host!.Mods.Store(Main.Instance.Host.ActiveGame!).State.Active == "Default (2)" ? null : "the pack's profile isn't active");
        Step("modpack-import-done", () => Press(Pad.Back), wait: 1.0, tab: "Mods");
        // Layout setting: switching to the desktop layout asks before restarting; Cancel keeps this one.
        Step("settings-tab", () => Key(Godot.Key.Key4, ctrl: true), tab: "Settings");
        Step("settings-layout", () =>
        {
            FindFocusable(GetTree().Root, "Language, controller or desktop layout")?.GrabFocus();
            Press(Pad.Accept);
        }, expect: "Controller: full screen");
        Step("settings-layout-desktop", () =>
        {
            Press("ui_right");  // Automatic -> Controller: no restart needed
            Press("ui_right");  // -> Desktop: asks first
        }, expect: "Cancel");
        Step("settings-layout-cancel", () => Press(Pad.Accept), expect: "Controller: full screen", check: () =>
            Main.Instance.Host!.Settings.Layout == "desktop" ? null : "the layout setting wasn't saved");
        // Another language: the menus change at once, and back.
        Step("language-sv", () => Luma.App.Screens.SettingsScreen.SetLanguage("sv"), wait: 1.0, tab: "Settings", check: () =>
            TranslationServer.Translate("Uninstall") != "Uninstall" ? null : "Swedish didn't load");
        Step("language-back", () => Luma.App.Screens.SettingsScreen.SetLanguage(""), wait: 0.8, check: () =>
            TranslationServer.Translate("Uninstall") == "Uninstall" ? null : "English didn't come back");
    }

    /// <summary>
    /// The desktop layout (`--desktop`): its own window with menus, tables and dialogs, driven with
    /// the mouse and keyboard, through the same flows as the controller run: pick a game, search
    /// and download a mod, turn it off and on, reorder, profiles, deploy, settings and dialogs.
    /// </summary>
    private void DesktopSteps()
    {
        static DesktopShell Shell() => Main.Instance.GetChildren().OfType<DesktopShell>().First();
        string? NoController()
        {
            var bad = All(GetTree().Root).FirstOrDefault(n => n is ButtonGlyph or HintBar or Header or FocusHighlight);
            return bad == null ? null : $"controller chrome in the desktop layout: {bad.GetType().Name} at {bad.GetPath()}";
        }
        string? DialogOpen(string title) => All(GetTree().Root).OfType<Window>().Any(w => w != GetTree().Root && w.Visible && w.Title.StartsWith(title, StringComparison.Ordinal))
            ? null : $"no '{title}' dialog open";
        string? NoDialogs() => All(GetTree().Root).OfType<Window>().FirstOrDefault(w => w != GetTree().Root && w is not PopupMenu && w.Visible) is { } w ? $"dialog still open: {w.Title}" : null;
        static string? Mod(Func<Luma.Core.Mods.GameMods, string?> check) =>
            Host().ActiveGame is { } g ? check(Host().Mods.Store(g).State) : "no active game";
        static string? MoreCompany(Luma.Core.Mods.GameMods s) => s.Mods.FirstOrDefault(m => m.Name.StartsWith("MoreCompany", StringComparison.Ordinal))?.Id;

        Step("desktop-start", () => { }, wait: 3.0, tab: "Mods", check: () =>
            NoController() ?? (Shell().GameCount >= 4 ? null : $"only {Shell().GameCount} games listed"));
        Step("desktop-pick-lethal", () => Shell().PickGame("Lethal Company"), wait: 1.5, tab: "Mods", check: () =>
            Host().ActiveGame?.Title == "Lethal Company" ? null : "Lethal Company isn't the active game");
        // Notices are small toasts in the corner, never a window-wide panel or a dialog; several stack.
        Step("desktop-scan-toast", () => Key(Godot.Key.R, ctrl: true), wait: 1.5, check: () => ToastShowing("supported game"));
        Step("desktop-toast-stack", () =>
        {
            Main.Instance.Toast("Checking for updates…");
            Main.Instance.Error("Couldn't reach GitHub to check for updates.");
        }, wait: 0.8, check: () =>
        {
            var toasts = Shell().Toasts;
            if (toasts.Cards.Count() < 3)
            {
                return $"{toasts.Cards.Count()} toasts showing, expected 3";
            }
            var rect = toasts.Cards.First().GetGlobalRect();
            var win = GetViewport().GetVisibleRect().Size;
            return rect.Size.X > win.X / 3 || rect.Size.Y > win.Y / 3 ? $"a toast covers too much: {rect}" : ToastShowing("GitHub");
        });
        Step("desktop-browse", () => Key(Godot.Key.Key2, ctrl: true), wait: 3.0, tab: "Browse", check: () =>
            Shell().BrowseView.ResultCount > 0 ? null : "no search results");
        Step("desktop-search", () =>
        {
            Key(Godot.Key.F, ctrl: true);
            TypeText("more");
            Key(Godot.Key.Enter);
        }, wait: 2.5, tab: "Browse", check: () => Shell().BrowseView.ResultCount > 0 ? null : "no results for 'more'");
        Step("desktop-mod-page", () => Shell().BrowseView.SelectResult(0), wait: 2.5, check: () =>
            Shell().BrowseView.DownloadButton != null ? null : "the mod page has no Download button");
        Step("desktop-download", () => Shell().BrowseView.DownloadButton?.EmitSignal(BaseButton.SignalName.Pressed), wait: 3.5, check: () =>
            Host().Downloads.Items.FirstOrDefault() is { State: Luma.Host.DownloadState.Done, Installed: true } ? null
                : "the download didn't finish and install: " + Host().Downloads.Items.FirstOrDefault()?.Error);
        Step("desktop-downloads", () =>
        {
            Key(Godot.Key.Key3, ctrl: true);
            Shell().DownloadsView.SelectFirst();
        }, wait: 1.2, tab: "Downloads");
        Step("desktop-download-menu", () => Shell().DownloadsView.OpenMenu(), wait: 0.8, check: () => Shell().DownloadsView.MenuOpen ? null : "no download menu");
        Step("desktop-download-menu-close", () => Key(Godot.Key.Escape), wait: 0.6, check: () => Shell().DownloadsView.MenuOpen ? "the menu stayed open" : null);
        Step("desktop-mods", () =>
        {
            Key(Godot.Key.Key1, ctrl: true);
            Shell().ModsView.SelectByName("MoreCompany");
        }, wait: 1.5, tab: "Mods", check: () => Shell().ModsView.RowCount >= 1 ? null : "the mod table is empty");
        Step("desktop-right-click", () =>
        {
            if (Shell().ModsView.RowCenter("MoreCompany") is { } at)
            {
                RightClickAt(at);
            }
        }, wait: 0.8, check: () => Shell().ModsView.MenuOpen ? null : "right-click didn't open the mod's menu");
        Step("desktop-right-click-close", () => Key(Godot.Key.Escape), wait: 0.6);
        Step("desktop-toggle-off", () =>
        {
            Shell().ModsView.SelectByName("MoreCompany");
            Key(Godot.Key.Space);
        }, wait: 1.0, check: () => Mod(s => MoreCompany(s) is { } id && !s.IsEnabled(id) ? null : "Space didn't turn MoreCompany off"));
        Step("desktop-toggle-on", () =>
        {
            Shell().ModsView.SelectByName("MoreCompany");
            Key(Godot.Key.Space);
        }, wait: 1.0, check: () => Mod(s => MoreCompany(s) is { } id && s.IsEnabled(id) ? null : "Space didn't turn MoreCompany on"));
        var before = -1;
        Step("desktop-ctrl-down", () =>
        {
            Shell().ModsView.SelectByName("MoreCompany");
            before = Host().Mods.Store(Host().ActiveGame!).State.Order.FindIndex(e => e.Id.Contains("MoreCompany", StringComparison.Ordinal));
            Key(Godot.Key.Up, ctrl: true);
        }, wait: 1.0, check: () => Mod(s =>
        {
            var now = s.Order.FindIndex(e => e.Id.Contains("MoreCompany", StringComparison.Ordinal));
            return before <= 0 || now == before - 1 ? null : $"Ctrl+Up moved it from {before} to {now}";
        }));
        Step("desktop-deploy", () => FindButton("Put mods in game")?.EmitSignal(BaseButton.SignalName.Pressed), wait: 2.0, check: () =>
        {
            var game = Host().ActiveGame!;
            var plugin = Directory.Exists(Path.Combine(game.GameDir, "BepInEx", "plugins"))
                ? Directory.EnumerateFiles(Path.Combine(game.GameDir, "BepInEx", "plugins"), "*.dll", SearchOption.AllDirectories).FirstOrDefault() : null;
            return plugin != null && new FileInfo(plugin).LinkTarget != null ? null : "the mod wasn't linked into the game folder";
        });
        Step("desktop-undeploy", () => FindButton("Take mods out of game")?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.5, check: () =>
            Directory.Exists(Path.Combine(Host().ActiveGame!.GameDir, "BepInEx")) ? "mod files were left in the game folder" : null);
        Step("desktop-new-profile", () => FindButton("New…")?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.0, check: () => DialogOpen("New profile"));
        Step("desktop-new-profile-typed", () =>
        {
            TypeText("Testing");
            Key(Godot.Key.Enter);
        }, wait: 1.2, check: () => NoDialogs() ?? Mod(s => s.Active == "Testing" ? null : $"active profile is {s.Active}"));
        Step("desktop-delete-profile", () => FindButton("Delete")?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.0, check: () => DialogOpen("Please confirm"));
        Step("desktop-delete-profile-yes", () => FindButton("Delete", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.2, check: () =>
            NoDialogs() ?? Mod(s => s.Profiles.ContainsKey("Testing") ? "the profile is still there" : null));
        Step("desktop-file-menu", () => ClickAt(new Vector2(22, 14)), wait: 0.8, check: () =>
            All(GetTree().Root).OfType<PopupMenu>().Any(p => p.Visible && p.Name == "File") ? null : "the File menu didn't open");
        Step("desktop-file-menu-close", () => Key(Godot.Key.Escape), wait: 0.6);
        Step("desktop-add-file", () => Key(Godot.Key.O, ctrl: true), wait: 1.2, check: () => DialogOpen("Add a mod from a file"));
        Step("desktop-add-file-cancel", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        var pack = "";
        void PickFile(string path)
        {
            pack = path;
            All(GetTree().Root).OfType<FileDialog>().LastOrDefault(f => f.Visible)?.EmitSignal(FileDialog.SignalName.FileSelected, path);
        }
        Step("desktop-export-pack", () => Key(Godot.Key.E, ctrl: true), wait: 1.2, check: () => DialogOpen("Export Default as a modpack"));
        Step("desktop-export-pack-save", () => PickFile(Path.Combine(Luma.App.Screens.PackActions.Folder, "Smoke pack.lumapack")), wait: 2.0, check: () =>
            File.Exists(pack) ? ToastShowing("Saved Smoke pack.lumapack") : "no modpack file was written");
        Step("desktop-export-pack-done", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-import-pack", () => Key(Godot.Key.I, ctrl: true), wait: 1.2, check: () => DialogOpen("Import a modpack"));
        Step("desktop-import-pack-pick", () => PickFile(pack), wait: 1.0, check: () => DialogOpen("Please confirm"));
        Step("desktop-import-pack-yes", () => FindButton("Import", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 2.5, check: () =>
            Mod(s => s.Active == "Default (2)" ? null : $"active profile is {s.Active}"));
        Step("desktop-import-pack-done", () => Key(Godot.Key.Escape), wait: 1.0, check: NoDialogs);
        Step("desktop-steam", () => Main.Instance.Push(new Luma.App.Screens.SteamLaunchPage(Host().ActiveGame!)), wait: 1.0, check: () => DialogOpen("Start with mods from Steam"));
        Step("desktop-steam-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-steam-restart", () => Luma.App.Screens.ModActions.PromptSteamRestart("Luma has set Lethal Company up. Steam only takes the launch option while it's closed, so one step is left: restart Steam."),
            wait: 1.0, check: () => DialogOpen("") ?? HasText("Got it"));
        Step("desktop-steam-restart-close", () => FindButton("Got it", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 0.8, check: NoDialogs);
        Step("desktop-settings", () => Key(Godot.Key.Key4, ctrl: true), wait: 1.0, tab: "Settings");
        foreach (var cat in new[] { "Mod sites", "Appearance", "Sound & feel", "Layout", "Updates", "About" })
        {
            var c = cat;
            Step("desktop-settings-" + c.Split(' ')[0].ToLowerInvariant(), () => Shell().SettingsView.Open(c), wait: 0.8, tab: "Settings",
                check: () => Shell().SettingsView.Current == c ? null : $"settings show {Shell().SettingsView.Current}");
        }
        Step("desktop-language-de", () =>
        {
            Luma.App.Screens.SettingsScreen.SetLanguage("de");
            Shell().SettingsView.Open("Layout");
        }, wait: 1.0, tab: "Settings", check: () => TranslationServer.Translate("Uninstall") != "Uninstall" ? null : "German didn't load");
        Step("desktop-language-back", () => Luma.App.Screens.SettingsScreen.SetLanguage(""), wait: 0.8);
        Step("desktop-site-setup", () => Main.Instance.Push(new Luma.App.Screens.SiteSetupPage(Host().Sites.Nexus)), wait: 1.0, check: () => DialogOpen("Set up Nexus Mods"));
        Step("desktop-site-setup-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-changelog", () => Main.Instance.ShowChangelog(), wait: 1.0, check: () => DialogOpen("Changelog"));
        Step("desktop-changelog-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-supported-games", () => Main.Instance.Push(new Luma.App.Screens.SupportedGamesPage()), wait: 1.2, check: () => DialogOpen("Supported games"));
        Step("desktop-supported-games-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-layout-switch", () => Main.Instance.ApplyLayout("controller"), wait: 1.0, check: () => DialogOpen("Please confirm"));
        Step("desktop-layout-switch-cancel", () => FindButton("Cancel", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 0.8, check: NoDialogs);
        Step("desktop-skyrim", () =>
        {
            Main.Instance.Host!.SaveSettings(Main.Instance.Host.Settings with { Layout = "auto" });
            Shell().PickGame("The Elder Scrolls V");
        }, wait: 1.5, tab: "Mods", check: () => Host().ActiveGame?.Title.StartsWith("The Elder Scrolls V", StringComparison.Ordinal) == true ? null : "Skyrim isn't active");
        Step("desktop-skyrim-plugin-mod", InstallPluginMod, wait: 1.2, tab: "Mods");
        Step("desktop-plugins", () => Key(Godot.Key.P, ctrl: true), wait: 1.2, check: () =>
            DialogOpen("Plugins") ?? (All(GetTree().Root).OfType<Tree>().Any(t => t.TooltipText == "Plugins" && t.GetRoot()?.GetChildCount() == 3) ? null : "the plugin table doesn't list the mod's three plugins"));
        Step("desktop-plugins-move", () =>
        {
            // Selects the last plugin (Smoke Patch.esp, the only non-master) and presses Move up: it can't go above the masters.
            if (All(GetTree().Root).OfType<Tree>().FirstOrDefault(t => t.TooltipText == "Plugins" && t.IsVisibleInTree()) is { } t && t.GetRoot()?.GetChild(2) is { } it)
            {
                it.Select(0);
            }
            FindButton("Sort", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed);
        }, wait: 0.8, check: () => All(GetTree().Root).OfType<Label>().Any(l => l.IsVisibleInTree() && l.Text.Contains("needs Smoke Missing.esm")) ? null : "the missing master isn't shown");
        Step("desktop-plugins-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-fomod", () => Luma.App.Screens.FomodSession.InstallFile(Host().ActiveGame!, FomodZip()), wait: 2.0, check: () => DialogOpen("Install options"));
        Step("desktop-fomod-pick", () =>
            All(GetTree().Root).OfType<CheckBox>().FirstOrDefault(c => c.Text.StartsWith("CBBE", StringComparison.Ordinal) && c.IsVisibleInTree())?.EmitSignal(BaseButton.SignalName.Pressed),
            wait: 0.8, check: () => FindButton("Next", inDialog: true) != null ? null : "no Next button after picking CBBE");
        Step("desktop-fomod-next", () => FindButton("Next", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 0.8, check: () =>
            All(GetTree().Root).OfType<CheckBox>().Any(c => c.Text.StartsWith("Physics", StringComparison.Ordinal) && c.IsVisibleInTree()) ? null : "the second step didn't show");
        Step("desktop-fomod-install", () => FindButton("Install", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 2.5, check: () =>
            NoDialogs() ?? FomodInstalled("cbbe", physics: false));
        Step("desktop-conflict-mod", InstallConflictMod, wait: 1.2, tab: "Mods");
        Tree? ConflictTree() => All(GetTree().Root).OfType<Tree>().FirstOrDefault(t => t.TooltipText == "Conflicts" && t.IsVisibleInTree());
        Step("desktop-conflicts", () => Key(Godot.Key.K, ctrl: true), wait: 1.2, check: () =>
            DialogOpen("Conflicts") ?? (ConflictTree()?.GetRoot()?.GetChildCount() == 1 ? null : "the conflict table doesn't list the one shared file"));
        Step("desktop-conflicts-pick", () =>
        {
            // Picks "Smoke Armor" (option 1; 0 is the load order) in the row's drop-down.
            if (ConflictTree() is { } t && t.GetRoot()?.GetChild(0) is { } it)
            {
                it.Select(1);
                it.SetRange(1, 1);
                t.EmitSignal(Tree.SignalName.ItemEdited);
            }
        }, wait: 0.8, check: () => ArmorWinner("Smoke Armor"));
        Step("desktop-conflicts-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-overwrite-made", GameMakesAFile, wait: 1.2, tab: "Mods");
        Step("desktop-overwrite", () => FindButton("Overwrite…")?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.0, check: () =>
            DialogOpen("Overwrite") ?? (All(GetTree().Root).OfType<ItemList>().Any(l => l.TooltipText == "Files in Overwrite" && l.ItemCount == 1) ? null : "Overwrite doesn't list the file"));
        Step("desktop-overwrite-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-tools-mod", InstallToolMod, wait: 1.2, tab: "Mods");
        Step("desktop-tools", () => Key(Godot.Key.T, ctrl: true), wait: 1.2, check: () =>
            DialogOpen("Tools") ?? (All(GetTree().Root).OfType<ItemList>().Any(l => l.TooltipText == "Found tools" && l.ItemCount >= 1) ? null : "BodySlide isn't listed as found"));
        Step("desktop-tools-run", RunScriptTool, wait: 4.0, check: () =>
            Host().Mods.OverwriteFiles(Host().ActiveGame!).Contains("mods/tool-output.txt") ? null : "the tool's output isn't in Overwrite");
        Step("desktop-tools-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-loader-needed", InstallSksePluginMod, wait: 1.2, tab: "Mods", check: () =>
            FindButton("Install Skyrim Script Extender 64") != null ? null : "no loader banner");
        Step("desktop-loaders", () => Key(Godot.Key.L, ctrl: true), wait: 1.2, check: () =>
            DialogOpen("Mod loaders") ?? (All(GetTree().Root).OfType<Tree>().Any(t => t.TooltipText == "Loaders" && t.GetRoot()?.GetChildCount() >= 1) ? null : "the loaders aren't listed"));
        Step("desktop-loaders-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-separator", () =>
        {
            var store = Host().Mods.Store(Host().ActiveGame!);
            store.AddSeparator("Visuals", store.State.Order[0].Id);
            store.SetModInfo(store.State.Mods[0].Id, category: "Textures", notes: "smoke note");
            Host().Mods.NotifyChanged(Host().ActiveGame!);
        }, wait: 1.0, tab: "Mods", check: () =>
            All(GetTree().Root).OfType<Tree>().FirstOrDefault(t => t.TooltipText == "Load order" && t.IsVisibleInTree())?.GetRoot()?.GetChild(0)?.GetText(2).Contains("Visuals") == true
                ? null : "the separator isn't the first row");
        // Own INI files per profile: the game's settings come back, the profile keeps its changes.
        string PrefsIni() => Path.Combine(Path.GetDirectoryName(SavesDir())!, "SkyrimPrefs.ini");
        Step("desktop-profile-inis", () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PrefsIni())!);
            File.WriteAllText(PrefsIni(), "[Display]\r\niSize H=720\r\n");
            Luma.App.Screens.ModInfo.SetLocal(Host().ActiveGame!, false, true);
        }, wait: 0.8, tab: "Mods", check: () => Host().Mods.Store(Host().ActiveGame!).State.HasLocalInis ? null : "the profile doesn't have its own INI files");
        Step("desktop-profile-inis-in", () =>
        {
            Host().Mods.Deploy(Host().ActiveGame!);
            File.WriteAllText(PrefsIni(), "[Display]\r\niSize H=1080\r\n");
            Host().Mods.Undeploy(Host().ActiveGame!);
        }, wait: 0.8, check: () => File.ReadAllText(PrefsIni()).Contains("720")
            && File.ReadAllText(Path.Combine(Host().Mods.ProfileDir(Host().ActiveGame!), "inis", "SkyrimPrefs.ini")).Contains("1080")
            ? null : "the INI files weren't swapped and put back");
        Step("desktop-mod-files", () =>
        {
            Host().Mods.SetHidden(Host().ActiveGame!, "local:Smoke_Armor", ["mods/meshes/"], true);
            Main.Instance.Push(new Luma.App.Screens.ModFilesPage(Host().ActiveGame!, "local:Smoke_Armor"));
        }, wait: 1.0, check: () => DialogOpen("Files") ?? (All(GetTree().Root).OfType<Tree>().FirstOrDefault(t => t.TooltipText == "The mod's files" && t.IsVisibleInTree()) is { } t
            && All(t.GetRoot()).Any(it => it.GetText(0) == "meshes/" && !it.IsChecked(0)) ? null : "the hidden folder isn't shown unticked"));
        Step("desktop-mod-files-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-left-in", LeaveModsIn, wait: 1.0, check: () => All(GetTree().Root).OfType<Window>().Any(w => w.Visible && w.Title.Length > 0 && All(w).OfType<Button>().Any(b => b.Text == "Take them out")) ? null : "no notice about mods left in");
        Step("desktop-left-in-keep", () => All(GetTree().Root).OfType<Button>().FirstOrDefault(b => b.Text == "Leave them in" && b.IsVisibleInTree())?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.0, check: () =>
            NoDialogs() ?? (Host().Mods.LeftIn([Host().ActiveGame!]).Count == 0 && Host().Mods.IsDeployed(Host().ActiveGame!) ? null : "leaving them in didn't stick"));
        Step("desktop-left-in-cleanup", () => Host().Mods.Undeploy(Host().ActiveGame!), wait: 0.5);
        Step("desktop-drop", () => Main.Instance.DropFiles([DroppedZip(), UnpackedMod()]), wait: 3.0, tab: "Mods", check: () =>
            Host().Mods.Store(Host().ActiveGame!).State is var st && st.Find("local:Smoke_Dropped") != null && st.Find("local:Smoke_Unpacked") != null ? null : "the dropped archive and folder weren't both installed");
        Step("desktop-cli-open", () => Request("open", "steam:1966720"), wait: 2.0, tab: "Mods", check: () =>
            NoDialogs() ?? (Host().ActiveGame?.Key == "steam:1966720" ? null : "luma open didn't switch to Lethal Company"));
        Step("desktop-cli-open-unknown", () => Request("open", "steam:999999"), wait: 3.0, check: () => HasText("Pick one from the list"));
        Step("desktop-cli-install-ask", () => Request("install", null, CliZip()), wait: 2.0, check: () =>
            DialogOpen("Luma") ?? HasText("Which game is Smoke Cli.zip for?")
            ?? (Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Cli") == null ? null : "installed before the confirm"));
        Step("desktop-cli-install", () => FindButton("The Elder Scrolls V: Skyrim Special Edition", inDialog: true)?.EmitSignal(BaseButton.SignalName.Pressed), wait: 2.5, tab: "Mods", check: () =>
            NoDialogs() ?? (Host().ActiveGame?.Key == "steam:489830" && Host().Mods.Store(Host().ActiveGame!).State.Find("local:Smoke_Cli") != null ? null : "the archive wasn't installed for Skyrim"));
        Step("desktop-add-folder", () => Key(Godot.Key.O, shift: true, ctrl: true), wait: 1.0, check: () => DialogOpen("Add an unpacked mod"));
        Step("desktop-add-folder-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-collection", () => Luma.App.Screens.CollectionActions.Show(SmokeCollection()), wait: 1.0, check: () =>
            All(GetTree().Root).OfType<Button>().Any(b => b.Text.StartsWith("Import with the 1 optional", StringComparison.Ordinal) && b.IsVisibleInTree()) ? null : "the collection's import choices aren't shown");
        Step("desktop-collection-import", () => All(GetTree().Root).OfType<Button>().FirstOrDefault(b => b.Text.StartsWith("Import with the 1 optional", StringComparison.Ordinal) && b.IsVisibleInTree())?.EmitSignal(BaseButton.SignalName.Pressed), wait: 2.0, check: () =>
            Host().Mods.Store(Host().ActiveGame!).State is var st && st.Active.Contains("(collection)") && st.Order.Count(e => e.Id.StartsWith("nexus:", StringComparison.Ordinal)) >= 3 ? null : "the collection's profile with its optional mod wasn't made");
        Step("desktop-collection-close", () => All(GetTree().Root).OfType<Button>().FirstOrDefault(b => b.Text == "Done" && b.IsVisibleInTree())?.EmitSignal(BaseButton.SignalName.Pressed), wait: 0.8, check: NoDialogs);
        Step("desktop-browse-nexus", () => Key(Godot.Key.Key2, ctrl: true), wait: 2.0, tab: "Browse");
        Step("desktop-gta", () => { AddFakeGta(); }, wait: 2.5);
        Step("desktop-gta-pick", () => Shell().PickGame("Grand Theft Auto: San Andreas"), wait: 2.5, tab: "Mods", check: () =>
            HasText("San Andreas needs version 1.0"));
        Step("desktop-gta-banner", () => { }, wait: 3.0, tab: "Mods", check: () => HasText("San Andreas needs version 1.0"));
        Step("desktop-gta-fix", () => FindButton("Get GTA SA Open Downgrader…")?.EmitSignal(BaseButton.SignalName.Pressed), wait: 1.0, check: () => HasText("Download and start GTA SA Open Downgrader"));
        Step("desktop-gta-fix-close", () => Key(Godot.Key.Escape), wait: 0.8, check: NoDialogs);
        Step("desktop-gta-browse", () => Key(Godot.Key.Key2, ctrl: true), wait: 2.5, tab: "Browse", check: () => HasText("2 mods on GTAinside"));
        Step("desktop-not-moddable", () => Shell().PickGame("Marvel Rivals"), wait: 1.5, tab: "Mods", check: NoController);
    }

    private static Luma.Host.AppHost Host() => Main.Instance.Host!;

    /// <summary>A toast (either layout) shows <paramref name="text"/> and no dialog window is in the way.</summary>
    private string? ToastShowing(string text)
    {
        var cards = All(GetTree().Root).OfType<ToastCard>().Where(c => c.IsVisibleInTree() && !c.Leaving).ToList();
        if (!cards.Any(c => c.Text.Contains(text, StringComparison.Ordinal)))
        {
            return $"no toast with \"{text}\" (showing: {string.Join(" | ", cards.Select(c => c.Text))})";
        }
        return All(GetTree().Root).OfType<Window>().FirstOrDefault(w => w != GetTree().Root && w is not PopupMenu && w.Visible) is { } w
            ? $"a dialog opened for a notice: {w.Title}"
            : null;
    }

    /// <summary>Some visible label or button shows <paramref name="text"/> (null), else a failure.</summary>
    private string? HasText(string text) =>
        All(GetTree().Root).Any(n => n is CanvasItem { } c && c.IsVisibleInTree() && n switch
        {
            Label l => l.Text.Contains(text, StringComparison.Ordinal),
            RichTextLabel r => r.GetParsedText().Contains(text, StringComparison.Ordinal),
            Button b => b.Text.Contains(text, StringComparison.Ordinal) || b.TooltipText.Contains(text, StringComparison.Ordinal),
            Control k => k.TooltipText.Contains(text, StringComparison.Ordinal),
            _ => false,
        }) ? null : $"nothing shows '{text}'";

    /// <summary>Adds GTA San Andreas (the Steam 3.0 layout) to the fake Steam library and scans again.</summary>
    private static void AddFakeGta()
    {
        var home = Host().Paths.Home;
        var steamapps = Path.Combine(home, ".local", "share", "Steam", "steamapps");
        var dir = Path.Combine(steamapps, "common", "Grand Theft Auto San Andreas");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "gta-sa.exe"), "");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_12120.acf"),
            "\"AppState\" { \"appid\" \"12120\" \"name\" \"Grand Theft Auto: San Andreas\" \"installdir\" \"Grand Theft Auto San Andreas\" }\n");
        Main.Instance.ScanGames();
    }

    private static IEnumerable<TreeItem> All(TreeItem item)
    {
        foreach (var c in item.GetChildren())
        {
            yield return c;
            foreach (var d in All(c))
            {
                yield return d;
            }
        }
    }

    private static Luma.Core.Sources.NexusCollection SmokeCollection() => new("Smoke Collection", "smk123", 3, "Curator", "skyrimspecialedition",
    [
        new("12604", "111", "SkyUI", "SkyUI_5_2_SE.7z", "5.2", "SkyUI Team", false),
        new("266", "222", "Unofficial Patch", "ussep.7z", "4.3", "Arthmoor", false),
        new("5", "333", "Extra", "extra.zip", "1", "Someone", true),
    ]);

    /// <summary>Mods in the game as if a launch had put them in and then been killed.</summary>
    private static void LeaveModsIn()
    {
        var game = Host().ActiveGame!;
        var m = Host().Mods.Deploy(game, temporary: true);
        Luma.Core.Mods.Deployer.Write(Host().Mods.Manifest(game), m with { Pid = 0 });
        Main.Instance.WarnLeftInGame();
    }

    /// <summary>An unpacked mod in Downloads: a folder with a plugin and a texture.</summary>
    private static string UnpackedMod()
    {
        var dir = Path.Combine(Host().Paths.Home, "Downloads", "Smoke Unpacked");
        Directory.CreateDirectory(Path.Combine(dir, "textures"));
        File.WriteAllText(Path.Combine(dir, "SmokeUnpacked.esp"), "p");
        File.WriteAllText(Path.Combine(dir, "textures", "u.dds"), "t");
        return dir;
    }

    private static string DroppedZip()
    {
        var zip = Path.Combine(Host().Paths.Data, "Smoke Dropped.zip");
        if (!File.Exists(zip))
        {
            using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
            using var w = new StreamWriter(z.CreateEntry("SmokeDropped.esp").Open());
            w.Write("dropped");
        }
        return zip;
    }

    /// <summary>What `luma open` / `luma install` drop for the app.</summary>
    private static void Request(string action, string? game, string? archive = null) =>
        Luma.Host.DesktopIntegration.Drop(Host().Paths, new Luma.Host.DesktopIntegration.Request { Action = action, Game = game, Archive = archive });

    private static string CliZip()
    {
        var zip = Path.Combine(Host().Paths.Data, "Smoke Cli.zip");
        if (!File.Exists(zip))
        {
            using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
            using var w = new StreamWriter(z.CreateEntry("SmokeCli.esp").Open());
            w.Write("from the command line");
        }
        return zip;
    }

    private static string SavesDir() => Luma.Core.Mods.ProfileFiles.SavesDir(Host().ActiveGame!, Host().Paths.Home)!;

    /// <summary>A mod archive with a FOMOD installer: a body choice (CBBE adds a step with an extra) and a patch for CBBE.</summary>
    private static string FomodZip()
    {
        var host = Main.Instance.Host!;
        var dir = host.Paths.Data;  // not Downloads: the add-file page lists that
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, "Smoke Armor.zip");
        if (File.Exists(zip))
        {
            return zip;
        }
        const string xml = """
            <config><moduleName>Smoke Armor</moduleName>
              <requiredInstallFiles><folder source="Core" destination="" /></requiredInstallFiles>
              <installSteps order="Explicit">
                <installStep name="Body"><optionalFileGroups><group name="Body type" type="SelectExactlyOne"><plugins order="Explicit">
                  <plugin name="Vanilla"><description>Fits the default body.</description><files><folder source="Bodies\Vanilla" destination="meshes" /></files>
                    <conditionFlags><flag name="body">vanilla</flag></conditionFlags><typeDescriptor><type name="Recommended" /></typeDescriptor></plugin>
                  <plugin name="CBBE"><description>For CBBE bodies.</description><files><folder source="Bodies\CBBE" destination="meshes" /></files>
                    <conditionFlags><flag name="body">cbbe</flag></conditionFlags><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                </plugins></group></optionalFileGroups></installStep>
                <installStep name="CBBE extras"><visible><flagDependency flag="body" value="cbbe" /></visible>
                  <optionalFileGroups><group name="Extras" type="SelectAny"><plugins>
                    <plugin name="Physics"><description>Bouncy.</description><files><file source="Extras\physics.esp" destination="Smoke Physics.esp" /></files>
                      <typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                  </plugins></group></optionalFileGroups></installStep>
              </installSteps>
            </config>
            """;
        using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var w = new StreamWriter(z.CreateEntry(name).Open());
            w.Write(text);
        }
        Add("fomod/ModuleConfig.xml", xml);
        Add("Core/SmokeArmor.esp", "esp");
        Add("Bodies/Vanilla/armor.nif", "vanilla");
        Add("Bodies/CBBE/armor.nif", "cbbe");
        Add("Extras/Physics.esp", "physics");
        return zip;
    }

    private static string? FomodInstalled(string body, bool physics)
    {
        var host = Main.Instance.Host!;
        var store = host.Mods.Store(host.ActiveGame!);
        if (store.State.Mods.FirstOrDefault(m => m.Name == "Smoke Armor") is not { } mod)
        {
            return "Smoke Armor wasn't installed";
        }
        var nif = Path.Combine(store.ModDir(mod.Id), "mods", "meshes", "armor.nif");
        if (!File.Exists(nif) || File.ReadAllText(nif) != body)
        {
            return $"the {body} body wasn't installed";
        }
        return File.Exists(Path.Combine(store.ModDir(mod.Id), "mods", "Smoke Physics.esp")) == physics ? null : "the extra was installed wrongly";
    }

    /// <summary>A mod that replaces Smoke Armor's mesh, installed after it (so it wins by load order).</summary>
    private static void InstallConflictMod()
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        var zip = Path.Combine(host.Paths.Data, "smoke-retexture.zip");
        if (!File.Exists(zip))
        {
            using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
            // Two top folders: one alone would be taken for a wrapper folder and dropped.
            using (var w = new StreamWriter(z.CreateEntry("meshes/armor.nif").Open()))
            {
                w.Write("retexture");
            }
            z.CreateEntry("textures/armor.dds");
        }
        host.Mods.Install(game, zip, new Luma.Core.Mods.InstalledMod { Id = "local:smoke-retexture", Site = "local", Name = "Smoke Retexture" });
        host.Mods.NotifyChanged(game);
    }

    /// <summary>A mod that carries BodySlide (CalienteTools/BodySlide/BodySlide x64.exe in Data).</summary>
    private static void InstallToolMod()
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        var zip = Path.Combine(host.Paths.Data, "smoke-bodyslide.zip");
        if (!File.Exists(zip))
        {
            using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
            z.CreateEntry("CalienteTools/BodySlide/BodySlide x64.exe");
            z.CreateEntry("CalienteTools/BodySlide/Config.xml");
        }
        host.Mods.Install(game, zip, new Luma.Core.Mods.InstalledMod { Id = "local:smoke-bodyslide", Site = "local", Name = "Smoke BodySlide" });
        host.Mods.NotifyChanged(game);
    }

    /// <summary>A mod with an SKSE plugin (Luma's own loader install is off, so nothing is fetched).</summary>
    private static void InstallSksePluginMod()
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        host.SaveSettings(host.Settings with { AutoLoaders = false });
        var zip = Path.Combine(host.Paths.Data, "smoke-skse-plugin.zip");
        if (!File.Exists(zip))
        {
            using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
            z.CreateEntry("SKSE/Plugins/po3_Tweaks.dll");
        }
        host.Mods.Install(game, zip, new Luma.Core.Mods.InstalledMod { Id = "local:smoke-tweaks", Site = "local", Name = "Smoke Tweaks" });
        host.Mods.NotifyChanged(game);
    }

    /// <summary>Adds a shell-script "tool" that writes a file into Data, and runs it with the mods in.</summary>
    private static void RunScriptTool()
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        var script = Path.Combine(host.Paths.Data, "smoke-tool.sh");
        File.WriteAllText(script, $"#!/bin/sh\necho made > \"{host.Mods.ModsDir(game)}/tool-output.txt\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        host.Mods.Store(game).SetTool(new Luma.Core.Mods.ToolDef("Smoke tool", script));
        Luma.App.Screens.ToolsPage.Run(game, host.Mods.Store(game).State.Tools.First(t => t.Name == "Smoke tool"));
    }

    /// <summary>Puts the mods in, has "the game" write a file into Data, and takes them out again: the file goes to Overwrite.</summary>
    private static void GameMakesAFile()
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        host.Mods.Deploy(game);
        File.WriteAllText(Path.Combine(host.Mods.ModsDir(game)!, "smoke-output.txt"), "made by the game");
        host.Mods.Undeploy(game);
    }

    /// <summary>Null when the mod named <paramref name="mod"/> is picked to win meshes/armor.nif.</summary>
    private static string? ArmorWinner(string mod)
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        var c = host.Mods.Plan(game).Conflicts.FirstOrDefault(x => x.Key == "mods/meshes/armor.nif");
        if (c == null)
        {
            return "no conflict over meshes/armor.nif";
        }
        var name = host.Mods.Store(game).State.Find(c.Winner)?.Name;
        return c.Picked && name == mod ? null : $"{name} wins armor.nif (picked: {c.Picked}), not {mod}";
    }

    /// <summary>Installs a small mod with a master and a plugin for the active (Bethesda) game.</summary>
    private static void InstallPluginMod()
    {
        var host = Main.Instance.Host!;
        var game = host.ActiveGame!;
        var zip = Path.Combine(host.Paths.Data, "smoke-plugins.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = z.CreateEntry("Smoke Master.esm").Open())
            {
                w.Write(Luma.Core.Mods.PluginFile.Make(Luma.Core.Mods.PluginFile.MasterFlag, "Skyrim.esm", "Smoke Base.esm"));
            }
            using (var w = z.CreateEntry("Smoke Base.esm").Open())
            {
                w.Write(Luma.Core.Mods.PluginFile.Make(Luma.Core.Mods.PluginFile.MasterFlag));
            }
            using (var w = z.CreateEntry("Smoke Patch.esp").Open())
            {
                w.Write(Luma.Core.Mods.PluginFile.Make(0, "Smoke Master.esm", "Smoke Missing.esm"));
            }
        }
        host.Mods.Install(game, zip, new Luma.Core.Mods.InstalledMod { Id = "local:smoke-plugins", Site = "local", Name = "Smoke plugins" });
        host.Mods.NotifyChanged(game);
    }

    private static IEnumerable<Node> All(Node root)
    {
        foreach (var c in root.GetChildren(true))
        {
            yield return c;
            foreach (var d in All(c))
            {
                yield return d;
            }
        }
    }

    /// <summary>A visible, enabled button by its text: in the open dialog, or in the main window.</summary>
    private Button? FindButton(string text, bool inDialog = false)
    {
        var root = inDialog ? All(GetTree().Root).OfType<Window>().LastOrDefault(w => w != GetTree().Root && w.Visible && w is not PopupMenu) as Node : GetTree().Root;
        return root == null ? null : All(root).OfType<Button>().FirstOrDefault(b => b.Text == text && b.IsVisibleInTree() && !b.Disabled);
    }

    private static void ClickAt(Vector2 at)
    {
        Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });
        Input.FlushBufferedEvents();
        Mouse(at, true);
        Mouse(at, false);
        Input.FlushBufferedEvents();
    }

    private static void RightClickAt(Vector2 at)
    {
        Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });
        Input.FlushBufferedEvents();
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = at, GlobalPosition = at });
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = false, Position = at, GlobalPosition = at });
        Input.FlushBufferedEvents();
    }

    private static void TypeText(string text)
    {
        foreach (var ch in text)
        {
            var k = (Key)char.ToUpperInvariant(ch);
            Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Unicode = ch, Pressed = true });
            Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, Unicode = ch, Pressed = false });
        }
        Input.FlushBufferedEvents();
    }

    private static void SetTheme(string id)
    {
        if (Main.Instance.Host is { } host)
        {
            host.SaveSettings(host.Settings with { Theme = id });
            Main.Instance.ApplyTheme(id);
        }
    }

    private static void SetAnimatedBackground(bool on)
    {
        if (Main.Instance.Host is { } host)
        {
            host.SaveSettings(host.Settings with { AnimatedBackground = on });
            Main.Instance.RefreshBackground();
        }
    }

    private void Step(string name, Action act, double wait = 1.0, string? expect = null, string? tab = null, Func<string?>? check = null) =>
        _steps.Enqueue((name, act, wait, expect, tab, check));

    private static Control? FindFocusable(Node root, string tooltip)
    {
        foreach (var c in root.GetChildren())
        {
            if (c is Control { FocusMode: Control.FocusModeEnum.All } ctl && ctl.TooltipText.StartsWith(tooltip, StringComparison.Ordinal) && ctl.IsVisibleInTree())
            {
                return ctl;
            }
            if (FindFocusable(c, tooltip) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private static void Joy(JoyButton b, bool pressed) =>
        Input.ParseInputEvent(new InputEventJoypadButton { Device = 0, ButtonIndex = b, Pressed = pressed });

    private static void Mouse(Vector2 at, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = at, GlobalPosition = at });

    private static void TouchTap(Control? c)
    {
        if (c == null)
        {
            return;
        }
        var at = c.GetGlobalRect().GetCenter();
        Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });
        Mouse(at, true);
        Mouse(at, false);
    }

    private static void Tap(JoyButton b)
    {
        Joy(b, true);
        Joy(b, false);
        Input.FlushBufferedEvents();
    }

    private static void Stick(float x, float y)
    {
        Input.ParseInputEvent(new InputEventJoypadMotion { Device = 0, Axis = JoyAxis.LeftX, AxisValue = x });
        Input.ParseInputEvent(new InputEventJoypadMotion { Device = 0, Axis = JoyAxis.LeftY, AxisValue = y });
    }

    private static void Key(Key k, bool shift = false, bool ctrl = false)
    {
        Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, ShiftPressed = shift, CtrlPressed = ctrl, Pressed = true });
        Input.ParseInputEvent(new InputEventKey { Keycode = k, PhysicalKeycode = k, ShiftPressed = shift, CtrlPressed = ctrl, Pressed = false });
        Input.FlushBufferedEvents();
    }

    private static void Press(string action)
    {
        Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = true });
        Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = false });
        Input.FlushBufferedEvents();
    }

    public override void _Process(double delta)
    {
        _wait -= delta;
        if (_wait > 0)
        {
            return;
        }
        if (_steps.Count == 0)
        {
            GD.Print($"smoke: done, {_shot} screenshots, {_failures} failures");
            GetTree().Quit(_failures == 0 ? 0 : 1);
            return;
        }
        var (name, act, wait, expect, tab, check) = _steps.Dequeue();
        try
        {
            act();
        }
        catch (Exception e)
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: {e}");
        }
        // Give layout and focus a few frames to settle, then capture.
        _wait = wait;
        GetTree().CreateTimer(wait - 0.15).Timeout += () => Capture(name, expect, tab, check);
    }

    private void Capture(string name, string? expect, string? tab, Func<string?>? check)
    {
        string? problem;
        try
        {
            problem = check?.Invoke();
        }
        catch (Exception e)
        {
            problem = e.ToString();
        }
        if (problem != null)
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: {problem}");
        }
        if (tab != null && Main.Instance.CurrentTab != tab)
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: expected the {tab} tab, got {Main.Instance.CurrentTab}");
        }
        var focus = GetViewport().GuiGetFocusOwner();
        // Tiles draw their title with child labels, so fall back to the tooltip (which has the title).
        var text = focus is Button { Text: { Length: > 0 } t } ? t : focus?.TooltipText ?? "";
        if (expect != null && !text.Contains(expect))
        {
            _failures++;
            GD.PushError($"smoke: step {name} failed: expected focus on '{expect}', got '{text.Split('\n')[0]}'");
        }
        GD.Print($"smoke: {name}: focus={(focus == null ? "none" : focus.GetType().Name + " '" + text.Split('\n')[0] + "'")}");
        var img = GetViewport().GetTexture().GetImage();
        img?.SavePng(Path.Combine(_outDir, $"{++_shot:00}-{name}.png"));
    }
}
