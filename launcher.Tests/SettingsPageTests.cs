using System.Text;

namespace GlazeLauncher.Tests;

/// <summary>The Windows Settings pages (<c>$</c>): the table, which pages a build and its policies show, matching by other
/// words, and what Enter starts. Every test uses <see cref="FakeOpener"/>: nothing here opens a page or a tool.</summary>
public sealed class SettingsPageTests : IDisposable
{
    private const int Win10 = SettingsPages.Windows10_1809, Win11 = 22631, Win11_24H2 = SettingsPages.Windows11_24H2;

    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public SettingsPageTests()
    {
        _settings = TestData.Settings(_dir);
        _aliases = TestData.Aliases(_settings);
    }

    public void Dispose() => _dir.Dispose();

    private sealed class FakeSystem(SettingsEnvironment env) : ISettingsSystem
    {
        public SettingsPolicy Policy { get; set; } = SettingsPolicy.None;
        public int EnvironmentReads { get; private set; }

        public SettingsEnvironment ReadEnvironment()
        {
            EnvironmentReads++;
            return env;
        }

        public SettingsPolicy ReadPolicy() => Policy;
    }

    private sealed class FakeOpener : ISettingsOpener
    {
        public List<string> Opened { get; } = [];

        public Task Open(SettingsPage page, bool elevated)
        {
            Opened.Add(page.Id + (elevated ? " (elevated)" : ""));
            return Task.CompletedTask;
        }
    }

    private static SettingsEnvironment Env(int build, bool battery = false, IReadOnlySet<string>? known = null,
        Func<string, bool>? files = null) => new(build, known, files ?? (_ => true), battery);

    private SettingsPageSearchProvider Provider(int build = Win11, SettingsPolicy? policy = null, FakeOpener? opener = null,
        SettingsEnvironment? env = null) =>
        new(new FakeSystem(env ?? Env(build)) { Policy = policy ?? SettingsPolicy.None }, opener ?? new FakeOpener(),
            loadNow: true);

    private static SearchContext Context(string query, SearchScope scope = SearchScope.Settings,
        IReadOnlyDictionary<string, double>? recents = null) =>
        new(Query.Parse(query).ToLower(), TestData.Snapshot(), recents ?? NoRecents, AliasBook.NoHits, scope);

    private static List<ResultItem> Search(SettingsPageSearchProvider provider, string query, SearchScope scope = SearchScope.Settings) =>
        provider.Search(Context(query, scope)).Where(r => r.Match.Found || query.Length == 0).Select(r => r.Item).ToList();

    /// <summary>The first row the engine would show: tier, then a title match before a subtitle one, then the score.</summary>
    private static ResultItem Best(SettingsPageSearchProvider provider, string query, SearchScope scope = SearchScope.Settings) =>
        provider.Search(Context(query, scope)).OrderByDescending(r => r.Match.Quality)
            .ThenBy(r => r.Item.SubtitleMatchStart is not null).ThenByDescending(r => r.Match.Score).First().Item;

    private static string[] Titles(SettingsPageSearchProvider provider) => provider.Shown.Select(p => p.Title).ToArray();

    // ---- the table ----

    [Fact]
    public void The_table_is_well_formed()
    {
        var all = SettingsPages.All;
        Assert.True(all.Length >= 100);
        Assert.Equal(all.Length, all.Select(p => p.Id).Distinct().Count());
        Assert.Equal(all.Length, all.Select(p => p.UsageKey).Distinct().Count());
        foreach (var page in all)
        {
            Assert.True(page.MinBuild < page.MaxBuild, page.Id);
            Assert.NotEmpty(page.Keywords);
            Assert.All(page.Keywords, k => Assert.True(k.Length > 0 && k == k.ToLowerInvariant() && k == k.Trim(), $"{page.Id}: '{k}'"));
            Assert.True(page.Renamed.Select(r => r.Build).SequenceEqual(page.Renamed.Select(r => r.Build).Order()), page.Id);
            if (page.IsSettingsPage)
            {
                Assert.Equal(page.Id, page.PageName);
                Assert.Matches("^[a-z0-9-]+$", page.PageName!);
                Assert.Null(page.SystemFile);
            }
            else Assert.NotNull(page.SystemFile);
        }
        foreach (var area in Enum.GetValues<SettingsArea>())
        {
            Assert.NotEqual("Settings", SettingsPages.AreaName(area, Win10));
            Assert.Single(SettingsPages.Glyph(area));
        }
    }

