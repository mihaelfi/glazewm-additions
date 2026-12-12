namespace GlazeLauncher.Tests;

/// <summary>"How to…" in All (roadmap S3): one row after the ordinary ones for a clear task phrase, only when nothing
/// ordinary matches it well, never taking Enter from a real result, off by default. Synthetic data only.</summary>
public sealed class FeatureOfferTests : IDisposable
{
    private const string On = """{ "search": { "featureSuggestions": true } }""";
    private readonly OrdinaryAll _all = new(On);
    private readonly TempDir _dir = new();

    public void Dispose()
    {
        _all.Dispose();
        _dir.Dispose();
    }

    private ResultItem? Offer(string typed) => OrdinaryAll.Offers(_all.Search(typed)).SingleOrDefault();

    [Theory]
    [InlineData("send this window to the other screen", "window.monitor")]
    [InlineData("move window to other screen", "window.monitor")]          // "move window" alone would be Move this window
    [InlineData("how do I keep a window above the others", "window.top")]
    [InlineData("\u201Ckeep this window on top\u201D please", "window.top")] // smart punctuation
    [InlineData("I\u2019d like to paste without formatting", "clipboard.plain")]
    [InlineData("transfre this window to another workspace", "window.move")] // a misspelling
    public void A_clear_task_phrase_gets_one_row_at_the_end(string typed, string feature)
    {
        var rows = _all.Search(typed)!;
        var offer = Assert.Single(OrdinaryAll.Offers(rows));
        Assert.Equal(feature, offer.FeatureOffer);
        Assert.Same(offer, rows[^1]);
        Assert.StartsWith("How to: ", offer.Title);
        Assert.Contains("Help", offer.Subtitle);
        Assert.Equal("", offer.UsageKey);
        Assert.Empty(offer.Actions(new ActionContext(TestData.Snapshot(), null)));
    }

    [Theory]
    [InlineData("chrome")]
    [InlineData("google chrome")]
    [InlineData("move window")]                      // the window titled "Move Window - Documentation" wins
    [InlineData("make text bigger")]                 // a Windows settings page of that name
    [InlineData("open downloads")]
    [InlineData("??how to move a window")]           // web search
    [InlineData("#3")]
    [InlineData("@3 move this window to another workspace")]
    [InlineData("*move this window to another workspace")]
    [InlineData(@"C:\Temp\move window.txt")]
    [InlineData("https://example.org/move-this-window")]
    [InlineData("12*34")]
    [InlineData("?*.zip sort:modified")]
    [InlineData("don't move this window to another workspace")] // negation
    [InlineData("move this window here to another workspace")]  // both directions
    public void Ordinary_searches_and_syntax_get_none(string typed) => Assert.Null(Offer(typed));

    [Fact]
    public void Off_by_default_and_off_means_the_rows_of_before()
    {
        using var off = new OrdinaryAll();
        Assert.False(new LauncherSettings().Search.FeatureSuggestions);
        var rows = off.Search("send this window to the other screen")!;
        Assert.Empty(OrdinaryAll.Offers(rows));
        // Without the offer, the weak results get the "Try *…" row as before.
        Assert.Contains(rows, r => r.LooseSuggestion);
    }

    [Fact]
    public void The_offer_replaces_try_loose_never_both()
    {
        var rows = _all.Search("send this window to the other screen")!;
        Assert.DoesNotContain(rows, r => r.LooseSuggestion);
    }

    [Fact]
    public void An_alias_of_the_users_wins()
    {
        using var aliased = new OrdinaryAll("""{ "search": { "featureSuggestions": true }, "aliases": { "send this window to the other screen": "App:0" } }""");
        Assert.Null(OrdinaryAll.Offers(aliased.Search("send this window to the other screen")).SingleOrDefault());
    }

