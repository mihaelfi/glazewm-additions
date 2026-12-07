using System.Collections.Concurrent;

namespace GlazeLauncher;

internal static class Paths
{
    private static string? _dataDir;

    public static string DataDir => _dataDir ??= Created(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlazeLauncher"));

    /// <summary>Points the data folder elsewhere (tests), so nothing touches the real one.</summary>
    internal static void UseDataDir(string dir) => _dataDir = Created(dir);

    private static string Created(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string File(string name) => Path.Combine(DataDir, name);
}

/// <summary>Tiny append-only log in %LOCALAPPDATA%\GlazeLauncher\launcher.log (trimmed at startup).</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static string LogPath => Paths.File("launcher.log");
    /// <summary>Past this size the log starts over (the previous one is kept as <c>launcher.log.1</c>).</summary>
    internal static long MaxBytes { get; set; } = 512 * 1024; // tests make it small
    private const int CheckEvery = 200;
    private static int _sinceCheck;

    /// <summary>At start, a log past <see cref="MaxBytes"/> becomes <c>launcher.log.1</c>, as during a session: the
    /// previous run's last lines (a crash the supervisor restarted after) stay readable.</summary>
    public static void Init()
    {
        lock (Gate) RollOver();
    }

    /// <summary>The launcher runs for weeks: every <see cref="CheckEvery"/> lines, a log past <see cref="MaxBytes"/>
    /// becomes <c>launcher.log.1</c> (replacing the older one) and a new log starts. Called under the lock.</summary>
    private static void RollOverIfLarge()
    {
        if (++_sinceCheck < CheckEvery) return;
        _sinceCheck = 0;
        RollOver();
    }

    private static void RollOver()
    {
        var fi = new FileInfo(LogPath);
        try
        {
            if (fi.Exists && fi.Length > MaxBytes) File.Move(fi.FullName, fi.FullName + ".1", overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg, Exception? e = null) => Write("ERROR", e is null ? msg : $"{msg}: {e}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                RollOverIfLarge();
                System.IO.File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {msg}{Environment.NewLine}");
            }
        }
        catch { /* logging must never throw */ }
    }
}

/// <summary>
/// Work started and not awaited (fire and forget). A failure is logged at once, named by <c>what</c>, instead of surfacing
/// later as an anonymous unobserved task exception, or not at all. Cancellation is not a failure.
/// </summary>
internal static class Background
{
    public static void Run(string what, Action work) => Run(what, () => { work(); return Task.CompletedTask; });

    public static void Run(string what, Func<Task> work) => _ = Task.Run(async () =>
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Error(what, e); }
    });
}

/// <summary>
/// A single STA thread for shell COM work (AppsFolder enumeration, icon extraction, Explorer tabs). Work the user is
/// waiting for (an Enter on an Explorer tab or folder) is posted as <c>urgent</c> and runs before the queued background
/// work (icon loads, scans), so it never waits behind hundreds of icons.
/// </summary>
internal sealed class StaWorker
{
    private readonly Lock _gate = new();
    private readonly Queue<Action> _urgent = new(), _normal = new();
    private readonly SemaphoreSlim _ready = new(0);

    public StaWorker(string name)
    {
        var t = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private void Run()
    {
        while (true)
        {
            _ready.Wait();
            Action work;
            lock (_gate) work = _urgent.Count > 0 ? _urgent.Dequeue() : _normal.Dequeue();
            try { work(); }
            catch (Exception e) { Log.Error("sta worker", e); }
        }
    }

    public void Post(Action work, bool urgent = false)
    {
        lock (_gate) (urgent ? _urgent : _normal).Enqueue(work);
        _ready.Release();
    }

    public Task<T> Invoke<T>(Func<T> work, bool urgent = false)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception e) { tcs.SetException(e); }
        }, urgent);
        return tcs.Task;
    }
}