    [Fact]
    public void Every_page_this_build_offers_is_one_the_Settings_app_knows()
    {
        // The real Settings app on this PC: catches a misspelt page name in the table.
        var env = new WindowsSettingsSystem().ReadEnvironment();
        if (env.KnownPages is not { } known) return; // no Settings app (Server Core) or its names can't be read
        var unknown = SettingsPages.All.Where(p => p.PageName is { } name && env.Build >= p.MinBuild && env.Build < p.MaxBuild
            && !p.NeedsBattery && !known.Contains(name)).Select(p => p.Id);
        Assert.Empty(unknown);
    }

    // ---- versions ----

    [Fact]
    public void Each_build_shows_its_own_pages_under_its_own_names()
    {
        var old = Titles(Provider(Win10));
        Assert.Contains("Apps & features", old);
        Assert.Contains("Bluetooth & other devices", old);
        Assert.Contains("Tablet mode", old);
        Assert.Contains("Background apps", old);
        Assert.Contains("Speech, inking, & typing", old);
        Assert.DoesNotContain("Bluetooth & devices", old);                     // Windows 11 only
        Assert.DoesNotContain("Cameras", old);
        Assert.DoesNotContain("App volume and device preferences", old);       // 1903 and later
        Assert.DoesNotContain("Optional updates", old);                        // 2004 and later

        var w11 = Titles(Provider(Win11));
        Assert.Contains("Installed apps", w11);
        Assert.Contains("Bluetooth & devices", w11);
        Assert.Contains("Volume mixer", w11);
        Assert.Contains("Windows Tools", w11);
        Assert.DoesNotContain("Tablet mode", w11);                             // removed in Windows 11
        Assert.DoesNotContain("Backup", w11);
        Assert.DoesNotContain("Apps & features", w11);
        Assert.DoesNotContain("Hearing devices", w11);                         // 24H2 and later
        Assert.Contains("Hearing devices", Titles(Provider(Win11_24H2)));
    }

    [Fact]
    public void A_renamed_page_is_found_by_its_other_names()
    {
        var installed = Best(Provider(Win11), "apps & features");
        Assert.Equal("Installed apps", installed.Title);
        Assert.Equal("Settings › Apps · apps & features", installed.Subtitle);

        Assert.Equal("Apps & features", Best(Provider(Win10), "installed apps").Title);
        Assert.Equal("Settings › Update & Security", Best(Provider(Win10), "recovery").Subtitle);
        Assert.Equal("Settings › System", Best(Provider(Win11), "recovery").Subtitle); // moved in Windows 11
    }

    [Fact]
    public void Battery_pages_show_only_with_a_battery()
    {
        Assert.DoesNotContain("Battery saver", Titles(Provider(Win11)));
        Assert.Contains("Battery saver", Titles(Provider(env: Env(Win11, battery: true))));
        Assert.Contains("Energy saver", Titles(Provider(env: Env(Win11_24H2, battery: true))));
    }

    [Fact]
    public void Pages_the_Settings_app_doesnt_know_and_missing_tools_are_hidden()
    {
        var known = SettingsPages.All.Select(p => p.PageName).OfType<string>().Where(n => n != "nightlight").ToHashSet();
        var titles = Titles(Provider(env: Env(Win11, known: known, files: file => file != "gpedit.msc")));
        Assert.DoesNotContain("Night light", titles);
        Assert.DoesNotContain("Local Group Policy Editor", titles);   // not on Home editions
        Assert.Contains("Display", titles);
        Assert.Contains("Device Manager", titles);

        // Without the ms-settings handler only the classic tools are left.
        var noApp = Titles(Provider(env: Env(Win11) with { SettingsApp = false }));
        Assert.DoesNotContain("Display", noApp);
        Assert.Contains("Device Manager", noApp);
    }

