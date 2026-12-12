namespace GlazeLauncher;

/// <summary>
/// The last few windows the user really worked in, for "Return to recent windows" (roadmap W2): in memory only, at most
/// <see cref="Capacity"/> distinct windows, most recent first, and only while <c>windowActions.recentWindows</c> is on.
/// A window counts once it has held the focus for <see cref="Settle"/> and the focus moves on, so a launcher-driven hop
/// (GlazeWM focusing a window on the way to another workspace), a bounce or an overlay never does. The launcher's own
/// windows (the launcher, its preview, the focus border) are ignored. Nothing is polled: the time a window held the focus
/// is worked out when the next focus event arrives. Titles aren't kept; rows take them from GlazeWM's live snapshot.
/// </summary>
internal sealed class FocusHistory
{
    public const int Capacity = 10;
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    /// <summary>A window as remembered: its handle, the process that owned it, and GlazeWM's id for it when known. A handle
    /// reused by another process or another GlazeWM window doesn't match any more.</summary>
    internal readonly record struct Visit(long Handle, int ProcessId, string? WindowId);

    private readonly Func<DateTime> _now;
    private readonly Func<long, int> _processOf;
    private readonly Lock _gate = new();
    private readonly List<Visit> _visits = [];
    private Visit? _current;
    private DateTime _since;
    private bool _enabled;

    /// <param name="processOf">The process that owns a window handle now; 0 when the window is gone.</param>
    /// <param name="now">The clock (UTC); tests pass a fake one.</param>
    public FocusHistory(Func<long, int> processOf, Func<DateTime>? now = null)
    {
        _processOf = processOf;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>Off forgets everything and stops recording.</summary>
    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set
        {
            lock (_gate)
            {
                if (_enabled == value) return;
                _enabled = value;
                if (!value) ClearLocked();
            }
        }
    }

    /// <summary>The launcher's own process: its windows never count.</summary>
    public int OwnProcessId { get; init; } = Environment.ProcessId;

    /// <summary>Whether a window is private (an InPrivate or Incognito browser window): true, false, or null while it isn't
    /// known yet. A private one is never remembered; only one known not to be private is listed.</summary>
    public Func<WmWindow, bool?>? Privacy { get; init; }

    /// <summary>GlazeWM's focus moved to <paramref name="handle"/> (0: a workspace with no window). <paramref name="wm"/> is the
    /// snapshot at that moment, for GlazeWM's id of the window.</summary>
    public void Focused(long handle, WmSnapshot wm)
    {
        if (!Enabled) return;
        int pid = handle == 0 ? 0 : _processOf(handle);
        if (handle != 0 && (pid == 0 || pid == OwnProcessId)) return;
        var window = handle == 0 ? null : wm.Windows.FirstOrDefault(w => w.Handle == handle);
        if (window is not null && Privacy?.Invoke(window) == true) handle = 0; // left it, but don't remember where to
        var now = _now();
        lock (_gate)
        {
            if (!_enabled) return;
            if (_current is { } current && handle != 0 && current.Handle == handle) return; // a repeat
            if (_current is { } left && now - _since >= Settle) Remember(left);
            _current = handle == 0 ? null : new Visit(handle, pid, window?.Id);
            _since = now;
        }
    }

    private void Remember(Visit visit)
    {
        _visits.RemoveAll(v => v.Handle == visit.Handle);
        _visits.Insert(0, visit);
        if (_visits.Count > Capacity) _visits.RemoveRange(Capacity, _visits.Count - Capacity);
    }

    /// <summary>The remembered windows that are still the same live windows, most recent first, without the one that has
    /// the focus now. Gone or reused handles are dropped on the way.</summary>
    public IReadOnlyList<WmWindow> Recent(WmSnapshot wm)
    {
        var list = new List<WmWindow>(Capacity);
        lock (_gate)
        {
            if (!_enabled) return list;
            for (int i = 0; i < _visits.Count; i++)
            {
                var visit = _visits[i];
                var window = Live(visit, wm);
                if (window is null)
                {
                    _visits.RemoveAt(i--);
                    continue;
                }
                if (_current?.Handle == visit.Handle || Privacy is not null && Privacy(window) != false) continue;
                list.Add(window);
            }
        }
        return list;
    }

    /// <summary>The window if it's still the one that was remembered: listed by GlazeWM under the same id, owned by the
    /// same process.</summary>
    private WmWindow? Live(Visit visit, WmSnapshot wm)
    {
        var window = wm.Windows.FirstOrDefault(w => w.Handle == visit.Handle);
        if (window is null || visit.WindowId is { } id && window.Id != id) return null;
        return _processOf(visit.Handle) == visit.ProcessId ? window : null;
    }

    /// <summary>Enter on a recent row: is it still that window? Forgets it when not.</summary>
    public bool StillThere(WmWindow window, WmSnapshot wm)
    {
        lock (_gate)
        {
            int index = _visits.FindIndex(v => v.Handle == window.Handle);
            if (index < 0) return false;
            if (Live(_visits[index], wm) is not null) return true;
            _visits.RemoveAt(index);
            return false;
        }
    }

    /// <summary>Forgets everything (GlazeWM disconnected, the session was locked, the user asked).</summary>
    public void Clear()
    {
        lock (_gate) ClearLocked();
    }

    private void ClearLocked()
    {
        _visits.Clear();
        _current = null;
    }

    /// <summary>How many windows it remembers (for the log and tests); never which.</summary>
    public int Count
    {
        get { lock (_gate) return _visits.Count; }
    }
}
