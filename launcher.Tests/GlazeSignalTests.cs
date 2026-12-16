using System.Text;

namespace GlazeLauncher.Tests;

/// <summary>Opening through GlazeWM: the binding-mode signal (GlazeClient, the glazeSignalMode setting) and --ensure.</summary>
public sealed class GlazeSignalTests : IDisposable
{
    private const string Mode = "glazelauncher-open";
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>The modes a message raises through <see cref="GlazeClient.BindingModesChanged"/>, or null if it raises nothing.</summary>
    private static IReadOnlyList<string>? Dispatched(string message)
    {
        var client = new GlazeClient();
        IReadOnlyList<string>? raised = null;
        client.BindingModesChanged += modes => raised = modes;
        try { client.Dispatch(Encoding.UTF8.GetBytes(message)); }
        catch (System.Text.Json.JsonException) { }
        return raised;
    }

    private static bool Signals(string message, string? mode = Mode) =>
        Dispatched(message) is { } modes && GlazeClient.IsSignal(modes, mode);

    [Fact]
    public void Mode_turned_on_is_a_signal()
    {
        const string message = """
            {"messageType":"event_subscription","data":{"eventType":"binding_modes_changed","newBindingModes":[{"name":"glazelauncher-open","displayName":null,"keybindings":[]}]},"error":null,"subscriptionId":"x","success":true}
            """;

        Assert.Equal([Mode], Dispatched(message));
        Assert.True(Signals(message));
    }

    [Fact]
    public void Mode_turned_off_is_not_a_signal()
    {
        const string message = """
            {"messageType":"event_subscription","data":{"eventType":"binding_modes_changed","newBindingModes":[]},"error":null,"subscriptionId":"x","success":true}
            """;

        Assert.Empty(Dispatched(message)!);
        Assert.False(Signals(message));
    }

    [Theory]
    [InlineData("""{"messageType":"event_subscription","data":{"eventType":"binding_modes_changed","newBindingModes":[{"name":"resize"}]}}""")]
    [InlineData("""{"messageType":"client_response","clientMessage":"sub --events binding_modes_changed","data":{"subscriptionId":"x"},"success":true}""")]
    [InlineData("""{"messageType":"event_subscription","data":{"eventType":"focus_changed","newBindingModes":[{"name":"glazelauncher-open"}]}}""")]
    [InlineData("not json")]
    public void Other_messages_are_not_signals(string message)
    {
        Assert.False(Signals(message));
    }

    [Theory]
    [InlineData("GlazeLauncher-Open", true)]
    [InlineData(" glazelauncher-open ", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    [InlineData("other", false)]
    public void The_setting_names_the_mode_and_empty_turns_it_off(string? setting, bool expected)
    {
        Assert.Equal(expected, GlazeClient.IsSignal([Mode], setting));
    }

    [Fact]
    public void Several_active_modes_still_signal()
    {
        Assert.True(GlazeClient.IsSignal(["resize", Mode], Mode));
    }

    private static readonly DateTime T0 = new(2026, 12, 8, 13, 11, 34, DateTimeKind.Utc);
    private static readonly TimeSpan HalfSecondDelay = SignalGate.RepeatDelay(1); // the default KeyboardDelay

    /// <summary>Plays signals (ms after <see cref="T0"/>) through a gate against a launcher that shows and hides as told;
    /// returns whether it ends visible and what each signal did.</summary>
    private static (bool Visible, List<SignalGate.Decision> Decisions) Play(SignalGate gate, params int[] signalsMs)
    {
        bool visible = false;
        var decisions = new List<SignalGate.Decision>();
        foreach (int ms in signalsMs)
        {
            var decision = gate.OnSignal(T0.AddMilliseconds(ms), visible);
            if (decision == SignalGate.Decision.Show) visible = true;
            else if (decision == SignalGate.Decision.Hide) visible = false;
            decisions.Add(decision);
        }
        return (visible, decisions);
    }

    [Fact]
    public void Two_signals_for_one_press_open_the_launcher_and_leave_it_open()
    {
        // 2026-12-08 13:11:34.660 and .670: the launcher showed and hid again at once.
        var (visible, decisions) = Play(new SignalGate(() => HalfSecondDelay), 0, 10);

        Assert.True(visible);
        Assert.Equal([SignalGate.Decision.Show, SignalGate.Decision.Ignore], decisions);
    }

    [Fact]
    public void A_held_key_repeating_does_not_flap()
    {
        // The first auto-repeat after the 500 ms repeat delay (2026-12-07 22:06:41), then repeats bunched by GlazeWM.
        var (visible, decisions) = Play(new SignalGate(() => HalfSecondDelay),
            0, 505, 677, 870, 873, 886, 893, 898, 926, 932, 946);

        Assert.True(visible);
        Assert.Equal(SignalGate.Decision.Show, decisions[0]);
        Assert.All(decisions.Skip(1), d => Assert.Equal(SignalGate.Decision.Ignore, d));
    }

    [Fact]
    public void A_burst_of_bunched_signals_leaves_the_launcher_open()
    {
        // 2026-12-08 13:26:11.243 onwards: ten signals in 0.37 s; the launcher flapped and ended hidden.
        var (visible, _) = Play(new SignalGate(() => HalfSecondDelay), 0, 36, 137, 211, 254, 263, 298, 336, 361, 367);

        Assert.True(visible);
    }

    [Fact]
    public void A_deliberate_second_press_closes_the_launcher()
    {
        var gate = new SignalGate(() => HalfSecondDelay);
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(T0, visible: false));

        // The user let go (the key-up reached the open launcher) and pressed again.
        gate.KeyReleased(T0.AddMilliseconds(180));
        Assert.Equal(SignalGate.Decision.Hide, gate.OnSignal(T0.AddMilliseconds(400), visible: true));

        // And a press after a pause longer than any repeat closes it too, with no key-up seen.
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(T0.AddSeconds(2), visible: false));
        Assert.Equal(SignalGate.Decision.Hide, gate.OnSignal(T0.AddSeconds(3), visible: true));
    }

