namespace GlazeLauncher.Tests;

/// <summary>Clipboard history: the store, the encrypted file, the provider, its actions and pasting. The clipboard and the
/// keyboard are fakes (<see cref="FakeClipboard"/>, <see cref="FakeInput"/>): no test reads, writes or types anything real.
/// All text is synthetic.</summary>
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

    private ClipboardSettings Options => _settings.Current.Clipboard;

    private readonly List<ClipboardHistory> _histories = [];

    /// <summary>A history on the test clock; its delayed save never fires during a test (tests call SaveNow).</summary>
    private ClipboardHistory History(IClipboardVault? vault = null)
    {
        var history = new ClipboardHistory(() => Options, vault, () => _now, saveDelay: TimeSpan.FromHours(1));
        _histories.Add(history);
        return history;
    }

    private static ClipboardCapture Copy(string text, string? source = null) => new(text, Source: source);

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

    // ---- the store ----

    [Fact]
    public void The_same_text_moves_to_the_top_instead_of_repeating()
    {
        var history = History();
        history.Add(Copy("alpha", "notepad"));
        history.Add(Copy("beta"));
        _now = _now.AddMinutes(5);
        history.Add(Copy("alpha")); // pasted again from the history: the launcher itself, no source

        Assert.Equal(["alpha", "beta"], history.Entries.Select(e => e.Text));
        Assert.Equal("notepad", history.Entries[0].Source);
        Assert.Equal(_now, history.Entries[0].Copied);
    }

    [Fact]
    public void Private_blank_and_huge_text_is_never_kept()
    {
        var history = History();
        Assert.False(history.Add(new ClipboardCapture("hunter2-synthetic", Excluded: true)));   // a password manager's copy
        Assert.False(history.Add(new ClipboardCapture(null)));                                    // an image, files…
        Assert.False(history.Add(Copy("  \r\n\t ")));
        Assert.False(history.Add(Copy(new string('x', ClipboardHistory.MaxTextLength + 1))));
        Assert.True(history.Add(Copy(new string('x', ClipboardHistory.MaxTextLength))));
        Assert.Single(history.Entries);
    }

    [Fact]
    public void It_keeps_the_newest_entries_within_the_count_and_age_limits()
    {
        Assert.True(_settings.Update(s => { s.Clipboard.MaxEntries = 3; s.Clipboard.MaxAgeDays = 2; }));
        var history = History();
        history.Add(Copy("old"));
        _now = _now.AddDays(1);
        foreach (var text in new[] { "one", "two", "three" }) history.Add(Copy(text));
        Assert.Equal(["three", "two", "one"], history.Entries.Select(e => e.Text));

        Assert.True(_settings.Update(s => s.Clipboard.MaxEntries = 10));
        history.Add(Copy("four"));
        _now = _now.AddDays(1.5);          // "old"… gone already; the day-1 entries are 1.5 days old
        Assert.Equal(4, history.Entries.Count);
        _now = _now.AddDays(1);            // now 2.5 days old
        Assert.Empty(history.Entries);

        Assert.True(_settings.Update(s => s.Clipboard.MaxAgeDays = 0));   // 0: no age limit
        history.Add(Copy("kept"));
        _now = _now.AddDays(400);
        Assert.Single(history.Entries);
    }

    [Fact]
    public void Settings_clamp_the_limits()
    {
        var store = TestData.Settings(_dir, """{ "clipboard": { "maxEntries": 0, "maxAgeDays": 9999 } }""");
        Assert.Equal(1, store.Current.Clipboard.MaxEntries);
        Assert.Equal(ClipboardSettings.MaxAgeDaysLimit, store.Current.Clipboard.MaxAgeDays);
        var defaults = new LauncherSettings();
        Assert.Equal((100, 7, false), (defaults.Clipboard.MaxEntries, defaults.Clipboard.MaxAgeDays, defaults.Clipboard.Persist));
        Assert.True(defaults.Search.Providers.Clipboard);
        Assert.Equal(0, defaults.Search.SectionSizes.Clipboard);
    }

    [Fact]
    public void Turning_it_off_forgets_everything_and_ignores_new_copies()
    {
        var history = History();
        history.Add(Copy("alpha"));
        history.Configure(enabled: false, persist: false);
        Assert.Empty(history.Entries);
        Assert.False(history.Add(Copy("beta")));
        history.Configure(enabled: true, persist: false);
        Assert.True(history.Add(Copy("gamma")));
    }

    // ---- the encrypted file ----

    [Fact]
    public void Persisted_history_is_encrypted_read_back_and_deleted_when_persist_turns_off()
    {
        var path = _dir.File("clipboard.dat");
        var history = History(new DpapiClipboardVault(path));
        history.Configure(enabled: true, persist: false);
        history.Add(Copy("synthetic secret line", "notepad"));
        history.SaveNow();
        Assert.False(File.Exists(path));                   // memory only by default

        history.Configure(enabled: true, persist: true);
        history.SaveNow();
        Assert.True(File.Exists(path));
        Assert.DoesNotContain("synthetic", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)));

        var again = History(new DpapiClipboardVault(path));
        again.Configure(enabled: true, persist: true);
        var entry = Assert.Single(again.Entries);
        Assert.Equal(("synthetic secret line", "notepad"), (entry.Text, entry.Source));

        again.Configure(enabled: true, persist: false);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Clearing_or_switching_off_removes_the_file_and_a_broken_file_starts_empty()
    {
        var path = _dir.File("clipboard.dat");
        var history = History(new DpapiClipboardVault(path));
        history.Configure(enabled: true, persist: true);
        history.Add(Copy("alpha"));
        history.SaveNow();
        history.Clear();
        Assert.False(File.Exists(path));

        history.Add(Copy("beta"));
        history.SaveNow();
        history.Configure(enabled: false, persist: true);
        Assert.False(File.Exists(path));

        File.WriteAllBytes(path, [1, 2, 3, 4]);
        var broken = History(new DpapiClipboardVault(path));
        broken.Configure(enabled: true, persist: true);
        Assert.Empty(broken.Entries);
        Assert.True(broken.Add(Copy("gamma")));
    }

    // ---- the provider ----

    [Fact]
    public void Entries_match_anywhere_in_the_text_but_not_loosely()
    {
        var history = History();
        history.Add(Copy("first line\nsecond line with a needle in it"));
        history.Add(Copy("Quarterly numbers"));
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
        history.Add(Copy(new string('a', 500) + " the marker word " + new string('b', 50)));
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
        Assert.Equal("3 h ago", ClipboardSearchProvider.Age(TimeSpan.FromHours(3.5)));
        Assert.Equal("yesterday", ClipboardSearchProvider.Age(TimeSpan.FromHours(30)));
        Assert.Equal("4 days ago", ClipboardSearchProvider.Age(TimeSpan.FromDays(4.2)));
    }

    private SearchEngine Engine(ClipboardHistory history)
    {
        var (provider, _, _) = Provider(history);
        return new SearchEngine([provider, new ClipboardCommandProvider(history, _aliases)],
            new UsageStore(_dir.File("usage.json")), _aliases, _settings);
    }

    [Fact]
    public void Entries_show_only_in_their_scope_newest_first_unless_All_gets_rows()
    {
        var history = History();
        foreach (var text in new[] { "zeta report", "alpha report", "mid report" }) history.Add(Copy(text));
        var engine = Engine(history);

        Assert.Equal(["mid report", "alpha report", "zeta report"],
            engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Clipboard).Select(r => r.Title));
        Assert.Equal(["mid report", "alpha report", "zeta report"],
            engine.Search(Query.Parse("report"), TestData.Snapshot(), SearchScope.Clipboard).Select(r => r.Title));
        Assert.Empty(engine.Search(Query.Parse("report"), TestData.Snapshot()));      // size 0: not in All
        Assert.Empty(engine.Search(Query.Parse(""), TestData.Snapshot()));            // never on the home screen
        Assert.Contains(SearchScope.Clipboard, engine.AvailableScopes());

        Assert.True(_settings.Update(s => s.Search.SectionSizes.Clipboard = 1));
        var all = engine.Search(Query.Parse("report"), TestData.Snapshot()).Select(r => r.Title).ToList();
        Assert.Equal(["Top hit", "mid report", "Clipboard", "alpha report", "Show all 3 clipboard"], all);
        Assert.Empty(engine.Search(Query.Parse(""), TestData.Snapshot()));
    }

    [Fact]
    public void The_switch_off_hides_the_chip_and_the_clear_command()
    {
        var history = History();
        history.Add(Copy("alpha"));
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
        history.Add(Copy("alpha"));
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
        Assert.All(actions, a => Assert.True(a.Flags.HasFlag(ActionFlags.NoUsage)));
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
    public async Task Ctrl_Delete_forgets_an_entry_and_the_launcher_stays_open()
    {
        var history = History();
        history.Add(Copy("alpha"));
        history.Add(Copy("beta"));
        var (provider, _, _) = Provider(history);

        var delete = provider.ActionsFor(history.Entries[0]).Single(a => a.Title == "Delete entry");
        Assert.Equal(new KeyChord(System.Windows.Input.Key.Delete, System.Windows.Input.ModifierKeys.Control), delete.Shortcut);
        Assert.True(delete.Flags.HasFlag(ActionFlags.KeepOpen));
        await delete.Run!();
        Assert.Equal(["alpha"], history.Entries.Select(e => e.Text));
    }

    [Fact]
    public async Task Clearing_needs_a_second_Enter_and_does_nothing_when_empty()
    {
        var history = History();
        var command = new ClipboardCommandProvider(history, _aliases);
        var empty = Assert.Single(command.Search(Context("clear clipboard", SearchScope.Commands)));
        Assert.Equal("Clipboard · empty", empty.Item.Subtitle);
        Assert.True(empty.Item.Actions(default)[0].IsInert);

        history.Add(Copy("alpha"));
        history.Add(Copy("beta"));
        var row = Assert.Single(command.Search(Context("clear clipboard", SearchScope.Commands)));
        Assert.Equal("Clipboard · 2 entries", row.Item.Subtitle);
        var clear = row.Item.Actions(default)[0];
        Assert.True(clear.Flags.HasFlag(ActionFlags.Confirm));
        Assert.False(clear.Flags.HasFlag(ActionFlags.NoUsage));
        Assert.False(new ResultConfirmation().Press(row.Item, clear));   // the first Enter only arms it

        // From an entry's Ctrl+K list it never records usage (its key would be the entry's).
        var (provider, _, _) = Provider(history);
        var fromEntry = provider.ActionsFor(history.Entries[0]).Last();
        Assert.True(fromEntry.Flags.HasFlag(ActionFlags.NoUsage | ActionFlags.Confirm));
        await fromEntry.Run!();
        Assert.Empty(history.Entries);

        Assert.Equal("Clear clipboard history", ClipboardCommandProvider.Describe(ClipboardCommandProvider.UsageKey));
        Assert.Empty(command.Search(Context("clh", SearchScope.All)));    // in All, a loose match doesn't count…
        Assert.Single(command.Search(Context("clh", SearchScope.Commands)));
    }
}
