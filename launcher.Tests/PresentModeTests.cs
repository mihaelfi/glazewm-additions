using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace GlazeLauncher.Tests;

public class PresentModeTests
{
    private const int VK_H = 'H', VK_C = 'C', VK_K = 'K', VK_Q = 'Q', VK_3 = '3';

    private static Chord C(KeyMods mods, int vk) => new(mods, vk);

    private static PresentState Open(string? mode = null, bool launcher = false, bool glaze = true, bool windows = true) =>
        new(mode, launcher, glaze, windows);

    /// <summary>A fake GlazeWM config (a binding with two keys, a move, and a resize mode with plain letters), the
    /// launcher's real keys from default settings, and the Windows list.</summary>
    private static PresentCatalog Catalog(bool windows = true) => new(
    [
        new KeyEntry([["Alt", "H"], ["Alt", "←"]], "Focus window left", "Shift focus", "GlazeWM", ["focus --direction left"]),
        new KeyEntry([["Alt", "Shift", "L"]], "Move window to workspace 12", "", "GlazeWM", ["move --workspace 12"]),
        new KeyEntry([["Alt", "S"]], "Next workspace on this screen", "", "GlazeWM", ["focus --next-active-workspace-on-monitor"]),
        new KeyEntry([["Alt", "R"]], "Enter resize mode", "", "GlazeWM", ["wm-enable-binding-mode --name resize"]),
        new KeyEntry([["H"], ["←"]], "Resize width -2%", "Keys while resize mode is on", "resize mode", ["resize --width -2%"]),
        new KeyEntry([["Esc"], ["Enter"]], "Leave resize mode", "Keys while resize mode is on", "resize mode", ["wm-disable-binding-mode --name resize"]),
    ],
    KeyCatalog.LauncherKeys(new LauncherSettings()),
    windows ? PresentCatalog.WindowsShortcuts : []);

    // ---- chord matching -------------------------------------------------------------------------------------------

    [Fact]
    public void A_glazewm_key_shows_its_description_and_its_other_keys()
    {
        var hit = Catalog().Match(C(KeyMods.Alt, PresentKeys.VK_LEFT), Open());

        Assert.NotNull(hit);
        Assert.Equal("Focus window left", hit.Title);
        Assert.Equal(PresentSource.GlazeWM, hit.Entry.Source);
        Assert.Equal(["Alt", "←"], hit.Pressed.Keys);
        Assert.Equal(["Alt+H"], hit.Also.Select(c => c.ToString()));
        Assert.Equal(PresentOutcome.FocusWindow, hit.Entry.Outcome);
    }

    [Fact]
    public void GlazeWMs_keys_and_the_workspace_keys_count_only_while_GlazeWM_runs()
    {
        var catalog = Catalog();

        Assert.Null(catalog.Match(C(KeyMods.Alt, VK_H), Open(glaze: false)));
        Assert.Null(catalog.Match(C(KeyMods.Alt, VK_3), Open(glaze: false)));
        var workspace = catalog.Match(C(KeyMods.Alt, VK_3), Open());
        Assert.Equal("Go to workspace 3 on this monitor", workspace?.Title);
        Assert.Equal(PresentOutcome.Workspace, workspace?.Entry.Outcome);
        Assert.Equal(PresentOutcome.MoveWindow, catalog.Match(C(KeyMods.Alt | KeyMods.Shift, VK_3), Open())?.Entry.Outcome);
        // The launcher hotkey works without GlazeWM.
        Assert.Equal("Open or close the launcher", catalog.Match(C(KeyMods.Alt, PresentKeys.VK_SPACE), Open(glaze: false))?.Title);
    }

