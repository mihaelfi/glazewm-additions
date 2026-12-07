namespace GlazeLauncher;

/// <summary>What the launcher asks Windows about a window it remembers, and how it shows one (tests fake it).</summary>
internal interface IWindowStates
{
    bool Exists(long handle);
    bool IsVisible(long handle);
    /// <summary>Shows a hidden window (restored if it was minimized when hidden).</summary>
    void Show(long handle);
}

internal sealed class Win32WindowStates : IWindowStates
{
    public static readonly Win32WindowStates Instance = new();

    public bool Exists(long handle) => Native.IsWindow(new IntPtr(handle));
    public bool IsVisible(long handle) => Native.IsWindowVisible(new IntPtr(handle));

    public void Show(long handle)
    {
        var hwnd = new IntPtr(handle);
        Native.ShowWindow(hwnd, Native.IsIconic(hwnd) ? Native.SW_RESTORE : Native.SW_SHOW);
    }
}

/// <summary>
/// Windows their app hid (an app that "minimizes to the tray": Signal, Discord, Teams…). GlazeWM drops a hidden window
/// from its tree, so it was missing from the window list and its app looked closed. The launcher remembers each window
/// GlazeWM managed that leaves the tree while it still exists, hidden; it diffs the snapshots GlazeWM's events already
/// trigger, so nothing polls. Entries are checked again whenever they're read and dropped once the window is gone, shown
/// again or back in GlazeWM's tree. Windows hidden before the launcher started (or while GlazeWM was down) aren't known:
/// guessing a process's main window among its hidden ones isn't reliable, since tray apps keep several titled message
/// windows.
/// </summary>
internal sealed class HiddenWindows(IWindowStates states)
{
    /// <summary>The state given to a remembered window (<see cref="WmWindow.State"/>); its <see cref="WmWindow.Id"/> is
    /// empty, since GlazeWM's container is gone.</summary>
    public const string HiddenState = "hidden";
    private const int Cap = 32;

    private readonly Lock _gate = new();
    /// <summary>Oldest first.</summary>
    private readonly List<WmWindow> _hidden = [];
    private Dictionary<long, WmWindow> _managed = [];

    public IWindowStates States => states;

    public void Attach(GlazeClient glaze)
    {
        glaze.SnapshotRefreshed += Observe;
        glaze.ConnectionChanged += connected => { if (!connected) Disconnected(); };
    }

    /// <summary>A new GlazeWM's first tree is not a diff of the old one's (WindowRescue handles what a dead one left behind).</summary>
    internal void Disconnected()
    {
        lock (_gate) _managed = [];
    }

    internal void Observe(WmSnapshot snapshot)
    {
        var managed = new Dictionary<long, WmWindow>();
        foreach (var window in snapshot.Windows)
            if (window.Handle != 0) managed[window.Handle] = window;

        lock (_gate)
        {
            _hidden.RemoveAll(w => managed.ContainsKey(w.Handle));
            foreach (var (handle, window) in _managed)
            {
                if (managed.ContainsKey(handle) || !states.Exists(handle) || states.IsVisible(handle)) continue;
                _hidden.RemoveAll(w => w.Handle == handle);
                _hidden.Add(window with { Id = "", State = HiddenState, HasFocus = false, Shown = false, ShownOnTop = false });
                if (_hidden.Count > Cap) _hidden.RemoveAt(0);
                Log.Info($"window hidden by its app: {window.ProcessName} 0x{handle:X}");
            }
            _managed = managed;
        }
    }

    /// <summary>The remembered windows that are still there and still hidden, most recently hidden first.</summary>
    public IReadOnlyList<WmWindow> Current()
    {
        lock (_gate)
        {
            if (_hidden.Count == 0) return [];
            _hidden.RemoveAll(w => !states.Exists(w.Handle) || states.IsVisible(w.Handle));
            var list = new List<WmWindow>(_hidden);
            list.Reverse();
            return list;
        }
    }

    public void Forget(long handle)
    {
        lock (_gate) _hidden.RemoveAll(w => w.Handle == handle);
    }
}
