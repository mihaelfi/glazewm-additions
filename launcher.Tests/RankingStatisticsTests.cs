using Microsoft.Data.Sqlite;

namespace GlazeLauncher.Tests;

public sealed class RankingStatisticsTests
{
    private static PickRow Row(int rank, int length = 5, int? at = null, int? previous = null) =>
        new(DateTime.UtcNow.Ticks, "legacy-private-text", 1, ResultKind.App, rank, 10, null, null, 1, 1,
            length, at, 0, true, previous is int p ? new PickEvidence(p, new(1, 0, 1, 0), new(0, 1, 0, 1)) : null);

    [Fact]
    public void Coverage_separates_unranked_empty_unpaired_and_invalid_lengths()
    {
        Assert.Equal("—", RankingSummary.Create([]).Typed.ThreeRate);
        PickRow[] rows = [Row(1, at: 2, previous: 0), Row(2, previous: 2), Row(3, previous: 1), Row(4, at: 2),
            Row(0, previous: 1), Row(1, 0, previous: 1), Row(1, at: 9), Row(1, at: 5)];
        var s = RankingSummary.Create(rows);
        Assert.Equal(new RankCounts(3, 1, 1, 1, 1), s.Typed);
        Assert.Equal(1, s.Empty.First);
        Assert.Equal((2, 3L), (s.Settled, s.Extra));
        Assert.Equal((3, 1, 1, 1, 1), (s.Paired, s.Higher, s.Same, s.Lower, s.Outside));
        Assert.Equal((1, 1), (s.LearnedFirst, s.LegacyFirst));
        Assert.Equal((3, 2), (s.LearnedThree, s.LegacyThree));
        Assert.Equal(new LeaderLoss(3, 0, 3, 0), s.Edits);
        Assert.Equal(new LeaderLoss(0, 3, 0, 3), s.Refreshes);
        var report = RankingReport.Build(rows, DateTime.UtcNow);
        Assert.DoesNotContain("legacy-private-text", report);
        Assert.Contains("top-3", report);
        Assert.Contains("Paired typed picks 3", report);
    }

    [Fact]
    public void Longer_queries_and_same_text_updates_distinguish_all_four_outcomes()
    {
        var session = new RankingSession();
        var a = TestData.Item("tab");
        var b = TestData.Item("app");
        void Observe(string text, bool stillMatched, params ResultItem[] picks)
        {
            session.Begin(text, SearchScope.All, false);
            session.Observe(text, [ResultItem.Header("section"), .. picks], [.. picks], picks[0].Id, null, _ => stillMatched);
        }
        Observe("c", true, a);
        Observe("co", true, b, a);
        Observe("cop", true, a, TestData.Item("other"), TestData.Item("another"), b);
        Observe("copi", true, b);
        Observe("copi", false, a);
        Observe("copilot", false, a);
        var pick = session.Pick("copilot", SearchScope.All, a, 1, 1);
        Assert.Equal(4, pick.TopAt);
        Assert.Equal(new PickEvidence(1, new(1, 1, 1, 0), new(0, 0, 0, 1)), pick.Evidence);
        Observe("c", false, b);
        Assert.Equal(default, session.Pick("c", SearchScope.All, b, 1, 1).Evidence!.Edits);
        Assert.Equal(TopHold.None, session.Begin("ch", SearchScope.Apps, false));
    }

    [Fact]
    public void Comparison_reuses_one_provider_call_preserves_the_live_order_and_matches_learning_off()
    {
        using var dir = new TempDir();
        using var settings = TestData.Settings(dir);
        using var usage = TestData.Usage(dir);
        usage.Load();
        for (int i = 0; i < 5; i++)
            usage.Record(new Pick("app:B", null, ResultKind.App, null), new PickContext("ch", SearchScope.All, 2, 2));
        var session = new RankingSession();
        int calls = 0;
        var apps = new FakeProvider(ResultKind.App, _ =>
        {
            calls++;
            return [TestData.Hit("Character Map", MatchQuality.Strong, 900, id: "app:A"),
                TestData.Hit("Chrome", MatchQuality.WordStart, 850, id: "app:B")];
        });
        var engine = new SearchEngine([apps], usage, TestData.Aliases(settings), settings);
        var query = Query.Parse("ch");
        var wm = TestData.Snapshot();
        var before = engine.Search(query, wm);
        settings.Current.Search.RankingDiagnostics = true;
        var live = engine.Search(query, wm, session: session);
        Assert.Equal(2, calls);
        Assert.Equal(before.Select(r => r.Id), live.Select(r => r.Id));
        var winner = live.First(NumberedResults.IsPick);
        Assert.Equal("app:B", winner.Id);
        var pick = session.Pick("ch", SearchScope.All, winner, 1, engine.LastCandidates);
        Assert.Equal(2, pick.Candidates);
        Assert.Equal(2, pick.Evidence?.LegacyRank);
        Assert.Equal(new TopHold("app:A", true), session.Begin("ch", SearchScope.All, true));
        settings.Current.Search.LearnFromPicks = false;
        var old = engine.Search(query, wm, session: session);
        Assert.Equal("app:A", old.First(NumberedResults.IsPick).Id);
        Assert.Null(session.Pick("ch", SearchScope.All, winner, 1, 2).Evidence);
        settings.Current.Search.LearnFromPicks = true;
        usage.Pin("ch", "app:B", ResultKind.App);
        engine.Search(query, wm, session: session);
        Assert.Equal(1, session.Pick("ch", SearchScope.All, winner, 1, 2).Evidence?.LegacyRank);
        settings.Current.Search.RankingDiagnostics = false;
        engine.Search(query, wm, session: session);
        Assert.Null(session.Pick("ch", SearchScope.All, winner, 1, 2).Evidence);
    }

