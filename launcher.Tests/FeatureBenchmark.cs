using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace GlazeLauncher.Tests;

/// <summary>One labeled question of the feature-search benchmark (<c>Fixtures\feature-queries.tsv</c>, roadmap S1).
/// <paramref name="Topic"/> is the fixture's id, <paramref name="Expected"/> the catalog feature it means (null for an
/// ordinary search that must not get a help offer).</summary>
internal sealed record FeatureQuestion(int Line, string Split, string Topic, string? Expected, string Text);

/// <summary>
/// The benchmark's questions: synthetic everyday phrasings, written for the roadmap independently of anyone's history,
/// kept verbatim from <c>docs/roadmap/queries.tsv</c> (fixture version = that file's git blob id). Test input only.
/// </summary>
internal static class FeatureQuestions
{
    public const string FileName = "feature-queries.tsv";
    public const string Dev = "dev", Holdout = "holdout", Negative = "all-negative";

    /// <summary>The fixture's topic ids that the catalog names differently, and why. Changing a label needs a reason here
    /// and a rerun of both baselines (docs/launcher.md, Tests).</summary>
    public static readonly IReadOnlyDictionary<string, (string Id, string Why)> Labels = new Dictionary<string, (string, string)>
    {
        ["settings.bar"] = ("bar.settings", "the catalog files the bar's settings under The bar"),
        ["present.keys"] = ("settings.present", "Present mode is a launcher setting in the catalog"),
        ["app.location"] = ("file.location", "one feature: Ctrl+Shift+E opens the location of an app, a file or a window"),
        ["file.path"] = ("file.partial", "the catalog's file.path is Go to a typed path; finding by part of a path is file.partial"),
    };

    public static string CatalogId(string topic) => Labels.TryGetValue(topic, out var label) ? label.Id : topic;

    public static IReadOnlyList<FeatureQuestion> Load() =>
        Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", FileName), Encoding.UTF8));

    /// <summary>Lower case, single spaces, no punctuation at the ends: two questions that differ only so are duplicates.</summary>
    public static string Normalize(string text) =>
        string.Join(' ', text.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('.', '?', '!', ',', ';', ':');

    /// <summary>Strict: a header, three tab-separated columns, a known split, a topic for every question (<c>-</c> only
    /// for ordinary searches), no duplicate question. The text is taken literally (a lone <c>"</c> is a question).</summary>
    public static IReadOnlyList<FeatureQuestion> Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 0 || lines[0] != "split\texpected\tquery") throw new FormatException("line 1: expected the header split, expected, query");
        var questions = new List<FeatureQuestion>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 1; i < lines.Length; i++)
        {
            int line = i + 1;
            if (lines[i].Length == 0 && i == lines.Length - 1) break;
            var columns = lines[i].Split('\t');
            if (columns.Length != 3) throw new FormatException($"line {line}: {columns.Length} columns, expected 3");
            var (split, topic, question) = (columns[0], columns[1], columns[2]);
            if (split is not (Dev or Holdout or Negative)) throw new FormatException($"line {line}: unknown split '{split}'");
            if (question.Trim().Length == 0) throw new FormatException($"line {line}: no question");
            bool negative = split == Negative;
            if (negative != (topic == "-")) throw new FormatException($"line {line}: '{topic}' for split {split}");
            if (!negative && topic.Trim().Length == 0) throw new FormatException($"line {line}: no topic");
            var key = Normalize(question);
            if (seen.TryGetValue(key, out int first)) throw new FormatException($"line {line}: same question as line {first}");
            seen[key] = line;
            questions.Add(new FeatureQuestion(line, split, topic, negative ? null : CatalogId(topic), question));
        }
        return questions;
    }
}

/// <summary>How well a ranker put the expected feature first, in the first three, its reciprocal rank and misses.</summary>
internal sealed class BenchmarkScore
{
    public sealed class Tally
    {
        public int Count, First, Three, Missing;
        public double ReciprocalRanks;
        public double Mrr => Count == 0 ? 0 : ReciprocalRanks / Count;
    }

    public readonly SortedDictionary<string, Tally> BySplit = new(StringComparer.Ordinal);
    public readonly SortedDictionary<string, Tally> ByTopic = new(StringComparer.Ordinal);
    public readonly Dictionary<(string Expected, string Got), int> Confusions = [];
    public readonly List<string> HoldoutMisses = [];

