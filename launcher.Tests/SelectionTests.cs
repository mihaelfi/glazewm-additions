namespace GlazeLauncher.Tests;

/// <summary>Enter runs the row shown as selected: the ranking of equally good matches, the selection kept through late
/// results, and the launcher not closing on a spurious deactivation (fixes of 2026-12-04).</summary>
public sealed class SelectionTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private SearchEngine Engine(params ISearchProvider[] providers) =>
        new(providers, new UsageStore(_dir.File("usage.json")), TestData.Aliases(TestData.Settings(_dir)));

    [Fact]
    public void A_title_starting_with_the_query_beats_an_open_window_elsewhere()
    {
        // The VS Code plugin's case: both titles match "app-notes" as whole words; my-app's window is on another workspace.
        var elsewhere = TestData.Window("my-app - Visual Studio Code", "Code", workspace: "12");
        var here = TestData.Window("app - Visual Studio Code", "Code", workspace: "11");
        var engine = Engine(new FakeProvider(ResultKind.Window, context => new[]
        {
            new ProviderResult(TestData.Item("my-app-notes.txt"), Fuzzy.Match(context.Query.Text, "my-app-notes.txt"), elsewhere),
            new ProviderResult(TestData.Item("app-notes.txt"), Fuzzy.Match(context.Query.Text, "app-notes.txt"), here),
        }));

        var rows = engine.Search(Query.Parse("app-notes"), TestData.Snapshot(), SearchScope.Windows);

        Assert.Equal(MatchQuality.Strong, Fuzzy.Match("app-notes", "my-app-notes.txt").Quality);
        Assert.Equal(["app-notes.txt", "my-app-notes.txt"], rows.Select(r => r.Title));
        Assert.Equal("app-notes.txt", engine.Search(Query.Parse("app-notes"), TestData.Snapshot())[1].Title); // the top hit
    }

    [Fact]
    public void Without_a_prefix_match_open_windows_elsewhere_still_come_first()
    {
        var elsewhere = TestData.Window("w", workspace: "12");
        var engine = Engine(new FakeProvider(ResultKind.Window,
            TestData.Hit("Here notes", MatchQuality.Strong, 900),
            TestData.Hit("Other notes", MatchQuality.Strong, 100, elsewhere)));

        Assert.Equal(["Other notes", "Here notes"], engine.Search(Query.Parse("notes"), TestData.Snapshot(), SearchScope.Windows).Select(r => r.Title));
        // A better tier still wins over a prefix.
        var tiers = Engine(new FakeProvider(ResultKind.App,
            TestData.Hit("notes app", MatchQuality.WordStart, 900), TestData.Hit("Notes", MatchQuality.Exact, 1000)));
        Assert.Equal("Notes", tiers.Search(Query.Parse("notes"), TestData.Snapshot(), SearchScope.Apps)[0].Title);
    }

    [Theory]
    // keepSelection, selectedIndex, firstRow, ms since the new query → kept?
    [InlineData(false, 3, 1, 50, false)]    // a new query always starts at the first row
    [InlineData(true, 3, 1, 5000, true)]    // a row the user moved to is kept
    [InlineData(true, 1, 1, 100, true)]     // the first row, right after the query: kept through a late answer
    [InlineData(true, 1, 1, 299, true)]
    [InlineData(true, 1, 1, 300, false)]    // later, the first row follows the new results, as before
    [InlineData(true, -1, 1, 50, false)]
    public void The_selected_first_row_is_held_briefly_after_a_new_query(bool keep, int selected, int first, int ms, bool kept) =>
        Assert.Equal(kept ? "id" : null, SelectionHold.KeepId(keep, selected, first, "id", TimeSpan.FromMilliseconds(ms)));

    [Fact]
    public void A_deactivation_while_still_in_front_doesnt_hide()
    {
        Assert.False(DeactivationGuard.ShouldHide(new IntPtr(42), new IntPtr(42)));
        Assert.True(DeactivationGuard.ShouldHide(new IntPtr(7), new IntPtr(42)));
        Assert.True(DeactivationGuard.ShouldHide(IntPtr.Zero, new IntPtr(42)));
    }
}
