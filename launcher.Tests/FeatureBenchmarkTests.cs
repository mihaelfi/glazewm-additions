using Xunit.Abstractions;

namespace GlazeLauncher.Tests;

/// <summary>
/// The feature-search benchmark (roadmap S1): how well Help finds the feature an everyday question means, and that ordinary
/// searches in All never get a help offer. Prints Markdown tables (also to <c>feature-benchmark.md</c> next to the test
/// binaries); docs/launcher.md (Tests) keeps the recorded baseline and final numbers.
/// </summary>
[Trait("Category", "Benchmark")]
public sealed class FeatureBenchmarkTests(ITestOutputHelper output)
{
    private static readonly IReadOnlyList<FeatureQuestion> Questions = FeatureQuestions.Load();

    /// <summary>More ordinary searches (synthetic) that must never get a help offer in All, besides the fixture's.</summary>
    private static readonly string[] MoreOrdinary =
    [
        "open downloads", "make text bigger", "visual studio code", "google chrome", "windows terminal", "release notes 2026",
        "weekly report", "project plan v2", "inbox outlook", "notes txt", "move window", "snipping tool", "task manager",
        "microsoft edge", "default apps", "clock", "co", "cot", "outlook inbox", "readme",
    ];

    /// <summary>Today's word search in Help (roadmap D3/D4), the baseline: the Keyboard shortcuts row counts as keys.find.</summary>
    internal static IReadOnlyList<string> WordSearch(IReadOnlyList<FeatureDefinition> features, string text)
    {
        var (found, keys) = HelpSearch.WordSearch(features, text);
        return Distinct((keys ? ["keys.find"] : Enumerable.Empty<string>()).Concat(found.Select(f => f.Id)));
    }

    /// <summary>The everyday-words matcher alone (roadmap S2), as feature ids.</summary>
    internal static IReadOnlyList<string> Matcher(IReadOnlyList<FeatureDefinition> features, string text, bool typos) =>
        [.. FeatureMatcher.For(features).Match(text, typos: typos).Ranked.Select(m => m.Feature.Id)];

    /// <summary>Help's rows as the window shows them for <paramref name="text"/>, as feature ids.</summary>
    internal static IReadOnlyList<string> HelpRows(IReadOnlyList<FeatureDefinition> features, string text) =>
        Distinct(HelpSearch.Rows(features, FeatureContext.Everything, text, null).Where(row => !row.IsHeader)
            .Select(row => row.Id == HelpSearch.KeysRowId ? "keys.find" : row.Id[HelpSearch.RowPrefix.Length..]));

    private static List<string> Distinct(IEnumerable<string> ids) => ids.Distinct(StringComparer.Ordinal).ToList();

    [Fact]
    public void The_fixture_is_well_formed_and_every_label_is_a_feature()
    {
        var ids = FeatureCatalog.BuiltIn.Select(f => f.Id).ToHashSet();
        var labeled = Questions.Where(q => q.Expected is not null).ToList();
        Assert.All(labeled, q => Assert.Contains(q.Expected!, ids));
        var topics = labeled.GroupBy(q => q.Topic).ToList();
        Assert.Equal(36, topics.Count);
        Assert.All(topics, t =>
        {
            Assert.Equal(5, t.Count(q => q.Split == FeatureQuestions.Dev));
            Assert.Equal(1, t.Count(q => q.Split == FeatureQuestions.Holdout));
        });
        Assert.Equal(24, Questions.Count(q => q.Split == FeatureQuestions.Negative));
        Assert.Contains(Questions, q => q.Text == "\"");
        Assert.All(FeatureQuestions.Labels.Keys, topic => Assert.Contains(topics, t => t.Key == topic));
    }

