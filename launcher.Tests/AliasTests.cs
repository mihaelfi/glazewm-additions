namespace GlazeLauncher.Tests;

/// <summary>Aliases (Aliases.cs): matching, normalization, and editing through settings.json.</summary>
public sealed class AliasTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private AliasBook Book(string json) => TestData.Aliases(TestData.Settings(_dir, json));

    [Fact]
    public void Matches_exactly_or_by_prefix_only()
    {
        var book = Book("""{ "aliases": { "codex": "app:chatgpt" } }""");

        Assert.Equal(new AliasHit(new TextMatch(MatchQuality.Exact, 1000), "codex"), book.Match("codex")["app:chatgpt"]);
        Assert.Equal(new AliasHit(new TextMatch(MatchQuality.Strong, 998), "codex"), book.Match("cod")["app:chatgpt"]);
        Assert.Empty(book.Match("dex"));
        Assert.Empty(book.Match("codexx"));
        Assert.Empty(book.Match(""));
    }

    [Fact]
    public void The_best_alias_per_target_wins()
    {
        var book = Book("""{ "aliases": { "code": "app:x", "codex": "app:x" } }""");

        Assert.Equal("code", book.Match("code")["app:x"].Alias);
    }

    [Fact]
    public void Hand_edits_in_any_case_and_spacing_are_normalized()
    {
        var book = Book("""{ "aliases": { "  My   App ": "app:x", "": "app:y", "empty": "" } }""");

        Assert.Equal("app:x", book.TargetOf("MY APP"));
        Assert.Equal(["my app"], book.AliasesFor("app:x"));
        Assert.Null(book.TargetOf("empty"));
    }

    [Theory]
    [InlineData("  Co   Dex ", "co dex")]
    [InlineData("CODEX", "codex")]
    [InlineData("", "")]
    public void Normalize_lowers_and_collapses_spaces(string text, string expected)
    {
        Assert.Equal(expected, AliasBook.Normalize(text));
    }

    [Fact]
    public void Validate_refuses_at_signs_and_long_aliases()
    {
        Assert.NotNull(AliasBook.Validate("a@b", out _));
        Assert.NotNull(AliasBook.Validate(new string('a', 41), out _));
        Assert.Null(AliasBook.Validate(new string('a', 40), out _));
        Assert.Null(AliasBook.Validate(" Co Dex ", out var alias));
        Assert.Equal("co dex", alias);
    }

    [Fact]
    public void Add_moves_an_alias_and_Remove_drops_it()
    {
        var settings = TestData.Settings(_dir, """{ "aliases": { "Codex": "app:a", "zed": "app:a" } }""");
        var book = TestData.Aliases(settings);

        Assert.Equal(["codex", "zed"], book.AliasesFor("app:a"));
        Assert.True(book.Add("CODEX", "app:b"));
        Assert.Equal("app:b", book.TargetOf("codex"));
        Assert.Equal(["zed"], book.AliasesFor("app:a"));
        Assert.Single(settings.Current.Aliases, a => a.Key.Equals("codex", StringComparison.OrdinalIgnoreCase));

        Assert.True(book.Remove("Zed"));
        Assert.Empty(book.AliasesFor("app:a"));
        Assert.Contains("\"codex\": \"app:b\"", File.ReadAllText(settings.FilePath));
    }

    [Fact]
    public void An_alias_finds_a_command_and_shows_as_its_tag()
    {
        var settings = TestData.Settings(_dir, """{ "aliases": { "rl": "cmd:Reload GlazeWM config" } }""");
        var book = TestData.Aliases(settings);
        var actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
        var engine = new SearchEngine([new CommandSearchProvider(actions)], new UsageStore(_dir.File("usage.json")), book);

        var rows = engine.Search(Query.Parse("rl"), TestData.Snapshot());

        Assert.Equal("Reload GlazeWM config", rows[1].Title);
        Assert.Equal("rl", rows[1].MatchedAlias);
        Assert.Equal([0, 1], rows[1].AliasText.Positions!);
    }

    // ---- aliases for every kind of result ----

    private static SearchContext Context(string query, AliasBook book, WmSnapshot? wm = null, SearchScope scope = SearchScope.All)
    {
        var parsed = Query.Parse(query).ToLower();
        return new(parsed, wm ?? TestData.Snapshot(), new Dictionary<string, double>(), book.Match(parsed.Text), scope);
    }

    private Actions NewActions() => new(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());

    /// <summary>A provider whose rows and alias rows the test supplies.</summary>
    private sealed class FakeProvider(ResultKind kind, Func<SearchContext, IEnumerable<ProviderResult>> search,
        Func<SearchContext, IEnumerable<ProviderResult>>? aliasRows = null) : ISearchProvider, IAliasTargets
    {
        public List<string> Added { get; } = [];
        public int Priority => 0;
        public ResultKind Kind => kind;
        public IEnumerable<ProviderResult> Search(SearchContext context) => search(context);
        public string? DescribeAlias(string key) => key == "x:1" ? "One" : null;
        public IEnumerable<ProviderResult> AliasResults(SearchContext context) => aliasRows?.Invoke(context) ?? [];
        public void AliasAdded(string key) => Added.Add(key);
    }

    private static ResultItem Row(string id, string title, string? aliasKey = null, string? alias = null) => new()
    {
        Id = id,
        Title = title,
        UsageKey = "",
        AliasKey = aliasKey,
        MatchedAlias = alias,
        Actions = _ => [new ResultAction("Open", "", null)],
    };

    [Fact]
    public void Path_targets_ignore_case_and_a_trailing_backslash_other_keys_dont()
    {
        var book = Book("""{ "aliases": { "proj": "path:C:\\Work\\Proj", "ed": "app:Editor" } }""");

        Assert.Equal(["proj"], book.AliasesFor(@"path:c:\work\proj\"));
        Assert.True(book.Match("proj").ContainsKey(@"path:C:\WORK\proj"));
        Assert.Empty(book.AliasesFor("app:editor"));
        Assert.False(book.Match("ed").ContainsKey("app:editor"));
    }

    [Fact]
    public void The_new_kinds_can_be_switched_off_and_their_aliases_stay_saved()
    {
        var book = Book("""{ "aliasesEverywhere": false, "aliases": { "proj": "path:C:\\p", "codex": "app:x", "nn": "win:notepad" } }""");

        Assert.Empty(book.Match("proj"));
        Assert.Empty(book.Match("nn"));
        Assert.Single(book.Match("codex"));
        Assert.False(book.Allows(@"path:C:\p"));
        Assert.True(book.Allows("app:x"));
        Assert.Equal(@"path:C:\p", book.TargetOf("proj"));
        Assert.True(Book("{}").Everywhere);
    }

    [Fact]
    public void RemoveTarget_drops_every_alias_of_a_target()
    {
        var book = Book("""{ "aliases": { "a": "clip:5", "b": "clip:5", "c": "clip:6" } }""");

        Assert.True(book.RemoveTarget("clip:5"));

        Assert.Null(book.TargetOf("a"));
        Assert.Null(book.TargetOf("b"));
        Assert.Equal("clip:6", book.TargetOf("c"));
    }

    [Theory]
    [InlineData("app:x", true, true)]
    [InlineData(null, true, false)]
    [InlineData(@"path:C:\p", true, true)]
    [InlineData(@"path:C:\p", false, false)]
    public void The_engine_adds_the_alias_actions_to_results_that_can_have_aliases(string? key, bool everywhere, bool offered)
    {
        var settings = TestData.Settings(_dir, $$"""{ "aliasesEverywhere": {{(everywhere ? "true" : "false")}} }""");
        var book = TestData.Aliases(settings);
        var engine = new SearchEngine([], new UsageStore(_dir.File("usage.json")), book, settings);

        var titles = engine.ActionsFor(Row("r", "Report", key), default).Select(a => a.Title).ToList();

        Assert.Equal("Open", titles[0]);
        Assert.Equal(offered, titles.Contains("Add alias…"));
    }

    [Fact]
    public void An_alias_finds_a_kind_kept_out_of_All_and_tells_its_provider_when_added()
    {
        var settings = TestData.Settings(_dir, """{ "aliases": { "sig": "clip:1" } }""");
        var book = TestData.Aliases(settings);
        var provider = new FakeProvider(ResultKind.Clipboard, _ => [new(Row("other", "sig other"), new TextMatch(MatchQuality.Strong, 900))],
            context => context.AliasHits.TryGetValue("clip:1", out var hit)
                ? [new ProviderResult(Row("clip:1", "Signature", "clip:1", hit.Alias), hit.Match)] : []);
        var engine = new SearchEngine([provider], new UsageStore(_dir.File("usage.json")), book, settings);

        var rows = engine.Search(Query.Parse("sig"), TestData.Snapshot());

        Assert.Equal(["Top hit", "Signature"], rows.Select(r => r.Title));
        Assert.Equal("Signature", engine.Search(Query.Parse("sig"), TestData.Snapshot(), SearchScope.Clipboard)[0].Title);
        Assert.Empty(engine.Search(Query.Parse("xyz"), TestData.Snapshot()));

        book.Add("note", "clip:2");
        Assert.Equal(["clip:2"], provider.Added);
        Assert.Equal("One", engine.DescribeAlias("x:1"));
    }

    [Fact]
    public void An_alias_row_for_a_result_Search_already_returned_shows_once()
    {
        var settings = TestData.Settings(_dir, """{ "aliases": { "kk": "cmd:k" } }""");
        var book = TestData.Aliases(settings);
        var provider = new FakeProvider(ResultKind.Command,
            context => [new(Row("k", "Kill", "cmd:k", "kk"), context.WithAlias("cmd:k", default, out _))],
            context => [new(Row("k", "Kill", "cmd:k", "kk"), new TextMatch(MatchQuality.Exact, 1000))]);
        var engine = new SearchEngine([provider], new UsageStore(_dir.File("usage.json")), book, settings);

        Assert.Single(engine.Search(Query.Parse("kk"), TestData.Snapshot()), r => !r.IsHeader);
    }

    [Fact]
    public void A_file_alias_finds_the_file_whatever_its_name_while_it_exists()
    {
        const string report = @"C:\Docs\Report.docx", gone = @"C:\Docs\gone.txt";
        var book = Book($$"""{ "aliases": { "rep": "path:{{report.Replace(@"\", @"\\")}}", "old": "path:{{gone.Replace(@"\", @"\\")}}" } }""");
        var existence = new PathExistence(path => path == gone ? PathState.Missing : PathState.File);
        var provider = new FileSearchProvider(new IndexClient(), new ShellIndex(new StaWorker("test"))) { Existence = existence };

        Assert.Empty(provider.AliasResults(Context("rep", book)));   // not checked yet: the check runs in the background
        Assert.True(SpinWait.SpinUntil(() => existence.Get(report) is not null && existence.Get(gone) is not null, TimeSpan.FromSeconds(5)));

        var row = Assert.Single(provider.AliasResults(Context("rep", book)));
        Assert.Equal("Report.docx", row.Item.Title);
        Assert.Equal("rep", row.Item.MatchedAlias);
        Assert.Equal("path:" + report, row.Item.AliasKey);
        Assert.Equal(MatchQuality.Exact, row.Match.Quality);
        Assert.Empty(provider.AliasResults(Context("old", book)));
        Assert.Equal("Report.docx", provider.DescribeAlias("path:" + report));
        Assert.Null(provider.DescribeAlias("path:" + gone));
    }

    [Fact]
    public void An_Explorer_tab_shares_its_folders_alias()
    {
        var explorer = TestData.Window("Projects", "explorer", "12");
        var wm = TestData.Snapshot(explorer);
        var book = Book("""{ "aliases": { "pj": "path:C:\\Work\\Projects" } }""");
        var provider = new ExplorerTabSearchProvider(new GlazeClient(), new WindowIdentity(), NewActions(), new ExplorerTabs(new StaWorker("test")))
        {
            Tabs = [new ExplorerTab(explorer.Handle, 1, @"c:\work\projects", "Projects", true)],
        };

        var tab = Assert.Single(provider.Search(Context("pj", book, wm))).Item;

        Assert.Equal("pj", tab.MatchedAlias);
        Assert.Equal(@"path:c:\work\projects", tab.AliasKey);
        Assert.Equal(["pj"], book.AliasesFor(tab.AliasKey!));
    }

    [Fact]
    public void A_window_of_no_known_app_takes_aliases_by_its_process()
    {
        var notepad = TestData.Window("notes.txt - Notepad", "Notepad");
        var wm = TestData.Snapshot(notepad, TestData.Window("Inbox", "outlook"));
        var book = Book("""{ "aliases": { "zq": "win:notepad" } }""");
        var provider = new WindowSearchProvider(new WindowIdentity(), NewActions(), aliases: book);

        var row = Assert.Single(provider.Search(Context("zq", book, wm))).Item;
        Assert.Equal("notes.txt - Notepad", row.Title);
        Assert.Equal("zq", row.MatchedAlias);
        Assert.Equal("win:notepad", row.AliasKey);
        Assert.Equal("Notepad", row.AliasTitle);

        var off = Book("""{ "aliasesEverywhere": false, "aliases": { "zq": "win:notepad" } }""");
        var offProvider = new WindowSearchProvider(new WindowIdentity(), NewActions(), aliases: off);
        Assert.Empty(offProvider.Search(Context("zq", off, wm)));
        Assert.Null(Assert.Single(offProvider.Search(Context("notes", off, wm))).Item.AliasKey);
    }

    [Fact]
    public void A_page_alias_finds_its_open_tab_or_opens_the_page()
    {
        var chrome = TestData.Window("Google Chrome", "chrome", "12");
        var wm = TestData.Snapshot(chrome);
        var settings = TestData.Settings(_dir, """{ "aliases": { "rel": "url:https://example.com/releases/2026/", "mail": "url:mail.example.org" } }""");
        var book = TestData.Aliases(settings);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), NewActions(), settings)
        {
            Tabs =
            [
                new(chrome, 1, "1.1", "Release notes", IsActive: true, Url: "example.com/releases/2026"),
                new(chrome, 1, "1.2", "Team wiki"),
            ],
        };

        var tab = Assert.Single(provider.Search(Context("rel", book, wm))).Item;
        Assert.Equal("Release notes", tab.Title);
        Assert.Equal("rel", tab.MatchedAlias);
        Assert.Equal("url:https://example.com/releases/2026/", tab.AliasKey); // the saved target, so Aliases › lists it
        Assert.Empty(provider.AliasResults(Context("rel", book, wm)));       // open: the tab is the result

        var page = Assert.Single(provider.AliasResults(Context("mail", book, wm))).Item;
        Assert.Equal("mail.example.org", page.Title);
        Assert.Equal("mail", page.MatchedAlias);
        Assert.Equal("Open", page.Actions(default)[0].Title);
        Assert.Equal("https://mail.example.org", BrowserTabSearchProvider.PageAddress("url:mail.example.org"));
        Assert.Null(Assert.Single(provider.Search(Context("team", book, wm))).Item.AliasKey); // an inactive tab: no URL, no alias
    }
}
