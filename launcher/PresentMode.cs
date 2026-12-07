using System.Diagnostics;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>
/// Present mode: while it's on, each recognised key press shows on a large overlay (<see cref="PresentOverlay"/>) with
/// its description, so people watching a demo see what was pressed and what it did. Keys come from present mode's own
/// low-level hooks (<see cref="InputHooks"/>), installed only while it's on; they're matched on the hook thread against
/// <see cref="PresentCatalog"/> (GlazeWM's real config, the launcher's keys, the Windows list) and anything else is
/// dropped there: typing never shows, is never kept and is never logged. It always starts off: the tray menu or the
/// settings window turns it on for this run. UI thread, except where noted.
/// </summary>
internal sealed class PresentMode
{
    /// <summary>The launcher window counts as open this long after it hid, so the Enter or Esc that closed it still
    /// matches its own keys (the hook thread may see the key after the window has already handled it).</summary>
    private const long LauncherGraceMs = 400;

    private readonly GlazeClient _glaze;
    private readonly SettingsStore _settings;
    private readonly Func<string?> _launcherHotkey;
    private readonly Dispatcher _dispatcher;
    private readonly KeyCatalogCache _cache = new();
    private readonly LineQueue _queue = new(PresentModeSettings.DefaultMaxLines);
    private readonly OutcomeTracker _outcomes = new();
    private readonly DispatcherTimer _idle;
    private readonly Dictionary<string, string> _appNames = new(StringComparer.OrdinalIgnoreCase);
    private InputHooks? _hooks;
    private PresentOverlay? _overlay;
    private PresentBadge? _badge;
    private ClickRipples? _ripples;
    private WmMonitor? _placedOn;
    private readonly DispatcherTimer _displaysTimer;
    private List<DisplayInfo> _displays = [];
    /// <summary>The chosen display's area while one is used (ripples only show there); null while following focus.</summary>
    private PixelRect? _fixedArea;
    private (string Text, long At)? _lastRun;

    // Read on the hook thread.
    private volatile PresentCatalog _catalog = PresentCatalog.Empty;
    private volatile string? _mode;
    private volatile bool _connected;
    private volatile bool _launcherVisible;
    /// <summary>When the launcher window last hid (<see cref="Environment.TickCount64"/>); null-like until it first does.</summary>
    private long _launcherHiddenAt = NeverHidden;
    private const long NeverHidden = -1;
    private volatile bool _windowsShortcuts = true;
    private volatile bool _on;

    public PresentMode(GlazeClient glaze, SettingsStore settings, Func<string?> launcherHotkey, Dispatcher dispatcher)
    {
        _glaze = glaze;
        _settings = settings;
        _launcherHotkey = launcherHotkey;
        _dispatcher = dispatcher;
        _idle = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _idle.Tick += (_, _) => OnIdle();
        // Displays come and go: list them again once they settle (as the launcher window does), then move the overlay.
        _displaysTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(1200) };
        _displaysTimer.Tick += (_, _) => { _displaysTimer.Stop(); OnDisplaysChanged(); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => dispatcher.BeginInvoke(RestartDisplaysTimer);
        _connected = glaze.IsConnected;

        glaze.ConnectionChanged += connected =>
        {
            _connected = connected;
            // A GlazeWM that (re)started installed its keyboard hook after ours, and it swallows the keys it binds.
            if (connected) _hooks?.Reinstall();
        };
        glaze.BindingModesChanged += modes => _mode = ActiveMode(modes, _settings.Current.GlazeSignalMode);
        glaze.EventReceived += type =>
        {
            if (type == "user_config_changed" && _on) RebuildSoon();
            if (type.StartsWith("monitor_", StringComparison.Ordinal) && _on) dispatcher.BeginInvoke(RestartDisplaysTimer);
        };
        glaze.SnapshotRefreshed += snapshot => { if (_on) dispatcher.BeginInvoke(() => OnSnapshot(snapshot)); };
        settings.Changed += s => dispatcher.BeginInvoke(() => Apply(s));
    }

    public bool IsOn => _on;