    [Fact]
    public void A_binding_modes_keys_replace_GlazeWMs_normal_ones_while_it_is_on()
    {
        var catalog = Catalog();

        Assert.Null(catalog.Match(C(KeyMods.None, VK_H), Open()));
        var inMode = catalog.Match(C(KeyMods.None, VK_H), Open(mode: "resize"));
        Assert.Equal("Resize width -2%", inMode?.Title);
        Assert.Equal("resize", inMode?.Entry.Mode);
        Assert.Equal(["←"], inMode!.Also.Select(c => c.ToString()));
        // As in GlazeWM: only the mode's keys while it's on.
        Assert.Null(catalog.Match(C(KeyMods.Alt, VK_H), Open(mode: "resize")));
        // The launcher's own keys and Windows' still work.
        Assert.NotNull(catalog.Match(C(KeyMods.Alt, VK_3), Open(mode: "resize")));
        Assert.Equal("Copy", catalog.Match(C(KeyMods.Ctrl, VK_C), Open(mode: "resize"))?.Title);
        // A mode the catalog doesn't know still turns GlazeWM's normal keys off.
        Assert.Null(catalog.Match(C(KeyMods.Alt, VK_H), Open(mode: "other")));
    }

    [Fact]
    public void Launcher_chords_are_resolved_by_the_window_not_guessed_by_the_hook()
    {
        var catalog = Catalog();
        foreach (var chord in new[] { C(KeyMods.Ctrl, VK_K), C(KeyMods.Ctrl, VK_C), C(KeyMods.Ctrl, VK_3),
            C(KeyMods.None, PresentKeys.VK_RETURN), C(KeyMods.None, PresentKeys.VK_ESCAPE), C(KeyMods.None, PresentKeys.VK_DOWN) })
            Assert.Null(catalog.Match(chord, Open(launcher: true)));
    }

    [Fact]
    public void The_Windows_list_shows_only_when_its_setting_is_on()
    {
        Assert.Equal("Copy", Catalog().Match(C(KeyMods.Ctrl, VK_C), Open())?.Title);
        Assert.Null(Catalog().Match(C(KeyMods.Ctrl, VK_C), Open(windows: false)));
        Assert.Null(Catalog(windows: false).Match(C(KeyMods.Ctrl, VK_C), Open()));
    }

    [Theory]
    [InlineData("Go to workspace N (1–9, 0) on this monitor", '3', "Go to workspace 3 on this monitor")]
    [InlineData("Move the window to workspace N on this monitor and follow", '0', "Move the window to workspace 0 on this monitor and follow")]
    [InlineData("Send to workspace N (Shift: stay here); in the actions, run row N", '7', "Send to workspace 7 (Shift: stay here)")]
    public void A_digit_range_fills_in_the_digit_pressed(string title, char digit, string expected) =>
        Assert.Equal(expected, PresentCatalog.FillDigit(title, digit));

    [Theory]
    [InlineData("H", 'H')]
    [InlineData("3", '3')]
    [InlineData("F5", 0x74)]
    [InlineData("←", PresentKeys.VK_LEFT)]
    [InlineData("PgUp", PresentKeys.VK_PRIOR)]
    [InlineData("/", 0xBF)]
    [InlineData("OemQuestion", 0xBF)]
    [InlineData("Unknown", 0)]
    public void Keycap_labels_map_to_virtual_keys(string label, int vk) => Assert.Equal(vk, PresentKeys.Vk(label));

    // ---- privacy -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData((int)(KeyMods.None), 'A')]
    [InlineData((int)(KeyMods.Shift), 'A')]
    [InlineData((int)(KeyMods.None), '7')]
    [InlineData((int)(KeyMods.Shift), '1')]
    [InlineData((int)(KeyMods.None), PresentKeys.VK_SPACE)]
    [InlineData((int)(KeyMods.None), 0xBE)]
    [InlineData((int)(KeyMods.Ctrl), VK_Q)]
    [InlineData((int)(KeyMods.Alt | KeyMods.Ctrl), 'Z')]
    public void Typing_and_unknown_keys_show_nothing_even_inside_the_launcher(int mods, int vk)
    {
        var catalog = Catalog();
        Assert.Null(catalog.Match(C((KeyMods)mods, vk), Open()));
        Assert.Null(catalog.Match(C((KeyMods)mods, vk), Open(launcher: true)));
    }

    [Theory]
    [InlineData(PresentKeys.VK_BACK)]
    [InlineData(PresentKeys.VK_LEFT)]
    [InlineData(PresentKeys.VK_RIGHT)]
    public void Text_editing_keys_inside_the_launcher_show_nothing(int vk) =>
        Assert.Null(Catalog().Match(C(KeyMods.None, vk), Open(launcher: true)));

