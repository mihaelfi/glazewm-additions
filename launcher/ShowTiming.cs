using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlazeLauncher;

/// <summary>
/// Times the steps of opening the launcher and says where a slow open went: each step's milliseconds, the UI thread's own
/// CPU time (much less than the total means it waited: disk, paging, another process, a lock), the page faults (pages
/// read back after Windows trimmed the idle launcher) and full garbage collections. Logged only when an open took
/// <see cref="SlowAfter"/> or more; <see cref="Last"/> keeps the latest one for the <c>debug:showtiming</c> pipe command.
/// </summary>
internal sealed class ShowTiming
{
    /// <summary>A normal open takes about 80 ms from the signal to the first frame.</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromMilliseconds(100);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<(string Name, long Ms)> _steps = [];
    private long _last;
    private readonly long _cpuStart = ThreadCpu.CurrentMs();
    private readonly long _faultsStart = ThreadCpu.PageFaults();
    private readonly int _fullGcsStart = GC.CollectionCount(2);

    /// <summary>The latest report per kind ("show", "hide"), slow or not.</summary>
    public static IReadOnlyDictionary<string, string> Latest => _latest;
    private static readonly Dictionary<string, string> _latest = [];

    public void Step(string name)
    {
        long now = _clock.ElapsedMilliseconds;
        _steps.Add((name, now - _last));
        _last = now;
    }

    /// <summary>Ends the timing; returns the report line when it was slow, else null (UI thread).</summary>
    public string? Finish(string what)
    {
        long total = _clock.ElapsedMilliseconds;
        var report = Describe(what, total, _steps, ThreadCpu.CurrentMs() - _cpuStart, ThreadCpu.PageFaults() - _faultsStart,
            GC.CollectionCount(2) - _fullGcsStart);
        _latest[what] = report;
        return total >= SlowAfter.TotalMilliseconds ? "slow " + report : null;
    }

    /// <summary>"show: 2195 ms (front 2, refresh 41, show 2140, render 10; UI thread CPU 40 ms, 1234 page faults)": steps
    /// under 1 ms are left out, and no full collection isn't mentioned.</summary>
    internal static string Describe(string what, long totalMs, IEnumerable<(string Name, long Ms)> steps, long cpuMs, long pageFaults, int fullGcs)
    {
        var parts = steps.Where(s => s.Ms > 0).Select(s => $"{s.Name} {s.Ms}").ToList();
        var detail = parts.Count > 0 ? string.Join(", ", parts) + "; " : "";
        var gcs = fullGcs > 0 ? $", {fullGcs} full GC" : "";
        return $"{what}: {totalMs} ms ({detail}UI thread CPU {cpuMs} ms, {pageFaults} page faults{gcs})";
    }
}

/// <summary>The current thread's CPU time and the process's page-fault count, for <see cref="ShowTiming"/>.</summary>
internal static class ThreadCpu
{
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

    /// <summary>Kernel plus user time of the calling thread, in milliseconds.</summary>
    public static long CurrentMs() =>
        GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? (kernel + user) / 10_000 : 0;

    public static long PageFaults()
    {
        var counters = new ProcessMemoryCounters { cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        return GetProcessMemoryInfo(Native.GetCurrentProcess(), ref counters, counters.cb) ? counters.PageFaultCount : 0;
    }
}
