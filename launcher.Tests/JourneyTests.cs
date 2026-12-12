namespace GlazeLauncher.Tests;

/// <summary>
/// The whole search journey (roadmap S4): what was found, in what order, what Enter selects and what running it did, each
/// failure named apart (a missing candidate, a wrong rank, a wrong selection, a failed action), so a later change can say
/// which part it improved. From All and from Help. Synthetic data; nothing real runs.
/// </summary>
public sealed class JourneyTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    internal enum Outcome { Ok, MissingCandidate, WrongRank, WrongSelection, FailedAction }

    /// <summary>One step of a journey: the rows shown, the row Enter is on, and what Enter did.</summary>
    internal sealed record Journey(List<ResultItem> Rows, int Selected, string? Ran, Exception? Failed)
    {
        public IReadOnlyList<string> Ids => Rows.Where(r => !r.IsHeader).Select(r => r.Id).ToList();
        public string? SelectedId => Selected >= 0 ? Rows[Selected].Id : null;

        public Outcome For(string expected)
        {
            var ids = Ids;
            if (!ids.Contains(expected)) return Outcome.MissingCandidate;
            if (ids[0] != expected) return Outcome.WrongRank;
            if (SelectedId != expected) return Outcome.WrongSelection;
            return Failed is not null || Ran != expected ? Outcome.FailedAction : Outcome.Ok;
        }
    }

    private readonly List<string> _ran = [];

    private ResultItem Item(string title, string id, bool fails = false) => new()
    {
        Id = id,
        Title = title,
        UsageKey = id,
        Actions = _ => [new ResultAction("Open", "", () =>
        {
            if (fails) throw new InvalidOperationException("the program is gone");
            _ran.Add(id);
            return Task.CompletedTask;
        })],
    };

    /// <summary>A provider matching titles (and the user's aliases) the way the real ones do.</summary>
    private sealed class Titles(ResultKind kind, Func<IReadOnlyList<ResultItem>> items) : ISearchProvider
    {
        public int Priority => 0;
        public ResultKind Kind => kind;

        public IEnumerable<ProviderResult> Search(SearchContext context)
        {
            if (context.IsHome) yield break;
            foreach (var item in items())
            {
                var match = context.WithAlias(item.UsageKey, context.Match(item.Title), out _);
                if (match.Found && !context.Hides(match)) yield return new ProviderResult(item, match);
            }
        }
    }

    /// <summary>A plugin search that never answers in time (its errors are caught by the engine).</summary>
    private sealed class TimingOut : FakeProvider, IScopedProvider
    {
        public TimingOut() : base((ResultKind)(PluginKinds.Base + 70), _ => throw new TimeoutException("no answer")) { }
        public ScopeInfo ScopeInfo { get; } = new((SearchScope)(PluginKinds.Base + 70), "Slow plugin", null, "Search…");
        public string Key => "slow:search";
        public string SectionTitle => "Slow plugin";
        public int SectionSize => 3;
        public bool HasMore => false;
    }

    private (SearchEngine Engine, List<ResultItem> Files) Engine(string? json = null)
    {
        var files = new List<ResultItem>();
        var apps = new List<ResultItem>
        {
            Item("Visual Studio Code", "app:code"), Item("Outlook", "app:outlook"), Item("Copilot", "app:copilot"),
            Item("Broken Tool", "app:broken", fails: true),
        };
        var settings = TestData.Settings(_dir, json);
        return (new SearchEngine([new Titles(ResultKind.App, () => apps), new Titles(ResultKind.File, () => files)],
            TestData.Usage(_dir), TestData.Aliases(settings), settings, () => [new TimingOut()]), files);
    }

    /// <summary>Types <paramref name="text"/>, lets <paramref name="late"/> happen (a provider answering after the first
    /// rows), refreshes like the window does, then presses Enter.</summary>
    private Journey Run(SearchEngine engine, string text, Action? late = null)
    {
        var tracker = new SelectionTracker();
        var wm = TestData.Snapshot();
        var rows = engine.Search(Query.Parse(text), wm);
        int selected = tracker.Choose(rows, null, keepSelection: false);
        if (late is not null)
        {
            late();
            var before = selected >= 0 ? rows[selected] : null;
            rows = engine.Search(Query.Parse(text), wm);
            selected = tracker.Choose(rows, before, keepSelection: true);
        }
        _ran.Clear();
        Exception? failed = null;
        if (selected >= 0 && !rows[selected].IsHint)
        {
            try { rows[selected].Actions(new ActionContext(wm, null))[0].Run!().GetAwaiter().GetResult(); }
            catch (Exception e) { failed = e; }
        }
        return new Journey(rows, selected, _ran.LastOrDefault(), failed);
    }

    [Fact]
    public void A_short_app_query_runs_the_app()
    {
        var (engine, _) = Engine();
        Assert.Equal(Outcome.Ok, Run(engine, "co").For("app:copilot"));          // the title that starts with it
        Assert.Equal(Outcome.Ok, Run(engine, "outl").For("app:outlook"));
    }

    [Fact]
    public void An_alias_runs_its_target()
    {
        var (engine, _) = Engine("""{ "aliases": { "mail": "app:outlook" } }""");
        Assert.Equal(Outcome.Ok, Run(engine, "mail").For("app:outlook"));
    }

    [Fact]
    public void A_file_arriving_late_never_changes_what_Enter_runs()
    {
        var (engine, files) = Engine();
        // "cop" finds Copilot; a file "copy-notes.txt" arrives 40 ms later: Copilot stays selected and runs.
        var journey = Run(engine, "cop", late: () => files.Add(Item("copy-notes.txt", "file:copy-notes")));
        Assert.Contains("file:copy-notes", journey.Ids);
        Assert.Equal(Outcome.Ok, journey.For("app:copilot"));
    }

    [Fact]
    public void A_late_file_replaces_an_automatic_hint_only()
    {
        var (engine, files) = Engine("""{ "search": { "featureSuggestions": true } }""");
        // Nothing ordinary yet: the "How to…" hint is alone and selected; the matching file arrives and takes Enter.
        var journey = Run(engine, "send this window to the other screen",
            late: () => files.Add(Item("Send this window to the other screen.docx", "file:doc")));
        Assert.Equal(Outcome.Ok, journey.For("file:doc"));
    }

    [Fact]
    public void A_plugin_that_times_out_breaks_nothing()
    {
        var (engine, _) = Engine();
        Assert.Equal(Outcome.Ok, Run(engine, "outlook").For("app:outlook"));
    }

    [Fact]
    public void Each_failure_is_named_apart()
    {
        var (engine, _) = Engine();
        Assert.Equal(Outcome.MissingCandidate, Run(engine, "teams").For("app:teams"));
        Assert.Equal(Outcome.WrongRank, Run(engine, "co").For("app:code"));
        Assert.Equal(Outcome.FailedAction, Run(engine, "broken").For("app:broken"));
        var journey = Run(engine, "co");
        Assert.Equal(Outcome.WrongSelection, (journey with { Selected = journey.Rows.FindIndex(r => r.Id == "app:code") }).For("app:copilot"));
    }

    [Fact]
    public void Hash_and_bang_in_All_keep_their_own_routes()
    {
        using var all = new OrdinaryAll("""{ "search": { "featureSuggestions": true } }""");
        Assert.Null(all.Search("#3"));                     // the window's actions, not a search
        Assert.Null(all.Search("#move this window to another workspace"));
        Assert.Equal(SearchScope.Keys, all.Engine.ForPrefix('!'));
        Assert.Empty(OrdinaryAll.Offers(all.Search("!move window")));
    }

    // ---- Help ----

    private static (List<ResultItem> Rows, FeatureDefinition? Top) Help(string text, FeatureContext? context = null,
        IReadOnlyList<FeatureDefinition>? features = null)
    {
        features ??= FeatureCatalog.BuiltIn;
        var rows = HelpSearch.Rows(features, context ?? FeatureContext.Everything, text, null).Where(r => !r.IsHeader).ToList();
        var top = rows.Count == 0 ? null : features.FirstOrDefault(f => HelpSearch.RowPrefix + f.Id == rows[0].Id);
        return (rows, top);
    }

    [Theory]
    [InlineData("send this program to another desktop", "window.move")]   // a paraphrase
    [InlineData("transfre this window to another workspace", "window.move")] // a misspelling
    [InlineData("clipbaord history", "clipboard.find")]
    [InlineData("search inside this folder", "file.inside")]                 // W1: the # row, from Help
    [InlineData("go back to the window i was using before the call", "window.recent")]   // W2
    [InlineData("list the windows on a workspace from the bar", "bar.workspace")]          // W10, steps in the bar
    [InlineData("find the window of a busy process", "bar.process")]                // W11
    [InlineData("go from the pull request to my local checkout", "tab.review")]       // W6
    [InlineData("save what's open so i can come back later", "project.save")]        // W7
    [InlineData("reopen my project", "project.resume")]                             // W7
    public void Help_finds_the_feature_and_only_prepares_it(string text, string expected)
    {
        var (rows, top) = Help(text);
        Assert.Equal(expected, top?.Id);
        // Every route only prepares a view: a scope, an action list at a row, a setting, the keys, or steps to read.
        Assert.Contains(top!.Route.GetType(), new[] { typeof(FeatureRoute.Scope), typeof(FeatureRoute.FrontActions),
            typeof(FeatureRoute.ResultActions), typeof(FeatureRoute.LauncherSetting), typeof(FeatureRoute.Keys), typeof(FeatureRoute.Instructions) });
        Assert.All(rows, r => Assert.Empty(r.Actions(new ActionContext(TestData.Snapshot(), null))));
    }

    [Fact]
    public void Help_explains_a_feature_that_is_off_or_has_no_window_in_front()
    {
        var noFiles = new FeatureContext(Scopes.List.Select(s => s.Scope).Where(s => s != SearchScope.Files).ToHashSet(), true, true, true);
        var (rows, top) = Help("find zip files", noFiles);
        Assert.Equal("file.extension", top?.Id);
        Assert.Contains("turned off", rows[0].Subtitle);
        Assert.Equal("Not available now", HelpSearch.Verb(top!, top!.StateIn(noFiles).State));

        var noFront = new FeatureContext(Scopes.List.Select(s => s.Scope).ToHashSet(), FrontWindow: false, GlazeWm: true, WebSearch: true);
        (rows, top) = Help("send this window to another workspace", noFront);
        Assert.Equal("window.move", top?.Id);
        Assert.Contains("# list is turned off", rows[0].Subtitle);
    }

    [Fact]
    public void Help_without_a_plugin_simply_has_no_row_for_it()
    {
        var plugin = new ScopeInfo((SearchScope)(PluginKinds.Base + 80), "VS Code", null, "Search VS Code…");
        Assert.Equal("plugin." + (PluginKinds.Base + 80), Help("search vs code", features: FeatureCatalog.For([plugin])).Top?.Id);
        var (rows, top) = Help("search vs code", features: FeatureCatalog.For([]));
        Assert.NotEqual("plugin." + (PluginKinds.Base + 80), top?.Id);
        Assert.DoesNotContain(rows, r => r.Id.StartsWith(HelpSearch.RowPrefix + "plugin.", StringComparison.Ordinal));
    }
}
