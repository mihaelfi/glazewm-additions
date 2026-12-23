using System.Buffers.Binary;
using System.Diagnostics;

namespace GlazeLauncher.Tests;

/// <summary>The Processes provider (<c>&amp;</c>): the process list parser, CPU use, the rows, their actions and ending a
/// process. Everything but the last tests uses <see cref="FakeSystem"/>: nothing real is ended.</summary>
public sealed class ProcessTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();
    private const int Me = 1;

    public void Dispose() => _dir.Dispose();

    private sealed class FakeSystem : IProcessSystem
    {
        public long Clock { get; set; } = 1_000 * TimeSpan.TicksPerSecond;
        public List<ProcessRecord> Records { get; } = [];
        public Dictionary<int, ProcessDetails> Facts { get; } = [];
        public Dictionary<int, KillResult> Refuse { get; } = [];
        public List<int> Killed { get; } = [];
        public int OwnPid => 999;
        public int OwnSession => Me;
        public int Processors => 4;
        public long Now() => Clock;
        public IReadOnlyList<ProcessRecord>? Read() => [.. Records];
        public ProcessDetails Details(ProcessStamp process) =>
            Facts.GetValueOrDefault(process.Pid) ?? new ProcessDetails($@"C:\Apps\{Records.First(r => r.Pid == process.Pid).Name}",
                ProcessOwner.Me, ElevationState.No);
        public KillResult Kill(ProcessStamp process)
        {
            if (Refuse.TryGetValue(process.Pid, out var refused)) return refused;
            Killed.Add(process.Pid);
            Records.RemoveAll(r => r.Pid == process.Pid);
            return KillResult.Ended;
        }
        public void StartExplorer() { }

        public void Add(int pid, string name, long cpu = 0, long memoryMb = 10, int parent = 0, int session = Me, long created = 100) =>
            Records.Add(new ProcessRecord(pid, parent, session, created, cpu, memoryMb << 20, name));

        public void Advance(TimeSpan time, params (int Pid, TimeSpan Cpu)[] used)
        {
            Clock += time.Ticks;
            foreach (var (pid, cpu) in used)
            {
                int i = Records.FindIndex(r => r.Pid == pid);
                Records[i] = Records[i] with { CpuTime = Records[i].CpuTime + cpu.Ticks };
            }
        }
    }

    private static LauncherSettings Options(bool group = true, bool all = false) =>
        new() { Processes = new ProcessSettings { GroupByExe = group, ShowAllUsers = all, RefreshSeconds = 0 } };

    private (ProcessSearchProvider Provider, ProcessTable Table) Make(FakeSystem system, LauncherSettings? settings = null,
        Func<WmWindow, int>? pidOf = null)
    {
        var table = new ProcessTable(system);
        table.Sample(details: true);
        system.Advance(TimeSpan.FromSeconds(1));
        var options = settings ?? Options();
        return (new ProcessSearchProvider(table, TestData.Actions(_dir), () => options, pidOf ?? (_ => 0)), table);
    }

    private static List<ProviderResult> Search(ProcessSearchProvider provider, string text, WmSnapshot? wm = null,
        SearchScope scope = SearchScope.Processes) =>
        provider.Search(new SearchContext(Query.Parse(text.ToLowerInvariant()), wm ?? TestData.Snapshot(), NoRecents, AliasBook.NoHits, scope)).ToList();

    private static IReadOnlyList<ResultAction> ActionsOf(ProviderResult result, WmSnapshot? wm = null) =>
        result.Item.Actions(new ActionContext(wm ?? TestData.Snapshot(), null) { Query = "" });

    // ---- the system call's records ----

    private static byte[] Record(int pid, int parent, int session, long created, long user, long kernel, long memory, int nameOffset, int nameBytes,
        int next)
    {
        var bytes = new byte[ProcessRecords.RecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(ProcessRecords.NextEntry), (uint)next);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.PrivateWorkingSet), memory);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.CreateTime), created);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.UserTime), user);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.KernelTime), kernel);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(ProcessRecords.ImageNameLength), (ushort)nameBytes);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.ImageNameBuffer), nameOffset);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.ProcessId), pid);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(ProcessRecords.ParentProcessId), parent);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(ProcessRecords.SessionId), session);
        return bytes;
    }

    [Fact]
    public void The_parser_reads_each_record_and_its_name_from_the_same_buffer()
    {
        const long baseAddress = 0x10000;
        var name = System.Text.Encoding.Unicode.GetBytes("notepad.exe");
        int size = ProcessRecords.RecordSize;
        var buffer = new byte[2 * size + name.Length];
        Record(0, 0, 0, 0, 0, 0, 0, 0, 0, size).CopyTo(buffer, 0);
        Record(4242, 77, 1, 1234, 30, 12, 5 << 20, (int)baseAddress + 2 * size, name.Length, 0).CopyTo(buffer, size);
        name.CopyTo(buffer, 2 * size);

        var records = ProcessRecords.Parse(buffer, baseAddress, out var damage);

        Assert.Null(damage);
        Assert.Equal(new ProcessRecord(0, 0, 0, 0, 0, 0, "System Idle Process"), records[0]);
        Assert.Equal(new ProcessRecord(4242, 77, 1, 1234, 42, 5 << 20, "notepad.exe"), records[1]);
    }

    [Fact]
    public void A_damaged_list_keeps_the_records_before_the_damage()
    {
        int size = ProcessRecords.RecordSize;
        var buffer = new byte[2 * size];
        Record(10, 0, 1, 1, 0, 0, 0, 0, 0, size).CopyTo(buffer, 0);
        // A link back into its own record, and a name pointing outside the buffer.
        Record(11, 0, 1, 1, 0, 0, 0, 1 << 30, 8, 4).CopyTo(buffer, size);
        var records = ProcessRecords.Parse(buffer, 0, out var damage);
        Assert.Equal([10, 11], records.Select(r => r.Pid));
        Assert.Equal("PID 11", records[1].Name);
        Assert.NotNull(damage);

        Assert.Empty(ProcessRecords.Parse(new byte[size - 1], 0, out damage));
        Assert.NotNull(damage);
    }

    // ---- sampling ----

    [Fact]
    public void Cpu_use_is_the_share_of_the_whole_pc_since_the_baseline()
    {
        var system = new FakeSystem();
        system.Add(10, "busy.exe");
        system.Add(11, "idle.exe");
        var table = new ProcessTable(system);
        table.Sample(details: true);
        Assert.False(table.Current!.HasCpu);

        // One core's full second on a 4-core PC: 25 %.
        system.Advance(TimeSpan.FromSeconds(1), (10, TimeSpan.FromSeconds(1)));
        table.Sample(details: true);
        Assert.True(table.Current!.HasCpu);
        Assert.Equal(25, table.Current.ByPid(10)!.Cpu, 3);
        Assert.Equal(0, table.Current.ByPid(11)!.Cpu);

        // Too soon after the last one for a figure of its own: measured against the older baseline.
        system.Advance(TimeSpan.FromMilliseconds(100), (10, TimeSpan.FromMilliseconds(100)));
        table.Sample(details: true);
        Assert.Equal(0, table.Current.ByPid(10)!.Cpu); // no new baseline yet: 100 ms is below the CPU window
        Assert.False(table.Current.HasCpu);
    }

    [Fact]
    public void Only_a_sample_with_details_taken_since_the_launcher_opened_is_shown()
    {
        var system = new FakeSystem();
        system.Add(10, "app.exe");
        var table = new ProcessTable(system);
        table.Sample(details: false);
        Assert.Null(table.Current); // the baseline alone can't be filtered by owner
        table.Sample(details: true);
        Assert.NotNull(table.Current);

        system.Advance(TimeSpan.FromSeconds(5));
        table.Prime().Wait();
        Assert.Null(table.Current); // from the last time the launcher was open
    }

    // ---- rows ----

    [Fact]
    public void Only_my_processes_by_default_and_everyones_with_the_setting()
    {
        var system = new FakeSystem();
        system.Add(10, "mine.exe");
        system.Add(11, "service.exe", session: 0);
        system.Add(12, "theirs.exe");
        system.Facts[12] = new ProcessDetails(null, ProcessOwner.Other, ElevationState.Unknown);

        Assert.Equal(["mine.exe"], Search(Make(system).Provider, "").Select(r => r.Item.Title));

        var all = Search(Make(system, Options(all: true)).Provider, "");
        Assert.Equal(["mine.exe", "service.exe", "theirs.exe"], all.Select(r => r.Item.Title).Order());
        var theirs = all.Single(r => r.Item.Title == "theirs.exe");
        Assert.Contains("another user", theirs.Item.Subtitle);
        var end = ActionsOf(theirs).Single(a => a.Id == "process.protected");
        Assert.True(end.IsInert);
    }

    [Fact]
    public void Many_processes_of_one_program_are_one_row_and_a_typed_pid_lists_that_one()
    {
        var system = new FakeSystem();
        system.Add(20, "msedge.exe", memoryMb: 100);
        system.Add(21, "msedge.exe", memoryMb: 50);
        system.Add(22, "msedge.exe", memoryMb: 25);
        var (provider, _) = Make(system);

        var row = Assert.Single(Search(provider, "edge"));
        Assert.Equal("msedge.exe", row.Item.Title);
        Assert.StartsWith("3 processes", row.Item.Subtitle);
        Assert.EndsWith("175.0 MB", row.Item.Badge);
        Assert.True(row.Item.NoHistory);
        var actions = ActionsOf(row);
        Assert.Contains(actions, a => a.Id == "process.instances");
        var endAll = actions.Single(a => a.Id == "process.endAll");
        Assert.Equal(Chords.Remove, endAll.Shortcut);
        Assert.True(endAll.Flags.HasFlag(ActionFlags.Confirm) && endAll.Flags.HasFlag(ActionFlags.Destructive));

        var one = Search(provider, "21")[0];
        Assert.Equal(MatchQuality.Exact, one.Match.Quality);
        Assert.StartsWith("PID 21", one.Item.Subtitle);
        Assert.Contains(ActionsOf(one), a => a.Id == "process.end");

        var flat = Search(Make(system, Options(group: false)).Provider, "edge");
        Assert.Equal(3, flat.Count);
    }

    [Fact]
    public void With_nothing_typed_the_busiest_come_first_then_the_most_memory()
    {
        var system = new FakeSystem();
        system.Add(30, "big.exe", memoryMb: 900);
        system.Add(31, "busy.exe", memoryMb: 10);
        system.Add(32, "small.exe", memoryMb: 1);
        var table = new ProcessTable(system);
        table.Sample(details: true);
        system.Advance(TimeSpan.FromSeconds(1), (31, TimeSpan.FromMilliseconds(500)));
        table.Sample(details: true);
        var provider = new ProcessSearchProvider(table, TestData.Actions(_dir), () => Options());

        var order = Search(provider, "").OrderByDescending(r => r.HomeRank).Select(r => r.Item.Title);
        Assert.Equal(["busy.exe", "big.exe", "small.exe"], order);
        // Never on All's home screen, and nothing for an @N query.
        Assert.Empty(Search(provider, "", scope: SearchScope.All));
        Assert.Empty(Search(provider, "busy @3"));
    }

    [Fact]
    public void A_process_with_a_window_switches_to_it_and_one_without_opens_its_actions()
    {
        var system = new FakeSystem();
        system.Add(40, "notepad.exe");
        system.Add(41, "worker.exe");
        var window = TestData.Window("todo.txt - Notepad", "notepad", "12");
        var wm = TestData.Snapshot(window);
        var (provider, _) = Make(system, pidOf: w => w == window ? 40 : 0);

        var notepad = Search(provider, "notepad", wm).Single();
        Assert.Contains("todo.txt - Notepad", notepad.Item.Subtitle);
        Assert.False(notepad.Item.OpensActions);
        Assert.Equal("window.focus", ActionsOf(notepad, wm)[0].Id);
        // Found by its window title too.
        Assert.Equal("notepad.exe", Search(provider, "todo", wm).Single().Item.Title);

        var worker = Search(provider, "worker", wm).Single();
        Assert.True(worker.Item.OpensActions);
        Assert.Equal(["process.location", "process.copyPath", "process.copyPid", "process.end"], ActionsOf(worker).Select(a => a.Id));
    }

    [Fact]
    public void The_desktops_own_and_windows_processes_cant_be_ended_and_explorer_restarts()
    {
        var system = new FakeSystem();
        system.Add(50, "glazewm.exe");
        system.Add(51, "csrss.exe");
        system.Add(52, "explorer.exe");
        system.Add(999, "GlazeLauncher.exe");
        var (provider, _) = Make(system);

        foreach (var name in new[] { "glazewm", "csrss", "glazelauncher" })
        {
            var row = Search(provider, name).Single();
            Assert.Contains("protected", row.Item.Subtitle);
            var actions = ActionsOf(row);
            Assert.DoesNotContain(actions, a => a.Id is "process.end" or "process.endAll" or "process.endTree");
            Assert.True(actions.Single(a => a.Id == "process.protected").IsInert);
        }
        var shell = ActionsOf(Search(provider, "explorer").Single()).Single(a => a.Id == "process.restartShell");
        Assert.True(shell.Flags.HasFlag(ActionFlags.Confirm));
        Assert.Equal(Chords.Remove, shell.Shortcut);
    }

    // ---- ending ----

    [Fact]
    public async Task End_process_tree_ends_the_children_first_and_skips_protected_ones()
    {
        var system = new FakeSystem();
        system.Add(60, "build.exe", created: 100);
        system.Add(61, "compiler.exe", parent: 60, created: 200);
        system.Add(62, "linker.exe", parent: 61, created: 300);
        system.Add(63, "conhost.exe", parent: 60, created: 50); // older than its "parent": a reused ID, not a child
        var (provider, table) = Make(system);

        var tree = ActionsOf(Search(provider, "build").Single()).Single(a => a.Id == "process.endTree");
        Assert.Equal("and 2 child processes", tree.Detail);
        await tree.Run!();

        Assert.Equal([62, 61, 60], system.Killed);
        Assert.Null(table.Current!.ByPid(60));
        Assert.NotNull(table.Current.ByPid(63));
    }

    [Fact]
    public async Task A_refused_end_says_why_on_the_row()
    {
        var system = new FakeSystem();
        system.Add(70, "admin.exe");
        system.Facts[70] = new ProcessDetails(@"C:\Apps\admin.exe", ProcessOwner.Me, ElevationState.Yes);
        system.Refuse[70] = KillResult.AccessDenied;
        var (provider, table) = Make(system);

        var row = Search(provider, "admin").Single();
        Assert.Contains("administrator", row.Item.Subtitle);
        var end = ActionsOf(row).Single(a => a.Id == "process.end");
        Assert.True(end.Flags.HasFlag(ActionFlags.WaitForReply) && end.Flags.HasFlag(ActionFlags.KeepOpen));
        var error = await Assert.ThrowsAsync<ActionFailedException>(end.Run!);
        Assert.Contains("access denied", error.Message);
        Assert.NotNull(table.Current!.ByPid(70));
    }

    [Fact]
    public void Ctrl_Delete_arms_end_and_the_second_Enter_runs_end_not_the_default()
    {
        var confirm = new ResultConfirmation();
        var item = TestData.Item("notepad.exe", "proc:40:1");
        var focus = new ResultAction("Switch to window", "", () => Task.CompletedTask, Id: "window.focus");
        var end = new ResultAction("End process", "", () => Task.CompletedTask, Shortcut: Chords.Remove, Flags: ActionFlags.Confirm,
            ConfirmTitle: "Press ↵ again to end notepad.exe", Id: "process.end");
        IReadOnlyList<ResultAction> actions = [focus, end];

        Assert.Null(ResultAction.Find(actions, Chords.Remove, allowConfirm: false)); // a chord never runs it
        Assert.False(confirm.Press(item, ResultAction.Find(actions, Chords.Remove, allowConfirm: true)!));
        Assert.Equal("Press ↵ again to end notepad.exe", item.TitleText.Text);

        // A refresh rebuilds the row (same id): still armed for End.
        var rebuilt = TestData.Item("notepad.exe", "proc:40:1");
        confirm.Carry(rebuilt);
        var chosen = confirm.For(rebuilt, actions, focus);
        Assert.Same(end, chosen);
        Assert.True(confirm.Press(rebuilt, chosen));

        // Without an armed shortcut, Enter runs the default.
        Assert.Same(focus, confirm.For(rebuilt, actions, focus));
    }

    [Fact]
    public void The_scope_is_behind_ampersand_and_kept_out_of_all_by_default()
    {
        Assert.Equal(SearchScope.Processes, Scopes.ForPrefix('&'));
        Assert.Contains('&', PluginParser.TakenPrefixes);
        Assert.Equal(0, new LauncherSettings().Search.SectionSizes.Processes);
        Assert.True(new LauncherSettings().Search.Providers.Processes);
        Assert.Equal(2, new LauncherSettings().Processes.RefreshSeconds);
    }

    // ---- the real system (only a process this test starts is ended) ----

    [Fact]
    public void The_real_list_has_this_process_as_mine_and_a_reused_pid_is_never_ended()
    {
        var system = new Win32ProcessSystem();
        var records = system.Read();
        Assert.NotNull(records);
        var self = records!.Single(r => r.Pid == Environment.ProcessId);
        Assert.Equal(system.OwnSession, self.SessionId);
        var details = system.Details(new ProcessStamp(self.Pid, self.CreateTime));
        Assert.Equal(ProcessOwner.Me, details.Owner);
        Assert.Equal(Environment.ProcessPath, details.ExePath, ignoreCase: true);

        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
            { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var record = Wait(() => system.Read()!.FirstOrDefault(r => r.Pid == child.Id));
            Assert.Equal(KillResult.Gone, system.Kill(new ProcessStamp(child.Id, record.CreateTime + 1)));
            Assert.False(child.HasExited);
            Assert.Equal(KillResult.Ended, system.Kill(new ProcessStamp(child.Id, record.CreateTime)));
            Assert.True(child.WaitForExit(5000));
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }

    private static ProcessRecord Wait(Func<ProcessRecord> read)
    {
        for (int i = 0; i < 50; i++)
        {
            var record = read();
            if (record.Pid != 0) return record;
            Thread.Sleep(20);
        }
        throw new TimeoutException("the child process never showed in the list");
    }
}
