namespace GlazeLauncher.Tests;

/// <summary>Enter runs the row shown as selected: the ranking of equally good matches, the selection kept through late
/// results, and the launcher not closing on a spurious deactivation (fixes of 2026-12-04).</summary>
public sealed class SelectionTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private SearchEngine Engine(params ISearchProvider[] providers) =>
        new(providers, TestData.Usage(_dir), TestData.Aliases(TestData.Settings(_dir)));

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
    // keepSelection, the user moved, the selected row is the hint, ms since the new query → kept?
    [InlineData(false, true, false, 50, false)]   // a new query always starts at the first row
    [InlineData(true, true, false, 5000, true)]   // a row the user moved to is kept
    [InlineData(true, true, true, 5000, true)]    // also the hint, when the user picked it
    [InlineData(true, false, false, 100, true)]   // the first row, right after the query: kept through a late answer
    [InlineData(true, false, false, 299, true)]
    [InlineData(true, false, false, 300, false)]  // later, the first row follows the new results, as before
    [InlineData(true, false, true, 40, false)]    // an automatic hint never holds the selection
    public void The_selected_first_row_is_held_briefly_after_a_new_query(bool keep, bool moved, bool hint, int ms, bool kept) =>
        Assert.Equal(kept ? "id" : null, SelectionHold.KeepId(keep, moved, "id", hint, TimeSpan.FromMilliseconds(ms)));

    private static ProviderResult FileHit(string name) =>
        new(TestData.Item(name, "path:C:\\x\\" + name), new TextMatch(MatchQuality.AnyOrder, 300));

    private static bool HasHint(List<ResultItem> rows) => rows.Any(row => row.LooseSuggestion);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Files_and_file_filters_never_offer_the_loose_hint(int hits)
    {
        // GlazeIndex already matches words in any order, so "Try *…" in Files only rewrote the query (roadmap R1).
        var files = Enumerable.Range(0, hits).Select(i => FileHit($"report {i}.zip")).ToArray();
        var engine = Engine(new FakeProvider(ResultKind.File, files));

        Assert.False(HasHint(engine.Search(Query.Parse("*.zip sort:modified"), TestData.Snapshot(), SearchScope.Files)));
        Assert.False(HasHint(engine.Search(Query.Parse("quarterly report"), TestData.Snapshot(), SearchScope.Files)));
        Assert.False(HasHint(engine.Search(Query.Parse("*.zip sort:modified"), TestData.Snapshot())));
        Assert.False(HasHint(engine.Search(Query.Parse("report ext:zip"), TestData.Snapshot())));
        // Ordinary words in All keep it.
        Assert.True(HasHint(engine.Search(Query.Parse("quarterly report"), TestData.Snapshot())));
    }

    /// <summary>The window's selection rule, with rows built by the engine: an automatic hint selected while it was the
    /// only row gives way when real results arrive, at any time; a row the user picked stays.</summary>
    [Theory]
    [InlineData(40)]
    [InlineData(299)]
    [InlineData(300)]
    [InlineData(301)]
    [InlineData(3000)]
    public void An_automatically_selected_hint_gives_way_to_late_results(int lateMs)
    {
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var tracker = new SelectionTracker(() => now);
        var files = new List<ProviderResult>();
        var engine = Engine(new FakeProvider(ResultKind.File, _ => files));
        var query = Query.Parse("quarterly report");

        var rows = engine.Search(query, TestData.Snapshot());
        int selected = tracker.Choose(rows, null, keepSelection: false);
        Assert.True(rows[selected].LooseSuggestion); // the only row

        now = now.AddMilliseconds(lateMs);
        files.AddRange([FileHit("quarterly report.zip"), FileHit("report quarterly.zip")]);
        var later = engine.Search(query, TestData.Snapshot());
        Assert.True(HasHint(later));
        selected = tracker.Choose(later, rows[selected], keepSelection: true);
        Assert.Equal("quarterly report.zip", later[selected].Title);

        // A second late refresh keeps the real result, and never goes back to the hint.
        now = now.AddSeconds(3);
        var again = engine.Search(query, TestData.Snapshot());
        selected = tracker.Choose(again, later[selected], keepSelection: true);
        Assert.Equal("quarterly report.zip", again[selected].Title);
    }

    [Fact]
    public void A_row_the_user_moved_to_stays_selected_even_back_on_the_first_row()
    {
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var tracker = new SelectionTracker(() => now);
        var files = new List<ProviderResult>();
        var engine = Engine(new FakeProvider(ResultKind.File, _ => files));
        var query = Query.Parse("quarterly report");

        // The user arrows onto the hint: it stays while it's there.
        var rows = engine.Search(query, TestData.Snapshot());
        tracker.Choose(rows, null, keepSelection: false);
        tracker.UserMoved();
        files.Add(FileHit("quarterly report.zip"));
        now = now.AddSeconds(1);
        var later = engine.Search(query, TestData.Snapshot());
        int selected = tracker.Choose(later, rows.Single(r => r.LooseSuggestion), keepSelection: true);
        Assert.True(later[selected].LooseSuggestion);

        // Arrows back to the first real row: a late answer after the hold doesn't move it.
        int first = ResultItem.FirstSelectable(later);
        tracker.UserMoved();
        now = now.AddSeconds(1);
        files.Insert(0, new ProviderResult(TestData.Item("quarterly report.txt", "path:C:\\x\\a.txt"),
            new TextMatch(MatchQuality.Words, 900)));
        var third = engine.Search(query, TestData.Snapshot());
        selected = tracker.Choose(third, later[first], keepSelection: true);
        Assert.Equal(later[first].Id, third[selected].Id);
        Assert.NotEqual(ResultItem.FirstSelectable(third), selected);

        // A changed query starts over at the first row and forgets the move.
        selected = tracker.Choose(third, third[selected], keepSelection: false);
        Assert.Equal(ResultItem.FirstSelectable(third), selected);
        Assert.False(tracker.Moved);
    }

    [Fact]
    public void A_concrete_first_row_is_held_for_300_ms_then_follows_the_results()
    {
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var tracker = new SelectionTracker(() => now);
        var hits = new List<ProviderResult> { TestData.Hit("Notes", MatchQuality.Words, 500) };
        var engine = Engine(new FakeProvider(ResultKind.App, _ => hits));
        var rows = engine.Search(Query.Parse("notes"), TestData.Snapshot(), SearchScope.Apps);
        int selected = tracker.Choose(rows, null, keepSelection: false);

        hits.Insert(0, TestData.Hit("Notes app", MatchQuality.Exact, 1000));
        now = now.AddMilliseconds(299);
        var late = engine.Search(Query.Parse("notes"), TestData.Snapshot(), SearchScope.Apps);
        Assert.Equal("Notes", late[tracker.Choose(late, rows[selected], keepSelection: true)].Title);
        now = now.AddMilliseconds(2);
        Assert.Equal("Notes app", late[tracker.Choose(late, late[1], keepSelection: true)].Title);
    }

    [Fact]
    public void Empty_results_select_nothing() =>
        Assert.Equal(-1, new SelectionTracker().Choose([], null, keepSelection: true));

    [Fact]
    public void A_deactivation_while_still_in_front_doesnt_hide()
    {
        Assert.False(DeactivationGuard.ShouldHide(new IntPtr(42), new IntPtr(42)));
        Assert.True(DeactivationGuard.ShouldHide(new IntPtr(7), new IntPtr(42)));
        Assert.True(DeactivationGuard.ShouldHide(IntPtr.Zero, new IntPtr(42)));
    }

    [Fact]
    public void Clicking_the_launchers_own_preview_or_image_view_doesnt_hide_it()
    {
        IntPtr launcher = 42, preview = 43, imageView = 44;
        Assert.False(DeactivationGuard.ShouldHide(preview, launcher, preview, imageView));
        Assert.False(DeactivationGuard.ShouldHide(imageView, launcher, preview, imageView));
        Assert.True(DeactivationGuard.ShouldHide(7, launcher, preview, imageView));
        // Not created yet (zero): another window's zero foreground still hides.
        Assert.True(DeactivationGuard.ShouldHide(IntPtr.Zero, launcher, IntPtr.Zero, IntPtr.Zero));
    }
}