    [Theory]
    [InlineData("split\texpected\tquery\ndev\twindow.move\tmove it\textra\n", "4 columns")]
    [InlineData("split\texpected\tquery\ntrain\twindow.move\tmove it\n", "unknown split")]
    [InlineData("split\texpected\tquery\ndev\t-\tmove it\n", "for split dev")]
    [InlineData("split\texpected\tquery\ndev\t\tmove it\n", "no topic")]
    [InlineData("split\texpected\tquery\ndev\twindow.move\tMove it?\ndev\twindow.move\tmove  it\n", "same question as line 2")]
    [InlineData("query\tsplit\texpected\n", "header")]
    public void The_parser_rejects_a_bad_fixture(string text, string message)
    {
        var e = Assert.Throws<FormatException>(() => FeatureQuestions.Parse(text));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Help_finds_the_feature_an_everyday_question_means()
    {
        var features = FeatureCatalog.BuiltIn;
        var report = new List<string> { $"Fixture {FeatureQuestions.FileName}: {Questions.Count} questions" };
        var shown = BenchmarkScore.Of(Questions, text => HelpRows(features, text));
        foreach (var (name, rank) in new (string, Func<string, IReadOnlyList<string>>)[]
        {
            ("D4 word search", text => WordSearch(features, text)),
            ("S2 matcher", text => Matcher(features, text, typos: false)),
            ("S2 matcher + typos", text => Matcher(features, text, typos: true)),
        })
            report.AddRange(BenchmarkScore.Of(Questions, rank).Report(name));
        report.AddRange(shown.Report("Help as shown"));
        Write(report);
        // Floors from the recorded result (docs/launcher.md, Tests): a change may raise them, never quietly lower them.
        Assert.True(shown.Split(FeatureQuestions.Dev).First >= 180, $"dev first {shown.Split(FeatureQuestions.Dev).First}/180");
        Assert.True(shown.Split(FeatureQuestions.Holdout).Three >= 25, $"holdout top 3 {shown.Split(FeatureQuestions.Holdout).Three}/36");
    }

    [Fact]
    public void All_never_offers_help_for_an_ordinary_search()
    {
        using var off = new OrdinaryAll();
        Assert.All(Questions.Select(q => q.Text), text => Assert.Empty(OrdinaryAll.Offers(off.Search(text))));
        using var all = new OrdinaryAll("""{ "search": { "featureSuggestions": true } }""");
        var ordinary = Questions.Where(q => q.Split == FeatureQuestions.Negative).Select(q => q.Text).Concat(MoreOrdinary).ToList();
        var intrusions = ordinary.Where(text => OrdinaryAll.Offers(all.Search(text)).Any()).ToList();
        var labeled = Questions.Where(q => q.Expected is not null).ToList();
        var lines = new List<string> { $"All: {intrusions.Count} offers on {ordinary.Count} ordinary searches" };
        var wrong = new List<string>();
        foreach (var split in new[] { FeatureQuestions.Dev, FeatureQuestions.Holdout })
        {
            int count = 0, offered = 0, right = 0;
            foreach (var q in labeled.Where(q => q.Split == split))
            {
                count++;
                var offer = OrdinaryAll.Offers(all.Search(q.Text)).FirstOrDefault();
                if (offer is null) continue;
                offered++;
                if (offer.FeatureOffer == q.Expected) right++;
                else wrong.Add($"{q.Expected} → {offer.FeatureOffer}");
            }
            lines.Add($"All, {split}: offered on {offered} of {count}, right {right}");
        }
        lines.Add("Wrong offers (expected → offered): " + (wrong.Count == 0 ? "none" : string.Join(", ", wrong)));
        Write(lines);
        Assert.Empty(intrusions);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void Matching_a_question_takes_well_under_a_millisecond()
    {
        var texts = Questions.Select(q => q.Text).ToList();
        var builtIn = FeatureCatalog.BuiltIn;
        // A large catalog: 500 plugin searches beside the built-in features.
        var large = FeatureCatalog.For(Enumerable.Range(0, 500).Select(i =>
            new ScopeInfo((SearchScope)(PluginKinds.Base + 100 + i), $"Plugin {i} items", null, $"Search plugin {i} items…")));
        var (wordMedian, wordP95) = Timing.Of(texts, text => WordSearch(builtIn, text));
        var (largeMedian, largeP95) = Timing.Of(texts, text => WordSearch(large, text));
        var (matchMedian, matchP95) = Timing.Of(texts, text => FeatureMatcher.For(builtIn).Match(text, typos: true));
        var (largeMatchMedian, largeMatchP95) = Timing.Of(texts, text => FeatureMatcher.For(large).Match(text, typos: true));
        // Plugin churn: a new catalog list each time (a plugin connected), so the matcher is built again for it.
        var churn = Enumerable.Range(0, 20).Select(i => FeatureCatalog.For(Enumerable.Range(0, 5).Select(j =>
            new ScopeInfo((SearchScope)(PluginKinds.Base + 900 + i * 5 + j), $"Churn {i} {j}", null, "Search…")))).ToList();
        var (churnMedian, churnP95) = Timing.Of(churn, catalog => FeatureMatcher.For(catalog).Match("move this window to another monitor"), rounds: 1);
        var (rowsMedian, rowsP95) = Timing.Of(texts, text => HelpRows(builtIn, text));
        Write(
        [
            $"Timing over {texts.Count} questions (ms, median / p95):",
            $"- D4 word search, {builtIn.Count} features: {wordMedian:0.000} / {wordP95:0.000}",
            $"- D4 word search, {large.Count} features: {largeMedian:0.000} / {largeP95:0.000}",
            $"- S2 matcher + typos, {builtIn.Count} features: {matchMedian:0.000} / {matchP95:0.000}",
            $"- S2 matcher + typos, {large.Count} features: {largeMatchMedian:0.000} / {largeMatchP95:0.000}",
            $"- S2 matcher on a new catalog (plugin churn, built + one match): {churnMedian:0.000} / {churnP95:0.000}",
            $"- Help rows, {builtIn.Count} features: {rowsMedian:0.000} / {rowsP95:0.000}",
        ]);
        Assert.True(rowsMedian < 5, $"Help rows median {rowsMedian:0.000} ms");
        Assert.True(matchMedian < 1, $"matcher median {matchMedian:0.000} ms");
    }

    private void Write(IEnumerable<string> lines)
    {
        var text = string.Join(Environment.NewLine, lines);
        output.WriteLine(text);
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "feature-benchmark.md"), text + Environment.NewLine + Environment.NewLine);
    }
}