    /// <summary>Present mode turned on or off (UI thread).</summary>
    public event Action? Changed;

    /// <summary>GlazeWM's binding mode whose keys apply: the first active one, except the launcher's signal mode (only
    /// on for an instant, and hidden from the catalog).</summary>
    internal static string? ActiveMode(IReadOnlyList<string> modes, string? signalMode)
    {
        var first = modes.Count > 0 ? modes[0] : null;
        return first is null || string.Equals(first, signalMode?.Trim(), StringComparison.OrdinalIgnoreCase) ? null : first;
    }

    public void Toggle() => SetOn(!_on);

    public void SetOn(bool on)
    {
        if (on == _on) return;
        if (on) TurnOn(); else TurnOff();
        Changed?.Invoke();
    }

    /// <summary>The launcher window was shown or hidden.</summary>
    public void LauncherVisibilityChanged(bool visible)
    {
        if (!visible) Interlocked.Exchange(ref _launcherHiddenAt, Environment.TickCount64);
        _launcherVisible = visible;
    }

    /// <summary>The launcher ran a result's action (UI thread). Only the names of apps, windows (the app, never the
    /// title), commands, keys and workspaces may show; never clipboard text, files, folders, tabs or plugin rows.</summary>
    public void LauncherRan(ResultItem item, ResultAction action)
    {
        if (!_on || !(_settings.Current.PresentMode.Outcome)) return;
        var text = SafeName(item);
        long now = Environment.TickCount64;
        if (_outcomes.Waiting)
        {
            if (_outcomes.OnLauncherRun(text, now) is { } result) ShowOutcome(result.LineId, result.Text);
        }
        else if (text is not null) _lastRun = (text, now);
    }

    internal static string? SafeName(ResultItem item)
    {
        var key = item.UsageKey;
        if (key.StartsWith("app:", StringComparison.Ordinal) || key.StartsWith("cmd:", StringComparison.Ordinal)
            || key.StartsWith("key:", StringComparison.Ordinal))
            return item.Title;
        if (key.StartsWith("win:", StringComparison.Ordinal)) return Capitalize(key["win:".Length..]);
        return null;
    }

    private void TurnOn()
    {
        var s = _settings.Current;
        _on = true;
        _windowsShortcuts = s.PresentMode.WindowsShortcuts;
        _mode = null;
        RebuildSoon();
        _overlay ??= new PresentOverlay(() => Motion.On(_settings.Current));
        _badge ??= new PresentBadge();
        _ripples ??= new ClickRipples(() => Motion.On(_settings.Current));
        _overlay.Configure(s.PresentMode);
        _queue.MaxLines = s.PresentMode.MaxLines;
        _displays = Displays.List();
        _placedOn = null;
        PlaceOnCurrentMonitor();
        _hooks = new InputHooks(OnChord, OnClick);
        _hooks.Mouse = s.PresentMode.ClickRipple;
        bool hooked = _hooks.Start();
        Log.Info(hooked ? "present mode: on (keyboard hook installed" + (s.PresentMode.ClickRipple ? ", mouse hook installed)" : ")")
            : "present mode: on, but Windows refused the keyboard hook");
        Notice(hooked ? "Present mode on" : "Present mode: Windows refused the keyboard hook");
    }

    private void TurnOff()
    {
        _on = false;
        _hooks?.Stop();
        _hooks = null;
        _outcomes.Cancel();
        _lastRun = null;
        Log.Info("present mode: off (hooks removed)");
        _badge?.Hide();
        Notice("Present mode off");
        _idle.Stop();
        _idle.Interval = TimeSpan.FromSeconds(1.2);
        _idle.Start();
    }

    /// <summary>Re-reads GlazeWM's config (only when it changed) and rebuilds the catalog, off the UI thread.</summary>
    private void RebuildSoon()
    {
        var s = _settings.Current;
        var hotkey = _launcherHotkey();
        Task.Run(() =>
        {
            try
            {
                _cache.Refresh(s.GlazeSignalMode);
                _catalog = new PresentCatalog(_cache.Glaze, KeyCatalog.LauncherKeys(s, hotkey),
                    s.PresentMode.WindowsShortcuts ? PresentCatalog.WindowsShortcuts : []);
            }
            catch (Exception e) { Log.Error("present mode: catalog", e); }
        });
    }