    public static BenchmarkScore Of(IEnumerable<FeatureQuestion> questions, Func<string, IReadOnlyList<string>> rank)
    {
        var score = new BenchmarkScore();
        foreach (var q in questions)
        {
            if (q.Expected is not { } expected) continue;
            var ids = rank(q.Text);
            int at = -1;
            for (int i = 0; i < ids.Count; i++) if (ids[i] == expected) { at = i; break; }
            foreach (var tally in new[] { Get(score.BySplit, q.Split), Get(score.ByTopic, expected) })
            {
                tally.Count++;
                if (at == 0) tally.First++;
                if (at is >= 0 and < 3) tally.Three++;
                if (at < 0) tally.Missing++;
                if (at >= 0) tally.ReciprocalRanks += 1.0 / (at + 1);
            }
            if (at != 0)
            {
                var got = ids.Count > 0 ? ids[0] : "(nothing)";
                score.Confusions[(expected, got)] = score.Confusions.GetValueOrDefault((expected, got)) + 1;
            }
            if (q.Split == FeatureQuestions.Holdout && at is < 0 or >= 3) score.HoldoutMisses.Add(expected);
        }
        return score;

        static Tally Get(SortedDictionary<string, Tally> map, string key)
        {
            if (!map.TryGetValue(key, out var tally)) map[key] = tally = new Tally();
            return tally;
        }
    }

    public Tally Split(string split) => BySplit.GetValueOrDefault(split) ?? new Tally();

    /// <summary>A Markdown table row per split, then the worst topics and confusions (ids only: no question text).</summary>
    public IEnumerable<string> Report(string name)
    {
        yield return $"### {name}";
        yield return "| split | n | first | top 3 | MRR | missing |";
        yield return "|---|---|---|---|---|---|";
        foreach (var (split, t) in BySplit)
            yield return string.Create(CultureInfo.InvariantCulture, $"| {split} | {t.Count} | {t.First} | {t.Three} | {t.Mrr:0.000} | {t.Missing} |");
        var weak = ByTopic.Where(p => p.Value.Three < p.Value.Count).OrderBy(p => (double)p.Value.Three / p.Value.Count).ThenBy(p => p.Key)
            .Select(p => $"{p.Key} {p.Value.Three}/{p.Value.Count}").ToList();
        yield return "Topics not always in the first three: " + (weak.Count == 0 ? "none" : string.Join(", ", weak));
        yield return "Worst confusions (expected → first): " + string.Join(", ", Confusions.OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key.Expected).Take(10).Select(p => $"{p.Key.Expected} → {p.Key.Got} ×{p.Value}"));
        yield return "Holdout misses (not in the first three): " + (HoldoutMisses.Count == 0 ? "none" : string.Join(", ", HoldoutMisses));
    }
}

/// <summary>Warmed timing: median and 95th percentile of a call, in milliseconds.</summary>
internal static class Timing
{
    public static (double Median, double P95) Of<T>(IReadOnlyList<T> inputs, Action<T> call, int rounds = 5)
    {
        foreach (var input in inputs) call(input);
        var times = new List<double>(inputs.Count * rounds);
        for (int round = 0; round < rounds; round++)
            foreach (var input in inputs)
            {
                var watch = Stopwatch.StartNew();
                call(input);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
        times.Sort();
        return (times[times.Count / 2], times[Math.Min(times.Count - 1, (int)(times.Count * 0.95))]);
    }
}

/// <summary>
/// An All search over realistic ordinary results, routed the way the search box routes typed text (a prefix picks its
/// scope, <c>#</c> opens the window's actions), for counting help offers where none belong. Synthetic data only.
/// </summary>
internal sealed class OrdinaryAll : IDisposable
{
    private readonly TempDir _dir = new();
    public readonly SettingsStore Settings;
    public readonly SearchEngine Engine;
    private readonly WmSnapshot _wm;

    /// <summary>A provider that matches titles the way the real ones do (letter by letter for apps only).</summary>
    private sealed class Titles(ResultKind kind, string[] titles, bool hidesLoose = true, Func<int, WmWindow?>? window = null) : ISearchProvider
    {
        public int Priority => 0;
        public ResultKind Kind => kind;

