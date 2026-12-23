using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

public partial class MainWindow : Window
{
    private double _widthDip = LauncherSettings.DefaultWindowWidth;
    /// <summary>The window's corner cut in DIPs: the frame drawn in XAML and the window region use the same value.</summary>
    public const double FrameCut = 6;
    private static readonly Duration OpenDuration = new(TimeSpan.FromMilliseconds(125));

    private readonly GlazeClient _glaze;
    private readonly ShellIndex _shellIndex;
    private readonly SearchEngine _search;
    private readonly Actions _actions;
    private readonly IconCache _icons;
    private readonly FolderBrowser _browser;
    private readonly SettingsStore? _settings;
    /// <summary>The window in front when the launcher opened: the <c>#</c> list, the home row and the <c>@N</c> row.</summary>
    private readonly FrontWindowSource? _front;
    private SearchScope _scope = SearchScope.All;
    /// <summary>The scopes with a provider switched on (All always); the others' chips are hidden.</summary>
    private IReadOnlyList<SearchScope> _available = Scopes.List.Select(s => s.Scope).ToList();

    private WmSnapshot _wm = WmSnapshot.Empty;
    private IntPtr _hwnd;
    private IntPtr _previousForeground;
    private readonly KeyboardLayoutSwitcher _keyboard = new();
    private bool _hiding;
    private long _openVersion;
    /// <summary>Waits for a burst of GlazeWM <c>monitor_*</c> events to settle before re-fitting an open launcher.</summary>
    private readonly DispatcherTimer _displayTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    internal MainWindow(GlazeClient glaze, ShellIndex shellIndex, SearchEngine search, Actions actions, IconCache icons,
        FolderBrowser browser, SettingsStore? settings = null, FrontWindowSource? front = null)
    {
        _settings = settings;
        _front = front;
        _glaze = glaze;
        _shellIndex = shellIndex;
        _search = search;
        _actions = actions;
        _icons = icons;
        _browser = browser;
        InitializeComponent();
        Results.ItemsSource = _rows;
        ActionList.ItemsSource = _actionRows;
        _browser.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible && Browsing) Refresh(keepSelection: true); });
        if (_front is not null)
        {
            _front.Changed += () => Dispatcher.BeginInvoke(OnFrontWindowRead);
            // Read late (a busy PC): its rows weren't in the first render.
            _front.Resolved += () => Dispatcher.BeginInvoke(() =>
            {
                if (!IsVisible) return;
                if (InActionMode) OnFrontWindowRead();
                else Refresh(keepSelection: true);
            });
        }
        BuildScopeChips();
        SetUpChipScrolling();
        SetUpPreview();

        Deactivated += (_, _) => OnDeactivated();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl) ShowResultNumbers(false);
        };
        // GlazeWM swallows its hotkey's key-downs but not the key-ups: one here means the user let go.
        PreviewKeyUp += (_, _) => _signalGate.KeyReleased(DateTime.UtcNow);
        _shellIndex.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(keepSelection: true); });
        _displayTimer.Tick += OnDisplaysChanged;
        _glaze.EventReceived += type =>
        {
            if (!type.StartsWith("monitor_", StringComparison.Ordinal)) return;
            Dispatcher.BeginInvoke(() => { if (IsVisible) { _displayTimer.Stop(); _displayTimer.Start(); } });
        };
    }

    public IntPtr Handle => _hwnd;

    /// <summary>The window that was in front when the launcher last opened (where a clipboard entry is pasted).</summary>
    public IntPtr PreviousForeground => _previousForeground;

    /// <summary>Ctrl+, : the app opens the settings window (which hides the launcher).</summary>
    public event Action? SettingsRequested;

    /// <summary>A text-entry level's rows have new data (Open with › Choose an app… got indexed .exe files): rebuild
    /// them, keeping the selected row. Safe from any thread.</summary>
    public void RefreshActionInput() => Dispatcher.BeginInvoke(() =>
    {
        if (!IsVisible || !InActionMode || _levels.Count == 0 || _levels[^1].Input is null) return;
        int selected = ActionList.SelectedIndex;
        RenderActions();
        if (selected > 0 && selected < ActionList.Items.Count) ActionList.SelectedIndex = selected;
    });

    /// <summary>A provider has new results for the current query (file search): re-run it, keeping the selection.
    /// Safe from any thread.</summary>
    public void RefreshResults() => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(keepSelection: true); });

    /// <summary>Creates the HWND without showing the window, so the first show is instant.</summary>
    public IntPtr Prepare()
    {
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.SquareWindow(_hwnd);
        HwndSource.FromHwnd(_hwnd)!.AddHook(FrameHook);
        ApplyFrameRegion();
        return _hwnd;
    }

    private const int WM_SIZE = 0x0005;

    /// <summary>Keeps the window region in step with its size (the height follows the results) and DPI.</summary>
    private IntPtr FrameHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SIZE)
        {
            ApplyFrameRegion();
            // Here, not on SizeChanged: the HWND has its new height now, so a preview below follows the launcher's edge.
            PlacePreview();
        }
        return IntPtr.Zero;
    }

    /// <summary>Clips the window to the chamfered frame drawn in XAML: a polygon region instead of DWM's rounded
    /// corners, so the window stays an ordinary opaque one (no per-pixel transparency to compose on every frame).</summary>
    private void ApplyFrameRegion()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var rect)) return;
        uint dpi = Native.GetDpiForWindow(_hwnd);
        double scale = (dpi == 0 ? 96 : dpi) / 96.0;
        Native.SetChamferRegion(_hwnd, rect.Right - rect.Left, rect.Bottom - rect.Top, (int)Math.Round(FrameCut * scale));
    }

    public void Toggle()
    {
        if (IsVisible) HideLauncher(restoreFocus: true, "toggled");
        else ShowLauncher();
    }

    /// <summary>Turns GlazeWM's repeated or bunched signals for one key press into one toggle.</summary>
    private readonly SignalGate _signalGate = new(() => SignalGate.RepeatDelay(SystemParameters.KeyboardDelay));

    /// <summary>GlazeWM's binding-mode signal, stamped when it arrived: toggles on a new key press only (see
    /// <see cref="SignalGate"/>).</summary>
    internal SignalGate.Decision OnGlazeSignal(DateTime arrived, string mode)
    {
        var decision = _signalGate.OnSignal(arrived, IsVisible);
        var lag = DateTime.UtcNow - arrived;
        var waited = lag.TotalMilliseconds > 50 ? $" (arrived {lag.TotalMilliseconds:0} ms ago)" : "";
        Log.Info($"GlazeWM binding mode '{mode}' signalled: {(decision == SignalGate.Decision.Ignore ? "ignored (same key press)" : decision.ToString().ToLowerInvariant())}{waited}");
        if (decision == SignalGate.Decision.Show) ShowLauncher();
        else if (decision == SignalGate.Decision.Hide) HideLauncher(restoreFocus: true, "toggled");
        if (decision != SignalGate.Decision.Ignore) _signalGate.Changed(DateTime.UtcNow);
        return decision;
    }

    /// <summary>The cheat-sheet hotkey and <c>--keys</c>: opens the launcher in the Keys scope (<c>!</c>), switches an open
    /// launcher to it, or closes it when it's already showing the keys.</summary>
    /// <summary>Opens (or switches the open launcher to) <paramref name="scope"/> with nothing typed.</summary>
    internal void ShowScope(SearchScope scope)
    {
        if (!IsVisible) { ShowLauncher(scope); return; }
        if (InHelp) LeaveHelp(restore: false);
        if (InActionMode) CloseActions();
        if (Browsing) CloseBrowse(restore: false);
        if (_available.Contains(scope)) SetScope(scope, "");
    }

    public void ToggleKeys()
    {
        if (!IsVisible) { ShowLauncher(SearchScope.Keys); return; }
        if (_scope == SearchScope.Keys && !InActionMode && !Browsing && !InHelp) { HideLauncher(restoreFocus: true, "Keys toggled"); return; }
        if (InHelp) LeaveHelp(restore: false);
        if (InActionMode) CloseActions();
        if (Browsing) CloseBrowse(restore: false);
        if (_available.Contains(SearchScope.Keys)) SetScope(SearchScope.Keys, "");
        Native.ForceForeground(_hwnd);
    }

    /// <summary>Shows the launcher in All, or in <paramref name="scope"/> when that scope is on.</summary>
    internal void ShowLauncher(SearchScope? scope = null)
    {
        if (IsVisible) { Native.ForceForeground(_hwnd); return; }

        var timing = new ShowTiming();
        _previousForeground = Native.GetForegroundWindow();
        _front?.Capture(_previousForeground);
        timing.Step("front");
        // The monitor the user is on (foreground window, or cursor over an empty desktop): the launcher opens
        // there, and a one-digit "@N" means that monitor's workspace group, the same rule as Alt+N.
        var snapshot = _glaze.Snapshot;
        _wm = snapshot.WithTarget(WorkspaceGroups.TargetMonitor(snapshot, _previousForeground));
        timing.Step("monitor");
        ApplySettings();
        _scope = scope is { } wanted && _available.Contains(wanted) ? wanted : SearchScope.All;
        Placeholder.Text = PlaceholderText;
        QueryBox.Text = "";
        timing.Step("settings");
        Refresh(keepSelection: false);
        timing.Step("refresh");

        PlaceOn(_wm.TargetMonitor ?? _wm.FocusedMonitor);
        PlayOpenTransition();
        timing.Step("place");
        Show();
        timing.Step("show");
        Activate();
        Native.ForceForeground(_hwnd);
        QueryBox.Focus();
        Keyboard.Focus(QueryBox);
        timing.Step("foreground");
        QueuePreview();
        QueueAnnouncement();
        if (_settings?.Current.SwitchToEnglish ?? true)
        {
            // After the activation messages, so this thread has taken over the shared input language.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsVisible && !_hiding) _keyboard.Apply(); });
        }
        Log.Info($"shown on ws {_wm.FocusedWorkspace?.Name ?? "?"}, foreground={Native.GetForegroundWindow() == _hwnd}");
        timing.Step("log");
        // Loaded comes after the render pass: the first frame is on screen.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            timing.Step("render");
            if (timing.Finish("show") is { } slow) Log.Info(slow);
        });

        // The snapshot is kept current by IPC events, but titles can change without an event:
        // refresh once in the background and re-render without moving the selection.
        _ = RefreshSearchAsync(++_openVersion);
        _ = _shellIndex.RefreshIfStale();
    }

    private void PlayOpenTransition()
    {
        if (!Animations) return;

        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        OpenOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, OpenDuration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
        });
        LauncherContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, 1, OpenDuration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
        });
    }

    private async Task RefreshSearchAsync(long openVersion)
    {
        if (_glaze.IsConnected)
        {
            try
            {
                var wm = await _glaze.RefreshAsync();
                if (!IsVisible || openVersion != _openVersion) return;
                _wm = wm.WithTarget(_wm.TargetMonitor);
                Refresh(keepSelection: true);
            }
            catch (Exception e) { Log.Info($"snapshot refresh: {e.Message}"); }
        }

        if (!IsVisible || openVersion != _openVersion) return;
        // Each provider's results are shown as soon as it has them; one slow or failing provider holds back nothing.
        await _search.RefreshAsync(_wm, () => QueueProviderRefresh(openVersion));
    }

    private int _providerRefreshQueued;

    /// <summary>A provider finished refreshing (any thread): re-render once, however many finish together.</summary>
    private void QueueProviderRefresh(long openVersion)
    {
        if (Interlocked.Exchange(ref _providerRefreshQueued, 1) == 1) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _providerRefreshQueued, 0);
            if (IsVisible && openVersion == _openVersion) Refresh(keepSelection: true);
        });
    }

    /// <summary>Losing activation closes the launcher, unless it's still the foreground window once the activation
    /// messages have settled: then the deactivation was spurious (seen over some WinForms windows, where the launcher hid
    /// within 100 ms of opening), so it stays open and takes activation back.</summary>
    private void OnDeactivated()
    {
        if (!IsVisible || _hiding) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsVisible || _hiding) return;
            var foreground = Native.GetForegroundWindow();
            if (!DeactivationGuard.ShouldHide(foreground, _hwnd, _preview?.Handle ?? IntPtr.Zero, _imageView?.Handle ?? IntPtr.Zero))
            {
                Log.Info(foreground == _hwnd ? "deactivated while still in front; staying open" : "our own window took activation; staying open");
                Activate();
                return;
            }
            HideLauncher(restoreFocus: false, "lost focus");
        });
    }

    public void HideLauncher(bool restoreFocus, string reason = "closed")
    {
        if (_hiding || !IsVisible) return;
        _rankingSession.Reset();
        _openAfterSearch = null;
        ShowResultNumbers(false);
        _hiding = true;
        Log.Info($"hidden ({reason})");
        var timing = new ShowTiming();
        try
        {
            // While the launcher may still have focus, so the language goes back to the app the user returns to.
            _keyboard.Restore(_hwnd);
            timing.Step("keyboard");
            CloseImageView();
            HidePreview();
            Hide();
            timing.Step("hide");
            _confirm.Cancel();
            _rowErrorTimer?.Stop();
            _rowError = null;
            // Help's frame and whatever it came over are dropped: the next open starts fresh.
            if (InHelp) LeaveHelp(restore: false);
            CloseActions();
            CloseBrowse(restore: false);
            StopSelectionMotion();
            ResetAnnouncements();
            OpenOffset.BeginAnimation(TranslateTransform.YProperty, null);
            LauncherContent.BeginAnimation(OpacityProperty, null);
            timing.Step("reset");
            if (restoreFocus && _previousForeground != IntPtr.Zero && Native.IsWindow(_previousForeground))
                Native.SetForegroundWindow(_previousForeground);
            timing.Step("focus");
        }
        finally
        {
            _hiding = false;
            if (timing.Finish("hide") is { } slow) Log.Info(slow);
        }
    }

    /// <summary>Lays out and draws the home screen once while hidden, so the next open doesn't pay for it: the first open after
    /// a start spent about 270 ms building and drawing the window (2026-12-15), and Windows trims the pages of a launcher left
    /// idle. Run at start and when the session is unlocked, at idle priority; skipped while the launcher is open.</summary>
    internal void WarmUp(string why)
    {
        if (IsVisible || _hwnd == IntPtr.Zero) return;
        var timing = new ShowTiming();
        try
        {
            _wm = _glaze.Snapshot;
            _scope = SearchScope.All;
            if (QueryBox.Text.Length > 0) QueryBox.Text = "";
            Refresh(keepSelection: false);
            timing.Step("refresh");
            var root = (FrameworkElement)Content;
            double width = double.IsNaN(Width) || Width <= 0 ? _widthDip : Width;
            double height = double.IsInfinity(MaxHeight) || MaxHeight <= 0 ? 600 : MaxHeight;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(root.DesiredSize));
            timing.Step("layout");
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                Math.Max(1, (int)root.DesiredSize.Width), Math.Max(1, (int)root.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            timing.Step("draw");
        }
        catch (Exception e) { Log.Info($"warm-up ({why}) failed: {e.Message}"); return; }
        Log.Info($"warmed up ({why}): {timing.Finish("warm-up")}");
    }

    /// <summary>Fits the window to the given monitor's work area (<see cref="LauncherFit"/>: the width setting at most,
    /// smaller on a small screen) and centres it horizontally, a fifth of the way down.</summary>
    private void PlaceOn(WmMonitor? monitor)
    {
        if (monitor is null) return;
        var fit = LauncherFit.For(monitor, Native.WorkArea(monitor.X, monitor.Y, monitor.Width, monitor.Height), _widthDip);
        if (Width != fit.Width) Width = fit.Width;
        if (MaxHeight != fit.MaxHeight) MaxHeight = fit.MaxHeight;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, fit.X, fit.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        PlacePreview();
    }

    /// <summary>The monitors changed while the launcher is open: once they settle, fit it to the monitor it's now on.</summary>
    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        _displayTimer.Stop();
        if (!IsVisible) return;
        _ = ReplaceAfterDisplayChange(_openVersion);
    }

    private async Task ReplaceAfterDisplayChange(long openVersion)
    {
        var snapshot = _glaze.Snapshot;
        if (_glaze.IsConnected)
        {
            try { snapshot = await _glaze.RefreshAsync(); }
            catch (Exception e) { Log.Info($"snapshot refresh after a display change: {e.Message}"); }
        }
        if (!IsVisible || openVersion != _openVersion || snapshot.Monitors.Count == 0) return;
        _wm = snapshot.WithTarget(WorkspaceGroups.TargetMonitor(snapshot, _previousForeground));
        var monitor = _wm.TargetMonitor ?? _wm.FocusedMonitor;
        PlaceOn(monitor);
        Refresh(keepSelection: true);
        Log.Info($"displays changed while open: fitted to {monitor?.Width}x{monitor?.Height} at {monitor?.Scale:0.##}x");
    }
}
