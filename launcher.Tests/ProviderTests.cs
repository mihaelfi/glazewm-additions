namespace GlazeLauncher.Tests;

/// <summary>The built-in providers (SearchProviders.cs) on in-memory data.</summary>
public sealed class ProviderTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;
    private readonly AliasBook _aliases;
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public ProviderTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
        _aliases = TestData.Aliases(TestData.Settings(_dir));
    }

    public void Dispose() => _dir.Dispose();

    private static SearchContext Context(string query, WmSnapshot? wm = null, SearchScope scope = SearchScope.All,
        IReadOnlyDictionary<string, double>? recents = null) =>
        new(Query.Parse(query).ToLower(), wm ?? TestData.Snapshot(), recents ?? NoRecents, AliasBook.NoHits, scope);

    [Fact]
    public void The_commands_are_the_same()
    {
        Assert.Equal([
            "Toggle tiling direction", "Toggle floating", "Toggle fullscreen", "Redraw windows", "Reload GlazeWM config",
            "Pause / resume GlazeWM", "Sync workspaces to monitors", "Launcher settings", "Re-index apps", "Quit launcher",
        ], CommandSearchProvider.Commands.Select(c => c.Title));
        Assert.Equal("cmd:Launcher settings", CommandSearchProvider.Commands[7].UsageKey);
    }

    [Fact]
    public void Commands_match_by_name_list_all_in_their_scope_and_hide_with_a_workspace()
    {
        var provider = new CommandSearchProvider(_actions, _aliases);

        Assert.Equal(["Reload GlazeWM config"], provider.Search(Context("reload")).Select(r => r.Item.Title));
        Assert.Empty(provider.Search(Context("reload @3")));
        Assert.Empty(provider.Search(Context("")));                                 // home: only recent ones
        Assert.Equal(10, provider.Search(Context("", scope: SearchScope.Commands)).Count());
        var recents = new Dictionary<string, double> { ["cmd:Quit launcher"] = 1 };
        Assert.Equal(["Quit launcher"], provider.Search(Context("", recents: recents)).Select(r => r.Item.Title));
    }

    [Fact]
    public void A_lone_workspace_number_offers_to_go_there()
    {
        var provider = new WorkspaceSearchProvider(_actions);
        var wm = TestData.TwoMonitors();

        var result = Assert.Single(provider.Search(Context("@3", wm)));
        Assert.True(result.Pinned);
        Assert.Equal("Go to workspace 13", result.Item.Title);
        Assert.Equal("GlazeWM · switch workspace", result.Item.Subtitle);

        var shown = Assert.Single(provider.Search(Context("@1", wm.WithTarget(wm.Monitors[1]))));
        Assert.Equal("Go to workspace 21", shown.Item.Title);
        Assert.Equal("GlazeWM · already shown", shown.Item.Subtitle);

        Assert.Empty(provider.Search(Context("chrome @3", wm)));
        Assert.Empty(provider.Search(Context("", wm)));
    }

    [Fact]
    public void The_app_named_after_the_typed_exe_wins_and_open_windows_show_as_a_badge()
    {
        var shell = new ShellIndex(new StaWorker("test"))
        {
            Apps =
            [
                new AppEntry { Name = "Chrome Remote Desktop", Id = "crd", MatchIds = ["remoting_host"] },
                new AppEntry { Name = "Google Chrome", Id = "Chrome", MatchIds = ["chrome", "googlechrome"] },
            ],
        };
        var wm = TestData.TwoMonitors(TestData.Window("a", "chrome", "21"), TestData.Window("b", "chrome", "12"));
        var provider = new AppSearchProvider(shell, new WindowIdentity(), _actions, _aliases);

        var results = provider.Search(Context("chrome", wm)).OrderByDescending(r => r.Match).ToList();

        Assert.Equal(["Google Chrome", "Chrome Remote Desktop"], results.Select(r => r.Item.Title));
        Assert.Equal(MatchQuality.Exact, results[0].Match.Quality);
        Assert.Equal("● 12 21", results[0].Item.Badge);
        Assert.Equal("Application · 2 open", results[0].Item.Subtitle);
        Assert.Equal("", results[1].Item.Badge);
        Assert.Equal("app:Chrome", results[0].Item.UsageKey);
    }

    [Fact]
    public void Windows_match_by_title_or_by_process_name()
    {
        var wm = TestData.Snapshot(TestData.Window("Inbox", "outlook", "12"), TestData.Window("", "notepad", "11"));
        var provider = new WindowSearchProvider(new WindowIdentity(), _actions);

        var byProcess = Assert.Single(provider.Search(Context("outlook", wm)));
        Assert.Equal("Inbox", byProcess.Item.Title);
        Assert.Equal("Window · outlook", byProcess.Item.Subtitle);
        Assert.Equal("Window · ".Length, byProcess.Item.SubtitleMatchStart);
        Assert.Equal("ws 12", byProcess.Item.Badge);
        Assert.False(byProcess.Item.BadgeHere);
        Assert.NotNull(byProcess.TargetWindow);

        var untitled = Assert.Single(provider.Search(Context("notepad", wm)));
        Assert.Equal("notepad", untitled.Item.Title);
        Assert.Null(untitled.Item.SubtitleMatchStart);
        Assert.True(untitled.Item.BadgeHere);
        Assert.Equal("win:notepad", untitled.Item.UsageKey);

        Assert.Equal(2, provider.Search(Context("", wm)).Count());
    }

    [Fact]
    public void Known_folders_match_by_name_and_can_be_browsed()
    {
        var id = Guid.NewGuid();
        var shell = new ShellIndex(new StaWorker("test")) { Folders = [new KnownFolder(id, "Downloads", @"C:\Users\someone\Downloads")] };
        var provider = new FolderSearchProvider(shell, _aliases);

        var result = Assert.Single(provider.Search(Context("down")));
        Assert.Equal($"folder:{id:D}", result.Item.Id);
        Assert.Equal(@"Folder · C:\Users\someone\Downloads", result.Item.Subtitle);
        Assert.Equal(@"C:\Users\someone\Downloads", result.Item.BrowsePath);
        Assert.Empty(provider.Search(Context("down @3")));
    }

    [Fact]
    public void A_browser_tab_shows_the_tab_glyph_with_its_browser_as_the_badge()
    {
        var chrome = TestData.Window("Google Chrome", "chrome", "12");
        var notepad = TestData.Window("notes.txt - Notepad", "notepad", "11");
        var identity = new WindowIdentity();
        identity.Remember(chrome, @"C:\Browsers\chrome.exe");
        var wm = TestData.Snapshot(chrome, notepad);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), identity, _actions)
        {
            Tabs = [new BrowserTabSearchProvider.BrowserTab(chrome, 1, "42.1", "Release notes")],
        };

        var tab = Assert.Single(provider.Search(Context("release", wm))).Item;
        Assert.Null(tab.IconPath);
        Assert.Equal("\uE774", tab.Glyph);
        Assert.Equal(@"C:\Browsers\chrome.exe", tab.SourceIconPath);
        Assert.Equal("Chrome tab", tab.Subtitle);
        Assert.Equal("ws 12", tab.Badge);

        // Only results that live inside another app carry a source icon.
        var window = Assert.Single(new WindowSearchProvider(identity, _actions).Search(Context("notes", wm))).Item;
        Assert.Null(window.SourceIconPath);
    }
}

internal static class QueryExtensions
{
    /// <summary>The engine lower-cases the text before providers see it.</summary>
    public static Query ToLower(this Query query) => query with { Text = query.Text.ToLowerInvariant() };
}