    [Fact]
    public async Task Only_successful_eligible_picks_reach_storage()
    {
        using var dir = new TempDir();
        using var usage = TestData.Usage(dir);
        usage.Load();
        usage.Diagnostics = () => true;
        var actions = new Actions(new GlazeClient(), usage, new WindowIdentity());
        var item = TestData.Item("test app", "app:test");
        var evidence = new PickEvidence(0, new(1, 2, 3, 4), new(5, 6, 7, 8));
        var pick = new PickContext("secret", SearchScope.All, 1, 7, 3, 2, evidence);
        await actions.Run(item, new ResultAction("Open", "", () => throw new OperationCanceledException()), TestData.Snapshot(), pick);
        usage.Record(new Pick("app:test", null, ResultKind.App, null), pick with { Scope = SearchScope.Clipboard });
        Assert.Empty(usage.ReadPicks());
        usage.Record(new Pick("app:test", null, ResultKind.App, null), pick);
        var saved = Assert.Single(usage.ReadPicks());
        Assert.Equal("", saved.Query);
        Assert.Equal(evidence, saved.Evidence);
    }

    [Fact]
    public void Version_one_log_migrates_without_inventing_comparisons()
    {
        using var dir = new TempDir();
        var path = dir.File("ranking.db");
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE picks(id INTEGER PRIMARY KEY, ts, query, item, kind, rank, candidates, prev_item, prev_gap_s,
                                   hour, weekday, query_len, top_at, top_changes, learning);
                INSERT INTO picks VALUES (1, 1000000000000000, 'old', 4, 1, 2, 9, NULL, NULL, 1, 2, 3, NULL, 0, 1);
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }
        using var ranking = new RankingDb(path);
        ranking.Open();
        var old = Assert.Single(ranking.ReadPicks());
        Assert.Equal(2, old.Rank);
        Assert.Null(old.Evidence);
    }

    [Fact]
    public void Header_links_and_capped_results_distinguish_hidden_from_gone()
    {
        using var dir = new TempDir();
        using var settings = TestData.Settings(dir);
        settings.Current.Search.RankingDiagnostics = true;
        settings.Current.Search.SectionSizes.Apps = 1;
        using var usage = TestData.Usage(dir);
        usage.Load();
        var session = new RankingSession();
        bool initial = true;
        var apps = new FakeProvider(ResultKind.App, _ => initial
            ? [TestData.Hit("Alpha", id: "a")]
            : [TestData.Hit("Alpha", id: "a"), TestData.Hit("Bravo", score: 900, id: "b"),
                TestData.Hit("Charlie", score: 800, id: "c")]);
        var engine = new SearchEngine([apps], usage, TestData.Aliases(settings), settings);
        engine.Search(Query.Parse("x"), TestData.Snapshot(), session: session);
        initial = false;
        var rows = engine.Search(Query.Parse("xy"), TestData.Snapshot(), session: session);
        Assert.DoesNotContain(rows, r => r.Id == "a");
        var pick = session.Pick("xy", SearchScope.All, rows.First(NumberedResults.IsPick), 1, engine.LastCandidates);
        Assert.Equal(new LeaderLoss(0, 0, 1, 0), pick.Evidence!.Edits);
        Assert.Equal(3, pick.Candidates);
        engine.Search(Query.Parse("xy"), TestData.Snapshot(), SearchScope.Env, session: session);
        Assert.Null(session.Pick("xy", SearchScope.All, rows.First(NumberedResults.IsPick), 1, 3).Evidence);
    }

    [Fact]
    public void Explicit_sort_wins_over_history_in_both_orders()
    {
        using var dir = new TempDir();
        using var settings = TestData.Settings(dir);
        settings.Current.Search.RankingDiagnostics = true;
        using var usage = TestData.Usage(dir);
        usage.Load();
        usage.Pin("doc", "second", ResultKind.File);
        var files = new FakeProvider(ResultKind.File,
            TestData.Hit("Doc B", score: 999, id: "second") with { SortedAt = 1 },
            TestData.Hit("Doc A", score: 1, id: "first") with { SortedAt = 0 });
        var session = new RankingSession();
        var engine = new SearchEngine([files], usage, TestData.Aliases(settings), settings);
        var rows = engine.Search(Query.Parse("doc"), TestData.Snapshot(), SearchScope.Files, session: session);
        Assert.Equal("first", rows[0].Id);
        Assert.Equal(2, session.Pick("doc", SearchScope.Files, rows[1], 2, 2).Evidence?.LegacyRank);
    }

    [Fact]
    public void F1_finds_the_statistics_page() =>
        Assert.Contains(HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, "ranking statistics", null),
            row => row.Id == HelpSearch.RowPrefix + "settings.statistics");

    [Theory]
    [InlineData("ranking statistics")]
    [InlineData("ranking report")]
    [InlineData("search stats")]
    public void Search_opens_the_report_without_toggling_diagnostics(string name) =>
        Assert.Equal("RefreshStatistics", SettingLinks.Find(name)?.Control);
}
