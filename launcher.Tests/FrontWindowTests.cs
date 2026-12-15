using System.Text.Json;

namespace GlazeLauncher.Tests;

/// <summary>The window that was in front when the launcher opened (FrontWindow.cs): which window it is, its actions
/// (GlazeWM commands by ID, Explorer's folder and selection), the <c>@N</c> and home rows, and Alt+Shift+N on it.</summary>
public sealed class FrontWindowTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly List<string> _sent = [];
    private readonly Func<string?> _vsCode = Actions.FindVsCode;

    public FrontWindowTests()
    {
        WorkspaceGroups.LeftToRight = false;
        OpenWith.Shared = null;
        Actions.FindVsCode = () => null;
    }

    public void Dispose()
    {
        Actions.FindVsCode = _vsCode;
        _dir.Dispose();
    }

    private GlazeClient Glaze(JsonElement? tree = null) => new()
    {
        SendOverride = message =>
        {
            if (message == "query monitors" && tree is { } t) return Task.FromResult(t);
            _sent.Add(message);
            return Task.FromResult(default(JsonElement));
        },
    };

    private Actions NewActions(GlazeClient? glaze = null) =>
        new(glaze ?? Glaze(), TestData.Usage(_dir), new WindowIdentity());

    private static FrontWindow Front(WmWindow window, string? exe = @"C:\Program Files\Editor\editor.exe", ExplorerContext? explorer = null) =>
        new(new IntPtr(window.Handle), window.Title, window.ProcessName, exe, explorer is not null) { Explorer = explorer };

    private static string[] Titles(IEnumerable<ResultAction> actions) => actions.Select(a => a.Title).ToArray();

    private sealed class FakeFacts : IWindowFacts
    {
        public Dictionary<IntPtr, (string Class, int Pid, string Title, string? Exe)> Windows { get; } = [];
        public bool Exists(IntPtr hwnd) => Windows.ContainsKey(hwnd);
        public string ClassName(IntPtr hwnd) => Windows[hwnd].Class;
        public int ProcessId(IntPtr hwnd) => Windows[hwnd].Pid;
        public string Title(IntPtr hwnd)
        {
            if (TitleDelayMs > 0) Thread.Sleep(TitleDelayMs);
            return Windows[hwnd].Title;
        }
        public int TitleDelayMs { get; set; }
        public string? ExePath(IntPtr hwnd) => Windows[hwnd].Exe;
        public bool IsTopmost(IntPtr hwnd) => false;
        public int OwnProcessId => 1;
    }

    // ---- which window ----

    [Fact]
    public void Resolve_skips_the_desktop_the_taskbar_and_the_launcher_itself()
    {
        var facts = new FakeFacts();
        facts.Windows[1] = ("Progman", 10, "Program Manager", @"C:\Windows\explorer.exe");
        facts.Windows[2] = ("Shell_TrayWnd", 10, "", @"C:\Windows\explorer.exe");
        facts.Windows[3] = ("HwndWrapper[GlazeLauncher]", 1, "GlazeLauncher", @"C:\launcher\GlazeLauncher.exe");
        facts.Windows[4] = ("Notepad", 20, "notes.txt - Notepad", @"C:\Windows\notepad.exe");
        facts.Windows[5] = ("CabinetWClass", 10, "Downloads", @"C:\Windows\explorer.exe");

        Assert.Null(FrontWindowSource.Resolve(IntPtr.Zero, facts));
        Assert.Null(FrontWindowSource.Resolve(1, facts));
        Assert.Null(FrontWindowSource.Resolve(2, facts));
        Assert.Null(FrontWindowSource.Resolve(3, facts));
        Assert.Null(FrontWindowSource.Resolve(99, facts)); // gone
        var notepad = FrontWindowSource.Resolve(4, facts)!;
        Assert.Equal(("notepad", "notes.txt - Notepad", false), (notepad.ProcessName, notepad.Title, notepad.IsExplorerFolder));
        Assert.True(FrontWindowSource.Resolve(5, facts)!.IsExplorerFolder);
    }

    [Fact]
    public async Task Explorer_folder_and_selection_arrive_after_the_capture_and_a_later_capture_wins()
    {
        var facts = new FakeFacts();
        facts.Windows[5] = ("CabinetWClass", 10, "Downloads", @"C:\Windows\explorer.exe");
        facts.Windows[6] = ("CabinetWClass", 10, "Documents", @"C:\Windows\explorer.exe");
        var reads = new Dictionary<long, TaskCompletionSource<ExplorerContext?>> { [5] = new(), [6] = new() };
        var source = new FrontWindowSource(NewActions(), () => new FrontWindowSettings(), facts, handle => reads[handle].Task);
        int changed = 0;
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Changed += () => { Interlocked.Increment(ref changed); settled.TrySetResult(); };

        source.Capture(5);
        Assert.Null(source.Current!.Explorer);
        source.Capture(6);
        reads[5].SetResult(new ExplorerContext(@"C:\Users\me\Downloads", "Downloads", [], 0)); // stale: ignored
        await Task.Delay(50);
        Assert.Equal(0, changed);
        reads[6].SetResult(new ExplorerContext(@"C:\Users\me\Documents", "Documents", [new(@"C:\Users\me\Documents\a.txt", false)], 1));
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, changed);
        Assert.Equal(@"C:\Users\me\Documents", source.Current!.Explorer!.Folder);
        Assert.Equal("This window · explorer · 1 selected", source.Item(WmSnapshot.Empty)!.Subtitle);
    }

    [Fact]
    public async Task A_slow_read_never_holds_the_capture_and_its_row_follows()
    {
        var facts = new FakeFacts { TitleDelayMs = 300 };
        facts.Windows[4] = ("Notepad", 20, "notes.txt - Notepad", @"C:\Windows\notepad.exe");
        var source = new FrontWindowSource(NewActions(), () => new FrontWindowSettings(), facts);
        var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Resolved += () => resolved.TrySetResult();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(source.Capture(4));
        Assert.True(clock.ElapsedMilliseconds < 200, $"the capture waited {clock.ElapsedMilliseconds} ms");
        Assert.Null(source.Current);

        await resolved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("notes.txt - Notepad", source.Current!.Title);
    }

    [Fact]
    public async Task A_late_read_of_an_earlier_capture_is_dropped()
    {
        var facts = new FakeFacts { TitleDelayMs = 300 };
        facts.Windows[4] = ("Notepad", 20, "notes.txt - Notepad", @"C:\Windows\notepad.exe");
        facts.Windows[5] = ("Notepad", 21, "other.txt - Notepad", @"C:\Windows\notepad.exe");
        var source = new FrontWindowSource(NewActions(), () => new FrontWindowSettings(), facts);
        int resolved = 0;
        source.Resolved += () => Interlocked.Increment(ref resolved);

        source.Capture(4);
        facts.TitleDelayMs = 0;
        Assert.Equal("other.txt - Notepad", source.Capture(5)!.Title);
        await Task.Delay(600);

        Assert.Equal(0, resolved);
        Assert.Equal("other.txt - Notepad", source.Current!.Title);
    }

    // ---- actions ----

    [Fact]
    public async Task Managed_window_gets_glazewm_commands_by_its_id()
    {
        var window = TestData.Window("notes.txt - Notepad", "notepad", "11");
        var actions = NewActions();
        var list = ActionKits.FrontWindow(actions, Front(window), new ActionContext(TestData.Snapshot(window), null));

        Assert.Equal(["Move to workspace", "Toggle floating", "Toggle fullscreen", "Minimize", "Keep on top", "Copy title",
            "Copy exe path", "Open file location", "Close window", "End task"], Titles(list));
        Assert.Equal("Move to workspace 13", ResultAction.Find(list, KeyChord.CtrlDigit(3), allowConfirm: false)?.Title);
        Assert.Equal("floats it", list[4].Detail);

        await ResultAction.Find(list, KeyChord.CtrlDigit(3), allowConfirm: false)!.Shifted!.Run!();
        foreach (var title in new[] { "Toggle floating", "Toggle fullscreen", "Minimize", "Keep on top" })
            await list.Single(a => a.Title == title).Run!();
        Assert.Equal([$"command --id {window.Id} move --workspace 13", $"command --id {window.Id} toggle-floating --centered",
            $"command --id {window.Id} toggle-fullscreen", $"command --id {window.Id} set-minimized",
            $"command --id {window.Id} set-floating --shown-on-top=true"], _sent);
    }

    [Fact]
    public async Task A_window_kept_on_top_offers_to_stop_and_glazewms_state_says_so()
    {
        using var tree = JsonDocument.Parse("""
            {"monitors":[{"hasFocus":true,"children":[{"type":"workspace","name":"11","hasFocus":true,"children":[
              {"type":"window","id":"w1","handle":42,"title":"Notes","processName":"notepad",
               "state":{"type":"floating","centered":true,"shownOnTop":true}}]}]}]}
            """);
        var window = GlazeClient.ParseSnapshot(tree.RootElement).Windows.Single();
        Assert.True(window.ShownOnTop);

        var list = ActionKits.FrontWindow(NewActions(), Front(window), new ActionContext(TestData.Snapshot(window), null));
        var stop = list.Single(a => a.Title == "Stop keeping on top");
        await stop.Run!();
        Assert.Equal(["command --id w1 set-floating --shown-on-top=false"], _sent);
        Assert.Equal("floating now", list.Single(a => a.Title == "Toggle floating").Detail);
    }

    [Fact]
    public void A_floating_topmost_window_offers_to_stop_though_glazewm_reports_false()
    {
        // GlazeWM 3.10.1 keeps the window on top (WS_EX_TOPMOST) but says shownOnTop: false.
        var floating = TestData.Window("Notes", "notepad", "11") with { State = "floating" };
        var tiled = TestData.Window("Notes", "notepad", "11");

        Assert.Contains(ActionKits.FrontWindow(NewActions(), Front(floating) with { IsTopmost = true },
            new ActionContext(TestData.Snapshot(floating), null)), a => a.Title == "Stop keeping on top");
        // A tiled window that is topmost by itself (an always-on-top app) isn't GlazeWM's doing.
        Assert.Contains(ActionKits.FrontWindow(NewActions(), Front(tiled) with { IsTopmost = true },
            new ActionContext(TestData.Snapshot(tiled), null)), a => a.Title == "Keep on top");
    }

    [Fact]
    public void A_window_glazewm_doesnt_manage_gets_only_handle_actions()
    {
        var window = TestData.Window("Popup", "tool", null);
        var list = ActionKits.FrontWindow(NewActions(), Front(window), new ActionContext(TestData.Snapshot(), null));

        Assert.Equal(["Copy title", "Copy exe path", "Open file location", "Close window", "End task"], Titles(list));
    }

    [Fact]
    public void Without_glazewm_there_are_no_glazewm_rows()
    {
        var window = TestData.Window("notes", "notepad", "11");
        var actions = TestData.Actions(_dir);

        var list = ActionKits.FrontWindow(actions, Front(window), new ActionContext(TestData.Snapshot(window), null));

        Assert.DoesNotContain(list, a => a.Title is "Move to workspace" or "Toggle floating" or "Keep on top");
        Assert.Contains(list, a => a.Title == "Close window");
    }

    [Fact]
    public async Task Move_to_monitor_lists_the_other_monitors_by_their_shown_workspace()
    {
        var window = TestData.Window("notes", "notepad", "11");
        var wm = TestData.TwoMonitors(window);
        var list = ActionKits.FrontWindow(NewActions(), Front(window), new ActionContext(wm, null));

        var monitors = list.Single(a => a.Title == "Move to monitor").Children!();
        var row = Assert.Single(monitors);
        Assert.Equal(("Move to monitor 2", "ws 21"), (row.Title, row.Detail));
        await row.Shifted!.Run!();
        Assert.Equal([$"command --id {window.Id} move --workspace 21"], _sent);
        Assert.DoesNotContain(ActionKits.FrontWindow(NewActions(), Front(window), new ActionContext(TestData.Snapshot(window), null)),
            a => a.Title == "Move to monitor");
    }

    [Fact]
    public void Explorer_offers_its_selection_then_its_folder()
    {
        Actions.FindVsCode = () => @"C:\VS Code\Code.exe";
        var window = TestData.Window("Tools", "explorer", "11");
        var explorer = new ExplorerContext(@"D:\Tools", "Tools", [new(@"D:\Tools\setup.exe", false)], 1);

        var list = ActionKits.FrontWindow(NewActions(), Front(window, @"C:\Windows\explorer.exe", explorer),
            new ActionContext(TestData.Snapshot(window), null));

        Assert.Equal(["Move to workspace", "Copy selected path", "Run as administrator", "Open selected in VS Code",
            "Search inside this folder", "Open shell here", "Copy folder path", "Duplicate this folder", "Open folder in VS Code"], Titles(list.Take(9)));
        Assert.Equal(@"D:\Tools\setup.exe", list[1].Detail);
        Assert.Equal(KeyChord.CtrlShiftEnter, list[2].Shortcut);
        Assert.NotNull(ResultAction.Find(list, KeyChord.CtrlEnter, allowConfirm: false)); // a shell in the folder
        Assert.True(list[7].Flags.HasFlag(ActionFlags.RestoreFocus));

        // Search inside this folder only prepares browsing there: nothing to run, no shortcut, not counted as a use.
        var searchIn = list[4];
        Assert.Equal(("explorer.searchIn", @"D:\Tools", @"D:\Tools"), (searchIn.Id, searchIn.BrowseFolder, searchIn.Detail));
        Assert.Null(searchIn.Run);
        Assert.Null(searchIn.Shortcut);
        Assert.False(searchIn.IsInert);
        Assert.False(searchIn.IsSubmenu);
        Assert.True(searchIn.Flags.HasFlag(ActionFlags.NoUsage));
        Assert.Equal("Move to workspace", list[0].Title);   // Enter on the unfiltered # list is unchanged
    }

    [Fact]
    public void Explorer_many_selected_shell_and_network_folders()
    {
        var window = TestData.Window("This PC", "explorer", "11");
        var many = Enumerable.Range(0, FrontWindowSource.SelectionCap).Select(i => new ExplorerItem($@"C:\a\{i}.txt", false)).ToList();

        var thisPc = ActionKits.FrontWindow(NewActions(), Front(window, null, new("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "This PC", [], 0)),
            new ActionContext(TestData.Snapshot(window), null));
        var network = ActionKits.FrontWindow(NewActions(), Front(window, null, new(@"\\server\share", "share", many, 812)),
            new ActionContext(TestData.Snapshot(window), null));

        Assert.DoesNotContain(thisPc, a => a.Title is "Open shell here" or "Copy folder path" or "Search inside this folder");
        Assert.Contains(thisPc, a => a.Title == "Duplicate this folder");
        Assert.DoesNotContain(network, a => a.Title == "Open shell here" || a.Title.Contains("VS Code") || a.Id == "explorer.searchIn");
        var copy = network.Single(a => a.Title == $"Copy {FrontWindowSource.SelectionCap} selected paths");
        Assert.Equal($"the first {FrontWindowSource.SelectionCap} of 812, one per line", copy.Detail);
        Assert.Contains(network, a => a.Title == "Copy folder path");
    }

    // ---- rows in All ----

    private SearchEngine Engine(FrontWindowSource source, Actions actions, SettingsStore settings) =>
        new([new WorkspaceSearchProvider(actions), new FrontWindowSearchProvider(source, actions)],
            TestData.Usage(_dir), TestData.Aliases(settings), settings);

    private (FrontWindowSource Source, Actions Actions, SettingsStore Settings) Setup(WmWindow window, string? json = null)
    {
        var facts = new FakeFacts();
        facts.Windows[new IntPtr(window.Handle)] = ("Notepad", 20, window.Title, @"C:\Windows\notepad.exe");
        var settings = TestData.Settings(_dir, json);
        var actions = NewActions();
        var source = new FrontWindowSource(actions, () => settings.Current.FrontWindow, facts);
        source.Capture(new IntPtr(window.Handle));
        return (source, actions, settings);
    }

    [Fact]
    public async Task At_N_alone_adds_a_move_row_under_go_to_workspace()
    {
        var window = TestData.Window("notes", "notepad", "11");
        var (source, actions, settings) = Setup(window);
        var engine = Engine(source, actions, settings);
        var wm = TestData.Snapshot(window);

        var rows = engine.Search(Query.Parse("@3"), wm);
        Assert.Equal(["Go to workspace 13", "Move notepad to workspace 13"], rows.Select(r => r.Title));
        await rows[1].Actions(new(wm, null))[0].Run!();
        Assert.Equal($"command --id {window.Id} move --workspace 13", _sent[0]);

        Assert.Equal(["Go to workspace 11"], engine.Search(Query.Parse("@1"), wm).Select(r => r.Title)); // already there
        Assert.DoesNotContain(engine.Search(Query.Parse("@3 notes"), wm), r => r.Id == "front:move");
    }

    [Fact]
    public void Switched_off_there_is_no_move_row_and_the_home_row_is_off_by_default()
    {
        var window = TestData.Window("notes", "notepad", "11");
        var (source, actions, settings) = Setup(window, """{ "frontWindow": { "enabled": false } }""");
        var engine = Engine(source, actions, settings);
        var wm = TestData.Snapshot(window);

        Assert.False(source.Enabled);
        Assert.Equal(["Go to workspace 13"], engine.Search(Query.Parse("@3"), wm).Select(r => r.Title));
        Assert.Empty(engine.Search(Query.Parse(""), wm));
        Assert.False(new LauncherSettings().FrontWindow.HomeRow);
        Assert.True(new LauncherSettings().FrontWindow.Enabled);
    }

    [Fact]
    public void Home_row_when_on_is_pinned_first_and_opens_its_actions()
    {
        var window = TestData.Window("notes", "notepad", "11");
        var (source, actions, settings) = Setup(window, """{ "frontWindow": { "homeRow": true } }""");
        var wm = TestData.Snapshot(window);

        var rows = Engine(source, actions, settings).Search(Query.Parse(""), wm);
        var row = Assert.Single(rows);
        Assert.True(row.OpensActions);
        Assert.Equal(("notes", "This window · notepad", "ws 11"), (row.Title, row.Subtitle, row.Badge));
        Assert.Equal("Move to workspace", row.Actions(new(wm, null))[0].Title);
        Assert.Empty(Engine(source, actions, settings).Search(Query.Parse(""), wm, SearchScope.Apps));
    }

    [Fact]
    public void Hash_is_the_launchers_own_prefix_and_in_the_home_footer()
    {
        Assert.False(PluginParser.IsAllowedPrefix('#'));
        Assert.Contains("# this window", Scopes.HomeFooter([SearchScope.All], frontWindow: true));
        Assert.DoesNotContain("#", Scopes.HomeFooter([SearchScope.All]));
    }

    // ---- Alt+Shift+N while the launcher is open ----

    [Fact]
    public async Task Alt_Shift_N_with_a_window_given_moves_that_window()
    {
        var window = TestData.Window("notes", "notepad", "11");
        using var tree = JsonDocument.Parse($$"""
            {"monitors":[{"x":0,"y":0,"width":1920,"height":1080,"hasFocus":true,"children":[
              {"type":"workspace","id":"w11","name":"11","isDisplayed":true,"hasFocus":true,"children":[
                {"type":"window","id":"{{window.Id}}","handle":{{window.Handle}},"processName":"notepad"}]}]}]}
            """);
        var glaze = Glaze(tree.RootElement);
        await glaze.RefreshAsync();
        var manager = new WorkspaceManager(glaze, () => _dir.File("config.yaml"), _dir.File("merges.json"));

        await manager.MoveToSlot(4, new IntPtr(window.Handle));

        Assert.Equal([$"command --id {window.Id} move --workspace 14", "command focus --workspace 14",
            $"command focus --container-id {window.Id}"], _sent);
    }
}
