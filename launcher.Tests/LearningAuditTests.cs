namespace GlazeLauncher.Tests;

/// <summary>Controlled choices, no desktop data. Keep both candidates available and score before recording each choice.</summary>
public sealed class LearningAuditTests(Xunit.Abstractions.ITestOutputHelper output)
{
    // A = a stronger title match, B = the other application's lower-tier match.
    // "Off" still has the legacy usage boost. This models the real switch, not a blank ranking database.
    private static (int Top, int TopThree, string Winners) Replay(string choices, bool learn)
    {
        using var dir = new TempDir();
        using var settings = TestData.Settings(dir);
        settings.Current.Search.LearnFromPicks = learn;
        var clock = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        using var usage = new UsageStore(dir.File("usage.json"), clock: () => clock) { Learning = () => learn };
        usage.Load();
        var apps = new FakeProvider(ResultKind.App, _ =>
        [
            TestData.Hit("Character Map", MatchQuality.Strong, 900, id: "app:A"),
            TestData.Hit("Google Chrome", MatchQuality.WordStart, 850, id: "app:B"),
            TestData.Hit("Sketch", id: "app:C"),
            TestData.Hit("Search", id: "app:D"),
            TestData.Hit("Launch", id: "app:E"),
        ]);
        var engine = new SearchEngine([apps], usage, TestData.Aliases(settings), settings);
        var wm = TestData.Snapshot();
        string winners = "";
        int first = 0, three = 0;
        foreach (char choice in choices)
        {
            var rows = engine.Search(Query.Parse("ch"), wm).Where(r => !r.IsHeader && r.ScopeLink is null).ToList();
            int rank = rows.FindIndex(row => row.Id == "app:" + choice) + 1;
            Assert.True(rank > 0);
            winners += rows[0].Id[^1];
            if (rank == 1) first++;
            if (rank <= 3) three++;
            usage.Record(new Pick("app:" + choice, null, ResultKind.App, "11"),
                new PickContext("ch", SearchScope.All, rank, engine.LastCandidates));
            clock = clock.AddMinutes(1);
        }
        return (first, three, winners);
    }

    [Theory]
    [InlineData("AAAAAAAA")]
    [InlineData("BBBBBBBB")]
    [InlineData("AAABBBBB")]
    [InlineData("BBBAAAAA")]
    [InlineData("ABABABAB")]
    [InlineData("BABABABA")]
    public void Same_short_query_different_habits(string choices)
    {
        var on = Replay(choices, true);
        var off = Replay(choices, false);
        output.WriteLine($"Replay {choices} | learning {on.Winners} ({on.Top}) | legacy {off.Winners} ({off.Top})");
        Assert.Equal(choices.Length, on.TopThree);
        Assert.Equal(choices.Length, off.TopThree);
        if (choices == "BBBBBBBB") Assert.True(on.Top > off.Top);
    }

    [Fact]
    public void A_top_change_does_not_identify_a_disappearance()
    {
        static (int?, int) Observe(string[] previous, string[] current)
        {
            var trace = new TypingTrace();
            trace.Add("co", previous.FirstOrDefault());
            trace.Add("cop", current.FirstOrDefault());
            return trace.For("cop", "app");
        }
        Assert.Equal(Observe(["tab", "app"], ["app", "tab"]), Observe(["tab", "app"], ["app"]));
    }

    [Fact]
    public void Compare_provider_pinned_rows_with_the_trace()
    {
        using var dir = new TempDir();
        using var settings = TestData.Settings(dir);
        using var usage = TestData.Usage(dir);
        var engine = new SearchEngine([new FakeProvider(ResultKind.Command,
            new ProviderResult(TestData.Item("Direct command", "cmd:direct"), default, Pinned: true),
            TestData.Hit("Direct match", id: "cmd:match"))], usage, TestData.Aliases(settings), settings);
        settings.Current.Search.RankingDiagnostics = true;
        var session = new RankingSession();
        var rows = engine.Search(Query.Parse("direct"), TestData.Snapshot(), session: session);
        var visible = rows[ResultItem.FirstSelectable(rows)].Id;
        Assert.Equal("cmd:direct", visible);
        Assert.Equal("cmd:match", engine.LastTopId);
        Assert.Equal(2, engine.LastCandidates);
        var choice = session.Pick("direct", SearchScope.All, rows[0], 1, engine.LastCandidates);
        Assert.Equal(6, choice.TopAt);
        Assert.Equal(1, choice.Evidence?.LegacyRank);
        output.WriteLine($"First selectable {visible} | sorted winner {engine.LastTopId}");
    }
}
