namespace GlazeLauncher.Tests;

public sealed class ReleaseAuditTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void OffAndReset()
    {
        using var dir = new TempDir();
        using var u = TestData.Usage(dir);
        u.Load(); u.Learning = () => false; u.Diagnostics = () => true;
        u.Record(new Pick("app:x", null, ResultKind.App, "11"), new PickContext("auditphrase", SearchScope.All, 2, 5));
        u.ResetLearned();
        Assert.Equal(0, u.LearnedCounts.Pairs);
        Assert.Empty(u.ReadPicks());
    }
    [Fact]
    public void PrivateTab()
    {
        using var dir = new TempDir();
        using var u = TestData.Usage(dir); u.Load();
        u.Diagnostics = () => true;
        var h = TestData.Window("Private", "msedge", "12");
        var wm = TestData.Snapshot(h);
        var g = new GlazeClient();
        var identity = new WindowIdentity();
        var a = new Actions(g, u, identity);
        var provider = new BrowserTabSearchProvider(g, identity, a)
        {
            Tabs = [new(h, 1, "t", "Synthetic private marker", true, "https://example.org/hidden?mode=demo", new WindowProfile(null, null, true))]
        };
        var engine = new SearchEngine([provider], u, TestData.Aliases(TestData.Settings(dir)));
        var row = engine.Search(Query.Parse("synthetic"), wm).First(i => !i.IsHeader);
        Assert.True(row.NoHistory);
        Assert.Null(row.AliasKey);
        Assert.Null(RankingActions.Menu(u, row, "synthetic", true));
        var act = row.Actions(new ActionContext(wm, null)).First();
        a.Commit(row, act, wm, new PickContext("synthetic", SearchScope.All, 1, 1));
        u.Save();
        using var db = new RankingDb(u.DatabasePath); db.Open();
        Assert.DoesNotContain(db.LoadScores(), s => s.Key.Contains("/hidden?mode=demo") || s.Key.Contains("Synthetic private marker"));
        Assert.Empty(db.ReadPicks());
        Assert.Empty(db.LoadScores());
    }
    [Fact]
    public void LongQuery()
    {
        using var dir = new TempDir(); using var u = TestData.Usage(dir);
        string first = "release plan alpha", second = "release plan beta";
        var p = new FakeProvider(ResultKind.App, c => new[] { "Release plan alpha release plan beta", "Release plan beta" }.Select(t => new ProviderResult(TestData.Item(t), c.Match(t))));
        var e = new SearchEngine([p], u, TestData.Aliases(TestData.Settings(dir)));
        string Best() => e.Search(Query.Parse(second), TestData.Snapshot()).First(i => !i.IsHeader).Title;
        Assert.Equal("Release plan beta", Best());
        for (int i = 0; i < 3; i++) u.Record(new Pick("Release plan alpha release plan beta", null, ResultKind.App, "11"), new PickContext(first, SearchScope.All, 1, 1));
        Assert.Equal("Release plan beta", Best());
        u.Pin(first, "app:different", ResultKind.App);
        Assert.False(u.IsPinned(second, "app:different"));
    }
    [Fact]
    public async Task ProjectPreviewChanges()
    {
        using var dir = new TempDir(); var world = new FakeWorld(); var opener = new FakeOpener();
        var svc = new ProjectService(() => true, new ProjectStore(dir.File("p.json")), world, opener, TimeSpan.Zero);
        var p = svc.Store.Add("Demo", [ProjectMember.OfFolder(@"C:\first"), ProjectMember.OfFolder(@"C:\second")])!;
        world.OpenFolders[@"C:\second"] = 1;
        var action = svc.ResumeActions(p.Id, new ActionContext(world.Now, null))[0];
        Assert.Equal("Open missing (1)", action.Title);
        world.OpenFolders.Clear();
        await action.Run!();
        Assert.Equal(@"folder:C:\first", Assert.Single(opener.Log));
    }
    [Fact]
    public async Task ProjectRepeat()
    {
        using var dir = new TempDir(); var world = new FakeWorld(); var opener = new FakeOpener();
        var svc = new ProjectService(() => true, new ProjectStore(dir.File("p.json")), world, opener, TimeSpan.Zero);
        var p = svc.Store.Add("Demo", [ProjectMember.OfFolder(@"C:\first")])!;
        await svc.OpenMissing(p.Id); await svc.OpenMissing(p.Id);
        Assert.Equal(@"folder:C:\first", Assert.Single(opener.Log));
    }
    [Fact]
    public async Task PendingProjectMembersAreNotSentTwice()
    {
        using var dir = new TempDir();
        var world = new FakeWorld();
        var opener = new FakeOpener();
        var service = new ProjectService(() => true, new ProjectStore(dir.File("p.json")), world, opener, TimeSpan.Zero);
        var project = service.Store.Add("Demo", [ProjectMember.OfFolder(@"C:\first")])!;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        opener.Pending = release.Task;
        var first = service.OpenMissing(project.Id);
        Assert.False(first.IsCompleted);
        await service.OpenMissing(project.Id);
        release.SetResult();
        await first;
        Assert.Single(opener.Log);
        world.OpenFolders[@"C:\first"] = 1;
        Assert.Equal(MemberState.Open, service.Status(project.Members.First(), new ActionContext(world.Now, null)).State);
    }

    [Fact]
    public void Vocabulary()
    {
        (string q, string expected)[] examples = [
        ("how do I get this app onto my other display","window.monitor"),
        ("move the app behind this box to desktop 2","window.move"),
        ("pull the other window to where I am","window.bring"),
        ("where did my Edge page go","tab.find"),
        ("take me back to what I was doing","window.recent"),
        ("why is this result first","search.ranking"),
        ("hide this item from recent","search.forget"),
        ("can I give an app a shorter name","search.alias"),
        ("keep this result on the home screen","search.pin"),
        ("can I get just the zip files","file.extension"),
        ("show me the newest downloads first","file.sort"),
        ("only search the folder I have open","file.inside"),
        ("how can I make the search box wider","settings.width"),
        ("set a countdown for lunch","bar.timer"),
        ("which app is eating my memory","bar.memory"),
        ("open the window using all this CPU","bar.process"),
        ("get the text I copied a minute ago","clipboard.find"),
        ("paste without the fonts","clipboard.plain"),
        ("go from a pull request to my code","tab.review"),
        ("get all my project windows back","project.resume")
        ];
        int first = 0, three = 0;
        foreach (var (q, id) in examples)
        {
            var list = FeatureBenchmarkTests.HelpRows(FeatureCatalog.BuiltIn, q).Take(3).ToList();
            if (list.FirstOrDefault() == id) first++;
            if (list.Contains(id)) three++;
            output.WriteLine($"{id}: {string.Join(",", list)}");
        }
        output.WriteLine($"first={first} three={three} of {examples.Length}");
        Assert.True(first >= 19 && three == examples.Length);
    }
    [Theory]
    [InlineData("*.zip sort:modified")]
    [InlineData("*.zip sort:size")]
    public void ExplicitSort(string q)
    {
        using var dir = new TempDir(); using var u = TestData.Usage(dir);
        var files = new FakeProvider(ResultKind.File, TestData.Hit("Newest.zip", id: "path:new") with { SortedAt = 0 },
            TestData.Hit("Old.zip", id: "path:old") with { SortedAt = 1 });
        var e = new SearchEngine([files], u, TestData.Aliases(TestData.Settings(dir)));
        string Top() => e.Search(Query.Parse(q), TestData.Snapshot(), SearchScope.Files).First(r => !r.IsHeader).Title;
        Assert.Equal("Newest.zip", Top());
        for (int i = 0; i < 3; i++) u.Record(new Pick("path:old", null, ResultKind.File, "11"), new PickContext(q, SearchScope.Files, 2, 2));
        Assert.Equal("Newest.zip", Top());
        u.Pin(q, "path:old", ResultKind.File);
        var rows = e.Search(Query.Parse(q), TestData.Snapshot(), SearchScope.Files,
            TopHold.For(false, false, "path:old", q, q, true, null)).Where(r => !r.IsHeader).ToArray();
        Assert.Equal("Newest.zip", rows[0].Title);
        Assert.Contains("Sorted by", rows[1].Why);
        Assert.DoesNotContain(RankingActions.Menu(u, rows[1], q, true)!.Children!(), action => action.Title.StartsWith("Pin first"));
    }
    [Fact]
    public void CopilotProfileIdentity()
    {
        using var dir = new TempDir(); using var u = TestData.Usage(dir);
        var a = TestData.Window("Edge 1", "msedge", "12");
        var b = TestData.Window("Edge 2", "msedge", "13");
        var tabs = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), TestData.Actions(dir))
        {
            Tabs = [new(a,1,"a","Copilot A",true,"https://example.org/copilot",new WindowProfile("Default","Work",false)),
                new(b,2,"b","Copilot B",true,"https://example.org/copilot",new WindowProfile("Profile 2","Home",false))]
        };
        var engine = new SearchEngine([tabs], u, TestData.Aliases(TestData.Settings(dir)));
        var wm = TestData.Snapshot(a, b);
        ResultItem[] Rows() => engine.Search(Query.Parse("cop"), wm, SearchScope.Tabs).Where(i => !i.IsHeader).ToArray();
        var rows = Rows(); Assert.Equal(2, rows.Length);
        Assert.NotEqual(rows[0].ItemKey, rows[1].ItemKey);
        u.Pin("cop", rows[1].ItemKey, ResultKind.Tab);
        Assert.Equal(rows[1].Id, Rows()[0].Id);
        Assert.False(u.IsPinned("cop", rows[0].ItemKey));
    }
    [Fact]
    public async Task JoinedEdge()
    {
        using var dir = new TempDir(); using var u = TestData.Usage(dir); u.Load();
        using var s = TestData.Settings(dir);
        var pipe = "GlazeLauncher.Plugins.Test." + Guid.NewGuid().ToString("N");
        using var host = new PluginHost(s, PluginServices.None, pipeName: pipe);
        host.Start();
        await using var plugin = await FakePlugin.ConnectAsync(pipe);
        await plugin.InitializeAsync("""
        {"protocolVersion":1,"capabilities":{"identity":1},"plugin":{"id":"browser","name":"Browser extension","instance":"Edge","pid":4242},
         "supersedes":["browserTabs"],
         "searches":[{"id":"tabs","title":"Open tabs","chip":"Open tabs","mode":"push","scope":"tabs","types":["tab"]}],
         "types":[{"id":"tab","extends":"url","actions":[{"id":"switch","title":"Switch to tab"}]}]}
        """);
        var edge = TestData.Window("Edge browser", "msedge", "13"); var win = TestData.Window("GitHub Copilot", "github", "12");
        var wm = TestData.Snapshot(edge, win);
        await plugin.PushAsync("tabs", $$$"""
        [{"id":"1","type":"tab","title":"Copilot","url":"https://example.org/chat","window":{"hwnd":{{{edge.Handle}}} }},
        {"id":"2","type":"tab","title":"Synthetic","private":true,"url":"https://example.org/private-demo"}]
        """);
        for (int i = 0; i < 100 && host.Rows("browser", "tabs").Count != 2; i++) await Task.Delay(15);
        Assert.True(host.Rows("browser", "tabs").Single(i => i.Item.Id == "2").Item.Private);
        var identity = new WindowIdentity(); var a = new Actions(new GlazeClient(), u, identity);
        var e = new SearchEngine([new WindowSearchProvider(identity, a)], u, TestData.Aliases(s), s, () => host.Providers);
        var w = e.Search(Query.Parse("cop"), wm).Single(i => i.Title == "GitHub Copilot");
        for (int i = 0; i < 4; i++) u.Record(new Pick(w.ItemKey, w.GroupKey, ResultKind.Window, "11"), new PickContext("cop", SearchScope.All, 2, 2));
        string? top = null, alt = null; string prev = "";
        foreach (var q in new[] { "co", "cop", "copi", "copil", "copilo", "copilot" })
        {
            var list = e.Search(Query.Parse(q), wm, SearchScope.All, TopHold.For(false, false, top, prev, q, true, alt)).Where(i => !i.IsHeader).Take(2).ToList();
            output.WriteLine(q + " " + string.Join(" / ", list.Select(i => i.Title)));
            Assert.Contains(list, i => i.Title == "Copilot");
            Assert.Contains(list, i => i.Title == "GitHub Copilot");
            (top, alt, prev) = (e.LastTopId, e.LastAlternativeId, q);
        }
        var row = e.Search(Query.Parse("synthetic"), wm).First(i => !i.IsHeader);
        Assert.True(row.NoHistory);
        Assert.Null(row.AliasKey);
        a.Commit(row, row.Actions(new ActionContext(wm, null)).First(), wm, new PickContext("synthetic", SearchScope.All, 1, 1));
        u.Save();
        using var db = new RankingDb(u.DatabasePath); db.Open();
        Assert.DoesNotContain(db.LoadScores(), r => r.Key.Contains("private-demo"));
    }
    [Fact]
    public void ResetWriteFailure()
    {
        using var dir = new TempDir();
        using (var u = TestData.Usage(dir))
        {
            u.Load();
            u.Pin("report", "app:example", ResultKind.App);
            u.Save();
            using var db = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = u.DatabasePath, Pooling = false }.ToString());
            db.Open();
            void Execute(string sql)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            Execute("CREATE TRIGGER fail_write BEFORE DELETE ON queries BEGIN SELECT RAISE(ABORT,'simulated failure'); END");
            u.ResetLearned();
            u.Diagnostics = () => true;
            u.Record(new Pick("app:next", null, ResultKind.App, null), new PickContext("next", SearchScope.All, 1, 2));
            u.Save();
            Assert.True(u.SaveFailed);
            u.Pin("report", "app:replacement", ResultKind.App);
            u.Save();
            Assert.True(u.SaveFailed);
            Assert.False(u.IsPinned("report", "app:example"));
            Execute("DROP TRIGGER fail_write");
            u.Save();
            Assert.False(u.SaveFailed);
        }
        using var next = TestData.Usage(dir);
        next.Load();
        Assert.False(next.IsPinned("report", "app:example"));
        Assert.True(next.IsPinned("report", "app:replacement"));
        Assert.Single(next.ReadPicks());
    }
    [Fact]
    public void ResetKeepsPinsAndEraseClearsEvenUnflushedChanges()
    {
        using var dir = new TempDir();
        using (var u = TestData.Usage(dir))
        {
            u.Load();
            u.Pin("long query for work", "app:keep", ResultKind.App);
            u.Diagnostics = () => true;
            u.Record(new Pick("app:x", null, ResultKind.App, "11"), new PickContext("search", SearchScope.All, 2, 5));
            u.ResetLearned(preservePins: true);
            u.Save();
        }
        using (var u = TestData.Usage(dir))
        {
            u.Load();
            Assert.True(u.IsPinned("long query for work", "app:keep"));
            Assert.Empty(Assert.Single(u.ReadPicks()).Query);
            u.Pin("more", "app:pending", ResultKind.App);
            u.ClearHistory();
            u.Save();
        }
        using var next = TestData.Usage(dir);
        next.Load();
        Assert.False(next.IsPinned("long query for work", "app:keep"));
        Assert.False(next.IsPinned("more", "app:pending"));
        Assert.Empty(next.ReadPicks());
        using var db = new RankingDb(next.DatabasePath);
        db.Open();
        Assert.Empty(db.LoadScores());
    }

    [Fact]
    public void OldPrefixesCanBeReviewedWithoutRemovingNewPins()
    {
        const string prefix = "release plan";
        using var dir = new TempDir();
        using (var u = TestData.Usage(dir))
        {
            u.Load();
            using var db = new RankingDb(u.DatabasePath);
            db.Open();
            var batch = new RankingChanges();
            batch.Pairs.Add(new PairRow(prefix, u.HashOf("app:old"), ResultKind.App, 5, DateTime.UtcNow.Ticks, 5, true));
            db.Write(batch);
        }
        using (var u = TestData.Usage(dir))
        {
            u.Load();
            Assert.Equal(prefix, Assert.Single(u.AmbiguousPins()));
            Assert.False(u.IsPinned(prefix, "app:old"));
            Assert.Null(u.ForQuery(prefix, true).Latched);
            u.Pin(prefix, "app:new", ResultKind.App);
            u.Pin(prefix + " שלום!", "app:other", ResultKind.App);
            u.RetireAmbiguousPins();
        }
        using var next = TestData.Usage(dir);
        next.Load();
        Assert.Empty(next.AmbiguousPins());
        Assert.True(next.IsPinned(prefix, "app:new"));
        Assert.True(next.IsPinned(prefix + " שלום!", "app:other"));
        Assert.False(next.IsPinned(prefix + " שלום", "app:other"));
        Assert.False(next.IsPinned(prefix, "app:other"));
    }

    [Fact]
    public void UnknownBrowserDoesNotChangeTheDiagnosticSequence()
    {
        using var dir = new TempDir();
        using var u = TestData.Usage(dir);
        u.Load();
        var where = new PickContext("query", SearchScope.All, 1, 1);
        u.Record(new Pick("app:ordinary", null, ResultKind.App, null), where);
        Assert.Empty(u.ReadPicks());
        u.Diagnostics = () => true;
        u.Record(new Pick("app:first", null, ResultKind.App, null), where);
        var wm = TestData.Snapshot(TestData.Window("Sensitive title", "msedge", "11"));
        var identity = new WindowIdentity();
        var actions = new Actions(new GlazeClient(), u, identity);
        var engine = new SearchEngine([new WindowSearchProvider(identity, actions)], u, TestData.Aliases(TestData.Settings(dir)));
        var row = engine.Search(Query.Parse("sensitive"), wm).First(r => !r.IsHeader);
        Assert.True(row.NoHistory);
        actions.Commit(row, row.Actions(new ActionContext(wm, null)).First(), wm, where);
        u.Record(new Pick("app:second", null, ResultKind.App, null), where);
        var log = u.ReadPicks();
        Assert.Equal(2, log.Count);
        Assert.Equal(log[0].Item, log[1].PreviousItem);
    }

    private sealed class FakeWorld : IProjectWorld
    {
        public readonly List<CandidateSource> Sources = [];
        public readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> OpenFolders = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> OpenPages = [];
        public bool EditorsKnown = true;

        public WmSnapshot Now => TestData.Snapshot();
        public bool FolderExists(string path) => !Missing.Contains(path);
        public bool EditorInstalled => true;

        private static IReadOnlyList<OpenTarget> Targets(int count, string where) =>
            Enumerable.Range(0, count).Select(i => new OpenTarget($"{where} · ws 1{i}",
                new ResultAction("Switch to it", Glyphs.Switch, () => Task.CompletedTask))).ToList();

        public IReadOnlyList<OpenTarget> FolderTargets(string path, ActionContext ctx) => Targets(OpenFolders.GetValueOrDefault(path), "Explorer");
        public IReadOnlyList<OpenTarget>? EditorTargets(string folder, ActionContext ctx) => EditorsKnown ? [] : null;
        public string? PageProblem(ProjectMember page) => null;

        public IReadOnlyList<OpenTarget>? PageTargets(ProjectMember page, ActionContext ctx, out string? unknown)
        {
            unknown = null;
            return Targets(OpenPages.GetValueOrDefault(page.Url!), "Edge");
        }

        public IReadOnlyList<CandidateSource> Candidates(ActionContext ctx) => Sources;
    }

    private sealed class FakeOpener : IProjectOpener
    {
        public readonly List<string> Log = [];

        public Task Pending = Task.CompletedTask;

        private Task Open(string key)
        {
            Log.Add(key);
            return Pending;
        }

        public Task OpenFolder(string path) => Open("folder:" + path);
        public Task OpenEditor(string folder) => Open("editor:" + folder);
        public Task OpenPage(ProjectMember page) => Open("page:" + page.Url);
    }
}
