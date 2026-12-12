using System.ComponentModel;
using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary>Open another / Restart as administrator on window results (WindowElevation.cs), with the Win32 side faked:
/// no UAC prompt, no real process is started or closed.</summary>
public sealed class WindowElevationTests : IDisposable
{
    private const int OwnPid = 9000;
    private const string Exe = @"C:\Windows\System32\notepad.exe";
    private static readonly ProcessStamp Notepad = new(4242, 133_000_000_000_000_000);

    private readonly TempDir _dir = new();
    private readonly FakeSystem _system = new();
    private readonly WindowActionSettings _settings = new();
    private readonly List<AppEntry> _apps = [];
    private readonly WindowElevation _elevation;
    private readonly Actions _actions;

    public WindowElevationTests()
    {
        WorkspaceGroups.LeftToRight = false;
        OpenWith.Shared = null;
        _elevation = new WindowElevation(_system, () => _settings, () => _apps);
        _actions = new Actions(new GlazeClient(), TestData.Usage(_dir), new WindowIdentity()) { Elevation = _elevation };
    }

    public void Dispose() => _dir.Dispose();

    private static ProcessFacts Facts(ElevationState elevation = ElevationState.No, string exe = Exe, string? arguments = @"C:\Windows\System32\drivers\etc\hosts",
        string? aumid = null, int pid = 4242) =>
        new(pid == Notepad.Pid ? Notepad : new ProcessStamp(pid, 1), exe, arguments, elevation, aumid);

    private static ActionContext Context() => new(TestData.Snapshot(), null);

    private IReadOnlyList<ResultAction> WindowActions(WmWindow? window = null) =>
        ActionKits.Window(_actions, window ?? TestData.Window("hosts - Notepad", "notepad", "11"), Exe, Context());

    // ---- which windows get the rows ----------------------------------------------

    [Fact]
    public void A_normal_window_gets_both_rows_before_close_and_end_task()
    {
        _system.Facts = Facts();

        var list = WindowActions();

        Assert.Equal(["Switch to window", "Move to workspace", "Open file location", "Open another as administrator",
            "Restart as administrator", "Copy title", "Copy exe path", "Close window", "End task"], list.Select(a => a.Title));
        var restart = list.Single(a => a.Title == "Restart as administrator");
        Assert.Null(restart.Shortcut);
        Assert.True(restart.Flags.HasFlag(ActionFlags.Confirm) && restart.Flags.HasFlag(ActionFlags.Destructive));
        Assert.Equal("Press ↵ again to restart notepad.exe as administrator (closes its window; unsaved work may be lost)", restart.ConfirmTitle);
        Assert.Null(list.Single(a => a.Title == "Open another as administrator").Shortcut);
    }

    [Fact]
    public void Ctrl_Shift_Enter_on_a_window_still_brings_it_here()
    {
        _system.Facts = Facts();
        var list = ActionKits.Window(_actions, TestData.Window("hosts", "notepad", "12"), Exe, Context());

        Assert.Equal("Bring to this workspace", ResultAction.Find(list, KeyChord.CtrlShiftEnter, allowConfirm: false)?.Title);
    }

    [Fact]
    public void Ctrl_Enter_in_the_action_list_brings_the_window_here_not_the_highlighted_focus()
    {
        _system.Facts = Facts();
        var list = ActionKits.Window(_actions, TestData.Window("hosts", "notepad", "12"), Exe, Context());
        var focus = list[0];

        Assert.Equal("Switch to window", focus.Title);
        Assert.Equal("Bring to this workspace", ResultAction.ForEnterInList(list, focus, ModifierKeys.Control).Title);
        Assert.Same(focus, ResultAction.ForEnterInList(list, focus, ModifierKeys.None));
    }

    [Fact]
    public void The_confirm_names_every_window_a_restart_closes()
    {
        _system.Facts = Facts(exe: @"C:\Program Files\Google\Chrome\Application\chrome.exe", arguments: "");
        _system.Windows = 3;

        var restart = WindowActions().Single(a => a.Title == "Restart as administrator");

        Assert.Equal("Press ↵ again to restart chrome.exe as administrator (closes all 3 windows; unsaved work may be lost)", restart.ConfirmTitle);
    }

