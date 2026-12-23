using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace GlazeLauncher;

/// <summary>One process in a system-wide sample: what <c>NtQuerySystemInformation(SystemProcessInformation)</c> gives
/// without opening it. <paramref name="CpuTime"/> is user plus kernel time and <paramref name="CreateTime"/> a FILETIME,
/// both in 100 ns units; <paramref name="PrivateBytes"/> is the private working set (Task Manager's Memory column).</summary>
internal readonly record struct ProcessRecord(int Pid, int ParentPid, int SessionId, long CreateTime, long CpuTime, long PrivateBytes,
    string Name);

/// <summary>Reads the records the system call wrote (x64 <c>SYSTEM_PROCESS_INFORMATION</c>, the offsets the Zebar
/// collector's <c>processes.rs</c> uses).</summary>
internal static class ProcessRecords
{
    internal const int NextEntry = 0, PrivateWorkingSet = 8, CreateTime = 32, UserTime = 40, KernelTime = 48,
        ImageNameLength = 56, ImageNameBuffer = 64, ProcessId = 80, ParentProcessId = 88, SessionId = 100, RecordSize = 152;

    /// <summary>The records in <paramref name="bytes"/>, whose first byte is at address <paramref name="baseAddress"/> (image
    /// names point into the same buffer). A record that doesn't fit or a link that points back ends the walk: the records
    /// before it are returned, and <paramref name="damage"/> says what was wrong.</summary>
    public static List<ProcessRecord> Parse(ReadOnlySpan<byte> bytes, long baseAddress, out string? damage)
    {
        var list = new List<ProcessRecord>(256);
        damage = null;
        int offset = 0;
        while (true)
        {
            if (bytes.Length - offset < RecordSize) { damage = "a record runs past the end of the buffer"; return list; }
            var entry = bytes[offset..];
            int pid = (int)BinaryPrimitives.ReadInt64LittleEndian(entry[ProcessId..]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(entry[ImageNameLength..]);
            long address = BinaryPrimitives.ReadInt64LittleEndian(entry[ImageNameBuffer..]);
            string name = "";
            if (length > 0)
            {
                long start = address - baseAddress;
                if (start >= 0 && start + length <= bytes.Length && length % 2 == 0)
                    name = MemoryMarshal.Cast<byte, char>(bytes.Slice((int)start, length)).ToString();
            }
            if (name.Length == 0) name = pid == 0 ? "System Idle Process" : $"PID {pid}";
            list.Add(new ProcessRecord(pid,
                (int)BinaryPrimitives.ReadInt64LittleEndian(entry[ParentProcessId..]),
                BinaryPrimitives.ReadInt32LittleEndian(entry[SessionId..]),
                BinaryPrimitives.ReadInt64LittleEndian(entry[CreateTime..]),
                Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(entry[UserTime..])) + Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(entry[KernelTime..])),
                Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(entry[PrivateWorkingSet..])),
                name));
            int next = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[NextEntry..]);
            if (next == 0) return list;
            if (next < RecordSize) { damage = "a link points back into its record"; return list; }
            offset += next;
        }
    }
}

/// <summary>Whose process it is: this user's (<see cref="Me"/>), someone else's or the system's, or unreadable.</summary>
internal enum ProcessOwner { Unknown, Me, Other }

/// <summary>What opening a process with limited rights tells: its exe, its owner and whether it runs elevated.</summary>
internal sealed record ProcessDetails(string? ExePath, ProcessOwner Owner, ElevationState Elevation)
{
    public static readonly ProcessDetails None = new(null, ProcessOwner.Unknown, ElevationState.Unknown);
}

/// <summary>How ending a process went.</summary>
internal enum KillResult { Ended, Gone, AccessDenied, Failed }

/// <summary>A process in the launcher's latest sample, with its CPU use since the sample before (0–100 % of the whole PC).</summary>
internal sealed record ProcessInfo(ProcessStamp Stamp, int ParentPid, int SessionId, string Name, long PrivateBytes, double Cpu,
    ProcessDetails Details)
{
    public int Pid => Stamp.Pid;
}

/// <param name="HasCpu">The CPU column is meaningful (the sample before was long enough ago).</param>
/// <param name="HasDetails">Exe paths, owners and elevation were read (the provider needs them to filter).</param>
internal sealed record ProcessSample(IReadOnlyList<ProcessInfo> Processes, long Taken, bool HasCpu, bool HasDetails)
{
    private Dictionary<int, ProcessInfo>? _byPid;

