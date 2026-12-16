using System.Diagnostics;

namespace GlazeLauncher.Tests;

/// <summary>Combining duplicate destinations in All (roadmap W5, <c>search.combineDuplicates</c>).</summary>
public sealed class DestinationTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    // ---- keys ----

    [Fact]
    public void A_page_key_is_exact_apart_from_the_scheme_the_host_case_and_a_lone_slash()
    {
        var key = Destinations.Page("https://Docs.Example.com:8443/A?b=1&a=2#x", "msedge", "Default");
        Assert.Equal("page:msedge|default|docs.example.com:8443/A?b=1&a=2#x", key);
        Assert.Equal(key, Destinations.Page("docs.example.com:8443/A?b=1&a=2#x", "MSEDGE", "default"));   // the address bar hides https://
        Assert.Equal(Destinations.Page("https://example.com", "chrome", "Default"), Destinations.Page("https://example.com/", "chrome", "Default"));

        Assert.NotEqual(key, Destinations.Page("https://docs.example.com:8443/A?a=2&b=1#x", "msedge", "Default"));   // query order
        Assert.NotEqual(key, Destinations.Page("https://docs.example.com:8443/A?b=1&a=2", "msedge", "Default"));      // fragment
        Assert.NotEqual(key, Destinations.Page("https://docs.example.com/A?b=1&a=2#x", "msedge", "Default"));         // port
        Assert.NotEqual(key, Destinations.Page("https://docs.example.com:8443/a?b=1&a=2#x", "msedge", "Default"));    // path case
        Assert.NotEqual(key, Destinations.Page("https://docs.example.com:8443/A?b=1&a=2#x", "msedge", "Profile 1"));  // profile
        Assert.NotEqual(key, Destinations.Page("https://docs.example.com:8443/A?b=1&a=2#x", "chrome", "Default"));    // browser

        Assert.Null(Destinations.Page("edge://settings", "msedge", "Default"));
        Assert.Null(Destinations.Page("about:blank", "msedge", "Default"));
        Assert.Null(Destinations.Page("https://user:pw@example.com/", "msedge", "Default"));
        Assert.Null(Destinations.Page("https://example.com/", "msedge", null));                                     // profile not told apart
    }

    [Fact]
    public void A_file_key_is_a_local_full_path_in_any_case()
    {
        Assert.Equal(Destinations.File(@"C:\Src\App\Main.ts"), Destinations.File(@"c:\src\app\main.ts"));
        Assert.NotEqual(Destinations.File(@"C:\src\app\main.ts"), Destinations.File(@"D:\src\app\main.ts"));
        Assert.Null(Destinations.File(@"\\server\share\main.ts"));
        Assert.Null(Destinations.File(@"src\main.ts"));
    }

    // ---- in All ----

    private sealed class Rows(ResultKind kind, int priority, Func<IReadOnlyList<ResultItem>> items) : ISearchProvider
    {
        public int Priority => priority;
        public ResultKind Kind => kind;

        public IEnumerable<ProviderResult> Search(SearchContext context)
        {
            if (context.IsHome) yield break;
            foreach (var item in items())
            {
                var match = context.WithAlias(item.UsageKey, context.Match(item.Title), out var alias);
                if (!match.Found) continue;
                yield return new ProviderResult(alias is null ? item : Copy(item, alias), match);
            }
        }

        private static ResultItem Copy(ResultItem item, string alias) => new()
        {
            Id = item.Id, Title = item.Title, UsageKey = item.UsageKey, Actions = item.Actions, MatchedAlias = alias,
            Destination = item.Destination, IsOpenDestination = item.IsOpenDestination, DestinationSource = item.DestinationSource,
        };
    }

    private static readonly string Page = Destinations.Page("https://docs.example.com/guide", "msedge", "Default")!;
    private readonly List<string> _ran = [];

    private ResultItem Tab(string id = "tab:1", string? destination = null) => new()
    {
        Id = id, Title = "Docs guide", Subtitle = "Edge tab", Badge = "ws 12", UsageKey = "browser-tabs:msedge",
        Destination = destination ?? Page, IsOpenDestination = true, DestinationSource = "tab",
        Actions = _ => [new ResultAction("Switch to tab", Glyphs.Switch, () => { _ran.Add("switch"); return Task.CompletedTask; }, Id: "tab.switch"),
            // As a plugin's url built-in: no id.
            new ResultAction("Copy URL", Glyphs.Copy, () => Task.CompletedTask, Detail: "https://docs.example.com/guide")],
    };

    private ResultItem Favorite(string id = "fav:docs", string? destination = null) => new()
    {
        Id = id, Title = "Docs guide", Subtitle = "Edge favorite", UsageKey = id, Destination = destination ?? Page, DestinationSource = "favorite",
        Actions = _ => [new ResultAction("Open", "", () => Task.CompletedTask, Id: "favorite.open"),
            new ResultAction("Open in new tab", "", () => { _ran.Add("new tab"); return Task.CompletedTask; }, KeyChord.CtrlEnter, Id: "favorite.newTab"),
            new ResultAction("Copy URL", Glyphs.Copy, () => Task.CompletedTask, Detail: "https://docs.example.com/guide", Id: "url.copy")],
    };

    private SearchEngine Engine(SettingsStore settings, Func<IReadOnlyList<ResultItem>> tabs, Func<IReadOnlyList<ResultItem>> favorites,
        bool favoritesFirst = false)
    {
        ISearchProvider t = new Rows(ResultKind.Tab, 72, tabs), f = new Rows(ResultKind.Favorite, 60, favorites);
        return new(favoritesFirst ? [f, t] : [t, f], TestData.Usage(_dir), TestData.Aliases(settings), settings);
    }

    private SettingsStore Settings(bool on) => TestData.Settings(_dir, on ? """{"search":{"combineDuplicates":true}}""" : null);

    private static List<ResultItem> Real(IEnumerable<ResultItem> rows) => rows.Where(r => !r.IsHeader && r.ScopeLink is null).ToList();

    [Fact]
    public void Off_both_rows_show_as_before()
    {
        using var settings = Settings(on: false);
        var rows = Real(Engine(settings, () => [Tab()], () => [Favorite()]).Search(Query.Parse("docs"), TestData.Snapshot()));
        Assert.Equal(["tab:1", "fav:docs"], rows.Select(r => r.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void On_an_open_tab_and_its_favorite_are_one_row_in_either_order(bool favoritesFirst)
    {
        using var settings = Settings(on: true);
        var engine = Engine(settings, () => [Tab()], () => [Favorite()], favoritesFirst);
        var rows = Real(engine.Search(Query.Parse("docs"), TestData.Snapshot()));

        var row = Assert.Single(rows);
        Assert.Equal("tab:1", row.Id);
        Assert.Equal(["fav:docs"], row.AlsoIds!);
        Assert.Equal("★ ws 12", row.Badge);
        Assert.True(row.Is("fav:docs"));
        var actions = engine.ActionsFor(row, new ActionContext(TestData.Snapshot(), null));
        Assert.Equal("Switch to tab", actions[0].Title);                                   // Enter: the open tab
        var newTab = actions.Single(a => a.Id == "favorite.newTab");
        Assert.Equal(("favorite", (KeyChord?)null), (newTab.Detail, newTab.Shortcut));     // the other's, from Ctrl+K, said whose
        Assert.Same(row.CombinedWith, newTab.CreditTo);                                    // and counted for the favorite
        Assert.DoesNotContain(actions, a => a.Id == "favorite.open");                     // its Open is what Enter does already
        Assert.Single(actions, a => a.Title == "Copy URL");                               // the tab's, without an id, isn't doubled
    }

    [Fact]
    public void Two_tabs_two_favorites_another_profile_an_alias_or_a_scope_leave_the_rows_alone()
    {
        using var settings = Settings(on: true);
        var other = Destinations.Page("https://docs.example.com/guide", "msedge", "Profile 1");
        Assert.Equal(3, Real(Engine(settings, () => [Tab(), Tab("tab:2")], () => [Favorite()]).Search(Query.Parse("docs"), TestData.Snapshot())).Count);
        Assert.Equal(3, Real(Engine(settings, () => [Tab()], () => [Favorite(), Favorite("fav:2")]).Search(Query.Parse("docs"), TestData.Snapshot())).Count);
        Assert.Equal(2, Real(Engine(settings, () => [Tab(destination: other)], () => [Favorite()]).Search(Query.Parse("docs"), TestData.Snapshot())).Count);
        var tabs = Engine(settings, () => [Tab()], () => [Favorite()]).Search(Query.Parse("docs"), TestData.Snapshot(), SearchScope.Tabs);
        Assert.Equal(["tab:1", "fav:docs"], Real(tabs).Select(r => r.Id));                  // a scope shows both, as before
        Assert.Null(Real(tabs)[0].CombinedWith);

        var aliases = TestData.Aliases(settings);
        aliases.Add("dg", "fav:docs");
        var engine = new SearchEngine([new Rows(ResultKind.Tab, 72, () => [Tab()]), new Rows(ResultKind.Favorite, 60, () => [Favorite()])],
            TestData.Usage(_dir), aliases, settings);
        var byAlias = Real(engine.Search(Query.Parse("dg"), TestData.Snapshot()));
        Assert.Contains(byAlias, r => r.Id == "fav:docs" && r.MatchedAlias == "dg");       // what the alias found stays its own row
        Assert.All(byAlias, r => Assert.Null(r.CombinedWith));
    }

    [Fact]
    public void A_favorite_selected_or_held_on_top_stays_so_when_its_tab_arrives_late()
    {
        using var settings = Settings(on: true);
        bool tabArrived = false;
        var engine = Engine(settings, () => tabArrived ? [Tab()] : [], () => [Favorite()]);
        var before = Real(engine.Search(Query.Parse("docs"), TestData.Snapshot()));
        Assert.Equal("fav:docs", engine.LastTopId);
        var selected = before.Single();

        tabArrived = true;
        var after = engine.Search(Query.Parse("docs"), TestData.Snapshot(), hold: new TopHold("fav:docs", Hard: true));
        var tracker = new SelectionTracker();
        tracker.UserMoved();
        int index = tracker.Choose(after, selected, keepSelection: true);
        Assert.Equal("tab:1", after[index].Id);                                            // the same place, now one row
        Assert.Equal("tab:1", engine.LastTopId);
    }

    // The engine's combine step before it became one pass (RemoveAt per row): the new one must leave the same rows.
    private static void CombineOld(List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)> results)
    {
        var pairs = Destinations.Pairs(results.Select(entry => entry.Result.Item).ToList());
        if (pairs.Count == 0) return;
        var gone = new HashSet<int>();
        foreach (var (open, other) in pairs)
        {
            var (a, b) = (results[open], results[other]);
            if (a.Result.Pinned || b.Result.Pinned) continue;
            var item = a.Result.Item;
            var extra = b.Result.Item;
            item.CombinedWith = extra;
            item.AlsoIds = [extra.Id];
            if (extra.DestinationSource == "favorite" && !item.Badge.StartsWith('★')) item.Badge = "★ " + item.Badge;
            var match = b.Result.Match.CompareTo(a.Result.Match) > 0 ? b.Result.Match : a.Result.Match;
            results[open] = a with
            {
                Result = a.Result with { Match = match },
                Score = Math.Max(a.Score, b.Score),
                Usage = Math.Max(a.Usage, b.Usage),
                Lead = Math.Max(a.Lead, b.Lead),
            };
            gone.Add(other);
        }
        for (int i = results.Count - 1; i >= 0; i--)
            if (gone.Contains(i)) results.RemoveAt(i);
    }

    private static List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)> RandomRows(int seed, int count)
    {
        var random = new Random(seed);
        var rows = new List<(ProviderResult, double, ResultKind, double, int)>(count);
        for (int i = 0; i < count; i++)
        {
            bool open = random.Next(3) == 0;
            var item = new ResultItem
            {
                Id = $"r{i}", Title = "t", UsageKey = $"u{i}", Actions = _ => [], Badge = random.Next(2) == 0 ? "ws 1" : "",
                Destination = random.Next(5) == 0 ? null : $"page:x|y|site{random.Next(count / 3 + 1)}",
                IsOpenDestination = open, DestinationSource = open ? "tab" : random.Next(2) == 0 ? "favorite" : "file",
                MatchedAlias = random.Next(20) == 0 ? "a" : null,
            };
            var match = new TextMatch((MatchQuality)random.Next(1, 9), random.Next(1000));
            rows.Add((new ProviderResult(item, match, Pinned: random.Next(30) == 0), random.Next(1000), open ? ResultKind.Tab : ResultKind.Favorite,
                random.Next(30), random.Next(3)));
        }
        return rows;
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 300)]
    [InlineData(3, 5_600)]
    public void Combining_in_one_pass_leaves_the_same_rows_as_before(int seed, int count)
    {
        var old = RandomRows(seed, count);
        var now = RandomRows(seed, count);
        CombineOld(old);
        SearchEngine.CombineDuplicates(now);
        static object Row((ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead) e) =>
            (e.Result.Item.Id, e.Result.Match, e.Result.Pinned, e.Score, e.Kind, e.Usage, e.Lead, e.Result.Item.Badge,
                e.Result.Item.CombinedWith?.Id, string.Join(",", e.Result.Item.AlsoIds ?? []));
        Assert.True(old.Count < count || count == 10, "some rows were combined");
        Assert.Equal(old.Select(Row), now.Select(Row));
    }
    [Fact]
    public void Combining_many_rows_takes_one_pass()
    {
        var items = new List<ResultItem>(10_000);
        for (int i = 0; i < 5_000; i++)
        {
            var page = Destinations.Page($"https://site{i}.example/", "msedge", "Default");
            items.Add(new ResultItem { Id = "t" + i, Title = "t", UsageKey = "", Actions = _ => [], Destination = page, IsOpenDestination = true });
            items.Add(new ResultItem { Id = "f" + i, Title = "f", UsageKey = "", Actions = _ => [], Destination = page });
        }
        Destinations.Pairs(items);
        var watch = Stopwatch.StartNew();
        var pairs = Destinations.Pairs(items);
        watch.Stop();
        Assert.Equal(5_000, pairs.Count);
        Assert.True(watch.Elapsed.TotalMilliseconds < 25, $"{watch.Elapsed.TotalMilliseconds:0.0} ms for 10,000 rows");
    }
}
