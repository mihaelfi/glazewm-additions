using System.Text.Json;
using System.Windows.Input;

namespace GlazeLauncher.Tests;

public sealed class WorkspaceDiscoveryTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("@", "", "")]
    [InlineData("editor @", "editor", "")]
    [InlineData("a b @Fre", "a b", "Fre")]
    public void Incomplete_target_opens_the_picker(string raw, string text, string suffix)
    {
        Assert.True(WorkspacePicker.TrySuffix(raw, out var subject, out var filter));
        Assert.Equal((text, suffix), (subject, filter));
    }

    [Theory]
    [InlineData("email@")]
    [InlineData("editor @free")]
    [InlineData("@3")]
    [InlineData("@free mail")]
    [InlineData("mail @work")]
    public void Other_searches_do_not_open_the_picker(string text) =>
        Assert.False(WorkspacePicker.TrySuffix(text, out _, out _));

    [Fact]
    public void Front_picker_keeps_the_destination_and_local_shortcut_separate()
    {
        using var usage = TestData.Usage(_dir);
        var actions = new Actions(new GlazeClient { SendOverride = _ => throw new InvalidOperationException() }, usage, new());
        var window = TestData.Window("editor", "editor", "21");
        var wm = TestData.TwoMonitors(window);
        wm = wm.WithTarget(wm.Monitors[1]);
        var front = new FrontWindow((IntPtr)window.Handle, "editor", "editor", null, false, false);
        var menu = WorkspacePicker.MoveMenu(ActionKits.FrontWindow(actions, front, new(wm, null)))!;
        var free = actions.MoveOnFree(wm, menu);
        IReadOnlyList<ResultAction> Pick(string token) => WorkspacePicker.Choices(actions, wm, menu, free, token);
        Assert.Equal("22", Pick("")[0].UsageWorkspace);
        Assert.Equal("23", Assert.Single(WorkspacePicker.FilterActions(actions, wm, [menu], true, "3")!).UsageWorkspace);
        Assert.Equal("23", Assert.Single(WorkspacePicker.FilterActions(actions, wm, [menu], true, "@3")!).UsageWorkspace);
        Assert.Null(WorkspacePicker.FilterActions(actions, wm, [menu], false, "3"));
        Assert.Equal("21", Pick("")[1].UsageWorkspace);
        Assert.Equal("23", Assert.Single(Pick("3")).UsageWorkspace);
        Assert.Equal("20", Assert.Single(Pick("0")).UsageWorkspace);
        Assert.Equal("13", Assert.Single(Pick("13")).UsageWorkspace);
        Assert.Equal("window.free.stay", Assert.Single(Pick("free")).Shifted?.Id);
        Assert.Empty(Pick("freezer"));
        Assert.Empty(Pick("123"));
        Assert.True(Assert.Single(WorkspacePicker.Choices(actions, wm, null, null, "free")).IsInert);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Moving_a_tab_targets_the_host_and_rechecks_its_identity(bool closed)
    {
        using var usage = TestData.Usage(_dir);
        var commands = new List<string>();
        var client = new GlazeClient { SendOverride = command =>
        {
            commands.Add(command);
            return Task.FromResult(JsonSerializer.SerializeToElement(new { monitors = new[]
            {
                new { x = 0, y = 0, hasFocus = true, children = new[]
                {
                    new { type = "workspace", name = "11", isDisplayed = true, hasFocus = true,
                        children = closed ? Array.Empty<object>() : new object[] { new { type = "window", id = "host", handle = 444 } } }
                }}
            }}));
        }};
        var host = new WmWindow("host", 444, "Mail", "browser", "11", true);
        var wm = TestData.Snapshot(host);
        var actions = new Actions(client, usage, new());
        var tab = new ResultItem { Title = "Mail", Id = "tab", UsageKey = "mail", Kind = ResultKind.Tab,
            Actions = ctx => ActionKits.Tab(actions, host, ctx, "", () => throw new Exception(), () => throw new Exception()) };
        var row = WorkspacePicker.Rows(actions, wm, tab, "f").Single();
        Assert.Contains("whole window", row.Title);
        var stay = row.Actions(new(wm, null))[0].Shifted!;
        Assert.Same(tab, stay.CreditTo);
        Assert.Equal("12", stay.UsageWorkspace);
        if (closed)
        {
            await Assert.ThrowsAsync<ActionFailedException>(stay.Run!);
            Assert.Single(commands);
        }
        else
        {
            await stay.Run!();
            await stay.Then!();
            Assert.Equal(["query monitors", "command --id host move --workspace 12"], commands);
        }
    }

    [Fact]
    public void Explicit_free_move_never_falls_back_to_opening_a_favorite()
    {
        using var usage = TestData.Usage(_dir);
        using var settings = TestData.Settings(_dir);
        var engine = new SearchEngine([], usage, TestData.Aliases(settings), settings);
        var favorite = new ResultItem { Title = "Docs", Id = "fav", UsageKey = "docs",
            Actions = _ => [new("Open", "", () => throw new Exception())] };
        Assert.True(engine.ActionsFor(favorite, new(TestData.Snapshot(), null) { FreeWorkspace = true })[0].IsInert);
    }

    [Fact]
    public void Numbering_skips_headers_hints_and_links_and_stops_at_zero()
    {
        var real = Enumerable.Range(1, 12).Select(i => new ResultItem { Title = "Editor", Id = i.ToString(),
            UsageKey = "app:" + i, Actions = _ => [] }).ToList();
        var rows = NumberedResults.Picks([ResultItem.Header("Recent"), real[0],
            new() { Id = "tip", Title = "Tip", NotDefault = true, UsageKey = "", Actions = _ => [] },
            new() { Id = "more", Title = "More", ScopeLink = SearchScope.Files, UsageKey = "", Actions = _ => [] },
            .. real.Skip(1)]);
        Assert.Equal(real.Take(10), rows);
    }

    [Fact]
    public void Ctrl_digits_follow_the_setting_and_action_lists_keep_their_own_bindings()
    {
        var keys = new KeyState(false, false, true, true, false, true, NumberedResults: new LauncherSettings().Navigation.NumberedResults);
        const ModifierKeys ctrl = ModifierKeys.Control;
        Assert.Equal(KeyCommand.RunResult, LauncherKeys.Match(Key.D2, ctrl, keys));
        Assert.Equal(KeyCommand.RunResult, LauncherKeys.Match(Key.NumPad0, ctrl | ModifierKeys.Shift, keys));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.D2, ctrl, keys with { NumberedResults = false }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.D2, ctrl | ModifierKeys.Alt, keys));
        Assert.Equal(KeyCommand.RunRow, LauncherKeys.Match(Key.D2, ctrl, keys with { InActions = true }));
    }

    [Fact]
    public void Untried_features_stay_visible_after_F1_and_can_be_found_again()
    {
        var settings = new LauncherSettings();
        settings.Home.KeysTip = false;
        settings.Home.SeenHints.AddRange([Hints.Help, Hints.Free]);
        settings.Home.HintDays[Hints.Free] = 100;
        Assert.True(Hints.On(settings.Home));
        Assert.False(Hints.Due(settings.Home, Hints.Free, 144));
        Assert.True(Hints.Due(settings.Home, Hints.Free, 145));
        Assert.False(Hints.Due(settings.Home, Hints.Free, 146));
        List<ResultItem> Help(string query) => HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, query, null, settings: settings);
        var fresh = Help("").SkipWhile(r => r.Title != "What’s new").Skip(1).TakeWhile(r => !r.IsHeader).ToList();
        Assert.DoesNotContain(fresh, r => r.HelpFeature?.Id == "workspace.free");
        Assert.Contains(fresh, r => r.HelpFeature?.Id == "window.free");
        Assert.Contains(Help("what's new"), r => r.HelpFeature?.Id == "workspace.free");
        Assert.Contains(Help("what’s new number"), r => r.HelpFeature?.Id == "results.number");
        Assert.Equal("window.free", Help("#@free")[0].HelpFeature?.Id);
    }
}
