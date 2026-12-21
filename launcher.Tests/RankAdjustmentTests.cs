namespace GlazeLauncher.Tests;

/// <summary>Ranking adjustments (<see cref="RankAdjustments"/>): a result ranked lower or higher by whole match levels, set
/// from Ctrl+K › Ranking or Settings, in every typed search.</summary>
public sealed class RankAdjustmentTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly UsageStore _usage;
    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;

    public RankAdjustmentTests()
    {
        _usage = new UsageStore(_dir.File("usage.json"));
        _settings = TestData.Settings(_dir);
        _aliases = TestData.Aliases(_settings);
    }

    public void Dispose()
    {
        _usage.Dispose();
        _dir.Dispose();
    }

    private static ProviderResult Hit(string title, string key, MatchQuality quality, double score = 900) =>
        new(TestData.Item(title, key), new TextMatch(quality, score));

    private static string[] Titles(IEnumerable<ResultItem> rows) => rows.Where(r => !r.IsHeader && r.ScopeLink is null).Select(r => r.Title).ToArray();

    private void Adjust(string key, int steps) =>
        Assert.True(_settings.Update(s => RankAdjustments.Set(s.Search.RankAdjustments, key, steps, key, "App")));

    /// <summary>The user's case: "outlook" matches the desktop apps exactly or by a prefix, the web mail favourite and tab
    /// only as a whole word.</summary>
    private SearchEngine Outlook() => new(
    [
        new FakeProvider(ResultKind.App, Hit("Outlook", "app:outlook", MatchQuality.Exact), Hit("Outlook (classic)", "app:classic", MatchQuality.Strong)),
        new FakeProvider(ResultKind.Favorite, Hit("Mail - Me - Outlook", "fav:mail", MatchQuality.Strong, 700)),
        new FakeProvider(ResultKind.Tab, Hit("Sent Items - Me - Outlook", "tab:sent", MatchQuality.Strong, 650)),
    ], _usage, _aliases, _settings);

    private static ResultItem TopHit(List<ResultItem> rows) => rows[rows.FindIndex(r => r.IsHeader) + 1];

    [Fact]
    public void Without_adjustments_the_exact_app_wins()
    {
        var rows = Outlook().Search(Query.Parse("outlook"), TestData.Snapshot());
        Assert.Equal("Outlook", TopHit(rows).Title);
        Assert.All(rows, r => Assert.Equal(0, r.RankSteps));
    }

    [Fact]
    public void One_level_lower_puts_the_desktop_apps_below_the_web_results()
    {
        var engine = Outlook();
        Adjust("app:outlook", -1);
        // "Outlook (classic)" starts with the text too, so it's next.
        Assert.Equal("Outlook (classic)", TopHit(engine.Search(Query.Parse("outlook"), TestData.Snapshot())).Title);

        Adjust("app:classic", -1);
        var rows = engine.Search(Query.Parse("outlook"), TestData.Snapshot());

        Assert.Equal("Mail - Me - Outlook", TopHit(rows).Title);
        var apps = rows.SkipWhile(r => r.Title != "Apps").Skip(1).TakeWhile(r => !r.IsHeader).ToList();
        Assert.Equal(["Outlook", "Outlook (classic)"], Titles(apps));
        Assert.Equal(-1, rows.First(r => r.Title == "Outlook").RankSteps);
        Assert.Contains("1 level lower", rows.First(r => r.Title == "Outlook").WithRankNote(null));
    }

    [Fact]
    public void A_scope_lists_it_by_its_moved_level()
    {
        var engine = new SearchEngine([new FakeProvider(ResultKind.App,
            Hit("Exact", "app:exact", MatchQuality.Exact), Hit("Strong", "app:strong", MatchQuality.Strong),
            Hit("Word", "app:word", MatchQuality.WordStart), Hit("Loose", "app:loose", MatchQuality.Subsequence))], _usage, _aliases, _settings);
        string[] Order() => Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps));

        Adjust("app:exact", -2);
        Assert.Equal(["Strong", "Word", "Exact", "Loose"], Order());   // below everything one level worse than its new level

        Adjust("app:word", 1);
        Assert.Equal(["Word", "Strong", "Exact", "Loose"], Order());   // +1: above everything one level better

        Adjust("app:loose", RankAdjustments.Max);
        Adjust("app:strong", -RankAdjustments.Max);
        Assert.Equal(["Loose", "Word", "Exact", "Strong"], Order());   // always first / always last
    }

    [Fact]
    public void A_pin_for_the_text_still_wins_and_a_latch_doesnt_lift_a_result_ranked_lower()
    {
        var engine = Outlook();
        Adjust("app:outlook", -RankAdjustments.Max);
        _usage.Pin("outlook", "app:outlook", ResultKind.App);
        Assert.Equal("Outlook", TopHit(engine.Search(Query.Parse("outlook"), TestData.Snapshot())).Title);

        _usage.Unpin("outlook", "app:outlook");
        for (int i = 0; i < 3; i++)
            _usage.Record(new Pick("app:outlook", null, ResultKind.App, "11"), new PickContext("outlook", SearchScope.All, 1, 10));
        Assert.NotNull(_usage.ForQuery("outlook", true).Latched);
        Adjust("app:outlook", -1);
        Adjust("app:classic", -1);
        Assert.Equal("Mail - Me - Outlook", TopHit(engine.Search(Query.Parse("outlook"), TestData.Snapshot())).Title);
    }

    [Fact]
    public void The_home_screen_is_left_as_it_is()
    {
        Adjust("app:outlook", -RankAdjustments.Max);
        var rows = Outlook().Search(Query.Parse(""), TestData.Snapshot());
        Assert.All(rows, r => Assert.Equal(0, r.RankSteps));
    }

    [Fact]
    public void A_window_counts_as_its_apps_windows_and_a_tab_as_its_site_in_that_profile()
    {
        var window = new ResultItem
        {
            Id = "window:1", Title = "Inbox - Outlook", UsageKey = "win:msedge", RankKey = "win:msedge|abc", GroupKey = "win:msedge",
            Kind = ResultKind.Window, Actions = _ => [],
        };
        Assert.Equal("win:msedge", RankAdjustments.KeyFor(window));
        Assert.Equal("all msedge windows", RankAdjustments.Scope(window));

        var (inbox, label) = RankAdjustments.ForTab("msedge", "Default", "https://mail.example.com/inbox", "Inbox", "Edge", "tab:x");
        var (sent, _) = RankAdjustments.ForTab("MSEdge", "Default", "mail.example.com/sent/1", "Sent", "Edge", "tab:y");
        var (other, _) = RankAdjustments.ForTab("msedge", "Profile 1", "https://mail.example.com/inbox", "Inbox", "Edge", "tab:z");
        Assert.Equal(inbox, sent);
        Assert.NotEqual(inbox, other);
        Assert.Equal("mail.example.com tabs · Edge", label);
        Assert.Equal(("tab:t", (string?)null), RankAdjustments.ForTab("msedge", "Default", null, "Untitled", "Edge", "tab:t"));

        Assert.Null(RankAdjustments.KeyFor(new ResultItem { Id = "p", Title = "p", UsageKey = "p", NoHistory = true, Actions = _ => [] }));
        Assert.Null(RankAdjustments.KeyFor(new ResultItem { Id = "c", Title = "c", UsageKey = "clip:1", Kind = ResultKind.Clipboard, Actions = _ => [] }));
    }

    [Fact]
    public async Task Ctrl_K_Ranking_ranks_lower_and_higher_and_resets()
    {
        var item = TestData.Item("Outlook", "app:outlook");
        item.Kind = ResultKind.App;
        ResultAction Find(string id) => RankingActions.Adjust(_settings, item, "outlook").Single(a => a.Id == id);
        Assert.DoesNotContain(RankingActions.Adjust(_settings, item, "outlook"), a => a.Id == "ranking.reset");

        await Find("ranking.lower").Run!();
        await Find("ranking.lower").Run!();
        var saved = Assert.Single(_settings.Current.Search.RankAdjustments);
        Assert.Equal((-2, "Outlook", "App"), (saved.Steps, saved.Title, saved.Kind));

        await Find("ranking.last").Run!();
        Assert.Equal(-RankAdjustments.Max, _settings.Current.Search.RankAdjustments[0].Steps);
        Assert.DoesNotContain(RankingActions.Adjust(_settings, item, "outlook"), a => a.Id is "ranking.lower" or "ranking.last");
        await Find("ranking.higher").Run!();
        Assert.Equal(-(RankAdjustments.Max - 1), _settings.Current.Search.RankAdjustments[0].Steps);

        await Find("ranking.reset").Run!();
        Assert.Empty(_settings.Current.Search.RankAdjustments);
        Assert.Empty(RankingActions.Adjust(null, item, ""));
    }

    [Fact]
    public void A_hand_edit_is_cleaned_and_kept_through_a_reload()
    {
        var settings = TestData.Settings(_dir, """
            { "search": { "rankAdjustments": [
                { "key": "app:a", "title": "A", "kind": "App", "steps": -20 },
                { "key": "app:a", "title": "again", "kind": "App", "steps": 1 },
                { "key": "app:b", "title": "B", "kind": "App", "steps": 0 },
                { "key": " ", "steps": 3 },
                { "key": "app:c", "steps": 2 } ] } }
            """);
        var list = settings.Current.Search.RankAdjustments;
        Assert.Equal(["app:a", "app:c"], list.Select(a => a.Key));
        Assert.Equal([-RankAdjustments.Max, 2], list.Select(a => a.Steps));
    }

    [Fact]
    public void Moving_down_to_a_result_offers_the_ranking_hint()
    {
        var home = new HomeSettings();
        var item = TestData.Item("Outlook", "app:outlook");
        IReadOnlyList<ResultAction> actions = [new ResultAction("Ranking", "", null, Id: "ranking.menu")];
        Assert.Equal(Hints.All[Hints.RankLower].Text, Hints.For(home, "outlook", item, actions, webSearch: true, belowTop: true));
        Assert.NotEqual(Hints.All[Hints.RankLower].Text, Hints.For(home, "outlook", item, actions, webSearch: true));
        Assert.Equal(Hints.RankLower, Hints.RetiredBy(new ResultAction("Rank lower", "", null, Id: "ranking.lower"), viaShortcut: false));
    }
}