    [Fact]
    public void The_Settings_apps_page_names_are_read_from_its_binaries_and_trusted_only_when_plausible()
    {
        var bytes = Encoding.Unicode.GetBytes("x\0ms-settings:display\0ms-settings:Network-WIFI?x=1 ms-settings: ms-settings:about")
            .Concat(Encoding.ASCII.GetBytes("ms-settings:ascii")).ToArray();
        var names = new HashSet<string>();
        SettingsCatalog.ScanPageNames(bytes, names);
        Assert.Equal(["about", "display", "network-wifi"], names.Order());

        Assert.Null(SettingsCatalog.Trusted(names));                                          // too few: table only
        var many = Enumerable.Range(0, SettingsCatalog.MinKnownPages).Select(i => $"p{i}").ToHashSet();
        Assert.Null(SettingsCatalog.Trusted(many));                                            // no display
        many.Add("display");
        Assert.NotNull(SettingsCatalog.Trusted(many));
    }

    // ---- policies ----

    [Fact]
    public void SettingsPageVisibility_shows_only_or_hides_pages()
    {
        var only = Titles(Provider(policy: new SettingsPolicy(PageVisibility: "showonly:display;ms-settings:about")));
        Assert.Contains("Display", only);
        Assert.Contains("About", only);
        Assert.DoesNotContain("Wi-Fi", only);
        Assert.Contains("Device Manager", only); // a classic tool isn't a Settings page

        var hidden = Titles(Provider(policy: new SettingsPolicy(PageVisibility: " Hide: Display ; network-wifi ")));
        Assert.DoesNotContain("Display", hidden);
        Assert.DoesNotContain("Wi-Fi", hidden);
        Assert.Contains("About", hidden);

        Assert.True(new SettingsPolicy(PageVisibility: "nonsense").ShowsPage("display"));
    }

    [Fact]
    public void Control_Panel_policies_hide_tools_and_NoControlPanel_hides_everything()
    {
        var disallowed = Titles(Provider(policy: new SettingsPolicy(HiddenCpl: new HashSet<string>(["microsoft.devicemanager"],
            StringComparer.OrdinalIgnoreCase))));
        Assert.DoesNotContain("Device Manager", disallowed);
        Assert.Contains("Power Options", disallowed);

        var only = Titles(Provider(policy: new SettingsPolicy(OnlyCpl: new HashSet<string>(["Microsoft.Mouse"], StringComparer.OrdinalIgnoreCase))));
        Assert.Contains("Mouse Properties", only);
        Assert.DoesNotContain("Power Options", only);
        Assert.Contains("Environment variables", only); // not a Control Panel item
        Assert.Contains("Display", only);

        var none = Provider(policy: new SettingsPolicy(NoControlPanel: true));
        Assert.Empty(none.Shown);
        Assert.False(none.Offers);
    }

    [Fact]
    public async Task Policies_are_read_again_on_each_open_and_the_environment_once()
    {
        var system = new FakeSystem(Env(Win11));
        var provider = new SettingsPageSearchProvider(system, new FakeOpener(), loadNow: true);
        Assert.Contains("Display", Titles(provider));

        system.Policy = new SettingsPolicy(PageVisibility: "hide:display");
        await provider.RefreshAsync(TestData.Snapshot());
        Assert.DoesNotContain("Display", Titles(provider));
        Assert.Equal(1, system.EnvironmentReads);
    }

    // ---- matching ----