    private void Apply(LauncherSettings s)
    {
        if (!_on) return;
        _windowsShortcuts = s.PresentMode.WindowsShortcuts;
        _overlay?.Configure(s.PresentMode);
        _queue.Clear();
        _queue.MaxLines = s.PresentMode.MaxLines;
        if (_hooks is not null) _hooks.Mouse = s.PresentMode.ClickRipple;
        _displays = Displays.List();
        _placedOn = null;
        PlaceOnCurrentMonitor();
        RebuildSoon();
    }

    // ---- input (hook thread) ----------------------------------------------------------------------------------------

    /// <summary>Debug helper (pipe only, <c>present:key:Alt+H</c>): a chord as if pressed, through the same matching as a
    /// real key. Synthetic keys from other tools are dropped, so this is how scripts check the overlay.</summary>
    internal void DebugPress(string combo)
    {
        var parsed = PresentKeys.Parse(combo.Split('+'));
        if (parsed.Count == 1) OnChord(parsed[0].Chord);
        else Log.Info("present mode: debug key not understood");
    }

    /// <summary>Debug helper (pipe only, <c>present:click:x,y</c>): a click ripple at a screen point.</summary>
    internal void DebugClick(int x, int y) => OnClick(MouseButton.Left, x, y);

    private void OnChord(Chord chord)
    {
        if (!_on) return;
        bool launcherOpen = LauncherCounts(_launcherVisible, Interlocked.Read(ref _launcherHiddenAt), Environment.TickCount64);
        var hit = _catalog.Match(chord, new PresentState(_mode, launcherOpen, _connected, _windowsShortcuts));
        // Anything the catalog doesn't know ends here: it never reaches the UI thread.
        if (hit is null) return;
        _dispatcher.BeginInvoke(() => OnHit(hit));
    }

    /// <summary>The launcher's own keys count: it's showing, or it hid within the last <see cref="LauncherGraceMs"/>.</summary>
    internal static bool LauncherCounts(bool visible, long hiddenAt, long now) =>
        visible || hiddenAt != NeverHidden && now - hiddenAt is >= 0 and <= LauncherGraceMs;

    private void OnClick(MouseButton button, int x, int y)
    {
        if (_on) _dispatcher.BeginInvoke(() => { if (_on && _settings.Current.PresentMode.ClickRipple && Displays.RippleShows(_fixedArea, x, y)) _ripples?.Show(button, x, y); });
    }

    // ---- lines (UI thread) ------------------------------------------------------------------------------------------

    private void OnHit(PresentHit hit)
    {
        if (!_on || _overlay is null) return;
        long now = Environment.TickCount64;
        PlaceOnCurrentMonitor();
        var (line, repeated, dropped) = _queue.Push(hit, now);
        if (repeated) _overlay.Repeat(line);
        else _overlay.Add(line, dropped);
        RestartIdle();

        if (!_settings.Current.PresentMode.Outcome) return;
        if (hit.Entry.Outcome == PresentOutcome.LauncherRun && _lastRun is { } run && now - run.At <= _outcomes.WindowMs)
        {
            // The launcher handled the key before the hook thread got to it.
            _lastRun = null;
            ShowOutcome(line.Id, run.Text);
            return;
        }
        _lastRun = null;
        if (line.Outcome is null) _outcomes.Expect(line.Id, hit.Entry.Outcome, _glaze.Snapshot, now);
    }

    private void Notice(string text)
    {
        if (_overlay is null) return;
        PlaceOnCurrentMonitor();
        var (line, dropped) = _queue.Notice(text, Environment.TickCount64);
        _overlay.Add(line, dropped);
        RestartIdle();
    }

