namespace GlazeLauncher.Tests;

/// <summary>How <see cref="SearchEngine"/> orders results, builds the All scope's sections, and fills the home screen.</summary>
public sealed class RankingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly UsageStore _usage;
    private readonly AliasBook _aliases;

    public RankingTests()
    {
        _usage = TestData.Usage(_dir);
        _aliases = TestData.Aliases(TestData.Settings(_dir));
    }

    public void Dispose() => _dir.Dispose();

    private SearchEngine Engine(params ISearchProvider[] providers) => new(providers, _usage, _aliases);

    private static string[] Titles(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToArray();

    // ---- the other strong match stays in reach while typing (roadmap R7) ----

    private static readonly WmWindow EdgeOn12 = TestData.Window("Microsoft Edge", "msedge", "12") with { Id = "edge-12" };
    private static readonly WmWindow EdgeOn11 = TestData.Window("Microsoft Edge", "msedge", "11") with { Id = "edge-11" };
    private static readonly WmWindow CopilotApp = TestData.Window("Copilot", "copilot", "12") with { Id = "copilot-12" };
    private const string ChatTab = "tab:edge-12:1.1";

    /// <summary>The spec's setup: the real tab provider with "Copilot - chat" on 12, a window provider at priority 24 with
    /// the desktop "Copilot" on 12, and the case's extra candidates.</summary>
    private (SearchEngine Engine, WmSnapshot Wm) CopilotCase(int extra)
    {
        var tabs = new List<BrowserTabSearchProvider.BrowserTab> { new(EdgeOn12, 4242, "1.1", "Copilot - chat", IsActive: true) };
        var windows = new List<WmWindow> { EdgeOn12, CopilotApp };
        var desktop = new List<(string Title, WmWindow Window)> { ("Copilot", CopilotApp) };
        var apps = new List<string>();
        if (extra == 2)
        {
            for (int i = 1; i <= 5; i++)
            {
                var notes = TestData.Window($"Notes - Copilot {i}", "notes", "11") with { Id = $"notes-{i}" };
                windows.Add(notes);
                desktop.Add((notes.Title, notes));
            }
            for (int i = 1; i <= 4; i++) apps.Add($"Tools for Copilot {i}");
        }
        if (extra == 3)
        {
            windows.Add(EdgeOn11);
            for (int i = 1; i <= 3; i++) tabs.Add(new(EdgeOn11, 4243, $"2.{i}", "Copilot", IsActive: i == 1));
        }
        var wm = TestData.Snapshot([.. windows]);
        var tabProvider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), TestData.Actions(_dir)) { Tabs = tabs };
        var windowProvider = new FakeProvider(ResultKind.Window, context => desktop.Select(d =>
            new ProviderResult(TestData.Item(d.Title, "win:" + d.Window.Id), context.Match(d.Title), d.Window)), priority: 24);
        var appProvider = new FakeProvider(ResultKind.App, context => apps.Select(a =>
            new ProviderResult(TestData.Item(a, "app:" + a), context.Match(a))), priority: 12);
        return (Engine(tabProvider, windowProvider, appProvider), wm);
    }

    private sealed record Step(string Text, string Top, string Second, List<ResultItem> Rows);

    /// <summary>Types <paramref name="word"/> one letter at a time from <paramref name="from"/> letters, carrying the top
    /// result (and the alternative) from one search to the next as the window does.</summary>
    private static List<Step> TypeOut(SearchEngine engine, WmSnapshot wm, string word, int from = 2)
    {
        var steps = new List<Step>();
        string? top = null, alternative = null;
        string previous = "";
        for (int n = from; n <= word.Length; n++)
        {
            var text = word[..n];
            var rows = engine.Search(Query.Parse(text), wm, SearchScope.All,
                TopHold.For(false, false, top, previous, text, sameScope: true, alternative));
            var selectable = rows.Where(r => !r.IsHeader && r.ScopeLink is null).ToList();
            steps.Add(new(text, selectable[0].Id, selectable.Count > 1 ? selectable[1].Id : "", rows));
            (top, alternative, previous) = (engine.LastTopId, engine.LastAlternativeId, text);
        }
        return steps;
    }

    private static bool IsTab(string id) => id.StartsWith("tab:", StringComparison.Ordinal);

    [Theory]
    [InlineData(1)]   // nothing else
    [InlineData(2)]   // five "Notes - Copilot N" windows and four "Tools for Copilot N" apps fill the earlier sections
    [InlineData(3)]   // three more tabs titled "Copilot" push the chat tab past the section's rows
    public void Typing_copilot_keeps_the_tab_and_the_desktop_app_in_the_first_two_rows(int extra)
    {
        var (engine, wm) = CopilotCase(extra);

        var steps = TypeOut(engine, wm, "copilot");

        // The winner is the ranking's own (pins, the latch and TopHold included); the other family's match is second.
        foreach (var step in steps)
        {
            Assert.True(IsTab(step.Top) != IsTab(step.Second), $"{step.Text}: {step.Top}, {step.Second}");
            Assert.True(step.Top == "win:copilot-12" || step.Second == "win:copilot-12", step.Text);
        }
        // Once the desktop app wins, the tab that won until then is the one kept second.
        for (int i = 1; i < steps.Count; i++)
            if (steps[i].Top != steps[i - 1].Top && IsTab(steps[i - 1].Top))
                Assert.Equal(steps[i - 1].Top, steps[i].Second);
        Assert.Equal("win:copilot-12", steps[^1].Top);
        Assert.Contains(steps, s => s.Top == ChatTab || extra == 3);
        // Moved up under one header when it wasn't already second (case 1 needs nothing); each row shown once.
        var rows = steps[^1].Rows;
        Assert.Equal(extra == 1 ? "Top hit" : "Top matches", rows[0].Title);
        Assert.True(rows[0].IsHeader);
        Assert.Equal(rows.Where(r => !r.IsHeader).Select(r => r.Id).Distinct().Count(), rows.Count(r => !r.IsHeader));
    }

    private static List<ResultItem> Selectable(List<ResultItem> rows) => rows.Where(r => !r.IsHeader && r.ScopeLink is null).ToList();

    [Fact]
    public void Typed_in_one_go_the_best_match_of_the_other_kind_is_second_and_the_memory_ends_with_a_fresh_search()
    {
        var (engine, wm) = CopilotCase(3);

        // Pasted whole: no history, so the best tab by the usual order (an exact "Copilot").
        var pasted = Selectable(engine.Search(Query.Parse("copilot"), wm));
        Assert.Equal("win:copilot-12", pasted[0].Id);
        Assert.StartsWith("tab:edge-11:", pasted[1].Id);

        // Typed: the chat tab that was winning stays second, also through a late refresh of the same text.
        var typed = TypeOut(engine, wm, "copilot");
        Assert.Equal(ChatTab, typed[^1].Second);
        var refresh = Selectable(engine.Search(Query.Parse("copilot"), wm, SearchScope.All,
            TopHold.For(true, false, engine.LastTopId, "copilot", "copilot", sameScope: true, engine.LastAlternativeId)));
        Assert.Equal(ChatTab, refresh[1].Id);
        // Backspace and type again (or switch scope): a fresh search, no memory.
        var again = Selectable(engine.Search(Query.Parse("copilot"), wm, SearchScope.All,
            TopHold.For(false, false, engine.LastTopId, "copilot", "copilo", sameScope: true, engine.LastAlternativeId)));
        Assert.NotEqual(ChatTab, again[1].Id);
    }

    [Fact]
    public void The_promoted_row_leaves_its_section_and_the_section_keeps_its_total()
    {
        var (engine, wm) = CopilotCase(3);

        var rows = TypeOut(engine, wm, "copilot")[^1].Rows;

        Assert.Single(rows, r => r.Id == ChatTab);
        int header = rows.FindIndex(r => r.IsHeader && r.Title == "Browser tabs");
        Assert.True(header > 2);
        var section = rows.Skip(header + 1).TakeWhile(r => !r.IsHeader).ToList();
        Assert.DoesNotContain(section, r => r.Id == ChatTab);
        if (section.LastOrDefault() is { ScopeLink: not null } showAll) Assert.Equal("Show all 4 browser tabs", showAll.Title);
        else Assert.Equal(3, section.Count); // all the other tabs fit
    }

    [Fact]
    public void A_pin_still_decides_the_winner_and_the_other_kind_comes_second()
    {
        var (engine, wm) = CopilotCase(2);
        var chat = Selectable(engine.Search(Query.Parse("copilot"), wm)).Single(r => r.Id == ChatTab);
        _usage.Pin("copilot", chat.ItemKey, ResultKind.Tab);

        var steps = TypeOut(engine, wm, "copilot");

        Assert.Equal((ChatTab, "win:copilot-12"), (steps[^1].Top, steps[^1].Second));
    }

    [Fact]
    public void Only_the_same_leading_word_qualifies()
    {
        var notes = Enumerable.Range(1, 5).Select(i => TestData.Window($"Notes - Copilot {i}", "notes", "11") with { Id = $"n{i}" }).ToList();
        var wm = TestData.Snapshot([EdgeOn12, CopilotApp, .. notes]);
        var tabs = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), TestData.Actions(_dir))
        {
            Tabs = [new(EdgeOn12, 4242, "1.1", "Copy of the plan", IsActive: true)],
        };
        var windows = new FakeProvider(ResultKind.Window, context => notes.Append(CopilotApp).Select(w =>
            new ProviderResult(TestData.Item(w.Title, "win:" + w.Id), context.Match(w.Title), w)), priority: 24);
        var engine = Engine(tabs, windows);

        var rows = engine.Search(Query.Parse("cop"), wm);

        Assert.Equal("Top hit", rows[0].Title);
        Assert.Null(engine.LastAlternativeId);
        Assert.Equal("tab:edge-12:1.1", Selectable(rows)[0].Id); // "Copy of the plan": "Copilot" doesn't share its word
    }

    [Fact]
    public void Tier_first_then_open_windows_elsewhere_then_here_then_score_then_title()
    {
        var elsewhere = TestData.Window("w", workspace: "12");
        var here = TestData.Window("w", workspace: "11");
        var engine = Engine(new FakeProvider(ResultKind.Window,
            TestData.Hit("Zed", MatchQuality.Strong, 500),
            TestData.Hit("Loose", MatchQuality.WordStart, 900, elsewhere),
            TestData.Hit("Here", MatchQuality.Strong, 100, here),
            TestData.Hit("Elsewhere", MatchQuality.Strong, 100, elsewhere),
            TestData.Hit("Aardvark", MatchQuality.Strong, 500)));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Windows);

        Assert.Equal(["Elsewhere", "Here", "Aardvark", "Zed", "Loose"], Titles(rows));
    }

    [Fact]
    public void Same_title_falls_back_to_the_id()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, TestData.Hit("Same", id: "b"), TestData.Hit("Same", id: "a")));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps);

        Assert.Equal(["a", "b"], rows.Select(r => r.Id));
    }

    [Fact]
    public void Provider_priority_adds_to_the_score()
    {
        var engine = Engine(
            new FakeProvider(ResultKind.Window, _ => [TestData.Hit("Window", MatchQuality.Strong, 500)], priority: 24),
            new FakeProvider(ResultKind.Tab, _ => [TestData.Hit("Tab", MatchQuality.Strong, 510)], priority: 0));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Windows);

        Assert.Equal(["Window", "Tab"], Titles(rows));
    }

    [Fact]
    public void Frecency_lifts_a_result_within_its_tier()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, TestData.Hit("Alpha", MatchQuality.Strong, 500), TestData.Hit("Beta", MatchQuality.Strong, 500)));
        Assert.Equal(["Alpha", "Beta"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps)));

        _usage.Record("Beta", "11");

        Assert.Equal(["Beta", "Alpha"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps)));
    }

    [Fact]
    public void Results_that_do_not_match_are_dropped()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, TestData.Hit("Yes"), TestData.Hit("No", MatchQuality.None)));

        Assert.Equal(["Yes"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps)));
    }

    [Fact]
    public void All_scope_has_a_top_hit_then_capped_sections_in_a_fixed_order()
    {
        static ProviderResult[] Many(string prefix, int count) => Enumerable.Range(0, count)
            .Select(i => TestData.Hit($"{prefix}{i}", score: 500 - i)).ToArray();
        var windows = Many("w", 7);
        windows[0] = TestData.Hit("w0", MatchQuality.Exact, 1000);
        var engine = Engine(
            new FakeProvider(ResultKind.File, Many("f", 5)),      // registration order doesn't matter
            new FakeProvider(ResultKind.Command, Many("c", 1)),
            new FakeProvider(ResultKind.Tab, Many("t", 5)),
            new FakeProvider(ResultKind.App, Many("a", 4)),
            new FakeProvider(ResultKind.Window, windows));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot());

        Assert.Equal([
            "Top hit", "w0",
            "Windows", "w1", "w2", "w3", "w4", "w5", "Show all 7 windows",
            "Apps", "a0", "a1", "a2", "a3",
            "Browser tabs", "t0", "t1", "t2", "Show all 5 browser tabs",
            "Commands", "c0",
            "Files and folders", "f0", "f1", "f2", "f3", "f4", "Show more files and folders",
        ], Titles(rows));
        Assert.Equal(["", "< for all", ". for all", "^ for all", "> for all", "? for all"],
            rows.Where(r => r.IsHeader).Select(r => r.Subtitle));
        Assert.Equal([SearchScope.Windows, SearchScope.Tabs, SearchScope.Files],
            rows.Where(r => r.ScopeLink is not null).Select(r => r.ScopeLink!.Value));
    }

    [Fact]
    public void The_top_hit_is_not_repeated_and_an_empty_section_has_no_header()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, TestData.Hit("Only")));

        Assert.Equal(["Top hit", "Only"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot())));
    }

    [Fact]
    public void Loose_matches_fill_only_their_own_capped_section_and_never_bury_a_strong_one()
    {
        // A provider flooding loose matches next to providers with a few strong ones.
        var loose = Enumerable.Range(0, 40).Select(i => TestData.Hit($"fav{i:00}",
            i % 3 == 0 ? MatchQuality.Words : i % 3 == 1 ? MatchQuality.AnyOrder : MatchQuality.Subsequence, 900)).ToArray();
        var engine = Engine(
            new FakeProvider(ResultKind.Favorite, loose),
            new FakeProvider(ResultKind.App, TestData.Hit("app", MatchQuality.Strong, 100)),
            new FakeProvider(ResultKind.Tab, TestData.Hit("tab1", MatchQuality.Substring, 300), TestData.Hit("tab2", MatchQuality.WordStart, 200)));

        var rows = engine.Search(Query.Parse("*x y"), TestData.Snapshot());

        Assert.Equal("app", rows[1].Title);
        Assert.Equal(["Top hit", "Browser tabs", "Favorites"], rows.Where(r => r.IsHeader).Select(r => r.Title));
        Assert.Equal(["tab2", "tab1"], Titles(rows.SkipWhile(r => r.Title != "Browser tabs").Skip(1).TakeWhile(r => !r.IsHeader)));
        var favorites = rows.SkipWhile(r => r.Title != "Favorites").Skip(1).Where(r => r.ScopeLink is null).ToList();
        Assert.Equal(3 + SearchEngine.LooseExtraRows, favorites.Count);
        Assert.All(favorites, r => Assert.Equal(0, int.Parse(r.Title[3..]) % 3));   // the Words matches first
        Assert.Equal("Show all 40 favorites", rows[^1].Title);
    }

    [Fact]
    public void A_loose_query_shows_two_more_rows_per_section_but_keeps_hidden_sections_hidden()
    {
        var apps = Enumerable.Range(0, 10).Select(i => TestData.Hit($"a{i}")).ToArray();
        var keys = Enumerable.Range(0, 10).Select(i => TestData.Hit($"k{i}")).ToArray();
        var engine = Engine(new FakeProvider(ResultKind.App, apps), new FakeProvider(ResultKind.Key, keys));

        int Count(string text) => engine.Search(Query.Parse(text), TestData.Snapshot())
            .Count(r => !r.IsHeader && r.ScopeLink is null && r.Title.StartsWith('a'));
        Assert.Equal(1 + 4, Count("x"));
        Assert.Equal(1 + 4 + 2, Count("*x"));
        Assert.DoesNotContain(engine.Search(Query.Parse("*x"), TestData.Snapshot()), r => r.Title.StartsWith('k'));
    }

    private static ResultItem[] Suggestions(IEnumerable<ResultItem> rows) => rows.Where(r => r.LooseSuggestion).ToArray();

    [Theory]
    [InlineData("tfs xyz", 0, MatchQuality.None, true)]             // two words, nothing found
    [InlineData("tfs xyz", 1, MatchQuality.Substring, true)]        // one weak result
    [InlineData("tfs xyz", 2, MatchQuality.Subsequence, true)]      // two weak results
    [InlineData("tfs xyz", 3, MatchQuality.Substring, false)]       // three: enough to look at
    [InlineData("tfs xyz", 1, MatchQuality.Words, false)]           // a real words-in-order match
    [InlineData("tfs xyz", 1, MatchQuality.Strong, false)]
    [InlineData("tfsxyz", 0, MatchQuality.None, false)]             // one word: * changes little
    [InlineData("*tfs xyz", 0, MatchQuality.None, false)]           // already loose
    public void Two_words_with_nothing_or_little_weak_found_suggest_the_loose_search(string text, int count, object quality, bool shown)
    {
        var hits = Enumerable.Range(0, count).Select(i => TestData.Hit($"r{i}", (MatchQuality)quality, 500)).ToArray();
        var engine = Engine(new FakeProvider(ResultKind.Favorite, hits));

        foreach (var scope in new[] { SearchScope.All, SearchScope.Tabs })
        {
            var rows = engine.Search(Query.Parse(text), TestData.Snapshot(), scope);
            Assert.Equal(shown ? 1 : 0, Suggestions(rows).Length);
            if (shown) Assert.Same(rows[^1], Suggestions(rows)[0]);   // always last, never the top hit
        }
    }

    [Fact]
    public void The_suggestion_row_names_the_loose_query_and_is_alone_when_nothing_matched()
    {
        var engine = Engine(new FakeProvider(ResultKind.App));

        var only = Assert.Single(engine.Search(Query.Parse("TFS xyz"), TestData.Snapshot()));
        Assert.True(only.LooseSuggestion);
        Assert.Equal("Try *tfs xyz for a looser search", only.Title);
        Assert.Equal([4], only.TitleText.Positions!);   // the * is marked

        var rows = engine.Search(Query.Parse("tfs xyz"), TestData.Snapshot());
        Assert.DoesNotContain(rows, r => r.IsHeader);
    }

    [Fact]
    public void A_weak_result_stays_the_top_hit_above_the_suggestion()
    {
        var engine = Engine(new FakeProvider(ResultKind.File, TestData.Hit("weak", MatchQuality.Substring, 300)));

        var rows = engine.Search(Query.Parse("tfs xyz"), TestData.Snapshot());

        Assert.Equal(["Top hit", "weak", "Try *tfs xyz for a looser search"], Titles(rows));
    }

    [Fact]
    public void A_title_match_comes_before_a_subtitle_match_of_the_same_tier()
    {
        var byUrl = new ProviderResult(new ResultItem
        {
            Id = "u", Title = "Aaa", Subtitle = "Tab · x.example", SubtitleMatchStart = 6, UsageKey = "u", Actions = _ => [],
        }, new TextMatch(MatchQuality.WordStart, 990));
        var engine = Engine(new FakeProvider(ResultKind.Tab, byUrl, TestData.Hit("Zzz", MatchQuality.WordStart, 100),
            TestData.Hit("Low", MatchQuality.Substring, 999)));

        Assert.Equal(["Zzz", "Aaa", "Low"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Tabs)));
    }

    [Fact]
    public void Nothing_matching_gives_no_rows()
    {
        var engine = Engine(new FakeProvider(ResultKind.App));

        Assert.Empty(engine.Search(Query.Parse("x"), TestData.Snapshot()));
    }

    [Fact]
    public void One_scope_is_one_ranked_list_of_at_most_400()
    {
        var hits = Enumerable.Range(0, 450).Select(i => TestData.Hit($"a{i:000}", score: i)).ToArray();
        var engine = Engine(new FakeProvider(ResultKind.App, hits));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps);

        Assert.Equal(400, rows.Count);
        Assert.DoesNotContain(rows, r => r.IsHeader);
        Assert.Equal("a449", rows[0].Title);
    }

    [Fact]
    public void A_scope_only_asks_its_providers()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, TestData.Hit("App")), new FakeProvider(ResultKind.Command, TestData.Hit("Command")));

        Assert.Equal(["Command"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Commands)));
    }

    [Fact]
    public void An_empty_query_in_a_scope_lists_open_things_by_workspace_then_the_rest()
    {
        var engine = Engine(new FakeProvider(ResultKind.Window,
            TestData.Hit("z"),
            TestData.Hit("c", window: TestData.Window("c", workspace: "11")),
            TestData.Hit("b", window: TestData.Window("b", workspace: "13")),
            TestData.Hit("a", window: TestData.Window("a", workspace: "12"))));

        var rows = engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Windows);

        Assert.Equal(["a", "b", "c", "z"], Titles(rows));
    }

    [Fact]
    public void Home_screen_has_recent_then_provider_sections_then_open_windows_each_capped()
    {
        for (int i = 1; i <= 8; i++)
            for (int n = 0; n < 9 - i; n++) _usage.Record($"r{i}", "11");
        var engine = Engine(
            new FakeProvider(ResultKind.App, Enumerable.Range(1, 8).Select(i => TestData.Hit($"r{i}", MatchQuality.None)).ToArray()),
            new FakeProvider(ResultKind.File, [
                new ProviderResult(TestData.Item("r1 again", "r1"), default, HomeSection: "Recently opened", HomeRank: 200),
                .. Enumerable.Range(1, 5).Select(i => new ProviderResult(TestData.Item($"o{i}"), default,
                    HomeSection: "Recently opened", HomeRank: 100 - i)),
            ]),
            new FakeProvider(ResultKind.Window, Enumerable.Range(0, 45)
                .Select(i => TestData.Hit($"win{i:00}", MatchQuality.None, window: TestData.Window("x", workspace: "12"))).ToArray()));

        var rows = engine.Search(Query.Parse(""), TestData.Snapshot());

        Assert.Equal([
            "Recent", "r1", "r2", "r3", "r4", "r5", "r6",
            "Recently opened", "o1", "o2", "o3", "o4",
            "Open windows", .. Enumerable.Range(0, 40).Select(i => $"win{i:00}"),
        ], Titles(rows));
        Assert.Equal("? for all", rows.Single(r => r.Title == "Recently opened").Subtitle);
    }

    [Fact]
    public void Pinned_results_come_first()
    {
        var pinned = new ProviderResult(TestData.Item("Pinned"), default, Pinned: true);
        var engine = Engine(new FakeProvider(ResultKind.App, pinned, TestData.Hit("Normal")));

        Assert.Equal(["Pinned", "Top hit", "Normal"], Titles(engine.Search(Query.Parse("x"), TestData.Snapshot())));
        Assert.Equal("Pinned", engine.Search(Query.Parse(""), TestData.Snapshot())[0].Title);
    }

    [Fact]
    public void Shown_rows_are_highlighted()
    {
        var engine = Engine(new FakeProvider(ResultKind.App, TestData.Hit("Notepad")));

        var row = engine.Search(Query.Parse("PAD"), TestData.Snapshot(), SearchScope.Apps).Single();

        Assert.Equal([4, 5, 6], row.TitleText.Positions!);
    }

    [Fact]
    public void A_better_name_match_beats_an_alias_of_the_same_tier()
    {
        var hits = new Dictionary<string, AliasHit> { ["k"] = new(new TextMatch(MatchQuality.Strong, 990), "alias") };
        var context = new SearchContext(Query.Parse("x"), TestData.Snapshot(), new Dictionary<string, double>(), hits);

        Assert.Equal(990, context.WithAlias("k", new TextMatch(MatchQuality.Strong, 990), out var tie).Score);
        Assert.Null(tie);
        Assert.Equal(MatchQuality.Strong, context.WithAlias("k", new TextMatch(MatchQuality.WordStart, 999), out var won).Quality);
        Assert.Equal("alias", won);
    }
}
