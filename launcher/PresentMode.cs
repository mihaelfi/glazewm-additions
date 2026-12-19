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
    internal const int PauseHotkeyId = 0x4C33;
    internal IntPtr HotkeyWindow { get; init; }
    private string _registered = "";
    private volatile bool _paused;
    private int _epoch, _rebuild;
    private long _invocation;
    private PresentHit? _last, _beforeLauncher;
    private PresentModeSettings? _applied;
    private bool _preview, _missing, _keyboardFailed;
    private readonly List<(EventWaitHandle Signal, RegisteredWaitHandle Wait)> _bar = [];

    // Session-local, payload-free signals. Zebar cannot supply captions, IDs or commands.
    private void WatchBar()
    {
        bool watch = Active && _settings.Current.PresentMode.BarActions;
        if (watch == (_bar.Count > 0)) return;
        foreach (var (signal, wait) in _bar)
        {
            wait.Unregister(null);
            signal.Dispose();
        }
        _bar.Clear();
        if (!watch) return;
        foreach (var (id, caption) in new[] { ("Workspace", "Switch workspace"), ("Window", "Focus window"), ("Timer", "Start timer") })
        {
            try
            {
                var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\GlazeLauncher.Bar." + id);
                var wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
                {
                    int epoch = Volatile.Read(ref _epoch);
                    _dispatcher.BeginInvoke(() =>
                    {
                        if (Active && epoch == _epoch && _bar.Any(b => b.Signal == signal))
                            Accepted(caption, default, source: PresentSource.Zebar);
                    });
                }, null, Timeout.Infinite, false);
                _bar.Add((signal, wait));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                Log.Info("present mode: bar signal unavailable");
            }
        }
    }
    public bool Paused => _paused;
    public bool Active => _on && !_paused;
    public bool PrivateView => _on && _settings.Current.PresentMode.PrivateView;
    internal IReadOnlyList<PresentLine> Lines => _queue.Lines;
    // Clear, pause and subsequent cards invalidate a pending modifier-hold explanation.
    internal long CaptionVersion => _invocation;
    public bool Teaching => _settings.Current.PresentMode.Teaching;
    private bool MouseFailed => Active && _hooks is { Mouse: true, MouseAvailable: false };
    public string StateLabel => _keyboardFailed ? "Unavailable" : !_on ? "Off" :
        _missing ? "No display" : Paused ? "Paused" : MouseFailed ? "Keys only" : "On";
    public string Status => _keyboardFailed ? "Keyboard unavailable. Turn on to retry."
        : _missing ? "Selected display missing. Reconnect it or choose another display."
        : !_on ? "Off" : _paused ? "Paused" : MouseFailed ? "Presenting without click rings. Pause and resume to retry."
        : "Presenting";
    public string ShortcutStatus => _on && _settings.Current.PresentMode.PauseKey != _registered ? "  Pause shortcut unavailable." : "";
    private IPresentInput? _hooks;
    internal Func<Action<Chord>, Action<MouseButton, int, int>, IPresentInput> InputFactory { get; init; } =
        (key, click) => new InputHooks(key, click);
    private PresentOverlay? _overlay;
    private PresentBadge? _badge;
    private ClickRipples? _ripples;
    private WmMonitor? _placedOn;
    private readonly DispatcherTimer _displaysTimer;
    private List<DisplayInfo> _displays = [];
    /// <summary>The chosen display's area while one is used (ripples only show there); null while following focus.</summary>
    private PixelRect? _fixedArea;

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
            if (!connected) _mode = null;
            // A GlazeWM that (re)started installed its keyboard hook after ours, and it swallows the keys it binds.
            if (connected) _hooks?.Reinstall();
        };
        glaze.BindingModesChanged += modes => _mode = ActiveMode(modes, _settings.Current.GlazeSignalMode);
        glaze.EventReceived += type =>
        {
            if (type == "user_config_changed" && _on) dispatcher.BeginInvoke(RebuildSoon);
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
        if (visible) _beforeLauncher = _last;
        if (!visible) Interlocked.Exchange(ref _launcherHiddenAt, Environment.TickCount64);
        _launcherVisible = visible;
    }

    private void EnsureOverlay()
    {
        _overlay ??= new PresentOverlay(() => Motion.On(_settings.Current));
        _displays = Displays.List();
        _placedOn = null;
        _overlay.Configure(_settings.Current.PresentMode);
        _missing = MissingDisplay();
    }

    private bool MissingDisplay() => _settings.Current.PresentMode.StrictDisplay &&
        Displays.Resolve(_settings.Current.PresentMode.Display, _displays).Missing;

    private void TurnOn()
    {
        Clear();
        EnsureOverlay();
        _keyboardFailed = false;
        _applied = _settings.Current.PresentMode;
        _windowsShortcuts = _applied.WindowsShortcuts;
        _on = true;
        _paused = _missing;
        _badge ??= new PresentBadge();
        _ripples ??= new ClickRipples(() => Motion.On(_settings.Current));
        if (!_missing) StartInput();
        RegisterPause();
    }

    private void StartInput()
    {
        var hooks = InputFactory(OnChord, OnClick);
        hooks.Mouse = _settings.Current.PresentMode.ClickRipple;
        _hooks = hooks;
        hooks.Reinstalled += ok => _dispatcher.BeginInvoke(() =>
        {
            if (_hooks != hooks) return;
            if (!ok) KeyboardFailure();
            else UpdateBadge();
            Changed?.Invoke();
        });
        if (!hooks.Start()) { KeyboardFailure(); return; }
        _paused = false;
        WatchBar();
        RebuildSoon();
        Notice(MouseFailed ? "Presenting without click rings" : "Present mode on");
        UpdateBadge();
    }

    private void KeyboardFailure()
    {
        TurnOff();
        _keyboardFailed = true;
        if (!_missing) Notice("Keyboard unavailable. Present mode off");
    }

    private void RegisterPause()
    {
        var key = _on ? _settings.Current.PresentMode.PauseKey : "";
        if (_registered == key) return;
        if (_registered.Length > 0) Native.UnregisterHotKey(HotkeyWindow, PauseHotkeyId);
        _registered = "";
        if (key.Length > 0 && HotkeyWindow != IntPtr.Zero &&
            Native.RegisterHotKey(HotkeyWindow, PauseHotkeyId, Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT,
                key switch { "Ctrl+Shift+F9" => 0x78, "Ctrl+Shift+F10" => 0x79, _ => 0x7A })) _registered = key;
    }

    private void TurnOff()
    {
        _on = _paused = _missing = false;
        _displaysTimer.Stop();
        WatchBar();
        _hooks?.Stop();
        _hooks = null;
        RegisterPause();
        Clear();
        _badge?.Hide();
        _overlay?.Hide();
        Log.Info("present mode: off (hooks removed)");
    }

    public void Clear()
    {
        Interlocked.Increment(ref _epoch);
        _invocation++;
        _last = _beforeLauncher = null;
        _preview = false;
        _idle.Stop();
        _queue.Clear();
        _outcomes.Cancel();
        _overlay?.Clear();
        _ripples?.Close();
    }

    public void Pause(bool paused)
    {
        if (!_on || paused == _paused) return;
        if (!paused) EnsureOverlay();
        if (!paused && _missing) { Changed?.Invoke(); return; }
        Clear();
        if (paused)
        {
            _paused = true;
            WatchBar();
            _hooks?.Stop();
            _hooks = null;
            UpdateBadge();
        }
        else StartInput();
        Changed?.Invoke();
    }

    private void UpdateBadge()
    {
        if (!_on || _missing) { _badge?.Hide(); return; }
        _badge?.Status(_paused ? "PAUSED" : MouseFailed ? "KEYS ONLY" : "PRESENTING");
        if (_placedOn is { } monitor) _badge?.PlaceOn(monitor);
    }

    public void Replay(bool fromLauncher = false)
    {
        if (!Active || (fromLauncher ? _beforeLauncher : _last) is not { } hit) return;
        Clear();
        OnHit(hit, replay: true);
    }

    public string Preview()
    {
        Clear();
        EnsureOverlay();
        if (_missing) { Pause(true); return Status; }
        PlaceOnCurrentMonitor();
        if (_placedOn is null) return "No display available";
        _preview = true;
        var p = _settings.Current.PresentMode;
        var demo = new[] { ("Ctrl+K", "Open actions"), ("F1", "Open Help"), ("Alt+H", "Focus window left"),
            ("Ctrl+U", "Previous result"), ("Esc", "Back to search"), ("Ctrl+C", "Copy selection"),
            ("Alt+3", "Switch workspace"), ("Enter", "Switch tab") };
        for (int i = 0; i < _queue.MaxLines; i++)
        {
            var (keys, title) = demo[i];
            var chord = PresentKeys.Parse(keys.Split('+'))[0].Chord;
            var (line, _, dropped) = _queue.Push(Caption(title, chord), Environment.TickCount64);
            _overlay!.Add(line, dropped);
        }
        _idle.Interval = TimeSpan.FromSeconds(4);
        _idle.Start();
        return $"Preview for 4 seconds · {p.Size} · {p.Position} {p.Alignment} · {_queue.MaxLines} of {p.MaxLines} lines";
    }

    /// <summary>Re-reads GlazeWM's config (only when it changed) and rebuilds the catalog, off the UI thread.</summary>
    private (string?, string?, string?) _catalogInputs;
    private (string?, string?, string?) CatalogInputs(LauncherSettings s) =>
        (_launcherHotkey() ?? s.Hotkey, s.CheatSheetHotkey, s.GlazeSignalMode);

    private void RebuildSoon()
    {
        var s = _settings.Current;
        _catalogInputs = CatalogInputs(s);
        var hotkey = _launcherHotkey();
        int version = Interlocked.Increment(ref _rebuild);
        Task.Run(() =>
        {
            try
            {
                lock (_cache)
                {
                    if (version != Volatile.Read(ref _rebuild)) return;
                    _cache.Refresh(s.GlazeSignalMode);
                    var catalog = new PresentCatalog(_cache.Glaze, KeyCatalog.LauncherKeys(s, hotkey),
                        s.PresentMode.WindowsShortcuts ? PresentCatalog.WindowsShortcuts : []);
                    if (version == Volatile.Read(ref _rebuild)) _catalog = catalog;
                }
            }
            catch (Exception e) { Log.Error("present mode: catalog", e); }
        });
    }

    private void Apply(LauncherSettings s)
    {
        if (!_on || s != _settings.Current) return;
        var p = s.PresentMode;
        var old = _applied;
        _applied = p;
        WatchBar();
        _windowsShortcuts = p.WindowsShortcuts;
        if (old is null || old.Position != p.Position || old.Size != p.Size || old.Alignment != p.Alignment ||
            old.Display != p.Display || old.StrictDisplay != p.StrictDisplay || old.MaxLines != p.MaxLines ||
            old.PrivateView != p.PrivateView || old.Outcome != p.Outcome)
        {
            if (old?.Display != p.Display || old?.PrivateView != p.PrivateView) Clear();
            if (!p.Outcome)
            {
                _outcomes.Cancel();
                _invocation++;
                foreach (var line in _queue.Lines) line.Outcome = null;
            }
            _overlay?.Configure(p);
            OnDisplaysChanged();
        }
        if (old?.KeepUntilNextKey != p.KeepUntilNextKey || old?.IdleSeconds != p.IdleSeconds)
            if (_queue.Lines.Count > 0 && !_preview) RestartIdle();
        if (_hooks is not null) _hooks.Mouse = p.ClickRipple;
        if (old?.PauseKey != p.PauseKey) { RegisterPause(); Changed?.Invoke(); }
        if (old?.WindowsShortcuts != p.WindowsShortcuts || _catalogInputs != CatalogInputs(s)) RebuildSoon();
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
        int epoch = Volatile.Read(ref _epoch);
        if (!Active) return;
        bool launcherOpen = LauncherCounts(_launcherVisible, Interlocked.Read(ref _launcherHiddenAt), Environment.TickCount64);
        var hit = _catalog.Match(chord, new PresentState(_mode, launcherOpen, _connected, _windowsShortcuts));
        // Anything the catalog doesn't know ends here: it never reaches the UI thread.
        if (hit is null) return;
        _dispatcher.BeginInvoke(() => { if (epoch == _epoch) OnHit(hit); });
    }

    /// <summary>The launcher's own keys count: it's showing, or it hid within the last <see cref="LauncherGraceMs"/>.</summary>
    internal static bool LauncherCounts(bool visible, long hiddenAt, long now) =>
        visible || hiddenAt != NeverHidden && now - hiddenAt is >= 0 and <= LauncherGraceMs;

    private void OnClick(MouseButton button, int x, int y)
    {
        int epoch = Volatile.Read(ref _epoch);
        if (Active) _dispatcher.BeginInvoke(() => { if (epoch == _epoch && Active && _settings.Current.PresentMode.ClickRipple && Displays.RippleShows(_fixedArea, x, y)) _ripples?.Show(button, x, y); });
    }

    // ---- lines (UI thread) ------------------------------------------------------------------------------------------

    internal static PresentHit Caption(string title, Chord chord, string? hint = null, PresentSource source = PresentSource.Launcher) =>
        new(new PresentEntry(Array.Empty<Chord>(), title, source, null, PresentOutcome.None), chord, [], title, hint);

    public long Accepted(string title, Chord chord, string? hint = null, bool waiting = false, PresentSource source = PresentSource.Launcher)
    {
        if (!Active) return 0;
        OnHit(Caption(title, chord, hint, source));
        if (waiting && _settings.Current.PresentMode.Outcome && _queue.Lines.LastOrDefault() is { } line)
        {
            ShowOutcome(line.Id, "Waiting");
            if (_idle.IsEnabled && _idle.Interval < TimeSpan.FromSeconds(3)) _idle.Interval = TimeSpan.FromSeconds(3);
        }
        return _invocation;
    }

    public void ReportFailure(long invocation, Actions.RunOutcome outcome)
    {
        if (outcome != Actions.RunOutcome.Succeeded)
            Finish(invocation, outcome == Actions.RunOutcome.Cancelled ? "Cancelled" : "Failed");
    }

    public void Complete(long invocation, bool success) => Finish(invocation, success ? "Done" : "Failed");

    private void Finish(long invocation, string result)
    {
        if (Active && invocation != 0 && invocation == _invocation && _settings.Current.PresentMode.Outcome &&
            _queue.Lines.LastOrDefault() is { } line)
        {
            ShowOutcome(line.Id, result);
            RestartIdle(fresh: true);
        }
    }

    private void OnHit(PresentHit hit, bool replay = false)
    {
        if (!Active || _overlay is null) return;
        if (_preview) Clear();
        if (_queue.Lines.LastOrDefault() is { Outcome: "Waiting" } previous)
        {
            previous.Outcome = null;
            _overlay.ShowOutcome(previous);
        }
        _invocation++;
        long now = Environment.TickCount64;
        PlaceOnCurrentMonitor();
        // Opening the launcher to request Replay must not replace the card to repeat.
        if (!(hit.Entry.Source == PresentSource.Launcher && hit.Entry.Chords.Count > 0 &&
            hit.Entry.Outcome == PresentOutcome.None)) _last = hit;
        var (line, repeated, dropped) = _queue.Push(hit, now);
        if (repeated) _overlay.Repeat(line);
        else _overlay.Add(line, dropped);
        RestartIdle();
        if (!replay && _settings.Current.PresentMode.Outcome)
            _outcomes.Expect(line.Id, hit.Entry.Outcome, _glaze.Snapshot, now);
    }

    private void Notice(string text)
    {
        if (_overlay is null) return;
        PlaceOnCurrentMonitor();
        var (line, dropped) = _queue.Notice(text, Environment.TickCount64);
        _overlay.Add(line, dropped);
        RestartIdle();
    }

    private void RestartIdle(bool fresh = false)
    {
        _idle.Stop();
        // "Keep until the next key": no fade, unless only notices show ("Present mode on" with no key after it).
        if (_settings.Current.PresentMode.IdleDelay(onlyNotices: _queue.Lines.All(l => l.Hit is null)) is not { } delay) return;
        _idle.Interval = TimeSpan.FromMilliseconds(Math.Max(1, delay.TotalMilliseconds - (fresh ? 0 : Environment.TickCount64 - _queue.LastActivity)));
        _idle.Start();
    }

    private void OnIdle()
    {
        _preview = false;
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
        if (!Active || !_outcomes.Waiting) return;
        if (_outcomes.OnSnapshot(snapshot, Environment.TickCount64, _ => "Window") is { } result) ShowOutcome(result.LineId, result.Text);
    }

    private void ShowOutcome(int lineId, string text)
    {
        if (_queue.Lines.FirstOrDefault(l => l.Id == lineId) is not { } line) return;
        line.Outcome = text;
        _overlay?.ShowOutcome(line);
    }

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
        _queue.MaxLines = _overlay.EffectiveLines;
        _overlay.Clear();
        foreach (var line in _queue.Lines) _overlay.Add(line, null);
        UpdateBadge();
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
        if (!_on && !_preview) return;
        if (_settings.Current.PresentMode.StrictDisplay && _settings.Current.PresentMode.Display != Displays.Focus)
        {
            Clear();
            _overlay?.Hide();
            _badge?.Hide();
            OnDisplaysChanged();
        }
        _displaysTimer.Stop();
        _displaysTimer.Start();
    }

    private void OnDisplaysChanged()
    {
        if (!_on && !_preview) return;
        _displays = Displays.List();
        _placedOn = null;
        _missing = MissingDisplay();
        if (_missing)
        {
            Clear();
            _overlay?.Hide();
            _badge?.Hide();
            Pause(true);
        }
        else PlaceOnCurrentMonitor();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        TurnOff();
        _displaysTimer.Stop();
    }
}
