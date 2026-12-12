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
    /// reused by another process or another GlazeWM window doesn't match any more. <paramref name="Item"/>: the tab or
    /// document that was in front in it (W4), when a plugin said so.</summary>
    internal readonly record struct Visit(long Handle, int ProcessId, string? WindowId, ItemRef? Item = null);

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
            if (_current is not { } current || handle == 0 || current.Handle != handle) // not a repeat
            {
                if (_current is { } left && now - _since >= Settle) Remember(left);
                _current = handle == 0 ? null : new Visit(handle, pid, window?.Id);
                _since = now;
            }
            // An item the plugin named just before its window got the focus.
            if (_pending is { } pending && _current is { } now2 && now2.ProcessId == pending.ProcessId && now - pending.At <= JoinWindow)
            {
                _pending = null;
                Apply(pending.Item, now);
            }
            else if (_pending is { } stale && now - stale.At > JoinWindow) _pending = null;
        }
    }

    // ---- exact items (W4): the tab or document in front of a remembered window ----

    /// <summary>How long an item the plugin names waits for its window to get the focus (the two events race).</summary>
    public static readonly TimeSpan JoinWindow = TimeSpan.FromMilliseconds(300);

    /// <summary>Also remember which tab or document was in front (<c>windowActions.recentItems</c>); off forgets them.</summary>
    public bool ItemsEnabled
    {
        get { lock (_gate) return _items; }
        set
        {
            lock (_gate)
            {
                if (_items == value) return;
                _items = value;
                if (value) return;
                _visits.RemoveAll(v => v.Item is not null);
                if (_current is { } current) _current = current with { Item = null };
                _pending = null;
            }
        }
    }

    private bool _items;
    private (ItemRef Item, int ProcessId, DateTime At)? _pending;

    /// <summary>A plugin says the user brought <paramref name="item"/> to the front in a window of process
    /// <paramref name="processId"/> (an accepted, deliberate <c>item/activated</c>). It joins the window that has the focus
    /// when that's the plugin's process, or the next one within <see cref="JoinWindow"/>; otherwise it's dropped. Switching
    /// to another item in the same window ends the visit of the one before, as a window change does.</summary>
    public void ItemActivated(ItemRef item, int processId)
    {
        var now = _now();
        lock (_gate)
        {
            if (!_enabled || !_items) return;
            if (_current is { } current && current.ProcessId == processId) Apply(item, now);
            else _pending = (item, processId, now);
        }
    }

    private void Apply(ItemRef item, DateTime now)
    {
        if (_current is not { } current) return;
        if (current.Item is null)
        {
            _current = current with { Item = item };
            return;
        }
        if (current.Item.Key == item.Key) return;
        if (now - _since >= Settle) Remember(current);
        _current = current with { Item = item };
        _since = now;
    }

    private void Remember(Visit visit)
    {
        if (visit.Item is null && _visits.FindIndex(v => v.Handle == visit.Handle && v.Item is not null) is >= 0 and var known)
        {
            // The window again, its item not said this time: its latest item stands for it.
            var latest = _visits[known];
            _visits.RemoveAt(known);
            _visits.Insert(0, latest);
            return;
        }
        // An exact item replaces the window's plain entry; the same item or the same plain window only moves up.
        _visits.RemoveAll(v => v.Handle == visit.Handle && (v.Item is null || v.Item.Key == visit.Item?.Key));
        _visits.Insert(0, visit);
        if (_visits.Count > Capacity) _visits.RemoveRange(Capacity, _visits.Count - Capacity);
    }

    /// <summary>The remembered windows that are still the same live windows, most recent first, without the one that has
    /// the focus now. Gone or reused handles are dropped on the way.</summary>
    public IReadOnlyList<WmWindow> Recent(WmSnapshot wm) => Entries(wm).Select(e => e.Window).ToList();

    /// <summary>As <see cref="Recent"/>, with the exact item of each visit when one is known. Another item of the window in
    /// front is listed (a tab switch in one window); the visit in front itself isn't.</summary>
    public IReadOnlyList<RecentEntry> Entries(WmSnapshot wm)
    {
        var list = new List<RecentEntry>(Capacity);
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
                if (Privacy is not null && Privacy(window) != false) continue;
                if (_current is { } current && current.Handle == visit.Handle
                    && (visit.Item is null || current.Item is null || current.Item.Key == visit.Item.Key)) continue;
                list.Add(new RecentEntry(window, visit.Item));
            }
        }
        return list;
    }

    /// <summary>Forgets an item that's gone (its tab was closed): its visit stays as the plain window, if that's new.</summary>
    public void ForgetItem(ItemRef item)
    {
        lock (_gate)
        {
            int index = _visits.FindIndex(v => v.Item?.Key == item.Key);
            if (index < 0) return;
            var plain = _visits[index] with { Item = null };
            _visits.RemoveAt(index);
            if (!_visits.Any(v => v.Handle == plain.Handle)) _visits.Insert(index, plain);
        }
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
        _pending = null;
    }

    /// <summary>How many windows it remembers (for the log and tests); never which.</summary>
    public int Count
    {
        get { lock (_gate) return _visits.Count; }
    }
}

/// <summary>A plugin item as remembered (W4): the plugin, its connection (a reconnect is a new one, so an id from before
/// never matches), the search, the item's id and its profile key. Nothing about its title or address is kept.</summary>
internal sealed record ItemRef(string PluginId, long Instance, string Search, string Item, string? Profile)
{
    public string Key => $"{PluginId}#{Instance}:{Search}:{Item}|{Profile}";
}

/// <summary>A remembered visit as listed: the live window, and the exact item when known.</summary>
internal readonly record struct RecentEntry(WmWindow Window, ItemRef? Item);
