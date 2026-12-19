namespace GlazeLauncher.Tests;

/// <summary>Browser tabs v2: the browser table, title cleanup, URLs of active tabs and the <c>browserTabs.matchUrls</c>
/// setting (all on in-memory tabs; the UI Automation read isn't exercised here). Titles and URLs are synthetic.</summary>
public sealed class BrowserTabTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;
    private readonly WmWindow _chrome = TestData.Window("Google Chrome", "chrome", "12");
    private readonly WmWindow _edge = TestData.Window("Microsoft Edge", "msedge", "11");
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public BrowserTabTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _actions = TestData.Actions(_dir);
    }

    public void Dispose() => _dir.Dispose();

    private SearchContext Context(string query, SearchScope scope = SearchScope.All) =>
        new(Query.Parse(query).ToLower(), TestData.Snapshot(_chrome, _edge), NoRecents, AliasBook.NoHits, scope);

    private BrowserTabSearchProvider Provider(string? settingsJson = null, params BrowserTabSearchProvider.BrowserTab[] tabs) =>
        new(new GlazeClient(), new WindowIdentity(), _actions, settingsJson is null ? null : TestData.Settings(_dir, settingsJson))
        {
            Tabs = tabs.Length > 0 ? tabs :
            [
                new(_chrome, 1, "1.1", "Release notes", IsActive: true, Url: "example.com/releases/2026"),
                new(_chrome, 1, "1.2", "Team wiki"),
                new(_edge, 2, "2.1", "Inbox", IsActive: true, Url: "https://mail.example.org/inbox"),
            ],
        };

    // ---- the browser table and title cleanup (ported from the older launcher) ---------------

    [Theory]
    [InlineData("Docs - Sleeping - Memory usage - 133 MB", "Docs")]
    [InlineData("Builds - Example CI - Memory usage - 249 MB", "Builds - Example CI")]
    [InlineData("localhost - Network error", "localhost")]
    [InlineData("Mail - Someone - Example Mail - Sleeping - Memory usage - 455 MB", "Mail - Someone - Example Mail")]
    [InlineData("Projects - Home - Memory usage - 61.6 MB", "Projects - Home")]
    [InlineData("Video - Audio playing", "Video")]
    [InlineData("Call - Using your camera and microphone", "Call")]
    [InlineData("  Plain title  ", "Plain title")]
    [InlineData("A - B", "A - B")]
    public void Status_suffixes_are_stripped_from_tab_titles(string accessibleName, string expected)
    {
        Assert.Equal(expected, BrowserProfile.Edge.CleanTitle(accessibleName));
        Assert.Equal(expected, BrowserProfile.Chrome.CleanTitle(accessibleName));
    }

    [Fact]
    public void A_profile_without_a_suffix_rule_only_trims()
    {
        var profile = BrowserProfile.Edge with { StatusSuffix = null };

        Assert.Equal("A - Sleeping", profile.CleanTitle("  A - Sleeping  "));
    }

    [Fact]
    public void A_browser_whose_extension_is_connected_lists_its_own_tabs()
    {
        IReadOnlySet<int> replaced = new HashSet<int> { 2 };
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), _actions, superseded: () => replaced)
        {
            Tabs =
            [
                new(_chrome, 1, "1.1", "Release notes", IsActive: true),
                new(_edge, 2, "2.1", "Release inbox", IsActive: true),
            ],
        };

        Assert.Equal(["Release notes"], provider.Search(Context("release")).Select(r => r.Item.Title));
        replaced = new HashSet<int>();
        Assert.Equal(2, provider.Search(Context("release")).Count());
    }

    [Fact]
    public void Browsers_are_found_by_process_name_in_any_case()
    {
        Assert.Same(BrowserProfile.Edge, BrowserProfile.For("msedge"));
        Assert.Same(BrowserProfile.Edge, BrowserProfile.For("MSEDGE"));
        Assert.Same(BrowserProfile.Chrome, BrowserProfile.For("chrome"));
        Assert.Null(BrowserProfile.For("firefox"));
        Assert.Null(BrowserProfile.For(null));
    }

    [Fact]
    public void Every_browser_has_its_own_process_and_data_folder_and_the_chromium_tab_strips()
    {
        Assert.Equal(["Edge", "Chrome"], BrowserProfile.All.Select(b => b.Name));
        Assert.Equal(BrowserProfile.All.Count, BrowserProfile.All.Select(b => b.ProcessName).Distinct().Count());
        Assert.Equal(BrowserProfile.All.Count, BrowserProfile.All.Select(b => b.UserDataDirectory).Distinct().Count());
        Assert.All(BrowserProfile.All, b =>
        {
            Assert.NotNull(b.ExecutableName);
            Assert.True(b.IsTabStrip("TabContainer"));
            Assert.True(b.IsTabStrip("EdgeVerticalTabContainerView"));
            Assert.True(b.IsTabStrip("HorizontalTabStripRegionView"));
            Assert.False(b.IsTabStrip("TabbedPane"));
        });
    }

    // ---- URLs ------------------------------------------------------------------------------

    [Theory]
    [InlineData("https://example.com/a/", "example.com/a")]
    [InlineData("HTTP://example.com", "example.com")]
    [InlineData("example.com/a?b=1", "example.com/a?b=1")]
    [InlineData("  file:///C:/docs/x.html ", "/C:/docs/x.html")]
    [InlineData("example.com/path://odd", "example.com/path://odd")]
    public void Urls_are_shown_without_their_scheme(string url, string expected) =>
        Assert.Equal(expected, UrlMatch.WithoutScheme(url));

    [Theory]
    [InlineData("HTTPS://www.Example.com/a/b/#x", "Example.com/a/b")]
    [InlineData("example.com", "example.com")]
    [InlineData("http://www.example.com/", "example.com")]
    public void Urls_normalize_for_comparison(string url, string expected) =>
        Assert.Equal(expected, UrlMatch.Normalize(url));

    [Fact]
    public void Same_page_ignores_scheme_www_case_fragment_and_trailing_slash()
    {
        Assert.True(UrlMatch.SamePage("https://www.Example.com/a/#top", "example.com/a"));
        Assert.False(UrlMatch.SamePage("https://example.com/a", "https://example.com/ab"));
        Assert.False(UrlMatch.SamePage(null, "example.com"));
        Assert.False(UrlMatch.SamePage("", ""));
    }

    // ---- the provider ----------------------------------------------------------------------

    [Fact]
    public void A_saved_page_that_is_not_open_does_not_claim_to_be_a_tab()
    {
        var provider = Provider();
        var hits = new Dictionary<string, AliasHit>
        {
            [BrowserTabSearchProvider.PageKey("https://unopened.example")] = new(new TextMatch(MatchQuality.Exact, 900), "saved")
        };
        var page = Assert.Single(provider.AliasResults(Context("saved") with { AliasHits = hits })).Item;
        Assert.Equal(ResultTarget.Web, page.Target);
        Assert.Equal(ResultTarget.Tab, Assert.Single(provider.Search(Context("wiki"))).Item.Target);
    }

    [Fact]
    public void The_active_tab_shows_its_url_and_other_tabs_stay_as_before()
    {
        var provider = Provider();

        var active = Assert.Single(provider.Search(Context("release"))).Item;
        Assert.Equal("Chrome tab (active) · example.com/releases/2026", active.Subtitle);
        Assert.Null(active.SubtitleMatchStart);
        Assert.Equal("ws 12", active.Badge);

        var other = Assert.Single(provider.Search(Context("wiki"))).Item;
        Assert.Equal("Chrome tab", other.Subtitle);
        Assert.Equal("Edge tab (active) · mail.example.org/inbox", Assert.Single(provider.Search(Context("inbox"))).Item.Subtitle);
    }

    [Fact]
    public void A_tab_names_its_windows_profile_when_the_browser_has_several_and_a_private_window()
    {
        var work = new WindowProfile("Profile 1", "Work", false, MultipleProfiles: true);
        var provider = Provider("{}",
            new(_edge, 2, "2.1", "Inbox", IsActive: true, Url: "https://mail.example.org/inbox", Profile: work),
            new(_edge, 2, "2.2", "Team wiki", Profile: work),
            new(_chrome, 1, "1.1", "Secret plans", Profile: new WindowProfile(null, null, true)),
            new(_chrome, 1, "1.2", "Only profile", Profile: new WindowProfile("Default", "Default", false)));

        Assert.Equal("Edge tab (Work, active) · mail.example.org/inbox", Assert.Single(provider.Search(Context("inbox"))).Item.Subtitle);
        Assert.Equal("Edge tab (Work)", Assert.Single(provider.Search(Context("wiki"))).Item.Subtitle);
        Assert.Equal("Chrome tab (Incognito)", Assert.Single(provider.Search(Context("secret"))).Item.Subtitle);
        Assert.Equal("Chrome tab", Assert.Single(provider.Search(Context("only prof"))).Item.Subtitle);
    }

    [Fact]
    public void The_active_tab_matches_by_url_with_or_without_the_scheme_highlighted_in_the_subtitle()
    {
        var provider = Provider();

        foreach (var query in new[] { "mail.example", "https://mail.example.org/in", "example.org/inbox" })
        {
            var item = Assert.Single(provider.Search(Context(query))).Item;
            Assert.Equal("Inbox", item.Title);
            Assert.Equal("Edge tab (active) · ".Length, item.SubtitleMatchStart);
        }

        var row = Assert.Single(provider.Search(Context("mail.example"))).Item;
        row.Highlight("mail.example");
        Assert.Equal(Enumerable.Range(0, "mail.example".Length).ToArray(), row.SubtitleText.Positions!);
        Assert.Null(row.TitleText.Positions);
    }

    [Theory]
    [InlineData("chrome", false)]
    [InlineData("chro", true)]
    public void Browser_tabs_match_the_app_name_even_with_url_matching_off(string query, bool inTabs)
    {
        var provider = Provider("""{"browserTabs":{"matchUrls":false}}""");
        var scope = inTabs ? SearchScope.Tabs : SearchScope.All;

        var results = provider.Search(Context(query, scope)).Select(result => result.Item).ToList();

        Assert.Equal(["Release notes", "Team wiki"], results.Select(row => row.Title));
        Assert.All(results, row =>
        {
            row.Highlight(query);
            Assert.Equal(Enumerable.Range(0, query.Length), row.SubtitleText.Positions);
        });
    }

    [Fact]
    public void Background_tabs_never_match_by_url()
    {
        var provider = Provider(null, new BrowserTabSearchProvider.BrowserTab(_chrome, 1, "1.1", "Docs", IsActive: false, Url: "example.com/docs"));

        Assert.Empty(provider.Search(Context("example")));
        Assert.Equal("Chrome tab", Assert.Single(provider.Search(Context("docs"))).Item.Subtitle);
    }

    [Fact]
    public void A_title_match_beats_a_url_match_of_the_same_quality()
    {
        var provider = Provider(null, new BrowserTabSearchProvider.BrowserTab(_chrome, 1, "1.1", "Releases page", IsActive: true, Url: "releases.example.com"));

        var hit = Assert.Single(provider.Search(Context("releases")));
        Assert.Null(hit.Item.SubtitleMatchStart);
        Assert.Equal(Fuzzy.Match("releases", "Releases page"), hit.Match);
    }

    [Fact]
    public void Loose_url_matches_show_only_in_a_scope()
    {
        var provider = Provider();

        Assert.Empty(provider.Search(Context("mlxmplrg")));
        Assert.Equal("Inbox", Assert.Single(provider.Search(Context("mlxmplrg", SearchScope.Tabs))).Item.Title);
        Assert.Empty(provider.Search(Context("*mlxmplrg")));   // * keeps letter-by-letter matches for titles only
    }

    [Theory]
    [InlineData("tfs base", MatchQuality.Words)]
    [InlineData("tfs repos", MatchQuality.Words)]
    [InlineData("*base tfs", MatchQuality.AnyOrder)]
    [InlineData("* base tfs", MatchQuality.AnyOrder)]
    [InlineData("*tfs bse", MatchQuality.Subsequence)]   // * shows letter-by-letter title matches in All too
    public void Several_words_find_a_tab_in_All(string query, object quality)
    {
        var provider = Provider(null, new BrowserTabSearchProvider.BrowserTab(_edge, 2, "2.1", "TFS Contoso.Base - Repos"));

        Assert.Equal((MatchQuality)quality, Assert.Single(provider.Search(Context(query))).Match.Quality);
        // After a scope's prefix (^*base tfs: the ^ became the chip, the rest is the query) the same.
        Assert.Equal((MatchQuality)quality, Assert.Single(provider.Search(Context(query, SearchScope.Tabs))).Match.Quality);
    }

    [Fact]
    public void Reversed_words_need_the_star_and_a_letter_by_letter_title_match_ranks_last()
    {
        var provider = Provider(null, new BrowserTabSearchProvider.BrowserTab(_edge, 2, "2.1", "TFS Contoso.Base - Repos"));

        Assert.Empty(provider.Search(Context("base tfs")));
        // Like a window's title (2026-12-12): shown in All, in the lowest tier.
        Assert.Equal(MatchQuality.Subsequence, Assert.Single(provider.Search(Context("tfs bse"))).Match.Quality);
    }

    [Fact]
    public void A_loose_query_splits_words_between_the_title_and_the_url()
    {
        var provider = Provider(null, new BrowserTabSearchProvider.BrowserTab(_edge, 2, "2.1", "Repos", IsActive: true,
            Url: "https://tfs.example/Team/_git/Contoso.Base"));

        Assert.Empty(provider.Search(Context("repos _git")));
        var hit = Assert.Single(provider.Search(Context("*repos _git")));
        Assert.Equal(MatchQuality.AnyOrder, hit.Match.Quality);
        hit.Item.Highlight(new SearchTerms("repos _git", loose: true));
        Assert.Equal([0, 1, 2, 3, 4], hit.Item.TitleText.Positions!);
        Assert.NotNull(hit.Item.SubtitleText.Positions);
    }

    [Fact]
    public void With_match_urls_off_tabs_are_titles_only_as_before()
    {
        var provider = Provider("""{ "browserTabs": { "matchUrls": false } }""");

        Assert.Empty(provider.Search(Context("mail.example")));
        Assert.Equal("Chrome tab", Assert.Single(provider.Search(Context("release"))).Item.Subtitle);
        Assert.Equal("Edge tab", Assert.Single(provider.Search(Context("inbox"))).Item.Subtitle);
    }

    [Fact]
    public void Identity_scope_and_selection_are_unchanged()
    {
        var provider = Provider();
        var item = Assert.Single(provider.Search(Context("inbox"))).Item;

        Assert.Equal($"tab:{_edge.Id}:2.1", item.Id);
        Assert.Equal("browser-tabs:msedge", item.UsageKey);
        Assert.Equal("\uE774", item.Glyph);
        var wm = TestData.TwoMonitors(_chrome, _edge);
        Assert.Equal(["Switch to tab", "Move window to workspace", "Copy URL"], item.Actions(new(wm, null)).Select(a => a.Title));
        Assert.Equal("https://mail.example.org/inbox", item.Actions(new(wm, null))[2].Detail);
        var remote = Assert.Single(provider.Search(Context("wiki"))).Item.Actions(new(wm, null));
        Assert.Equal(["Switch to tab", "Bring window to this workspace", "Move window to workspace"], remote.Select(a => a.Title));
        Assert.Equal("11", remote[1].UsageWorkspace);
        var destination = Assert.Single(remote[2].Children!(), action => action.UsageWorkspace == "23");
        Assert.Equal("Move window to workspace 23", destination.Title);
        Assert.NotNull(destination.Shifted);   // Shift stays here, as on a window
        Assert.Equal(KeyChord.CtrlDigit(3), remote[2].Children!().First(a => a.UsageWorkspace == "13").Shortcut);
        Assert.Empty(provider.Search(Context("")));
        Assert.Equal(3, provider.Search(Context("", SearchScope.Tabs)).Count());
        // "@3": the tab is found, and its first action moves its window there.
        var targeted = Assert.Single(provider.Search(Context("inbox @3"))).Item.Actions(new(wm, "13"));
        Assert.Equal("tab.moveToTarget", targeted[0].Id);
    }

    // ---- settings --------------------------------------------------------------------------

    [Fact]
    public void Browser_tab_settings_default_on_survive_nulls_and_keep_unknown_keys()
    {
        Assert.True(TestData.Settings(_dir).Current.BrowserTabs.MatchUrls);
        Assert.True(TestData.Settings(_dir, """{ "browserTabs": null }""").Current.BrowserTabs.MatchUrls);

        var settings = TestData.Settings(_dir, """{ "browserTabs": { "matchUrls": false, "future": 7 } }""");
        Assert.False(settings.Current.BrowserTabs.MatchUrls);
        Assert.True(settings.Update(s => s.BrowserTabs.MatchUrls = true));
        var saved = File.ReadAllText(settings.FilePath);
        Assert.Contains("\"matchUrls\": true", saved);
        Assert.Contains("\"future\": 7", saved);
    }

    // ---- the shared reader -----------------------------------------------------------------

    [Fact]
    public async Task The_shared_reader_reads_a_snapshot_once_and_again_only_for_the_address_bar()
    {
        using var gate = new ManualResetEventSlim();
        var reads = new List<bool>();
        var reader = new BrowserTabReader
        {
            ReadOverride = (_, address) =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                lock (reads) reads.Add(address);
                return [new(_chrome, 1, "1.1", "Docs", IsActive: true, Url: address ? "example.com/docs" : null)];
            },
        };
        var snapshot = TestData.Snapshot(_chrome);

        var first = reader.RefreshAsync(snapshot, readAddress: false);
        var joined = reader.RefreshAsync(snapshot, readAddress: false);
        var withAddress = reader.RefreshAsync(snapshot, readAddress: true);
        gate.Set();
        await Task.WhenAll(first, joined, withAddress);

        Assert.Same(first, joined);
        Assert.Equal([false, true], reads);
        Assert.Equal("example.com/docs", reader.Tabs[0].Url);

        // The next open reads again, with the address bar when another reader of the cache wants it.
        reader.WantAddress(() => true);
        await reader.RefreshAsync(TestData.Snapshot(_chrome), readAddress: false);
        Assert.Equal([false, true, true], reads);
    }

    [Fact]
    public void A_window_listed_twice_in_the_snapshot_doesnt_break_the_search()
    {
        var provider = Provider();
        var context = new SearchContext(Query.Parse("inbox"), TestData.Snapshot(_chrome, _edge, _edge), NoRecents, AliasBook.NoHits);

        Assert.Equal("Inbox", Assert.Single(provider.Search(context)).Item.Title);
    }
}
