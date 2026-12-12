namespace GlazeLauncher.Tests;

/// <summary>Saved projects (roadmap W7): the store, which pages may be kept, the Save checklist and the dry run, with a
/// fake desktop and opener. Paths and addresses are made up.</summary>
public sealed class ProjectTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeWorld _world = new();
    private readonly FakeOpener _opener = new();
    private bool _enabled = true;

    public void Dispose() => _dir.Dispose();

    private ProjectStore Store() => new(_dir.File("projects.json"));

    private ProjectService Service(ProjectStore? store = null) =>
        new(() => _enabled, store ?? Store(), _world, _opener, TimeSpan.Zero);

    private static readonly ActionContext Ctx = new(TestData.Snapshot(), null);

    private static ProjectMember Page(string url) => ProjectMember.OfPage(url, "msedge", "Default");

    // ---- the store ----

    [Fact]
    public void A_project_round_trips_and_a_rename_keeps_its_id()
    {
        var store = Store();
        var saved = store.Add(" App ", [ProjectMember.OfFolder(@"C:\src\app"), ProjectMember.OfEditor(@"C:\src\app"),
            Page("https://github.com/octo/app/pull/7")])!;
        Assert.StartsWith("p-", saved.Id);

        var again = Store().Projects.Single();
        Assert.Equal(("App", saved.Id), (again.Name, again.Id));
        Assert.Equal(["folder", "editor", "page"], again.Members.Select(m => m.Kind));
        Assert.Equal("1 folder, 1 editor, 1 page", again.Summary);

        Assert.True(store.Rename(saved.Id, "Renamed"));
        Assert.Equal(("Renamed", saved.Id), (Store().Projects[0].Name, Store().Projects[0].Id));
        Assert.True(store.Delete(saved.Id));
        Assert.Empty(Store().Projects);
    }

    [Fact]
    public void The_store_keeps_to_its_limits_and_drops_duplicates_and_bad_members()
    {
        var store = Store();
        var members = Enumerable.Range(0, 30).Select(i => ProjectMember.OfFolder($@"C:\src\app{i}")).ToList();
        members.Insert(1, ProjectMember.OfFolder(@"c:\SRC\app0\"));
        members.Insert(2, ProjectMember.OfFolder("relative"));
        members.Insert(3, Page("https://user:pw@github.com/"));
        var project = store.Add("Big", members)!;
        Assert.Equal(ProjectStore.MaxMembers, project.Members.Count);
        Assert.Equal(@"C:\src\app1", project.Members[1].Path);

        for (int i = 1; i < ProjectStore.MaxProjects; i++) Assert.NotNull(store.Add($"P{i}", [ProjectMember.OfFolder(@"C:\src\x")]));
        Assert.Null(store.Add("One too many", [ProjectMember.OfFolder(@"C:\src\x")]));
        Assert.Null(Store().Add("", [ProjectMember.OfFolder(@"C:\src\x")]));
    }

    [Fact]
    public void A_file_that_isnt_json_is_moved_aside_and_said_so()
    {
        File.WriteAllText(_dir.File("projects.json"), "{ not json");
        var store = Store();
        Assert.Empty(store.Projects);
        Assert.Contains("couldn't be read", store.Problem);
        Assert.Single(Directory.GetFiles(_dir.Path, "projects.json.bad-*"));
        Assert.NotNull(store.Add("Fresh", [ProjectMember.OfFolder(@"C:\src\app")]));
        Assert.Null(store.Problem);
    }

    [Fact]
    public void A_file_from_a_newer_version_is_read_but_never_written()
    {
        File.WriteAllText(_dir.File("projects.json"),
            """{"version":9,"projects":[{"id":"p-1","name":"Later","members":[{"kind":"folder","path":"C:\\src\\app"}],"colour":"red"}]}""");
        var store = Store();
        Assert.Equal("Later", store.Projects.Single().Name);
        Assert.Contains("newer", store.Problem);
        Assert.False(store.Rename("p-1", "Now"));
        Assert.Contains("\"version\":9", File.ReadAllText(_dir.File("projects.json")));
    }

    // ---- which pages may be kept ----

    [Theory]
    [InlineData("https://github.com/octo/app/pull/7?diff=split", null)]
    [InlineData("http://localhost:8080/docs#intro", null)]
    [InlineData("file:///C:/src/app/readme.html", "not a web page")]
    [InlineData("edge://settings", "not a web page")]
    [InlineData("https://me:secret@github.com/", "a user name or password is in its address")]
    [InlineData("https://github.com/login?code=abc", "a token or password is in its address")]
    [InlineData("https://example.com/cb#access_token=abc", "a token or password is in its address")]
    [InlineData("https://example.com/?API_KEY=1", "a token or password is in its address")]
    public void Pages_with_credentials_or_tokens_are_refused(string url, string? why) =>
        Assert.Equal(why, ProjectSafety.RefusePage(url));

    // ---- Save project… ----

    [Fact]
    public async Task The_checklist_starts_unchecked_Enter_toggles_and_Save_checked_stores_only_the_checked_rows()
    {
        _world.Sources.AddRange([
            new CandidateSource("folder", @"C:\src\app"),
            new CandidateSource("editor", @"C:\src\app"),
            new CandidateSource("page", "https://github.com/octo/app/pull/7", "msedge", "Default"),
            new CandidateSource("page", "https://github.com/octo/app", "msedge", "Default", Private: true),
            new CandidateSource("page", "https://github.com/login?token=x", "msedge", "Default"),
            new CandidateSource("page", "https://github.com/octo", "msedge", null),
            new CandidateSource("folder", @"c:\SRC\app\"),
        ]);
        var service = Service();
        var session = service.NewSave();

        var rows = service.Checklist(session, Ctx);
        Assert.Equal("Save checked (0)…", rows[0].Title);
        Assert.Equal(KeyChord.CtrlEnter, rows[0].Shortcut);
        Assert.Equal(["app", "VS Code · app", "github.com/octo/app/pull/7", "github.com/octo/app", "github.com/login?token=x", "github.com/octo"],
            rows.Skip(1).Select(r => r.Title));
        Assert.Equal(@"C:\src\app", rows[1].Detail);
        Assert.Equal("https://github.com/octo/app/pull/7 · msedge · Default", rows[3].Detail);
        Assert.All(rows.Skip(1).Take(3), r => Assert.True(r.Flags.HasFlag(ActionFlags.Toggle | ActionFlags.KeepOpen | ActionFlags.NoUsage)));
        Assert.Equal(["can't save: a private window", "can't save: a token or password is in its address", "can't save: its browser profile isn't known"],
            rows.Skip(4).Select(r => r.Detail));
        Assert.All(rows.Skip(4), r => Assert.True(r.IsInert));

        await rows[1].Run!();
        await rows[3].Run!();
        rows = service.Checklist(session, Ctx);
        Assert.Equal("Save checked (2)…", rows[0].Title);
        await rows[3].Run!();   // unchecked again
        rows = service.Checklist(session, Ctx);
        Assert.Equal("Save checked (1)…", rows[0].Title);

        Assert.True(rows[0].Input!("").Single().IsInert);
        var save = rows[0].Input!("  App  ").Single();
        Assert.Equal("Save \"App\"", save.Title);
        Assert.Equal("App", save.ThenQuery);
        await save.Run!();
        var project = Service().Store.Projects.Single();
        Assert.Equal(("App", @"C:\src\app"), (project.Name, project.Members.Single().Path));
        Assert.Contains("already", rows[0].Input!("app").Single().Title);
    }

    [Fact]
    public void Nothing_open_and_nothing_checked_say_so()
    {
        var service = Service();
        var rows = service.Checklist(service.NewSave(), Ctx);
        Assert.Equal("Nothing open to save", rows[1].Title);
        Assert.Equal("Nothing checked", rows[0].Input!("Name").Single().Title);
    }

    [Fact]
    public void Ctrl_Enter_stays_on_Save_checked_with_consistent_shortcuts()
    {
        var service = Service();
        var rows = ActionContract.Apply(service.Checklist(service.NewSave(), Ctx));
        Assert.Equal(KeyChord.CtrlEnter, rows[0].Shortcut);
        Assert.Same(rows[0], ResultAction.Find(rows, KeyChord.CtrlEnter, allowConfirm: false));
    }

    [Fact]
    public void The_hash_lists_Save_project_only_while_on_and_its_checklist_keeps_its_keys_to_itself()
    {
        var service = Service();
        _enabled = false;
        Assert.Null(service.SaveRow());
        _enabled = true;
        var row = service.SaveRow()!;
        Assert.Equal(("Save project…", "project.save"), (row.Title, row.Id));
        Assert.Null(ResultAction.Find([row], KeyChord.CtrlEnter, allowConfirm: false));   // Ctrl+Enter in the # list isn't Save checked
        Assert.Equal("Save checked (0)…", row.Children!()[0].Title);
    }

    // ---- resume ----

    private Project Saved(ProjectService service) => service.Store.Add("App",
    [
        ProjectMember.OfFolder(@"C:\src\app"),
        ProjectMember.OfFolder(@"C:\src\docs"),
        ProjectMember.OfFolder(@"C:\src\gone"),
        ProjectMember.OfEditor(@"C:\src\app"),
        Page("https://github.com/octo/app/pull/7"),
        Page("https://github.com/octo/app/issues"),
    ])!;

    [Fact]
    public void The_dry_run_says_what_is_open_missing_unavailable_or_unknown()
    {
        var service = Service();
        var project = Saved(service);
        _world.Missing.Add(@"C:\src\gone");
        _world.OpenFolders[@"C:\src\app"] = 1;
        _world.OpenPages["https://github.com/octo/app/issues"] = 2;
        _world.EditorsKnown = false;

        var states = project.Members.Select(m => service.Status(m, Ctx).State).ToList();
        Assert.Equal([MemberState.Open, MemberState.Missing, MemberState.Unavailable, MemberState.Unknown, MemberState.Missing,
            MemberState.Ambiguous], states);

        var rows = service.ResumeActions(project.Id, Ctx);
        Assert.Equal("Open missing (2)", rows[0].Title);
        Assert.True(rows[0].Flags.HasFlag(ActionFlags.Confirm));
        Assert.Equal("Press ↵ again to open 2 items", rows[0].ConfirmTitle);
        Assert.Equal(["app", "docs", "gone", "VS Code · app", "github.com/octo/app/pull/7", "github.com/octo/app/issues", "Rename…", "Delete project"],
            rows.Skip(1).Select(r => r.Title));
        Assert.StartsWith("open · Explorer", rows[1].Detail);
        Assert.Equal("project.member", rows[1].Id);
        Assert.True(rows[3].IsInert);
        Assert.StartsWith("the VS Code extension (0.2.0) isn't connected", rows[4].Detail);
        Assert.False(rows[4].IsInert);   // an unknown one can still be opened on its own
        Assert.Equal(2, rows[6].Children!().Count);
        Assert.True(rows[^1].Flags.HasFlag(ActionFlags.Destructive | ActionFlags.Confirm));
    }

    [Fact]
    public async Task Open_missing_opens_only_the_missing_ones_rechecking_each_and_a_second_run_opens_none()
    {
        var service = Service();
        var project = Saved(service);
        _world.Missing.Add(@"C:\src\gone");
        _world.OpenFolders[@"C:\src\app"] = 1;
        _world.EditorsKnown = false;
        // Opening a member makes it open, as the desktop would.
        _opener.Opened += key => { if (key.StartsWith("folder:")) _world.OpenFolders[key[7..]] = 1; else if (key.StartsWith("page:")) _world.OpenPages[key[5..]] = 1; };

        var outcome = ActionOutcome.Begin();
        await service.OpenMissing(project.Id);
        Assert.False(outcome.Failed);
        Assert.Equal([@"folder:C:\src\docs", "page:https://github.com/octo/app/pull/7", "page:https://github.com/octo/app/issues"], _opener.Log);
        Assert.Equal("Nothing missing", service.ResumeActions(project.Id, Ctx)[0].Title);
        Assert.Contains("last time: 3 opened", service.ResumeActions(project.Id, Ctx)[0].Detail);

        _opener.Log.Clear();
        await service.OpenMissing(project.Id);
        Assert.Empty(_opener.Log);
    }

    [Fact]
    public async Task A_failed_open_is_reported_and_the_project_isnt_counted_as_used()
    {
        var store = Store();
        var service = Service(store);
        var project = service.Store.Add("App", [ProjectMember.OfFolder(@"C:\src\app"), Page("https://github.com/octo/app")])!;
        _opener.Fail = "page:https://github.com/octo/app";
        var usage = TestData.Usage(_dir);
        var actions = new Actions(new GlazeClient(), usage, new WindowIdentity());
        var provider = new ProjectSearchProvider(service);
        var item = provider.Search(new SearchContext(Query.Parse("project app").ToLower(), TestData.Snapshot(), new Dictionary<string, double>(),
            AliasBook.NoHits, SearchScope.All)).Single(r => r.Item.Id == ProjectService.KeyOf(project)).Item;
        item.Kind = ResultKind.Command;

        var openMissing = item.Actions(Ctx)[0];
        await actions.Run(item, openMissing, Ctx.Wm);
        Assert.Equal(0, usage.Global(item.UsageKey));
        Assert.Contains("1 opened, 1 failed: github.com/octo/app (Edge is closed)", service.ResumeActions(project.Id, Ctx)[0].Detail);

        _opener.Fail = null;
        await actions.Run(item, item.Actions(Ctx)[0], Ctx.Wm);
        Assert.True(usage.Global(item.UsageKey) > 0);
    }

    // ---- in the launcher ----

    [Fact]
    public void Off_nothing_shows_and_on_Commands_lists_Save_project_and_the_projects_by_a_stable_key()
    {
        var service = Service();
        var project = Saved(service);
        var provider = new ProjectSearchProvider(service);
        SearchContext Context(string text, SearchScope scope = SearchScope.All) =>
            new(Query.Parse(text).ToLower(), TestData.Snapshot(), new Dictionary<string, double>(), AliasBook.NoHits, scope);

        _enabled = false;
        Assert.Empty(provider.Search(Context("project")));
        Assert.Empty(provider.Search(Context("", SearchScope.Commands)));

        _enabled = true;
        var listed = provider.Search(Context("", SearchScope.Commands)).Select(r => r.Item).ToList();
        Assert.Equal(["Save project…", "Project: App"], listed.Select(i => i.Title));
        Assert.All(listed, i => Assert.True(i.OpensActions));
        Assert.Equal("cmd:project:" + project.Id, listed[1].UsageKey);
        Assert.Equal(listed[1].UsageKey, listed[1].AliasKey);
        Assert.Equal("Project: App", provider.DescribeAlias(listed[1].UsageKey));

        service.Store.Rename(project.Id, "Renamed");
        var renamed = provider.Search(Context("renamed")).Single().Item;
        Assert.Equal(("Project: Renamed", listed[1].UsageKey), (renamed.Title, renamed.UsageKey));
        Assert.Empty(provider.Search(Context("")));   // All's home screen only shows them once used or pinned
    }

    [Fact]
    public void A_project_row_gets_Pin_to_Home_and_aliases_like_any_command()
    {
        using var settings = TestData.Settings(_dir);
        var service = Service();
        Saved(service);
        var engine = new SearchEngine([new ProjectSearchProvider(service)], TestData.Usage(_dir), TestData.Aliases(settings), settings);
        var row = engine.Search(Query.Parse("project app"), TestData.Snapshot()).First(r => r.Title == "Project: App");
        var ids = engine.ActionsFor(row, Ctx).Select(a => a.Id).ToList();
        Assert.Contains("home.pin", ids);
        Assert.Contains("alias.add", ids);
        Assert.Equal("project.openMissing", ids[0]);
    }

    // ---- fakes ----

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
        public string? Fail;
        public event Action<string>? Opened;

        private Task Open(string key)
        {
            if (key == Fail) throw new ActionFailedException("Edge is closed");
            Log.Add(key);
            Opened?.Invoke(key);
            return Task.CompletedTask;
        }

        public Task OpenFolder(string path) => Open("folder:" + path);
        public Task OpenEditor(string folder) => Open("editor:" + folder);
        public Task OpenPage(ProjectMember page) => Open("page:" + page.Url);
    }
}
