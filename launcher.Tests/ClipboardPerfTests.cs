using System.Diagnostics;
using Xunit.Abstractions;

namespace GlazeLauncher.Tests;

/// <summary>
/// Clipboard history speed with a large synthetic history: startup (opening the database and loading the in-memory
/// cache), adding an entry (from <see cref="ClipboardHistory.Add"/> until it's written), and every keystroke of typical
/// 1–3 word queries, both the instant in-memory part (the provider) and the full-text index part (the background task).
/// Normal runs use 10,000 texts and 200 images; <c>GLAZE_CLIPBOARD_BENCH=full</c> uses 100,000 texts (mixed sizes) and
/// 2,000 images (see docs/launcher.md, Search speed). Prints the numbers; the bounds are generous for busy machines.
/// </summary>
[Trait("Category", "Perf")] // timing budgets; skip with --filter Category!=Perf
public sealed class ClipboardPerfTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _dir = new();
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public void Dispose() => _dir.Dispose();

    private static readonly string[] Common =
    [
        "the", "and", "report", "invoice", "meeting", "budget", "project", "customer", "order", "server", "error", "update",
        "release", "note", "draft", "final", "price", "total", "account", "address", "email", "phone", "table", "value", "data",
        "quarterly", "summary", "review", "deploy", "config", "build", "test", "result", "number", "status", "team",
    ];

    private static readonly string[] Syllables =
    [
        "ka", "lo", "mi", "ne", "ra", "to", "su", "vi", "ber", "con", "dex", "fal", "gor", "han", "jin", "lum", "mor", "nex",
        "pol", "quar", "ret", "sim", "tor", "ven", "wex", "zan", "ap", "el", "ish", "or", "un",
    ];

    private static readonly string[] Sources = ["notepad", "chrome", "msedge", "Code", "OUTLOOK", "EXCEL", "explorer", "Teams"];

    private static string[] Vocabulary(Random random) =>
    [
        .. Common,
        .. Enumerable.Range(0, 4000).Select(_ => string.Concat(Enumerable.Range(0, random.Next(2, 4)).Select(_ => Syllables[random.Next(Syllables.Length)]))).Distinct(),
    ];

    private static string Text(Random random, string[] vocabulary, int length)
    {
        var builder = new System.Text.StringBuilder(length + 16);
        while (builder.Length < length)
        {
            if (builder.Length > 0) builder.Append(random.Next(14) == 0 ? '\n' : ' ');
            builder.Append(random.Next(10) == 0 ? random.Next(1000, 9999).ToString() :
                random.Next(3) == 0 ? Common[random.Next(Common.Length)] : vocabulary[random.Next(vocabulary.Length)]);
        }
        return builder.ToString();
    }

    /// <summary>84 % short (20–200 characters), 15 % medium (to 3,000), 1 % large (5,000–50,000).</summary>
    private static int Length(Random random) => random.Next(100) switch
    {
        < 84 => random.Next(20, 200),
        < 99 => random.Next(200, 3000),
        _ => random.Next(5000, 50_000),
    };

    private static (double P50, double P95, double Max) Stats(List<double> times)
    {
        times.Sort();
        return (times[times.Count / 2], times[(int)(times.Count * 0.95)], times[^1]);
    }

    [Fact]
    public void Search_insert_and_startup_stay_fast_with_a_large_history()
    {
        bool full = Environment.GetEnvironmentVariable("GLAZE_CLIPBOARD_BENCH") == "full";
        int texts = full ? 100_000 : 10_000, images = full ? 2_000 : 200;
        var random = new Random(42);
        var vocabulary = Vocabulary(random);

        // ---- build the history straight through the store (batched like the writer) ----
        var build = Stopwatch.StartNew();
        var start = DateTime.UtcNow.AddDays(-400);
        long textChars = 0;
        using (var store = new ClipboardStore(_dir.File("clipboard.db"), _dir.File("clipboard-images")))
        {
            store.Open();
            var tx = store.Begin();
            int imageEvery = texts / images;
            for (int i = 0; i < texts; i++)
            {
                var text = Text(random, vocabulary, Length(random));
                textChars += text.Length;
                var copied = start.AddMinutes(i * 5);
                store.AddText(text, Sources[random.Next(Sources.Length)], copied);
                if (i % imageEvery == 0)
                {
                    var png = ClipboardHistoryTests.Png(64 + random.Next(200), 48 + random.Next(150), i);
                    store.AddImage(ClipboardImages.Process(png, png: true)!, "mspaint", copied.AddSeconds(1));
                }
                if (i % 5000 != 4999) continue;
                tx.Commit();
                tx.Dispose();
                tx = store.Begin();
            }
            tx.Commit();
            tx.Dispose();
            output.WriteLine($"built {texts:N0} texts ({textChars / 1048576.0:0.0} M characters) and {store.Images:N0} images in " +
                $"{build.Elapsed.TotalSeconds:0.0} s; {store.UsedBytes() / 1048576.0:0.0} MB in use");
        }

        // ---- startup: open, load the newest 2,000 and the pinned ones (cold: the first in this process, with JIT) ----
        var settings = TestData.Settings(_dir, """{ "clipboard": { "maxSizeMB": 8192 } }""");
        double Open()
        {
            var watch = Stopwatch.StartNew();
            var h = new ClipboardHistory(() => settings.Current.Clipboard, _dir.Path);
            h.Configure(true, true);
            h.Flush();
            double ms = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(ClipboardHistory.CacheSize, h.Entries.Count);
            h.Dispose();
            return ms;
        }
        double coldMs = Open();
        var warm = Enumerable.Range(0, 5).Select(_ => Open()).ToList();
        double startupMs = warm.Min();
        output.WriteLine($"startup (open + cache of {ClipboardHistory.CacheSize:N0}): cold {coldMs:0} ms, warm {startupMs:0} ms (best of 5)");
        using var history = new ClipboardHistory(() => settings.Current.Clipboard, _dir.Path);
        history.Configure(true, true);
        history.Flush();

        // ---- adding: Add until written (the writer thread's work, plus the hand-over) ----
        var inserts = new List<double>();
        for (int i = 0; i < 300; i++)
        {
            var text = $"inserted {i} " + Text(random, vocabulary, Length(random) % 2000 + 20);
            var watch = Stopwatch.StartNew();
            Assert.True(history.Add(new ClipboardCapture(text, Source: "notepad")));
            history.Flush();
            inserts.Add(watch.Elapsed.TotalMilliseconds);
        }
        var screenshot = ClipboardImages.Encode(ClipboardHistoryTests.Bitmap(1920, 1080, 77));
        var imageWatch = Stopwatch.StartNew();
        Assert.True(history.Add(new ClipboardCapture(null, Source: "SnippingTool") { Image = screenshot, ImageIsPng = true }));
        history.Flush();
        double imageMs = imageWatch.Elapsed.TotalMilliseconds;
        var (insertP50, insertP95, _) = Stats(inserts);
        output.WriteLine($"insert text: p50 {insertP50:0.00} ms, p95 {insertP95:0.00} ms over {inserts.Count}; " +
            $"a 1920×1080 PNG: {imageMs:0} ms (writer thread)");

        // ---- every keystroke of typical queries ----
        var queries = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            int words = 1 + random.Next(3);
            var picked = Enumerable.Range(0, words).Select(_ => random.Next(2) == 0 ? Common[random.Next(Common.Length)] : vocabulary[random.Next(vocabulary.Length)]);
            queries.Add((i % 4 == 0 ? "*" : "") + string.Join(" ", picked));
        }
        var keystrokes = queries.SelectMany(q => Enumerable.Range(1, q.Length).Select(n => q[..n]))
            .Where(k => !k.EndsWith(' ') && k != "*").ToList();
        var paster = new ClipboardPaster(new NullClipboard(), new NullInput());
        var provider = new ClipboardSearchProvider(history, paster, () => IntPtr.Zero);
        var cache = new List<double>();
        var index = new List<double>();
        var both = new List<double>();
        int found = 0;
        var slowest = new List<(double Ms, string Keystroke, int Hits)>();
        foreach (var keystroke in keystrokes)
        {
            var query = Query.Parse(keystroke).ToLower();
            var context = new SearchContext(query, TestData.Snapshot(), NoRecents, AliasBook.NoHits, SearchScope.Clipboard);
            var watch = Stopwatch.StartNew();
            int rows = provider.Search(context).Count();
            double sync = watch.Elapsed.TotalMilliseconds;
            cache.Add(sync);
            watch.Restart();
            int hits = history.SearchDatabase(context.Terms).Count;
            double fts = watch.Elapsed.TotalMilliseconds;
            index.Add(fts);
            slowest.Add((fts, keystroke, hits));
            both.Add(sync + fts);
            if (rows + hits > 0) found++;
        }
        output.WriteLine("slowest index searches: " + string.Join(", ", slowest.OrderByDescending(s => s.Ms).Take(6)
            .Select(s => $"\"{s.Keystroke}\" {s.Ms:0} ms ({s.Hits} hits)")));
        var (cacheP50, cacheP95, cacheMax) = Stats(cache);
        var (indexP50, indexP95, indexMax) = Stats(index);
        var (bothP50, bothP95, _) = Stats(both);
        output.WriteLine($"keystroke, in-memory part (UI thread): p50 {cacheP50:0.00} ms, p95 {cacheP95:0.00} ms, max {cacheMax:0.0} ms over {keystrokes.Count}");
        output.WriteLine($"keystroke, full-text index (background): p50 {indexP50:0.00} ms, p95 {indexP95:0.00} ms, max {indexMax:0.0} ms");
        output.WriteLine($"keystroke, both: p50 {bothP50:0.00} ms, p95 {bothP95:0.00} ms; {found} of {keystrokes.Count} found something");

        Assert.True(found > keystrokes.Count / 2, "most keystrokes find something");
        // Targets: search p95 under 10 ms, an insert under 5 ms, startup under 100 ms. The bounds are generous.
        Assert.True(cacheP95 < 50, $"in-memory p95 {cacheP95:0.0} ms");
        Assert.True(indexP95 < 250, $"index p95 {indexP95:0.0} ms");
        Assert.True(insertP95 < 60, $"insert p95 {insertP95:0.0} ms");
        Assert.True(startupMs < 3000, $"startup {startupMs:0} ms");
    }

    private sealed class NullClipboard : IClipboardWriter
    {
        public void SetText(string text) { }
        public void SetImage(byte[] png) { }
        public void SetFiles(IReadOnlyList<string> paths) { }
    }

    private sealed class NullInput : IPasteInput
    {
        public IntPtr Foreground() => IntPtr.Zero;
        public bool IsWindow(IntPtr hwnd) => false;
        public void SendPaste() { }
    }
}