    [Theory]
    [InlineData("wifi", "Wi-Fi")]
    [InlineData("resolution", "Display")]
    [InlineData("dark", "Colors")]
    [InlineData("path", "Environment variables")]
    [InlineData("bluetooth", "Bluetooth & devices")]
    [InlineData("mic", "Microphone")]
    [InlineData("hidden files", "File Explorer Options")]
    [InlineData("time zone", "Date & time")]
    [InlineData("disp", "Display")]
    public void Other_words_find_the_page(string query, string title)
    {
        Assert.Equal(title, Best(Provider(Win11), query).Title);
    }

    [Fact]
    public void The_word_that_matched_shows_in_the_subtitle()
    {
        var display = Best(Provider(Win11), "resolution");
        Assert.Equal("Settings › System · resolution", display.Subtitle);
        Assert.Equal("Settings › System · ".Length, display.SubtitleMatchStart);

        var exact = Best(Provider(Win11), "display");
        Assert.Equal("Settings › System", exact.Subtitle);
        Assert.Null(exact.SubtitleMatchStart);

        var uninstall = Search(Provider(Win11), "uninstall").Select(r => r.Title).ToList();
        Assert.Contains("Installed apps", uninstall);
        Assert.Contains("Programs and Features", uninstall);
        Assert.Equal("Control Panel", Best(Provider(Win11), "device manager").Subtitle);
        Assert.Equal("Windows Tools · needs administrator", Best(Provider(Win11), "disk management").Subtitle);
    }

    [Fact]
    public void The_main_page_comes_before_the_privacy_page_of_the_same_name()
    {
        var provider = Provider(Win11);
        var speech = provider.Search(Context("speech")).OrderByDescending(r => r.Match).Select(r => r.Item.Subtitle).ToList();
        Assert.Equal("Settings › Time & language", speech[0]);
        Assert.Equal("Settings › Privacy & security", speech[1]);
    }

    [Fact]
    public void All_shows_only_word_matches_and_leaves_Start_menu_tools_to_Apps()
    {
        var provider = Provider(Win11);
        Assert.Contains(Search(provider, "services"), r => r.Title == "Services");
        Assert.DoesNotContain(Search(provider, "services", SearchScope.All), r => r.Title == "Services");
        Assert.Contains(Search(provider, "display", SearchScope.All), r => r.Title == "Display");

        Assert.DoesNotContain(provider.Search(Context("dsply", SearchScope.All)), r => r.Item.Title == "Display");
        Assert.Contains(provider.Search(Context("dsply")), r => r.Item.Title == "Display");
        // "@3": still found, so it can open there (SearchEngine adds Open on workspace 3 for its LaunchTarget).
        Assert.NotNull(Assert.Single(provider.Search(Context("display @3", SearchScope.All)), r => r.Item.Title == "Display").Item.LaunchTarget);
    }

    [Fact]
    public void An_empty_query_lists_everything_in_its_scope_and_only_recent_pages_at_home()
    {
        var provider = Provider(Win11);
        Assert.Equal(provider.Shown.Count, provider.Search(Context("")).Count());
        Assert.Empty(provider.Search(Context("", SearchScope.All)));
        var recents = new Dictionary<string, double> { ["set:display"] = 1 };
        Assert.Equal(["Display"], provider.Search(Context("", SearchScope.All, recents)).Select(r => r.Item.Title));
    }

    // ---- the engine: switch, scope and section ----

