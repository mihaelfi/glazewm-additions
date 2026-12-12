using System.Diagnostics;
using Xunit.Abstractions;

namespace GlazeLauncher.Tests;

/// <summary>
/// Search time per keystroke in All with a large data set: 5,000 favorites (name, URL, folder), 500 tabs (title, URL),
/// 300 apps and 100 clipboard entries, matched the way the real providers match them (title, subtitle fields, loose
/// words across both), through <see cref="SearchEngine"/> with its ranking and sections. Synthetic data.
/// </summary>
[Trait("Category", "Perf")] // timing budgets; skip with --filter Category!=Perf
public sealed class SearchPerfTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static readonly string[] Vocabulary =
    [
        "tfs", "contoso", "base", "repos", "pipelines", "builds", "release", "notes", "wiki", "team", "mail", "inbox", "calendar",
        "visual", "studio", "code", "github", "pull", "requests", "issues", "docs", "reference", "api", "search", "settings",
        "dashboard", "monitor", "report", "weekly", "budget", "design", "review", "launcher", "glaze", "zebar", "index",
        "network", "storage", "backup", "server", "portal", "admin", "users", "groups", "project", "plan", "sprint", "board",
    ];

    /// <summary>A provider that matches like the real ones: the title, a subtitle field ranked below it, and with a loose
    /// query words split between the two.</summary>
    private sealed class Matching(ResultKind kind, (string Title, string Subtitle)[] items, bool hidesLoose = true) : ISearchProvider
    {
        public int Priority => 0;
        public ResultKind Kind => kind;

        public IEnumerable<ProviderResult> Search(SearchContext context)
        {
            if (context.IsHome) yield break;
            for (int i = 0; i < items.Length; i++)
            {
                var (title, subtitle) = items[i];
                var match = context.Match(title);
                bool bySubtitle = false;
                if (subtitle.Length > 0)
                {
                    var sub = context.MatchSubtitle(subtitle);
                    sub = sub with { Score = sub.Score - 60 };
                    if (sub.CompareTo(match) > 0) { match = sub; bySubtitle = true; }
                    var across = context.MatchAcross(title, subtitle, match);
                    if (across.CompareTo(match) > 0) { match = across; bySubtitle = true; }
                }
                if (!match.Found || (hidesLoose && context.Hides(match, bySubtitle))) continue;
                yield return new ProviderResult(new ResultItem
                {
                    Id = $"{kind}:{i}", Title = title, Subtitle = "x · " + subtitle, SubtitleMatchStart = bySubtitle ? 4 : null,
                    UsageKey = $"{kind}:{i}", Actions = _ => [],
                }, match);
            }
        }
    }

    private sealed class Clipboard(string[] texts) : ISearchProvider
    {
        public int Priority => 0;
        public ResultKind Kind => ResultKind.Clipboard;

        public IEnumerable<ProviderResult> Search(SearchContext context)
        {
            if (context.IsHome) yield break;
            for (int i = 0; i < texts.Length; i++)
                if (ClipboardSearchProvider.Match(context.Terms, texts[i]) is { } hit)
                    yield return new ProviderResult(TestData.Item(hit.Title, "clip:" + i), hit.Match);
        }
    }

    private static string Words(Random random, int count) =>
        string.Join(' ', Enumerable.Range(0, count).Select(_ => Vocabulary[random.Next(Vocabulary.Length)]));

    private static string Title(Random random) =>
        string.Join(random.Next(3) switch { 0 => " - ", 1 => " · ", _ => " " }, Enumerable.Range(0, random.Next(2, 6))
            .Select(_ => char.ToUpperInvariant(Vocabulary[random.Next(Vocabulary.Length)][0]) + Vocabulary[random.Next(Vocabulary.Length)][1..]));

    private static string Url(Random random) =>
        $"{Vocabulary[random.Next(Vocabulary.Length)]}.example.com/{Words(random, random.Next(1, 5)).Replace(' ', '/')}?id={random.Next(100000)}";

    private SearchEngine Engine(bool helpOffers = false)
    {
        var random = new Random(42);
        var favorites = Enumerable.Range(0, 5000).Select(_ => (Title(random), Words(random, 2) + " · " + Url(random))).ToArray();
        var tabs = Enumerable.Range(0, 500).Select(_ => (Title(random), random.Next(4) == 0 ? Url(random) : "")).ToArray();
        var apps = Enumerable.Range(0, 300).Select(_ => (Title(random), "")).ToArray();
        var clips = Enumerable.Range(0, 100).Select(_ => Words(random, random.Next(5, 400))).ToArray();
        var settings = TestData.Settings(_dir, $$"""{ "search": { "sectionSizes": { "clipboard": 2 }, "featureSuggestions": {{(helpOffers ? "true" : "false")}} } }""");
        // Some frecency, as a real usage.json has (global and per workspace).
        var usage = TestData.Usage(_dir);
        for (int i = 0; i < 400; i++) usage.Record($"{(i % 2 == 0 ? ResultKind.Favorite : ResultKind.Tab)}:{i * 7 % 500}", (11 + i % 9).ToString());
        // And what was picked for typed text (the learned order): 600 pairs over the queries' first letters.
        string[] typed = ["t", "tf", "tfs", "v", "vi", "vis", "g", "gi", "m", "ma", "mai", "b", "ba", "r", "re"];
        for (int i = 0; i < 600; i++)
            usage.Record(new Pick($"{ResultKind.Favorite}:{i * 11 % 5000}", null, ResultKind.Favorite, "11"),
                new PickContext(typed[i % typed.Length] + Vocabulary[i % Vocabulary.Length][..2], SearchScope.All, 1 + i % 4, 50));
        return new SearchEngine(
        [
            new Matching(ResultKind.Favorite, favorites),
            new Matching(ResultKind.Tab, tabs),
            new Matching(ResultKind.App, apps, hidesLoose: false),
            new Clipboard(clips),
        ], usage, TestData.Aliases(settings), settings);
    }

    /// <param name="helpOffers">With "How to…" offers on (roadmap S3): the same keystrokes, the matcher run on each plain one.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_keystroke_in_All_takes_a_few_milliseconds(bool helpOffers)
    {
        var engine = Engine(helpOffers);
        var wm = TestData.Snapshot();
        string[] queries = ["tfs base", "tfs repos", "visual studio code", "github pull", "*base tfs", "*repo tam", "mail", "*bse"];
        // Every keystroke of each query, as typed.
        var keystrokes = queries.SelectMany(q => Enumerable.Range(1, q.Length).Select(n => q[..n])).Where(q => q.Trim('*', ' ').Length > 0).ToList();
        foreach (var q in keystrokes) engine.Search(Query.Parse(q), wm);   // warm up (JIT)

        var plain = new List<double>();
        int found = 0;
        var loose = new List<double>();
        for (int round = 0; round < 5; round++)
            foreach (var q in keystrokes)
            {
                var watch = Stopwatch.StartNew();
                var rows = engine.Search(Query.Parse(q), wm);
                watch.Stop();
                (q.StartsWith('*') ? loose : plain).Add(watch.Elapsed.TotalMilliseconds);
                if (rows.Count > 0) found++;
            }

        static (double Median, double P95) Stats(List<double> times)
        {
            times.Sort();
            return (times[times.Count / 2], times[(int)(times.Count * 0.95)]);
        }
        var (plainMedian, plainP95) = Stats(plain);
        var (looseMedian, looseP95) = Stats(loose);
        output.WriteLine($"help offers {(helpOffers ? "on" : "off")}: plain: median {plainMedian:0.00} ms, p95 {plainP95:0.00} ms over {plain.Count} keystrokes");
        Assert.True(found > keystrokes.Count * 5 / 2, "most keystrokes find something");
        output.WriteLine($"loose (*): median {looseMedian:0.00} ms, p95 {looseP95:0.00} ms over {loose.Count} keystrokes");
        // The target is under 5 ms; the bound is generous so a busy test machine doesn't fail it.
        Assert.True(plainMedian < 20 && looseMedian < 20, $"plain {plainMedian:0.00} ms, loose {looseMedian:0.00} ms");
    }
}
