using System.Text.Json;

namespace GlazeLauncher.Tests;

/// <summary>The workspace sync's config.yaml handling and its monitor-count wait, against a fake GlazeWM.</summary>
public sealed class WorkspaceSyncTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly List<string> _sent = [];

    public WorkspaceSyncTests() => WorkspaceGroups.LeftToRight = false;

    public void Dispose() => _dir.Dispose();

    private static readonly string Anchors = string.Join("\n", Enumerable.Range(1, WorkspaceGroups.MaxGroups)
        .Select(g => $"  - name: \"{g}1\"\n    bind_to_monitor: &group{g}_monitor 1")) + "\n";

    private const string OneMonitor = """
        {"monitors":[{"x":0,"y":0,"width":1920,"height":1080,"scaleFactor":1,"hasFocus":true,"children":[
          {"type":"workspace","id":"w11","name":"11","displayName":null,"isDisplayed":true,"hasFocus":true,"children":[]}]}]}
        """;

    private GlazeClient Glaze(Func<string, int, JsonElement> answer)
    {
        int calls = 0;
        return new GlazeClient
        {
            SendOverride = message =>
            {
                lock (_sent) _sent.Add(message);
                return Task.FromResult(answer(message, Interlocked.Increment(ref calls)));
            },
        };
    }

    private int Reloads { get { lock (_sent) return _sent.Count(m => m == "command wm-reload-config"); } }

    private WorkspaceManager Manager(GlazeClient glaze, string config) =>
        new(glaze, () => config, _dir.File("merges.json")) { SettleRetryDelay = TimeSpan.FromMilliseconds(1) };

    [Fact]
    public async Task A_reload_glazewm_doesnt_answer_keeps_the_new_config_and_is_sent_again()
    {
        var config = _dir.File("config.yaml");
        File.WriteAllText(config, Anchors);
        int reloads = 0;
        var manager = Manager(Glaze((message, _) =>
            message == "command wm-reload-config" && ++reloads == 1 ? throw new TimeoutException() : default), config);

        await Assert.ThrowsAsync<TimeoutException>(() => manager.WriteBindings([0], 0));
        Assert.Contains("&group1_monitor 0", File.ReadAllText(config)); // not put back

        Assert.True(await manager.WriteBindings([0], 0)); // the file is right already; the reload goes again
        Assert.Equal(2, Reloads);
        Assert.False(await manager.WriteBindings([0], 0)); // nothing pending any more
        Assert.Equal(2, Reloads);
    }

    [Fact]
    public async Task A_reload_glazewm_refuses_puts_the_previous_config_back()
    {
        var config = _dir.File("config.yaml");
        File.WriteAllText(config, Anchors);
        int reloads = 0;
        var manager = Manager(Glaze((message, _) =>
            message == "command wm-reload-config" && ++reloads == 1 ? throw new GlazeException("invalid config") : default), config);

        Assert.False(await manager.WriteBindings([0], 0));

        Assert.Equal(Anchors, File.ReadAllText(config));
        Assert.Equal(2, Reloads); // the refused one, and the reload of the old file
    }

    [Fact]
    public async Task The_sync_writes_the_config_GlazeWM_reads()
    {
        var config = _dir.File("custom.yaml");
        File.WriteAllText(config, Anchors);
        var before = Environment.GetEnvironmentVariable("GLAZEWM_CONFIG_PATH");
        Environment.SetEnvironmentVariable("GLAZEWM_CONFIG_PATH", config);
        try
        {
            var manager = new WorkspaceManager(Glaze((_, _) => default), memoryPath: _dir.File("merges.json"));
            Assert.True(await manager.WriteBindings([0], 0));
            Assert.Contains("&group1_monitor 0", File.ReadAllText(config));
        }
        finally { Environment.SetEnvironmentVariable("GLAZEWM_CONFIG_PATH", before); }
    }

    [Fact]
    public async Task Ctrl_Alt_R_syncs_even_when_Windows_counts_other_monitors()
    {
        var config = _dir.File("config.yaml");
        File.WriteAllText(config, Anchors);
        var monitors = JsonDocument.Parse(OneMonitor).RootElement.Clone();
        var manager = new WorkspaceManager(Glaze((message, _) => message == "query monitors" ? monitors : default), () => config,
            _dir.File("merges.json"))
        {
            WindowsMonitorCount = () => 2, // a virtual display Windows counts and GlazeWM doesn't
            SettleRetryDelay = TimeSpan.FromMilliseconds(1),
        };

        await manager.SyncNow();

        lock (_sent) Assert.Contains("command wm-redraw", _sent);
        Assert.Contains("&group1_monitor 0", File.ReadAllText(config));
    }
}
