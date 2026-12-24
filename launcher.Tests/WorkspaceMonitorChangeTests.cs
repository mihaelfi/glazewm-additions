using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlazeLauncher.Tests;

/// <summary>A monitor connecting, against a fake that follows GlazeWM 3.10.1's rules for monitors and workspaces.</summary>
public sealed class WorkspaceMonitorChangeTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _config;

    public WorkspaceMonitorChangeTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _config = _dir.File("config.yaml");
        File.WriteAllText(_config, "workspaces:\n" + string.Join("", Enumerable.Range(1, WorkspaceGroups.MaxGroups)
            .SelectMany(g => "1234567890", (g, s) => $"  - name: '{g}{s}'\n    bind_to_monitor: {(s == '1' ? $"&group{g}_monitor 0" : $"*group{g}_monitor")}\n")));
    }

    public void Dispose() => _dir.Dispose();

    private WorkspaceManager Manager(FakeGlazeWm wm) => new(wm.Client(), () => _config, _dir.File("merges.json"))
    {
        WindowsMonitorCount = () => wm.Monitors.Count,
        SettleRetryDelay = TimeSpan.FromMilliseconds(1),
    };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void Groups_without_a_monitor_never_share_an_index_or_use_a_connected_one(int monitors)
    {
        var text = WorkspaceBindings.Apply(File.ReadAllText(_config), Enumerable.Range(0, monitors).Reverse().ToList()).Text!;
        var indexes = Regex.Matches(text, @"&group\d_monitor (\d)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.Equal(WorkspaceGroups.MaxGroups, indexes.Distinct().Count());
        Assert.All(indexes.Skip(monitors), index => Assert.True(index >= monitors));
    }

    [Fact]
    public void All_groups_on_one_index_is_what_broke_GlazeWM()
    {
        var wm = new FakeGlazeWm(_config, [0], ["11", "12"]);
        Assert.Equal("No workspace config available to activate workspace.", wm.Connect(-2560));
        Assert.Empty(wm.On(0));
    }

    [Theory]
    [InlineData(-2560)]
    [InlineData(2560)]
    public async Task A_second_monitor_gets_its_own_workspace_and_the_first_keeps_its(int x)
    {
        var wm = new FakeGlazeWm(_config, [0], ["11", "12", "13", "14", "15"]);
        var manager = Manager(wm);
        await manager.SyncNow(); // as on one monitor

        Assert.Null(wm.Connect(x));
        await manager.SyncNow();

        Assert.Equal(["11", "12", "13", "14", "15"], wm.On(0));
        Assert.Equal(["21"], wm.On(x));
        Assert.Equal("11", wm.Focused);
    }

    [Theory]
    [InlineData(-2560)]
    [InlineData(0)]
    [InlineData(5120)]
    public async Task A_third_monitor_anywhere_leaves_every_workspace_on_its_group(int x)
    {
        // Between, left or right of the other two; the primary stays at 0 unless the new one takes it.
        var wm = new FakeGlazeWm(_config, x == 0 ? [-2560, 2560] : [0, 2560], ["11", "12", "13"]);
        var manager = Manager(wm);
        await manager.SyncNow();
        Assert.Null(wm.Connect(x));
        await manager.SyncNow();

        Assert.All(wm.Monitors, m => Assert.NotEmpty(m.Workspaces));
        var groups = wm.Monitors.Select(m => Assert.Single(m.Workspaces.Select(w => w.Name[0]).Distinct())).ToList();
        Assert.Equal(3, groups.Distinct().Count());
        Assert.Equal('1', groups[wm.Monitors.FindIndex(m => m.X == 0)]);
        Assert.Equal(["11", "12", "13"], wm.WithWindows());
    }

    [Fact]
    public async Task A_monitor_left_without_a_workspace_is_repaired()
    {
        // The state after GlazeWM's error, once its empty workspaces are gone.
        var wm = new FakeGlazeWm(_config, [-2560, 0], ["11", "12", "13", "14", "15"], on: 0);
        await Manager(wm).SyncNow();

        Assert.Equal(["11", "12", "13", "14", "15"], wm.On(0));
        Assert.Equal(["21"], wm.On(-2560));
        Assert.Equal("11", wm.Shown(0));
        Assert.Equal("11", wm.Focused);
    }

    [Fact]
    public async Task All_sixty_workspaces_open_after_the_error_are_cleaned_up()
    {
        var wm = new FakeGlazeWm(_config, [0], ["11", "12", "13"]);
        Assert.NotNull(wm.Connect(-2560));
        Assert.Equal(60, wm.On(-2560).Count);

        await Manager(wm).SyncNow();

        Assert.Equal(["11", "12", "13"], wm.WithWindows());
        Assert.Equal("11", wm.Shown(0));
        Assert.All(wm.On(0), name => Assert.StartsWith("1", name));
        Assert.All(wm.On(-2560), name => Assert.StartsWith("2", name));
    }

    [Fact]
    public async Task Emptied_workspaces_go_without_opening_removed_ones_again()
    {
        var wm = new FakeGlazeWm(_config, [0], ["11", "12", "21", "22", "31"]);
        await Manager(wm).SyncNow();

        Assert.Equal(["11", "12"], wm.On(0)); // 21, 22 and 31 went into 12 and 11
        Assert.Equal(5, wm.Windows);
        Assert.Equal("11", wm.Focused);
    }

    /// <summary>GlazeWM 3.10.1's monitor and workspace rules (move_bounded_workspaces_to_new_monitor, activate_workspace,
    /// focus_workspace, move_workspace_in_direction), without layouts. One window on each starting workspace.</summary>
    private sealed class FakeGlazeWm
    {
        internal sealed class Workspace(string name)
        {
            public string Name = name;
            public readonly List<string> Windows = [];
        }

        internal sealed class Monitor(int x)
        {
            public readonly int X = x;
            public readonly List<Workspace> Workspaces = [];
            public Workspace? Shown;
        }

        private readonly string _configPath;
        private List<(string Name, int Index)> _bindings = [];
        private Workspace _focused;

        public List<Monitor> Monitors { get; }

        public FakeGlazeWm(string configPath, int[] monitors, string[] workspaces, int on = 0)
        {
            _configPath = configPath;
            Reload();
            Monitors = monitors.Select(x => new Monitor(x)).ToList();
            foreach (var name in workspaces)
                Monitors[on].Workspaces.Add(new Workspace(name) { Windows = { "win-" + name } });
            _focused = Monitors[on].Shown = Monitors[on].Workspaces[0];
        }

        public string Focused => _focused.Name;
        public int Windows => All.Sum(w => w.Windows.Count);
        public List<string> On(int x) => Monitors.Single(m => m.X == x).Workspaces.Select(w => w.Name).ToList();
        public string? Shown(int x) => Monitors.Single(m => m.X == x).Shown?.Name;
        public List<string> WithWindows() => All.Where(w => w.Windows.Count > 0).Select(w => w.Name).Order().ToList();

        private IEnumerable<Workspace> All => Monitors.SelectMany(m => m.Workspaces);
        private Monitor MonitorOf(Workspace workspace) => Monitors.Single(m => m.Workspaces.Contains(workspace));

        public GlazeClient Client() => new()
        {
            SendOverride = message => Task.FromResult(message == "query monitors" ? Tree() : Run(message)),
        };

        /// <summary>A monitor connects. Returns GlazeWM's error, if any (what it did until then stays).</summary>
        public string? Connect(int x)
        {
            var added = new Monitor(x);
            Monitors.Add(added);
            Monitors.Sort((a, b) => a.X.CompareTo(b.X));
            try
            {
                foreach (var (name, index) in _bindings.Where(b => b.Index == Monitors.IndexOf(added)).ToList())
                    if (All.FirstOrDefault(w => w.Name == name) is { } workspace) Move(workspace, added);
                if (added.Workspaces.Count == 0) Activate(null, added);
                return null;
            }
            catch (GlazeException e) { return e.Message; }
        }

        private void Move(Workspace workspace, Monitor to)
        {
            var from = MonitorOf(workspace);
            if (from == to) return;
            from.Workspaces.Remove(workspace);
            if (from.Shown == workspace) from.Shown = from.Workspaces.FirstOrDefault();
            to.Workspaces.Add(workspace);
            if (to.Shown is null || _focused == workspace) to.Shown = workspace;
            if (from.Workspaces.Count == 0) Activate(null, from);
            Sort(to);
        }

        private Workspace Activate(string? name, Monitor? on)
        {
            var free = _bindings.Where(b => All.All(w => w.Name != b.Name)).ToList();
            var pick = name is not null ? free.Where(b => b.Name == name).ToList()
                : free.Where(b => on is not null && b.Index == Monitors.IndexOf(on)).Concat(free).ToList();
            if (pick.Count == 0) throw new GlazeException("No workspace config available to activate workspace.");
            on ??= pick[0].Index < Monitors.Count ? Monitors[pick[0].Index] : MonitorOf(_focused);
            var workspace = new Workspace(pick[0].Name);
            on.Workspaces.Add(workspace);
            on.Shown ??= workspace;
            Sort(on);
            return workspace;
        }

        private void Sort(Monitor monitor) =>
            monitor.Workspaces.Sort((a, b) => Order(a).CompareTo(Order(b)));

        private int Order(Workspace workspace) => _bindings.FindIndex(b => b.Name == workspace.Name);

        private void DropOneEmpty(IEnumerable<Monitor> monitors)
        {
            foreach (var monitor in monitors)
                if (monitor.Workspaces.FirstOrDefault(w => w.Windows.Count == 0 && w != monitor.Shown) is { } empty)
                {
                    monitor.Workspaces.Remove(empty);
                    return;
                }
        }

        private JsonElement Run(string message)
        {
            var match = Regex.Match(message, @"^command (?:--id (\S+) )?(.+)$");
            string id = match.Groups[1].Value, command = match.Groups[2].Value;
            var args = command.Split(' ');
            switch (args[0])
            {
                case "wm-reload-config": Reload(); break;
                case "wm-redraw": break;
                case "focus":
                    var target = All.FirstOrDefault(w => w.Name == args[2]) ?? Activate(args[2], null);
                    _focused = MonitorOf(target).Shown = target;
                    DropOneEmpty(Monitors);
                    break;
                case "move": // a window
                    var to = All.FirstOrDefault(w => w.Name == args[2]) ?? Activate(args[2], null);
                    All.Single(w => w.Windows.Contains(id)).Windows.Remove(id);
                    to.Windows.Add(id);
                    break;
                case "update-workspace-config":
                    All.Single(w => w.Name == args[2]).Name = args[4];
                    break;
                case "move-workspace":
                    var workspace = All.Single(w => "ws-" + w.Name == id);
                    int next = Monitors.IndexOf(MonitorOf(workspace)) + (args[2] == "right" ? 1 : -1);
                    if (next < 0 || next >= Monitors.Count) break;
                    if (Monitors[next].Shown is null) throw new GlazeException("No displayed workspace.");
                    Move(workspace, Monitors[next]);
                    DropOneEmpty([Monitors[next]]);
                    break;
                default: throw new GlazeException("unexpected: " + command);
            }
            return default;
        }

        private void Reload()
        {
            var text = File.ReadAllText(_configPath);
            var indexes = Regex.Matches(text, @"&group(\d)_monitor (\d+)").ToDictionary(m => m.Groups[1].Value[0], m => int.Parse(m.Groups[2].Value));
            _bindings = Regex.Matches(text, @"name: '(\d\d)'").Select(m => (m.Groups[1].Value, indexes[m.Groups[1].Value[0]])).ToList();
        }

        private JsonElement Tree() => JsonSerializer.SerializeToElement(new
        {
            monitors = Monitors.Select(m => new
            {
                x = m.X, y = 0, width = 2560, height = 1440, scaleFactor = 1, hasFocus = m.Workspaces.Contains(_focused),
                children = m.Workspaces.Select(w => new
                {
                    type = "workspace", id = "ws-" + w.Name, name = w.Name, isDisplayed = m.Shown == w, hasFocus = _focused == w,
                    children = w.Windows.Select(id => new { type = "window", id, handle = 0, displayState = "hidden", state = new { type = "minimized" } }),
                }),
            }),
        });
    }
}
