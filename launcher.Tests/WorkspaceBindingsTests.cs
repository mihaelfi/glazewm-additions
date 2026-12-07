namespace GlazeLauncher.Tests;

/// <summary>Setting the group workspaces' <c>bind_to_monitor</c> in config.yaml: the generated anchor form and a hand-made
/// config with a number on each workspace (flow and block style, comments, quoting).</summary>
public sealed class WorkspaceBindingsTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>The generated config's shape: an anchor on slot 1, aliases on the rest.</summary>
    private static string Generated() => "workspaces:\n" + string.Join("", Enumerable.Range(1, WorkspaceGroups.MaxGroups)
        .SelectMany(g => (int[])[1, 2, 3, 4, 5, 6, 7, 8, 9, 0], (g, s) => (g, s))
        .Select(w => $"  - name: '{w.g}{w.s}'\n    bind_to_monitor: {(w.s == 1 ? $"&group{w.g}_monitor 0" : $"*group{w.g}_monitor")}\n"));

    /// <summary>A hand-made config: one line per workspace, three groups, comments around them.</summary>
    private const string Flow = """
        general:
          # workspaces: not this one
          focus_follows_cursor: false

        workspaces:
          # Per-screen workspaces: screen 1 = 10-19, screen 2 = 20-29.
          - { name: '11', bind_to_monitor: 0 }
          - { name: '12', bind_to_monitor: 0 } # second
          - { name: '10', bind_to_monitor: 0 }
          # - { name: '13', bind_to_monitor: 7 }
          - { name: '21', bind_to_monitor: 1 }
          - {name: "22", bind_to_monitor: 1}
          - { name: '31', bind_to_monitor: 2, keep_alive: true }

        window_rules:
          - commands: ['ignore']
            match:
              - window_process: { equals: 'zebar' }
        """;

    [Fact]
    public void The_generated_anchors_get_their_monitors_and_the_aliases_stay()
    {
        var result = WorkspaceBindings.Apply(Generated(), [2, 0, 1], 2);

        Assert.Null(result.Problem);
        Assert.Equal(WorkspaceBindings.Form.Anchors, result.Form);
        var expected = Generated().Replace("&group1_monitor 0", "&group1_monitor 2").Replace("&group3_monitor 0", "&group3_monitor 1")
            .Replace("&group4_monitor 0", "&group4_monitor 2").Replace("&group5_monitor 0", "&group5_monitor 2")
            .Replace("&group6_monitor 0", "&group6_monitor 2");
        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public void Numbers_on_each_workspace_are_set_by_group_and_nothing_else_changes()
    {
        var result = WorkspaceBindings.Apply(Flow, [1, 2], 1); // two monitors: group 3 goes to the primary

        Assert.Null(result.Problem);
        Assert.Equal(WorkspaceBindings.Form.Entries, result.Form);
        var expected = Flow
            .Replace("'11', bind_to_monitor: 0", "'11', bind_to_monitor: 1").Replace("'12', bind_to_monitor: 0", "'12', bind_to_monitor: 1")
            .Replace("'10', bind_to_monitor: 0", "'10', bind_to_monitor: 1").Replace("'21', bind_to_monitor: 1", "'21', bind_to_monitor: 2")
            .Replace("\"22\", bind_to_monitor: 1", "\"22\", bind_to_monitor: 2").Replace("'31', bind_to_monitor: 2", "'31', bind_to_monitor: 1");
        Assert.Equal(expected, result.Text);
        Assert.Contains("# - { name: '13', bind_to_monitor: 7 }", result.Text); // a commented-out entry stays
    }

    [Fact]
    public void Block_entries_with_comments_quoting_and_crlf_are_set()
    {
        var config = string.Join("\r\n",
            "workspaces:",
            "  - name: \"11\"",
            "    display_name: 'Mail # inbox'",
            "    bind_to_monitor: 0   # left screen",
            "  - name: 21 # unquoted",
            "    bind_to_monitor: 0",
            "  - bind_to_monitor: 5",
            "    name: '22'",
            "  - name: '7'",
            "    bind_to_monitor: 4",
            "  - name: 'it''s 23'",
            "    bind_to_monitor: 4",
            "keybindings: []",
            "");

        var result = WorkspaceBindings.Apply(config, [3, 1], 3);

        Assert.Null(result.Problem);
        Assert.Equal(string.Join("\r\n",
            "workspaces:",
            "  - name: \"11\"",
            "    display_name: 'Mail # inbox'",
            "    bind_to_monitor: 3   # left screen",
            "  - name: 21 # unquoted",
            "    bind_to_monitor: 1",
            "  - bind_to_monitor: 1",
            "    name: '22'",
            "  - name: '7'",
            "    bind_to_monitor: 4", // not a group workspace
            "  - name: 'it''s 23'",
            "    bind_to_monitor: 4",
            "keybindings: []",
            ""), result.Text);
    }

    [Fact]
    public void Anchors_on_hand_made_entries_are_set_and_their_aliases_follow()
    {
        const string config = """
            workspaces:
              - { name: '11', bind_to_monitor: &left 0 }
              - { name: '12', bind_to_monitor: *left }
              - { name: '21', bind_to_monitor: &group2_monitor 0 }
              - { name: '22', bind_to_monitor: *group2_monitor }
            """;

        var result = WorkspaceBindings.Apply(config, [1, 0], 1);

        Assert.Null(result.Problem);
        Assert.Equal(config.Replace("&left 0", "&left 1"), result.Text); // 21 → monitor 0 already
    }

    [Fact]
    public void An_alias_shared_across_groups_is_refused()
    {
        const string config = """
            workspaces:
              - { name: '11', bind_to_monitor: &main 0 }
              - { name: '21', bind_to_monitor: 1 }
              - { name: '31', bind_to_monitor: *main }
            """;

        var result = WorkspaceBindings.Apply(config, [0, 1, 2], 0);

        Assert.Null(result.Text);
        Assert.Contains("'31'", result.Problem);
        Assert.Contains("*main", result.Problem);
    }

    [Theory]
    [InlineData("workspaces:\n  - name: '1'\n  - name: '2'\n")] // GlazeWM's own default config
    [InlineData("workspaces:\n  - name: '11'\n  - name: '21'\n")] // group names, but no bind_to_monitor
    [InlineData("general:\n  x: 1\n")]
    [InlineData("workspaces: [{ name: '11', bind_to_monitor: 0 }]\n")]
    public void A_config_with_nothing_to_set_is_a_problem_that_says_what_to_do(string config)
    {
        var result = WorkspaceBindings.Apply(config, [0], 0);

        Assert.Null(result.Text);
        Assert.StartsWith("GlazeWM config: ", result.Problem);
        Assert.Contains("bind_to_monitor: 0", result.Problem);
    }

    [Theory]
    [InlineData("a: 1 # c", 5)]
    [InlineData("a: '1 # c'", 10)]
    [InlineData("a: \"x\\\" # y\" # z", 13)]
    [InlineData("a: b#c", 6)]
    [InlineData("# all", 0)]
    public void Comments_start_only_outside_quotes_after_a_space(string line, int start) =>
        Assert.Equal(start, WorkspaceBindings.CommentStart(line));

    private WorkspaceManager Manager(string config, List<string> sent) => new(new GlazeClient
    {
        SendOverride = message =>
        {
            lock (sent) sent.Add(message);
            return Task.FromResult(default(System.Text.Json.JsonElement));
        },
    }, () => config, _dir.File("merges.json"));

    [Fact]
    public async Task A_hand_made_config_is_saved_once_then_its_numbers_are_set_and_reloaded()
    {
        var config = _dir.File("config.yaml");
        File.WriteAllText(config, Flow);
        var sent = new List<string>();
        var manager = Manager(config, sent);

        Assert.True(await manager.WriteBindings([2, 0, 1], 2));
        Assert.Contains("{ name: '11', bind_to_monitor: 2 }", File.ReadAllText(config));
        Assert.Contains("{ name: '31', bind_to_monitor: 1, keep_alive: true }", File.ReadAllText(config));
        var backup = Assert.Single(Directory.GetFiles(_dir.Path, "config.yaml.before-workspace-bindings-*"));
        Assert.Equal(Flow, File.ReadAllText(backup));
        Assert.Equal(["command wm-reload-config"], sent);

        Assert.False(await manager.WriteBindings([2, 0, 1], 2)); // already right: no write, no reload
        Assert.True(await manager.WriteBindings([0, 1, 2], 0));
        Assert.Single(Directory.GetFiles(_dir.Path, "config.yaml.before-workspace-bindings-*")); // still the first copy
        Assert.Contains("{ name: '11', bind_to_monitor: 0 }", File.ReadAllText(config));
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task A_config_problem_is_logged_once_and_nothing_is_written()
    {
        var alias = "shared" + Guid.NewGuid().ToString("N");
        var text = $"workspaces:\n  - {{ name: '11', bind_to_monitor: &{alias} 0 }}\n  - {{ name: '21', bind_to_monitor: *{alias} }}\n";
        var config = _dir.File("config.yaml");
        File.WriteAllText(config, text);
        var sent = new List<string>();
        var manager = Manager(config, sent);

        for (int i = 0; i < 3; i++) Assert.False(await manager.WriteBindings([0, 1], 0));

        Assert.Equal(text, File.ReadAllText(config));
        Assert.Empty(sent);
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.before-workspace-bindings-*"));
        var log = File.ReadAllLines(Paths.File("launcher.log"));
        Assert.Single(log, line => line.Contains("ERROR") && line.Contains("*" + alias));
    }
}