    [Fact]
    public void Switched_off_leaves_the_list_and_the_subtitle_as_before()
    {
        _system.Facts = Facts(ElevationState.Yes);
        _settings.RunAsAdmin = false;
        var window = TestData.Window("hosts", "notepad", "11");

        Assert.Equal(["Switch to window", "Move to workspace", "Open file location", "Copy title", "Copy exe path", "Close window", "End task"],
            WindowActions(window).Select(a => a.Title));
        Assert.False(_elevation.IsElevated(window));
    }

    [Theory]
    [InlineData("elevated")]
    [InlineData("launcher")]
    [InlineData("explorer")]
    [InlineData("uwp")]
    [InlineData("unreadable")]
    public void No_rows_for_elevated_own_shell_uwp_or_unreadable_processes(string kind)
    {
        _apps.Add(new AppEntry { Name = "Calculator", Id = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", IsPackaged = true, CanRunAsAdmin = false, MatchIds = [] });
        _system.Facts = kind switch
        {
            "elevated" => Facts(ElevationState.Yes),
            "launcher" => Facts(pid: OwnPid),
            "explorer" => Facts(exe: @"C:\Windows\explorer.exe"),
            "uwp" => Facts(exe: @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_1\CalculatorApp.exe",
                aumid: "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            _ => null,
        };

        Assert.DoesNotContain(WindowActions(), a => a.Title.Contains("administrator"));
    }

    [Fact]
    public void Unknown_elevation_only_opens_another()
    {
        _system.Facts = Facts(ElevationState.Unknown);

        var titles = WindowActions().Select(a => a.Title).ToList();

        Assert.Contains("Open another as administrator", titles);
        Assert.DoesNotContain("Restart as administrator", titles);
    }

    [Fact]
    public void A_packaged_desktop_app_goes_through_its_AppsFolder_item_without_arguments()
    {
        const string aumid = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";
        var terminal = new AppEntry { Name = "Terminal", Id = aumid, IsPackaged = true, CanRunAsAdmin = true, MatchIds = [] };
        var facts = Facts(exe: @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1\WindowsTerminal.exe", arguments: "-p cmd", aumid: aumid);

        var target = WindowElevation.Decide(facts, OwnPid, [terminal], windowCount: 2);

        Assert.NotNull(target);
        Assert.Equal(@"shell:AppsFolder\" + aumid, target.File);
        Assert.Equal("", target.Arguments);
        Assert.True(target.CanRestart);
    }

    [Fact]
    public void A_process_with_no_visible_window_can_only_open_another()
    {
        var target = WindowElevation.Decide(Facts(), OwnPid, [], windowCount: 0);

        Assert.False(target!.CanRestart);
    }

    [Fact]
    public void The_subtitle_check_is_cached_per_window_and_redone_when_its_process_changes()
    {
        var window = TestData.Window("hosts", "notepad");
        _system.Elevation = ElevationState.Yes;
        Assert.True(_elevation.IsElevated(window));
        _system.Elevation = ElevationState.No;
        Assert.True(_elevation.IsElevated(window));
        Assert.Equal(1, _system.ElevationQueries);

        _system.Pid = 777;
        Assert.False(_elevation.IsElevated(window));
    }

    // ---- open another --------------------------------------------------------------

    [Fact]
    public async Task Open_another_starts_the_exe_elevated_with_its_arguments_in_its_folder()
    {
        _system.Facts = Facts();
        var open = WindowActions().Single(a => a.Title == "Open another as administrator");

        await open.Run!();

        var start = Assert.Single(_system.Started);
        Assert.Equal((Exe, @"C:\Windows\System32\drivers\etc\hosts", @"C:\Windows\System32"), start);
    }

    [Fact]
    public async Task Open_another_takes_a_declined_prompt_quietly_and_reports_other_failures()
    {
        var target = WindowElevation.Decide(Facts(), OwnPid, [], 1)!;
        _system.StartResult = new ElevatedStart(WindowElevation.ErrorCancelled);
        await _elevation.OpenAnother(target);

        _system.StartResult = new ElevatedStart(5);
        await Assert.ThrowsAsync<Win32Exception>(() => _elevation.OpenAnother(target));
    }

    // ---- restart: the launcher's side -------------------------------------------------

    [Fact]
    public async Task Restart_asks_for_UAC_through_the_helper_with_the_process_and_its_children()
    {
        var child = new ProcessStamp(4300, Notepad.StartTime + 10);
        _system.Children = [child];
        _settings.RestartTimeoutSeconds = 45;
        var target = WindowElevation.Decide(Facts(), OwnPid, [], 1)!;
        _system.StartResult = new ElevatedStart(0, Task.FromResult(RestartHelper.Restarted));
        var notes = new List<string>();
        _elevation.Notify += (_, text) => notes.Add(text);

        await _elevation.Restart(target);

        var (file, arguments, directory) = Assert.Single(_system.Started);
        Assert.Equal(_system.HelperPath, file);
        Assert.Equal(@"C:\Tools\Launcher", directory);
        Assert.StartsWith(RestartHelper.Switch + " ", arguments);
        var request = RestartRequest.Decode(arguments[(RestartHelper.Switch.Length + 1)..]);
        Assert.NotNull(request);
        Assert.Equal(Exe, request.File);
        Assert.Equal(@"C:\Windows\System32\drivers\etc\hosts", request.Arguments);
        Assert.Equal(45, request.TimeoutSeconds);
        Assert.Equal([Notepad, child], request.Processes);
        Assert.Empty(notes);
    }

    [Fact]
    public async Task A_declined_prompt_closes_nothing_and_says_nothing()
    {
        var target = WindowElevation.Decide(Facts(), OwnPid, [], 1)!;
        _system.StartResult = new ElevatedStart(WindowElevation.ErrorCancelled);
        var notes = new List<string>();
        _elevation.Notify += (_, text) => notes.Add(text);

        await _elevation.Restart(target);

        Assert.Single(_system.Started); // only the helper was asked for; the launcher itself never closes windows
        Assert.Empty(notes);
    }

    [Theory]
    [InlineData(RestartHelper.DidNotClose, "notepad.exe didn't close within 60 s, so it wasn't restarted as administrator.")]
    [InlineData(RestartHelper.StartFailed, "notepad.exe closed, but starting it as administrator failed. Start it again yourself.")]
    public async Task A_restart_that_did_not_happen_is_reported(int exitCode, string expected)
    {
        var target = WindowElevation.Decide(Facts(), OwnPid, [], 1)!;
        _system.StartResult = new ElevatedStart(0, Task.FromResult(exitCode));
        var notes = new List<string>();
        _elevation.Notify += (_, text) => notes.Add(text);

        await _elevation.Restart(target);

        Assert.Equal([expected], notes);
    }

    // ---- restart: the elevated helper -------------------------------------------------

    private static string Request(string arguments = "a.txt", int timeout = 30, params ProcessStamp[] processes) =>
        new RestartRequest(Exe, arguments, @"C:\Windows\System32", timeout, processes.Length > 0 ? [.. processes] : [Notepad]).Encode();

    [Fact]
    public void The_helper_closes_waits_for_every_process_then_starts_it_elevated()
    {
        var child = new ProcessStamp(4300, 5);
        var helper = new FakeHelper { Running = { Notepad } };

        int code = RestartHelper.Run(Request("\"C:\\a b.txt\" -x", 30, Notepad, child), helper);

        Assert.Equal(RestartHelper.Restarted, code);
        Assert.Equal(["close 4242", "wait 4242", "wait 4300", "start " + Exe + " \"C:\\a b.txt\" -x"], helper.Calls);
    }

    [Fact]
    public void The_helper_leaves_an_app_that_did_not_close_alone()
    {
        var helper = new FakeHelper { Running = { Notepad }, StillRunning = { Notepad.Pid } };

        Assert.Equal(RestartHelper.DidNotClose, RestartHelper.Run(Request(), helper));
        Assert.DoesNotContain(helper.Calls, c => c.StartsWith("start"));
    }

    [Fact]
    public void The_helper_waits_for_lingering_children_too()
    {
        var child = new ProcessStamp(4300, 5);
        var helper = new FakeHelper { Running = { Notepad }, StillRunning = { child.Pid } };

        Assert.Equal(RestartHelper.DidNotClose, RestartHelper.Run(Request("", 30, Notepad, child), helper));
        Assert.DoesNotContain(helper.Calls, c => c.StartsWith("start"));
    }

    [Fact]
    public void An_app_already_gone_is_not_closed_but_still_started()
    {
        var helper = new FakeHelper();

        Assert.Equal(RestartHelper.Restarted, RestartHelper.Run(Request(), helper));
        Assert.DoesNotContain(helper.Calls, c => c.StartsWith("close"));
    }

    [Fact]
    public void The_helper_reports_a_failed_start_and_a_bad_request()
    {
        Assert.Equal(RestartHelper.StartFailed, RestartHelper.Run(Request(), new FakeHelper { StartError = 2 }));
        Assert.Equal(RestartHelper.BadRequest, RestartHelper.Run("not base64 json!", new FakeHelper()));
        Assert.Equal(RestartHelper.BadRequest, RestartHelper.Run(new RestartRequest(Exe, "", "", 30, []).Encode(), new FakeHelper()));
    }

    [Fact]
    public void A_request_survives_the_trip_with_quotes_and_non_ascii_unchanged()
    {
        var request = new RestartRequest(@"C:\Program Files\App\app.exe", "\"D:\\תיקייה\\a b.txt\" --flag=\"x y\" \\\"", @"C:\Program Files\App", 60,
            [new ProcessStamp(1, 2), new ProcessStamp(3, 4)]);

        var encoded = request.Encode();

        Assert.DoesNotContain(encoded, c => c is ' ' or '"' or '+' or '/' or '=');
        var back = RestartRequest.Decode(encoded);
        Assert.Equal(request.Arguments, back!.Arguments);
        Assert.Equal(request.Processes, back.Processes);
    }

    // ---- command lines ----------------------------------------------------------

    [Theory]
    [InlineData("notepad.exe C:\\hosts", "C:\\hosts")]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --a \"b c\"", "--a \"b c\"")]
    [InlineData("  \"C:\\x y\\app.exe\"", "")]
    [InlineData("app.exe", "")]
    [InlineData("C:\\app.exe\t-x  -y", "-x  -y")]
    public void The_program_is_cut_off_the_command_line_as_CommandLineToArgvW_does(string line, string expected) =>
        Assert.Equal(expected, CommandLine.WithoutProgram(line));

    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 1)]
    [InlineData("\"a b\" c  d", 3)]
    public void Arguments_are_counted_for_the_log(string arguments, int count) => Assert.Equal(count, CommandLine.Count(arguments));

    // ---- fakes ----------------------------------------------------------------

    private sealed class FakeSystem : IElevationSystem
    {
        public ProcessFacts? Facts { get; set; }
        public int Windows { get; set; } = 1;
        public int Pid { get; set; } = Notepad.Pid;
        public ElevationState Elevation { get; set; } = ElevationState.No;
        public int ElevationQueries { get; private set; }
        public IReadOnlyList<ProcessStamp> Children { get; set; } = [];
        public ElevatedStart StartResult { get; set; } = new(0);
        public List<(string File, string Arguments, string Directory)> Started { get; } = [];

        public int OwnProcessId => OwnPid;
        public string HelperPath => @"C:\Tools\Launcher\GlazeLauncher.exe";
        public int ProcessIdOf(IntPtr hwnd) => Pid;
        public ProcessFacts? Inspect(IntPtr hwnd) => Facts;
        public ElevationState ElevationOf(int pid) { ElevationQueries++; return Elevation; }
        public int CountWindows(int pid) => Windows;
        public IReadOnlyList<ProcessStamp> SameExeChildren(ProcessFacts process) => Children;

        public ElevatedStart RunAs(string file, string arguments, string workingDirectory)
        {
            Started.Add((file, arguments, workingDirectory));
            return StartResult;
        }
    }

    private sealed class FakeHelper : IRestartSystem
    {
        public HashSet<ProcessStamp> Running { get; } = [];
        public HashSet<int> StillRunning { get; } = [];
        public int StartError { get; set; }
        public List<string> Calls { get; } = [];

        public bool IsRunning(ProcessStamp process) => Running.Contains(process);
        public void CloseWindows(int pid) => Calls.Add($"close {pid}");

        public bool WaitForExit(ProcessStamp process, TimeSpan timeout)
        {
            Calls.Add($"wait {process.Pid}");
            return !StillRunning.Contains(process.Pid);
        }

        public int Start(string file, string arguments, string workingDirectory)
        {
            Calls.Add($"start {file} {arguments}");
            return StartError;
        }
    }
}
