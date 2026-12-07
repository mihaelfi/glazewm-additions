using System.Text.Json;

namespace GlazeLauncher.Tests;

/// <summary>Windows their app hid (tray apps), which GlazeWM drops from its tree; and minimized windows, which it keeps.</summary>
public sealed class HiddenWindowTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeStates _states = new();
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public HiddenWindowTests() => WorkspaceGroups.LeftToRight = false;

    public void Dispose() => _dir.Dispose();

    private sealed class FakeStates : IWindowStates
    {
        public readonly HashSet<long> Alive = [];
        public readonly HashSet<long> Visible = [];
        public readonly List<long> Shown = [];
        public Action<long>? OnShow;

        public bool Exists(long handle) => Alive.Contains(handle);
        public bool IsVisible(long handle) => Visible.Contains(handle);
        public void Show(long handle)
        {
            Shown.Add(handle);
            Visible.Add(handle);
            OnShow?.Invoke(handle);
        }
    }

    private Actions NewActions(GlazeClient? glaze = null) =>
        new(glaze ?? new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());

    private static SearchContext Context(string query, WmSnapshot wm, SearchScope scope = SearchScope.All) =>
        new(Query.Parse(query).ToLower(), wm, NoRecents, AliasBook.NoHits, scope);

    /// <summary>A window GlazeWM managed, then the app hid it (still exists, not visible).</summary>
    private (HiddenWindows Hidden, WmWindow Window) HideOne(string title = "Signal", string process = "signal")
    {
        var hidden = new HiddenWindows(_states);
        var window = TestData.Window(title, process, "12");
        _states.Alive.Add(window.Handle);
        hidden.Observe(TestData.Snapshot(window));
        hidden.Observe(TestData.Snapshot());
        return (hidden, window);
    }

    [Fact]
    public void A_managed_window_that_leaves_the_tree_while_hidden_is_remembered_until_it_is_back_shown_or_gone()
    {
        var (hidden, window) = HideOne();

        var remembered = Assert.Single(hidden.Current());
        Assert.Equal(window.Handle, remembered.Handle);
        Assert.Equal(HiddenWindows.HiddenState, remembered.State);
        Assert.Equal("", remembered.Id);
        Assert.Equal("12", remembered.WorkspaceName);

        hidden.Observe(TestData.Snapshot(window with { Id = "new" }));    // GlazeWM manages it again
        Assert.Empty(hidden.Current());

        hidden.Observe(TestData.Snapshot());
        Assert.Single(hidden.Current());
        _states.Visible.Add(window.Handle);                               // shown but not managed (an ignored window)
        Assert.Empty(hidden.Current());

        _states.Visible.Remove(window.Handle);
        hidden.Observe(TestData.Snapshot(window));
        hidden.Observe(TestData.Snapshot());
        _states.Alive.Remove(window.Handle);                              // closed while hidden
        Assert.Empty(hidden.Current());
    }

    [Fact]
    public void Closed_windows_and_a_new_GlazeWM_tree_are_not_hidden_windows()
    {
        var hidden = new HiddenWindows(_states);
        var closed = TestData.Window("Closed");
        var kept = TestData.Window("Kept");
        _states.Alive.Add(kept.Handle);

        hidden.Observe(TestData.Snapshot(closed));
        hidden.Observe(TestData.Snapshot());
        Assert.Empty(hidden.Current());

        hidden.Observe(TestData.Snapshot(kept));
        hidden.Disconnected();
        hidden.Observe(TestData.Snapshot());
        Assert.Empty(hidden.Current());
    }

    [Fact]
    public void Window_results_list_hidden_windows_and_say_minimized()
    {
        var (hidden, _) = HideOne("Signal", "signal");
        var minimized = TestData.Window("Notes", "notepad", "12") with { State = "minimized" };
        var wm = TestData.Snapshot(minimized);
        var provider = new WindowSearchProvider(new WindowIdentity(), NewActions(), hidden: hidden);

        var signal = Assert.Single(provider.Search(Context("signal", wm))).Item;
        Assert.Equal("hidden", signal.Badge);
        Assert.Equal("Window · signal · hidden by its app", signal.Subtitle);
        Assert.False(signal.BadgeHere);
        Assert.Null(signal.Preview);
        Assert.Equal("Show window", signal.Actions!(new ActionContext(wm, null))[0].Title);

        Assert.Equal("ws 12 · minimized", Assert.Single(provider.Search(Context("notes", wm))).Item.Badge);

        // Home lists open windows only; "<" on its own lists everything.
        Assert.Equal(["Notes"], provider.Search(Context("", wm)).Select(r => r.Item.Title));
        Assert.Equal(2, provider.Search(Context("", wm, SearchScope.Windows)).Count());
    }

    [Fact]
    public void An_app_whose_only_window_is_hidden_counts_as_open_and_Enter_shows_it()
    {
        var (hidden, window) = HideOne("Signal", "signal");
        var shell = new ShellIndex(new StaWorker("test")) { Apps = [new AppEntry { Name = "Signal", Id = "Signal", MatchIds = ["signal"] }] };
        var provider = new AppSearchProvider(shell, new WindowIdentity(), NewActions(), hidden);

        var item = Assert.Single(provider.Search(Context("signal", TestData.Snapshot()))).Item;
        Assert.Equal("● hidden", item.Badge);
        Assert.Equal("Application · running, window hidden", item.Subtitle);
        var actions = item.Actions!(new ActionContext(TestData.Snapshot(), null));
        Assert.Equal(["Show window", "Open new window"], actions.Take(2).Select(a => a.Title));
        Assert.Equal("Show on ws 11", actions[0].Glance);

        // An open window wins: Enter focuses it, as before.
        var open = TestData.Window("Signal", "signal", "13");
        var withOpen = Assert.Single(provider.Search(Context("signal", TestData.Snapshot(open)))).Item;
        Assert.Equal("● 13", withOpen.Badge);
        Assert.Equal("Focus open window", withOpen.Actions!(new ActionContext(TestData.Snapshot(open), null))[0].Title);
        Assert.NotEqual(window.Handle, open.Handle);
    }

    [Fact]
    public async Task Show_window_shows_it_then_focuses_it_once_GlazeWM_manages_it()
    {
        var commands = new List<string>();
        var glaze = new GlazeClient
        {
            SendOverride = message => { lock (commands) commands.Add(message); return Task.FromResult(default(JsonElement)); },
        };
        var (hidden, window) = HideOne();
        _states.OnShow = handle => glaze.Dispatch(System.Text.Encoding.UTF8.GetBytes(
            "{\"messageType\":\"event_subscription\",\"data\":{\"eventType\":\"window_managed\",\"managedWindow\":{\"type\":\"window\","
            + $"\"id\":\"managed-again\",\"handle\":{handle},\"processName\":\"signal\",\"state\":{{\"type\":\"tiling\"}}}}}}}}"));
        var actions = NewActions(glaze);
        actions.Hidden = hidden;

        await actions.ShowHiddenWindow(window);

        Assert.Equal([window.Handle], _states.Shown);
        Assert.Empty(hidden.Current());
        lock (commands) Assert.Equal(["command focus --container-id managed-again"], commands.Where(c => c.StartsWith("command ")));
    }

    [Fact]
    public async Task Show_window_does_nothing_for_a_closed_window()
    {
        var (hidden, window) = HideOne();
        _states.Alive.Remove(window.Handle);
        var actions = NewActions();
        actions.Hidden = hidden;

        await actions.ShowHiddenWindow(window);

        Assert.Empty(_states.Shown);
    }
}
