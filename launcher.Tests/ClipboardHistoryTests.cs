using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlazeLauncher.Tests;

/// <summary>Clipboard history: the SQLite store, limits, migration, images and files, the provider, its actions and
/// pasting. The clipboard and the keyboard are fakes (<see cref="FakeClipboard"/>, <see cref="FakeInput"/>): no test reads,
/// writes or types anything real. All text and images are synthetic; each test has its own data folder.</summary>
public sealed class ClipboardHistoryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;
    private DateTime _now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public ClipboardHistoryTests()
    {
        _settings = TestData.Settings(_dir);
        _aliases = TestData.Aliases(_settings);
    }

    public void Dispose()
    {
        foreach (var history in _histories) history.Dispose();
        _dir.Dispose();
    }

    private sealed class FakeClipboard : IClipboardWriter
    {
        public List<string> Log { get; init; } = [];
        public void SetText(string text) => Log.Add("set:" + text);
        public void SetRich(string text, byte[]? html, byte[]? rtf) =>
            Log.Add($"rich:{text}|html:{(html is null ? "-" : System.Text.Encoding.UTF8.GetString(html))}|rtf:{(rtf is null ? "-" : System.Text.Encoding.ASCII.GetString(rtf))}");
        public void SetImage(byte[] png) => Log.Add($"image:{png.Length}");
        public void SetFiles(IReadOnlyList<string> paths) => Log.Add("files:" + string.Join("|", paths));
    }

    private sealed class FakeInput(List<string> log) : IPasteInput
    {
        public IntPtr Front { get; set; }
        /// <summary>Polls of the foreground until the target comes to the front (the launcher hiding).</summary>
        public int FrontAfter { get; set; }
        public IntPtr Target { get; set; }
        public bool Exists { get; set; } = true;

        public IntPtr Foreground() => FrontAfter-- > 0 ? Front : Target;
        public bool IsWindow(IntPtr hwnd) => Exists;
        public void SendPaste() => log.Add("ctrl+v");
    }

    private readonly List<ClipboardHistory> _histories = [];

    private string Db => _dir.File("clipboard.db");
    private string Images => _dir.File("clipboard-images");

    /// <summary>A history in the test folder on the test clock, switched on and kept after restarts unless told otherwise.</summary>
    private ClipboardHistory History(bool enabled = true, bool keep = true)
    {
        var history = new ClipboardHistory(() => _settings.Current.Clipboard, _dir.Path, () => _now);
        _histories.Add(history);
        history.Configure(enabled, keep);
        history.Flush();
        return history;
    }

    private static ClipboardCapture Copy(string text, string? source = null) => new(text, Source: source);

    private static void Add(ClipboardHistory history, params string[] texts)
    {
        foreach (var text in texts) Assert.True(history.Add(Copy(text)));
        history.Flush();
    }

    private static SearchContext Context(string query, SearchScope scope = SearchScope.Clipboard) =>
        new(Query.Parse(query).ToLower(), TestData.Snapshot(), NoRecents, AliasBook.NoHits, scope);

    private static readonly Func<TimeSpan, Task> NoWait = _ => Task.CompletedTask;

    private (ClipboardSearchProvider Provider, List<string> Log, FakeInput Input) Provider(ClipboardHistory history, IntPtr? target = null)
    {
        var log = new List<string>();
        var input = new FakeInput(log) { Target = target ?? 42 };
        var paster = new ClipboardPaster(new FakeClipboard { Log = log }, input, NoWait);
        return (new ClipboardSearchProvider(history, paster, () => input.Target, () => _now), log, input);
    }

    [Fact]
    public async Task An_alias_pins_its_entry_finds_it_in_All_and_goes_when_the_entry_is_deleted()
    {
        var history = History();
        Add(history, "alpha text", "beta text");
        var paster = new ClipboardPaster(new FakeClipboard(), new FakeInput([]), NoWait);
        var provider = new ClipboardSearchProvider(history, paster, () => IntPtr.Zero, () => _now) { Aliases = _aliases };
        var engine = new SearchEngine([provider], TestData.Usage(_dir), _aliases, _settings);
        var entry = history.Entries.Single(e => e.Text == "alpha text");

        Assert.True(_aliases.Add("sig", "clip:" + entry.Id));
        history.Flush();
        Assert.True(history.Entries.Single(e => e.Id == entry.Id).Pinned);

        var row = Assert.Single(engine.Search(Query.Parse("sig"), TestData.Snapshot()), r => !r.IsHeader);
        Assert.Equal("alpha text", row.Title);
        Assert.Equal("sig", row.MatchedAlias);
        Assert.Equal("alpha text", provider.DescribeAlias("clip:" + entry.Id));

        await provider.ActionsFor(entry).Single(a => a.Title == "Delete entry").Run!();
        history.Flush();
        Assert.Null(_aliases.TargetOf("sig"));
        Assert.Null(provider.DescribeAlias("clip:" + entry.Id));
    }

    /// <summary>A synthetic PNG: a gradient with a seed-dependent pattern (each seed a different picture).</summary>
    internal static byte[] Png(int width, int height, int seed = 0) => ClipboardImages.Encode(Bitmap(width, height, seed));

    internal static BitmapSource Bitmap(int width, int height, int seed)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                pixels[i] = (byte)(x * 7 + seed);
                pixels[i + 1] = (byte)(y * 5 + seed * 3);
                pixels[i + 2] = (byte)((x ^ y) + seed * 11);
                pixels[i + 3] = 255;
            }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>The same picture as <c>CF_DIB</c> bytes: a BITMAPINFOHEADER and bottom-up 32-bit rows.</summary>
    private static byte[] Dib(int width, int height, int seed)
    {
        var source = Bitmap(width, height, seed);
        var top = new byte[width * height * 4];
        source.CopyPixels(top, width * 4, 0);
        var dib = new byte[40 + top.Length];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(width).CopyTo(dib, 4);
        BitConverter.GetBytes(height).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);
        BitConverter.GetBytes((short)32).CopyTo(dib, 14);
        for (int y = 0; y < height; y++) Array.Copy(top, (height - 1 - y) * width * 4, dib, 40 + y * width * 4, width * 4);
        return dib;
    }

    // ---- the store ----

    [Fact]
    public void The_same_text_moves_to_the_top_instead_of_repeating()
    {
        var history = History();
        Assert.True(history.Add(Copy("alpha", "notepad")));
        history.Add(Copy("beta"));
        history.Flush();
        _now = _now.AddMinutes(5);
        Add(history, "alpha"); // pasted again from the history: the launcher itself, no source

        Assert.Equal(["alpha", "beta"], history.Entries.Select(e => e.Text));
        Assert.Equal("notepad", history.Entries[0].Source);
        Assert.Equal(_now, history.Entries[0].Copied);
        Assert.Equal(2, history.Usage.Entries);
    }

    [Fact]
    public void Private_blank_huge_and_excluded_app_copies_are_never_kept()
    {
        var history = History();
        Assert.False(history.Add(new ClipboardCapture("hunter2-synthetic", Excluded: true)));   // a password manager's copy
        Assert.False(history.Add(new ClipboardCapture(null)));                                    // nothing usable
        Assert.False(history.Add(Copy("  \r\n\t ")));
        Assert.False(history.Add(Copy(new string('x', ClipboardHistory.MaxTextLength + 1))));
        Assert.False(history.Add(Copy("from the vault", "keepass")));                             // in excludedApps (any case)
        Assert.True(history.Add(Copy(new string('x', ClipboardHistory.MaxTextLength))));
        history.Flush();
        var entry = Assert.Single(history.Entries);
        Assert.True(entry.IsPartial);                       // only the start is in memory…
        Assert.Equal(ClipboardHistory.MaxTextLength, history.FullText(entry).Length);   // …the rest is read for pasting
    }

    [Fact]
    public void Count_and_age_limits_are_optional_and_spare_pinned_entries()
    {
        var history = History();
        Add(history, "old");
        history.SetPinned(history.Entries[0].Id, true);
        _now = _now.AddDays(1);
        Add(history, "one", "two", "three");
        Assert.Equal(4, history.Entries.Count);              // no limits by default

        Assert.True(_settings.Update(s => s.Clipboard.KeepEntries = 2));
        history.Configure(true, true);
        history.Flush();
        Assert.Equal(["three", "two", "old"], history.Entries.Select(e => e.Text));

        Assert.True(_settings.Update(s => { s.Clipboard.KeepEntries = 0; s.Clipboard.KeepDays = 1; }));
        _now = _now.AddDays(1.5);
        history.Configure(true, true);
        history.Flush();
        Assert.Equal(["old"], history.Entries.Select(e => e.Text));   // pinned: kept past the age limit
        Assert.Equal(1, history.Usage.Entries);
    }

    [Fact]
    public void Settings_defaults_clamping_and_the_older_keys()
    {
        var defaults = new LauncherSettings().Clipboard;
        Assert.Equal((true, 1024, 0, 0, true, true), (defaults.KeepAfterRestart, defaults.MaxSizeMB, defaults.KeepEntries,
            defaults.KeepDays, defaults.Images, defaults.Files));
        Assert.Contains("KeePass", defaults.ExcludedApps);
        Assert.True(new LauncherSettings().Search.Providers.Clipboard);
        Assert.Equal(0, new LauncherSettings().Search.SectionSizes.Clipboard);

        var store = TestData.Settings(_dir, """
            { "clipboard": { "maxSizeMB": 1, "keepEntries": -5, "keepDays": 99999, "excludedApps": [" Foo.exe ", "foo", ""],
                             "persist": false, "maxEntries": 100, "maxAgeDays": 7 } }
            """);
        var clipboard = store.Current.Clipboard;
        Assert.Equal((ClipboardSettings.MinSizeMB, 0, ClipboardSettings.KeepDaysLimit), (clipboard.MaxSizeMB, clipboard.KeepEntries, clipboard.KeepDays));
        Assert.Equal(["Foo"], clipboard.ExcludedApps);
        Assert.True(clipboard.KeepAfterRestart);             // the old "persist: false" doesn't carry over
        Assert.True(store.Update(s => s.Clipboard.Images = false));
        var saved = File.ReadAllText(store.FilePath);
        Assert.DoesNotContain("persist", saved);
        Assert.DoesNotContain("maxEntries", saved);
        Assert.DoesNotContain("maxAgeDays", saved);
    }

    [Fact]
    public void Turning_it_off_deletes_the_history_and_ignores_new_copies()
    {
        var history = History();
        Add(history, "alpha");
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(8, 8), ImageIsPng = true }));
        history.Flush();
        Assert.NotEmpty(Directory.GetFiles(Images));

        history.Configure(enabled: false, keepAfterRestart: true);
        history.Flush();
        Assert.Empty(history.Entries);
        Assert.False(File.Exists(Db));
        Assert.False(Directory.Exists(Images));
        Assert.False(history.Add(Copy("beta")));

        history.Configure(enabled: true, keepAfterRestart: true);
        history.Flush();
        Assert.True(history.Add(Copy("gamma")));
        history.Flush();
        Assert.Equal(["gamma"], history.Entries.Select(e => e.Text));
    }

    [Fact]
    public void The_history_survives_a_restart_unless_it_shouldnt()
    {
        var first = History();
        Add(first, "kept across restarts");
        first.Dispose();

        var second = History();
        Assert.Equal(["kept across restarts"], second.Entries.Select(e => e.Text));

        second.Configure(enabled: true, keepAfterRestart: false);   // deleted at quit…
        second.Dispose();
        Assert.False(File.Exists(Db));

        var third = History(keep: true);
        Add(third, "copied while not kept");
        third.Dispose();
        var fourth = History(keep: false);                          // …and at start
        Assert.Empty(fourth.Entries);
    }

    [Fact]
    public void The_older_encrypted_file_is_imported_once_then_deleted()
    {
        var legacy = _dir.File("clipboard.dat");
        DpapiClipboardVault.Save(legacy,
        [
            new("newer synthetic line", _now.AddMinutes(-1), "notepad"),
            new("older synthetic line", _now.AddHours(-2), null),
        ]);
        Assert.DoesNotContain("synthetic", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(legacy)));

        var history = History();
        Assert.Equal(["newer synthetic line", "older synthetic line"], history.Entries.Select(e => e.Text));
        Assert.Equal("notepad", history.Entries[0].Source);
        Assert.Equal(_now.AddHours(-2), history.Entries[1].Copied);
        Assert.False(File.Exists(legacy));

        File.WriteAllBytes(legacy, [1, 2, 3, 4]);                    // a broken file: skipped and deleted
        history.Dispose();
        var again = History();
        Assert.Equal(2, again.Entries.Count);
        Assert.False(File.Exists(legacy));
    }

    [Fact]
    public void Over_the_size_cap_the_oldest_unpinned_entries_go()
    {
        Assert.True(_settings.Update(s => s.Clipboard.MaxSizeMB = ClipboardSettings.MinSizeMB));
        var history = History();
        var random = new Random(7);
        string Block(int i) => $"block {i} " + string.Concat(Enumerable.Range(0, 60_000).Select(_ => (char)('a' + random.Next(26))));
        Add(history, Block(0));
        long pinned = history.Entries[0].Id;
        history.SetPinned(pinned, true);
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(300, 200, 1), ImageIsPng = true }));
        for (int i = 1; i <= 300; i++) history.Add(Copy(Block(i)));
        history.Flush();

        var usage = history.Usage;
        Assert.True(usage.Bytes <= _settings.Current.Clipboard.MaxSizeBytes, $"{usage.Bytes / 1024} KB in use");
        Assert.Contains(history.Entries, e => e.Id == pinned);
        Assert.Contains(history.Entries, e => e.Text.StartsWith("block 300 "));
        Assert.DoesNotContain(history.Entries, e => e.Text.StartsWith("block 1 "));
        Assert.DoesNotContain(history.Entries, e => e.Kind == ClipboardKind.Image);
        Assert.Empty(Directory.GetFiles(Images));                   // the evicted image's file went too
        Assert.True(usage.Entries < 301);
    }

    [Fact]
    public void An_image_file_another_program_holds_is_deleted_once_it_lets_go_or_at_the_next_start()
    {
        var history = History();
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(30, 20, 1), ImageIsPng = true }));
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(30, 20, 2), ImageIsPng = true }));
        history.Flush();
        var (first, second) = (history.Entries[1], history.Entries[0]);

        // Held briefly (as an antivirus scan does): deleted on the retry after the transaction.
        var firstPath = history.ImagePath(first)!;
        var scan = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        // Its own thread, not a timer on the thread pool, which a busy run can delay past the retries.
        new Thread(() => { Thread.Sleep(30); scan.Dispose(); }) { IsBackground = true }.Start();
        history.Delete(first.Id);
        history.Flush();
        Assert.False(File.Exists(firstPath));

        // Held past the retries: left, and swept when the history opens again.
        var secondPath = history.ImagePath(second)!;
        using (new FileStream(secondPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            history.Delete(second.Id);
            history.Flush();
            Assert.True(File.Exists(secondPath));
        }
        history.Dispose();
        History();
        Assert.Empty(Directory.GetFiles(Images));
    }

    [Fact]
    public void Clearing_a_range_or_everything_keeps_pinned_entries()
    {
        var history = History();
        _now = _now.AddHours(-3);
        Add(history, "three hours ago", "pinned long ago");
        history.SetPinned(history.Entries[0].Id, true);
        _now = _now.AddHours(2.5);
        Add(history, "half an hour ago");
        _now = _now.AddMinutes(30);

        Assert.Equal(1, history.Clearable(TimeSpan.FromHours(1)));
        history.Clear(TimeSpan.FromHours(1));
        history.Flush();
        Assert.Equal(["pinned long ago", "three hours ago"], history.Entries.Select(e => e.Text));

        history.Clear();
        history.Flush();
        Assert.Equal(["pinned long ago"], history.Entries.Select(e => e.Text));
        Assert.Equal(0, history.Clearable(null));
    }

    [Fact]
    public void Older_entries_and_deep_matches_come_from_the_full_text_index()
    {
        var history = History();
        Add(history, "an early needle-in-haystack note");
        // Push it out of the in-memory cache.
        for (int i = 0; i < ClipboardHistory.CacheSize; i++) history.Add(Copy($"filler entry number {i}"));
        // A long entry whose match is past the cached start.
        history.Add(Copy(new string('a', 20_000) + " a deep marker word " + new string('b', 100)));
        history.Flush();
        Assert.DoesNotContain(history.Entries, e => e.Text.Contains("needle"));

        var terms = new SearchTerms("needle");
        var hit = Assert.Single(history.SearchDatabase(terms));
        Assert.Equal("an early needle-in-haystack note", hit.Title);

        var deep = Assert.Single(history.SearchDatabase(new SearchTerms("marker word")));
        Assert.StartsWith("…", deep.Title);
        Assert.Contains("deep marker word", deep.Title);

        Assert.Empty(history.SearchDatabase(new SearchTerms("ne")));          // under 3 letters: the cache only
        Assert.Empty(history.SearchDatabase(new SearchTerms("word marker"))); // strict: words in order
        Assert.Single(history.SearchDatabase(new SearchTerms("word marker", loose: true)));

        // Through the provider: the first keystroke shows the cache, the index's hits follow with Changed.
        var (provider, _, _) = Provider(history);
        using var arrived = new ManualResetEventSlim();
        history.Changed += arrived.Set;
        Assert.Empty(provider.Search(Context("needle")));
        Assert.True(arrived.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal("an early needle-in-haystack note", Assert.Single(provider.Search(Context("needle"))).Item.Title);
    }

    // ---- images and files ----

    [Fact]
    public void Images_are_stored_as_PNG_files_with_a_thumbnail_and_found_by_size_and_word()
    {
        var history = History();
        var png = Png(40, 30, seed: 5);
        Assert.True(history.Add(new ClipboardCapture(null, Source: "mspaint") { Image = png, ImageIsPng = true }));
        history.Flush();
        var entry = Assert.Single(history.Entries);
        Assert.Equal((ClipboardKind.Image, 40, 30, png.Length), (entry.Kind, entry.Width, entry.Height, (int)entry.Bytes));
        Assert.NotNull(entry.Thumbnail);
        Assert.True(File.Exists(history.ImagePath(entry)));
        Assert.Equal(png, File.ReadAllBytes(history.ImagePath(entry)!));   // a PNG from the clipboard is kept as it came

        // The same picture as a bitmap (CF_DIB) is the same entry, moved to the top.
        _now = _now.AddMinutes(1);
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Dib(40, 30, 5) }));
        history.Flush();
        Assert.Equal(_now, Assert.Single(history.Entries).Copied);
        Assert.Single(Directory.GetFiles(Images));

        var (provider, _, _) = Provider(history);
        foreach (var query in new[] { "image", "40x30", "40×30", "mspaint", _now.ToLocalTime().ToString("yyyy-MM-dd") })
            Assert.Equal("Image 40×30", Assert.Single(provider.Search(Context(query))).Item.Title);
        Assert.Empty(provider.Search(Context("notepad")));
        var row = provider.Search(Context("image")).Single().Item;
        Assert.StartsWith("Clipboard · PNG · ", row.Subtitle);
        Assert.NotNull(row.PreferredIcon?.Cached());

        history.Delete(history.Entries[0].Id);
        history.Flush();
        Assert.Empty(Directory.GetFiles(Images));
    }

    [Fact]
    public void Images_and_files_can_be_switched_off_and_huge_images_are_skipped()
    {
        var history = History();
        Assert.True(_settings.Update(s => { s.Clipboard.Images = false; s.Clipboard.Files = false; }));
        Assert.False(history.Add(new ClipboardCapture(null) { Image = Png(4, 4), ImageIsPng = true }));
        Assert.False(history.Add(new ClipboardCapture(null) { Files = [@"C:\Data\a.txt"] }));
        Assert.True(_settings.Update(s => s.Clipboard.Images = true));

        var huge = new byte[40];
        BitConverter.GetBytes(40).CopyTo(huge, 0);
        BitConverter.GetBytes(10_000).CopyTo(huge, 4);
        BitConverter.GetBytes(10_000).CopyTo(huge, 8);           // 100 MP
        Assert.False(history.Add(new ClipboardCapture(null) { Image = huge }));
        var broken = Png(4, 4)[..40].Concat(new byte[60]).ToArray();   // a PNG header, then junk: accepted, not decodable
        Assert.True(history.Add(new ClipboardCapture(null) { Image = broken, ImageIsPng = true }));
        history.Flush();
        Assert.Empty(history.Entries);                            // nothing decodable was kept
    }

    [Fact]
    public async Task Copied_files_are_kept_as_paths_and_pasted_as_files()
    {
        var history = History();
        Assert.True(history.Add(new ClipboardCapture(null, Source: "explorer") { Files = [@"C:\Data\report.txt", @"C:\Data\notes.md"] }));
        history.Flush();
        var entry = Assert.Single(history.Entries);
        Assert.Equal(ClipboardKind.Files, entry.Kind);

        var (provider, log, _) = Provider(history);
        var row = Assert.Single(provider.Search(Context("notes"))).Item;
        Assert.Equal("report.txt + 1 more", row.Title);
        Assert.Equal(@"Clipboard · 2 files · C:\Data · just now · explorer", row.Subtitle);

        await provider.ActionsFor(entry)[0].Run!();
        Assert.Equal([@"files:C:\Data\report.txt|C:\Data\notes.md", "ctrl+v"], log);
    }

    // ---- the provider ----

    [Fact]
    public void Entries_match_anywhere_in_the_text_but_not_loosely()
    {
        var history = History();
        Add(history, "first line\nsecond line with a needle in it", "Quarterly numbers");
        var (provider, _, _) = Provider(history);

        var start = Assert.Single(provider.Search(Context("quarter")));
        Assert.Equal("Quarterly numbers", start.Item.Title);
        Assert.Equal(MatchQuality.Strong, start.Match.Quality);

        var deep = Assert.Single(provider.Search(Context("needle")));
        Assert.Equal("first line ⏎ second line with a needle in it", deep.Item.Title);

        Assert.Empty(provider.Search(Context("qtn")));    // a subsequence of "Quarterly numbers": not a match
        Assert.Empty(provider.Search(Context("needle @3")));
    }

    [Fact]
    public void A_match_far_into_long_text_shows_the_text_around_it()
    {
        var history = History();
        Add(history, new string('a', 500) + " the marker word " + new string('b', 50));
        var (provider, _, _) = Provider(history);

        var hit = Assert.Single(provider.Search(Context("marker")));
        Assert.StartsWith("…", hit.Item.Title);
        Assert.Contains("the marker word", hit.Item.Title);
        Assert.Equal(MatchQuality.Substring, hit.Match.Quality);
    }

    [Fact]
    public void The_one_line_title_and_the_subtitle()
    {
        Assert.Equal("a ⏎ b ⏎ c", ClipboardSearchProvider.OneLine("a\r\nb\n\tc\n", 0));
        Assert.Equal(240, ClipboardSearchProvider.OneLine(new string('x', 5000), 0).Length);
        Assert.Equal("…cd", ClipboardSearchProvider.OneLine("abcd", 2));

        var entry = new ClipboardEntry(1, "one\ntwo\nthree\n", _now.AddMinutes(-5), "Notepad");
        Assert.Equal("Clipboard · 3 lines · 14 bytes · 5 min ago · Notepad", ClipboardSearchProvider.Describe(entry, _now));
        Assert.Equal("Clipboard · just now", ClipboardSearchProvider.Describe(new ClipboardEntry(2, "short", _now, null), _now));
        // Only the start in memory: the size and lines are the whole text's.
        var partial = new ClipboardEntry(3, "head", _now, null) { Length = 50_000, Lines = 900, Bytes = 50_000 };
        Assert.Equal("Clipboard · 900 lines · 48.8 KB · just now", ClipboardSearchProvider.Describe(partial, _now));
        Assert.Equal("3 h ago", ClipboardSearchProvider.Age(TimeSpan.FromHours(3.5)));
        Assert.Equal("yesterday", ClipboardSearchProvider.Age(TimeSpan.FromHours(30)));
        Assert.Equal("4 days ago", ClipboardSearchProvider.Age(TimeSpan.FromDays(4.2)));
    }

    private SearchEngine Engine(ClipboardHistory history)
    {
        var (provider, _, _) = Provider(history);
        return new SearchEngine([provider, new ClipboardCommandProvider(history)],
            TestData.Usage(_dir), _aliases, _settings);
    }

    [Fact]
    public void Entries_show_only_in_their_scope_pinned_then_newest_unless_All_gets_rows()
    {
        var history = History();
        Add(history, "zeta report", "alpha report", "mid report");
        var engine = Engine(history);

        Assert.Equal(["mid report", "alpha report", "zeta report"],
            engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Clipboard).Select(r => r.Title));
        Assert.Equal(["mid report", "alpha report", "zeta report"],
            engine.Search(Query.Parse("report"), TestData.Snapshot(), SearchScope.Clipboard).Select(r => r.Title));
        Assert.Empty(engine.Search(Query.Parse("report"), TestData.Snapshot()));      // size 0: not in All
        Assert.Empty(engine.Search(Query.Parse(""), TestData.Snapshot()));            // never on the home screen
        Assert.Contains(SearchScope.Clipboard, engine.AvailableScopes());

        history.SetPinned(history.Entries.Single(e => e.Text == "zeta report").Id, true);
        history.Flush();
        var listed = engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Clipboard);
        Assert.Equal(["zeta report", "mid report", "alpha report"], listed.Select(r => r.Title));
        Assert.Equal(ClipboardSearchProvider.PinnedBadge, listed[0].Badge);
        Assert.Equal("", listed[1].Badge);

        Assert.True(_settings.Update(s => s.Search.SectionSizes.Clipboard = 1));
        var all = engine.Search(Query.Parse("report"), TestData.Snapshot()).Select(r => r.Title).ToList();
        Assert.Equal(["Top hit", "mid report", "Clipboard", "alpha report", "Show all 3 clipboard"], all);
        Assert.Empty(engine.Search(Query.Parse(""), TestData.Snapshot()));
    }

    [Fact]
    public void The_switch_off_hides_the_chip_and_the_clear_commands()
    {
        var history = History();
        Add(history, "alpha");
        var engine = Engine(history);
        Assert.Contains("Clear clipboard history",
            engine.Search(Query.Parse("clear clip"), TestData.Snapshot(), SearchScope.Commands).Select(r => r.Title));

        Assert.True(_settings.Update(s => s.Search.Providers.Set(ProviderSwitches.ClipboardKey, false)));
        Assert.DoesNotContain(SearchScope.Clipboard, engine.AvailableScopes());
        Assert.Empty(engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Clipboard));
        Assert.Empty(engine.Search(Query.Parse("clear clip"), TestData.Snapshot(), SearchScope.Commands));
    }

    // ---- actions and pasting ----

    [Fact]
    public async Task Enter_pastes_into_the_previous_window_and_Shift_Enter_only_copies()
    {
        var history = History();
        Add(history, "alpha");
        var (provider, log, input) = Provider(history, target: 42);
        input.Front = 7;
        input.FrontAfter = 3;   // the launcher is still in front for a few polls

        var actions = provider.ActionsFor(history.Entries[0]);
        var paste = actions[0];
        Assert.Equal("Paste", paste.Title);
        Assert.True(paste.Flags.HasFlag(ActionFlags.NoUsage) && paste.Flags.HasFlag(ActionFlags.RestoreFocus));
        await paste.Run!();
        Assert.Equal(["set:alpha", "ctrl+v"], log);

        log.Clear();
        Assert.Equal("Copy only", paste.Shifted!.Title);
        await paste.Shifted.Run!();
        Assert.Equal(["set:alpha"], log);
        Assert.All(actions, a => Assert.True(a.Flags.HasFlag(ActionFlags.NoUsage) || a.IsInert));
    }

    [Fact]
    public async Task Pasting_long_text_or_an_image_reads_it_from_disk_then()
    {
        var history = History();
        var text = new string('q', 30_000) + " end";
        Add(history, text);
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(12, 9, 3), ImageIsPng = true }));
        history.Flush();
        var (provider, log, _) = Provider(history);

        await provider.ActionsFor(history.Entries.Single(e => e.Kind == ClipboardKind.Text))[0].Shifted!.Run!();
        Assert.Equal("set:" + text, Assert.Single(log));

        log.Clear();
        var image = history.Entries.Single(e => e.Kind == ClipboardKind.Image);
        await provider.ActionsFor(image)[0].Run!();
        Assert.Equal([$"image:{image.Bytes}", "ctrl+v"], log);

        // The file is gone (deleted by hand): nothing is pasted and the entry goes.
        log.Clear();
        File.Delete(history.ImagePath(image)!);
        await provider.ActionsFor(image)[0].Run!();
        Assert.DoesNotContain(log, l => l.StartsWith("image:"));
        history.Flush();
        Assert.DoesNotContain(history.Entries, e => e.Kind == ClipboardKind.Image);
    }

    [Fact]
    public async Task Nothing_is_typed_when_the_previous_window_is_gone_or_stays_behind()
    {
        var log = new List<string>();
        var input = new FakeInput(log) { Target = 42, Exists = false };
        var paster = new ClipboardPaster(new FakeClipboard { Log = log }, input, NoWait);
        Assert.False(await paster.PasteAsync("alpha", 42));
        Assert.Equal(["set:alpha"], log);

        log.Clear();
        input.Exists = true;
        input.Front = 7;
        input.FrontAfter = int.MaxValue;   // another window keeps the front
        Assert.False(await paster.PasteAsync("beta", 42));
        Assert.Equal(["set:beta"], log);

        log.Clear();
        Assert.False(await paster.PasteAsync("gamma", IntPtr.Zero));
        Assert.Equal(["set:gamma"], log);
    }

    [Fact]
    public async Task Ctrl_Delete_forgets_an_entry_and_Ctrl_K_pins_it()
    {
        var history = History();
        Add(history, "alpha", "beta");
        var (provider, _, _) = Provider(history);

        var actions = provider.ActionsFor(history.Entries[0]);
        var pin = actions.Single(a => a.Id == "clipboard.keep");
        Assert.Equal(("Keep", "never removed by the limits"), (pin.Title, pin.Detail));
        Assert.True(pin.Flags.HasFlag(ActionFlags.KeepOpen));
        await pin.Run!();
        history.Flush();
        Assert.True(history.Entries[0].Pinned);
        Assert.Contains(provider.ActionsFor(history.Entries[0]), a => a.Title == "Stop keeping");

        var delete = provider.ActionsFor(history.Entries[0]).Single(a => a.Title == "Delete entry");
        Assert.Equal(new KeyChord(System.Windows.Input.Key.Delete, System.Windows.Input.ModifierKeys.Control), delete.Shortcut);
        Assert.True(delete.Flags.HasFlag(ActionFlags.KeepOpen));
        await delete.Run!();
        history.Flush();
        Assert.Equal(["alpha"], history.Entries.Select(e => e.Text));
    }

    [Fact]
    public async Task Clearing_needs_a_second_Enter_and_does_nothing_when_empty()
    {
        var history = History();
        var command = new ClipboardCommandProvider(history);
        var rows = command.Search(Context("clear clipboard", SearchScope.Commands)).Select(r => r.Item).ToList();
        Assert.Equal(["Clear clipboard history: last hour", "Clear clipboard history: last day", "Clear clipboard history"],
            rows.Select(r => r.Title));
        Assert.Equal("Clipboard · empty", rows[2].Subtitle);
        Assert.All(rows, r => Assert.True(r.Actions(default)[0].IsInert));

        _now = _now.AddHours(-30);
        Add(history, "older");
        _now = _now.AddHours(30);
        Add(history, "alpha", "beta");
        rows = command.Search(Context("clear clipboard", SearchScope.Commands)).Select(r => r.Item).ToList();
        Assert.Equal(["Clipboard · 2 entries from the last hour", "Clipboard · 2 entries from the last day", "Clipboard · 3 entries"],
            rows.Select(r => r.Subtitle));
        var clear = rows[2].Actions(default)[0];
        Assert.True(clear.Flags.HasFlag(ActionFlags.Confirm));
        Assert.False(clear.Flags.HasFlag(ActionFlags.NoUsage));
        Assert.False(new ResultConfirmation().Press(rows[2], clear));   // the first Enter only arms it

        await rows[0].Actions(default)[0].Run!();
        history.Flush();
        Assert.Equal(["older"], history.Entries.Select(e => e.Text));

        // From an entry's Ctrl+K list it never records usage (its key would be the entry's).
        var (provider, _, _) = Provider(history);
        var fromEntry = provider.ActionsFor(history.Entries[0]).Last();
        Assert.True(fromEntry.Flags.HasFlag(ActionFlags.NoUsage | ActionFlags.Confirm));
        await fromEntry.Run!();
        history.Flush();
        Assert.Empty(history.Entries);

        Assert.Equal("Clear clipboard history", command.DescribeAlias(ClipboardCommandProvider.UsageKey));
        Assert.Equal("Clear clipboard history: last day", command.DescribeAlias("cmd:clipboard:clear-day"));
        Assert.Empty(command.Search(Context("clh", SearchScope.All)));    // in All, a loose match doesn't count…
        Assert.NotEmpty(command.Search(Context("clh", SearchScope.Commands)));
    }

    // ------------------------------------------------------------ rich text (HTML and RTF)

    /// <summary>A CF_HTML buffer as browsers and Office write it: the header's byte offsets point at the document and
    /// the fragment.</summary>
    internal static byte[] CfHtml(string fragment, string head = "")
    {
        const string Header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var utf8 = System.Text.Encoding.UTF8;
        var pre = $"<html><head>{head}</head><body><!--StartFragment-->";
        const string Post = "<!--EndFragment--></body></html>";
        int startHtml = string.Format(Header, 0, 0, 0, 0).Length;
        int startFragment = startHtml + utf8.GetByteCount(pre);
        int endFragment = startFragment + utf8.GetByteCount(fragment);
        int endHtml = endFragment + utf8.GetByteCount(Post);
        return utf8.GetBytes(string.Format(Header, startHtml, endHtml, startFragment, endFragment) + pre + fragment + Post);
    }

    private static readonly byte[] SampleRtf = System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi{\b bold} words}");

    private static ClipboardCapture RichCopy(string text, byte[]? html, byte[]? rtf = null, string? source = null) =>
        new(text, Source: source) { Html = html, Rtf = rtf };

    private long FormatRows(string where = "1")
    {
        using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db};Mode=ReadOnly;Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM entry_formats WHERE {where}";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task A_rich_copy_keeps_its_HTML_and_RTF_compressed_and_pastes_them_with_the_text()
    {
        var history = History();
        // Long, repetitive HTML (a table copied from a page) compresses well.
        var rows = string.Concat(Enumerable.Range(0, 400).Select(i => $"<tr><td style=\"color:red\">cell {i}</td></tr>"));
        var html = CfHtml($"<table>{rows}</table>");
        var text = string.Join("\n", Enumerable.Range(0, 400).Select(i => $"cell {i}"));
        Assert.True(history.Add(RichCopy(text, html, [.. SampleRtf, 0, 0], "msedge")));   // NUL padding is trimmed
        history.Flush();

        var entry = Assert.Single(history.Entries);
        Assert.True(entry.IsRich);
        Assert.Equal(RichFormat.Html | RichFormat.Rtf, entry.Rich);
        long textBytes = System.Text.Encoding.UTF8.GetByteCount(text);
        Assert.InRange(entry.Bytes, textBytes + 1, textBytes + html.Length / 4);   // counted, and compressed
        Assert.Equal(2, FormatRows());

        var (provider, log, _) = Provider(history);
        var item = Assert.Single(provider.Search(Context("cell 399"))).Item;
        Assert.Equal(ClipboardSearchProvider.RichBadge, item.Badge);
        await provider.ActionsFor(entry)[0].Run!();
        var utf8 = System.Text.Encoding.UTF8;
        Assert.Equal([$"rich:{text}|html:{utf8.GetString(html)}|rtf:{System.Text.Encoding.ASCII.GetString(SampleRtf)}", "ctrl+v"], log);

        // The same text copied again without formatting: the newest copy wins, the formats go.
        _now = _now.AddMinutes(1);
        Add(history, text);
        entry = Assert.Single(history.Entries);
        Assert.False(entry.IsRich);
        Assert.Equal(textBytes, entry.Bytes);
        Assert.Equal(0, FormatRows());
        Assert.Equal("", provider.Search(Context("cell 399")).Single().Item.Badge);

        // …and with formatting again: under the new id, still one row per format.
        history.Add(RichCopy(text, null, SampleRtf));
        history.Flush();
        entry = Assert.Single(history.Entries);
        Assert.Equal(RichFormat.Rtf, entry.Rich);
        Assert.Equal(1, FormatRows($"entry_id = {entry.Id}"));
        Assert.Equal(1, FormatRows());
        history.SetPinned(entry.Id, true);
        history.Flush();
        Assert.Equal("Pinned · Rich", provider.Search(Context("cell 399")).Single().Item.Badge);
    }

    [Fact]
    public void Wrapper_HTML_oversize_formats_private_copies_and_the_switch_keep_text_only()
    {
        var history = History();
        Assert.True(history.Add(RichCopy("just words", CfHtml("<p><span>just words</span></p>"))));
        Assert.True(history.Add(RichCopy("huge rtf", null, Enumerable.Repeat((byte)'x', RichText.MaxFormatBytes + 1).ToArray())));
        Assert.False(history.Add(RichCopy("vault", CfHtml("<b>vault</b>"), source: "KeePass")));
        history.Flush();
        Assert.All(history.Entries, e => Assert.False(e.IsRich));
        Assert.Equal(["huge rtf", "just words"], history.Entries.Select(e => e.Text));

        Assert.True(_settings.Update(s => s.Clipboard.RichText = false));
        Assert.True(history.Add(RichCopy("bold off", CfHtml("<b>bold off</b>"), SampleRtf)));
        history.Flush();
        Assert.False(history.Entries[0].IsRich);
        Assert.Equal(0, FormatRows());
        Assert.True(new ClipboardSettings().RichText);
    }

    [Fact]
    public void Deleting_and_clearing_remove_the_formats_too()
    {
        var history = History();
        history.Add(RichCopy("one", CfHtml("<i>one</i>")));
        history.Add(RichCopy("two", CfHtml("<i>two</i>"), SampleRtf));
        history.Flush();
        Assert.Equal(3, FormatRows());
        history.Delete(history.Entries.Single(e => e.Text == "one").Id);
        history.Flush();
        Assert.Equal(2, FormatRows());
        history.Clear();
        history.Flush();
        Assert.Equal(0, FormatRows());
    }

    [Fact]
    public void A_version_1_database_is_upgraded_and_keeps_its_entries()
    {
        // The first schema, as the previous launcher wrote it, with one entry.
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE entries(id INTEGER PRIMARY KEY, kind INTEGER NOT NULL, chars INTEGER NOT NULL DEFAULT 0,
                  lines INTEGER NOT NULL DEFAULT 0, bytes INTEGER NOT NULL DEFAULT 0, copied INTEGER NOT NULL,
                  first_copied INTEGER NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, width INTEGER NOT NULL DEFAULT 0,
                  height INTEGER NOT NULL DEFAULT 0, source TEXT, image_file TEXT, hash BLOB NOT NULL UNIQUE, thumb BLOB, body TEXT);
                CREATE INDEX entries_pinned ON entries(pinned, id);
                CREATE INDEX entries_kind ON entries(kind, bytes);
                CREATE VIRTUAL TABLE entries_fts USING fts5(body, content='', contentless_delete=1, tokenize='trigram');
                INSERT INTO entries(id, kind, chars, lines, bytes, copied, first_copied, pinned, hash, body)
                  VALUES(7, 0, 9, 1, 9, 1764676800000, 1764676800000, 1, x'01', 'old entry');
                INSERT INTO entries_fts(rowid, body) VALUES(7, 'old entry');
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }

        var history = History();
        var old = Assert.Single(history.Entries);
        Assert.Equal(("old entry", true, false), (old.Text, old.Pinned, old.IsRich));
        Assert.Equal(ClipboardStore.SchemaVersion, history.Store.Read(db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA user_version";
            return (long)cmd.ExecuteScalar()!;
        }));
        history.Add(RichCopy("new entry", CfHtml("<b>new</b> entry")));
        history.Flush();
        Assert.True(history.Entries[0].IsRich);
        Assert.Equal(2, history.Usage.Entries);
    }

    [Theory]
    [InlineData("<p>plain <span>words</span><br></p>", "", true)]
    [InlineData("<div>a</div><div>b</div>", "", true)]
    [InlineData("<b>bold</b>", "", false)]
    [InlineData("see <a href=\"https://example.invalid\">this</a>", "", false)]
    [InlineData("<ul><li>one</li></ul>", "", false)]
    [InlineData("<span style=\"color:#569cd6;\">const</span> x", "", false)]          // code from an editor
    [InlineData("<p class=MsoNormal>Office text</p>", "<style>p.MsoNormal{margin:0}</style>", false)]
    [InlineData("<p class=plain>unstyled class</p>", "", true)]
    public void HTML_that_only_wraps_the_text_is_recognised(string fragment, string head, bool wrapperOnly) =>
        Assert.Equal(wrapperOnly, RichText.IsWrapperOnly(CfHtml(fragment, head)));

    [Fact]
    public void CF_HTML_fragments_and_compression_round_trip()
    {
        var html = CfHtml("<b>héllo</b>");
        Assert.Equal("<b>héllo</b>", RichText.Fragment(html));
        // Broken offsets: the part from the first tag.
        Assert.StartsWith("<html>", RichText.Fragment(System.Text.Encoding.UTF8.GetBytes("Version:0.9\r\nStartFragment:999999\r\n<html><b>x</b></html>")));

        var big = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<b>repeat</b> ", 500)));
        var packed = RichText.Pack(RichFormat.Html, big);
        Assert.True(packed.Compressed && packed.Data.Length < big.Length / 10);
        Assert.Equal(big, RichText.Decompress(packed));
        var small = RichText.Pack(RichFormat.Rtf, SampleRtf);
        Assert.False(small.Compressed);
        Assert.Null(RichText.Prepare(null, null));
        Assert.Null(RichText.Prepare(new byte[3], null));   // only padding
    }

    // ------------------------------------------------------------ the preview pane

    private ClipboardPreviewContent Preview(ClipboardSearchProvider provider, string query)
    {
        var target = provider.Search(Context(query)).First().Item.ContentPreview!;
        return target.Load()!;
    }

    [Fact]
    public void Clipboard_rows_preview_their_entry_and_the_same_entry_keeps_the_preview_up()
    {
        var history = History();
        Add(history, "alpha one", "beta two");
        var (provider, _, _) = Provider(history);
        var first = provider.Search(Context("alpha")).Single().Item;
        var again = provider.Search(Context("one")).Single().Item;
        var other = provider.Search(Context("beta")).Single().Item;

        Assert.Null(first.Preview);   // no window
        Assert.Equal(first.ContentPreview, again.ContentPreview);
        Assert.NotEqual(first.ContentPreview, other.ContentPreview);
        Assert.Null(PreviewTiming.DelayFor(first.ContentPreview, again.ContentPreview));
        Assert.Equal(PreviewTiming.SwapDelay, PreviewTiming.DelayFor(first.ContentPreview, other.ContentPreview));
        Assert.Equal(PreviewTiming.SwapDelay, PreviewTiming.DelayFor(new PreviewTarget(5), first.ContentPreview));
        Assert.Equal(PreviewTiming.FirstDelay, PreviewTiming.DelayFor(null, first.ContentPreview));
    }

    [Fact]
    public void Long_text_previews_its_first_lines_from_the_database_with_a_count()
    {
        var history = History();
        // 500 lines of about 60 characters: 30 KB, so only the first 8 KB is in memory.
        var text = string.Join("\r\n", Enumerable.Range(1, 500).Select(i => $"line {i:000} of a long synthetic note about nothing much"));
        Add(history, text);
        Add(history, new string('w', 50_000));
        var (provider, _, _) = Provider(history);

        var long1 = Preview(provider, "line 001");
        Assert.Equal("Text", long1.Title);
        Assert.StartsWith("500 lines · ", long1.Detail);
        Assert.Equal(200, ClipboardEntry.CountLines(long1.Text));
        Assert.EndsWith("line 200 of a long synthetic note about nothing much", long1.Text);   // past the cached 8 KB
        Assert.Equal("First 200 of 500 lines", long1.Footer);
        Assert.False(long1.Monospace);

        var wide = Preview(provider, "wwww");
        Assert.Equal(ClipboardPreview.MaxChars, wide.Text.Length);
        Assert.Equal("First 20,000 of 50,000 characters", wide.Footer);

        Add(history, "short\r\n");
        Assert.Null(Preview(provider, "short").Footer);
    }

    [Theory]
    [InlineData("if (x) {\n    y();\n}", null, true)]
    [InlineData("SELECT a\n  FROM t\n  WHERE b = 1", null, true)]
    [InlineData("Dear team,\nthe meeting moved to Tuesday.\nThanks!", null, false)]
    [InlineData("one line; only", null, false)]
    [InlineData("Dear team,\nplain words.", "WindowsTerminal", true)]
    public void Code_and_terminal_text_is_shown_in_a_monospace_font(string text, string? source, bool monospace) =>
        Assert.Equal(monospace, ClipboardPreview.LooksLikeCode(text, source));

    [Fact]
    public void Images_files_and_formatted_text_have_their_own_previews()
    {
        var history = History();
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(200, 100, 1), ImageIsPng = true }));
        Assert.True(history.Add(new ClipboardCapture(null) { Files = Enumerable.Range(1, 40).Select(i => $@"C:\Data\file{i}.txt").ToList() }));
        Assert.True(history.Add(RichCopy("rtf words", CfHtml("<b>rtf</b> words"), SampleRtf)));
        Assert.True(history.Add(RichCopy("html words", CfHtml("<b>html</b> words"))));
        history.Flush();
        var (provider, _, _) = Provider(history);

        var image = Preview(provider, "image");
        Assert.Equal("Image 200×100", image.Title);
        Assert.NotNull(image.Image);
        Assert.Equal(0.5, image.Aspect);

        var files = Preview(provider, "file1");
        Assert.Equal("40 files", files.Title);
        Assert.Equal(ClipboardPreview.MaxFiles, files.Text.Split('\n').Length);
        Assert.Equal("+ 10 more", files.Footer);

        var rtf = Preview(provider, "rtf words");
        Assert.Equal("Formatted text", rtf.Title);
        Assert.Equal(SampleRtf, rtf.Rtf);
        Assert.Null(rtf.Note);

        var html = Preview(provider, "html words");
        Assert.Null(html.Rtf);   // HTML is never rendered
        Assert.Equal("html words", html.Text);
        Assert.Equal("Formatted (HTML): shown as plain text", html.Note);

        // The image file is gone: a note instead of the picture.
        File.Delete(history.ImagePath(history.Entries.Single(e => e.Kind == ClipboardKind.Image))!);
        var gone = Preview(provider, "image");
        Assert.Null(gone.Image);
        Assert.Equal("The image file couldn't be read", gone.Note);
    }

    [Fact]
    public void Short_text_gets_a_short_preview_and_long_text_a_tall_one()
    {
        double one = ClipboardPreview.TextAspect("one line", monospace: false);
        double many = ClipboardPreview.TextAspect(string.Join("\n", Enumerable.Range(0, 100).Select(i => $"line {i}")), monospace: true);
        Assert.Equal(PreviewFit.MinAspect, one);
        Assert.InRange(many, 1.5, PreviewFit.MaxAspect);
    }

    [Fact]
    public void Wrapping_is_on_by_default_and_off_keeps_long_lines_to_one_row()
    {
        Assert.True(TestData.Settings(_dir, "{}").Current.Preview.Wrap);
        Assert.False(TestData.Settings(_dir, """{ "preview": { "wrap": false } }""").Current.Preview.Wrap);
        var code = string.Join("\n", Enumerable.Range(0, 6).Select(i => new string('x', 200)));
        Assert.True(ClipboardPreview.TextAspect(code, monospace: true, wrap: true) > ClipboardPreview.TextAspect(code, monospace: true, wrap: false));
    }

    // ------------------------------------------------------------ copy part of an entry, view an image large

    [Fact]
    public async Task Copy_and_Paste_selection_are_offered_only_while_the_entrys_preview_has_a_selection()
    {
        var history = History();
        Add(history, "alpha beta gamma", "other entry");
        var log = new List<string>();
        var input = new FakeInput(log) { Target = 42 };
        var paster = new ClipboardPaster(new FakeClipboard { Log = log }, input, NoWait);
        var entry = history.Entries.Single(e => e.Text == "alpha beta gamma");
        var other = history.Entries.Single(e => e.Text == "other entry");
        string? selected = null;
        var provider = new ClipboardSearchProvider(history, paster, () => input.Target, () => _now)
        {
            PreviewSelection = id => id == entry.Id ? selected : null,
        };

        Assert.DoesNotContain(provider.ActionsFor(entry), a => a.Id is "clipboard.copySelection" or "clipboard.pasteSelection");
        selected = "beta";
        var actions = provider.ActionsFor(entry);
        Assert.Equal("Paste", actions[0].Title);   // Enter still pastes the whole entry
        var copy = actions.Single(a => a.Id == "clipboard.copySelection");
        var paste = actions.Single(a => a.Id == "clipboard.pasteSelection");
        // Ctrl+C copies the selection (not the whole entry's Copy only); in Ctrl+K, Shift+Enter on Paste selection copies it.
        Assert.Same(copy, ResultAction.Find(Chords.WithShared(actions), Chords.Copy, allowConfirm: false));
        Assert.Same(copy, paste.Shifted);
        await copy.Run!();
        Assert.Equal(["set:beta"], log);
        log.Clear();
        await paste.Run!();
        Assert.Equal(["set:beta", "ctrl+v"], log);
        // A selection in another entry's preview doesn't count.
        Assert.DoesNotContain(provider.ActionsFor(other), a => a.Id == "clipboard.copySelection");
        // Under actions.consistent the chord stays.
        Assert.Contains(ActionContract.Apply(actions), a => a.Id == "clipboard.copySelection" && a.Shortcut == Chords.Copy);
    }

    [Fact]
    public async Task An_image_row_views_large_on_Ctrl_Enter_and_keeps_it_under_consistent_chords()
    {
        var history = History();
        Assert.True(history.Add(new ClipboardCapture(null) { Image = Png(12, 9, 3), ImageIsPng = true }));
        Add(history, "some text");
        var paster = new ClipboardPaster(new FakeClipboard(), new FakeInput([]), NoWait);
        ClipboardPreviewTarget? viewed = null;
        var provider = new ClipboardSearchProvider(history, paster, () => IntPtr.Zero, () => _now)
        {
            ViewImage = target => viewed = target,
            PreviewSelection = _ => "text",
        };
        var image = history.Entries.Single(e => e.Kind == ClipboardKind.Image);

        var actions = provider.ActionsFor(image);
        Assert.Equal("Paste", actions[0].Title);
        var view = ResultAction.Find(actions, Chords.Alternate, allowConfirm: false)!;
        Assert.Equal("clipboard.viewImage", view.Id);
        Assert.True(view.Flags.HasFlag(ActionFlags.KeepOpen));
        Assert.DoesNotContain(actions, a => a.Id == "clipboard.copySelection");
        Assert.Equal("clipboard.viewImage", ResultAction.Find(ActionContract.Apply(actions), Chords.Alternate, allowConfirm: false)?.Id);
        await view.Run!();
        Assert.Equal(image.Id, viewed!.Entry.Id);
        Assert.NotNull(viewed.Full);
        Assert.Equal(12, ((System.Windows.Media.Imaging.BitmapSource)viewed.Full!()!).PixelWidth);
        // Text rows have no View large (Ctrl+Enter keeps falling back to Paste there).
        Assert.DoesNotContain(provider.ActionsFor(history.Entries.Single(e => e.Kind == ClipboardKind.Text)), a => a.Id == "clipboard.viewImage");
    }

    // ------------------------------------------------------------ paste as plain text

    [Fact]
    public async Task Ctrl_Shift_Enter_pastes_a_rich_entry_as_plain_text_and_the_setting_swaps_it_with_Enter()
    {
        var history = History();
        var html = CfHtml("<b>bold</b> words");
        history.Add(RichCopy("bold words", html, SampleRtf));
        Add(history, "plain words");
        var (provider, log, _) = Provider(history);
        var rich = history.Entries.Single(e => e.IsRich);
        var richLog = $"rich:bold words|html:{System.Text.Encoding.UTF8.GetString(html)}|rtf:{System.Text.Encoding.ASCII.GetString(SampleRtf)}";

        var actions = provider.ActionsFor(rich);
        Assert.Equal(["Paste", "Copy only", "Paste as plain text", "Copy as plain text"], actions.Take(4).Select(a => a.Title));
        var plain = ResultAction.Find(actions, KeyChord.CtrlShiftEnter, allowConfirm: false)!;
        Assert.Equal("Paste as plain text", plain.Title);
        Assert.Same(plain, ResultAction.Find(actions, Chords.PlainPaste, allowConfirm: false));   // Ctrl+Shift+V too
        Assert.True(plain.Flags.HasFlag(ActionFlags.NoUsage));
        await plain.Run!();
        Assert.Equal(["set:bold words", "ctrl+v"], log);
        log.Clear();
        await plain.Shifted!.Run!();   // Shift+Enter on it in Ctrl+K: copy as plain text
        Assert.Equal(["set:bold words"], log);
        log.Clear();
        await actions[0].Run!();
        Assert.Equal([richLog, "ctrl+v"], log);

        // The listener then records the launcher's own plain copy: the entry keeps its formatting (under its new id)…
        Assert.True(history.Add(new ClipboardCapture("bold words") { FromLauncher = true }));
        history.Flush();
        rich = history.Entries.Single(e => e.Text == "bold words");
        Assert.Equal(RichFormat.Html | RichFormat.Rtf, rich.Rich);
        Assert.Equal(2, FormatRows($"entry_id = {rich.Id}"));
        log.Clear();
        await provider.ActionsFor(rich)[0].Run!();
        Assert.Equal([richLog, "ctrl+v"], log);

        // A plain entry has nothing to strip: no extra actions.
        var plainEntry = history.Entries.Single(e => !e.IsRich);
        Assert.DoesNotContain(provider.ActionsFor(plainEntry), a => a.Title.Contains("plain text"));

        // Plain text by default: Enter and its copy use the text, Ctrl+Shift+Enter keeps the formatting.
        Assert.True(_settings.Update(s => s.Clipboard.PastePlainByDefault = true));
        actions = provider.ActionsFor(rich);
        Assert.Equal(["Paste as plain text", "Copy as plain text", "Paste with formatting", "Copy with formatting"],
            actions.Take(4).Select(a => a.Title));
        log.Clear();
        await actions[0].Run!();
        await actions[0].Shifted!.Run!();
        Assert.Equal(["set:bold words", "ctrl+v", "set:bold words"], log);
        log.Clear();
        await ResultAction.Find(actions, KeyChord.CtrlShiftEnter, allowConfirm: false)!.Run!();
        Assert.Equal([richLog, "ctrl+v"], log);
        Assert.Same(actions[0], ResultAction.Find(actions, Chords.PlainPaste, allowConfirm: false));   // plain is Enter now
        Assert.Equal(["Paste", "Copy only"], provider.ActionsFor(plainEntry).Take(2).Select(a => a.Title));
    }
}
