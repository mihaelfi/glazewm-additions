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
        _actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
    }

    public void Dispose() => _dir.Dispose();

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

    [Fact]
    public void App_not_running_opens()
    {
        var list = ActionKits.App(_actions, App(), [], Context());

        Assert.Equal(["Open", "Open on workspace", "Run as administrator", "Open file location"], Titles(list));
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

        Assert.Equal(["Focus open window", "Open new window", "Open on workspace", "Run as administrator", "Open file location"], Titles(one));
        Assert.Equal("Switch to ws 12", one[0].Glance);
        Assert.Null(one[0].Shortcut);
        Assert.Equal(KeyChord.CtrlEnter, one[1].Shortcut);
        Assert.Equal("Focus next open window", two[0].Title);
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
    public void Window_elsewhere_focuses_brings_here_moves_closes_and_ends()
    {
        var window = TestData.Window("Doc", "editor", "12");

        var list = ActionKits.Window(_actions, window, @"C:\Program Files\Editor\editor.exe", Context());

        Assert.Equal(["Focus window", "Bring to this workspace", "Move to workspace", "Open file location", "Close window", "End task"], Titles(list));
        Assert.Equal("Switch to ws 12", list[0].Glance);
        Assert.Equal(KeyChord.CtrlEnter, list[1].Shortcut);
        Assert.Equal("11", list[1].UsageWorkspace);
        Assert.Equal(new KeyChord(Key.W, ModifierKeys.Control), list[4].Shortcut);
        var end = list[5];
        Assert.Null(end.Shortcut);
        Assert.True(end.Flags.HasFlag(ActionFlags.Confirm));
        Assert.Equal("Move to workspace 13", ResultAction.Find(list, KeyChord.CtrlDigit(3), allowConfirm: false)?.Title);
    }

    [Fact]
    public void Window_here_has_no_bring_here_and_says_focus()
    {
        var list = ActionKits.Window(_actions, TestData.Window("Doc", "editor", "11"), null, Context());

        Assert.Equal(["Focus window", "Move to workspace", "Close window", "End task"], Titles(list));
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
    public void File_actions_and_their_shortcuts()
    {
        var text = ActionKits.File(@"C:\Notes\todo.txt");
        var program = ActionKits.File(@"C:\Tools\setup.EXE");

        Assert.Equal(["Open", "Open file location", "Open shell in its folder", "Copy path"], Titles(text));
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
    [InlineData(Key.J, ModifierKeys.Control, false, null)]           // navigation.emacsKeys off: nothing, as before
    [InlineData(Key.P, ModifierKeys.Control, false, null)]
    [InlineData(Key.K, ModifierKeys.Control, true, null)]            // Ctrl+K keeps opening the actions
    [InlineData(Key.N, ModifierKeys.Control | ModifierKeys.Shift, true, null)]
    [InlineData(Key.J, ModifierKeys.None, true, null)]               // typing a j
    [InlineData(Key.P, ModifierKeys.Alt | ModifierKeys.Control, true, null)]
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
            foreach (var key in new[] { Key.J, Key.N, Key.P })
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
}
