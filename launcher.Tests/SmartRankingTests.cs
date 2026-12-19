namespace GlazeLauncher.Tests;

/// <summary>The learned order (<see cref="UsageStore"/>, <see cref="Ranking"/>, the engine's boost, latch, pins and
/// <see cref="TopHold"/>), its storage in ranking.db, the pick log and the report. A fake clock, no sleeps.</summary>
public sealed class SmartRankingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private DateTime _now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly UsageStore _usage;
    private readonly AliasBook _aliases;
    private readonly List<UsageStore> _stores = [];

    public SmartRankingTests()
    {
        _usage = Store();
        _aliases = TestData.Aliases(TestData.Settings(_dir));
    }

    public void Dispose()
    {
        foreach (var store in _stores) store.Dispose();
        _dir.Dispose();
    }

    /// <summary>A store on the test folder's files (disposed at the end, so its database closes).</summary>
    private UsageStore Store(string name = "usage.json")
    {
        var store = new UsageStore(_dir.File(name), clock: () => _now) { Diagnostics = () => true };
        _stores.Add(store);
        return store;
    }

    private SearchEngine Engine(params ISearchProvider[] providers) => new(providers, _usage, _aliases);

    private SearchEngine Engine(SettingsStore settings, params ISearchProvider[] providers) => new(providers, _usage, _aliases, settings);

    private static string[] Titles(IEnumerable<ResultItem> rows) => rows.Where(r => !r.IsHeader).Select(r => r.Title).ToArray();

    private static ProviderResult Hit(string title, string key, MatchQuality quality = MatchQuality.Strong, double score = 900) =>
        new(TestData.Item(title, key), new TextMatch(quality, score));

    /// <summary>A pick of an app shown at <paramref name="rank"/> for <paramref name="query"/>.</summary>
    private void Pick(string key, string query, int rank = 2, string? workspace = "11", ResultKind kind = ResultKind.App,
        SearchScope scope = SearchScope.All, UsageStore? store = null) =>
        (store ?? _usage).Record(new Pick(key, null, kind, workspace), new PickContext(query, scope, rank, 10));

    // ------------------------------------------------------------ the numbers

    [Fact]
    public void Scores_halve_by_the_kind_half_life()
    {
        _usage.Record(new Pick("app:a", null, ResultKind.App, null), null);
        _usage.Record(new Pick("path:C:\\f.txt", null, ResultKind.File, null), null);
        _usage.Record(new Pick("win:x|Title", "win:x", ResultKind.Window, null), null);

        _now += TimeSpan.FromDays(2);
        Assert.Equal(0.5, _usage.Global("win:x|Title"), 3);
        Assert.Equal(Math.Pow(0.5, 2.0 / 14), _usage.Global("win:x"), 3);   // the group fades like a file
        _now += TimeSpan.FromDays(12);
        Assert.Equal(0.5, _usage.Global("path:C:\\f.txt"), 3);
        _now += TimeSpan.FromDays(16);
        Assert.Equal(0.5, _usage.Global("app:a"), 3);
    }

    [Theory]
    [InlineData("ch", "ch", 1.0)]
    [InlineData("ch", "chrome", 0.5773)]   // √(2/6)
    [InlineData("chr", "ch", 0.5)]
    [InlineData("ch", "xch", 0.0)]
    [InlineData("ch", "cx", 0.0)]
    [InlineData("", "ch", 0.0)]
    public void A_stored_text_counts_by_how_it_relates_to_the_typed_one(string typed, string stored, double weight) =>
        Assert.Equal(weight, Ranking.QueryWeightFor(typed, stored), 3);

    [Fact]
    public void Queries_are_kept_lower_case_trimmed_and_short()
    {
        Assert.Equal("chrome devto", Ranking.QueryKey("  Chrome DevTools  "));
        Assert.Equal("", Ranking.QueryKey(null));
    }

    [Fact]
    public void A_pick_shown_first_counts_one_and_a_lower_one_more()
    {
        Pick("app:first", "a", rank: 1);
        Pick("app:lower", "a", rank: 3);
        Pick("app:unknown", "a", rank: 0);

        Assert.Equal(Ranking.TopCredit, _usage.Global("app:first"), 6);
        Assert.Equal(Ranking.LowerCredit, _usage.Global("app:lower"), 6);
        Assert.Equal(Ranking.TopCredit, _usage.Global("app:unknown"), 6);
    }

    // ------------------------------------------------------------ query → choice

    [Fact]
    public void What_was_picked_for_a_text_comes_first_for_it_and_its_neighbours()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, Hit("Chrome", "app:chrome"), Hit("Character Map", "app:charmap")));
        Assert.Equal(["Character Map", "Chrome"], Titles(engine.Search(Query.Parse("ch"), TestData.Snapshot(), SearchScope.Apps)));

        // The same use for both items, so only the typed text tells them apart.
        Pick("app:chrome", "ch");
        Pick("app:charmap", "zz");

        foreach (var text in new[] { "ch", "c", "chr" })
            Assert.Equal("Chrome", Titles(engine.Search(Query.Parse(text), TestData.Snapshot(), SearchScope.Apps))[0]);
        Assert.Equal("Character Map", Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps))[0]);
    }

    [Fact]
    public void Usage_never_beats_a_better_tier_until_the_latch()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, Hit("Character Map", "app:charmap"),
            Hit("Google Chrome", "app:chrome", MatchQuality.WordStart, 850)));
        string Top(string text) => Titles(engine.Search(Query.Parse(text), TestData.Snapshot()))[0];

        Pick("app:chrome", "ch");
        Pick("app:chrome", "ch");
        Assert.Equal("Character Map", Top("ch"));

        Pick("app:chrome", "ch");   // the third pick for exactly "ch"
        Assert.Equal("Google Chrome", Top("ch"));
        Assert.Equal("Character Map", Top("c"));
        Assert.Equal("Character Map", Top("chr"));
    }

    [Fact]
    public void The_latch_goes_to_the_strongest_pair_and_fades()
    {
        for (int i = 0; i < 3; i++) Pick("app:a", "x");
        Assert.Equal(_usage.HashOf("app:a"), _usage.ForQuery("x", true).Latched);

        _now += TimeSpan.FromDays(14);
        for (int i = 0; i < 4; i++) Pick("app:b", "x");
        Assert.Equal(_usage.HashOf("app:b"), _usage.ForQuery("x", true).Latched);

        _now += TimeSpan.FromDays(120);
        Assert.Null(_usage.ForQuery("x", true).Latched);
        Assert.Null(_usage.ForQuery("x", false).Latched);   // not learning: no latch
    }

    [Fact]
    public void The_boost_is_capped_inside_a_tier()
    {
        // Many texts starting with "x" lift Beta a lot; never more than the cap.
        for (int n = 1; n <= 9; n++)
            for (int i = 0; i < 2; i++) Pick("app:beta", "x" + n);
        var view = _usage.ForQuery("x", true);
        Assert.Equal(Ranking.MaxBoost, _usage.Boost("app:beta", null, ResultKind.App, "11", view, _usage.HashOf("app:beta"), true), 6);

        string Top(double betaScore) => Titles(Engine(new FakeProvider(ResultKind.App, Hit("Alpha", "app:alpha", score: 1000),
            Hit("Beta", "app:beta", score: betaScore))).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps))[0];
        Assert.Equal("Alpha", Top(969));   // 31 points of match behind
        Assert.Equal("Beta", Top(971));    // 29 behind
    }

    [Fact]
    public void Each_kind_is_measured_against_its_own_typical_use()
    {
        for (int t = 0; t < 20; t++)
            for (int i = 0; i < 10; i++) _usage.Record(new Pick($"tab:edge|https://site{t}.example/", null, ResultKind.Tab, null), null);
        _usage.Record(new Pick("app:rare", null, ResultKind.App, null), null);

        double tab = _usage.Boost("tab:edge|https://site0.example/", null, ResultKind.Tab, null, QueryView.Empty, 0, true);
        double app = _usage.Boost("app:rare", null, ResultKind.App, null, QueryView.Empty, 0, true);

        Assert.Equal(10, _usage.Typical(ResultKind.Tab), 6);
        Assert.Equal(1, _usage.Typical(ResultKind.App), 6);
        Assert.Equal(app, tab, 6);
        Assert.Equal(Ranking.ItemWeight / 2, tab, 6);
    }

    [Fact]
    public void A_short_lived_item_gets_half_its_group_score()
    {
        _usage.Record(new Pick("tab:edge|https://a.example/1", "site:edge|a.example", ResultKind.Tab, null), null);

        double other = _usage.Boost("tab:edge|https://a.example/2", "site:edge|a.example", ResultKind.Tab, null, QueryView.Empty, 0, true);
        double elsewhere = _usage.Boost("tab:edge|https://b.example/", "site:edge|b.example", ResultKind.Tab, null, QueryView.Empty, 0, true);

        Assert.True(other > 0);
        Assert.Equal(0, elsewhere);
    }

    [Fact]
    public void Tab_keys_isolate_profiles_and_routes_and_share_only_the_site()
    {
        var page = Ranking.ProfileTabKeys("MSEdge", "Default", "https://dev.example.com/x#top", "T");
        var other = Ranking.ProfileTabKeys("msedge", "Default", "dev.example.com/x#more", "T");
        Assert.Equal(page, Ranking.ProfileTabKeys("msedge", "Default", "dev.example.com/x#top", "New title"));
        Assert.NotEqual(page.Item, other.Item);
        Assert.Equal(page.Group, other.Group);
        Assert.NotEqual(page.Group, Ranking.ProfileTabKeys("msedge", "Work", "dev.example.com/x#top", "T").Group);
        Assert.DoesNotContain("example", page.Item);
        Assert.DoesNotContain("example", page.Group);
        Assert.DoesNotContain("Title", Ranking.ProfileTabKeys("chrome", "Work", null, "Title").Item);
    }

    // ------------------------------------------------------------ learning off

    [Fact]
    public void Learning_off_uses_the_older_boost_and_learns_no_text()
    {
        var off = TestData.Settings(_dir, """{"search":{"learnFromPicks":false}}""");
        _usage.Learning = () => false;
        Pick("app:alpha", "x", rank: 3);

        Assert.Equal(1, _usage.Global("app:alpha"), 6);          // no extra credit for the rank
        Assert.Equal(0, _usage.LearnedCounts.Pairs);
        var providers = new FakeProvider(ResultKind.App, Hit("Alpha", "app:alpha", score: 500), Hit("Beta", "app:beta", score: 511));
        // min(4·1, 12) + min(8·1, 24) = 12 lifts Alpha over an 11-point lead; the learned boost (12·½ + 6·½ = 9) doesn't.
        Assert.Equal("Alpha", Titles(Engine(off, providers).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps))[0]);
        Assert.Equal("Beta", Titles(Engine(providers).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps))[0]);
    }

    // ------------------------------------------------------------ pins and forgetting

    [Fact]
    public void A_pin_puts_one_item_first_for_exactly_its_text_until_unpinned()
    {
        var off = TestData.Settings(_dir, """{"search":{"learnFromPicks":false}}""");
        var providers = new FakeProvider(ResultKind.App, Hit("Alpha", "app:alpha"), Hit("Beta", "app:beta", MatchQuality.Substring, 500),
            Hit("Gamma", "app:gamma", MatchQuality.Subsequence, 100));
        string Top(string text, SettingsStore? settings = null) =>
            Titles((settings is null ? Engine(providers) : Engine(settings, providers)).Search(Query.Parse(text), TestData.Snapshot()))[0];

        for (int i = 0; i < 3; i++) Pick("app:gamma", "x");   // latched
        _usage.Pin("x", "app:beta", ResultKind.App);
        Assert.Equal("Beta", Top("x"));
        Assert.Equal("Beta", Top("X", off));                   // a pin works without learning
        Assert.Equal("Alpha", Top("xy"));
        Assert.True(_usage.IsPinned("x", "app:beta"));

        _usage.Pin("x", "app:alpha", ResultKind.App);
        Assert.False(_usage.IsPinned("x", "app:beta"));
        _usage.Unpin("x", "app:alpha");
        Assert.Equal("Gamma", Top("x"));                       // the latch again
    }

    [Fact]
    public void Forgetting_for_a_text_drops_every_pair_that_lifts_it_there()
    {
        Pick("app:chrome", "chr");
        Pick("app:chrome", "ch");
        Pick("app:chrome", "zz");

        Assert.True(_usage.HasQueryMemory("ch", "app:chrome"));
        _usage.ForgetForQuery("ch", "app:chrome");

        Assert.False(_usage.HasQueryMemory("ch", "app:chrome"));
        Assert.False(_usage.HasQueryMemory("chr", "app:chrome"));
        Assert.True(_usage.HasQueryMemory("zz", "app:chrome"));
        Assert.True(_usage.Global("app:chrome") > 0);
    }

    [Fact]
    public void Forgetting_usage_drops_the_item_its_workspace_rows_and_pairs()
    {
        Pick("app:chrome", "ch", workspace: "12");
        _usage.Pin("x", "app:chrome", ResultKind.App);

        _usage.ForgetUsage("app:chrome", null);

        Assert.Equal(0, _usage.Global("app:chrome"));
        Assert.Equal(0, _usage.ForWorkspace("12", "app:chrome"));
        Assert.False(_usage.HasUsage("app:chrome"));
        Assert.False(_usage.IsPinned("x", "app:chrome"));
    }

    [Fact]
    public void Reset_forgets_pairs_and_pins_but_keeps_frecency()
    {
        Pick("app:a", "a");
        _usage.Pin("b", "app:b", ResultKind.App);

        _usage.ResetLearned();

        Assert.Equal((0, 0), _usage.LearnedCounts);
        Assert.True(_usage.Global("app:a") > 0);
    }

    [Fact]
    public void Explanations_say_why()
    {
        Assert.Null(_usage.Explain("app:a", null, "ch", true));
        Pick("app:a", "ch");
        Pick("app:a", "ch");
        Assert.Equal("Picked 2× for 'ch' · last just now", _usage.Explain("app:a", null, "ch", true));
        _now += TimeSpan.FromHours(3);
        Assert.Equal("Picked 2× for 'ch' · last 3 h ago", _usage.Explain("app:a", null, "ch", true));
        Assert.Equal("Picked 2× for 'ch' · last 3 h ago", _usage.Explain("app:a", null, "c", true));   // a related text
        Assert.Equal("Opened 2× · last 3 h ago", _usage.Explain("app:a", null, "ch", false));
        Pick("app:a", "ch");
        Assert.Equal("First for 'ch': picked 3× · last just now", _usage.Explain("app:a", null, "ch", true));
        _usage.Pin("ch", "app:a", ResultKind.App);
        Assert.Equal("Pinned first for 'ch'", _usage.Explain("app:a", null, "ch", true));
        _usage.Record(new Pick("win:x|T", "win:x", ResultKind.Window, null), null);
        Assert.Equal("Its app or site opened 1× · last just now", _usage.Explain("win:x|Other", "win:x", "", true));
    }

    [Fact]
    public void Ctrl_K_has_a_ranking_submenu_that_pins_and_forgets()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, Hit("Alpha", "app:alpha")));
        var item = engine.Search(Query.Parse("al"), TestData.Snapshot(), SearchScope.Apps).Single();
        var context = new ActionContext(TestData.Snapshot(), null) { Query = "al" };

        var menu = engine.ActionsFor(item, context).Single(a => a.Title == RankingActions.Title);
        Assert.Equal(["Not learned yet: picking it teaches the launcher", "Pin first for 'al'"], menu.Children!().Select(a => a.Title));
        menu.Children!().Single(a => a.Title.StartsWith("Pin")).Run!();
        Assert.True(_usage.IsPinned("al", "app:alpha"));

        var again = engine.ActionsFor(item, context).Single(a => a.Title == RankingActions.Title);
        Assert.Equal("Pinned first for 'al'", again.Detail);
        Assert.Equal(["Pinned first for 'al'", "Unpin for 'al'", "Forget for 'al'", "Forget usage"], again.Children!().Select(a => a.Title));
        Assert.All(again.Children!().Skip(1), a => Assert.True(a.Flags.HasFlag(ActionFlags.KeepOpen | ActionFlags.NoUsage)));
        Assert.Equal("al", again.Children!()[1].ThenQuery);

        var clip = new ResultItem { Id = "c", Title = "c", UsageKey = "clip:1", Kind = ResultKind.Clipboard, Actions = _ => [] };
        Assert.DoesNotContain(engine.ActionsFor(clip, context), a => a.Title == RankingActions.Title);
    }

    // ------------------------------------------------------------ stability

    [Theory]
    [InlineData(false, 0, 0, true, 100, 103, true)]    // within 3 points: kept
    [InlineData(false, 0, 0, true, 100, 103.5, false)]
    [InlineData(false, 0, 0, false, 100, 50, false)]   // a better tier or group wins
    [InlineData(true, 0, 0, false, 100, 500, true)]    // after the arrows: kept
    [InlineData(true, 0, 1, true, 100, 100, false)]    // a latch takes it
    public void The_top_stays_unless_clearly_beaten(bool hard, int heldLead, int challengerLead, bool sameGroup, double held,
        double challenger, bool kept) =>
        Assert.Equal(kept, TopHold.Keeps(hard, heldLead, challengerLead, sameGroup, held, challenger));

    [Fact]
    public void The_window_holds_the_top_while_typing_on_or_refreshing()
    {
        Assert.Equal(new TopHold("a"), TopHold.For(false, false, "a", "c", "ch", true));
        Assert.Equal(TopHold.None, TopHold.For(false, false, "a", "ch", "c", true));      // deleting
        Assert.Equal(TopHold.None, TopHold.For(false, false, "a", "ch", "ch", false));    // another scope
        Assert.Equal(TopHold.None, TopHold.For(false, false, "a", "", "c", true));         // from the home screen
        Assert.Equal(new TopHold("a"), TopHold.For(true, false, "a", "ch", "ch", true));
        Assert.Equal(new TopHold("a", true), TopHold.For(true, true, "a", "ch", "ch", true));
    }

    [Fact]
    public void A_held_top_stays_first_in_a_scope_and_as_the_top_hit()
    {
        ISearchProvider[] Providers(double alpha, MatchQuality alphaTier = MatchQuality.Strong) =>
        [
            new FakeProvider(ResultKind.App, Hit("Alpha", "app:alpha", alphaTier, alpha)),
            new FakeProvider(ResultKind.Command, Hit("Beta", "cmd:beta", score: 500)),
            new FakeProvider(ResultKind.Command, Hit("Gamma", "cmd:gamma", score: 400)),
        ];
        string Top(double alpha, TopHold hold, SearchScope scope = SearchScope.All, MatchQuality tier = MatchQuality.Strong)
        {
            var engine = Engine(Providers(alpha, tier));
            var rows = engine.Search(Query.Parse("x"), TestData.Snapshot(), scope, hold);
            Assert.Equal(Titles(rows)[0], rows.First(r => r.Id == engine.LastTopId).Title);
            return Titles(rows)[0];
        }

        Assert.Equal("Alpha", Top(503, TopHold.None));
        Assert.Equal("Beta", Top(503, new TopHold("cmd:beta")));
        Assert.Equal("Alpha", Top(504, new TopHold("cmd:beta")));
        Assert.Equal("Alpha", Top(100, new TopHold("cmd:beta"), tier: MatchQuality.Exact));
        Assert.Equal("Beta", Top(100, new TopHold("cmd:beta", true), tier: MatchQuality.Exact));
        Assert.Equal("Gamma", Top(500, new TopHold("cmd:gamma", true), SearchScope.All));
        Assert.Equal(["Gamma", "Beta"], Titles(Engine(Providers(1)).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Commands,
            new TopHold("cmd:gamma", true))));
    }

    [Fact]
    public void Equal_scores_go_to_the_more_used_then_alphabetically()
    {
        // Beta's boost is in its score; Alpha's match is that much higher, so only the usage tells them apart.
        Pick("app:beta", "zz");
        double boost = _usage.Boost("app:beta", null, ResultKind.App, "11", QueryView.Empty, 0, true);
        var engine = Engine(new FakeProvider(ResultKind.App, Hit("Alpha", "app:alpha", score: 500 + boost), Hit("Beta", "app:beta", score: 500)));

        Assert.Equal(["Beta", "Alpha"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps)));
    }

    // ------------------------------------------------------------ storage and migration

    [Fact]
    public void Usage_json_is_imported_once_and_left_as_it_was()
    {
        var json = _dir.File("usage.json");
        string At(double days) => _now.AddDays(-days).ToString("O");
        File.WriteAllText(json, $$$"""
            {"app:kept":{"Score":3,"Last":"{{{At(1)}}}"},"ws:11|app:kept":{"Score":2,"Last":"{{{At(1)}}}"},
             "win:chrome":{"Score":2,"Last":"{{{At(0)}}}"},"path:C:\\old.txt":{"Score":1,"Last":"{{{At(120)}}}"}}
            """);
        var before = File.ReadAllBytes(json);
        var usage = Store();
        usage.Load();

        Assert.Equal(3, usage.Count);
        Assert.Equal(3 * Math.Pow(0.5, 1 / 30.0), usage.Global("app:kept"), 6);
        Assert.Equal(2 * Math.Pow(0.5, 1 / 30.0), usage.ForWorkspace("11", "app:kept"), 6);
        Assert.Equal(2, usage.Global("win:chrome"), 6);
        Assert.Equal("Opened 3× · last yesterday", usage.Explain("app:kept", null, "", true));
        Assert.Equal(before, File.ReadAllBytes(json));

        // Not imported again; what the database has stays.
        File.WriteAllText(json, $$$"""{"app:new":{"Score":5,"Last":"{{{At(0)}}}"}}""");
        var again = Store();
        again.Load();
        Assert.Equal(0, again.Global("app:new"));
        Assert.True(again.Global("app:kept") > 0);

        // Scores that faded are dropped at start.
        _now += TimeSpan.FromDays(400);
        var later = Store();
        later.Load();
        Assert.Equal(0, later.Count);
    }

    [Fact]
    public void Scores_pairs_and_pins_come_back_after_a_restart()
    {
        var usage = Store();
        usage.Load();
        for (int i = 0; i < 3; i++) Pick("app:a", "ch", store: usage);
        usage.Pin("x", "app:b", ResultKind.App);
        usage.Save();

        var restarted = Store();
        restarted.Load();

        Assert.Equal(usage.HashOf("app:a"), restarted.HashOf("app:a"));
        Assert.Equal(restarted.HashOf("app:a"), restarted.ForQuery("ch", true).Latched);
        Assert.True(restarted.IsPinned("x", "app:b"));
        Assert.Equal(usage.Global("app:a"), restarted.Global("app:a"), 6);

        restarted.ResetLearned();
        restarted.Save();
        var reset = Store();
        reset.Load();
        Assert.Equal((0, 0), reset.LearnedCounts);
    }

    // ------------------------------------------------------------ the pair index and the cap

    /// <summary>What <see cref="UsageStore.ForQuery"/> gave when it scanned every pair: the reference the index must match
    /// exactly (the same weights, added in the same order, the same latch and pin).</summary>
    private static (Dictionary<long, double>? Weights, long? Latched, long? Pinned) Scan(UsageStore usage, string text, bool learn, DateTime now)
    {
        var t = Ranking.QueryKey(text);
        Dictionary<long, double>? scores = null;
        long? latched = null, pinned = null;
        double latchScore = 0;
        if (t.Length == 0) return (null, null, null);
        foreach (var pair in usage.PairSnapshot())
        {
            double w = Ranking.QueryWeightFor(t, pair.Query);
            if (w == 0) continue;
            bool exact = pair.Query.Length == t.Length;
            if (exact && pair.Pinned) pinned = pair.Item;
            if (!learn) continue;
            double s = Ranking.Decayed(pair.Score, pair.Last, now, Ranking.QueryHalfLifeDays);
            scores ??= [];
            scores[pair.Item] = scores.GetValueOrDefault(pair.Item) + w * s;
            if (exact && pair.Picks >= Ranking.LatchPicks && s >= Ranking.LatchMinScore && s > latchScore)
                (latched, latchScore) = (pair.Item, s);
        }
        return (scores, latched, pinned);
    }

    private void AssertSameAsScan(UsageStore usage, IEnumerable<string> texts)
    {
        foreach (var text in texts)
            foreach (bool learn in new[] { true, false })
            {
                var (weights, latched, pinned) = Scan(usage, text, learn, _now);
                var view = usage.ForQuery(text, learn);
                Assert.Equal((latched, pinned), (view.Latched, view.Pinned));
                Assert.Equal(weights is null && pinned is null, view.IsEmpty);
                if (weights is null) Assert.Null(view.Weights);
                else Assert.Equal(weights.OrderBy(w => w.Key), view.Weights!.OrderBy(w => w.Key));   // exactly, not within a tolerance
            }
    }

    [Fact]
    public void The_pair_index_gives_what_a_scan_of_every_pair_gives()
    {
        var random = new Random(5);
        string[] words = ["chrome", "char", "code", "copilot", "teams", "terminal", "tfs base", "mail", "m", "c", "co", "te", "ch r"];
        string Text() { var w = words[random.Next(words.Length)]; return w[..random.Next(1, w.Length + 1)]; }
        var start = _now;
        for (int i = 0; i < 3_000; i++)
        {
            _now = start - TimeSpan.FromHours(random.NextDouble() * 24 * 40);
            var key = $"app:{random.Next(150)}";
            int repeats = random.Next(8) == 0 ? 3 : 1;
            for (int r = 0; r < repeats; r++) Pick(key, Text(), rank: 1 + random.Next(4));
            if (random.Next(60) == 0) _usage.Pin(Text(), key, ResultKind.App);
        }
        _now = start;
        var texts = words.Concat(words.Select(w => w[..1])).Concat(["x", "chrome extra", "  CH  ", ""]).Distinct().ToList();
        AssertSameAsScan(_usage, texts);

        // After changes the index is built again: a new pair, a pin moved, a pin removed, a forget, a reset.
        Pick("app:new", "chrome");
        _usage.Pin("co", "app:7", ResultKind.App);
        _usage.Pin("co", "app:8", ResultKind.App);
        _usage.Unpin("c", "app:3");
        _usage.ForgetForQuery("te", "app:1");
        _usage.ForgetUsage("app:2", null);
        AssertSameAsScan(_usage, texts);
        _usage.ResetLearned();
        AssertSameAsScan(_usage, texts);
        Assert.True(_usage.ForQuery("chrome", true).IsEmpty);
    }

    [Fact]
    public void Past_the_cap_the_weakest_pairs_go_and_pins_stay()
    {
        var usage = Store();
        usage.Load();
        var start = _now;
        int total = Ranking.MaxPairs + 200;
        // Pair i was picked i minutes before the newest: the oldest (weakest) are the first to go.
        for (int i = 0; i < total; i++)
        {
            _now = start - TimeSpan.FromMinutes(total - i);
            Pick($"app:{i}", $"q{i}", rank: 1, store: usage);
        }
        _now = start;
        usage.Pin("q0", "app:0", ResultKind.App);   // the weakest pair, but pinned
        usage.Save();
        Assert.Equal(Ranking.MaxPairs, usage.LearnedCounts.Pairs);

        var restarted = Store();
        restarted.Load();
        Assert.Equal((Ranking.MaxPairs, 1), restarted.LearnedCounts);
        Assert.True(restarted.IsPinned("q0", "app:0"));
        Assert.False(restarted.HasQueryMemory("q1", "app:1"));                    // the weakest went
        Assert.False(restarted.HasQueryMemory($"q{total - Ranking.MaxPairs}", $"app:{total - Ranking.MaxPairs}"));
        Assert.True(restarted.HasQueryMemory($"q{total - Ranking.MaxPairs + 1}", $"app:{total - Ranking.MaxPairs + 1}"));
        Assert.True(restarted.HasQueryMemory($"q{total - 1}", $"app:{total - 1}"));
    }
    [Fact]
    public void Saving_and_closing_fold_the_log_back_into_ranking_db()
    {
        var usage = Store();
        usage.Load();
        var wal = usage.DatabasePath + "-wal";
        long WalBytes() => File.Exists(wal) ? new FileInfo(wal).Length : 0;
        for (int i = 0; i < 200; i++) Pick($"app:{i}", $"q{i}", store: usage);
        usage.ReadPicks();                        // writes what's pending, without a checkpoint
        Assert.True(WalBytes() > 0);
        usage.Save();                             // on quit
        Assert.Equal(0, WalBytes());

        Pick("app:x", "x", store: usage);
        usage.ReadPicks();
        Assert.True(WalBytes() > 0);
        usage.Dispose();
        Assert.Equal(0, WalBytes());
        var restarted = Store();
        restarted.Load();
        Assert.True(restarted.HasQueryMemory("x", "app:x"));
        Assert.Equal(201, restarted.LearnedCounts.Pairs);
    }
    // ------------------------------------------------------------ the pick log

    [Fact]
    public void Clipboard_calculator_and_env_picks_are_never_logged_or_learned()
    {
        Pick("clip:1", "pass", kind: ResultKind.Clipboard);
        Pick("calc", "12*7", kind: ResultKind.Calculation);
        Pick("env:PATH", "path", kind: ResultKind.Env);
        Pick("app:a", "secret", scope: SearchScope.Clipboard);
        Pick("", "x");
        _usage.Record("app:b", "11");   // no context: frecency only

        Assert.Empty(_usage.PendingPicks);
        Assert.Equal(0, _usage.LearnedCounts.Pairs);
        Assert.True(_usage.Global("clip:1") > 0);   // their frecency stays as before
    }

    [Fact]
    public void A_logged_pick_has_a_hashed_key_no_query_text_and_the_previous_pick()
    {
        _usage.Record(new Pick("app:first", null, ResultKind.App, null), new PickContext("abcdefghijklmnop", SearchScope.All, 3, 40, 2, 1));
        _now += TimeSpan.FromSeconds(90);
        _usage.Record(new Pick("app:second", null, ResultKind.App, null), new PickContext("", SearchScope.All, 1, 6));

        var (first, second) = (_usage.PendingPicks[0], _usage.PendingPicks[1]);
        Assert.Equal(("", 16, 3, 40, (int?)2, 1), (first.Query, first.QueryLength, first.Rank, first.Candidates, first.TopAt, first.TopChanges));
        Assert.Equal(_usage.HashOf("app:first"), first.Item);
        Assert.Null(first.PreviousItem);
        Assert.Equal(first.Item, second.PreviousItem);
        Assert.Equal(90, second.PreviousGapSeconds);
        Assert.True(first.Learning);
    }

    [Fact]
    public void The_log_keeps_90_days_and_at_most_50000_rows()
    {
        using var db = new RankingDb(_dir.File("log.db"));
        db.Open();
        PickRow Row(DateTime at) => new(at.Ticks, "q", 1, ResultKind.App, 1, 1, null, null, 12, 1, 1, null, 0, true);
        var changes = new RankingChanges();
        changes.Picks.Add(Row(_now.AddDays(-91)));
        for (int i = 0; i < Ranking.LogRows + 5; i++) changes.Picks.Add(Row(_now.AddSeconds(i)));
        db.Write(changes);

        db.PruneLog(_now);

        var rows = db.ReadPicks();
        Assert.Equal(Ranking.LogRows, rows.Count);
        Assert.Equal(_now.AddSeconds(5).Ticks, rows[0].Ticks);
    }

    [Fact]
    public void The_trace_tells_when_the_pick_became_first_and_how_often_the_top_changed()
    {
        var trace = new TypingTrace();
        trace.Add("", null);
        trace.Add("c", "a");
        trace.Add("ch", "b");
        trace.Add("ch", "b");
        trace.Add("chr", "b");
        Assert.Equal((2, 1), trace.For("chr", "b"));
        Assert.Equal((null, 1), trace.For("chr", "a"));

        trace.Add("chx", "c");   // a typo, then back
        trace.Add("ch", "b");
        trace.Add("chr", "b");
        Assert.Equal((2, 0), trace.For("chr", "b"));
    }

    [Fact]
    public void The_report_measures_top_1_rank_mrr_and_keystrokes()
    {
        PickRow Row(int rank, string query, int? topAt, bool learning = true) =>
            new(_now.Ticks, query, 1, ResultKind.App, rank, 5, null, null, 12, 1, query.Length, topAt, 1, learning);
        var rows = new[] { Row(1, "ch", 1), Row(2, "no", null), Row(1, "", null), Row(4, "abc", 3, false), Row(0, "x", null) };

        var m = RankingReport.Measure(rows)!;

        Assert.Equal(4, m.Picks);
        Assert.Equal(0.5, m.TopRate);
        Assert.Equal(2, m.MeanRank);
        Assert.Equal((1 + 0.5 + 1 + 0.25) / 4, m.Mrr, 6);
        Assert.Equal(2, m.MeanKeystrokes);
        Assert.Equal(1 / 3.0, m.NeverFirstRate, 6);
        var report = RankingReport.Build(rows, _now);
        Assert.Contains("Learning off", report);
        Assert.Contains("top-1", report);
        Assert.Null(RankingReport.Measure([]));
    }
}
