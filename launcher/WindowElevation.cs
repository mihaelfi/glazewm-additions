using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace GlazeLauncher;

/// <summary>Whether a process runs elevated. Unknown: its token couldn't be read (often because it is elevated).</summary>
internal enum ElevationState { Unknown, No, Yes }

/// <summary>A process, told apart from a later one that reuses its ID by its start time (FILETIME).</summary>
internal readonly record struct ProcessStamp(int Pid, long StartTime);

/// <summary>What the launcher could read about a window's process. <paramref name="Arguments"/> is its command line
/// without the program (null when unreadable); <paramref name="PackagedAumid"/> is set for packaged (MSIX) apps.</summary>
internal sealed record ProcessFacts(ProcessStamp Process, string ExePath, string? Arguments, ElevationState Elevation,
    string? PackagedAumid);

/// <summary>What a window's "as administrator" rows start: <paramref name="File"/> is the exe, or a packaged app's
/// AppsFolder item (which takes no arguments). <paramref name="CanRestart"/> is false when the process may already be
/// elevated: the launcher can't close its windows then (Windows keeps a normal program from sending to them).</summary>
internal sealed record ElevationTarget(ProcessFacts Facts, string Name, string File, string Arguments, string WorkingDirectory,
    bool CanRestart, int WindowCount);

/// <summary>A started elevated process: <paramref name="Error"/> is the Win32 error (0 started, 1223 the UAC prompt was
/// declined); <paramref name="Exit"/> its exit code, when the launcher can wait for it.</summary>
internal sealed record ElevatedStart(int Error, Task<int>? Exit = null);

/// <summary>The launcher's side of the Win32 work, a seam for tests.</summary>
internal interface IElevationSystem
{
    int OwnProcessId { get; }
    /// <summary>The program to start as the restart helper (the launcher's own exe).</summary>
    string HelperPath { get; }
    int ProcessIdOf(IntPtr hwnd);
    ProcessFacts? Inspect(IntPtr hwnd);
    ElevationState ElevationOf(int pid);
    /// <summary>The process's visible top-level windows (the ones a restart closes).</summary>
    int CountWindows(int pid);
    /// <summary>Its child processes of the same exe (browser and Electron helpers), which must end before a relaunch.</summary>
    IReadOnlyList<ProcessStamp> SameExeChildren(ProcessFacts process);
    /// <summary>ShellExecute "runas". Blocks until the UAC prompt is answered.</summary>
    ElevatedStart RunAs(string file, string arguments, string workingDirectory);
}

/// <summary>The elevated restart helper's side of the Win32 work, a seam for tests.</summary>
internal interface IRestartSystem
{
    bool IsRunning(ProcessStamp process);
    /// <summary>Asks every visible top-level window of the process to close (WM_CLOSE, like its close button).</summary>
    void CloseWindows(int pid);
    /// <summary>True when the process has ended (or is gone, or its ID now belongs to another process).</summary>
    bool WaitForExit(ProcessStamp process, TimeSpan timeout);
    /// <summary>Starts the program elevated (no prompt: the helper already is); returns the Win32 error, 0 on success.</summary>
    int Start(string file, string arguments, string workingDirectory);
}

/// <summary>
/// "Open another as administrator" and "Restart as administrator" on a window result. Open another starts the window's
/// program elevated with its command line's arguments. Restart asks for UAC first: it starts the launcher's own exe
/// elevated as a helper (<see cref="RestartHelper"/>), so a declined prompt closes nothing. The helper then closes the
/// process's windows, waits for it (and its same-exe child processes) to end, and starts it again elevated. An app
/// that doesn't close in time (the user cancelled "Save changes?") isn't relaunched, and the tray says so. Nothing is
/// ever ended by force. Arguments are never logged; they may hold anything.
/// </summary>
internal sealed class WindowElevation(IElevationSystem system, Func<WindowActionSettings> settings, Func<IReadOnlyList<AppEntry>> apps)
{
    internal const int ErrorCancelled = 1223;

