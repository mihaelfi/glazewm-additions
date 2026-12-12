namespace GlazeLauncher.Tests;

/// <summary>Recent windows (roadmap W2): the in-memory focus history, replayed with a fake clock and fake processes.</summary>
public sealed class FocusHistoryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private DateTime _now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);
    private readonly Dictionary<long, int> _pids = [];
    private const int Own = 4242;

    public void Dispose() => _dir.Dispose();

    private FocusHistory History(Func<WmWindow, bool?>? privacy = null) =>
        new(handle => _pids.GetValueOrDefault(handle), () => _now) { Enabled = true, OwnProcessId = Own, Privacy = privacy };

    private WmWindow Window(string title, string process = "app", int pid = 100)
    {
        var window = TestData.Window(title, process);
        _pids[window.Handle] = pid;
        return window;
    }

    private void Focus(FocusHistory history, WmWindow? window, WmSnapshot wm, double afterSeconds)
    {
        _now = _now.AddSeconds(afterSeconds);
        history.Focused(window?.Handle ?? 0, wm);
    }

    private static List<string> Titles(IEnumerable<WmWindow> windows) => windows.Select(w => w.Title).ToList();

    [Fact]
    public void The_windows_used_before_this_one_come_most_recent_first_without_the_current_one()
    {
        var (editor, browser, call) = (Window("main.ts - Code", "Code"), Window("Docs - Edge", "msedge"), Window("Meeting", "Teams"));
        var wm = TestData.Snapshot(editor, browser, call);
        var history = History();
        Focus(history, editor, wm, 0);
        Focus(history, browser, wm, 30);
        Focus(history, call, wm, 20);
        Assert.Equal(["Docs - Edge", "main.ts - Code"], Titles(history.Recent(wm)));

        Focus(history, editor, wm, 60);   // back to the editor: it leaves the list while it has the focus
        Assert.Equal(["Meeting", "Docs - Edge"], Titles(history.Recent(wm)));
    }

    [Fact]
    public void A_hop_a_bounce_a_repeat_and_the_launchers_own_windows_never_count()
    {
        var (a, b, c, d) = (Window("A"), Window("B"), Window("C"), Window("D"));
        var launcher = Window("GlazeLauncher", "GlazeLauncher", Own);
        var wm = TestData.Snapshot(a, b, c, d, launcher);
        var history = History();
        Focus(history, a, wm, 0);
        Focus(history, launcher, wm, 0.5);   // the launcher opened over A: A keeps the focus as far as history goes
        Focus(history, a, wm, 0.2);          // a repeat
        Focus(history, b, wm, 3);            // A held it 3.7 s
        Focus(history, c, wm, 0.3);          // B only passed through (a hop on the way to C)
        Focus(history, c, wm, 0.1);          // a repeat
        Focus(history, d, wm, 4);
        Assert.Equal(["C", "A"], Titles(history.Recent(wm)));
        Assert.Equal(2, history.Count);
    }

    [Fact]
    public void Two_windows_with_the_same_title_stay_two_and_the_list_keeps_ten()
    {
        var first = Window("notes.txt - Notepad", "notepad", 101);
        var second = Window("notes.txt - Notepad", "notepad", 102);
        var others = Enumerable.Range(1, 12).Select(i => Window("W" + i)).ToList();
        var wm = TestData.Snapshot([first, second, .. others]);
        var history = History();
        Focus(history, first, wm, 0);
        Focus(history, second, wm, 2);
        Focus(history, others[0], wm, 2);
        Assert.Equal([second.Handle, first.Handle], history.Recent(wm).Select(w => w.Handle));

        foreach (var w in others.Skip(1)) Focus(history, w, wm, 2);
        Assert.Equal(FocusHistory.Capacity, history.Recent(wm).Count);
        Assert.Equal("W11", history.Recent(wm)[0].Title);
    }

    [Fact]
    public void A_closed_or_reused_window_is_dropped_and_a_workspace_without_windows_still_ends_a_visit()
    {
        var (a, b, c) = (Window("A"), Window("B"), Window("C"));
        var wm = TestData.Snapshot(a, b, c);
        var history = History();
        Focus(history, a, wm, 0);
        Focus(history, b, wm, 2);
        Focus(history, null, wm, 2);         // an empty workspace: B's visit ends there
        Focus(history, c, wm, 2);
        Assert.Equal(["B", "A"], Titles(history.Recent(wm)));

        _pids[a.Handle] = 999;               // the handle now belongs to another process
        var withoutB = TestData.Snapshot(a, c);   // B was closed
        Assert.Empty(history.Recent(withoutB));
        Assert.Equal(0, history.Count);

        // A new GlazeWM window that got an old handle isn't the window that was remembered.
        var d = Window("D");
        Focus(history, d, TestData.Snapshot(c, d), 2);
        Focus(history, c, TestData.Snapshot(c, d), 2);
        var reused = d with { Id = Guid.NewGuid().ToString() };
        Assert.Empty(history.Recent(TestData.Snapshot(c, reused)));
        Assert.False(history.StillThere(reused, TestData.Snapshot(c, reused)));
    }

    [Fact]
    public void Clear_off_and_privacy_forget_or_hide()
    {
        var (a, b, c) = (Window("A"), Window("Private - Edge", "msedge"), Window("C"));
        var wm = TestData.Snapshot(a, b, c);
        bool? bPrivacy = null;
        var history = History(w => w == b ? bPrivacy : false);
        Focus(history, a, wm, 0);
        Focus(history, b, wm, 2);
        Focus(history, c, wm, 2);
        Assert.Equal(["A"], Titles(history.Recent(wm)));      // B's privacy isn't known yet: kept, not listed
        bPrivacy = false;
        Assert.Equal(["Private - Edge", "A"], Titles(history.Recent(wm)));
        bPrivacy = true;
        Focus(history, b, wm, 2);
        Focus(history, a, wm, 2);                              // B is private now: its visit isn't remembered again
        Assert.DoesNotContain("Private - Edge", Titles(history.Recent(wm)));

        history.Clear();
        Assert.Empty(history.Recent(wm));
        Focus(history, c, wm, 2);
        history.Enabled = false;
        Focus(history, a, wm, 2);
        history.Enabled = true;
        Assert.Empty(history.Recent(wm));                      // off forgot C and recorded nothing
    }

    // ---- exact tabs and documents (W4) ----

    private static ItemRef Tab(string id, long instance = 1, string? profile = "p1") => new("browser", instance, "tabs", id, profile);

    private static List<string> Visits(IEnumerable<RecentEntry> entries) =>
        entries.Select(e => e.Window.Title + (e.Item is { } i ? "/" + i.Item : "")).ToList();

    [Fact]
    public void A_tab_switch_in_one_window_is_a_visit_and_each_tab_replaces_its_windows_plain_entry()
    {
        var (editor, browser, call) = (Window("Code"), Window("Edge", "msedge", 200), Window("Meeting"));
        var wm = TestData.Snapshot(editor, browser, call);
        var history = History();
        history.ItemsEnabled = true;
        Focus(history, editor, wm, 0);
        Focus(history, browser, wm, 10);
        history.ItemActivated(Tab("a"), 200);
        _now = _now.AddSeconds(30);
        history.ItemActivated(Tab("b"), 200);          // same window, another tab: A's visit ends
        history.ItemActivated(Tab("b"), 200);          // a repeat
        Focus(history, call, wm, 20);
        Assert.Equal(["Edge/b", "Edge/a", "Code"], Visits(history.Entries(wm)));

        Focus(history, browser, wm, 30);               // back in the browser on tab b: b is where you are, a isn't
        history.ItemActivated(Tab("b"), 200);
        Assert.Equal(["Meeting", "Edge/a", "Code"], Visits(history.Entries(wm)));

        // The same page in another profile (or another connection) is another item.
        Assert.NotEqual(Tab("a").Key, Tab("a", profile: "p2").Key);
        Assert.NotEqual(Tab("a").Key, Tab("a", instance: 2).Key);
    }

    [Fact]
    public void An_item_named_just_before_its_window_gets_the_focus_joins_it_and_a_late_or_foreign_one_doesnt()
    {
        var (editor, browser, other) = (Window("Code"), Window("Edge", "msedge", 200), Window("Notes"));
        var wm = TestData.Snapshot(editor, browser, other);
        var history = History();
        history.ItemsEnabled = true;
        Focus(history, editor, wm, 0);
        _now = _now.AddSeconds(5);
        history.ItemActivated(Tab("a"), 200);          // the browser's event came first
        Focus(history, browser, wm, 0.1);
        Focus(history, other, wm, 5);
        Assert.Equal(["Edge/a", "Code"], Visits(history.Entries(wm)));

        history.ItemActivated(Tab("b"), 200);          // named while Notes has the focus, and the browser never follows in time
        Focus(history, browser, wm, 0.5);
        Focus(history, editor, wm, 5);
        Assert.Equal(["Edge/a"], Visits(history.Entries(wm)));   // the browser's visit had no new item; Notes was a hop; Code is current
        history.ItemActivated(Tab("c"), 999);          // another process's item never joins the editor
        Focus(history, other, wm, 5);
        Assert.Equal(["Code", "Edge/a"], Visits(history.Entries(wm)));
    }

    [Fact]
    public void Items_off_are_ignored_and_turning_them_off_forgets_them_and_a_gone_item_leaves_its_window()
    {
        var (browser, call) = (Window("Edge", "msedge", 200), Window("Meeting"));
        var wm = TestData.Snapshot(browser, call);
        var history = History();
        Focus(history, browser, wm, 0);
        history.ItemActivated(Tab("a"), 200);          // items off: just the window
        Focus(history, call, wm, 5);
        Assert.Equal(["Edge"], Visits(history.Entries(wm)));

        history.ItemsEnabled = true;
        Focus(history, browser, wm, 5);
        history.ItemActivated(Tab("a"), 200);
        Focus(history, call, wm, 5);
        Assert.Equal(["Edge/a"], Visits(history.Entries(wm)));
        history.ForgetItem(Tab("a"));
        Assert.Equal(["Edge"], Visits(history.Entries(wm)));

        Focus(history, browser, wm, 5);
        history.ItemActivated(Tab("b"), 200);
        Focus(history, call, wm, 5);
        history.ItemsEnabled = false;
        Assert.Empty(history.Entries(wm));             // the item visit is gone with the setting; nothing is guessed back
    }

    // ---- in the launcher ----

    private SearchEngine Engine(FocusHistory history, SettingsStore settings) =>
        new([new WindowSearchProvider(new WindowIdentity(), TestData.Actions(_dir), history: history),
             new CommandSearchProvider(TestData.Actions(_dir), recentWindows: () => history.Enabled)],
            TestData.Usage(_dir), TestData.Aliases(settings), settings);

    [Fact]
    public async Task Open_windows_with_nothing_typed_starts_with_recent_windows_and_Enter_checks_the_window_first()
    {
        using var settings = TestData.Settings(_dir);
        var (editor, browser, call) = (Window("main.ts - Code", "Code"), Window("Docs - Edge", "msedge"), Window("Meeting", "Teams"));
        var wm = TestData.Snapshot(editor, browser, call);
        var history = History();
        Focus(history, editor, wm, 0);
        Focus(history, browser, wm, 30);
        Focus(history, call, wm, 20);
        var engine = Engine(history, settings);

        var rows = engine.Search(Query.Parse(""), wm, SearchScope.Windows);
        Assert.Equal(["Recent windows", "Docs - Edge", "main.ts - Code", "Open windows"], rows.Take(4).Select(r => r.Title));
        Assert.Equal(3, rows.Skip(4).Count(r => !r.IsHeader));   // every open window is still listed below
        Assert.All(rows.Skip(1).Take(2), r => Assert.StartsWith(WindowSearchProvider.RecentPrefix, r.Id));

        // Typing searches as before; All's home screen is unchanged.
        Assert.DoesNotContain(engine.Search(Query.Parse("docs"), wm, SearchScope.Windows), r => r.Title == "Recent windows");
        Assert.DoesNotContain(engine.Search(Query.Parse(""), wm), r => r.Title == "Recent windows");

        // The browser was closed meanwhile: Enter says so (on its row) and it's forgotten.
        var enter = rows[1].Actions(new ActionContext(wm, null))[0];
        Assert.True(enter.Flags.HasFlag(ActionFlags.WaitForReply));
        var gone = await Assert.ThrowsAsync<ActionFailedException>(() => enter.Run!());
        Assert.Equal("That window was closed", gone.Message);
    }

    [Fact]
    public void Off_the_scope_and_Commands_are_as_before()
    {
        using var settings = TestData.Settings(_dir);
        var (a, b) = (Window("A"), Window("B"));
        var wm = TestData.Snapshot(a, b);
        var history = History();
        Focus(history, a, wm, 0);
        Focus(history, b, wm, 5);
        var engine = Engine(history, settings);
        Assert.Contains(engine.Search(Query.Parse("recent windows"), wm, SearchScope.Commands), r => r.Title == "Return to recent windows");

        history.Enabled = false;
        Assert.DoesNotContain(engine.Search(Query.Parse(""), wm, SearchScope.Windows), r => r.IsHeader);
        Assert.DoesNotContain(engine.Search(Query.Parse("recent windows"), wm, SearchScope.Commands), r => r.Title == "Return to recent windows");
    }
}