    private void RestartIdle()
    {
        _idle.Stop();
        // "Keep until the next key": no fade, unless only notices show ("Present mode on" with no key after it).
        if (_settings.Current.PresentMode.IdleDelay(onlyNotices: _queue.Lines.All(l => l.Hit is null)) is not { } delay) return;
        _idle.Interval = delay;
        _idle.Start();
    }

    private void OnIdle()
    {
        _idle.Stop();
        _queue.Clear();
        _outcomes.Cancel();
        _overlay?.FadeOut(() =>
        {
            if (_on) return;
            _overlay?.Hide();
        });
    }

    private void OnSnapshot(WmSnapshot snapshot)
    {
        if (!_on || !_outcomes.Waiting) return;
        if (_outcomes.OnSnapshot(snapshot, Environment.TickCount64, AppName) is { } result) ShowOutcome(result.LineId, result.Text);
    }

    private void ShowOutcome(int lineId, string text)
    {
        if (_queue.Lines.FirstOrDefault(l => l.Id == lineId) is not { } line) return;
        line.Outcome = text;
        _overlay?.ShowOutcome(line);
    }

    /// <summary>An app's name for the outcome: its exe's description ("Firefox", "Windows Terminal"), else its process
    /// name. Never the window title.</summary>
    private string AppName(WmWindow window)
    {
        if (_appNames.TryGetValue(window.ProcessName, out var cached)) return cached;
        string name = Capitalize(window.ProcessName);
        try
        {
            var (exe, _) = Native.GetProcessIdentity((IntPtr)window.Handle);
            if (exe is not null && FileVersionInfo.GetVersionInfo(exe).FileDescription is { Length: > 0 } description) name = description.Trim();
        }
        catch (Exception) { /* the process name will do */ }
        return _appNames[window.ProcessName] = name;
    }

    private static string Capitalize(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];

    // ---- placement ---------------------------------------------------------------------------------------------------

    /// <summary>Moves the overlay and the badge to the monitor you're on (the foreground window's, or the cursor's),
    /// when that changed.</summary>
    private void PlaceOnCurrentMonitor()
    {
        if (_overlay is null) return;
        var monitor = CurrentMonitor();
        if (monitor is null) return;
        if (_placedOn is { } placed && placed.X == monitor.X && placed.Y == monitor.Y && placed.Width == monitor.Width
            && placed.Height == monitor.Height && placed.Scale == monitor.Scale && _overlay.IsVisible)
        {
            return;
        }
        _placedOn = monitor;
        _overlay.PlaceOn(monitor);
        if (_on) _badge?.PlaceOn(monitor);
    }

    private WmMonitor? CurrentMonitor()
    {
        var (chosen, _) = Displays.Resolve(_settings.Current.PresentMode.Display, _displays);
        _fixedArea = chosen?.Bounds;
        if (chosen is not null) return chosen.ToMonitor();
        var foreground = Native.GetForegroundWindow();
        var snapshot = _glaze.Snapshot;
        if (snapshot.Monitors.Count > 0 && WorkspaceGroups.TargetMonitor(snapshot, foreground) is { } target) return target;
        // Without GlazeWM: the foreground window's monitor (or the cursor's), from Windows.
        IntPtr handle;
        if (foreground != IntPtr.Zero) handle = Native.MonitorFromWindow(foreground, Native.MONITOR_DEFAULTTONEAREST);
        else
        {
            Native.GetCursorPos(out var cursor);
            handle = Native.MonitorFromPoint(cursor, Native.MONITOR_DEFAULTTONEAREST);
        }
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(handle, ref info)) return null;
        var r = info.rcMonitor;
        return new WmMonitor(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, ClickThroughWindow.ScaleAt(r.Left + 1, r.Top + 1), true);
    }

    private void RestartDisplaysTimer()
    {
        if (!_on) return;
        _displaysTimer.Stop();
        _displaysTimer.Start();
    }

    private void OnDisplaysChanged()
    {
        if (!_on) return;
        _displays = Displays.List();
        _placedOn = null;
        PlaceOnCurrentMonitor();
    }

    public void Dispose()
    {
        _on = false;
        _hooks?.Stop();
        _ripples?.Close();
    }
}