        public IEnumerable<ProviderResult> Search(SearchContext context)
        {
            if (context.IsHome) yield break;
            for (int i = 0; i < titles.Length; i++)
            {
                var match = context.Match(titles[i]);
                if (!match.Found || (hidesLoose && context.Hides(match, false))) continue;
                yield return new ProviderResult(TestData.Item(titles[i], $"{kind}:{i}"), match, window?.Invoke(i));
            }
        }
    }

    private sealed class TypedPaths : ISearchProvider
    {
        public int Priority => 0;
        public ResultKind Kind => ResultKind.Path;

        public IEnumerable<ProviderResult> Search(SearchContext context)
        {
            if (context.Scope == SearchScope.All && TypedPath.LooksLikePath(context.TypedText))
                yield return new ProviderResult(TestData.Item(context.TypedText.Trim(), "path:typed"), new TextMatch(MatchQuality.Exact, 1000), Pinned: true);
        }
    }

    public OrdinaryAll(string? settingsJson = null)
    {
        Settings = TestData.Settings(_dir, settingsJson);
        var paster = new ClipboardPaster(new NoClipboard(), new NoInput(), _ => Task.CompletedTask);
        WmWindow[] windows =
        [
            TestData.Window("Inbox - Outlook", "outlook"),
            TestData.Window("README.md - Visual Studio Code", "Code", "12"),
            TestData.Window("Move Window - Documentation - Google Chrome", "chrome", "13"),
        ];
        _wm = TestData.Snapshot(windows);
        Engine = new SearchEngine(
        [
            new Titles(ResultKind.App, ["Google Chrome", "Visual Studio Code", "Outlook", "Windows Terminal", "Word", "Notepad",
                "Calculator", "Settings", "Clock", "Snipping Tool", "File Explorer", "Task Manager", "Microsoft Edge", "Teams"], hidesLoose: false),
            new Titles(ResultKind.Window, [.. windows.Select(w => w.Title)], window: i => windows[i]),
            new Titles(ResultKind.File, ["readme.md", "My report.docx", "Release notes.txt", "Project plan.xlsx", "notes.txt",
                "move-window.md", "Downloads", "timer.py", "top-10.csv", "terminal-profiles.json"]),
            new Titles(ResultKind.Setting, ["Display", "Make text bigger", "Sound", "Taskbar", "Default apps", "Multitasking",
                "Edit the system environment variables", "Clipboard settings"]),
            new Titles(ResultKind.Command, ["Help", "Reload GlazeWM", "Sync workspaces", "Settings (launcher)"]),
            new TypedPaths(),
            new CalculatorSearchProvider(paster, () => 42),
            new WebSearchProvider(() => Settings.Current),
        ], TestData.Usage(_dir), TestData.Aliases(Settings), Settings);
    }

    /// <summary>The rows the box shows for <paramref name="typed"/> typed into All; null when it isn't a search
    /// (<c>#</c> opens the window's actions).</summary>
    public List<ResultItem>? Search(string typed)
    {
        if (typed.StartsWith('#')) return null;
        var scope = SearchScope.All;
        var text = typed;
        if (typed.Length > 0 && typed is not (['.', '\\' or '/', ..] or ['.', '.', '\\' or '/', ..])
            && !(typed.Length > 3 && typed[0] == '"' && TypedPath.LooksLikePath(typed))
            && Engine.ForPrefix(typed[0]) is { } prefixed)
            (scope, text) = (prefixed, typed[1..]);
        return Engine.Search(Query.Parse(text), _wm, scope);
    }

    /// <summary>The automatic help offers among <paramref name="rows"/> (roadmap S3).</summary>
    public static IEnumerable<ResultItem> Offers(IEnumerable<ResultItem>? rows) =>
        rows?.Where(row => row.Id.StartsWith("help:offer:", StringComparison.Ordinal)) ?? [];

    public void Dispose() => _dir.Dispose();

    private sealed class NoClipboard : IClipboardWriter
    {
        public void SetText(string text) { }
        public void SetImage(byte[] png) { }
        public void SetFiles(IReadOnlyList<string> paths) { }
    }

    private sealed class NoInput : IPasteInput
    {
        public IntPtr Foreground() => 42;
        public bool IsWindow(IntPtr hwnd) => true;
        public void SendPaste() { }
    }
}