    public ProcessInfo? ByPid(int pid)
    {
        _byPid ??= Processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        return _byPid.GetValueOrDefault(pid);
    }

    /// <summary>The process's descendants (children before their parent's other children's children), each started after
    /// its parent, so a reused parent ID doesn't adopt an older process.</summary>
    public IReadOnlyList<ProcessInfo> Descendants(ProcessInfo root)
    {
        var result = new List<ProcessInfo>();
        var seen = new HashSet<ProcessStamp> { root.Stamp };
        var queue = new Queue<ProcessInfo>([root]);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var child in Processes)
            {
                if (child.ParentPid != parent.Pid || child.Pid == parent.Pid || child.Stamp.StartTime < parent.Stamp.StartTime) continue;
                if (!seen.Add(child.Stamp)) continue;
                result.Add(child);
                queue.Enqueue(child);
            }
        }
        return result;
    }
}

/// <summary>The Win32 side of the process list, a seam for tests.</summary>
internal interface IProcessSystem
{
    int OwnPid { get; }
    int OwnSession { get; }
    int Processors { get; }
    /// <summary>A monotonic clock in 100 ns units.</summary>
    long Now();
    /// <summary>Every process (one system call); null when it failed.</summary>
    IReadOnlyList<ProcessRecord>? Read();
    ProcessDetails Details(ProcessStamp process);
    /// <summary>Ends the process, after checking it's still the one that started then (not a reused ID).</summary>
    KillResult Kill(ProcessStamp process);
    /// <summary>Starts Windows Explorer (the shell, when none is running).</summary>
    void StartExplorer();
}

/// <summary>
/// The running processes for the Processes provider (<c>&amp;</c>). Sampling is one system call on a background thread;
/// <see cref="Want"/> keeps a sample coming every interval while the Processes list is on screen (its search asks on every
/// redraw, and each sample redraws it), and nothing runs once it stops asking. On each launcher open
/// <see cref="Prime"/> takes a cheap baseline (no process is opened), so CPU use is known when the list first shows.
/// Exe paths, owners and elevation are read once per process (by PID and start time) and kept.
/// </summary>
internal sealed class ProcessTable(IProcessSystem system)
{
    /// <summary>The shortest gap between two samples that gives a CPU figure (the CPU times tick every 15.6 ms).</summary>
    internal const long MinCpuWindow = 300 * TimeSpan.TicksPerMillisecond;
    /// <summary>The earliest second sample after a baseline.</summary>
    internal static readonly TimeSpan FirstCpuDelay = TimeSpan.FromMilliseconds(500);
    /// <summary>How long the refresh keeps going after the list last asked, beyond one interval.</summary>
    internal static readonly TimeSpan Linger = TimeSpan.FromSeconds(1.5);

    private readonly object _gate = new();
    private readonly Dictionary<ProcessStamp, ProcessDetails> _details = [];
    private Dictionary<ProcessStamp, long>? _baseline;
    private long _baselineTaken;
    private volatile ProcessSample? _current;
    private int _sampling;
    private Timer? _timer;
    private long _wantedUntil;
    private TimeSpan _interval;
    private long _openedAt = long.MinValue;

    public IProcessSystem System => system;

    /// <summary>A sample was taken that the list shows (with details).</summary>
    public event Action? Changed;

    /// <summary>The latest sample with details taken since the launcher opened, or null (an older one may list processes
    /// that are gone).</summary>
    public ProcessSample? Current =>
        _current is { HasDetails: true } sample && sample.Taken >= Volatile.Read(ref _openedAt) ? sample : null;

    /// <summary>On launcher open: a baseline for CPU use, unless a sample is fresh.</summary>
    public Task Prime()
    {
        long now = system.Now();
        Volatile.Write(ref _openedAt, now);
        if (_current is { } sample && now - sample.Taken < TimeSpan.TicksPerSecond) return Task.CompletedTask;
        return Task.Run(() => Sample(details: false));
    }

