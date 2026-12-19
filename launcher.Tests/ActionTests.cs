using System.Text.Json;
using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary>Action lists and their shortcuts for apps, windows, files and folders (ResultActions.cs).</summary>
public sealed class ActionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;

    public ActionTests()
    {
        WorkspaceGroups.LeftToRight = false;
        OpenWith.Shared = null;
        _actions = TestData.Actions(_dir);
    }

    public void Dispose() => _dir.Dispose();

    // ---- only an action that worked counts as a use (roadmap R6) ----

    private const string ReportKey = @"path:C:\docs\report.txt";

    private (Actions Actions, UsageStore Usage) Counted()
    {
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var usage = new UsageStore(_dir.File("counted.json"), clock: () => now) { Diagnostics = () => true };
        return (new Actions(new GlazeClient(), usage, new WindowIdentity()), usage);
    }

    private static (double Global, double Here, int Pairs, int Picks) Use(UsageStore usage) =>
        (usage.Global(ReportKey), usage.ForWorkspace("11", ReportKey), usage.LearnedCounts.Pairs, usage.PendingPicks.Count);

    private static readonly PickContext PickedSecond = new("report", SearchScope.All, 2, 5);

    public static TheoryData<string> NotWorking => ["throws", "throws later", "cancelled", "declined", "gone"];

    private static Func<Task> Failing(string how) => how switch
    {
        "throws" => () => throw new IOException("locked"),
        "throws later" => async () => { await Task.Yield(); throw new IOException("locked"); },
        "cancelled" => () => throw new OperationCanceledException(),
        "declined" => () => Task.Run(ActionOutcome.Decline),   // a UAC prompt answered No, on another thread
        _ => () => { ActionOutcome.Fail(); return Task.CompletedTask; }, // its window or tab was gone
    };

    [Theory]
    [MemberData(nameof(NotWorking))]
    public async Task An_action_that_didnt_work_earns_no_use_no_query_credit_and_no_pick_log_line(string how)
    {
        var (actions, usage) = Counted();
        var item = TestData.Item("report.txt", ReportKey);

        await actions.Run(item, new ResultAction("Open", "", Failing(how)), TestData.Snapshot(), PickedSecond);

        Assert.Equal((0, 0, 0, 0), Use(usage));
    }

    [Fact]
    public async Task An_action_that_worked_counts_once_in_both_scopes_and_NoUsage_never()
    {
        var (actions, usage) = Counted();
        var item = TestData.Item("report.txt", ReportKey);

        await actions.Run(item, new ResultAction("Open", "", () => Task.CompletedTask), TestData.Snapshot(), PickedSecond);
        var once = Use(usage);
        Assert.True(once.Global > 0 && once.Here > 0);
        Assert.Equal((1, 1), (once.Pairs, once.Picks));

        await actions.Run(item, new ResultAction("Copy path", "", () => Task.CompletedTask, Flags: ActionFlags.NoUsage),
            TestData.Snapshot(), PickedSecond);
        Assert.Equal(once, Use(usage));
    }

    [Fact]
    public async Task An_action_the_launcher_waits_for_counts_only_when_the_window_commits_it()
    {
        var (actions, usage) = Counted();
        var item = TestData.Item("report.txt", ReportKey);
        var reply = new ResultAction("Switch", "", () => Task.CompletedTask, Flags: ActionFlags.WaitForReply);

        // The reply alone teaches nothing: the follow-up (focusing the window) may still fail, or the wait be closed.
        Assert.Null(await actions.RunWaiting(item, reply, TestData.Snapshot(), PickedSecond));
        Assert.Equal((0, 0, 0, 0), Use(usage));
        actions.Commit(item, reply, TestData.Snapshot(), PickedSecond);
        Assert.Equal(1, Use(usage).Picks);

        var refused = new ResultAction("Switch", "", () => throw new ActionFailedException("The tab is gone"), Flags: ActionFlags.WaitForReply);
        Assert.Equal("The tab is gone", await actions.RunWaiting(item, refused, TestData.Snapshot(), PickedSecond));
        var gone = new ResultAction("Switch", "", Failing("gone"), Flags: ActionFlags.WaitForReply);
        Assert.NotNull(await actions.RunWaiting(item, gone, TestData.Snapshot(), PickedSecond));
        Assert.Equal(1, Use(usage).Picks);
    }

    [Fact]
    public async Task Marking_an_outcome_outside_a_run_does_nothing()
    {
        // Outside a run, marking an outcome does nothing (an action called directly, as tests do).
        ActionOutcome.Decline();
        ActionOutcome.Fail();
        var (actions, usage) = Counted();
        await actions.Run(TestData.Item("report.txt", ReportKey), new ResultAction("Open", "", () => Task.CompletedTask),
            TestData.Snapshot(), PickedSecond);
        Assert.Equal(1, Use(usage).Picks);
    }

    private static AppEntry App(bool packaged = false, bool elevate = true, string? target = @"C:\Program Files\Editor\editor.exe") => new()
    {
        Name = "Editor",
        Id = packaged ? "Contoso.Editor_1234567890abc!App" : target ?? "Editor",
        TargetPath = target,
        IsPackaged = packaged,
        CanRunAsAdmin = elevate,
        MatchIds = ["editor"],
    };

    private static ActionContext Context(string? target = null) => new(TestData.Snapshot(), target);

    private static string[] Titles(IEnumerable<ResultAction> actions) => actions.Select(a => a.Title).ToArray();

    private static IEnumerable<ResultAction> Flatten(IEnumerable<ResultAction> actions, int depth = 0) =>
        actions.SelectMany(a => depth < 2 && a.Children is { } children && !a.Flags.HasFlag(ActionFlags.Disabled)
            ? [a, .. Flatten(children(), depth + 1)] : new[] { a });

    [Fact]
    public void Ctrl_C_copies_Ctrl_Shift_E_opens_the_location_and_Ctrl_Shift_C_a_shell_on_every_kind()
    {
        var file = Chords.WithShared(ActionKits.File(@"D:\Projects\notes.md"));
        Assert.Equal("path.copy", ResultAction.Find(file, Chords.Copy, allowConfirm: false)?.Id);
        Assert.Equal("path.location", ResultAction.Find(file, Chords.Location, allowConfirm: false)?.Id);
        Assert.Equal("shell.open", ResultAction.Find(file, Chords.Shell, allowConfirm: false)?.Id);
        // The footer's chords are unchanged: Ctrl+Enter still opens the file location.
        Assert.Equal("path.location", ResultAction.Find(file, KeyChord.CtrlEnter, allowConfirm: false)?.Id);

        var folder = Chords.WithShared(ActionKits.Folder(@"D:\Projects"));
        Assert.Equal("path.copy", ResultAction.Find(folder, Chords.Copy, allowConfirm: false)?.Id);
        Assert.Equal("shell.open", ResultAction.Find(folder, Chords.Shell, allowConfirm: false)?.Id);

        var window = TestData.Window("e", "editor", "12");
        var windowActions = Chords.WithShared(ActionKits.Window(_actions, window, @"C:\Program Files\Editor\editor.exe", Context()));
        Assert.Equal("window.location", ResultAction.Find(windowActions, Chords.Location, allowConfirm: false)?.Id);
        Assert.Equal("window.copyTitle", ResultAction.Find(windowActions, Chords.Copy, allowConfirm: false)?.Id);

        // A kind that already uses a chord for something else keeps it.
        var own = new ResultAction("Mine", "", () => Task.CompletedTask, Shortcut: Chords.Copy);
        Assert.Same(own, ResultAction.Find(Chords.WithShared([own, ActionKits.CopyPath(@"C:\x")]), Chords.Copy, allowConfirm: false));
    }

    [Fact]
    public void Consistent_chords_give_Ctrl_Enter_one_meaning_and_admin_only_to_Ctrl_Shift_Enter()
    {
        ResultAction? Find(IReadOnlyList<ResultAction> list, KeyChord chord) => ResultAction.Find(list, chord, allowConfirm: false);

        // A file: Ctrl+Enter no longer opens the location (Ctrl+Shift+E does), so it falls back to Open.
        var file = ActionContract.Apply(Chords.WithShared(ActionKits.File(@"D:\Tools\setup.exe")));
        Assert.Null(Find(file, KeyChord.CtrlEnter));
        Assert.Equal("path.location", Find(file, Chords.Location)?.Id);
        Assert.Equal("file.runAsAdmin", Find(file, KeyChord.CtrlShiftEnter)?.Id);

        // A folder: the shell moves to Ctrl+Shift+C; its admin twin stays on Ctrl+Shift+Enter, Shift on a shell row is gone.
        var folder = ActionContract.Apply(Chords.WithShared(ActionKits.Folder(@"D:\Projects")));
        Assert.Null(Find(folder, KeyChord.CtrlEnter));
        var shell = Find(folder, Chords.Shell)!;
        Assert.Equal("shell.open", shell.Id);
        Assert.Null(shell.Shifted);
        Assert.Equal("shell.admin", Find(folder, KeyChord.CtrlShiftEnter)?.Id);

        // Apps and windows keep theirs: another window, and Bring here.
        var running = TestData.Window("e", "editor", "12");
        Assert.Equal("app.newWindow", Find(ActionContract.Apply(ActionKits.App(_actions, App(), [running], Context())), KeyChord.CtrlEnter)?.Id);
        Assert.Equal("window.bringHere", Find(ActionContract.Apply(ActionKits.Window(_actions, running, null, Context())), KeyChord.CtrlEnter)?.Id);

        // Something else on Ctrl+Shift+Enter (a plain paste) loses it; a plugin's own action keeps what it declared.
        var paste = new ResultAction("Paste as plain text", "", () => Task.CompletedTask, Shortcut: KeyChord.CtrlShiftEnter,
            AlsoShortcut: Chords.PlainPaste);
        var plugin = new ResultAction("Run task", "", () => Task.CompletedTask, Shortcut: KeyChord.CtrlEnter, Flags: ActionFlags.WaitForReply);
        var mixed = ActionContract.Apply([new ResultAction("Open", "", () => Task.CompletedTask), paste, plugin]);
        Assert.Equal("Paste as plain text", Find(mixed, Chords.PlainPaste)?.Title);
        Assert.Null(mixed[1].Shortcut);
        Assert.Equal("Run task", Find(mixed, KeyChord.CtrlEnter)?.Title);
    }

    [Fact]
    public void Consistent_order_puts_the_ctrl_k_rows_in_one_order_with_the_default_first()
    {
        var wm = TestData.Snapshot(TestData.Window("e", "editor", "12"));
        var window = ActionKits.Window(_actions, wm.Windows[0], @"C:\Program Files\Editor\editor.exe", new ActionContext(wm, null));
        var ordered = ActionContract.Apply([.. window, .. ActionKits.Aliases(TestData.Aliases(TestData.Settings(_dir)), "app:editor", "Editor")]);
        Assert.Equal(["window.focus", "window.bringHere", "window.moveTo", "window.location", "window.copyTitle", "window.copyExe",
                "alias.add", "window.close", "window.endTask"],
            ordered.Select(a => a.Id));

        var file = ActionContract.Apply(ActionKits.File(@"D:\Projects\notes.md"));
        Assert.Equal(["file.open", "path.location", "shell.menu", "path.copy", "path.copyName"], file.Select(a => a.Id));
    }

    [Fact]
    public void A_window_result_has_the_front_windows_rows_while_glazewm_runs()
    {
        var glaze = new GlazeClient { SendOverride = _ => Task.FromResult(default(JsonElement)) };
        var connected = TestData.Actions(_dir, glaze);
        var wm = TestData.TwoMonitors(TestData.Window("e", "editor", "12"));
        var list = ActionKits.Window(connected, wm.Windows[0], @"C:\Program Files\Editor\editor.exe", new ActionContext(wm, null));
        Assert.Equal(["window.focus", "window.bringHere", "window.moveTo", "window.location", "window.monitor", "window.float",
            "window.fullscreen", "window.minimize", "window.onTop", "window.copyTitle", "window.copyExe", "window.close", "window.endTask"],
            list.Select(a => a.Id));
        Assert.Equal("Copy name", ActionKits.File(@"D:\x\report.txt").Last().Title);
        Assert.Equal("report.txt", ActionKits.File(@"D:\x\report.txt").Last().Detail);
    }

    [Fact]
    public void The_chosen_shell_comes_first_and_takes_the_folders_keys()
    {
        try
        {
            ActionKits.PreferredShell = () => ShellSettings.Cmd;
            var rows = ActionKits.ShellMenu(@"D:\Projects", "Open shell here", mainShortcuts: true).Children!();
            Assert.Equal("Command Prompt", rows[0].Title);
            Assert.Equal((KeyChord.CtrlEnter, Chords.Shell), (rows[0].Shortcut!.Value, rows[0].AlsoShortcut!.Value));
            Assert.Equal("Command Prompt as administrator", rows[1].Title);
            Assert.Equal(KeyChord.CtrlShiftEnter, rows[1].Shortcut);
        }
        finally { ActionKits.PreferredShell = () => ShellSettings.Auto; }
        Assert.NotEqual("Command Prompt", ActionKits.ShellMenu(@"D:\Projects", "Open shell here", mainShortcuts: true).Children!()[0].Title);
    }

    [Fact]
    public void A_known_folder_gets_what_an_indexed_folder_has_where_its_path_allows()
    {
        Assert.Equal(["folder.open", "shell.menu", "path.location", "path.copy"], ActionKits.KnownFolder(@"C:\Users\me\Downloads").Select(a => a.Id));
        Assert.Equal(["folder.open", "path.location", "path.copy"], ActionKits.KnownFolder(@"\\server\home\me\Documents").Select(a => a.Id));
        Assert.Equal(["folder.open"], ActionKits.KnownFolder("::{645FF040-5081-101B-9F08-00AA002F954E}").Select(a => a.Id));
        Assert.Equal("Open", ActionKits.KnownFolder(@"C:\Users\me\Downloads")[0].Title);
    }

    [Fact]
    public void At_N_opens_any_result_that_opens_something_on_that_workspace()
    {
        var settings = TestData.Settings(_dir);
        var engine = new SearchEngine([], TestData.Usage(_dir, "at-n.json"), TestData.Aliases(settings), settings) { Launcher = _actions };
        var file = new ResultItem { Id = "f", Title = "notes.md", UsageKey = @"path:D:\notes.md", LaunchTarget = @"D:\notes.md",
            Actions = _ => ActionKits.File(@"D:\notes.md") };
        var target = new ActionContext(TestData.Snapshot(), "13");

        var actions = engine.ActionsFor(file, target);
        Assert.Equal(("open.onTarget", "Open on workspace 13", "13"), (actions[0].Id, actions[0].Title, actions[0].UsageWorkspace));
        Assert.Equal("open.onTarget.stay", actions[0].Shifted?.Id);
        Assert.Equal("file.open", actions[1].Id);
        // Without "@N", or for a result that opens nothing, nothing changes.
        Assert.Equal("file.open", engine.ActionsFor(file, Context())[0].Id);
        var command = new ResultItem { Id = "c", Title = "Run", UsageKey = "cmd:Run", Actions = _ => [new ResultAction("Run", "", () => Task.CompletedTask)] };
        Assert.Equal("Run", engine.ActionsFor(command, target)[0].Title);

        // A favorite or a folder in tab mode opens a new window, which lands there (its Enter may use a window elsewhere).
        var newWindow = new ResultAction("Open in new window", "", () => Task.CompletedTask, Id: "favorite.newWindow");
        Assert.Same(newWindow, ActionKits.OpenTarget([new ResultAction("Open", "", () => Task.CompletedTask, Shifted: newWindow), newWindow]));
        Assert.Same(newWindow, ActionKits.OpenTarget([new ResultAction("Open", "", () => Task.CompletedTask, Shifted: newWindow)]));
    }

    [Fact]
    public async Task Opening_on_a_workspace_and_staying_sends_the_next_window_of_its_program_there()
    {
        var commands = new List<string>();
        var glaze = new GlazeClient { SendOverride = m => { lock (commands) commands.Add(m); return Task.FromResult(default(JsonElement)); } };
        var actions = TestData.Actions(_dir, glaze);
        void Managed(string id, string process) => glaze.Dispatch(System.Text.Encoding.UTF8.GetBytes(
            "{\"messageType\":\"event_subscription\",\"data\":{\"eventType\":\"window_managed\",\"managedWindow\":{\"type\":\"window\","
            + $"\"id\":\"{id}\",\"handle\":77,\"processName\":\"{process}\",\"state\":{{\"type\":\"tiling\"}}}}}}}}"));

        await actions.OpenOn("13", follow: false, () => { Managed("other", "notepad"); Managed("ours", "explorer"); return Task.CompletedTask; },
            "explorer");

        for (int i = 0; i < 100 && !Moved(); i++) await Task.Delay(20);
        Assert.True(Moved(), string.Join(" | ", commands));
        lock (commands) Assert.DoesNotContain(commands, c => c.Contains("focus --workspace", StringComparison.Ordinal)); // stayed
        lock (commands) Assert.DoesNotContain(commands, c => c.Contains("other", StringComparison.Ordinal));
        bool Moved() { lock (commands) return commands.Any(c => c.Contains("move --workspace 13", StringComparison.Ordinal) && c.Contains("ours")); }
    }

    [Fact]
    public void A_tab_moves_its_window_with_At_N_and_Ctrl_digits()
    {
        var host = TestData.Window("Docs", "msedge", "12");
        var wm = TestData.Snapshot(host);
        var targeted = ActionKits.Tab(_actions, host, new ActionContext(wm, "13"), "", () => Task.CompletedTask, () => Task.CompletedTask);
        Assert.Equal(("tab.moveToTarget", "Move window to workspace 13"), (targeted[0].Id, targeted[0].Title));
        Assert.Equal("tab.moveToTarget.stay", targeted[0].Shifted?.Id);

        var plain = ActionKits.Tab(_actions, host, new ActionContext(wm, null), "", () => Task.CompletedTask, () => Task.CompletedTask);
        var three = ResultAction.Find(plain, KeyChord.CtrlDigit(3), allowConfirm: false);
        Assert.Equal("Move window to workspace 13", three?.Title);
        Assert.NotNull(three?.Shifted);   // Ctrl+Shift+3 stays here
    }

    [Fact]
    public void Every_kit_action_has_a_stable_id_so_nothing_finds_it_by_its_wording()
    {
        var wm = TestData.Snapshot(TestData.Window("e", "editor", "12"));
        var window = wm.Windows[0];
        var kits = new[]
        {
            ActionKits.App(_actions, App(), [], Context()),
            ActionKits.App(_actions, App(), [window], new ActionContext(wm, null)),
            ActionKits.App(_actions, App(), [window], new ActionContext(wm, "13")),
            ActionKits.Window(_actions, window, @"C:\Program Files\Editor\editor.exe", new ActionContext(wm, null)),
            ActionKits.Window(_actions, window, null, new ActionContext(wm, "13")),
            ActionKits.File(@"C:\Tools\x.exe"),
            ActionKits.Folder(@"D:\Projects"),
            ActionKits.Folder(@"D:\Projects", excluded: true),
            ActionKits.Tab(_actions, window, new ActionContext(wm, null), "", () => Task.CompletedTask, () => Task.CompletedTask, "https://x.example"),
        };
        foreach (var kit in kits)
            Assert.All(Flatten(kit), a => Assert.False(string.IsNullOrEmpty(a.Id), $"'{a.Title}' has no Id"));
    }

    [Fact]
    public void App_not_running_opens()
    {
        var list = ActionKits.App(_actions, App(), [], Context());

        Assert.Equal(["Open", "Open on workspace", "Run as administrator", "Open file location", "Open on a free workspace"], Titles(list));
        Assert.Equal("Open on ws 11", list[0].Glance);
        Assert.Equal("Ctrl+1‒9", list[1].Hint);
        Assert.True(list[1].IsSubmenu);
        Assert.Equal(KeyChord.CtrlShiftEnter, list[2].Shortcut);
    }

    [Fact]
    public void App_running_focuses_and_Ctrl_Enter_opens_a_new_window()
    {
        var one = ActionKits.App(_actions, App(), [TestData.Window("e", "editor", "12")], Context());
        var two = ActionKits.App(_actions, App(), [TestData.Window("e", "editor"), TestData.Window("f", "editor")], Context());

        Assert.Equal(["Switch to its window", "Open new window", "Open on workspace", "Bring to this workspace",
            "Move to workspace", "Run as administrator", "Open file location", "Open new window on a free workspace"], Titles(one));
        Assert.Equal("Switch to ws 12", one[0].Glance);
        Assert.Null(one[0].Shortcut);
        Assert.Equal(KeyChord.CtrlEnter, one[1].Shortcut);
        Assert.Null(one[3].Shortcut);
        Assert.Equal("Switch to its next window", two[0].Title);
        Assert.DoesNotContain(two, action => action.Title == "Bring to this workspace");
    }

    [Fact]
    public void App_with_a_workspace_target_opens_there_and_Shift_stays()
    {
        var list = ActionKits.App(_actions, App(), [TestData.Window("e", "editor")], Context("13"));

        Assert.Equal("Open on workspace 13", list[0].Title);
        Assert.Equal("13", list[0].UsageWorkspace);
        Assert.Equal("Open on workspace 13, stay here", list[0].Shifted?.Title);
        Assert.DoesNotContain(list, a => a.Title == "Open new window");
    }

    [Fact]
    public void Store_app_that_cannot_elevate_keeps_an_inert_admin_row_and_no_file_location()
    {
        var list = ActionKits.App(_actions, App(packaged: true, elevate: false, target: null), [], Context());

        var admin = list.Single(a => a.Title == "Run as administrator");
        Assert.True(admin.IsInert);
        Assert.Equal(KeyChord.CtrlShiftEnter, admin.Shortcut);
        Assert.Same(admin, ResultAction.Find(list, KeyChord.CtrlShiftEnter, allowConfirm: false));
        Assert.DoesNotContain(list, a => a.Title == "Open file location");
    }

    [Fact]
    public void Document_shortcut_gets_no_admin_row()
    {
        var list = ActionKits.App(_actions, App(elevate: false), [], Context());

        Assert.DoesNotContain(list, a => a.Title == "Run as administrator");
    }

    [Theory]
    [InlineData(1, "Open on workspace 11")]
    [InlineData(3, "Open on workspace 13")]
    [InlineData(9, "Open on workspace 19")]
    [InlineData(0, "Open on workspace 10")]
    public void Ctrl_digit_on_an_app_opens_on_that_workspace(int digit, string title)
    {
        var list = ActionKits.App(_actions, App(), [], Context());

        Assert.Equal(title, ResultAction.Find(list, KeyChord.CtrlDigit(digit), allowConfirm: false)?.Title);
        Assert.Equal(title + ", stay here",
            ResultAction.Find(list, KeyChord.From(Key.D0 + digit, ModifierKeys.Control | ModifierKeys.Shift), allowConfirm: false)?.Title);
    }

    [Fact]
    public void Ctrl_digit_uses_the_group_of_the_monitor_you_are_on()
    {
        var wm = TestData.TwoMonitors();
        var context = new ActionContext(wm.WithTarget(wm.Monitors[1]), null);

        var list = ActionKits.App(_actions, App(), [], context);

        Assert.Equal("Open on workspace 23", ResultAction.Find(list, KeyChord.CtrlDigit(3), allowConfirm: false)?.Title);
    }

    [Fact]
    public async Task Running_app_actions_bring_the_remote_window_and_move_the_window_Enter_would_focus()
    {
        var commands = new List<string>();
        var client = new GlazeClient { SendOverride = message => { commands.Add(message); return Task.FromResult(default(JsonElement)); } };
        var actions = TestData.Actions(_dir, client);
        var here = TestData.Window("Local document", "editor", "11");
        var hidden = TestData.Window("Remote document", "editor", "22");
        var wm = TestData.TwoMonitors(hidden, here);
        var list = ActionKits.App(actions, App(), [hidden, here], new(wm, null));

        var bring = list.Single(a => a.Title == "Bring to this workspace");
        Assert.Equal(hidden.Title, bring.Detail);
        await bring.Run!();
        Assert.Equal([$"command --id {hidden.Id} move --workspace 11", "command focus --workspace 11",
            $"command focus --container-id {hidden.Id}"], commands);

        commands.Clear();
        var move = list.Single(a => a.Title == "Move to workspace");
        Assert.Equal(here.Title, move.Detail);
        var target = move.Children!().Single(a => a.UsageWorkspace == "23");
        await target.Shifted!.Run!();
        Assert.Equal([$"command --id {here.Id} move --workspace 23"], commands);
        Assert.Equal("Open on workspace 13", ResultAction.Find(list, KeyChord.CtrlDigit(3), allowConfirm: false)?.Title);
    }

    [Theory]
    [InlineData("12", true, true)]
    [InlineData("23", true, true)]
    [InlineData("23", true, false)]
    [InlineData("23", false, true)]
    public async Task Tab_moves_the_live_host_then_focuses_and_selects_it(string destination, bool hostMatches, bool moveSucceeds)
    {
        var host = TestData.Window("Browser", "chrome", "11"); // The tab was found before its window moved to 12.
        long handle = hostMatches ? host.Handle : host.Handle + 1;
        using var tree = JsonDocument.Parse($$"""
            {"monitors":[{"children":[{"type":"workspace","name":"12","children":[
              {"type":"window","id":"{{host.Id}}","handle":{{handle}}}]}]}]}
            """);
        var commands = new List<string>();
        var client = new GlazeClient
        {
            SendOverride = message =>
            {
                if (message == "query monitors") return Task.FromResult(tree.RootElement);
                commands.Add(message);
                return !moveSucceeds && message.Contains("move --workspace", StringComparison.Ordinal)
                    ? Task.FromException<JsonElement>(new GlazeException("Workspace is unavailable"))
                    : Task.FromResult(default(JsonElement));
            },
        };
        await client.RefreshAsync();
        var actions = TestData.Actions(_dir, client);
        await actions.MoveTab(host, destination, () => { commands.Add("select tab"); return Task.CompletedTask; });

        var expected = new List<string>();
        if (hostMatches && destination != "12") expected.Add($"command --id {host.Id} move --workspace {destination}");
        if (hostMatches && moveSucceeds)
            expected.AddRange([$"command focus --workspace {destination}", $"command focus --container-id {host.Id}", "select tab"]);
        Assert.Equal(expected, commands);
    }

    [Fact]
    public void Window_elsewhere_focuses_brings_here_moves_closes_and_ends()
    {
        var window = TestData.Window("Doc", "editor", "12");

        var list = ActionKits.Window(_actions, window, @"C:\Program Files\Editor\editor.exe", Context());

        Assert.Equal(["Switch to window", "Bring to this workspace", "Move to workspace", "Open file location", "Copy title", "Copy exe path",
            "Close window", "End task"], Titles(list));
        Assert.Equal("Switch to ws 12", list[0].Glance);
        Assert.Equal(KeyChord.CtrlEnter, list[1].Shortcut);
        Assert.Equal("11", list[1].UsageWorkspace);
        Assert.Equal(new KeyChord(Key.W, ModifierKeys.Control), list[6].Shortcut);
        var end = list[7];
        Assert.Null(end.Shortcut);
        Assert.True(end.Flags.HasFlag(ActionFlags.Confirm));
        Assert.Equal("Move to workspace 13", ResultAction.Find(list, KeyChord.CtrlDigit(3), allowConfirm: false)?.Title);
    }

    [Fact]
    public void Window_here_has_no_bring_here_and_says_focus()
    {
        var list = ActionKits.Window(_actions, TestData.Window("Doc", "editor", "11"), null, Context());

        Assert.Equal(["Switch to window", "Move to workspace", "Copy title", "Close window", "End task"], Titles(list));
        Assert.Equal("Focus", list[0].Glance);
    }

    [Fact]
    public void Window_with_a_workspace_target_moves_there()
    {
        var list = ActionKits.Window(_actions, TestData.Window("Doc"), null, Context("14"));

        Assert.Equal("Move to workspace 14", list[0].Title);
        Assert.Equal("Move to workspace 14, stay here", list[0].Shifted?.Title);
    }

    [Fact]
    public void Workspace_slots_list_1_to_9_then_0_with_what_is_on_them()
    {
        var wm = TestData.Snapshot(TestData.Window("a", "chrome", "12"), TestData.Window("b", "signal", "12"), TestData.Window("c", "chrome", "12"));

        var slots = ActionKits.WorkspaceSlots(wm, "Move to workspace", "11", (_, _) => Task.CompletedTask);

        Assert.Equal(["11", "12", "13", "14", "15", "16", "17", "18", "19", "10"], slots.Select(s => s.UsageWorkspace));
        Assert.Equal(["current", "chrome, signal", "empty"], slots.Take(3).Select(s => s.Detail));
        Assert.Equal(KeyChord.CtrlDigit(0), slots[9].Shortcut);
    }

    [Fact]
    public void Open_and_move_pickers_list_all_connected_groups_with_the_local_slots_first()
    {
        var window = TestData.Window("Doc", "editor", "22");
        var wm = TestData.TwoMonitors(window);
        wm = new WmSnapshot(wm.Monitors, [.. wm.Workspaces, TestData.Workspace("scratch", label: "Scratch")], wm.Windows)
            .WithTarget(wm.Monitors[1]);
        var context = new ActionContext(wm, null);
        var app = ActionKits.App(_actions, App(), [window], context);
        var windowActions = ActionKits.Window(_actions, window, null, context);
        string[] expected = ["21", "22", "23", "24", "25", "26", "27", "28", "29", "20",
            "11", "12", "13", "14", "15", "16", "17", "18", "19", "10", "scratch"];

        foreach (var (actions, title) in new[] { (app, "Open on workspace"), (app, "Move to workspace"), (windowActions, "Move to workspace") })
        {
            var rows = actions.Single(a => a.Title == title).Children!();
            Assert.Equal(expected, rows.Select(a => a.UsageWorkspace));
            Assert.All(rows.Skip(10), row => Assert.Null(row.Shortcut));
            Assert.Equal($"{title} Scratch", rows[^1].Title);
            Assert.Equal("empty", rows.Single(a => a.UsageWorkspace == "13").Detail);
        }
        Assert.Equal("Move to workspace 20", ResultAction.Find(windowActions, KeyChord.CtrlDigit(0), allowConfirm: false)?.Title);
    }

    [Fact]
    public void Confirm_actions_never_run_from_a_shortcut()
    {
        var confirm = new ResultAction("Danger", "", () => Task.CompletedTask, Shortcut: KeyChord.CtrlEnter, Flags: ActionFlags.Confirm);

        Assert.Null(ResultAction.Find([confirm], KeyChord.CtrlEnter, allowConfirm: false));
        Assert.Same(confirm, ResultAction.Find([confirm], KeyChord.CtrlEnter, allowConfirm: true));
    }

    [Fact]
    public void Shift_runs_the_variant_or_the_action_itself()
    {
        var shifted = new ResultAction("B, stay here", "", () => Task.CompletedTask);
        var b = new ResultAction("B", "", () => Task.CompletedTask, Shortcut: KeyChord.CtrlEnter, Shifted: shifted);
        var c = new ResultAction("C", "", () => Task.CompletedTask, Shortcut: new KeyChord(Key.W, ModifierKeys.Control));
        var shift = ModifierKeys.Control | ModifierKeys.Shift;

        Assert.Same(shifted, ResultAction.Find([b, c], new KeyChord(Key.Enter, shift), allowConfirm: false));
        Assert.Same(c, ResultAction.Find([b, c], new KeyChord(Key.W, shift), allowConfirm: false));
    }

    [Fact]
    public void Enter_in_the_action_list_runs_the_chord_action_or_the_highlighted_row()
    {
        var stay = new ResultAction("A, stay here", "", () => Task.CompletedTask);
        var a = new ResultAction("A", "", () => Task.CompletedTask, Shifted: stay);
        var bStay = new ResultAction("B, stay here", "", () => Task.CompletedTask);
        var b = new ResultAction("B", "", () => Task.CompletedTask, Shortcut: KeyChord.CtrlEnter, Shifted: bStay);
        var danger = new ResultAction("Danger", "", () => Task.CompletedTask, Shortcut: KeyChord.CtrlShiftEnter, Flags: ActionFlags.Confirm);
        var ctrlShift = ModifierKeys.Control | ModifierKeys.Shift;

        Assert.Same(b, ResultAction.ForEnterInList([a, b], a, ModifierKeys.Control));
        Assert.Same(bStay, ResultAction.ForEnterInList([a, b], a, ctrlShift));
        Assert.Same(a, ResultAction.ForEnterInList([a, b], a, ModifierKeys.None));
        Assert.Same(stay, ResultAction.ForEnterInList([a, b], a, ModifierKeys.Shift));
        // No action has the chord: the highlighted row, as before.
        Assert.Same(a, ResultAction.ForEnterInList([a], a, ModifierKeys.Control));
        Assert.Same(stay, ResultAction.ForEnterInList([a], a, ctrlShift));
        // A chord never runs an action that needs confirming.
        Assert.Same(stay, ResultAction.ForEnterInList([a, danger], a, ctrlShift));
    }

    [Fact]
    public void File_actions_and_their_shortcuts()
    {
        var text = ActionKits.File(@"C:\Notes\todo.txt");
        var program = ActionKits.File(@"C:\Tools\setup.EXE");

        Assert.Equal(["Open", "Open file location", "Open shell in its folder", "Copy path", "Copy name"], Titles(text));
        Assert.Equal(KeyChord.CtrlEnter, text[1].Shortcut);
        Assert.Equal("Run as administrator", ResultAction.Find(program, KeyChord.CtrlShiftEnter, allowConfirm: false)?.Title);
        // No admin row on a document: Shift falls back to Ctrl+Enter's action.
        Assert.Equal("Open file location", ResultAction.Find(text, KeyChord.CtrlShiftEnter, allowConfirm: false)?.Title);
    }

    [Theory]
    [InlineData(".exe", true)]
    [InlineData(".bat", true)]
    [InlineData(".cmd", true)]
    [InlineData(".com", true)]
    [InlineData(".msi", true)]
    [InlineData(".ps1", false)]
    [InlineData(".txt", false)]
    public void Only_programs_run_as_administrator(string extension, bool offered)
    {
        Assert.Equal(offered, ActionKits.File(@"C:\Tools\x" + extension).Any(a => a.Title == "Run as administrator"));
    }

    [Fact]
    public void Folder_actions_put_a_shell_on_Ctrl_Enter()
    {
        var list = ActionKits.Folder(@"D:\Projects");

        Assert.Equal(["Open", "Open shell here", "Open file location", "Copy path", "Exclude from the index"], Titles(list));
        Assert.True(list[4].Flags.HasFlag(ActionFlags.Confirm));
        var shell = ResultAction.Find(list, KeyChord.CtrlEnter, allowConfirm: false);
        Assert.NotNull(shell);
        Assert.Equal(shell!.Title + " as administrator", ResultAction.Find(list, KeyChord.CtrlShiftEnter, allowConfirm: false)?.Title);
        Assert.Equal("Include in the index again", ActionKits.Folder(@"D:\Projects", excluded: true)[4].Title);
    }

    [Fact]
    public void Single_action_results_have_one_action()
    {
        var list = ActionKits.Single("Run", "", () => Task.CompletedTask)(Context());

        Assert.Equal(["Run"], Titles(list));
    }

    [Theory]
    [InlineData(Key.NumPad3, ModifierKeys.Control | ModifierKeys.Alt, Key.D3, ModifierKeys.Control)]
    [InlineData(Key.Enter, ModifierKeys.Shift, Key.Enter, ModifierKeys.Shift)]
    public void Chords_count_number_pad_digits_and_ignore_Alt(Key key, ModifierKeys mods, Key expectedKey, ModifierKeys expectedMods)
    {
        Assert.Equal(new KeyChord(expectedKey, expectedMods), KeyChord.From(key, mods));
    }

    [Fact]
    public void Chord_labels()
    {
        Assert.Equal("Ctrl+↵", KeyChord.CtrlEnter.Label);
        Assert.Equal("Ctrl+Shift+↵", KeyChord.CtrlShiftEnter.Label);
        Assert.Equal("Ctrl+0", KeyChord.CtrlDigit(0).Label);
        Assert.Equal("Ctrl+W", new KeyChord(Key.W, ModifierKeys.Control).Label);
    }

    [Theory]
    [InlineData(Key.J, ModifierKeys.Control, true, 1)]
    [InlineData(Key.N, ModifierKeys.Control, true, 1)]
    [InlineData(Key.P, ModifierKeys.Control, true, -1)]
    [InlineData(Key.U, ModifierKeys.Control, true, -1)]              // vim-style up, next to Ctrl+P
    [InlineData(Key.J, ModifierKeys.Control, false, null)]           // navigation.emacsKeys off: nothing, as before
    [InlineData(Key.P, ModifierKeys.Control, false, null)]
    [InlineData(Key.U, ModifierKeys.Control, false, null)]
    [InlineData(Key.K, ModifierKeys.Control, true, null)]            // Ctrl+K keeps opening the actions
    [InlineData(Key.N, ModifierKeys.Control | ModifierKeys.Shift, true, null)]
    [InlineData(Key.U, ModifierKeys.Control | ModifierKeys.Shift, true, null)]
    [InlineData(Key.J, ModifierKeys.None, true, null)]               // typing a j
    [InlineData(Key.P, ModifierKeys.Alt | ModifierKeys.Control, true, null)]
    [InlineData(Key.U, ModifierKeys.Alt | ModifierKeys.Control, true, null)]   // AltGr+U types a letter
    public void Emacs_keys_move_the_selection(Key key, ModifierKeys mods, bool enabled, int? step)
    {
        Assert.Equal(step, NavigationKeys.Step(key, mods, enabled));
    }

    [Fact]
    public void No_action_uses_the_emacs_navigation_chords()
    {
        var ctx = Context();
        var window = TestData.Window("Editor", "editor", "12");
        IReadOnlyList<ResultAction>[] lists =
        [
            ActionKits.App(_actions, App(), [], ctx),
            ActionKits.App(_actions, App(), [window], ctx),
            ActionKits.Window(_actions, window, @"C:\Program Files\Editor\editor.exe", ctx),
            ActionKits.Folder(@"D:\Projects"),
            ActionKits.File(@"D:\Projects\notes.md"),
            ActionKits.File(@"D:\Tools\setup.exe"),
        ];
        foreach (var list in lists)
            foreach (var key in new[] { Key.J, Key.N, Key.P, Key.U })
                Assert.Null(ResultAction.Find(list, new KeyChord(key, ModifierKeys.Control), allowConfirm: true));
    }

    [Fact]
    public void Emacs_keys_are_on_by_default_and_can_be_turned_off()
    {
        Assert.True(new LauncherSettings().Navigation.EmacsKeys);
        Assert.Contains("\"emacsKeys\": true", File.ReadAllText(TestData.Settings(_dir).FilePath));
        Assert.True(TestData.Settings(_dir, """{ "navigation": null }""").Current.Navigation.EmacsKeys);
        var off = TestData.Settings(_dir, """{ "navigation": { "emacsKeys": false, "future": 1 } }""");
        Assert.False(off.Current.Navigation.EmacsKeys);
        off.Update(s => s.WindowWidth = 800);
        Assert.Contains("\"future\": 1", File.ReadAllText(off.FilePath));
    }

    // ---- the Ctrl+K list's filter ----

    private static ActionFilter.Candidate Row(string title, int order, bool nested = false) =>
        new(new ResultAction(title, "", () => Task.CompletedTask), title, order, nested);

    private static readonly ActionFilter.Candidate[] WindowRows =
    [
        Row("Switch to window", 0), Row("Close window", 100), Row("End task", 200), Row("Run as administrator", 300),
        Row("Open shell here › Terminal", 301, nested: true), Row("Copy path", 400),
    ];

    private static string[] Filter(string filter, bool wordStarts = true) =>
        ActionFilter.Apply(WindowRows, filter, wordStarts).Select(h => h.Candidate.Title).ToArray();

    [Fact]
    public void The_action_filter_keeps_word_starts_only_by_default()
    {
        Assert.True(new LauncherSettings().Navigation.WordStartActionFilter);
        Assert.Equal(["End task"], Filter("end"));                          // not Close wi-n-d-ow
        Assert.Equal(["Close window", "Switch to window"], Filter("win"));   // a later word's start, best first, then order
        Assert.Equal(["Run as administrator"], Filter("raa"));               // initials
        Assert.Equal(["Open shell here › Terminal"], Filter("term"));        // a submenu's row
        Assert.Equal(["Switch to window"], Filter("sw w"));                  // words in order
    }

    [Fact]
    public void Without_a_word_start_match_the_looser_ones_still_show()
    {
        Assert.Equal(["Run as administrator"], Filter("ministr"));           // only a substring: kept, as before
        Assert.Equal(["Close window", "Switch to window"], Filter("ndow"));
        Assert.Empty(Filter("zzz"));
        Assert.Empty(Filter("oshtrm"));                                      // a submenu row never by subsequence
    }

    [Fact]
    public void The_switch_off_keeps_every_match_as_before()
    {
        Assert.Equal(["End task", "Close window"], Filter("end", wordStarts: false));
        Assert.Contains("Close window", Filter("end", wordStarts: false));
    }
}