    [Fact]
    public void With_every_provider_off_it_still_offers_without_breaking()
    {
        var settings = TestData.Settings(_dir, On);
        var engine = new SearchEngine([new FakeProvider(ResultKind.App, _ => throw new InvalidOperationException("off"), settingKey: ProviderSwitches.AppsKey)],
            TestData.Usage(_dir), TestData.Aliases(settings), settings);
        settings.Update(s => s.Search.Providers.Apps = false);
        var rows = engine.Search(Query.Parse("send this window to the other screen"), TestData.Snapshot());
        Assert.Equal("window.monitor", Assert.Single(rows).FeatureOffer);
    }

    [Fact]
    public void A_late_result_withdraws_the_offer_and_takes_the_selection()
    {
        var files = new List<ProviderResult>();
        var settings = TestData.Settings(_dir, On);
        var engine = new SearchEngine([new FakeProvider(ResultKind.File, _ => files)], TestData.Usage(_dir), TestData.Aliases(settings), settings);
        var query = Query.Parse("send this window to the other screen");
        var wm = TestData.Snapshot();
        var tracker = new SelectionTracker();

        var first = engine.Search(query, wm);
        var offer = Assert.Single(first);
        Assert.NotNull(offer.FeatureOffer);
        // Only the hint is there: it's selected, and Enter would open Help (nothing runs).
        Assert.Equal(0, tracker.Choose(first, null, keepSelection: false));

        // A file of that name arrives (GlazeIndex answering late): it matches every word, so the offer goes.
        files.Add(TestData.Hit("Send this window to the other screen.docx", MatchQuality.Words, id: "file:late"));
        var second = engine.Search(query, wm);
        Assert.Empty(OrdinaryAll.Offers(second));
        int selected = tracker.Choose(second, offer, keepSelection: true);
        Assert.Equal("file:late", second[selected].Id);
    }

    [Fact]
    public void A_weak_late_result_keeps_the_offer_last_and_takes_the_selection()
    {
        var files = new List<ProviderResult>();
        var settings = TestData.Settings(_dir, On);
        var engine = new SearchEngine([new FakeProvider(ResultKind.File, _ => files)], TestData.Usage(_dir), TestData.Aliases(settings), settings);
        var query = Query.Parse("send this window to the other screen");
        var tracker = new SelectionTracker();
        var first = engine.Search(query, TestData.Snapshot());
        tracker.Choose(first, null, keepSelection: false);

        files.Add(TestData.Hit("screen-notes.txt", MatchQuality.Substring, id: "file:weak"));
        var second = engine.Search(query, TestData.Snapshot());
        Assert.NotNull(second[^1].FeatureOffer);
        Assert.Equal("file:weak", second[tracker.Choose(second, first[0], keepSelection: true)].Id);
    }

    [Fact]
    public void Eligibility_is_plain_words_in_All_only()
    {
        static bool Eligible(string typed, SearchScope scope = SearchScope.All, bool alias = false) =>
            FeatureOffers.Eligible(Query.Parse(typed), Query.Parse(typed).Text, scope, alias);
        Assert.True(Eligible("move this window"));
        Assert.True(Eligible("how do I move this window?"));
        Assert.False(Eligible("move"));                                       // one word
        Assert.False(Eligible("move this window", SearchScope.Windows));      // another scope
        Assert.False(Eligible("move this window", alias: true));
        Assert.False(Eligible("move window @3"));
        Assert.False(Eligible("*move window"));
        Assert.False(Eligible("report *.zip"));
        Assert.False(Eligible(@"C:\move window"));
        Assert.False(Eligible("www.example.org move"));
        Assert.False(Eligible("2 + 2"));
        Assert.False(Eligible("12 34"));                                      // no words
    }

    [Fact]
    public void The_offer_says_why()
    {
        var offer = Offer("send this window to the other screen")!;
        Assert.Contains("#monitor", offer.Subtitle);
        Assert.Contains("matched", offer.Subtitle);
        Assert.Contains("screen", offer.Subtitle);
    }

    [Fact]
    public void Hint_rows_are_never_counted_or_learned()
    {
        var offer = Offer("send this window to the other screen")!;
        Assert.True(offer.IsHint);
        Assert.Null(RankingActions.Menu(TestData.Usage(_dir), offer, "send this window", learn: true));
    }
}