    /// <summary>Processes whose windows never get the rows: the shell (Windows restarts it unelevated) and the host of
    /// UWP windows.</summary>
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase) { "explorer.exe", "ApplicationFrameHost.exe" };

    private readonly Dictionary<long, (int Pid, ElevationState State)> _elevation = [];

    /// <summary>Something the user should hear about after the launcher closed: (title, text) for a tray notification.</summary>
    public event Action<string, string>? Notify;

    /// <summary>Whether the window's process runs elevated, cached per window (and checked against its process ID).</summary>
    public bool IsElevated(WmWindow window)
    {
        if (!settings().RunAsAdmin) return false;
        var hwnd = new IntPtr(window.Handle);
        int pid = system.ProcessIdOf(hwnd);
        if (pid == 0) return false;
        lock (_elevation)
        {
            if (_elevation.TryGetValue(window.Handle, out var hit) && hit.Pid == pid) return hit.State == ElevationState.Yes;
        }
        var state = system.ElevationOf(pid);
        lock (_elevation)
        {
            if (_elevation.Count > 500) _elevation.Clear();
            _elevation[window.Handle] = (pid, state);
        }
        return state == ElevationState.Yes;
    }

    /// <summary>What the rows would start for this window, or null when they don't apply.</summary>
    public ElevationTarget? Offer(WmWindow window)
    {
        if (!settings().RunAsAdmin) return null;
        var facts = system.Inspect(new IntPtr(window.Handle));
        if (facts is null) return null;
        return Decide(facts, system.OwnProcessId, apps(), system.CountWindows(facts.Process.Pid));
    }

    /// <summary>The rules: no rows for the launcher, the shell, UWP apps or a process already elevated; packaged desktop
    /// apps (Windows Terminal) go through their AppsFolder item, as the Start menu does; an unknown elevation only
    /// opens another.</summary>
    internal static ElevationTarget? Decide(ProcessFacts facts, int ownPid, IReadOnlyList<AppEntry> apps, int windowCount)
    {
        if (facts.Process.Pid == ownPid || facts.Elevation == ElevationState.Yes) return null;
        var exeName = Path.GetFileName(facts.ExePath);
        if (exeName.Length == 0 || Excluded.Contains(exeName)) return null;
        bool canRestart = facts.Elevation == ElevationState.No && windowCount > 0;
        if (facts.PackagedAumid is { } aumid)
        {
            var app = apps.FirstOrDefault(a => a.IsPackaged && string.Equals(a.Id, aumid, StringComparison.OrdinalIgnoreCase));
            if (app is not { CanRunAsAdmin: true }) return null;
            return new ElevationTarget(facts, exeName, app.IconPath, "",
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), canRestart, windowCount);
        }
        if (!Path.IsPathFullyQualified(facts.ExePath)) return null;
        return new ElevationTarget(facts, exeName, facts.ExePath, facts.Arguments ?? "",
            Path.GetDirectoryName(facts.ExePath) ?? "", canRestart, windowCount);
    }

    /// <summary>Starts another copy elevated; the window stays. A declined prompt is not an error.</summary>
    public Task OpenAnother(ElevationTarget target) => Task.Run(() =>
    {
        Log.Info($"open another as administrator: {target.File} ({ArgumentNote(target.Arguments)})");
        var start = system.RunAs(target.File, target.Arguments, target.WorkingDirectory);
        if (start.Error == ErrorCancelled) Log.Info($"open another as administrator {target.Name}: UAC prompt cancelled");
        else if (start.Error != 0) throw new Win32Exception(start.Error);
    });

    /// <summary>Restarts the process elevated through the helper (UAC first, then close, wait and relaunch).</summary>
    public async Task Restart(ElevationTarget target)
    {
        if (!target.CanRestart) return;
        var request = new RestartRequest(target.File, target.Arguments, target.WorkingDirectory, settings().RestartTimeoutSeconds,
            [target.Facts.Process, .. system.SameExeChildren(target.Facts)]);
        var payload = request.Encode();
        if (payload.Length > RestartRequest.MaxEncodedLength)
        {
            Log.Info($"restart as administrator {target.Name}: command line too long to pass on; restarting without its arguments");
            payload = (request with { Arguments = "" }).Encode();
        }
        Log.Info($"restart as administrator {target.File} (pid {target.Facts.Process.Pid}, {target.WindowCount} window(s), " +
            $"{request.Processes.Count - 1} child process(es), {ArgumentNote(request.Arguments)}, {request.TimeoutSeconds} s)");
        var start = await Task.Run(() => system.RunAs(system.HelperPath, RestartHelper.Switch + " " + payload,
            Path.GetDirectoryName(system.HelperPath) ?? ""));
        if (start.Error == ErrorCancelled)
        {
            Log.Info($"restart as administrator {target.Name}: UAC prompt cancelled; nothing was closed");
            return;
        }
        if (start.Error != 0) throw new Win32Exception(start.Error);
        if (start.Exit is null) return;
        int code = await start.Exit;
        Log.Info($"restart as administrator {target.Name}: helper exit code {code}");
        var message = code switch
        {
            RestartHelper.Restarted => null,
            RestartHelper.DidNotClose => $"{target.Name} didn't close within {request.TimeoutSeconds} s, so it wasn't restarted as administrator.",
            RestartHelper.StartFailed => $"{target.Name} closed, but starting it as administrator failed. Start it again yourself.",
            _ => $"Restarting {target.Name} as administrator didn't work (see launcher.log).",
        };
        if (message is not null) Notify?.Invoke("Not restarted as administrator", message);
    }

    private static string ArgumentNote(string arguments)
    {
        int count = CommandLine.Count(arguments);
        return count == 1 ? "1 argument" : $"{count} arguments";
    }
}

