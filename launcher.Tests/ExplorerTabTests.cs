namespace GlazeLauncher.Tests;

/// <summary>File Explorer tabs as results (ExplorerTabs.cs, ExplorerTabSearchProvider.cs) on in-memory tabs; the COM and
/// UI Automation parts need a live Explorer and are checked by hand.</summary>
public sealed class ExplorerTabTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;
    private readonly UsageStore _usage;
    private readonly WindowIdentity _identity = new();
    private readonly WmWindow _work = TestData.Window("launcher - File Explorer", "explorer", "12");
    private readonly WmWindow _home = TestData.Window("Downloads - File Explorer", "explorer", "11");

    public ExplorerTabTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _usage = TestData.Usage(_dir);
        _actions = new Actions(new GlazeClient(), _usage, _identity);
        _identity.Remember(_work, @"C:\Windows\explorer.exe");
        _identity.Remember(_home, @"C:\Windows\explorer.exe");
    }

    public void Dispose() => _dir.Dispose();

    private static SearchContext Context(string query, WmSnapshot wm, SearchScope scope = SearchScope.All) =>
        new(Query.Parse(query).ToLower(), wm, new Dictionary<string, double>(), AliasBook.NoHits, scope);

    private ExplorerTabSearchProvider Provider(params ExplorerTab[] tabs) =>
        new(new GlazeClient(), _identity, _actions, new ExplorerTabs(TestData.Sta)) { Tabs = tabs };

    private ExplorerTab Tab(WmWindow window, string path, string name, bool active = false, long tabHandle = 0) =>
        new(window.Handle, tabHandle, path, name, active);

    [Theory]
    [InlineData(@"C:\Users\me\Downloads", @"c:\users\me\downloads\", true)]
    [InlineData(@"\\server\share\public", @"\\SERVER\share\Public\", true)]
    [InlineData("file:///C:/Work/Projects", @"C:\Work\Projects", true)]
    [InlineData(@"C:\", @"C:\", true)]
    [InlineData("C:/Work", @"C:\Work", true)]
    [InlineData(@"C:\Users\me\Downloads", @"C:\Users\me\Downloads\old", false)]
    [InlineData(null, @"C:\", false)]
    public void Paths_compare_like_Explorer_reports_them(string? a, string b, bool expected) =>
        Assert.Equal(expected, PathMatch.Same(a, b));

    [Fact]
    public void Only_tabs_of_Explorer_windows_GlazeWM_manages_are_kept_in_order()
    {
        var notepad = TestData.Window("notes", "notepad", "11");
        var tabs = new[]
        {
            Tab(_work, @"C:\Work\launcher", "launcher"),
            new ExplorerTab(notepad.Handle, 0, @"C:\Elsewhere", "Elsewhere", false),   // not an Explorer window
            new ExplorerTab(0x1234, 0, @"C:\Unmanaged", "Unmanaged", false),           // not managed by GlazeWM
            Tab(_home, @"C:\Users\me\Downloads", "Downloads"),
        };

        var managed = ExplorerTabs.Managed(tabs, TestData.Snapshot(_work, _home, notepad));

        Assert.Equal(["launcher", "Downloads"], managed.Select(m => m.Tab.Name));
        Assert.Same(_home, managed[1].Host);
        Assert.Empty(ExplorerTabs.Managed(tabs, WmSnapshot.Empty));
    }

    [Theory]
    [InlineData("Downloads", true)]
    [InlineData(@"C:\Users\me\Downloads", true)]       // Explorer showing full paths in tab names
    [InlineData("downloads", true)]
    [InlineData("Documents", false)]
    [InlineData("", false)]
    public void A_tab_strip_entry_is_the_tab_by_name_or_full_path(string name, bool expected) =>
        Assert.Equal(expected, ExplorerTabs.TabNameMatches(name, new ExplorerTab(1, 2, @"C:\Users\me\Downloads", "Downloads", false)));

    [Fact]
    public void A_tab_matches_by_folder_name_and_shows_as_a_tab_of_Explorer()
    {
        var provider = Provider(Tab(_home, @"C:\Users\me\Downloads", "Downloads", active: true), Tab(_work, @"C:\Work\launcher", "launcher"));

        var result = Assert.Single(provider.Search(Context("down", TestData.Snapshot(_work, _home))));
        var item = result.Item;
        Assert.Equal("Downloads", item.Title);
        Assert.Equal(@"Explorer tab (active) · C:\Users\me\Downloads", item.Subtitle);
        Assert.Null(item.SubtitleMatchStart);
        Assert.Equal("ws 11", item.Badge);
        Assert.True(item.BadgeHere);
        Assert.Equal(@"C:\Users\me\Downloads", item.IconPath);
        Assert.Equal(@"C:\Windows\explorer.exe", item.SourceIconPath);
        Assert.Equal(@"C:\Users\me\Downloads", item.BrowsePath);
        Assert.Equal(ExplorerTabSearchProvider.UsageKey, item.UsageKey);
        Assert.Same(_home, result.TargetWindow);
    }

    [Fact]
    public void A_tab_matches_by_a_folder_in_its_path_with_the_path_highlighted()
    {
        var provider = Provider(Tab(_work, @"C:\Work\Projects\launcher", "launcher"));

        var item = Assert.Single(provider.Search(Context("projects", TestData.Snapshot(_work, _home)))).Item;

        Assert.Equal("launcher", item.Title);
        Assert.Equal("Explorer tab · ".Length, item.SubtitleMatchStart);
        Assert.Equal("ws 12", item.Badge);
        Assert.False(item.BadgeHere);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explorer_tabs_match_the_app_name_in_their_subtitle(bool inTabs)
    {
        var provider = Provider(Tab(_home, @"C:\Users\me\Downloads", "Downloads", active: true));
        var scope = inTabs ? SearchScope.Tabs : SearchScope.All;

        var row = Assert.Single(provider.Search(Context("explorer", TestData.Snapshot(_home), scope))).Item;

        Assert.Equal(ResultTarget.ExplorerTab, row.Target);
        row.Highlight("explorer");
        Assert.Equal("Downloads", row.Title);
        Assert.Equal(0, row.SubtitleMatchStart);
        Assert.Equal(Enumerable.Range(0, 8), row.SubtitleText.Positions);
    }

    [Fact]
    public void Tabs_with_the_same_folder_name_are_separate_results()
    {
        var provider = Provider(Tab(_work, @"C:\A\src", "src", tabHandle: 10), Tab(_work, @"D:\B\src", "src", tabHandle: 11));

        var results = provider.Search(Context("src", TestData.Snapshot(_work))).ToList();

        Assert.Equal(2, results.Count);
        Assert.Equal(2, results.Select(r => r.Item.Id).Distinct().Count());
    }

    [Fact]
    public void Tabs_list_only_in_a_scope_on_an_empty_query_and_move_with_a_workspace_number()
    {
        var provider = Provider(Tab(_work, @"C:\Work\launcher", "launcher"), Tab(_home, @"C:\Users\me\Downloads", "Downloads"));
        var wm = TestData.Snapshot(_work, _home);

        Assert.Empty(provider.Search(Context("", wm)));
        Assert.Equal(2, provider.Search(Context("", wm, SearchScope.Tabs)).Count());
        var down = Assert.Single(provider.Search(Context("down @3", wm))).Item;
        Assert.Equal("tab.moveToTarget", down.Actions(new ActionContext(wm, "13"))[0].Id);
    }

    [Fact]
    public void Loose_letter_by_letter_matches_only_show_in_a_scope()
    {
        var provider = Provider(Tab(_work, @"C:\Work\launcher", "launcher"));
        var wm = TestData.Snapshot(_work);

        Assert.Empty(provider.Search(Context("lnchr", wm)));
        Assert.Single(provider.Search(Context("lnchr", wm, SearchScope.Tabs)));
    }

    [Fact]
    public void Network_and_shell_folders_never_ask_the_shell_and_get_fewer_actions()
    {
        var provider = Provider(
            Tab(_work, @"\\server\share\public", "public"),
            Tab(_work, "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "This PC"));
        var wm = TestData.Snapshot(_work);

        var network = Assert.Single(provider.Search(Context("public", wm))).Item;
        Assert.Null(network.IconPath);
        Assert.Null(network.BrowsePath);
        Assert.Equal(["Switch to tab", "Bring window to this workspace", "Move window to workspace", "Open in new window", "Copy path"],
            network.Actions(new ActionContext(wm, null)).Select(a => a.Title));

        var thisPc = Assert.Single(provider.Search(Context("this pc", wm))).Item;
        Assert.Null(thisPc.BrowsePath);
        Assert.Equal(["Switch to tab", "Bring window to this workspace", "Move window to workspace", "Open in new window"],
            thisPc.Actions(new ActionContext(wm, null)).Select(a => a.Title));
    }

    [Fact]
    public void Enter_switches_to_the_tab_and_says_so_for_another_workspace()
    {
        var provider = Provider(Tab(_work, @"C:\Work\launcher", "launcher"), Tab(_home, @"C:\Users\me\Downloads", "Downloads"));
        var wm = TestData.Snapshot(_work, _home);

        var elsewhere = Assert.Single(provider.Search(Context("launcher", wm))).Item.Actions(new ActionContext(wm, null));
        Assert.Equal(["Switch to tab", "Bring window to this workspace", "Move window to workspace", "Open in new window", "Open shell here",
            "Copy path"],
            elsewhere.Select(a => a.Title));
        Assert.Equal("Switch to tab · ws 12", elsewhere[0].Glance);
        Assert.Null(elsewhere[0].Shifted);
        Assert.Equal(KeyChord.CtrlEnter, ResultAction.Find(elsewhere, KeyChord.CtrlEnter, allowConfirm: false)?.Shortcut);

        var here = Assert.Single(provider.Search(Context("downloads", wm))).Item.Actions(new ActionContext(wm, null));
        Assert.Null(here[0].Glance);
        Assert.DoesNotContain(here, action => action.Title == "Bring window to this workspace");
    }

    [Fact]
    public async Task Refreshing_without_an_Explorer_window_clears_the_tabs_without_asking_Explorer()
    {
        var provider = Provider(Tab(_work, @"C:\Work\launcher", "launcher"));

        await provider.RefreshAsync(TestData.Snapshot(TestData.Window("notes", "notepad")));

        Assert.Empty(provider.Tabs);
    }

    // ---- in the engine: sections, scopes and settings ------------------------------------

    private SearchEngine Engine(SettingsStore settings, params ISearchProvider[] providers) =>
        new(providers, _usage, TestData.Aliases(settings), settings);

    private static ProviderResult[] Many(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => TestData.Hit($"{prefix}{i}", score: 500 - i)).ToArray();

    private static string[] Titles(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToArray();

    [Fact]
    public void Explorer_tabs_have_their_own_section_after_browser_tabs_and_show_in_both_tab_scopes()
    {
        var engine = Engine(TestData.Settings(_dir),
            new FakeProvider(ResultKind.ExplorerTab, _ => Many("e", 4), settingKey: ProviderSwitches.ExplorerTabsKey),
            new FakeProvider(ResultKind.Tab, _ => Many("t", 2), settingKey: ProviderSwitches.TabsKey),
            new FakeProvider(ResultKind.Window, TestData.Hit("w0", MatchQuality.Exact, 1000)));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot());

        Assert.Equal(["Top hit", "w0", "Browser tabs", "t0", "t1", "Explorer tabs", "e0", "e1", "e2", "Show all 4 explorer tabs"], Titles(rows));
        Assert.Equal("^ for all", rows.Single(r => r.Title == "Explorer tabs").Subtitle);
        Assert.Equal(SearchScope.Tabs, rows[^1].ScopeLink);
        Assert.Equal(6, engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Tabs).Count);
        Assert.Equal(7, engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Windows).Count);
    }

    [Fact]
    public async Task The_settings_switch_Explorer_tabs_off_or_size_their_section()
    {
        var tabs = new FakeRefreshingProvider(ResultKind.ExplorerTab, ProviderSwitches.ExplorerTabsKey);
        var off = Engine(TestData.Settings(_dir, """{ "search": { "providers": { "explorerTabs": false, "tabs": false } } }"""), tabs,
            new FakeProvider(ResultKind.App, _ => [], settingKey: ProviderSwitches.AppsKey));
        await off.RefreshAsync(TestData.Snapshot());
        Assert.Equal(0, tabs.Refreshes);
        Assert.DoesNotContain(SearchScope.Tabs, off.AvailableScopes());

        var onlyExplorer = Engine(TestData.Settings(_dir, """{ "search": { "providers": { "tabs": false } } }"""), tabs);
        await onlyExplorer.RefreshAsync(TestData.Snapshot());
        Assert.Equal(1, tabs.Refreshes);
        Assert.Contains(SearchScope.Tabs, onlyExplorer.AvailableScopes());

        var sized = Engine(TestData.Settings(_dir, """{ "search": { "sectionSizes": { "explorerTabs": 0 } } }"""),
            new FakeProvider(ResultKind.ExplorerTab, Many("e", 2)), new FakeProvider(ResultKind.App, TestData.Hit("App")));
        Assert.Equal(["Top hit", "App"], Titles(sized.Search(Query.Parse("x"), TestData.Snapshot())));
        Assert.Equal(["e0", "e1"], Titles(sized.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Tabs)));
    }

    [Fact]
    public void Explorer_tab_settings_default_on_with_three_rows_and_are_clamped()
    {
        var defaults = new LauncherSettings().Search;
        Assert.True(defaults.Providers.ExplorerTabs);
        Assert.True(defaults.Providers.IsOn(ProviderSwitches.ExplorerTabsKey));
        Assert.Equal(3, defaults.SectionSizes.ExplorerTabs);
        Assert.Contains("\"explorerTabs\": true", File.ReadAllText(TestData.Settings(_dir).FilePath));

        var loaded = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "explorerTabs": 99 } } }""").Current.Search;
        Assert.Equal(SectionSizes.Max, loaded.SectionSizes.ExplorerTabs);
        loaded.Providers.Set(ProviderSwitches.ExplorerTabsKey, false);
        Assert.False(loaded.Providers.ExplorerTabs);
    }
}