    [Fact]
    public void The_switch_is_on_by_default_with_three_rows_in_All_and_off_leaves_no_chip()
    {
        Assert.True(new LauncherSettings().Search.Providers.SettingsPages);
        Assert.Equal(3, new LauncherSettings().Search.SectionSizes.Settings);
        var usage = TestData.Usage(_dir);
        var engine = new SearchEngine([Provider(Win11)], usage, _aliases, _settings);

        Assert.Contains(SearchScope.Settings, engine.AvailableScopes());
        Assert.Equal(SearchScope.Settings, engine.ForPrefix('$'));
        var rows = engine.Search(Query.Parse("sound"), TestData.Snapshot());
        Assert.Equal("Top hit", rows[0].Title);
        Assert.Equal("Sound", rows[1].Title);
        Assert.Contains(rows, r => r.IsHeader && r.Title == "Windows settings" && r.Subtitle == "$ for all");

        Assert.True(_settings.Update(s => s.Search.SectionSizes.Settings = 0));
        Assert.Empty(engine.Search(Query.Parse("sound"), TestData.Snapshot()));
        Assert.NotEmpty(engine.Search(Query.Parse("sound"), TestData.Snapshot(), SearchScope.Settings));

        Assert.True(_settings.Update(s => s.Search.Providers.Set(ProviderSwitches.SettingsPagesKey, false)));
        Assert.Empty(engine.Search(Query.Parse("sound"), TestData.Snapshot(), SearchScope.Settings));
        Assert.DoesNotContain(SearchScope.Settings, engine.AvailableScopes());
    }

    [Fact]
    public void An_app_of_the_same_name_ranks_above_the_page()
    {
        var usage = TestData.Usage(_dir);
        var app = new FakeProvider(ResultKind.App, _ => [TestData.Hit("Camera", MatchQuality.Exact, 1000)], priority: 12);
        var engine = new SearchEngine([app, Provider(Win10)], usage, _aliases, _settings);
        var rows = engine.Search(Query.Parse("camera"), TestData.Snapshot());
        Assert.Equal("Camera", rows[1].Title);
        Assert.Contains(rows, r => r.Title == "Camera" && r.Subtitle == "Settings › Privacy");
    }

    // ---- actions ----

    [Fact]
    public async Task Enter_opens_the_page_and_admin_tools_ask_for_elevation()
    {
        var opener = new FakeOpener();
        var provider = Provider(Win11, opener: opener);
        var context = new ActionContext(TestData.Snapshot(), null);

        var display = Best(provider, "display").Actions(context);
        Assert.Equal("Open", display[0].Title);
        await display[0].Run!();
        Assert.Equal("Copy link", display[1].Title);
        Assert.Equal("ms-settings:display", display[1].Detail);
        Assert.DoesNotContain(display, a => a.Title == "Run as administrator"); // Settings pages never elevate

        var disk = Best(provider, "disk management").Actions(context);
        Assert.Equal("Open as administrator", disk[0].Title);
        await disk[0].Run!();

        var devices = Best(provider, "device manager").Actions(context);
        var admin = Assert.Single(devices, a => a.Title == "Run as administrator");
        Assert.Equal(KeyChord.CtrlShiftEnter, admin.Shortcut);
        await admin.Run!();

        Assert.Equal(["display", "diskmgmt (elevated)", "devmgmt (elevated)"], opener.Opened);
        Assert.Contains(Best(provider, "path").Actions(context), a => a.Detail == "rundll32.exe sysdm.cpl,EditEnvironmentVariables");
    }

    [Fact]
    public void An_elevated_console_starts_through_mmc_with_its_full_path()
    {
        var disk = SettingsPages.All.Single(p => p.Id == "diskmgmt");
        var (file, arguments) = ShellSettingsOpener.StartInfo(disk, elevated: true);
        Assert.Equal("mmc.exe", file);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "diskmgmt.msc"), arguments);
        Assert.Equal(("diskmgmt.msc", ""), ShellSettingsOpener.StartInfo(disk, elevated: false));
        Assert.Equal(("ms-settings:display", ""), ShellSettingsOpener.StartInfo(SettingsPages.All.Single(p => p.Id == "display"), false));
    }

    [Fact]
    public void An_alias_names_its_page()
    {
        var provider = Provider(Win11);
        Assert.Equal("Installed apps", provider.DescribeAlias("set:appsfeatures"));
        Assert.Equal("Tablet mode", provider.DescribeAlias("set:tabletmode")); // not on this build: its table name
        Assert.Null(provider.DescribeAlias("set:nope"));
    }
}
