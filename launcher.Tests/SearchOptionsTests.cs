namespace GlazeLauncher.Tests;

/// <summary>The General and Search settings: their defaults, how they load, and how the engine and scopes follow them.</summary>
public sealed class SearchOptionsTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly UsageStore _usage;

    public SearchOptionsTests() => _usage = TestData.Usage(_dir);

    public void Dispose() => _dir.Dispose();

    private SearchEngine Engine(SettingsStore? settings, params ISearchProvider[] providers) =>
        new(providers, _usage, TestData.Aliases(settings ?? TestData.Settings(_dir)), settings);

    private static string[] Titles(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToArray();

    private static ProviderResult[] Many(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => TestData.Hit($"{prefix}{i}", score: 500 - i)).ToArray();

    [Fact]
    public void Defaults_match_the_behaviour_before_these_settings()
    {
        var s = new LauncherSettings();

        Assert.Equal(720, s.WindowWidth);
        Assert.Equal((6, 4, 40), (s.Home.Recent, s.Home.RecentlyOpened, s.Home.OpenWindows));
        Assert.True(s.Search.OpenWindowsFirst);
        var p = s.Search.Providers;
        Assert.True(p.Apps && p.Windows && p.Tabs && p.Folders && p.Files && p.Commands);
        var z = s.Search.SectionSizes;
        Assert.Equal((5, 4, 3, 3, 5), (z.Windows, z.Apps, z.Tabs, z.Commands, z.Files));
    }

    [Fact]
    public void New_keys_are_written_with_the_defaults()
    {
        var text = File.ReadAllText(TestData.Settings(_dir).FilePath);

        Assert.Contains("\"windowWidth\": 720", text);
        Assert.Contains("\"recentlyOpened\": 4", text);
        Assert.Contains("\"openWindowsFirst\": true", text);
        Assert.Contains("\"sectionSizes\"", text);
        Assert.Contains("\"tabs\": true", text);
    }

    [Fact]
    public void Out_of_range_values_and_nulls_are_fixed_on_load()
    {
        var s = TestData.Settings(_dir, """
            {
              "windowWidth": 100,
              "home": { "recent": -3, "openWindows": 999 },
              "search": { "providers": null, "sectionSizes": { "apps": 99, "tabs": -1 } }
            }
            """).Current;

        Assert.Equal(560, s.WindowWidth);
        Assert.Equal((0, 4, 200), (s.Home.Recent, s.Home.RecentlyOpened, s.Home.OpenWindows));
        Assert.True(s.Search.Providers.Apps);
        Assert.Equal((20, 0, 5), (s.Search.SectionSizes.Apps, s.Search.SectionSizes.Tabs, s.Search.SectionSizes.Windows));
        Assert.Equal(1200, TestData.Settings(_dir, """{ "windowWidth": 5000, "home": null, "search": null }""").Current.WindowWidth);
    }

    [Fact]
    public void Unknown_keys_inside_the_new_sections_survive_a_save()
    {
        var store = TestData.Settings(_dir, """
            { "search": { "futureSearch": 1, "providers": { "futureProvider": false }, "sectionSizes": { "futureSize": 2 } },
              "home": { "futureHome": "x" } }
            """);

        store.Update(s => s.WindowWidth = 800);

        var text = File.ReadAllText(store.FilePath);
        Assert.Contains("\"futureSearch\": 1", text);
        Assert.Contains("\"futureProvider\": false", text);
        Assert.Contains("\"futureSize\": 2", text);
        Assert.Contains("\"futureHome\": \"x\"", text);
    }

    [Fact]
    public void A_settings_file_with_defaults_ranks_exactly_like_no_settings()
    {
        ISearchProvider[] providers =
        [
            new FakeProvider(ResultKind.Window, [TestData.Hit("w0", MatchQuality.Exact, 1000), .. Many("w", 7).Skip(1)]),
            new FakeProvider(ResultKind.App, Many("a", 6)),
            new FakeProvider(ResultKind.Tab, Many("t", 5)),
            new FakeProvider(ResultKind.File, Many("f", 5)),
        ];
        var withFile = Engine(TestData.Settings(_dir), providers).Search(Query.Parse("x"), TestData.Snapshot());
        var without = new SearchEngine(providers, _usage, TestData.Aliases(TestData.Settings(_dir))).Search(Query.Parse("x"), TestData.Snapshot());

        Assert.Equal(Titles(without), Titles(withFile));
    }

    [Fact]
    public async Task A_provider_switched_off_searches_nowhere_and_isnt_refreshed()
    {
        var store = TestData.Settings(_dir, """{ "search": { "providers": { "apps": false, "tabs": false } } }""");
        var tabs = new FakeRefreshingProvider(ResultKind.Tab, ProviderSwitches.TabsKey);
        var windows = new FakeRefreshingProvider(ResultKind.Window, ProviderSwitches.WindowsKey);
        var engine = Engine(store,
            new FakeProvider(ResultKind.App, _ => [TestData.Hit("App")], settingKey: ProviderSwitches.AppsKey),
            new FakeProvider(ResultKind.Command, _ => [TestData.Hit("Command")], settingKey: ProviderSwitches.CommandsKey),
            tabs, windows);

        Assert.Equal(["Top hit", "Command"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot())));
        Assert.Empty(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps));
        await engine.RefreshAsync(TestData.Snapshot());
        Assert.Equal((0, 1), (tabs.Refreshes, windows.Refreshes));
    }

    [Fact]
    public void Size_0_keeps_a_kind_out_of_All_but_not_out_of_its_scope()
    {
        var store = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "apps": 0 } } }""");
        _usage.Record("App", "11");
        var engine = Engine(store,
            new FakeProvider(ResultKind.App, TestData.Hit("App", MatchQuality.Exact, 1000)),
            new FakeProvider(ResultKind.Command, TestData.Hit("Command")));

        Assert.Equal(["Top hit", "Command"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot())));
        Assert.DoesNotContain("App", Titles(engine.Search(Query.Parse(""), TestData.Snapshot())));
        Assert.Equal(["App"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps)));
    }

    [Fact]
    public void Section_sizes_and_home_limits_come_from_the_settings()
    {
        var store = TestData.Settings(_dir, """
            { "search": { "sectionSizes": { "windows": 2 } }, "home": { "recent": 2, "recentlyOpened": 0, "openWindows": 3 } }
            """);
        foreach (var key in new[] { "r1", "r1", "r1", "r2", "r2", "r3" }) _usage.Record(key, "11");
        var windows = Enumerable.Range(0, 5).Select(i => TestData.Hit($"win{i}", score: 500 - i, window: TestData.Window("x", workspace: "12"))).ToArray();
        var engine = Engine(store,
            new FakeProvider(ResultKind.Window, windows),
            new FakeProvider(ResultKind.App, [TestData.Hit("top", MatchQuality.Exact, 1000), .. new[] { "r1", "r2", "r3" }.Select(k => TestData.Hit(k, MatchQuality.None))]),
            new FakeProvider(ResultKind.File, new ProviderResult(TestData.Item("opened"), default, HomeSection: "Recently opened", HomeRank: 1)));

        Assert.Equal(["Top hit", "top", "Open windows", "win0", "win1", "Show all 5 open windows"],
            Titles(engine.Search(Query.Parse("x"), TestData.Snapshot())));
        Assert.Equal(["Recent", "r1", "r2", "Open windows", "win0", "win1", "win2"],
            Titles(engine.Search(Query.Parse(""), TestData.Snapshot())));
    }

    [Fact]
    public void Without_open_windows_first_only_tier_and_score_decide()
    {
        var store = TestData.Settings(_dir, """{ "search": { "openWindowsFirst": false } }""");
        var engine = Engine(store, new FakeProvider(ResultKind.Window,
            TestData.Hit("Zed", MatchQuality.Strong, 500),
            TestData.Hit("Here", MatchQuality.Strong, 100, TestData.Window("w", workspace: "11")),
            TestData.Hit("Elsewhere", MatchQuality.Strong, 100, TestData.Window("w", workspace: "12")),
            TestData.Hit("Aardvark", MatchQuality.Strong, 500)));

        Assert.Equal(["Aardvark", "Zed", "Elsewhere", "Here"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Windows)));
    }

    [Fact]
    public void A_scope_chip_stays_while_any_provider_behind_it_is_on()
    {
        ISearchProvider[] providers =
        [
            new FakeProvider(ResultKind.App, _ => [], settingKey: ProviderSwitches.AppsKey),
            new FakeProvider(ResultKind.Window, _ => [], settingKey: ProviderSwitches.WindowsKey),
            new FakeProvider(ResultKind.Tab, _ => [], settingKey: ProviderSwitches.TabsKey),
            new FakeProvider(ResultKind.File, _ => [], settingKey: ProviderSwitches.FoldersKey),
            new FakeProvider(ResultKind.File, _ => [], settingKey: ProviderSwitches.FilesKey),
            new FakeProvider(ResultKind.Command, _ => [], settingKey: ProviderSwitches.CommandsKey),
            new FakeProvider(ResultKind.Workspace, _ => []),
        ];
        SearchScope[] all = [SearchScope.All, SearchScope.Apps, SearchScope.Windows, SearchScope.Tabs, SearchScope.Files, SearchScope.Commands];

        Assert.Equal(all, Engine(TestData.Settings(_dir), providers).AvailableScopes());
        Assert.Equal(all, Engine(TestData.Settings(_dir, """{ "search": { "providers": { "windows": false, "folders": false } } }"""), providers).AvailableScopes());
        Assert.Equal([SearchScope.All, SearchScope.Windows, SearchScope.Commands],
            Engine(TestData.Settings(_dir, """{ "search": { "providers": { "apps": false, "tabs": false, "folders": false, "files": false } } }"""), providers)
                .AvailableScopes());
    }

    [Fact]
    public void Shell_and_file_search_settings_are_cleaned_on_load()
    {
        var store = TestData.Settings(_dir, """{ "shell": { "default": "PowerShell" }, "search": { "fileMinLetters": 0 } }""");
        Assert.Equal(("powershell", 1), (store.Current.Shell.Default, store.Current.Search.FileMinLetters));
        store = TestData.Settings(_dir, """{ "shell": { "default": "bash" }, "search": { "fileMinLetters": 40 } }""");
        Assert.Equal(("", 6), (store.Current.Shell.Default, store.Current.Search.FileMinLetters));
        Assert.Equal(("", 3), (new LauncherSettings().Shell.Default, new LauncherSettings().Search.FileMinLetters));
    }

    [Fact]
    public void An_empty_scope_says_why_and_the_footer_counts_the_actions_without_a_key()
    {
        Assert.StartsWith("No tabs: open Chrome, Edge or Explorer tabs", Scopes.EmptyFooter(SearchScope.Tabs));
        Assert.StartsWith("Type to search   Backspace all results", Scopes.EmptyFooter(SearchScope.Apps));

        ResultAction Row(string title, KeyChord? key = null) => new(title, "", () => Task.CompletedTask, Shortcut: key);
        Assert.Equal("Ctrl+K +2 actions", Scopes.ActionsHint([Row("Open"), Row("New window", KeyChord.CtrlEnter), Row("Copy path"), Row("Pin")]));
        Assert.Equal("Ctrl+K actions", Scopes.ActionsHint([Row("Open"), Row("Close", Chords.Close)]));

        // The Actions button (roadmap D2) says the same, and in the action list it goes back.
        Assert.Equal("Actions +2 Ctrl+K", Scopes.ActionsButtonText([Row("Open"), Row("New window", KeyChord.CtrlEnter), Row("Copy path"), Row("Pin")], false));
        Assert.Equal("Actions Ctrl+K", Scopes.ActionsButtonText(null, false));
        Assert.Equal("Esc Back", Scopes.ActionsButtonText(null, true));
        Assert.True(new LauncherSettings().Home.DiscoveryButtons);
    }

    [Fact]
    public void The_home_footer_lists_the_available_prefixes()
    {
        Assert.Equal("Type to search   . apps   < windows and tabs   ^ tabs   ? files   % env   > commands   $ Windows settings   = calculator   ! keys   \" clipboard   ; recent   & processes   * loose   Ctrl+Tab scope   Esc close",
            Scopes.HomeFooter(Scopes.List.Select(s => s.Scope)));
        Assert.Equal("Type to search   . apps   < windows and tabs   > commands   * loose   Ctrl+Tab scope   Esc close",
            Scopes.HomeFooter([SearchScope.All, SearchScope.Apps, SearchScope.Windows, SearchScope.Commands]));
        Assert.Equal("Type to search   * loose   Ctrl+Tab scope   Esc close", Scopes.HomeFooter([SearchScope.All]));
    }

    /// <summary>Refreshes when the test says, or fails.</summary>
    private sealed class ControlledProvider(Func<Task> refresh) : FakeProvider(ResultKind.Tab, _ => []), IRefreshableSearchProvider
    {
        public Task RefreshAsync(WmSnapshot snapshot) => refresh();
    }

    [Fact]
    public async Task Each_provider_reports_its_refresh_alone_and_a_failing_one_holds_back_nothing()
    {
        var slow = new TaskCompletionSource();
        int refreshed = 0;
        var engine = Engine(null,
            new ControlledProvider(() => slow.Task),
            new ControlledProvider(() => throw new TimeoutException("browser busy")),
            new ControlledProvider(() => Task.FromException(new InvalidOperationException("broken"))),
            new ControlledProvider(() => Task.CompletedTask));

        var all = engine.RefreshAsync(TestData.Snapshot(), () => Interlocked.Increment(ref refreshed));

        Assert.Equal(1, refreshed); // the quick one, while the slow one is still busy
        Assert.False(all.IsCompleted);
        slow.SetResult();
        await all; // never faults
        Assert.Equal(2, refreshed);
    }

    [Fact]
    public void Every_switch_and_section_size_has_its_own_row_in_the_tables()
    {
        var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
        var keys = typeof(ProviderSwitches).GetFields(flags).Where(f => f.IsLiteral && f.Name.EndsWith("Key"))
            .Select(f => (string)f.GetRawConstantValue()!).Order().ToList();
        Assert.Equal(keys, ProviderSwitches.ByKey.Keys.Order());
        var switches = typeof(ProviderSwitches).GetProperties().Where(p => p.PropertyType == typeof(bool)).ToList();
        foreach (var (_, (get, set)) in ProviderSwitches.ByKey)
        {
            var s = new ProviderSwitches();
            set(s, false);
            Assert.False(get(s));
            Assert.Single(switches, p => !(bool)p.GetValue(s)!); // its own property, no other
        }

        Assert.Equal(Enum.GetValues<ResultKind>().Where(k => k != ResultKind.Workspace).Order(), SectionSizes.ByKind.Keys.Order());
        var sizes = typeof(SectionSizes).GetProperties().Where(p => p.PropertyType == typeof(int)).ToList();
        foreach (var (_, (get, set)) in SectionSizes.ByKind)
        {
            var s = new SectionSizes();
            set(s, 17);
            Assert.Equal(17, get(s));
            Assert.Single(sizes, p => (int)p.GetValue(s)! == 17);
        }
    }

    [Fact]
    public void The_section_table_names_every_saved_size_and_switch_once()
    {
        // Its keys are the saved names (search.sectionSizes), so a rename would lose the user's sizes.
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(TestData.Settings(_dir).FilePath))!["search"]!;
        Assert.Equal(saved["sectionSizes"]!.AsObject().Select(p => p.Key).Order(), Sections.All.Select(s => s.Key).Order());
        Assert.Equal(saved["providers"]!.AsObject().Select(p => p.Key).Order(), Sections.All.SelectMany(s => s.Switches).Order());
        Assert.Equal(SectionSizes.ByKind.Keys.Order(), Sections.All.Select(s => s.Kind).Order());
        // Each section's "Show all" scope shows its kind; each kind of result has its built-in scope.
        foreach (var section in Sections.All) Assert.True(Scopes.Includes(section.Scope, section.Kind), section.Key);
        Assert.Equal(SectionOrder.Default, Sections.All.Where(s => s.Ordered).Select(s => s.Key));
        Assert.Equal(Scopes.List.Count, Scopes.List.Select(s => s.Prefix).Distinct().Count());
    }

    [Fact]
    public void Section_sizes_and_switches_saved_by_name_load_and_save_as_they_were()
    {
        // A settings file in the form every earlier build wrote: each value is distinct, so a mix-up would show.
        var sizes = Sections.All.Select((s, i) => (s.Key, Rows: i + 1)).ToList();
        var json = "{ \"search\": { \"sectionSizes\": { " + string.Join(", ", sizes.Select(s => $"\"{s.Key}\": {s.Rows}")) + " }, " +
                   "\"providers\": { \"windowsActions\": false, \"folders\": false, \"settingsPages\": false } } }";
        var store = TestData.Settings(_dir, json);

        foreach (var (key, rows) in sizes)
            Assert.Equal(rows, store.Current.Search.SectionSizes.For(Sections.ForKey(key)!.Kind));
        var off = ProviderSwitches.ByKey.Keys.Where(k => !store.Current.Search.Providers.IsOn(k)).Order();
        Assert.Equal(["folders", "settingsPages", "windowsActions"], off);

        Assert.True(store.Update(s => s.WindowWidth = 800)); // any save writes the sections back
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(store.FilePath))!["search"]!;
        foreach (var (key, rows) in sizes) Assert.Equal(rows, saved["sectionSizes"]![key]!.GetValue<int>());
        Assert.False(saved["providers"]!["settingsPages"]!.GetValue<bool>());
        Assert.True(saved["providers"]!["settings"] is null && saved["sectionSizes"]!["settingsPages"] is null);
    }
    [Fact]
    public void Every_section_size_is_clamped()
    {
        var store = TestData.Settings(_dir, """
            { "search": { "sectionSizes": { "windows": 99, "apps": -3, "shortcuts": 99, "tabs": 99, "explorerTabs": 99,
              "favorites": 99, "commands": 99, "settings": 99, "files": 99, "keys": 99, "clipboard": 99, "calculator": 99,
              "paths": 99, "env": 99, "recentSearches": 99, "processes": 99 } } }
            """);

        foreach (var (kind, (get, _)) in SectionSizes.ByKind)
            Assert.Equal(kind == ResultKind.App ? 0 : SectionSizes.Max, get(store.Current.Search.SectionSizes));
    }

    [Fact]
    public void A_saved_section_order_is_cleaned_and_the_default_isnt_written()
    {
        Assert.DoesNotContain("sectionOrder", File.ReadAllText(TestData.Settings(_dir).FilePath));
        var store = TestData.Settings(_dir, """
            { "search": { "sectionOrder": [" Files ", "nope", "files", "plugin:", "", null, "plugin:vs:code", "WINDOWS"] } }
            """);
        Assert.Equal(["files", "plugin:vs:code", "windows"], store.Current.Search.SectionOrder);
        Assert.Null(TestData.Settings(_dir, $$"""{ "search": { "sectionOrder": [{{string.Join(", ", SectionOrder.Default.Select(k => $"\"{k}\""))}}] } }""")
            .Current.Search.SectionOrder);
        Assert.Null(SectionOrder.Clean([]));
    }

    [Fact]
    public void Missing_sections_go_to_their_default_place_and_new_plugin_searches_go_last()
    {
        Assert.Equal([.. SectionOrder.Default, "plugin:a:x"], SectionOrder.Resolve(null, ["plugin:a:x"]));
        Assert.Equal(
            ["paths", "files", "env", "keys", "clipboard", "recentSearches", "processes", "plugin:gone:z", "windows", "apps", "shortcuts", "tabs", "favorites", "explorerTabs", "commands",
             "settings", "plugin:a:x"],
            SectionOrder.Resolve(["files", "plugin:gone:z", "windows"], ["plugin:a:x", "plugin:gone:z"]));
    }

    [Fact]
    public void The_saved_order_moves_the_sections_but_not_the_top_hit()
    {
        var store = TestData.Settings(_dir, """{ "search": { "sectionOrder": ["commands", "files", "apps", "windows"] } }""");
        var engine = Engine(store,
            new FakeProvider(ResultKind.Window, TestData.Hit("w0", MatchQuality.Exact, 1000), TestData.Hit("w1")),
            new FakeProvider(ResultKind.App, TestData.Hit("a0"), TestData.Hit("a1")),
            new FakeProvider(ResultKind.Command, TestData.Hit("c0")),
            new FakeProvider(ResultKind.File, TestData.Hit("f0")));

        Assert.Equal(["Top hit", "w0", "Commands", "c0", "Files and folders", "f0", "Apps", "a0", "a1", "Open windows", "w1"],
            Titles(engine.Search(Query.Parse("x"), TestData.Snapshot())));
    }

    [Fact]
    public void Plugin_sections_follow_the_saved_order_and_unplaced_ones_come_last()
    {
        IReadOnlyList<ISearchProvider> plugins = [new FakePluginSearch("a:s", "A", TestData.Hit("x0")), new FakePluginSearch("b:s", "B", TestData.Hit("b0"))];
        var app = new FakeProvider(ResultKind.App, TestData.Hit("a0", MatchQuality.Exact, 1000), TestData.Hit("a1"));
        SearchEngine With(SettingsStore store) => new([app], _usage, TestData.Aliases(store), store, () => plugins);

        Assert.Equal(["Top hit", "a0", "Apps", "a1", "A", "x0", "B", "b0"],
            Titles(With(TestData.Settings(_dir)).Search(Query.Parse("x"), TestData.Snapshot())));
        Assert.Equal(["Top hit", "a0", "B", "b0", "Apps", "a1", "A", "x0"],
            Titles(With(TestData.Settings(_dir, """{ "search": { "sectionOrder": ["plugin:b:s", "apps", "plugin:gone:s"] } }"""))
                .Search(Query.Parse("x"), TestData.Snapshot())));
    }

    /// <summary>A plugin search: its own scope and section in All.</summary>
    private sealed class FakePluginSearch(string key, string title, params ProviderResult[] rows) : IScopedProvider
    {
        public ResultKind Kind { get; } = (ResultKind)PluginKinds.For("test-order:" + key);
        public int Priority => 0;
        public string Key => key;
        public ScopeInfo ScopeInfo => new((SearchScope)(int)Kind, title, null, "");
        public string SectionTitle => title;
        public int SectionSize => 3;
        public bool HasMore => false;
        public IEnumerable<ProviderResult> Search(SearchContext context) => rows;
    }
}