/// <summary>What the launcher hands the elevated helper, as one base64url argument (no quoting to get wrong).
/// <see cref="Processes"/>: the process whose windows close first, then its same-exe children.</summary>
internal sealed record RestartRequest(string File, string Arguments, string WorkingDirectory, int TimeoutSeconds,
    List<ProcessStamp> Processes)
{
    /// <summary>Windows' command-line limit is 32767 characters; the rest is the helper's path and switch.</summary>
    internal const int MaxEncodedLength = 30000;

    public string Encode() =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static RestartRequest? Decode(string text)
    {
        try
        {
            var base64 = text.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var request = JsonSerializer.Deserialize<RestartRequest>(Convert.FromBase64String(base64));
            return request is { File.Length: > 0, Processes.Count: > 0, TimeoutSeconds: > 0 } ? request with
            {
                Arguments = request.Arguments ?? "",
                WorkingDirectory = request.WorkingDirectory ?? "",
            } : null;
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException) { return null; }
    }
}

/// <summary>
/// The elevated side of "Restart as administrator": <c>GlazeLauncher.exe --restart-elevated &lt;request&gt;</c>, started
/// by the launcher with UAC. It shows no window and exits with <see cref="Restarted"/>, <see cref="DidNotClose"/> (the
/// app was left as it is), <see cref="StartFailed"/> or <see cref="BadRequest"/>.
/// </summary>
internal static class RestartHelper
{
    public const string Switch = "--restart-elevated";
    public const int Restarted = 0, DidNotClose = 2, StartFailed = 3, BadRequest = 4;

    public static int Run(string encoded, IRestartSystem system)
    {
        var request = RestartRequest.Decode(encoded);
        if (request is null)
        {
            Log.Info("restart helper: unreadable request");
            return BadRequest;
        }
        var main = request.Processes[0];
        if (system.IsRunning(main)) system.CloseWindows(main.Pid);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(request.TimeoutSeconds);
        foreach (var process in request.Processes)
        {
            var left = deadline - DateTime.UtcNow;
            if (!system.WaitForExit(process, left < TimeSpan.Zero ? TimeSpan.Zero : left))
            {
                Log.Info($"restart helper: pid {process.Pid} still running after {request.TimeoutSeconds} s; not relaunching");
                return DidNotClose;
            }
        }
        int error = system.Start(request.File, request.Arguments, request.WorkingDirectory);
        if (error != 0)
        {
            Log.Info($"restart helper: starting {request.File} failed (error {error})");
            return StartFailed;
        }
        Log.Info($"restart helper: started {request.File} elevated");
        return Restarted;
    }
}

/// <summary>Splitting a Windows command line the way <c>CommandLineToArgvW</c> does, for the program part only.</summary>
internal static class CommandLine
{
    /// <summary>The command line without its first token (the program), as it was: the arguments are passed on unchanged.</summary>
    public static string WithoutProgram(string commandLine)
    {
        var text = commandLine.AsSpan().TrimStart();
        int end;
        if (text.Length > 0 && text[0] == '"')
        {
            int close = text[1..].IndexOf('"');
            end = close < 0 ? text.Length : close + 2;
        }
        else
        {
            end = text.IndexOfAny(' ', '\t');
            if (end < 0) end = text.Length;
        }
        return text[end..].TrimStart().ToString();
    }

    /// <summary>How many arguments (for the log, which never gets the arguments themselves).</summary>
    public static int Count(string arguments)
    {
        int count = 0;
        bool inToken = false, quoted = false;
        foreach (char c in arguments)
        {
            if (c == '"') quoted = !quoted;
            bool space = !quoted && c is ' ' or '\t';
            if (!space && !inToken) count++;
            inToken = !space;
        }
        return count;
    }
}

/// <summary>The Win32 side of both: process queries with limited rights only, ShellExecute "runas", WM_CLOSE.</summary>
internal sealed class Win32Elevation : IElevationSystem, IRestartSystem
{
    public int OwnProcessId => Environment.ProcessId;
    public string HelperPath => Environment.ProcessPath ?? "GlazeLauncher.exe";

    public int ProcessIdOf(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return (int)pid;
    }

