namespace GlazeLauncher;

/// <summary>What a path is on disk.</summary>
internal enum PathState { Missing, File, Folder }

/// <summary>
/// Whether files and folders exist, answered from a cache and checked in the background, never on the caller's (UI)
/// thread. A check of a path on an unreachable server can take the network timeout (tens of seconds); it runs on a
/// thread of its own, so it holds back nothing else. <see cref="Changed"/> fires (on a background thread) when a check
/// finds something the caller would show differently.
/// </summary>
internal sealed class PathExistence(Func<string, PathState>? check = null, Func<string, bool>? isNetwork = null)
{
    /// <summary>How long an answer is used before it's checked again (still answered from the cache meanwhile).</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);
    private const int MaxEntries = 500;

    private readonly Func<string, PathState> _check = check ?? Real;
    private readonly Func<string, bool> _isNetwork = isNetwork ?? NetworkPath.Is;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (PathState State, DateTime At)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _checking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Test seam: the current time.</summary>
    internal Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    public event Action? Changed;

    /// <summary>The last known state, or null when the path hasn't been checked yet. Starts a check in the background
    /// when there's no answer or it's older than <see cref="Fresh"/>. Never blocks.</summary>
    public PathState? Get(string path)
    {
        lock (_gate)
        {
            bool known = _known.TryGetValue(path, out var entry);
            if ((!known || Clock() - entry.At > Fresh) && _checking.Add(path))
            {
                // A network path gets a thread of its own: an unreachable server must not tie up the thread pool.
                var options = _isNetwork(path) ? TaskCreationOptions.LongRunning : TaskCreationOptions.None;
                Task.Factory.StartNew(() => Check(path), CancellationToken.None, options, TaskScheduler.Default);
            }
            return known ? entry.State : null;
        }
    }

    private void Check(string path)
    {
        PathState state;
        try { state = _check(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            state = PathState.Missing;
        }

        bool changed;
        lock (_gate)
        {
            _checking.Remove(path);
            bool known = _known.TryGetValue(path, out var old);
            // Not known before and missing now: nothing new to show.
            changed = known ? old.State != state : state != PathState.Missing;
            if (!known && _known.Count >= MaxEntries) _known.Clear();
            _known[path] = (state, Clock());
        }
        if (changed) Changed?.Invoke();
    }

    private static PathState Real(string path) =>
        Directory.Exists(path) ? PathState.Folder : File.Exists(path) ? PathState.File : PathState.Missing;
}
