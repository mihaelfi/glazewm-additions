using System.Text.RegularExpressions;

namespace GlazeLauncher.Tests;

/// <summary>The feature catalog (roadmap D1): one table Help reads, checked against the keys, scopes, settings and action IDs
/// the launcher really has, so an entry can't point at something that isn't there.</summary>
public sealed class FeatureCatalogTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Ids_are_unique_stable_and_every_entry_is_complete()
    {
        var ids = FeatureCatalog.BuiltIn.Select(f => f.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(FeatureCatalog.BuiltIn, f =>
        {
            Assert.Matches(new Regex("^[a-z]+(\\.[a-z]+)+$"), f.Id);
            Assert.True(char.IsUpper(f.Title[0]), f.Id);
            Assert.NotEmpty(f.Summary);
            Assert.NotEmpty(f.Terms);
            Assert.NotEmpty(f.Examples);
            Assert.NotNull(f.Route);
        });
    }

    [Fact]
    public void Every_key_setting_and_scope_it_names_exists()
    {
        var controls = SettingsIndex.All.Select(s => s.Control).ToHashSet();
        foreach (var feature in FeatureCatalog.BuiltIn)
        {
            if (feature.ShortcutId is { } key) Assert.True(LauncherKeys.ById(key) is not null, $"{feature.Id}: no key '{key}'");
            if (feature.ShortcutId is not null) Assert.False(string.IsNullOrEmpty(feature.Keys), feature.Id);
            switch (feature.Route)
            {
                case FeatureRoute.LauncherSetting { Control: { } control }:
                    Assert.Contains(control, controls);
                    break;
                case FeatureRoute.Scope { Target: var scope }:
                    Assert.Contains(scope, Scopes.List.Select(s => s.Scope));
                    break;
                case FeatureRoute.Instructions { Steps: var steps }:
                    Assert.NotEmpty(steps);
                    break;
            }
        }
    }

    [Fact]
    public void Every_action_it_names_is_an_action_the_launcher_has()
    {
        var actions = TestData.Actions(_dir);
        var wm = TestData.Snapshot(TestData.Window("e", "editor", "12"));
        var window = wm.Windows[0];
        var app = new AppEntry { Name = "Editor", Id = @"C:\e.exe", TargetPath = @"C:\e.exe", CanRunAsAdmin = true, MatchIds = ["editor"] };
        IEnumerable<ResultAction> Flatten(IEnumerable<ResultAction> list) =>
            list.SelectMany(a => a.Children is { } c && !a.Flags.HasFlag(ActionFlags.NoShortcuts) ? [a, .. c()] : new[] { a });
        var known = new[]
            {
                ActionKits.App(actions, app, [], new ActionContext(wm, null)), ActionKits.App(actions, app, [window], new ActionContext(wm, null)),
                ActionKits.Window(actions, window, @"C:\e.exe", new ActionContext(wm, null)),
                ActionKits.File(@"D:\x.txt"), ActionKits.Folder(@"D:\x"),
                ActionKits.Tab(actions, window, new ActionContext(wm, null), "", () => Task.CompletedTask, () => Task.CompletedTask),
                ActionKits.FrontWindow(actions, new FrontWindow(new IntPtr(window.Handle), "Tools", "explorer", @"C:\Windows\explorer.exe", true)
                    { Explorer = new ExplorerContext(@"D:\Tools", "Tools", [], 0) }, new ActionContext(wm, null)),
                new RecentSearchProvider(new SearchHistory(null), _ => null, _ => { }).ActionsFor(
                    new RecentSearch(1, "ed", "All", DateTime.UtcNow, 1, "app:e", "Editor"), new ActionContext(wm, null)),
            }
            .SelectMany(Flatten).Select(a => a.Id).OfType<string>()
            // Added by the engine, the front window's monitor and state rows (with GlazeWM), Open with (with its rules), a
            // saved project's rows (ProjectTests) and a process's End process (ProcessTests).
            .Concat(["alias.add", "ranking.menu", "home.pin", "recent.remove", "open.onTarget", "window.monitor", "window.onTop",
                "window.float", "window.fullscreen", "file.openWith", "project.openMissing", "process.end"])
            .ToHashSet();

        foreach (var feature in FeatureCatalog.BuiltIn)
        {
            if (feature.ActionId is { } id) Assert.True(known.Contains(id), $"{feature.Id}: no action '{id}'");
            if (feature.Route is FeatureRoute.FrontActions { ActionId: { } front }) Assert.Contains(front, known);
            if (feature.Route is FeatureRoute.ResultActions { ActionId: { Length: > 0 } result }) Assert.Contains(result, known);
        }
    }

    [Fact]
    public void Every_scope_prefix_and_typed_syntax_has_a_feature()
    {
        var routed = FeatureCatalog.BuiltIn.Select(f => f.Route).OfType<FeatureRoute.Scope>().Select(r => r.Target).ToHashSet();
        foreach (var chip in Scopes.List.Where(c => c.Prefix is not null && c.Scope != SearchScope.Keys))
            Assert.Contains(chip.Scope, routed);
        Assert.Contains(FeatureCatalog.BuiltIn, f => f.Route is FeatureRoute.Keys);

        var keys = FeatureCatalog.BuiltIn.Select(f => f.ShortcutId).OfType<string>().ToHashSet();
        foreach (var syntax in LauncherKeys.All(emacsKeys: true).Where(k => k.Id.StartsWith("syntax.", StringComparison.Ordinal)))
            Assert.Contains(syntax.Id, keys);
    }

    [Fact]
    public void A_feature_that_cant_be_used_now_says_why()
    {
        var none = new FeatureContext(new HashSet<SearchScope> { SearchScope.All }, FrontWindow: false, GlazeWm: false, WebSearch: false);
        var tabs = FeatureCatalog.BuiltIn.Single(f => f.Id == "tab.find");
        Assert.Equal(FeatureState.Disabled, tabs.StateIn(none).State);
        Assert.Contains("Settings › Search & ranking", tabs.StateIn(none).Why);
        Assert.Equal(FeatureState.Available, tabs.StateIn(FeatureContext.Everything).State);
        Assert.Contains("#", FeatureCatalog.BuiltIn.Single(f => f.Id == "window.move").StateIn(none).Why);
        Assert.Equal(FeatureState.NeedsContext, FeatureCatalog.BuiltIn.Single(f => f.Id == "search.alias").StateIn(FeatureContext.Everything).State);
    }

    // ---- coverage and hints (roadmap D4) ----

    [Fact]
    public void Every_key_has_a_feature_or_a_reason()
    {
        var taught = FeatureCatalog.BuiltIn.Select(f => f.ShortcutId).OfType<string>().ToHashSet();
        foreach (var key in LauncherKeys.All(emacsKeys: true).Concat(LauncherKeys.Handled))
            Assert.True(taught.Contains(key.Id) || FeatureCatalog.NotTopics.ContainsKey(key.Id), $"'{key.Id}' has no feature and no reason");
    }

    [Fact]
    public void Every_action_family_has_a_feature_or_a_reason()
    {
        var actions = TestData.Actions(_dir);
        var wm = TestData.Snapshot(TestData.Window("e", "editor", "12"));
        var window = wm.Windows[0];
        var app = new AppEntry { Name = "Editor", Id = @"C:\e.exe", TargetPath = @"C:\e.exe", CanRunAsAdmin = true, MatchIds = ["editor"] };
        var ids = new[]
            {
                ActionKits.App(actions, app, [window], new ActionContext(wm, null)), ActionKits.Window(actions, window, @"C:\e.exe", new ActionContext(wm, null)),
                ActionKits.File(@"D:\x.txt"), ActionKits.Folder(@"D:\x"),
                ActionKits.Tab(actions, window, new ActionContext(wm, null), "", () => Task.CompletedTask, () => Task.CompletedTask, "https://x.example"),
            }
            .SelectMany(list => list).Select(a => a.Id).OfType<string>();
        var families = ids.Select(id => id.Split('.')[0]).ToHashSet();
        var taught = FeatureCatalog.BuiltIn.Select(f => f.ActionId).OfType<string>().Select(id => id.Split('.')[0]).ToHashSet();
        foreach (var family in families)
            Assert.True(taught.Contains(family) || FeatureCatalog.NotTopics.ContainsKey(family), $"actions '{family}.*' have no feature and no reason");
    }

    [Fact]
    public void Hints_teach_one_thing_at_a_time_and_retire_once_used()
    {
        var home = new HomeSettings();
        var file = new ResultItem { Id = "f", Title = "a.txt", UsageKey = "path:a", LaunchTarget = @"C:\a.txt", Actions = _ => [] };
        Assert.Equal(Hints.All[Hints.OnWorkspace].Text, Hints.For(home, "a", file, Chords.WithShared(ActionKits.File(@"C:\a.txt")), webSearch: true));
        home.SeenHints.Add(Hints.OnWorkspace);
        Assert.Equal(Hints.All[Hints.Copy].Text, Hints.For(home, "a", file, Chords.WithShared(ActionKits.File(@"C:\a.txt")), webSearch: true));
        Assert.Equal(Hints.All[Hints.WebSearch].Text, Hints.For(home, "zzz", null, null, webSearch: true));
        Assert.Equal(Hints.All[Hints.Help].Text, Hints.For(home, "zzz", null, null, webSearch: false));

        // The first-run tip and the per-feature hints are independent.
        Assert.NotNull(Hints.For(new HomeSettings { KeysTip = false }, "a", file, null, webSearch: true));
        Assert.Null(Hints.For(new HomeSettings { KeysTip = false, Hints = false }, "a", file, null, webSearch: true));

        Assert.Equal(Hints.OnWorkspace, Hints.RetiredBy(new ResultAction("x", "", null, Id: "open.onTarget"), viaShortcut: false));
        Assert.Equal(Hints.Copy, Hints.RetiredBy(ActionKits.CopyPath(@"C:\a") with { AlsoShortcut = Chords.Copy }, viaShortcut: true));
        Assert.All(Hints.All.Values, h => Assert.Contains(FeatureCatalog.BuiltIn, f => f.Id == h.Feature));
    }

    // ---- Help (roadmap D3) ----

    private static List<ResultItem> Help(string text, ResultKind? selected = null, FeatureContext? context = null) =>
        HelpSearch.Rows(FeatureCatalog.BuiltIn, context ?? FeatureContext.Everything, text, selected);

    [Fact]
    public void Help_opens_on_the_keys_then_suggestions_then_every_feature_by_area()
    {
        var rows = Help("", ResultKind.Window);
        Assert.Equal(HelpSearch.KeysRowId, rows[0].Id);
        Assert.Equal("Suggested", rows[1].Title);
        Assert.Equal("help:window.bring", rows[2].Id);
        Assert.Equal(FeatureCatalog.BuiltIn.Count, rows.Count(r => !r.IsHeader && r.Id != HelpSearch.KeysRowId) - rows.SkipWhile(r => r.Title != "Suggested").Skip(1)
            .TakeWhile(r => !r.IsHeader).Count());
        Assert.Contains(rows, r => r.IsHeader && r.Title == "The bar");
        Assert.Equal("#", Help("").First(r => r.Id == "help:window.move").Keys);
    }

    [Theory]
    [InlineData("move current window", "help:window.move")]
    [InlineData("nickname", "help:search.alias")]
    [InlineData("zip", "help:file.extension")]
    [InlineData("timer", "help:bar.timer")]
    [InlineData("launcher width", "help:settings.width")]
    [InlineData("search online", "help:web.search")]
    [InlineData("??", "help:web.search")]          // typed literally, matched against the examples
    [InlineData("shortcuts", HelpSearch.KeysRowId)]
    public void Help_finds_a_feature_by_everyday_words(string text, string first)
    {
        Assert.Equal(first, Help(text)[0].Id);
    }

    [Fact]
    public void Help_says_why_a_feature_is_off_and_never_matches_letter_by_letter()
    {
        var none = new FeatureContext(new HashSet<SearchScope> { SearchScope.All }, FrontWindow: false, GlazeWm: true, WebSearch: true);
        var tabs = Help("tab", context: none).First(r => r.Id == "help:tab.find");
        Assert.Contains("turned off", tabs.Subtitle);
        Assert.Empty(Help("qzxv"));
        Assert.Equal("Go there", HelpSearch.Verb(FeatureCatalog.BuiltIn.Single(f => f.Id == "tab.find"), FeatureState.Available));
        Assert.Equal("Open the setting", HelpSearch.Verb(FeatureCatalog.BuiltIn.Single(f => f.Id == "settings.width"), FeatureState.Available));
    }

    [Fact]
    public void Help_is_a_command_too_and_tips_or_shortcuts_find_it()
    {
        var provider = new CommandSearchProvider(TestData.Actions(_dir));
        foreach (var text in new[] { "help", "tips", "shortcuts" })
        {
            var hit = provider.Search(new SearchContext(Query.Parse(text), TestData.Snapshot(), new Dictionary<string, double>(),
                AliasBook.NoHits, SearchScope.Commands)).First();
            Assert.Equal(("Help", MatchQuality.Exact), (hit.Item.Title, hit.Match.Quality));
            Assert.True(hit.Item.Actions(new ActionContext(TestData.Snapshot(), null))[0].Flags.HasFlag(ActionFlags.KeepOpen));
        }
    }

    [Theory]
    [InlineData("present mode")]
    [InlineData("show keys")]
    [InlineData("screencast")]
    public void Help_teaches_the_present_command_but_only_opens_the_setting(string text)
    {
        var row = Help(text).First();
        Assert.Equal("help:settings.present", row.Id);
        Assert.Contains(">present", row.Subtitle);
        var feature = FeatureCatalog.BuiltIn.Single(f => f.Id == "settings.present");
        Assert.Equal(new FeatureRoute.LauncherSetting("PresentOn"), feature.Route);
    }

    [Fact]
    public void Plugin_scopes_join_the_catalog_from_their_chip_only()
    {
        var plugin = new ScopeInfo((SearchScope)500, "VS Code tabs", '{', "Search VS Code tabs…");
        var features = FeatureCatalog.For([plugin]);
        var added = Assert.Single(features, f => f.Category == FeatureCategory.Plugins);
        Assert.Equal(("Search VS Code tabs", "{ then a word"), (added.Title, added.Examples[0]));
        Assert.Equal((SearchScope)500, Assert.IsType<FeatureRoute.Scope>(added.Route).Target);
    }
}