    public ProcessFacts? Inspect(IntPtr hwnd)
    {
        int pid = ProcessIdOf(hwnd);
        if (pid == 0) return null;
        var (exe, aumid) = Native.GetProcessIdentity(hwnd);
        if (exe is null) return null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (StartTime(h) is not { } start) return null;
            var arguments = ReadCommandLine(h) is { } line ? CommandLine.WithoutProgram(line) : null;
            return new ProcessFacts(new ProcessStamp(pid, start), exe, arguments, Elevation(h), aumid);
        }
        finally { CloseHandle(h); }
    }

    public ElevationState ElevationOf(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return ElevationState.Unknown;
        try { return Elevation(h); }
        finally { CloseHandle(h); }
    }

    public int CountWindows(int pid) => TopLevelWindows(pid).Count;

    public IReadOnlyList<ProcessStamp> SameExeChildren(ProcessFacts process)
    {
        var name = Path.GetFileName(process.ExePath);
        var children = new List<ProcessStamp>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE) return children;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                if (entry.th32ParentProcessID != process.Process.Pid || !string.Equals(entry.szExeFile, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, entry.th32ProcessID);
                if (h == IntPtr.Zero) continue;
                try
                {
                    // A child started after its parent; an older process only inherited a reused parent ID.
                    if (StartTime(h) is { } start && start >= process.Process.StartTime)
                        children.Add(new ProcessStamp((int)entry.th32ProcessID, start));
                }
                finally { CloseHandle(h); }
            }
        }
        finally { CloseHandle(snapshot); }
        return children;
    }

    public ElevatedStart RunAs(string file, string arguments, string workingDirectory)
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = workingDirectory,
            });
            if (process is null) return new ElevatedStart(0);
            return new ElevatedStart(0, WaitAndDispose(process));
        }
        catch (Win32Exception e) { return new ElevatedStart(e.NativeErrorCode); }
    }

    private static async Task<int> WaitAndDispose(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
    }

    public bool IsRunning(ProcessStamp process)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, (uint)process.Pid);
        if (h == IntPtr.Zero) return false;
        try { return StartTime(h) == process.StartTime && WaitForSingleObject(h, 0) == WAIT_TIMEOUT; }
        finally { CloseHandle(h); }
    }

    public void CloseWindows(int pid)
    {
        foreach (var hwnd in TopLevelWindows(pid)) Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public bool WaitForExit(ProcessStamp process, TimeSpan timeout)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, (uint)process.Pid);
        if (h == IntPtr.Zero) return true;
        try
        {
            if (StartTime(h) != process.StartTime) return true;
            return WaitForSingleObject(h, (uint)Math.Min(timeout.TotalMilliseconds, uint.MaxValue - 1)) != WAIT_TIMEOUT;
        }
        finally { CloseHandle(h); }
    }

    public int Start(string file, string arguments, string workingDirectory)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = workingDirectory,
            })?.Dispose();
            return 0;
        }
        catch (Win32Exception e) { return e.NativeErrorCode; }
    }

    private static List<IntPtr> TopLevelWindows(int pid)
    {
        var windows = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner == pid && Native.IsWindowVisible(hwnd) && GetWindow(hwnd, GW_OWNER) == IntPtr.Zero) windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static long? StartTime(IntPtr process) =>
        GetProcessTimes(process, out long created, out _, out _, out _) ? created : null;

    private static ElevationState Elevation(IntPtr process)
    {
        if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return ElevationState.Unknown;
        try
        {
            return GetTokenInformation(token, TokenElevationClass, out int elevated, sizeof(int), out _)
                ? elevated != 0 ? ElevationState.Yes : ElevationState.No
                : ElevationState.Unknown;
        }
        finally { CloseHandle(token); }
    }

    /// <summary>The process's command line (Windows 8.1 and later, with limited query rights only); null when unreadable.</summary>
    private static string? ReadCommandLine(IntPtr process)
    {
        int size = 1024;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, size, out int needed);
                if (status == STATUS_INFO_LENGTH_MISMATCH || status == STATUS_BUFFER_TOO_SMALL || status == STATUS_BUFFER_OVERFLOW)
                {
                    size = Math.Max(needed, size * 2);
                    continue;
                }
                if (status != 0) return null;
                var text = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
                return text.Buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text.Buffer, text.Length / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x00100000, TOKEN_QUERY = 0x0008;
    private const uint WAIT_TIMEOUT = 0x102, TH32CS_SNAPPROCESS = 0x2, GW_OWNER = 4;
    private const int TokenElevationClass = 20, ProcessCommandLineInformation = 60;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004), STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023),
        STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005);
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);
}
