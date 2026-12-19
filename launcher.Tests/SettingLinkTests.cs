namespace GlazeLauncher.Tests;

public sealed class SettingLinkTests
{
    [Theory]
    [InlineData("turn off", "On")]
    [InlineData("switch off ", "On")]
    [InlineData("disable", "On")]
    [InlineData("how do I turn on", "Off")]
    [InlineData("switch on", "Off")]
    [InlineData("enable", "Off")]
    public void Help_browses_switches_in_state_order_without_a_feature_name(string text, string first)
    {
        var settings = new LauncherSettings();
        settings.Preview.Enabled = true;
        settings.Projects.Enabled = false;
        var rows = HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, text, ResultKind.App,
            settings: settings, presenting: true);
        Assert.Equal("On", Assert.Single(rows, r => r.Title == "Window preview").Badge);
        Assert.Equal("Off", Assert.Single(rows, r => r.Title == "Projects").Badge);
        Assert.Equal("On", Assert.Single(rows, r => r.Title == "Present mode").Badge);
        Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
        Assert.All(rows, row =>
        {
            var control = Assert.IsType<FeatureRoute.LauncherSetting>(row.HelpFeature?.Route).Control;
            Assert.True(control == "PresentOn" || control!.StartsWith("provider:") ||
                SettingsIndex.All.Any(s => s.Control == control && s.IsOn is not null));
            Assert.Contains(row.Badge, new[] { "On", "Off" });
            Assert.Empty(row.Keys);
            Assert.NotEmpty(row.Subtitle);
        });
        Assert.Equal(first, rows[0].Badge);
        Assert.DoesNotContain(rows.SkipWhile(r => r.Badge == first), r => r.Badge == first);
        Assert.DoesNotContain(rows, r => r.Id == "help:search.forget");
        Assert.Null(SettingLinks.Find(text));
    }

    [Fact]
    public void Help_narrows_partial_names_and_rereads_current_switches()
    {
        var settings = new LauncherSettings();
        settings.Preview.Enabled = true;
        settings.Search.Providers.Tabs = false;
        List<ResultItem> Rows(string q) => HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, q, null,
            settings: settings, presenting: false);
        foreach (var q in new[] { "turn off", "turn off p", "turn off pre", "turn off preview" })
        {
            Assert.Contains(Rows(q), r => r.Title == "Window preview" && r.Badge == "On");
            Assert.DoesNotContain(Rows(q), r => r.Id == "help:search.forget");
        }
        Assert.DoesNotContain(Rows("turn off pre"), r => r.Title == "Focus border");
        settings.Preview.Enabled = false;
        Assert.Equal("Off", Rows("turn off preview")[0].Badge);
        Assert.Equal("Off", Rows("enable tab search")[0].Badge);
        Assert.Equal("Off", Rows("turn on present mode")[0].Badge);
        Assert.Equal(new FeatureRoute.LauncherSetting("ProjectsOn"), Rows("enable proj")[0].HelpFeature?.Route);
    }

    [Fact]
    public void Every_control_and_provider_has_a_unique_configuration_route()
    {
        foreach (var descriptor in SettingsIndex.All)
            Assert.Equal(descriptor.Control, SettingLinks.Find("configure " + descriptor.Names.Split('|')[0])?.Control);
        foreach (var (key, title, _) in SettingsIndex.ProviderRows)
            Assert.Equal("provider:" + key, SettingLinks.Find(title + " provider")?.Control);
    }

    [Theory]
    [InlineData("turn off preview", "PreviewOn")]
    [InlineData("turn off the window preview", "PreviewOn")]
    [InlineData("preview off", "PreviewOn")]
    [InlineData("how do I disable previews?", "PreviewOn")]
    [InlineData("How can I turn the preview off?", "PreviewOn")]
    [InlineData("switch  projects  on", "ProjectsOn")]
    [InlineData("focus border colour", "FocusBorderColorBox")]
    [InlineData("keep clipboard after restart", "ClipboardKeep")]
    [InlineData("keep clipboard history after restart", "ClipboardKeep")]
    [InlineData("enable projects", "ProjectsOn")]
    [InlineData("enable proj", "ProjectsOn")]
    [InlineData("disable tab search", "provider:tabs")]
    [InlineData("browser tabs settings", "provider:tabs")]
    [InlineData("open folders in tabs", "OpenFoldersInTab")]
    [InlineData("manage plugins", "PluginPanel")]
    [InlineData("reduce motion", "ReduceMotion")]
    [InlineData("show hints again", "HomeHintsReset")]
    [InlineData("change launcher shortcut", "HotkeyBox")]
    [InlineData("configure present mode", "PresentOn")]
    [InlineData("presentation settings", "PresentOn")]
    [InlineData("show mouse clicks", "PresentRipple")]
    [InlineData("highlight clicks", "PresentRipple")]
    [InlineData("bigger keys", "PresentSize")]
    [InlineData("choose presentation screen", "PresentDisplays")]
    [InlineData("focus border", "FocusBorderOn")]
    [InlineData("enable recent windows", "WindowRecent")]
    [InlineData("enable commands", "provider:commands")]
    [InlineData("preview.width", "PreviewWidthBox")]
    [InlineData("erase ranking history", "EraseRanking")]
    public async Task Requests_open_the_same_setting_from_search_help_and_settings_even_when_the_feature_is_off(
        string text, string control)
    {
        using var dir = new TempDir();
        using var usage = TestData.Usage(dir);
        using var settings = TestData.Settings(dir);
        settings.Current.Search.Providers.Tabs = false;
        settings.Current.Projects.Enabled = false;
        var actions = TestData.Actions(dir);
        var sent = new List<string>();
        actions.InternalCommand += sent.Add;
        var engine = new SearchEngine([new CommandSearchProvider(actions)], usage, TestData.Aliases(settings), settings);
        var wm = TestData.Snapshot();
        foreach (var scope in new[] { SearchScope.All, SearchScope.Commands })
        {
            var results = engine.Search(Query.Parse(text), wm, scope);
            var row = Assert.Single(results, r => r.Id.StartsWith("setting:"));
            Assert.Same(row, results.First(r => !r.IsHeader));
            Assert.Equal("setting:" + control, row.Id);
            Assert.True(row.NoHistory);
            var open = Assert.Single(engine.ActionsFor(row, new ActionContext(wm, null)));
            Assert.True(open.Flags.HasFlag(ActionFlags.NoUsage));
            Assert.Empty(sent);
            await open.Run!();
            Assert.Equal(row.Id, Assert.Single(sent));
            sent.Clear();
        }
        var off = new FeatureContext(new HashSet<SearchScope> { SearchScope.All }, false, false, false, false, false);
        var help = HelpSearch.Rows(FeatureCatalog.BuiltIn, off, text, ResultKind.Clipboard);
        Assert.Equal(new FeatureRoute.LauncherSetting(control), help[0].HelpFeature?.Route);
        var entries = new[] { new SettingEntry("Wrong", "home", "", text, ""), new SettingEntry(control, "search", "", "Other", "") };
        Assert.Equal(control, SettingsSearch.Find(entries, text)[0].Entry.Id);
    }

    [Fact]
    public void Clearing_is_a_separate_confirmed_workflow_and_never_a_ranking_reset()
    {
        const string text = "clear clipboard history";
        FeatureRoute? First(FeatureContext context) => HelpSearch.Rows(FeatureCatalog.BuiltIn, context, text, null)[0].HelpFeature?.Route;
        Assert.Equal(new FeatureRoute.Scope(SearchScope.Commands, ClipboardCommandProvider.Title), First(FeatureContext.Everything));
        Assert.Equal(new FeatureRoute.LauncherSetting("ClipboardOn"), First(FeatureContext.Everything with
            { Scopes = new HashSet<SearchScope> { SearchScope.All } }));
        Assert.Equal(new FeatureRoute.LauncherSetting("ClipboardClearHour"), First(FeatureContext.Everything with
            { Scopes = new HashSet<SearchScope> { SearchScope.Clipboard } }));
    }

    [Theory]
    [InlineData("copilot")]
    [InlineData("turn off preview.pdf")]
    [InlineData("find a tab")]
    [InlineData("clipboard history")]
    [InlineData("save a project")]
    [InlineData("recent windows")]
    [InlineData("windows settings")]
    [InlineData("web search")]
    [InlineData("show keys")]
    [InlineData("do not enable projects")]
    [InlineData("manage")]
    [InlineData("preview @3")]
    [InlineData("*enable projects")]
    [InlineData("clear clipboard history")]
    public void Ordinary_queries_and_existing_actions_do_not_get_a_settings_jump(string text)
    {
        using var dir = new TempDir();
        var provider = new CommandSearchProvider(TestData.Actions(dir));
        var context = new SearchContext(Query.Parse(text), WmSnapshot.Empty, new Dictionary<string, double>(), AliasBook.NoHits);
        Assert.DoesNotContain(provider.Search(context), r => r.Item.Id.StartsWith("setting:"));
    }

    [Fact]
    public void Exact_app_file_and_tab_hits_keep_their_place_and_scopes()
    {
        using var dir = new TempDir();
        using var usage = TestData.Usage(dir);
        using var settings = TestData.Settings(dir);
        var engine = new SearchEngine([new CommandSearchProvider(TestData.Actions(dir)),
            new FakeProvider(ResultKind.App, TestData.Hit("Preview", MatchQuality.Exact, id: "app")),
            new FakeProvider(ResultKind.Tab, TestData.Hit("Preview", MatchQuality.Exact, id: "tab")),
            new FakeProvider(ResultKind.File, TestData.Hit("Preview", MatchQuality.Exact, id: "file"))],
            usage, TestData.Aliases(settings), settings);
        var query = Query.Parse("preview");
        var rows = engine.Search(query, WmSnapshot.Empty).Where(r => !r.IsHeader).ToList();
        Assert.NotEqual("setting:PreviewOn", rows[0].Id);
        foreach (var id in new[] { "app", "tab", "file", "setting:PreviewOn" }) Assert.Single(rows, r => r.Id == id);
        foreach (var scope in new[] { SearchScope.Apps, SearchScope.Files, SearchScope.Tabs, SearchScope.Settings })
            Assert.DoesNotContain(engine.Search(query, WmSnapshot.Empty, scope), r => r.Id.StartsWith("setting:"));
    }

    [Fact]
    public void Plugin_names_come_from_current_statuses_and_ambiguous_names_are_skipped()
    {
        var plugins = new List<PluginStatus> { new("editor", "My Editor", null, false, "off", [], []) };
        Assert.Null(SettingLinks.Find("editor", () => throw new InvalidOperationException()));
        Assert.Equal("plugin:editor", SettingLinks.Find("manage my editor plugin", () => plugins)?.Control);
        Assert.Equal(new FeatureRoute.LauncherSetting("plugin:editor"),
            HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, "enable plugin editor", null, () => plugins)[0].HelpFeature?.Route);
        plugins.Add(plugins[0] with { Id = "another" });
        Assert.Null(SettingLinks.Find("manage my editor plugin", () => plugins));
        plugins.Clear();
        Assert.Null(SettingLinks.Find("enable plugin editor", () => plugins));
    }
}