    /// <summary>The Processes list is on screen: a sample now if there's none since the launcher opened (or it's older than
    /// <paramref name="interval"/>), then one every <paramref name="interval"/> while it keeps asking.
    /// <see cref="TimeSpan.Zero"/>: only one per launcher open.</summary>
    public void Want(TimeSpan interval)
    {
        long now = system.Now();
        bool stale;
        lock (_gate)
        {
            var sample = _current;
            stale = sample is not { HasDetails: true } || sample.Taken < Volatile.Read(ref _openedAt)
                || (interval > TimeSpan.Zero && now - sample.Taken >= interval.Ticks);
            if (interval > TimeSpan.Zero)
            {
                _wantedUntil = now + interval.Ticks + Linger.Ticks;
                if (_timer is null || _interval != interval)
                {
                    _interval = interval;
                    var due = _current is { HasCpu: false } ? FirstCpuDelay : interval;
                    _timer ??= new Timer(_ => Tick());
                    _timer.Change(due, interval);
                }
            }
            else StopTimer();
        }
        if (stale) SampleSoon();
    }

    /// <summary>A sample when the table can give a CPU figure: now if the baseline is old enough, else soon.</summary>
    private void SampleSoon()
    {
        if (Interlocked.Exchange(ref _sampling, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                long wait = _baseline is null ? 0 : MinCpuWindow - (system.Now() - _baselineTaken);
                if (wait > 0) Thread.Sleep(TimeSpan.FromTicks(Math.Min(wait, FirstCpuDelay.Ticks)));
                Sample(details: true);
            }
            catch (Exception e) { Log.Error("processes: sample", e); }
            finally { Volatile.Write(ref _sampling, 0); }
            Changed?.Invoke();
        });
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (system.Now() > _wantedUntil) { StopTimer(); return; }
        }
        if (Interlocked.Exchange(ref _sampling, 1) == 1) return;
        try { Sample(details: true); }
        catch (Exception e) { Log.Error("processes: sample", e); }
        finally { Volatile.Write(ref _sampling, 0); }
        Changed?.Invoke();
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Stops sampling and forgets everything (the provider was switched off).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            StopTimer();
            _current = null;
            _baseline = null;
            _details.Clear();
        }
    }

    /// <summary>Takes a sample now (on the calling thread). CPU use is measured against the baseline, which moves on only
    /// once it's at least <see cref="MinCpuWindow"/> old.</summary>
    internal void Sample(bool details)
    {
        var records = system.Read();
        if (records is null) return;
        long now = system.Now();
        lock (_gate)
        {
            long window = now - _baselineTaken;
            bool hasCpu = _baseline is not null && window >= MinCpuWindow;
            double scale = hasCpu ? 100.0 / (window * Math.Max(1, system.Processors)) : 0;
            var list = new List<ProcessInfo>(records.Count);
            var cpuTimes = new Dictionary<ProcessStamp, long>(records.Count);
            foreach (var r in records)
            {
                var stamp = new ProcessStamp(r.Pid, r.CreateTime);
                cpuTimes[stamp] = r.CpuTime;
                double cpu = 0;
                if (hasCpu && r.Pid != 0)
                {
                    long before = _baseline!.TryGetValue(stamp, out long b) ? b : r.CpuTime;
                    cpu = Math.Clamp((r.CpuTime - before) * scale, 0, 100);
                }
                var facts = ProcessDetails.None;
                if (details && r.Pid != 0 && !_details.TryGetValue(stamp, out facts!))
                {
                    try { facts = system.Details(stamp); }
                    catch (Exception e) { Log.Info($"processes: details of pid {r.Pid} failed ({e.GetType().Name})"); facts = ProcessDetails.None; }
                    _details[stamp] = facts;
                }
                else if (!details) _details.TryGetValue(stamp, out facts!);
                list.Add(new ProcessInfo(stamp, r.ParentPid, r.SessionId, r.Name, r.PrivateBytes, cpu, facts ?? ProcessDetails.None));
            }
            if (details && _details.Count > cpuTimes.Count + 64)
                foreach (var gone in _details.Keys.Where(k => !cpuTimes.ContainsKey(k)).ToList()) _details.Remove(gone);
            if (_baseline is null || window >= MinCpuWindow)
            {
                _baseline = cpuTimes;
                _baselineTaken = now;
            }
            _current = new ProcessSample(list, now, hasCpu, details);
        }
    }

    /// <summary>Forgets a process the launcher just ended, so the list drops it before the next sample.</summary>
    internal void Forget(IReadOnlyCollection<ProcessStamp> ended)
    {
        lock (_gate)
        {
            if (_current is not { } sample || ended.Count == 0) return;
            _current = sample with { Processes = sample.Processes.Where(p => !ended.Contains(p.Stamp)).ToList() };
        }
        Changed?.Invoke();
    }
}

