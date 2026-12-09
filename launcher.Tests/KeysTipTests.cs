namespace GlazeLauncher.Tests;

/// <summary>The first-run tip on top of the home screen (<c>home.keysTip</c>).</summary>
public sealed class KeysTipTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private (SearchEngine Engine, SettingsStore Settings, List<string> Dismissed) Engine()
    {
        var settings = TestData.Settings(_dir);
        var usage = TestData.Usage(_dir);
        usage.Record("notepad", "11");
        var dismissed = new List<string>();
        var notepad = new FakeProvider(ResultKind.App, context =>
            context.IsHome ? [new ProviderResult(TestData.Item("Notepad", "notepad"), default)] : [TestData.Hit("Notepad", id: "notepad")]);
        var tip = new KeysTipSearchProvider(() => settings.Current.Home.KeysTip, () =>
        {
            dismissed.Add("tip");
            settings.Update(s => s.Home.KeysTip = false);
        });
        return (new SearchEngine([notepad, tip], usage, TestData.Aliases(settings), settings), settings, dismissed);
    }

    [Fact]
    public void The_tip_tops_the_home_screen_but_Enter_still_runs_the_first_recent_item()
    {
        var (engine, _, _) = Engine();
        Assert.True(new LauncherSettings().Home.KeysTip);

        var rows = engine.Search(Query.Parse(""), TestData.Snapshot());
        Assert.Equal([KeysTipSearchProvider.Title, "Recent", "Notepad"], rows.Select(r => r.Title));
        var tip = rows[0];
        Assert.Equal(SearchScope.Keys, tip.ScopeLink);            // Enter on it opens the cheat sheet
        Assert.Equal(2, ResultItem.FirstSelectable(rows));         // the selection starts on Notepad, as before

        // Only the tip: it is selected, not nothing.
        Assert.Equal(0, ResultItem.FirstSelectable([tip]));
        Assert.Equal(-1, ResultItem.FirstSelectable([ResultItem.Header("x")]));
    }

    [Fact]
    public void Only_on_the_home_screen_of_All_and_only_while_the_setting_is_on()
    {
        var (engine, settings, _) = Engine();
        bool HasTip(string query, SearchScope scope = SearchScope.All) =>
            engine.Search(Query.Parse(query), TestData.Snapshot(), scope).Any(r => r.Id == KeysTipSearchProvider.Id);

        Assert.True(HasTip(""));
        Assert.False(HasTip("note"));
        Assert.False(HasTip("@3"));
        Assert.False(HasTip("", SearchScope.Apps));

        Assert.True(settings.Update(s => s.Home.KeysTip = false));
        Assert.False(HasTip(""));
        Assert.True(settings.Update(s => s.Home.KeysTip = true));   // Settings › Home screen shows it again
        Assert.True(HasTip(""));
    }

    [Fact]
    public async Task Hide_this_tip_turns_the_setting_off_and_goes_back_to_the_home_screen()
    {
        var (engine, settings, dismissed) = Engine();
        var tip = engine.Search(Query.Parse(""), TestData.Snapshot())[0];

        var hide = Assert.Single(tip.Actions(default));
        Assert.Equal("Hide this tip", hide.Title);
        Assert.True(hide.Flags.HasFlag(ActionFlags.KeepOpen));
        Assert.True(hide.Flags.HasFlag(ActionFlags.NoUsage));
        Assert.Equal("", hide.ThenQuery);
        await hide.Run!();

        Assert.Equal(["tip"], dismissed);
        Assert.False(settings.Current.Home.KeysTip);
        Assert.Equal(["Recent", "Notepad"], engine.Search(Query.Parse(""), TestData.Snapshot()).Select(r => r.Title));
    }
}
