using System.Text.Json;

namespace GlazeLauncher.Tests;

public sealed class FreeWorkspaceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static AppEntry Editor => new() { Name = "Editor", Id = "editor", MatchIds = ["editor"] };

    public FreeWorkspaceTests() => WorkspaceGroups.LeftToRight = false;
    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("@free", "", false)]
    [InlineData("Editor @FREE", "Editor", false)]
    [InlineData("@free  editor", "editor", false)]
    [InlineData("@free *edit text", "edit text", true)]
    public void Free_is_a_standalone_target(string input, string text, bool loose)
    {
        var query = Query.Parse(input);
        Assert.True(query.FreeWorkspace);
        Assert.Null(query.WorkspaceToken);
        Assert.Equal(text, query.Text);
        Assert.Equal(loose, query.Loose);
        Assert.Equal("@free *edit text", Query.WithLoose("@free edit text"));
    }

    [Fact]
    public void Other_searches_are_unchanged()
    {
        Assert.Equal("me@free", Query.Parse("me@free").Text);
        Assert.Equal("@freedom", Query.Parse("@freedom").Text);
        Assert.Equal("@free", Query.Parse("@free", allowFree: false).Text);
        Assert.Equal(new Query("editor", "3"), Query.Parse("editor @3"));
    }

    [Fact]
    public void Skips_current_occupied_and_reserved_slots_and_wraps_on_one_monitor()
    {
        var wm = new WmSnapshot([TestData.Monitor(0, focus: true)], [TestData.Workspace("19", focus: true)],
            [TestData.Window("a", "editor", "10") with { State = "minimized" }]);
        Assert.Equal("12", FreeWorkspaces.Next(wm, name => name == "11"));
        var two = TestData.TwoMonitors(TestData.Window("a", "editor", "22"));
        Assert.Equal("23", FreeWorkspaces.Next(two.WithTarget(two.Monitors[1])));
        Assert.Equal("12", FreeWorkspaces.Next(two));
        Assert.Null(FreeWorkspaces.Next(WmSnapshot.Empty));
    }

    [Fact]
    public void Full_screen_never_spills_to_another_monitor()
    {
        var full = TestData.TwoMonitors(Enumerable.Range(0, 10).Select(i => TestData.Window("w" + i, "app", "1" + i)).ToArray());
        Assert.Null(FreeWorkspaces.Next(full));
        using var usage = TestData.Usage(_dir);
        var actions = new Actions(new GlazeClient { SendOverride = _ => throw new InvalidOperationException() }, usage, new WindowIdentity());
        var row = ActionKits.App(actions, Editor, [], new(full, null), freeWorkspace: true)[0];
        Assert.True(row.IsInert);
        Assert.Contains("No free workspace", row.Detail);
        Assert.Null(row.Then);
        Assert.True(TestData.Actions(_dir).OpenOnFree(Editor, full, false).IsInert);
    }

    private static JsonElement Tree(bool taken) => JsonSerializer.SerializeToElement(new
    {
        monitors = new[] { new { x = 0, y = 0, hasFocus = true, children = new object[]
        {
            new { type = "workspace", name = "11", hasFocus = true, isDisplayed = true },
            new { type = "workspace", name = "12", children = taken ? new object[] { new { type = "window", id = "taken", handle = 100 } } : [] },
        } } }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Free_launch_checks_again_and_only_follows_on_plain_enter(bool follow)
    {
        using var usage = TestData.Usage(_dir);
        var sent = new List<string>();
        var client = new GlazeClient { SendOverride = command => { sent.Add(command); return Task.FromResult(Tree(false)); } };
        var actions = new Actions(client, usage, new WindowIdentity()) { OpenApplication = _ => sent.Add("open") };
        var wm = TestData.Snapshot();
        var running = TestData.Window("w", "editor", "11");
        var list = ActionKits.App(actions, Editor, [running], new(wm, null));
        Assert.Equal("app.focus", list[0].Id);
        Assert.Equal("app.newWindow", list[1].Id);
        var choice = Assert.Single(list, a => a.Id == "app.free");
        Assert.Equal("12", choice.UsageWorkspace);
        Assert.Contains("new window", choice.Title);
        var selected = follow ? choice : choice.Shifted!;
        Assert.True(selected.Flags.HasFlag(ActionFlags.WaitForReply));
        await selected.Run!();
        Assert.Equal(["query monitors"], sent);
        await selected.Then!();
        Assert.Equal(follow ? new[] { "query monitors", "command focus --workspace 12", "open" } : ["query monitors", "open"], sent);
        Assert.Equal("13", actions.OpenOnFree(Editor, wm, true).UsageWorkspace);
    }

    [Fact]
    public async Task Failed_focus_does_not_launch_here_or_leave_a_reservation()
    {
        using var usage = TestData.Usage(_dir);
        var client = new GlazeClient { SendOverride = command => command == "query monitors"
            ? Task.FromResult(Tree(false)) : throw new GlazeException("Focus failed") };
        var actions = new Actions(client, usage, new WindowIdentity()) { OpenApplication = _ => Assert.Fail("Unexpected launch") };
        var row = actions.OpenOnFree(Editor, TestData.Snapshot(), false);
        await row.Run!();
        await Assert.ThrowsAsync<ActionFailedException>(row.Then!);
        Assert.Equal("12", actions.OpenOnFree(Editor, client.Snapshot, false).UsageWorkspace);
    }

    [Fact]
    public async Task Rejects_a_destination_taken_since_the_menu_opened()
    {
        using var usage = TestData.Usage(_dir);
        var client = new GlazeClient { SendOverride = _ => Task.FromResult(Tree(true)) };
        var actions = new Actions(client, usage, new WindowIdentity()) { OpenApplication = _ => Assert.Fail("Unexpected launch") };
        var row = actions.OpenOnFree(Editor, TestData.Snapshot(), false);
        Assert.Equal("12", row.UsageWorkspace);
        await Assert.ThrowsAsync<ActionFailedException>(row.Run!);
        Assert.Equal("13", actions.OpenOnFree(Editor, client.Snapshot, false).UsageWorkspace);
    }

    [Theory]
    [InlineData("editor @free")]
    [InlineData("@free editor")]
    [InlineData("@free")]
    public void Free_search_returns_apps_even_when_windows_are_open(string input)
    {
        using var usage = TestData.Usage(_dir);
        using var settings = TestData.Settings(_dir);
        var wm = TestData.Snapshot(TestData.Window("w", "editor", "11"));
        var identity = new WindowIdentity();
        var actions = new Actions(new GlazeClient { SendOverride = _ => throw new InvalidOperationException() }, usage, identity);
        var shell = new ShellIndex(TestData.Sta) { Apps = [Editor] };
        var engine = new SearchEngine([new AppSearchProvider(shell, identity, actions), new WindowSearchProvider(identity, actions),
            new WorkspaceSearchProvider(actions)], usage, TestData.Aliases(settings), settings);
        foreach (var scope in new[] { SearchScope.All, SearchScope.Apps })
        {
            var item = Assert.Single(engine.Search(Query.Parse(input), wm, scope));
            Assert.Equal(ResultKind.App, item.Kind);
            var menu = engine.ActionsFor(item, new(wm, null));
            Assert.Equal("app.free", menu[0].Id);
            Assert.Equal("12", menu[0].UsageWorkspace);
            Assert.Equal("app.free.stay", menu[0].Shifted?.Id);
            Assert.Equal("app.free", ActionContract.Apply(menu)[0].Id);
        }
    }

    [Fact]
    public void Help_prepares_the_app_search()
    {
        var first = HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, "free workspace", null).First();
        Assert.Equal(new FeatureRoute.Scope(SearchScope.Apps, "@free "), first.HelpFeature?.Route);
        var disabled = FeatureContext.Everything with { Scopes = new HashSet<SearchScope>() };
        Assert.Equal(FeatureState.Disabled, first.HelpFeature!.StateIn(disabled).State);
        Assert.Equal(FeatureState.Disabled, first.HelpFeature.StateIn(FeatureContext.Everything with { GlazeWm = false }).State);
    }
}
