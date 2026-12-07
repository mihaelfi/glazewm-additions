using Microsoft.Data.Sqlite;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher.Tests;

/// <summary>Background tabs' URLs guessed from History (<see cref="TabUrls"/>) and how tab rows use them. Profiles and
/// History are generated in temp folders; every page is synthetic.</summary>
public sealed class TabUrlTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _userData;
    private readonly BrowserProfile _edge;
    private readonly WmWindow _window = TestData.Window("Microsoft Edge", "msedge", "11");
    private static readonly WindowProfile Work = new("Profile 1", "Work", false, true);
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public TabUrlTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _userData = Path.Combine(_dir.Path, "User Data");
        _edge = BrowserProfile.Edge with { UserDataDirectory = _userData };
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "Local State"),
            """{ "profile": { "info_cache": { "Default": { "name": "Personal" }, "Profile 1": { "name": "Work" } } } }""");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    // ---- the rule --------------------------------------------------------------------------

    [Fact]
    public void One_page_is_taken_a_few_are_ambiguous_and_many_give_nothing()
    {
        var one = TabUrls.Decide([("https://docs.example.com/guide", 5), ("http://www.docs.example.com/guide/", 9)]);
        Assert.Equal(("http://www.docs.example.com/guide/", 1, false), (one!.Url, one.Pages, one.Ambiguous));

        var three = TabUrls.Decide([("https://a.example.com/", 1), ("https://b.example.com/", 3), ("https://c.example.com/", 2)]);
        Assert.Equal(("https://b.example.com/", 3, true), (three!.Url, three.Pages, three.Ambiguous));

        Assert.Null(TabUrls.Decide([("https://a.example.com/", 1), ("https://b.example.com/", 2), ("https://c.example.com/", 3),
            ("https://d.example.com/", 4)]));
        Assert.Null(TabUrls.Decide([("edge://newtab/", 9), ("chrome://settings/", 8)]));
        Assert.Equal("https://x.example.com/", TabUrls.Decide([("edge://newtab/", 9), ("https://x.example.com/", 1)])!.Url);
        Assert.Null(TabUrls.Decide([]));
    }

    // ---- History lookups -------------------------------------------------------------------

    [Fact]
    public void A_tab_is_looked_up_in_its_windows_profile_or_every_profile_when_unknown()
    {
        WriteHistory("Default", "('https://personal.example.com/notes', 'Notes', 50)");
        WriteHistory("Profile 1", "('https://work.example.com/notes', 'Notes', 10), ('https://work.example.com/plan', 'Plan', 10)");
        var urls = new TabUrls(new DatabaseCopies(Path.Combine(_dir.Path, "cache")));

        var known = urls.For([Tab("1", "Notes", Work)], [_edge]);
        Assert.Equal("https://work.example.com/notes", Assert.Single(known.Values).Url);

        // Unknown profile: both profiles' pages, the newest first, two pages share the title.
        var unknown = Assert.Single(urls.For([Tab("1", "Notes")], [_edge]).Values);
        Assert.Equal(("https://personal.example.com/notes", 2), (unknown.Url, unknown.Pages));
    }

    [Fact]
    public void Private_windows_active_tabs_with_a_url_and_unknown_titles_get_nothing()
    {
        WriteHistory("Default", "('https://personal.example.com/notes', 'Notes', 50)");
        WriteHistory("Profile 1", "('https://work.example.com/plan', 'Plan', 10)");
        var urls = new TabUrls(new DatabaseCopies(Path.Combine(_dir.Path, "cache")));

        var found = urls.For(
        [
            Tab("1", "Notes", new WindowProfile(null, null, true)),
            Tab("2", "Notes", Work) with { IsActive = true, Url = "https://elsewhere.example.com" },
            Tab("3", "Never visited", Work),
        ], [_edge]);
        Assert.Empty(found);
    }

    [Fact]
    public void Two_open_tabs_with_the_same_title_are_ambiguous()
    {
        WriteHistory("Profile 1", "('https://work.example.com/plan', 'Plan', 10)");
        var urls = new TabUrls(new DatabaseCopies(Path.Combine(_dir.Path, "cache")));

        var found = urls.For([Tab("1", "Plan", Work), Tab("2", "Plan", Work)], [_edge]);
        Assert.All(found.Values, guess => Assert.True(guess.Ambiguous && guess.SharedTitle && guess.Pages == 1));
        Assert.Equal(2, found.Count);
    }

    // ---- tab rows --------------------------------------------------------------------------

    private BrowserTab Tab(string id, string title, WindowProfile? profile = null) => new(_window, 1, id, title, Profile: profile);

    private BrowserTabSearchProvider Provider(string settingsJson, params BrowserTab[] tabs)
    {
        var settings = TestData.Settings(_dir, settingsJson);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(),
            new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity()), settings,
            browsers: [_edge]) { Tabs = tabs };
        return provider;
    }

    private SearchContext Context(string query, AliasBook? aliases = null)
    {
        var parsed = Query.Parse(query).ToLower();
        return new(parsed, TestData.Snapshot(_window), NoRecents,
            aliases is null || parsed.Text.Length == 0 ? AliasBook.NoHits : aliases.Match(parsed.Text), SearchScope.All);
    }

    [Fact]
    public void A_guessed_url_is_shown_matched_copied_and_names_the_page_for_aliases()
    {
        var notes = Tab("1", "Notes");
        var plan = Tab("2", "Plan");
        var provider = Provider("{}", notes, plan);
        provider.InferredUrls = new Dictionary<string, InferredUrl>
        {
            [TabUrls.Key(notes)] = new("https://docs.example.com/guide", 1),
            [TabUrls.Key(plan)] = new("https://work.example.com/plan", 2),
        };

        var row = Assert.Single(provider.Search(Context("notes"))).Item;
        Assert.Equal("Edge tab · ≈ docs.example.com/guide", row.Subtitle);
        Assert.Equal("url:https://docs.example.com/guide", row.AliasKey);
        var copy = row.Actions(new ActionContext(TestData.Snapshot(_window), null)).Last();
        Assert.Equal(("Copy URL (guessed from History)", "https://docs.example.com/guide"), (copy.Title, copy.Detail));

        Assert.Equal("Edge tab · ≈ work.example.com/plan ?", Assert.Single(provider.Search(Context("plan"))).Item.Subtitle);

        var byUrl = Assert.Single(provider.Search(Context("docs.example"))).Item;
        Assert.Equal("Notes", byUrl.Title);
        Assert.Equal("Edge tab · ≈ ".Length, byUrl.SubtitleMatchStart);
    }

    [Fact]
    public void A_guessed_url_ranks_below_the_same_match_on_an_address_bar_url()
    {
        var guessed = Tab("1", "Notes");
        var read = Tab("2", "Plan") with { IsActive = true, Url = "https://docs.example.com/guide" };
        var provider = Provider("{}", guessed, read);
        provider.InferredUrls = new Dictionary<string, InferredUrl> { [TabUrls.Key(guessed)] = new("https://docs.example.com/guide", 1) };

        var hits = provider.Search(Context("docs.example")).ToList();
        Assert.Equal(2, hits.Count);
        Assert.True(hits.Single(h => h.Item.Title == "Plan").Match.Score > hits.Single(h => h.Item.Title == "Notes").Match.Score);
    }

    [Fact]
    public void A_page_alias_finds_a_background_tab_by_its_guessed_url()
    {
        var notes = Tab("1", "Notes");
        var settings = TestData.Settings(_dir, """{ "aliases": { "guide": "url:docs.example.com/guide" } }""");
        var book = TestData.Aliases(settings);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(),
            new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity()), settings, browsers: [_edge])
        {
            Tabs = [notes],
            InferredUrls = new Dictionary<string, InferredUrl> { [TabUrls.Key(notes)] = new("https://docs.example.com/guide", 1) },
        };

        var row = Assert.Single(provider.Search(Context("guide", book))).Item;
        Assert.Equal(("Notes", "guide"), (row.Title, row.MatchedAlias));
        Assert.Empty(provider.AliasResults(Context("guide", book))); // open in a background tab: that tab is the result
    }

    [Fact]
    public void Off_or_without_matchUrls_rows_show_no_guess()
    {
        var notes = Tab("1", "Notes");
        var guesses = new Dictionary<string, InferredUrl> { [TabUrls.Key(notes)] = new("https://docs.example.com/guide", 1) };

        var off = Provider("""{ "browserTabs": { "inferUrls": false } }""", notes);
        off.InferredUrls = guesses;
        var row = Assert.Single(off.Search(Context("notes"))).Item;
        Assert.Equal(("Edge tab", null), (row.Subtitle, row.AliasKey));
        Assert.Empty(off.Search(Context("docs.example")));

        var titlesOnly = Provider("""{ "browserTabs": { "matchUrls": false } }""", notes);
        titlesOnly.InferredUrls = guesses;
        Assert.Equal("Edge tab", Assert.Single(titlesOnly.Search(Context("notes"))).Item.Subtitle);
        Assert.True(TestData.Settings(_dir).Current.BrowserTabs.InferUrls);
    }

    [Fact]
    public async Task Refresh_looks_the_urls_up_in_the_background_and_says_when_they_arrive()
    {
        WriteHistory("Default", "('https://personal.example.com/notes', 'Notes', 50)");
        var notes = Tab("1", "Notes");
        var reader = new BrowserTabReader([_edge]) { ReadOverride = (_, _) => [notes] };
        var urls = new TabUrls(new DatabaseCopies(Path.Combine(_dir.Path, "cache")));
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(),
            new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity()), TestData.Settings(_dir, "{}"),
            browsers: [_edge], reader: reader, tabUrls: urls);
        int changed = 0;
        provider.Changed += () => Interlocked.Increment(ref changed);

        await provider.RefreshAsync(TestData.Snapshot(_window));
        await provider.UrlsLoaded;
        Assert.Equal(1, changed);
        Assert.Equal("Edge tab · ≈ personal.example.com/notes", Assert.Single(provider.Search(Context("notes"))).Item.Subtitle);

        // The same answer again: nothing to redraw.
        await provider.RefreshAsync(TestData.Snapshot(_window));
        await provider.UrlsLoaded;
        Assert.Equal(1, changed);
    }

    private void WriteHistory(string profile, string rows)
    {
        Directory.CreateDirectory(Path.Combine(_userData, profile));
        using var db = new SqliteConnection($"Data Source={Path.Combine(_userData, profile, "History")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT, last_visit_time INTEGER);
            INSERT INTO urls (url, title, last_visit_time) VALUES {rows};
            """;
        command.ExecuteNonQuery();
    }
}
