namespace GlazeLauncher.Tests;

/// <summary>Web search (<c>??</c>): one pinned row in the Files scope; Enter opens the search page in the default browser.
/// Nothing here opens a browser: only the rows and the addresses they would open are checked.</summary>
public sealed class WebSearchTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;

    public WebSearchTests() => _settings = TestData.Settings(_dir);

    public void Dispose()
    {
        _settings.Dispose();
        _dir.Dispose();
    }

    private SearchEngine Engine() => new(
        [
            new WebSearchProvider(() => _settings.Current),
            new FakeProvider(ResultKind.File, context => context.IsHome ? [] : [TestData.Hit("rust-notes.txt")], settingKey: ProviderSwitches.FilesKey),
        ],
        TestData.Usage(_dir), TestData.Aliases(_settings), _settings);

    /// <summary>What <c>??</c> typed in All becomes: the Files scope (the first <c>?</c>), the rest of the text after it.</summary>
    private List<ResultItem> Web(string afterFirstQuestionMark) =>
        Engine().Search(Query.Parse(afterFirstQuestionMark), TestData.Snapshot(), SearchScope.Files);

    [Fact]
    public void Question_marks_twice_offer_a_web_search_on_top_keeping_the_words_as_typed()
    {
        Assert.True(new LauncherSettings().Search.Providers.WebSearch);
        Assert.Equal("https://www.bing.com/search?q={query}", new LauncherSettings().Search.WebSearchUrl);

        var rows = Web("?Rust Lang");
        var row = rows[0];
        Assert.Equal("Search the web for “Rust Lang”", row.Title);
        Assert.Equal(ResultTarget.Web, row.Target);
        Assert.Equal(ResultTarget.File, rows[1].Target);
        Assert.Equal("www.bing.com · opens in your browser", row.Subtitle);
        var actions = row.Actions(default);
        Assert.Equal(["Search", "Copy search address"], actions.Select(a => a.Title));
        Assert.Equal("https://www.bing.com/search?q=Rust%20Lang", actions[1].Detail);
        Assert.All(actions, a => Assert.True(a.Flags.HasFlag(ActionFlags.NoUsage)));
    }

    [Fact]
    public void Only_after_two_question_marks_and_only_while_switched_on()
    {
        Assert.DoesNotContain(Web("rust"), r => r.Id == WebSearchProvider.Id);              // ? alone: files
        Assert.DoesNotContain(Engine().Search(Query.Parse("?rust"), TestData.Snapshot()), r => r.Id == WebSearchProvider.Id); // All
        Assert.DoesNotContain(Web("?rust @3"), r => r.Id == WebSearchProvider.Id);

        var empty = Assert.Single(Web("?"), r => r.Id == WebSearchProvider.Id);
        Assert.Equal("Search the web", empty.Title);
        Assert.True(empty.Actions(default)[0].IsInert);                                    // nothing to search for yet

        Assert.True(_settings.Update(s => s.Search.Providers.Set(ProviderSwitches.WebSearchKey, false)));
        Assert.DoesNotContain(Web("?rust"), r => r.Id == WebSearchProvider.Id);
    }

    [Fact]
    public void The_words_are_encoded_into_the_users_address_or_the_default()
    {
        Assert.Equal("https://www.bing.com/search?q=c%23%20%26%20.net%3F", WebSearchProvider.UrlFor(null, "c# & .net?"));
        Assert.Equal("https://duckduckgo.com/?q=a%2Bb", WebSearchProvider.UrlFor("https://duckduckgo.com/?q={query}", "a+b"));
        Assert.Equal("https://x.example/s?q=1&again=1", WebSearchProvider.UrlFor("https://x.example/s?q={query}&again={query}", "1"));
        // Not usable: no {query}, not http(s), not an address.
        foreach (var bad in new[] { "https://duckduckgo.com/", "file:///C:/x?{query}", "javascript:alert('{query}')", "{query}", "" })
        {
            Assert.False(WebSearchProvider.IsValidTemplate(bad), bad);
            Assert.StartsWith("https://www.bing.com/search?q=", WebSearchProvider.UrlFor(bad, "x"));
        }

        Assert.True(_settings.Update(s => s.Search.WebSearchUrl = "https://duckduckgo.com/?q={query}"));
        Assert.Equal("duckduckgo.com · opens in your browser", Web("?x")[0].Subtitle);
        var blank = TestData.Settings(_dir, """{ "search": { "webSearchUrl": "  " } }""");
        Assert.Equal(WebSearchProvider.DefaultUrl, blank.Current.Search.WebSearchUrl);
    }

    [Fact]
    public void The_home_footer_names_it_next_to_files()
    {
        Assert.Contains("? files   ?? web   ", Scopes.HomeFooter([SearchScope.All, SearchScope.Files], webSearch: true));
        Assert.DoesNotContain("??", Scopes.HomeFooter([SearchScope.All, SearchScope.Files]));
    }
}