/// <summary>The real process list: <c>NtQuerySystemInformation</c>, and limited-rights queries for the details.</summary>
internal sealed class Win32ProcessSystem : IProcessSystem
{
    private byte[] _buffer = new byte[512 * 1024];
    private readonly SecurityIdentifier? _me = WindowsIdentity.GetCurrent().User;
    private string? _lastDamage;

    public int OwnPid { get; } = Environment.ProcessId;
    public int OwnSession { get; } = OwnSessionId();
    public int Processors { get; } = Environment.ProcessorCount;

    private static int OwnSessionId()
    {
        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    public long Now() => Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency;

    public IReadOnlyList<ProcessRecord>? Read()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var handle = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
            try
            {
                var address = handle.AddrOfPinnedObject();
                int status = NtQuerySystemInformation(SystemProcessInformation, address, _buffer.Length, out int needed);
                if (status == StatusInfoLengthMismatch)
                {
                    // Room for processes that start before the next call.
                    _buffer = new byte[Math.Max(needed, _buffer.Length) + needed / 4 + 8192];
                    continue;
                }
                if (status != 0) { Log.Info($"processes: NtQuerySystemInformation failed (0x{status:X8})"); return null; }
                var records = ProcessRecords.Parse(_buffer.AsSpan(0, Math.Min(Math.Max(needed, ProcessRecords.RecordSize), _buffer.Length)),
                    address.ToInt64(), out var damage);
                if (damage is not null && damage != _lastDamage) Log.Info($"processes: list damaged ({damage}); kept {records.Count}");
                _lastDamage = damage;
                return records;
            }
            finally { handle.Free(); }
        }
        return null;
    }

    public ProcessDetails Details(ProcessStamp process)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)process.Pid);
        if (h == IntPtr.Zero) return ProcessDetails.None;
        try
        {
            string? path = null;
            var text = new char[1024];
            int size = text.Length;
            if (QueryFullProcessImageName(h, 0, text, ref size)) path = new string(text, 0, size);
            var owner = ProcessOwner.Unknown;
            var elevation = ElevationState.Unknown;
            if (Native.OpenProcessToken(h, TokenQuery, out var token))
            {
                try
                {
                    owner = OwnerOf(token);
                    if (GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _))
                        elevation = elevated != 0 ? ElevationState.Yes : ElevationState.No;
                }
                finally { Native.CloseHandle(token); }
            }
            return new ProcessDetails(path, owner, elevation);
        }
        finally { Native.CloseHandle(h); }
    }

    private ProcessOwner OwnerOf(IntPtr token)
    {
        GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int needed);
        if (needed <= 0 || _me is null) return ProcessOwner.Unknown;
        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(token, TokenUser, buffer, needed, out _)) return ProcessOwner.Unknown;
            // TOKEN_USER starts with SID_AND_ATTRIBUTES, whose first field is the SID's address.
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer));
            return sid == _me ? ProcessOwner.Me : ProcessOwner.Other;
        }
        catch (ArgumentException) { return ProcessOwner.Unknown; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public KillResult Kill(ProcessStamp process)
    {
        var h = Native.OpenProcess(ProcessTerminate | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)process.Pid);
        if (h == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return error == ErrorInvalidParameter ? KillResult.Gone : error == ErrorAccessDenied ? KillResult.AccessDenied : KillResult.Failed;
        }
        try
        {
            if (!GetProcessTimes(h, out long created, out _, out _, out _) || created != process.StartTime) return KillResult.Gone;
            if (TerminateProcess(h, 1)) return KillResult.Ended;
            int error = Marshal.GetLastWin32Error();
            return error == ErrorAccessDenied ? KillResult.AccessDenied : KillResult.Failed;
        }
        finally { Native.CloseHandle(h); }
    }

    public void StartExplorer() =>
        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();

    private const int SystemProcessInformation = 5, StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint TokenQuery = 0x0008, ProcessTerminate = 0x0001;
    private const int TokenUser = 1, TokenElevation = 20, ErrorAccessDenied = 5, ErrorInvalidParameter = 87;

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, [Out] char[] name, ref int size);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
}