    [Fact]
    public void A_key_up_does_not_make_a_signal_within_the_settle_time_close_it()
    {
        var gate = new SignalGate(() => HalfSecondDelay);
        gate.OnSignal(T0, visible: false);
        gate.KeyReleased(T0.AddMilliseconds(20));

        Assert.Equal(SignalGate.Decision.Ignore, gate.OnSignal(T0.AddMilliseconds(40), visible: true));
    }

    [Fact]
    public void A_doubled_signal_does_not_reopen_the_launcher_it_closed()
    {
        var gate = new SignalGate(() => HalfSecondDelay);
        gate.OnSignal(T0, visible: false);
        gate.KeyReleased(T0.AddMilliseconds(200));

        Assert.Equal(SignalGate.Decision.Hide, gate.OnSignal(T0.AddSeconds(1), visible: true));
        Assert.Equal(SignalGate.Decision.Ignore, gate.OnSignal(T0.AddMilliseconds(1010), visible: false));
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(T0.AddSeconds(2), visible: false));
    }

    [Fact]
    public void A_key_held_while_closing_does_not_reopen_the_launcher()
    {
        // Opened, let go, then Alt+Space held to close: the repeats after the 500 ms delay keep it closed.
        var gate = new SignalGate(() => HalfSecondDelay);
        gate.OnSignal(T0, visible: false);
        gate.KeyReleased(T0.AddMilliseconds(200));
        Assert.Equal(SignalGate.Decision.Hide, gate.OnSignal(T0.AddSeconds(1), visible: true));

        var (_, decisions) = Play(gate, 1505, 1538, 1571, 1604);
        Assert.All(decisions, d => Assert.Equal(SignalGate.Decision.Ignore, d));
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(T0.AddSeconds(3), visible: false));
    }

    // 2026-12-14 11:56:29.743: the show took 2195 ms on the UI thread; the next signal was handled 49 ms after the window
    // appeared and closed it, and a third reopened it.
    private static readonly DateTime SlowShow = new(2026, 12, 14, 11, 56, 29, 743, DateTimeKind.Utc);

    [Theory]
    [InlineData(1000)] // arrived while the show was still in progress
    [InlineData(2244)] // arrived 49 ms after the window appeared
    public void A_press_during_or_just_after_a_slow_show_leaves_the_launcher_open(int secondMs)
    {
        var gate = new SignalGate(() => HalfSecondDelay);
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(SlowShow, visible: false));
        gate.Changed(SlowShow.AddMilliseconds(2195));

        Assert.Equal(SignalGate.Decision.Ignore, gate.OnSignal(SlowShow.AddMilliseconds(secondMs), visible: true));
        Assert.Equal(SignalGate.Decision.Ignore, gate.OnSignal(SlowShow.AddMilliseconds(2650), visible: true));
    }

    [Fact]
    public void A_deliberate_press_after_a_slow_show_was_visible_closes_it()
    {
        var gate = new SignalGate(() => HalfSecondDelay);
        gate.OnSignal(SlowShow, visible: false);
        gate.Changed(SlowShow.AddMilliseconds(2195));

        gate.KeyReleased(SlowShow.AddMilliseconds(2300));
        Assert.Equal(SignalGate.Decision.Hide, gate.OnSignal(SlowShow.AddMilliseconds(2195 + 300), visible: true));
    }

    [Fact]
    public void Signals_bunched_during_a_slow_show_leave_the_launcher_open()
    {
        // 2026-12-14 17:03:04.593: a 907 ms show; six signals 44 ms apart that GlazeWM delivered while it was in progress
        // (they were handled 466 ms after the window appeared, so they had waited in the queue).
        var gate = new SignalGate(() => HalfSecondDelay);
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(T0, visible: false));
        gate.Changed(T0.AddMilliseconds(907));

        foreach (int ms in new[] { 800, 811, 824, 830, 837, 844 })
            Assert.Equal(SignalGate.Decision.Ignore, gate.OnSignal(T0.AddMilliseconds(ms), visible: true));
    }

    [Fact]
    public void A_signal_arriving_while_a_hide_was_in_progress_does_not_reopen()
    {
        var gate = new SignalGate(() => HalfSecondDelay);
        gate.OnSignal(T0, visible: false);
        gate.KeyReleased(T0.AddMilliseconds(200));
        Assert.Equal(SignalGate.Decision.Hide, gate.OnSignal(T0.AddSeconds(1), visible: true));
        gate.Changed(T0.AddMilliseconds(1900));

        Assert.Equal(SignalGate.Decision.Ignore, gate.OnSignal(T0.AddMilliseconds(1700), visible: false));
        Assert.Equal(SignalGate.Decision.Show, gate.OnSignal(T0.AddSeconds(4), visible: false));
    }

    [Fact]
    public void A_slow_open_says_which_step_took_the_time()
    {
        var steps = new[] { ("front", 0L), ("refresh", 41L), ("show", 2140L), ("render", 12L) };

        Assert.Equal("show: 2195 ms (refresh 41, show 2140, render 12; UI thread CPU 40 ms, 1234 page faults)",
            ShowTiming.Describe("show", 2195, steps, 40, 1234, 0));
        Assert.Equal("hide: 120 ms (UI thread CPU 3 ms, 0 page faults, 1 full GC)", ShowTiming.Describe("hide", 120, [], 3, 0, 1));
    }

    [Theory]
    [InlineData(0, 250)]
    [InlineData(1, 500)]
    [InlineData(3, 1000)]
    [InlineData(9, 1000)]
    public void The_repeat_delay_follows_the_keyboard_setting(int setting, int ms)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(ms), SignalGate.RepeatDelay(setting));
    }

    [Fact]
    public void The_setting_defaults_to_glazelauncher_open_and_is_saved()
    {
        Assert.Equal(Mode, new LauncherSettings().GlazeSignalMode);

        var store = TestData.Settings(_dir);
        Assert.Contains("\"glazeSignalMode\": \"glazelauncher-open\"", File.ReadAllText(store.FilePath));

        Assert.True(store.Update(s => s.GlazeSignalMode = ""));
        Assert.Equal("", TestData.Settings(_dir).Current.GlazeSignalMode);
    }

    [Theory]
    [InlineData("""{ "glazeSignalMode": "  my-mode " }""", "my-mode")]
    [InlineData("""{ "glazeSignalMode": null }""", Mode)]
    [InlineData("""{ "glazeSignalMode": "" }""", "")]
    [InlineData("""{ }""", Mode)]
    public void The_setting_is_trimmed_and_null_means_the_default(string json, string expected)
    {
        Assert.Equal(expected, TestData.Settings(_dir, json).Current.GlazeSignalMode);
    }

    [Theory]
    [InlineData(new[] { "--ensure" }, "ensure")]
    [InlineData(new[] { "--detached", "--ensure" }, "ensure")]
    [InlineData(new[] { "--show" }, "show")]
    [InlineData(new[] { "--keys" }, "keys")]
    [InlineData(new[] { "--detached" }, null)]
    public void Ensure_is_a_command_line_option(string[] args, string? expected)
    {
        Assert.Equal(expected, App.ParseCommand(args));
    }

    [Theory]
    [InlineData("ensure", null)]
    [InlineData(null, "toggle")]
    [InlineData("show", "show")]
    [InlineData("toggle", "toggle")]
    [InlineData("quit", "quit")]
    [InlineData("keys", "keys")]
    public void A_second_start_with_ensure_leaves_the_running_launcher_alone(string? command, string? forwarded)
    {
        Assert.Equal(forwarded, App.ForwardedCommand(command));
        Assert.Equal((forwarded, 0), App.AlreadyRunning(command, supervised: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("show")]
    [InlineData("ensure")]
    public void A_supervised_start_that_finds_another_launcher_forwards_nothing_and_says_so(string? command)
    {
        // The supervisor's start must not toggle a launcher that --ensure started meanwhile, and its exit must not
        // look like a Quit (0), or the supervisor would end.
        Assert.Equal((null, App.ExitAnotherInstance), App.AlreadyRunning(command, supervised: true));
        Assert.NotEqual(0, App.ExitAnotherInstance);
    }

    [Theory]
    [InlineData(new[] { "--detached", "--supervised", "--restarted" }, "stopped unexpectedly")]
    [InlineData(new[] { "--detached", "--supervised", "--restarted=hung" }, "stopped responding")]
    [InlineData(new[] { "--detached", "--supervised" }, null)]
    [InlineData(new[] { "--detached", "--supervised", "--show" }, null)]
    [InlineData(new[] { "--detached", "--restart" }, null)]
    public void Only_a_supervisor_restart_tells_the_user(string[] args, string? why)
    {
        var notice = App.RestartNotice(args);
        if (why is null) { Assert.Null(notice); return; }
        Assert.Equal("GlazeLauncher restarted", notice!.Value.Title);
        Assert.Contains(why, notice.Value.Text);
        Assert.True(notice.Value.Text.Length <= 255, "a tray notification holds 255 characters");
        // The flag is no command: the restarted launcher stays hidden.
        Assert.Null(App.ParseCommand(args));
    }
}
