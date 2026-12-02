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
}