    [Fact]
    public void A_modes_plain_letters_show_nothing_once_the_mode_is_off() =>
        Assert.Null(Catalog().Match(C(KeyMods.None, VK_H), Open(mode: null)));

    /// <summary>Key events are never logged: the hook code logs only whether Windows refused a hook, and the catalog
    /// logs nothing at all.</summary>
    [Fact]
    public void Present_mode_never_logs_keys()
    {
        var launcher = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "launcher");
        Assert.DoesNotContain("Log.", File.ReadAllText(Path.Combine(launcher, "PresentKeys.cs")));
        Assert.DoesNotContain("Log.", File.ReadAllText(Path.Combine(launcher, "PresentLines.cs")));
        var input = Regex.Matches(File.ReadAllText(Path.Combine(launcher, "PresentInput.cs")), @"Log\.\w+\(([^;]*)\);").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, input.Count);
        Assert.All(input, line => Assert.True(line.Contains("refused") || line.Contains("\"present mode input\""), line));
        var controller = Regex.Matches(File.ReadAllText(Path.Combine(launcher, "PresentMode.cs")), @"Log\.\w+\(([^;]*)\);").Select(m => m.Groups[1].Value);
        Assert.All(controller, line => Assert.DoesNotMatch(@"chord|hit|vk|Title|Keys", line));
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    // ---- the key tracker ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_chord_is_its_key_with_the_modifiers_held()
    {
        var keys = new KeyTracker();
        Assert.Null(keys.OnKey(PresentKeys.VK_LMENU, down: true, injected: false, 0));
        Assert.Null(keys.OnKey(PresentKeys.VK_RSHIFT, down: true, injected: false, 10));
        Assert.Equal(C(KeyMods.Alt | KeyMods.Shift, 'L'), keys.OnKey('L', down: true, injected: false, 20));
        Assert.Null(keys.OnKey('L', down: false, injected: false, 30));
        Assert.Null(keys.OnKey(PresentKeys.VK_RSHIFT, down: false, injected: false, 40));
        Assert.Equal(C(KeyMods.Alt, 'L'), keys.OnKey('L', down: true, injected: false, 50));
    }

    [Fact]
    public void Holding_a_key_is_one_press_but_pressing_it_again_is_another()
    {
        var keys = new KeyTracker();
        Assert.NotNull(keys.OnKey(VK_H, down: true, injected: false, 0));
        for (long t = 500; t < 2000; t += 33) Assert.Null(keys.OnKey(VK_H, down: true, injected: false, t)); // auto-repeat
        keys.OnKey(VK_H, down: false, injected: false, 2000);
        Assert.NotNull(keys.OnKey(VK_H, down: true, injected: false, 2100));
    }

    [Fact]
    public void A_missed_key_up_does_not_swallow_later_presses()
    {
        var keys = new KeyTracker();
        Assert.NotNull(keys.OnKey(VK_H, down: true, injected: false, 0));
        Assert.NotNull(keys.OnKey(VK_H, down: true, injected: false, KeyTracker.RepeatGapMs + 500));
    }

    [Fact]
    public void Synthetic_keys_and_modifiers_alone_are_not_presses()
    {
        var keys = new KeyTracker();
        Assert.Null(keys.OnKey(PresentKeys.VK_LCONTROL, down: true, injected: false, 0));
        Assert.Null(keys.OnKey('V', down: true, injected: true, 5));
        Assert.Null(keys.OnKey('V', down: false, injected: true, 6));
        Assert.Null(keys.OnKey(PresentKeys.VK_LCONTROL, down: false, injected: false, 10));
        Assert.Null(keys.OnKey(PresentKeys.VK_LWIN, down: true, injected: false, 20));
        Assert.Null(keys.OnKey(PresentKeys.VK_LWIN, down: false, injected: false, 30));
    }

    [Fact]
    public void A_modifier_whose_key_up_was_missed_is_dropped_when_Windows_says_it_is_up()
    {
        var keys = new KeyTracker(physicallyDown: _ => false);
        keys.OnKey(PresentKeys.VK_LMENU, down: true, injected: false, 0);
        Assert.Equal(C(KeyMods.None, PresentKeys.VK_F1), keys.OnKey(PresentKeys.VK_F1, down: true, injected: false, 5000));
    }

    [Fact]
    public void The_tick_count_wrapping_is_not_a_long_gap()
    {
        var keys = new KeyTracker();
        long nearWrap = uint.MaxValue - 10;
        Assert.NotNull(keys.OnKey(VK_H, down: true, injected: false, nearWrap));
        Assert.Null(keys.OnKey(VK_H, down: true, injected: false, 20)); // 31 ms later, after the wrap
    }

    // ---- the line queue -------------------------------------------------------------------------------------------------

    private static PresentHit Hit(KeyMods mods, int vk, PresentState? state = null) =>
        Catalog().Match(C(mods, vk), state ?? Open())!;

    [Fact]
    public void The_same_key_again_counts_up_its_line()
    {
        var catalog = Catalog();
        var queue = new LineQueue(4);
        var first = queue.Push(catalog.Match(C(KeyMods.Alt, VK_H), Open())!, 0);
        var again = queue.Push(catalog.Match(C(KeyMods.Alt, VK_H), Open())!, 300);

        Assert.False(first.Repeated);
        Assert.True(again.Repeated);
        Assert.Same(first.Line, again.Line);
        Assert.Equal(2, again.Line.Count);
        Assert.Single(queue.Lines);
    }

    [Fact]
    public void Another_key_of_the_same_entry_is_a_new_line()
    {
        var catalog = Catalog();
        var queue = new LineQueue(4);
        queue.Push(catalog.Match(C(KeyMods.Alt, VK_H), Open())!, 0);
        var other = queue.Push(catalog.Match(C(KeyMods.Alt, PresentKeys.VK_LEFT), Open())!, 100);

        Assert.False(other.Repeated);
        Assert.Equal(2, queue.Lines.Count);
        Assert.Equal(["Alt", "←"], other.Line.Keys);
        Assert.Equal(["Alt+H"], other.Line.Also.Select(c => string.Join("+", c)));
    }

    [Fact]
    public void Past_the_limit_the_oldest_line_rolls_out()
    {
        var catalog = Catalog();
        var queue = new LineQueue(2);
        var a = queue.Push(catalog.Match(C(KeyMods.Alt, VK_H), Open())!, 0).Line;
        queue.Push(catalog.Match(C(KeyMods.Ctrl, VK_C), Open())!, 10);
        var third = queue.Push(catalog.Match(C(KeyMods.Alt, VK_3), Open())!, 20);

        Assert.Same(a, third.Dropped);
        Assert.Equal(["Copy", "Go to workspace 3 on this monitor"], queue.Lines.Select(l => l.Title));
        queue.MaxLines = 1;
        Assert.Equal(["Go to workspace 3 on this monitor"], queue.Lines.Select(l => l.Title));
    }

    [Fact]
    public void After_the_idle_fade_the_same_key_starts_again_at_one()
    {
        var queue = new LineQueue(4);
        queue.Push(Hit(KeyMods.Alt, VK_H), 0);
        Assert.False(queue.IsIdle(2999, 3000));
        Assert.True(queue.IsIdle(3000, 3000));
        queue.Clear();
        var next = queue.Push(Hit(KeyMods.Alt, VK_H), 3100);
        Assert.False(next.Repeated);
        Assert.Equal(1, next.Line.Count);
        Assert.False(new LineQueue(4).IsIdle(10_000, 3000));
    }

    [Fact]
    public void A_notice_is_never_counted_up()
    {
        var queue = new LineQueue(4);
        queue.Notice("Present mode on", 0);
        queue.Notice("Present mode on", 10);
        Assert.Equal(2, queue.Lines.Count);
        Assert.Empty(queue.Lines[0].Keys);
    }

    // ---- outcomes -----------------------------------------------------------------------------------------------------------

    private static WmSnapshot Snap(string focusedWs, long focusedHandle, string firefoxWs = "11") => new(
        [new WmMonitor(0, 0, 1920, 1080, 1, true)],
        [
            new WmWorkspace("w11", "11", "11", focusedWs == "11", focusedWs == "11", 0),
            new WmWorkspace("w12", "12", "12", false, false, 0),
            new WmWorkspace("w13", "13", "13", focusedWs == "13", focusedWs == "13", 0),
        ],
        [
            new WmWindow("a", 100, "Secret mail subject — Firefox", "firefox", firefoxWs, focusedHandle == 100),
            new WmWindow("b", 200, "Private notes — Notepad", "notepad", "11", focusedHandle == 200),
        ]);

    private static string App(WmWindow w) => char.ToUpperInvariant(w.ProcessName[0]) + w.ProcessName[1..];

    [Fact]
    public void A_workspace_change_soon_after_the_key_is_its_outcome()
    {
        var outcomes = new OutcomeTracker();
        outcomes.Expect(1, PresentOutcome.Workspace, Snap("11", 100), 0);

        Assert.Null(outcomes.OnSnapshot(Snap("11", 100), 50, App)); // nothing changed yet: keep waiting
        Assert.Equal((1, "workspace 13"), outcomes.OnSnapshot(Snap("13", 0), 200, App));
        Assert.False(outcomes.Waiting);
    }

    [Fact]
    public void A_change_after_the_window_is_ignored()
    {
        var outcomes = new OutcomeTracker(500);
        outcomes.Expect(1, PresentOutcome.Workspace, Snap("11", 100), 0);
        Assert.Null(outcomes.OnSnapshot(Snap("13", 0), 600, App));
        Assert.False(outcomes.Waiting);
    }

    [Fact]
    public void Only_the_newest_keys_outcome_is_looked_for()
    {
        var outcomes = new OutcomeTracker();
        outcomes.Expect(1, PresentOutcome.Workspace, Snap("11", 100), 0);
        outcomes.Expect(2, PresentOutcome.FocusWindow, Snap("11", 100), 100);
        Assert.Equal((2, "Notepad"), outcomes.OnSnapshot(Snap("13", 200), 200, App));
        outcomes.Expect(3, PresentOutcome.None, Snap("11", 100), 300);
        Assert.False(outcomes.Waiting);
    }

    [Fact]
    public void A_focus_change_names_the_app_never_the_window_title()
    {
        var outcomes = new OutcomeTracker();
        outcomes.Expect(1, PresentOutcome.FocusWindow, Snap("11", 200), 0);
        var result = outcomes.OnSnapshot(Snap("11", 100), 100, App);
        Assert.Equal("Firefox", result?.Text);
        Assert.DoesNotContain("Secret", result?.Text);
    }

    [Fact]
    public void A_moved_window_says_where_it_went()
    {
        var outcomes = new OutcomeTracker();
        outcomes.Expect(1, PresentOutcome.MoveWindow, Snap("11", 100), 0);
        Assert.Equal((1, "Firefox → workspace 12"), outcomes.OnSnapshot(Snap("11", 100, firefoxWs: "12"), 150, App));
    }

    [Theory]
    [InlineData(ModifierKeys.None, true, 3)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Alt, true, 3)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, true, 3)]
    [InlineData(ModifierKeys.Control, false, 3)]
    [InlineData(ModifierKeys.Control, true, 0)]
    public void Ctrl_hint_requires_only_control_and_visible_numbers(ModifierKeys held, bool enabled, int count) =>
        Assert.Null(PresentCaptions.NumberHint(held, enabled, count));

    [Fact]
    public void Holding_control_teaches_the_numbered_result_action_without_showing_any_result_text()
    {
        var title = Assert.IsType<string>(PresentCaptions.NumberHint(ModifierKeys.Control, true, 4));
        Assert.Equal("Press a number to run that result", title);
        var line = new LineQueue(3).Push(PresentMode.Caption(title, default, "Ctrl"), 0).Line;
        Assert.Equal(["Ctrl"], line.Keys);
        Assert.Equal("Launcher", line.Source);
    }

    [Fact]
    public void A_repeat_discards_the_previous_outcome_and_keeps_the_count()
    {
        var queue = new LineQueue(3);
        var hit = PresentMode.Caption("Switch tab", C(KeyMods.None, PresentKeys.VK_RETURN));
        queue.Push(hit, 0).Line.Outcome = "Done";
        var repeat = queue.Push(PresentMode.Caption("Switch tab", hit.Pressed), 100);
        Assert.True(repeat.Repeated);
        Assert.Equal(2, repeat.Line.Count);
        Assert.Null(repeat.Line.Outcome);
        Assert.False(queue.Push(PresentMode.Caption("Open file", hit.Pressed), 110).Repeated);
    }

    [Theory]
    [InlineData("shell-exec program.exe --meeting private", "Run external command")]
    [InlineData("focus --workspace private", "Run window manager command")]
    [InlineData("wm-enable-binding-mode --name private", "Run window manager command")]
    [InlineData("focus --direction left", "Focus window left")]
    public void Private_config_arguments_and_modes_never_become_cards(string command, string expected)
    {
        var catalog = new PresentCatalog([new KeyEntry([["Alt", "X"]], "private", "private", "private mode", [command])], [], []);
        var hit = catalog.Match(C(KeyMods.Alt, 'X'), Open(mode: "private"));
        Assert.Equal(expected, hit!.Title);
        Assert.Null(hit.Entry.Mode);
    }

    [Fact]
    public void Large_cards_fit_the_logical_work_area()
    {
        Assert.Equal(6, PresentOverlay.Fit(8, 720, 92.5, 72));
        Assert.Equal(1, PresentOverlay.Fit(8, 100, 92.5, 72));
        Assert.Equal(4, PresentOverlay.Fit(4, 1440, 74, 24));
    }

    [Theory]
    [InlineData("cmd:project:private", "project.member", "Open project member")]
    [InlineData("app:private", "app.open", "Open application")]
    [InlineData("cmd:private", "command.run", "Run command")]
    [InlineData("win:private", "window.focus", "Focus window")]
    [InlineData("clip:private", "clipboard.copySelection", "Copy selection")]
    [InlineData("path:private", "path.copy", "Copy path")]
    [InlineData("tab:private", "tab.switch", "Switch tab")]
    [InlineData("key:private", "private", "Run selected action")]
    public void Actions_only_use_safe_captions(string usageKey, string id, string expected)
    {
        var item = new ResultItem { Id = "private", Title = "private", UsageKey = usageKey, Actions = _ => [] };
        Assert.Equal(expected, PresentCaptions.Action(item, new ResultAction("private", "", null, Id: id)));
    }

    [Fact]
    public void The_launchers_keys_count_while_it_shows_and_just_after_it_hid()
    {
        Assert.False(PresentMode.LauncherCounts(visible: false, hiddenAt: -1, now: 1000)); // never shown yet
        Assert.False(PresentMode.LauncherCounts(visible: false, hiddenAt: -1, now: long.MaxValue));
        Assert.True(PresentMode.LauncherCounts(visible: true, hiddenAt: -1, now: 1000));
        Assert.True(PresentMode.LauncherCounts(visible: false, hiddenAt: 5000, now: 5300)); // the Enter that closed it
        Assert.False(PresentMode.LauncherCounts(visible: false, hiddenAt: 5000, now: 6000));
    }

    [Fact]
    public void The_launchers_signal_mode_is_not_a_binding_mode_with_keys()
    {
        Assert.Null(PresentMode.ActiveMode(["glazelauncher-open"], "glazelauncher-open"));
        Assert.Equal("resize", PresentMode.ActiveMode(["resize"], "glazelauncher-open"));
        Assert.Null(PresentMode.ActiveMode([], "glazelauncher-open"));
    }

    [Theory]
    [InlineData("focus --workspace 3", (int)PresentOutcome.Workspace)]
    [InlineData("focus --recent-workspace", (int)PresentOutcome.Workspace)]
    [InlineData("focus --direction left", (int)PresentOutcome.FocusWindow)]
    [InlineData("move --workspace-in-direction left", (int)PresentOutcome.MoveWindow)]
    [InlineData("toggle-floating", (int)PresentOutcome.None)]
    public void A_commands_expected_change_comes_from_its_verb(string command, int expected) =>
        Assert.Equal((PresentOutcome)expected, PresentCatalog.OutcomeOf([command]));

    // ---- displays and the idle fade ---------------------------------------------------------------------------------

    private const string Guid = "{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    private static DisplayInfo Display(int number, string hardware, string uid, int left, bool primary = false, string name = "HP E27 G5") =>
        new($@"\\?\DISPLAY#{hardware}#4&202ae1b0&0&{uid}#{Guid}", number, name, new PixelRect(left, 0, left + 1920, 1080), 1, primary);

    private static readonly DisplayInfo Left = Display(3, "HPN3906", "UID16965", -1920, name: "HP E24 G5");
    private static readonly DisplayInfo Middle = Display(1, "HPN390B", "UID8261", 0, primary: true);
    private static readonly DisplayInfo Right = Display(2, "HPN390B", "UID12613", 1920);
    private static readonly DisplayInfo[] Three = [Middle, Right, Left];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("focus")]
    [InlineData("FOCUS")]
    public void Following_focus_picks_no_display(string? setting) => Assert.Equal((null, false), Displays.Resolve(setting, Three));

    [Fact]
    public void Primary_is_the_primary_display() => Assert.Same(Middle, Displays.Resolve("primary", Three).Display);

    [Fact]
    public void A_display_is_found_by_its_device_path()
    {
        Assert.Same(Right, Displays.Resolve(Right.Id, Three).Display);
        Assert.Same(Left, Displays.Resolve(Left.Id.ToLowerInvariant(), Three).Display);
    }


    [Fact]
    public void A_missing_display_falls_back_to_following_focus()
    {
        // The right E27 unplugged: its twin in the middle (same model, same hardware ID) isn't taken for it.
        Assert.Equal((null, true), Displays.Resolve(Right.Id, [Middle, Left]));
        // The same monitor on another port has another device path: chosen again by hand.
        Assert.Equal((null, true), Displays.Resolve(Display(3, "HPN3906", "UID99999", -1920).Id, Three));
        Assert.Equal((null, true), Displays.Resolve(@"\\.\DISPLAY9", Three));
        Assert.Equal((null, false), Displays.Resolve("primary", []));
    }

    [Fact]
    public void Display_labels_and_positions_tell_displays_apart()
    {
        Assert.Equal("1 · HP E27 G5 · 1920×1080 · 100 % · primary", Middle.Label);
        Assert.Equal("2 · HP E27 G5 · 1920×1080 · 150 %", (Right with { Scale = 1.5 }).Label);
        Assert.Equal("on the left", Displays.Position(Left, Three));
        Assert.Equal("in the middle", Displays.Position(Middle, Three));
        Assert.Equal("on the right", Displays.Position(Right, Three));
        Assert.Equal("the only display", Displays.Position(Middle, [Middle]));
    }

    [Fact]
    public void Ripples_show_only_on_the_chosen_display()
    {
        Assert.True(Displays.RippleShows(null, -500, 300)); // following focus: everywhere
        Assert.True(Displays.RippleShows(Right.Bounds, 2500, 300));
        Assert.False(Displays.RippleShows(Right.Bounds, 500, 300));
        Assert.False(Displays.RippleShows(Right.Bounds, 3840, 300)); // the right edge belongs to the next display
    }

    [Fact]
    public void Keep_until_the_next_key_never_fades_key_lines_but_still_fades_a_lone_notice()
    {
        var p = new PresentModeSettings { IdleSeconds = 45 };
        Assert.Equal(TimeSpan.FromSeconds(45), p.IdleDelay(onlyNotices: false));
        p.KeepUntilNextKey = true;
        Assert.Null(p.IdleDelay(onlyNotices: false));
        Assert.Equal(TimeSpan.FromSeconds(45), p.IdleDelay(onlyNotices: true));
    }

    [Fact]
    public void Kept_lines_still_roll_out_past_the_limit()
    {
        var queue = new LineQueue(2);
        queue.Push(Hit(KeyMods.Alt, VK_H), 0);
        queue.Push(Hit(KeyMods.Ctrl, VK_C), 60_000);
        var third = queue.Push(Hit(KeyMods.Alt, VK_3), 600_000);
        Assert.NotNull(third.Dropped);
        Assert.Equal(2, queue.Lines.Count);
    }

    // ---- settings ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_idle_time_goes_up_to_a_minute_and_the_display_setting_is_cleaned()
    {
        using var dir = new TempDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, """{ "presentMode": { "idleSeconds": 45, "keepUntilNextKey": true, "display": " PRIMARY " } }""");
        var store = new SettingsStore(path);
        store.Load();
        Assert.Equal(45, store.Current.PresentMode.IdleSeconds);
        Assert.True(store.Current.PresentMode.KeepUntilNextKey);
        Assert.Equal(Displays.Primary, store.Current.PresentMode.Display);

        File.WriteAllText(path, """{ "presentMode": { "idleSeconds": 600, "display": "" } }""");
        store = new SettingsStore(path);
        store.Load();
        Assert.Equal(60, store.Current.PresentMode.IdleSeconds);
        Assert.Equal(Displays.Focus, store.Current.PresentMode.Display);
        Assert.False(store.Current.PresentMode.KeepUntilNextKey);
        Assert.Equal(Displays.Focus, new PresentModeSettings().Display);
        Assert.Equal(3, new PresentModeSettings().IdleSeconds);
    }

    [Fact]
    public void Present_mode_settings_from_a_hand_edit_are_kept_in_range()
    {
        using var dir = new TempDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, """{ "presentMode": { "position": "TOP", "size": "huge", "idleSeconds": 99, "maxLines": 0, "windowsShortcuts": false } }""");
        var store = new SettingsStore(path);
        store.Load();

        var p = store.Current.PresentMode;
        Assert.Equal(PresentModeSettings.Top, p.Position);
        Assert.Equal(PresentModeSettings.Medium, p.Size);
        Assert.Equal(PresentModeSettings.MaxIdleSeconds, p.IdleSeconds);
        Assert.Equal(PresentModeSettings.MinLines, p.MaxLines);
        Assert.False(p.WindowsShortcuts);
        Assert.True(p.Outcome);
        // Fresh defaults: no on/off switch is ever saved (present mode always starts off).
        var fresh = dir.File("fresh.json");
        new SettingsStore(fresh).Load();
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fresh))!["presentMode"]!.AsObject();
        Assert.False(saved.ContainsKey("enabled"));
        Assert.Equal("bottom", (string?)saved["position"]);
    }

    [Fact]
    public void With_motion_off_an_animation_jumps_to_its_end_but_lasts_as_long_so_fade_callbacks_run_as_before()
    {
        var duration = new System.Windows.Duration(TimeSpan.FromMilliseconds(400));

        var moving = Assert.IsType<System.Windows.Media.Animation.DoubleAnimation>(Motion.To(0, duration, on: true));
        Assert.Equal(0, moving.To);
        Assert.Equal(duration, moving.Duration);

        // Off: at the end value from the first frame, for the same time (Completed: Clear() and the overlay's done).
        var still = Assert.IsType<System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames>(Motion.To(0, duration, on: false));
        Assert.Equal(duration, still.Duration);
        var frame = Assert.IsType<System.Windows.Media.Animation.DiscreteDoubleKeyFrame>(Assert.Single(still.KeyFrames));
        Assert.Equal(0, frame.Value);
        Assert.Equal(TimeSpan.Zero, frame.KeyTime.TimeSpan);

        // The click ring: still at one size for its life, then gone (progress 1 hides its window).
        var ring = Assert.IsType<System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames>(Motion.Hold(ClickRipples.StillProgress, 1, duration));
        Assert.Equal([(ClickRipples.StillProgress, TimeSpan.Zero), (1.0, duration.TimeSpan)],
            ring.KeyFrames.Cast<System.Windows.Media.Animation.DoubleKeyFrame>().Select(f => (f.Value, f.KeyTime.TimeSpan)));
    }

    [Fact]
    public void The_launchers_reduce_motion_setting_turns_motion_off()
    {
        Assert.False(Motion.On(new LauncherSettings { Accessibility = new() { ReduceMotion = true } }));
        Assert.Equal(System.Windows.SystemParameters.ClientAreaAnimation, Motion.On(new LauncherSettings()));
        Assert.Equal(System.Windows.SystemParameters.ClientAreaAnimation, Motion.On(null));
    }
}