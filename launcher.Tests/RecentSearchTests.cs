namespace GlazeLauncher.Tests;

/// <summary>Recent searches: the store (<see cref="SearchHistory"/>), what gets recorded
/// (<see cref="RecentSearchProvider.Remember"/>), the <c>;</c> scope, All and the home screen, and the row's actions.
/// Each test has its own data folder and clock.</summary>
public sealed class RecentSearchTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;
    private DateTime _now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private readonly List<SearchHistory> _histories = [];

    public RecentSearchTests() => _settings = TestData.Settings(_dir);

    public void Dispose()
    {
        foreach (var history in _histories) history.Dispose();
        _dir.Dispose();
    }

    private string Db => _dir.File(SearchHistory.FileName);

    private SearchHistory History(int keep = SearchHistory.DefaultKeep, string? path = null)
    {
        var history = new SearchHistory(path, () => keep, () => _now);
        _histories.Add(history);
        history.Load();
        return history;
    }

    private RecentSearch Record(SearchHistory history, string text, string scope = "All", string? title = "Notepad")
    {
        _now = _now.AddMinutes(1);
        return history.Record(text, scope, title is null ? null : "app:" + title, title)!;
    }

    private static ResultItem Item(string id = "app:notepad", string title = "Notepad", ResultKind kind = ResultKind.App, bool noHistory = false) =>
        new() { Id = id, Title = title, UsageKey = id, Kind = kind, NoHistory = noHistory, Actions = _ => [] };

    private static PickContext Pick(string box, SearchScope scope = SearchScope.All) =>
        new(Query.Parse(box).Text, scope, 1, 1) { Box = box };

    private SearchEngine Engine(SearchHistory history)
    {
        SearchEngine? engine = null;
        engine = new SearchEngine([new RecentSearchProvider(history, token => engine?.ScopeFor(token), _ => { }, () => _now),
                new RecentSearchCommandProvider(history)],
            TestData.Usage(_dir), TestData.Aliases(_settings), _settings);
        return engine;
    }

    private static List<string> Titles(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToList();

    // ---- the store ----

    [Fact]
    public void The_same_search_again_moves_to_the_top_whatever_its_case_or_spacing()
    {
        var history = History();
        Record(history, "note pad");
        Record(history, "chrome", title: "Chrome");
        var again = Record(history, "  Note   PAD ", title: "Notepad++");

        Assert.Equal(["Note   PAD", "chrome"], history.Entries.Select(e => e.Text));
        Assert.Equal(2, again.Count);
        Assert.Equal("Notepad++", history.Entries[0].ResultTitle);
        // Another scope is another search.
        Record(history, "note pad", "Files");
        Assert.Equal(3, history.Entries.Count);
        Assert.Null(history.Record("   ", "All", null, null));
    }

    [Fact]
    public void Only_the_newest_are_kept_and_one_or_all_can_be_forgotten()
    {
        var history = History(keep: 3);
        foreach (var text in new[] { "a1", "b2", "c3", "d4" }) Record(history, text);
        Assert.Equal(["d4", "c3", "b2"], history.Entries.Select(e => e.Text));

        Assert.True(history.Delete(history.Entries[1].Id));
        Assert.False(history.Delete(12345));
        Assert.Equal(["d4", "b2"], history.Entries.Select(e => e.Text));
        Assert.Equal(2, history.Clear());
        Assert.Empty(history.Entries);
    }

    [Fact]
    public async Task It_survives_a_restart_in_its_own_file()
    {
        var history = History(path: Db);
        Record(history, "first");
        Record(history, "second", "Files", "report.docx");
        Record(history, "gone");
        history.Delete(history.Entries[0].Id);
        await history.Flush();
        history.Dispose();

        var reopened = History(path: Db);
        Assert.Equal(["second", "first"], reopened.Entries.Select(e => e.Text));
        Assert.Equal(("Files", "report.docx", "app:report.docx"), (reopened.Entries[0].Scope, reopened.Entries[0].ResultTitle, reopened.Entries[0].ResultId));
        // New IDs don't reuse old ones.
        Assert.True(Record(reopened, "third").Id > reopened.Entries.Skip(1).Max(e => e.Id));

        reopened.Clear();
        await reopened.Flush();
        // Nothing of the cleared text stays in the files (the WAL is checkpointed after deletes).
        foreach (var file in Directory.GetFiles(_dir.Path, SearchHistory.FileName + "*"))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.DoesNotContain("second", System.Text.Encoding.UTF8.GetString(copy.ToArray()));
        }
        reopened.Dispose();
        Assert.Empty(History(path: Db).Entries);
    }

    // ---- what gets recorded ----

    [Fact]
    public void A_pick_records_the_box_text_and_scope()
    {
        var history = History();
        var entry = RecentSearchProvider.Remember(history, Item(), Pick("*note pad @3"), on: true, privateView: false, s => s.ToString());

        Assert.NotNull(entry);
        Assert.Equal(("*note pad @3", "All", "app:notepad", "Notepad"), (entry.Text, entry.Scope, entry.ResultId, entry.ResultTitle));
        RecentSearchProvider.Remember(history, Item(), Pick("report", SearchScope.Files), true, false, s => s.ToString());
        Assert.Equal("Files", history.Entries[0].Scope);
    }

    [Fact]
    public void Nothing_is_recorded_when_off_private_or_in_a_private_scope()
    {
        var history = History();
        RecentSearchProvider.Remember(history, Item(), Pick("note"), on: false, privateView: false, s => s.ToString());
        RecentSearchProvider.Remember(history, Item(), Pick("note"), on: true, privateView: true, s => s.ToString());
        RecentSearchProvider.Remember(history, Item(), null, true, false, s => s.ToString());
        RecentSearchProvider.Remember(history, Item(), Pick(""), true, false, s => s.ToString());
        RecentSearchProvider.Remember(history, Item(), Pick("@3"), true, false, s => s.ToString());
        foreach (var scope in new[] { SearchScope.Clipboard, SearchScope.Env, SearchScope.RecentSearches })
            RecentSearchProvider.Remember(history, Item(), Pick("secret", scope), true, false, s => s.ToString());
        // A private browser row, and a clipboard entry an alias found in All.
        RecentSearchProvider.Remember(history, Item(noHistory: true), Pick("bank"), true, false, s => s.ToString());
        RecentSearchProvider.Remember(history, Item("clip:1", "pass", ResultKind.Clipboard), Pick("pw"), true, false, s => s.ToString());
        // The command that clears them doesn't leave its own search behind.
        RecentSearchProvider.Remember(history, Item(RecentSearchCommandProvider.UsageKey, RecentSearchCommandProvider.Title, ResultKind.Command),
            Pick("clear rec"), true, false, s => s.ToString());

        Assert.Empty(history.Entries);
    }

    // ---- the ; scope, All and the home screen ----

    [Fact]
    public void The_scope_lists_newest_first_and_finds_the_text_or_what_it_opened()
    {
        var history = History();
        Record(history, "np", title: "Notepad");
        Record(history, "chr", title: "Chrome");
        Record(history, "report", "Files", "report.docx");
        var engine = Engine(history);

        Assert.Equal(';', Scopes.Chip(SearchScope.RecentSearches).Prefix);
        Assert.Contains(SearchScope.RecentSearches, engine.AvailableScopes());
        var listed = engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.RecentSearches);
        Assert.Equal(["report", "chr", "np"], Titles(listed));
        Assert.Equal("Files · report.docx · just now", listed[0].Subtitle);
        Assert.Equal(ResultTarget.RecentSearch, listed[0].Target);

        Assert.Equal(["chr"], Titles(engine.Search(Query.Parse("chr"), TestData.Snapshot(), SearchScope.RecentSearches)));
        // "notepad" finds the search that opened Notepad.
        var byResult = engine.Search(Query.Parse("notepad"), TestData.Snapshot(), SearchScope.RecentSearches);
        Assert.Equal(["np"], Titles(byResult));
        Assert.Equal("All".Length + 3, byResult[0].SubtitleMatchStart);
    }

    [Fact]
    public void All_and_the_home_screen_show_them_only_when_given_rows()
    {
        var history = History();
        Record(history, "np");
        Record(history, "npp");
        Record(history, "nps");
        var engine = Engine(history);

        Assert.Empty(engine.Search(Query.Parse("np"), TestData.Snapshot()));
        Assert.Empty(engine.Search(Query.Parse(""), TestData.Snapshot()));

        Assert.True(_settings.Update(s => s.Home.RecentSearches = 2));
        var home = engine.Search(Query.Parse(""), TestData.Snapshot());
        Assert.Equal(["Recent searches", "nps", "npp"], Titles(home));
        Assert.Equal("; for all", home[0].Subtitle);
        Assert.Empty(engine.Search(Query.Parse("np"), TestData.Snapshot()));

        Assert.True(_settings.Update(s => s.Search.SectionSizes.RecentSearches = 1));
        Assert.Contains("Recent searches", Titles(engine.Search(Query.Parse("np"), TestData.Snapshot())));
    }

    [Fact]
    public void The_switch_off_hides_the_chip_and_the_clear_command()
    {
        var history = History();
        Record(history, "np");
        var engine = Engine(history);
        Assert.Contains(RecentSearchCommandProvider.Title,
            Titles(engine.Search(Query.Parse("clear recent"), TestData.Snapshot(), SearchScope.Commands)));

        Assert.True(_settings.Update(s => s.Search.Providers.Set(ProviderSwitches.RecentSearchesKey, false)));
        Assert.DoesNotContain(SearchScope.RecentSearches, engine.AvailableScopes());
        Assert.Empty(engine.Search(Query.Parse("clear recent"), TestData.Snapshot(), SearchScope.Commands));
    }

    // ---- actions ----

    [Fact]
    public async Task Enter_searches_again_in_its_scope_and_Ctrl_Enter_also_opens_what_it_found()
    {
        var history = History();
        Record(history, "report", "Files", "report.docx");
        Record(history, "old", "plugin:gone:x", null);
        var engine = Engine(history);
        var rows = engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.RecentSearches);
        var context = new ActionContext(TestData.Snapshot(), null) { Query = "" };

        var report = rows.Single(r => r.Title == "report").Actions(context);
        Assert.Equal(("recentSearch.again", "report", SearchScope.Files), (report[0].Id, report[0].ThenQuery, report[0].ThenScope));
        Assert.True(report[0].Flags.HasFlag(ActionFlags.KeepOpen) && report[0].Flags.HasFlag(ActionFlags.NoUsage));
        var open = report.Single(a => a.Id == "recentSearch.open");
        Assert.Equal((Chords.Alternate, "app:report.docx", SearchScope.Files), (open.Shortcut!.Value, open.ThenOpen, open.ThenScope));
        Assert.All(report.Where(a => a.Run is not null), a => Assert.True(a.Flags.HasFlag(ActionFlags.NoUsage)));

        // A plugin search that's gone: All, and no Open again without a result.
        var old = rows.Single(r => r.Title == "old").Actions(context);
        Assert.Equal(SearchScope.All, old[0].ThenScope);
        Assert.DoesNotContain(old, a => a.Id == "recentSearch.open");

        var remove = report.Single(a => a.Id == "recentSearch.remove");
        Assert.Equal(Chords.Remove, remove.AlsoShortcut);
        await remove.Run!();
        Assert.Equal(["old"], history.Entries.Select(e => e.Text));
        var clear = report.Single(a => a.Id == "recentSearch.clear");
        Assert.True(clear.Flags.HasFlag(ActionFlags.Confirm));
        await clear.Run!();
        Assert.Empty(history.Entries);
    }

    [Fact]
    public void A_plugin_scope_is_stored_by_its_key()
    {
        Assert.Equal("Files", SearchHistory.ScopeToken(SearchScope.Files));
        Assert.Equal("plugin:vs:tabs", SearchHistory.ScopeToken((SearchScope)PluginKinds.For("vs:tabs"), "vs:tabs"));
        Assert.Equal("All", SearchHistory.ScopeToken((SearchScope)PluginKinds.For("vs:other")));
        var engine = Engine(History());
        Assert.Equal(SearchScope.Files, engine.ScopeFor("Files")!.Scope);
        Assert.Null(engine.ScopeFor("plugin:vs:tabs"));
        Assert.Null(engine.ScopeFor("Nonsense"));
        Assert.Null(engine.ScopeFor("3"));
    }
}
