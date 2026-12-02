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
        FolderBrowser browser, SettingsStore? settings = null)
    {
        _settings = settings;
        _glaze = glaze;
        _shellIndex = shellIndex;
        _search = search;
        _actions = actions;
        _icons = icons;
        _browser = browser;
        InitializeComponent();
        _browser.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible && Browsing) Refresh(keepSelection: true); });
        BuildScopeChips();

        Deactivated += (_, _) => HideLauncher(restoreFocus: false);
        PreviewKeyDown += OnPreviewKeyDown;
        _shellIndex.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(keepSelection: true); });
        _displayTimer.Tick += OnDisplaysChanged;
        _glaze.EventReceived += type =>
        {
            if (!type.StartsWith("monitor_", StringComparison.Ordinal)) return;
            Dispatcher.BeginInvoke(() => { if (IsVisible) { _displayTimer.Stop(); _displayTimer.Start(); } });
        };
    }

    public IntPtr Handle => _hwnd;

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
        if (msg == WM_SIZE) ApplyFrameRegion();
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
        if (IsVisible) HideLauncher(restoreFocus: true);
        else ShowLauncher();
    }

    /// <summary>The cheat-sheet hotkey and <c>--keys</c>: opens the launcher in the Keys scope (<c>!</c>), switches an open
    /// launcher to it, or closes it when it's already showing the keys.</summary>
    public void ToggleKeys()
    {
        if (!IsVisible) { ShowLauncher(SearchScope.Keys); return; }
        if (_scope == SearchScope.Keys && !InActionMode && !Browsing) { HideLauncher(restoreFocus: true); return; }
        if (InActionMode) CloseActions();
        if (Browsing) CloseBrowse(restore: false);
        if (_available.Contains(SearchScope.Keys)) SetScope(SearchScope.Keys, "");
        Native.ForceForeground(_hwnd);
    }

    /// <summary>Shows the launcher in All, or in <paramref name="scope"/> when that scope is on.</summary>
    internal void ShowLauncher(SearchScope? scope = null)
    {
        if (IsVisible) { Native.ForceForeground(_hwnd); return; }

        _previousForeground = Native.GetForegroundWindow();
        // The monitor the user is on (foreground window, or cursor over an empty desktop): the launcher opens
        // there, and a one-digit "@N" means that monitor's workspace group, the same rule as Alt+N.
        var snapshot = _glaze.Snapshot;
        _wm = snapshot.WithTarget(WorkspaceGroups.TargetMonitor(snapshot, _previousForeground));
        ApplySettings();
        _scope = scope is { } wanted && _available.Contains(wanted) ? wanted : SearchScope.All;
        Placeholder.Text = Scopes.Placeholder(_scope);
        QueryBox.Text = "";
        Refresh(keepSelection: false);

        PlaceOn(_wm.TargetMonitor ?? _wm.FocusedMonitor);
        PlayOpenTransition();
        Show();
        Activate();
        Native.ForceForeground(_hwnd);
        QueryBox.Focus();
        Keyboard.Focus(QueryBox);
        if (_settings?.Current.SwitchToEnglish ?? true)
        {
            // After the activation messages, so this thread has taken over the shared input language.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsVisible && !_hiding) _keyboard.Apply(); });
        }
        Log.Info($"shown on ws {_wm.FocusedWorkspace?.Name ?? "?"}, foreground={Native.GetForegroundWindow() == _hwnd}");

        // The snapshot is kept current by IPC events, but titles can change without an event:
        // refresh once in the background and re-render without moving the selection.
        _ = RefreshSearchAsync(++_openVersion);
        _ = _shellIndex.RefreshIfStale();
    }

    private void PlayOpenTransition()
    {
        if (!SystemParameters.ClientAreaAnimation) return;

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

    public void HideLauncher(bool restoreFocus)
    {
        if (_hiding || !IsVisible) return;
        _hiding = true;
        try
        {
            // While the launcher may still have focus, so the language goes back to the app the user returns to.
            _keyboard.Restore(_hwnd);
            Hide();
            CloseActions();
            CloseBrowse(restore: false);
            StopSelectionMotion();
            OpenOffset.BeginAnimation(TranslateTransform.YProperty, null);
            LauncherContent.BeginAnimation(OpacityProperty, null);
            if (restoreFocus && _previousForeground != IntPtr.Zero && Native.IsWindow(_previousForeground))
                Native.SetForegroundWindow(_previousForeground);
        }
        finally { _hiding = false; }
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

    // ---- debug helpers (driven over the pipe) -----------------------------------

    public void SetQuery(string text)
    {
        if (!IsVisible) ShowLauncher();
        QueryBox.Text = text;
        QueryBox.CaretIndex = text.Length;
    }

    public void DebugEnter(bool ctrl, bool shift)
    {
        // Hidden means the selection is stale (left over from the last use); don't act on it.
        if (IsVisible) HandleEnter((ctrl ? ModifierKeys.Control : 0) | (shift ? ModifierKeys.Shift : 0));
    }

    public void DebugActions() { if (IsVisible) OpenActions(); }

    public void DebugBack() { if (IsVisible && InActionMode) Back(); }

    /// <summary>Presses a key chord such as "ctrl+shift+3", "ctrl+w", "ctrl+k" or "right" through the normal key handling.</summary>
    public void DebugKey(string chord)
    {
        if (!IsVisible) return;
        var parts = chord.Split('+');
        var mods = ModifierKeys.None;
        foreach (var part in parts[..^1])
            mods |= part switch { "ctrl" => ModifierKeys.Control, "shift" => ModifierKeys.Shift, _ => ModifierKeys.None };
        var name = parts[^1];
        if (name.Length == 1 && char.IsDigit(name[0])) name = "D" + name;
        if (!Enum.TryParse<Key>(name, ignoreCase: true, out var key)) { Log.Info($"debug key: unknown key '{name}'"); return; }
        HandleKey(key, mods);
    }

    public void SaveSnapshot(string path)
    {
        UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var root = (FrameworkElement)Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        // The background inside the chamfered outline (what the window region shows); the cut corners stay transparent.
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawGeometry(Background, null, ChamferBorder.Shape(new Rect(0, 0, ActualWidth, ActualHeight), FrameCut));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        Log.Info($"snapshot saved: {path}");
    }

    // ---- search ----------------------------------------------------------------

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = QueryBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_settingText) return;
        // A prefix typed first in the All scope (. < ? >) picks that scope and becomes its chip.
        if (_scope == SearchScope.All && !InActionMode && !Browsing && QueryBox.Text.Length > 0
            && Scopes.ForPrefix(QueryBox.Text[0]) is { } prefixed && _available.Contains(prefixed))
        {
            SetScope(prefixed, QueryBox.Text[1..]);
            return;
        }
        if (InActionMode) RenderActions();
        else Refresh(keepSelection: false);
    }

    private Query CurrentQuery => Query.Parse(QueryBox.Text);

    private void Refresh(bool keepSelection)
    {
        // The search box holds the action filter while the action list is open; the results wait.
        if (InActionMode) return;
        if (Browsing) { RenderBrowse(keepSelection); return; }

        UpdateScopeStrip();
        var query = CurrentQuery;
        // Keep a selection the user moved; the first row follows the new results.
        int firstRow = (Results.ItemsSource as List<ResultItem>)?.FindIndex(i => !i.IsHeader) ?? 0;
        var previousId = keepSelection && Results.SelectedIndex > firstRow ? (Results.SelectedItem as ResultItem)?.Id : null;
        var items = _search.Search(query, _wm, _scope);
        foreach (var item in items) LoadIcon(item);

        StopSelectionMotion();
        Results.ItemsSource = items;
        Results.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count > 0)
        {
            int kept = previousId is null ? -1 : items.FindIndex(item => item.Id == previousId);
            Results.SelectedIndex = kept >= 0 ? kept : Math.Max(0, items.FindIndex(item => !item.IsHeader));
            if (Results.SelectedIndex <= 1) Results.ScrollIntoView(items[0]); // the "Top hit" header too
            Results.ScrollIntoView(Results.SelectedItem);
        }

        if (query.WorkspaceToken is { } token)
            ShowTarget("→ ws " + _wm.LabelFor(_wm.ResolveWorkspace(token)), TargetStyle.Target);
        else if (_glaze.IsConnected)
            ShowTarget("ws " + (_wm.FocusedWorkspace?.Label ?? "?"), TargetStyle.Current);
        else
            ShowTarget("GlazeWM offline", TargetStyle.Plain);
        UpdateFooter();
    }

    private enum TargetStyle { Plain, Current, Target }

    /// <summary>The chip at the right of the search box: the current workspace, the "@N" target, or plain info
    /// (GlazeWM offline, the folder sort).</summary>
    private void ShowTarget(string text, TargetStyle style)
    {
        TargetText.Text = text;
        bool strong = style != TargetStyle.Plain;
        TargetChip.Background = (Brush)FindResource(strong ? "FocusFaceBrush" : "ChipBrush");
        TargetChip.BorderBrush = (Brush)FindResource(strong ? "AccentBrush" : "ChipEdgeBrush");
        TargetText.Foreground = (Brush)FindResource(style switch
        {
            TargetStyle.Target => "MatchBrush",
            TargetStyle.Current => "FocusTextBrush",
            _ => "MutedBrush",
        });
    }

    private void LoadIcon(ResultItem item)
    {
        if (item.SourceIconPath is { } source && item.SourceIcon is null)
        {
            if (_icons.TryGet(source, out var badge)) item.SourceIcon = badge;
            else _icons.Request(source, img => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => item.SourceIcon = img));
        }
        bool preferredShown = false;
        if (item.PreferredIcon is { } preferred)
        {
            if (preferred.Cached() is { } known) { item.Icon = known; return; }
            preferred.Request(img => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                preferredShown = true;
                item.Icon = img;
            }));
        }
        if (item.IconPath is not { } path) return;
        if (_icons.TryGet(path, out var cached, item.IconFolderId)) { item.Icon = cached; return; }
        _icons.Request(path, img => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!preferredShown) item.Icon = img;
        }), item.IconFolderId);
    }

    /// <summary>The selected result's actions, built for the current query's "@N" target.</summary>
    private IReadOnlyList<ResultAction> SelectedActions(out ResultItem? item)
    {
        item = Results.SelectedItem as ResultItem;
        if (item is null) return [];
        try { return item.Actions(CurrentContext()); }
        catch (Exception e)
        {
            Log.Error($"actions for {item.UsageKey}", e);
            return [];
        }
    }

    private ActionContext CurrentContext() =>
        new(_wm, CurrentQuery.WorkspaceToken is { } token ? _wm.ResolveWorkspace(token) : null);

    private void UpdateFooter()
    {
        if (InActionMode) { UpdateActionFooter(); return; }
        if (Browsing) { UpdateBrowseFooter(); return; }

        if (Results.SelectedItem is ResultItem { ScopeLink: not null } link)
        {
            ShowEnterHint(link, null);
            Footer.Text = "↵ or → show all   Ctrl+Tab scope   Esc close";
            return;
        }
        var actions = SelectedActions(out var item);
        ShowEnterHint(item, actions.Count > 0 ? actions[0] : null);
        if (item is null || actions.Count == 0)
        {
            var scopeName = Scopes.List.First(s => s.Scope == _scope).Name.ToLowerInvariant();
            Footer.Text = (_scope, QueryBox.Text.Length) switch
            {
                (SearchScope.All, 0) => Scopes.HomeFooter(_available),
                (SearchScope.All, _) => "No matches   Esc close",
                (_, 0) => "Type to search   Backspace all results   Ctrl+Tab scope   Esc close",
                _ => $"No {scopeName} match   Ctrl+Tab scope   Esc close",
            };
            return;
        }

        // The default, then the action list key, then everything reachable by a shortcut. A default that does nothing
        // (a launcher key in the cheat sheet) isn't offered on ↵.
        var parts = new List<string>();
        if (!actions[0].IsInert) parts.Add("↵ " + actions[0].Title);
        if (actions.Count > 1) parts.Add("Ctrl+K actions");
        foreach (var action in actions.Skip(1))
        {
            if (action.IsInert) continue; // e.g. "Run as administrator" on a Store app: listed in Ctrl+K with the reason
            if (action.Shortcut is { } chord) parts.Add($"{chord.Label} {action.Title}");
            else if (action.IsSubmenu && action.Hint is { } hint) parts.Add($"{hint} {action.Title}");
            else if (action.Children is { } children && !action.Flags.HasFlag(ActionFlags.NoShortcuts))
            {
                // A submenu without a summary hint (Open shell ›): list its own shortcuts.
                try
                {
                    foreach (var child in children())
                        if (!child.IsInert && child.Shortcut is { } inner) parts.Add($"{inner.Label} {child.Title}");
                }
                catch (Exception e) { Log.Error($"footer {action.Title}", e); }
            }
        }
        if (actions[0].Shifted is { } shifted) parts.Add(ActionKits.ShiftHint(shifted));
        if (item.BrowsePath is not null) parts.Insert(Math.Min(1, parts.Count), "→ browse");
        parts.Add("Ctrl+Tab scope");
        Footer.Text = string.Join("   ", parts);
    }

    private ResultItem? _hinted;

    /// <summary>The selected row's glance hint: what Enter does there ("↵ Switch to ws 31"). Only the selected result
    /// carries one, from the actions the footer already built for it.</summary>
    private void ShowEnterHint(ResultItem? item, ResultAction? action)
    {
        if (_hinted is not null && !ReferenceEquals(_hinted, item)) _hinted.EnterHint = "";
        _hinted = item;
        if (item is not null) item.EnterHint = action is null || action.IsInert ? "" : "↵ " + (action.Glance ?? action.Title);
    }

    // ---- folder browsing --------------------------------------------------------

    private bool Browsing => _browser.Path is not null;
    private string _browseSavedQuery = "";
    private string? _browseSavedId;
    /// <summary>The row to select after the next render (the folder we just came up from).</summary>
    private string? _browseSelectId;

    /// <summary>→ on a folder: list its items in place of the results; the search box filters them.</summary>
    private void OpenFolder(string path)
    {
        if (!Browsing)
        {
            _browseSavedQuery = QueryBox.Text;
            _browseSavedId = (Results.SelectedItem as ResultItem)?.Id;
        }
        _browser.Open(path);
        _browseSelectId = null;
        SetQueryText("");
        ShowBrowseChrome();
        Refresh(keepSelection: false);
    }

    /// <summary>← or Backspace with an empty filter: the parent folder, selecting the one we came from.</summary>
    private void BrowseUp()
    {
        if (_browser.Path is not { } path) return;
        var trimmed = path.TrimEnd('\\');
        // "D:" is the root: GetDirectoryName("D:\") is null, so there's nothing above it.
        if (Path.GetDirectoryName(trimmed.Length == 2 ? trimmed + "\\" : trimmed) is not { Length: > 0 } parent) return;
        _browser.Open(parent);
        _browseSelectId = FileSearchProvider.KeyPrefix + trimmed;
        SetQueryText("");
        ShowBrowseChrome();
        Refresh(keepSelection: false);
    }

    /// <summary>Leaves browsing; with <paramref name="restore"/>, back to the search and result it started from.</summary>
    private void CloseBrowse(bool restore)
    {
        if (!Browsing) return;
        _browser.Close();
        Crumb.Visibility = Visibility.Collapsed;
        SearchGlyph.Visibility = Visibility.Visible;
        Placeholder.Text = PlaceholderText;
        UpdateScopeStrip();
        if (!restore) return;
        SetQueryText(_browseSavedQuery);
        Refresh(keepSelection: false);
        if (_browseSavedId is { } id && Results.ItemsSource is List<ResultItem> items && items.FindIndex(i => i.Id == id) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
            UpdateFooter();
        }
    }

    private void ShowBrowseChrome()
    {
        if (_browser.Path is not { } path) return;
        SearchGlyph.Visibility = Visibility.Collapsed;
        Crumb.Visibility = Visibility.Visible;
        CrumbIcon.Source = null;
        CrumbGlyph.Text = "";
        CrumbText.Text = ShortPath(path);
        Placeholder.Text = "Filter this folder…";
        UpdateScopeStrip();
    }

    /// <summary>Keeps the end of a long path, which says where you are: <c>…\Mods\Detailed Tooltips-248</c>.</summary>
    private static string ShortPath(string path)
    {
        const int Max = 38; // what fits the crumb's 330 px
        if (path.Length <= Max) return path;
        var tail = path[^(Max - 1)..];
        int cut = tail.IndexOf('\\');
        return "…" + (cut >= 0 ? tail[cut..] : tail);
    }

    private void RenderBrowse(bool keepSelection)
    {
        var previousId = keepSelection ? (Results.SelectedItem as ResultItem)?.Id : null;
        var items = _browser.Items(QueryBox.Text);
        foreach (var item in items)
        {
            if (item.FixedTitleMatches is not null) item.Highlight("");
            LoadIcon(item);
        }

        StopSelectionMotion();
        Results.ItemsSource = items;
        Results.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count > 0)
        {
            var wanted = _browseSelectId ?? previousId;
            int index = wanted is null ? 0 : Math.Max(0, items.FindIndex(i => i.Id == wanted));
            if (_browseSelectId is not null && items.Any(i => i.Id == _browseSelectId)) _browseSelectId = null;
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
        }
        ShowTarget(_browser.SortLabel, TargetStyle.Plain);
        UpdateFooter();
    }

    private void UpdateBrowseFooter()
    {
        var parts = new List<string>();
        var item = Results.SelectedItem as ResultItem;
        var actions = SelectedActions(out _);
        ShowEnterHint(item, actions.Count > 0 ? actions[0] : null);
        if (actions.Count > 0) parts.Add("↵ " + actions[0].Title);
        if (item?.BrowsePath is not null) parts.Add("→ open here");
        if (QueryBox.Text.Length == 0) parts.Add("← up");
        parts.Add("Ctrl+S sort");
        parts.Add("Ctrl+Shift+S reverse");
        if (actions.Count > 1) parts.Add("Ctrl+K actions");
        parts.Add("Esc back");
        Footer.Text = string.Join("   ", parts);
    }

    // ---- result actions ---------------------------------------------------------

    /// <summary>One level of the action list. A text-entry level (<paramref name="input"/>) builds its rows from the
    /// typed text instead of filtering a fixed list.</summary>
    private sealed class ActionLevel(string title, Func<IReadOnlyList<ResultAction>> source, ResultAction? input = null)
    {
        public string Title => title;
        public ResultAction? Input => input;
        public IReadOnlyList<ResultAction> Actions { get; private set; } = [];

        /// <summary>(Re)builds the list, e.g. after an action changed what it shows.</summary>
        public ActionLevel Load()
        {
            if (input is null) Actions = source();
            return this;
        }
    }

    private readonly List<ActionLevel> _levels = [];
    private ResultItem? _actionItem;
    private string _savedQuery = "";
    private ActionRow? _armed;
    private bool _settingText;

    private bool InActionMode => _actionItem is not null;

    /// <summary>Replaces the results with the selected result's actions (Ctrl+K, or → at the end of the query).</summary>
    private void OpenActions()
    {
        if (InActionMode) return;
        var actions = SelectedActions(out var item);
        if (item is null || actions.Count == 0) return;
        // The search box becomes the filter, so the "@N" context is captured now for rebuilding the list.
        var context = CurrentContext();

        _actionItem = item;
        _savedQuery = QueryBox.Text;
        _levels.Clear();
        _levels.Add(new ActionLevel(item.Title, () => item.Actions(context)).Load());

        Results.Visibility = Visibility.Collapsed;
        ActionList.Visibility = Visibility.Visible;
        SearchGlyph.Visibility = Visibility.Collapsed;
        Crumb.Visibility = Visibility.Visible;
        CrumbIcon.Source = item.Icon;
        CrumbGlyph.Text = item.Icon is null ? item.Glyph : "";
        UpdateScopeStrip();
        SetQueryText("");
        RenderActions();
    }

    private void OpenSubmenu(ResultAction submenu)
    {
        ActionLevel level;
        try
        {
            level = submenu.Input is not null
                ? new ActionLevel(submenu.Title, () => [], submenu)
                : new ActionLevel(submenu.Title, submenu.Children!).Load();
        }
        catch (Exception e) { Log.Error($"submenu {submenu.Title}", e); return; }
        _levels.Add(level);
        SetQueryText("");
        RenderActions();
    }

    /// <summary>One level up: from a submenu to the actions, from the actions to the results.</summary>
    private void Back()
    {
        if (_levels.Count > 1)
        {
            _levels.RemoveAt(_levels.Count - 1);
            SetQueryText("");
            RenderActions();
            return;
        }

        var selectedId = _actionItem?.Id;
        CloseActions();
        SetQueryText(_savedQuery);
        Refresh(keepSelection: false);
        if (selectedId is not null && Results.ItemsSource is List<ResultItem> items && items.FindIndex(i => i.Id == selectedId) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
            UpdateFooter();
        }
    }

    /// <summary>Leaves the action list without touching the search box (used when hiding).</summary>
    private void CloseActions()
    {
        if (!InActionMode) return;
        _actionItem = null;
        _levels.Clear();
        _armed = null;
        ActionList.ItemsSource = null;
        ActionList.Visibility = Visibility.Collapsed;
        Results.Visibility = Results.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Crumb.Visibility = Visibility.Collapsed;
        SearchGlyph.Visibility = Visibility.Visible;
        Placeholder.Text = PlaceholderText;
        UpdateScopeStrip();
        if (Browsing) ShowBrowseChrome();
    }

    private string PlaceholderText => Scopes.Placeholder(_scope);

    private void SetQueryText(string text)
    {
        _settingText = true;
        try
        {
            QueryBox.Text = text;
            QueryBox.CaretIndex = text.Length;
        }
        finally { _settingText = false; }
        Placeholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderActions()
    {
        _armed = null;
        var level = _levels[^1];
        var filter = QueryBox.Text.Trim().ToLowerInvariant();
        bool top = _levels.Count == 1;
        Placeholder.Text = level.Input is { } prompt ? prompt.InputPlaceholder ?? "Type…" : "Filter actions…";

        List<ActionRow> rows;
        if (level.Input is { } input)
        {
            IReadOnlyList<ResultAction> built;
            try { built = input.Input!(QueryBox.Text); }
            catch (Exception e)
            {
                Log.Error($"input {input.Title}", e);
                built = [];
            }
            rows = built.Select((action, i) => new ActionRow(action, i == 0 && !action.IsInert, null)).ToList();
        }
        else if (filter.Length == 0)
        {
            rows = level.Actions.Select((action, i) => new ActionRow(action, top && i == 0, null)).ToList();
        }
        else
        {
            // This level's rows, plus the rows of its submenus ("admin" finds Open shell › Terminal as administrator).
            // Submenu rows must match at least as a substring, so loose subsequence matches don't flood the list.
            var candidates = new List<(ResultAction Action, string Title, int Order, bool Nested)>();
            for (int i = 0; i < level.Actions.Count; i++)
            {
                var action = level.Actions[i];
                candidates.Add((action, action.Title, i * 100, false));
                if (action.Input is not null || action.Children is not { } children) continue;
                IReadOnlyList<ResultAction> inner;
                try { inner = children(); }
                catch (Exception e) { Log.Error($"submenu {action.Title}", e); continue; }
                for (int j = 0; j < inner.Count; j++)
                {
                    var child = inner[j];
                    var title = child.Title.StartsWith(action.Title, StringComparison.OrdinalIgnoreCase)
                        ? child.Title : $"{action.Title} › {child.Title}";
                    candidates.Add((child, title, i * 100 + j + 1, true));
                }
            }
            rows = candidates
                .Select(c => (c.Action, c.Title, c.Order, Match: Fuzzy.Match(filter, c.Title), c.Nested))
                .Where(c => c.Match.Found && (!c.Nested || c.Match.Quality >= MatchQuality.Substring))
                .OrderByDescending(c => c.Match)
                .ThenBy(c => c.Order)
                .Select(c => new ActionRow(c.Action, top && c.Order == 0, Fuzzy.FindPositions(filter, c.Title), c.Title))
                .ToList();
        }

        for (int i = 0; i < rows.Count && i < 10; i++) rows[i].Number = (i + 1) % 10;
        StopSelectionMotion();
        ActionList.ItemsSource = rows;
        if (rows.Count > 0) ActionList.SelectedIndex = 0;
        CrumbText.Text = string.Join("  ›  ", _levels.Select(l => l.Title));
        UpdateFooter();
    }

    private void UpdateActionFooter()
    {
        bool input = _levels.Count > 0 && _levels[^1].Input is not null;
        if (ActionList.SelectedItem is not ActionRow row)
        {
            Footer.Text = input ? "Type, then ↵   Esc back" : "No matching actions   ← back   Esc back";
            return;
        }
        if (row.Action.IsInert)
        {
            Footer.Text = "Esc back";
            return;
        }
        if (row.IsArmed)
        {
            Footer.Text = "↵ again to confirm   any other key cancels";
            return;
        }
        var parts = new List<string> { row.Action.IsSubmenu ? "↵ or → open" : "↵ run" };
        if (row.Action.Shifted is { } shifted) parts.Add("Shift+↵ " + shifted.Title);
        if (ActionList.Items.Count > 1) parts.Add("Ctrl+1‒0 row");
        // ← only goes back with an empty box; in a text-entry level it moves the caret otherwise.
        if (!input || QueryBox.Text.Length == 0) parts.Add("← back");
        parts.Add("Esc back");
        Footer.Text = string.Join("   ", parts);
    }

    /// <summary>Runs an action: opens a submenu, arms a confirmation, or hides the launcher and runs it.</summary>
    private async Task Execute(ResultItem item, ResultAction action, ActionRow? row)
    {
        if (action.IsInert) return;
        if (action.IsSubmenu)
        {
            if (!InActionMode) return;
            OpenSubmenu(action);
            return;
        }
        if (action.Flags.HasFlag(ActionFlags.Confirm))
        {
            // Only from the list, and only on a second press of the same row.
            if (row is null) return;
            if (!ReferenceEquals(_armed, row))
            {
                if (_armed is not null) _armed.IsArmed = false;
                _armed = row;
                row.IsArmed = true;
                UpdateFooter();
                return;
            }
        }

        var wm = _wm;
        if (action.Flags.HasFlag(ActionFlags.KeepOpen))
        {
            await _actions.Run(item, action, wm);
            if (IsVisible) AfterKeepOpen(action);
            return;
        }
        HideLauncher(restoreFocus: action.Flags.HasFlag(ActionFlags.RestoreFocus));
        await _actions.Run(item, action, wm);
    }

    /// <summary>After an action that keeps the launcher open: search its follow-up query (e.g. a new alias, to show
    /// it working), or rebuild the action list, whose rows may have changed (e.g. a removed alias).</summary>
    private void AfterKeepOpen(ResultAction action)
    {
        if (action.ThenQuery is { } query)
        {
            CloseActions();
            SetQueryText(query);
            Refresh(keepSelection: false);
            return;
        }
        if (!InActionMode) { Refresh(keepSelection: true); return; }

        try { foreach (var level in _levels) level.Load(); }
        catch (Exception e) { Log.Error("rebuilding the action list", e); }
        // A submenu that's now empty (its last alias removed) closes.
        while (_levels.Count > 1 && _levels[^1].Input is null && _levels[^1].Actions.Count == 0) _levels.RemoveAt(_levels.Count - 1);
        SetQueryText("");
        RenderActions();
    }

    /// <summary>Enter on the result list: a matching shortcut (Ctrl+↵, …) or the default action;
    /// Shift picks the default's "stay" variant.</summary>
    private void HandleEnter(ModifierKeys modifiers)
    {
        if (InActionMode)
        {
            if (ActionList.SelectedItem is not ActionRow row || _actionItem is not { } owner) return;
            var action = modifiers.HasFlag(ModifierKeys.Shift) && row.Action.Shifted is { } shifted ? shifted : row.Action;
            _ = Execute(owner, action, row);
            return;
        }

        if (Results.SelectedItem is ResultItem { ScopeLink: { } link }) { SetScope(link); return; }
        var actions = SelectedActions(out var item);
        if (item is null || actions.Count == 0) return;
        var chord = KeyChord.From(Key.Enter, modifiers);
        var chosen = chord.Modifiers == ModifierKeys.None ? null : ResultAction.Find(actions, chord, allowConfirm: false);
        chosen ??= chord.Modifiers.HasFlag(ModifierKeys.Shift) && actions[0].Shifted is { } stay ? stay : actions[0];
        _ = Execute(item, chosen, null);
    }

    /// <summary>A Ctrl chord: runs the matching action of the selected result (or of the open list).</summary>
    private bool TryShortcut(Key key, ModifierKeys modifiers)
    {
        var chord = KeyChord.From(key, modifiers);
        if (!chord.Modifiers.HasFlag(ModifierKeys.Control)) return false;

        ResultItem? item;
        IReadOnlyList<ResultAction> actions;
        if (InActionMode) { item = _actionItem; actions = _levels[^1].Actions; }
        else actions = SelectedActions(out item);
        if (item is null || ResultAction.Find(actions, chord, allowConfirm: false) is not { } action) return false;
        _ = Execute(item, action, null);
        return true;
    }

    // ---- input -----------------------------------------------------------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    /// <summary>Launcher keys; returns false for keys the search box should get.</summary>
    private bool HandleKey(Key key, ModifierKeys mods)
    {
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);

        // A pending confirmation only survives a second Enter.
        if (_armed is not null && key is not (Key.Enter or Key.LeftShift or Key.RightShift))
        {
            _armed.IsArmed = false;
            _armed = null;
            UpdateFooter();
            if (key == Key.Escape) return true;
        }

        // Ctrl+J / Ctrl+N down, Ctrl+P up (navigation.emacsKeys): the results, folder browsing and the action list.
        if (NavigationKeys.Step(key, mods, _settings?.Current.Navigation.EmacsKeys ?? true) is { } step)
        {
            Move(step, wrap: true);
            return true;
        }

        switch (key)
        {
            case Key.Escape:
                if (InActionMode) Back();
                else if (Browsing) CloseBrowse(restore: true);
                else HideLauncher(restoreFocus: true);
                return true;
            case Key.OemComma when ctrl && !shift:
                SettingsRequested?.Invoke();
                return true;
            case Key.S when ctrl && Browsing && !InActionMode:
                if (shift) _browser.ReverseSort();
                else _browser.NextSort();
                Refresh(keepSelection: true);
                return true;
            case Key.Left or Key.Back when Browsing && !InActionMode && QueryBox.Text.Length == 0:
                BrowseUp();
                return true;
            case Key.Down: Move(1, wrap: true); return true;
            case Key.Up: Move(-1, wrap: true); return true;
            case Key.Tab when ctrl:
                if (!InActionMode && !Browsing) CycleScope(shift ? -1 : 1);
                return true;
            case Key.Tab: Move(shift ? -1 : 1, wrap: true); return true;
            case Key.Back when _scope != SearchScope.All && !InActionMode && !Browsing && QueryBox.Text.Length == 0:
                SetScope(SearchScope.All);
                return true;
            case Key.PageDown: Move(8); return true;
            case Key.PageUp: Move(-8); return true;
            case Key.Enter:
                HandleEnter(mods);
                return true;
            case Key.K when ctrl && !shift:
                OpenActions();
                return true;
            case Key.Right when !ctrl && QueryBox.SelectionLength == 0 && QueryBox.CaretIndex == QueryBox.Text.Length:
                if (!InActionMode)
                {
                    // Folders open inside the launcher (Ctrl+K still lists their actions); everything else lists actions.
                    if (Results.SelectedItem is ResultItem { BrowsePath: { } folder }) OpenFolder(folder);
                    else if (Results.SelectedItem is ResultItem { ScopeLink: { } link }) SetScope(link);
                    else OpenActions();
                }
                else if (ActionList.SelectedItem is ActionRow { Action.IsSubmenu: true } row) OpenSubmenu(row.Action);
                else return false;
                return true;
            case Key.Left when InActionMode && QueryBox.Text.Length == 0:
                Back();
                return true;
        }

        if (ctrl && InActionMode && KeyChord.From(key, mods).Key is >= Key.D0 and <= Key.D9 and var digit)
        {
            RunNumberedRow(digit - Key.D0, shift);
            return true;
        }

        return ctrl && TryShortcut(key, mods);
    }

    /// <summary>Ctrl+1‒9 and Ctrl+0 in the action list: run (or open, or arm) the row with that number, as Enter would.</summary>
    private void RunNumberedRow(int number, bool shift)
    {
        int index = number == 0 ? 9 : number - 1;
        if (_actionItem is not { } owner || index >= ActionList.Items.Count || ActionList.Items[index] is not ActionRow row) return;
        ActionList.SelectedIndex = index;
        ActionList.ScrollIntoView(row);
        UpdateFooter();
        var action = shift && row.Action.Shifted is { } shifted ? shifted : row.Action;
        _ = Execute(owner, action, row);
    }

    /// <summary>Moves the selection. With <paramref name="wrap"/> (↑ ↓ Tab), stepping past either end goes to the other
    /// end; Page Up / Page Down stop at the ends.</summary>
    private void Move(int delta, bool wrap = false)
    {
        var list = InActionMode ? ActionList : Results;
        int count = list.Items.Count;
        if (count == 0) return;
        int next = list.SelectedIndex + delta;
        next = wrap ? ((next % count) + count) % count : Math.Clamp(next, 0, count - 1);
        // Section headers can't be selected: keep going the same way (or back, at a clamped end).
        int step = delta >= 0 ? 1 : -1;
        for (int tries = 0; tries < count && IsHeaderRow(list, next); tries++)
        {
            int candidate = next + step;
            if (wrap) next = ((candidate % count) + count) % count;
            else if (candidate < 0 || candidate >= count) { step = -step; next += step; }
            else next = candidate;
        }
        if (IsHeaderRow(list, next)) return;
        var from = list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListBoxItem;
        list.SelectedIndex = next;
        // At the top, show the first section's header too.
        if (list == Results && next == 1 && IsHeaderRow(list, 0)) list.ScrollIntoView(list.Items[0]);
        list.ScrollIntoView(list.SelectedItem);
        UpdateFooter();
        AnimateSelection(list, from, next);
    }

    private static bool IsHeaderRow(ListBox list, int index) =>
        index >= 0 && index < list.Items.Count && list.Items[index] is ResultItem { IsHeader: true };

    // ---- selection motion --------------------------------------------------------

    private static readonly Duration FillIn = new(TimeSpan.FromMilliseconds(90)), FillOut = new(TimeSpan.FromMilliseconds(120)),
        BarIn = new(TimeSpan.FromMilliseconds(180)), BarOut = new(TimeSpan.FromMilliseconds(80));
    private static readonly BackEase Spring = CreateSpring();
    private readonly HashSet<ListBoxItem> _moving = [];

    private static BackEase CreateSpring()
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 };
        ease.Freeze();
        return ease;
    }

    /// <summary>↑ ↓ moved the selection: the new row's 3 px accent bar springs up from its centre (180 ms, a small
    /// overshoot) while its fill and Enter hint fade in (90 ms); the old row's fill fades out (120 ms) and its bar
    /// collapses (80 ms). Typing re-selects without motion, so the list stays calm while the results change.</summary>
    private void AnimateSelection(ListBox list, ListBoxItem? from, int index)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var to = list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
        if (from is not null && !ReferenceEquals(from, to)) PlaySelection(from, selected: false);
        if (to is not null)
        {
            if (!ReferenceEquals(from, to)) PlaySelection(to, selected: true);
            return;
        }
        // Wrapping past an end scrolls a row into view that has no container yet.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (IsVisible && list.SelectedIndex == index && list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row)
                PlaySelection(row, selected: true);
        });
    }

    private void PlaySelection(ListBoxItem row, bool selected)
    {
        var template = row.Template;
        if (template?.FindName("RowSurface", row) is not UIElement surface || template.FindName("SelectionAccent", row) is not UIElement bar) return;
        if (bar.RenderTransform is not ScaleTransform { IsFrozen: false } scale) bar.RenderTransform = scale = new ScaleTransform();
        // Stop: when done, the template's IsSelected setters hold the end state.
        if (selected)
        {
            surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, FillIn) { FillBehavior = FillBehavior.Stop });
            bar.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0, 1, BarIn) { EasingFunction = Spring, FillBehavior = FillBehavior.Stop });
            EnterHintOf(row)?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, FillIn) { FillBehavior = FillBehavior.Stop });
        }
        else
        {
            surface.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, FillOut) { FillBehavior = FillBehavior.Stop });
            bar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 1, BarOut) { FillBehavior = FillBehavior.Stop });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0, BarOut) { FillBehavior = FillBehavior.Stop });
        }
        _moving.Add(row);
    }

    private static UIElement? EnterHintOf(ListBoxItem row) =>
        row.Template?.FindName("RowContent", row) is ContentPresenter content
            ? content.ContentTemplate?.FindName("EnterHint", content) as UIElement
            : null;

    /// <summary>Ends running selection motion before the rows are replaced, so a recycled row never shows a fading
    /// fill that belonged to another result.</summary>
    private void StopSelectionMotion()
    {
        if (_moving.Count == 0) return;
        foreach (var row in _moving)
        {
            var template = row.Template;
            (template?.FindName("RowSurface", row) as UIElement)?.BeginAnimation(OpacityProperty, null);
            if (template?.FindName("SelectionAccent", row) is UIElement bar)
            {
                bar.BeginAnimation(OpacityProperty, null);
                (bar.RenderTransform as ScaleTransform)?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
            EnterHintOf(row)?.BeginAnimation(OpacityProperty, null);
        }
        _moving.Clear();
    }

    // ---- scopes ----------------------------------------------------------------

    private readonly List<(SearchScope Scope, ChamferBorder Chip, TextBlock Name)> _chips = [];

    /// <summary>The chip strip under the search box: the always-visible legend of the prefixes.</summary>
    private void BuildScopeChips()
    {
        foreach (var (scope, name, prefix, _) in Scopes.List)
        {
            var label = new TextBlock { Text = name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(label);
            if (prefix is { } p)
                panel.Children.Add(new TextBlock
                {
                    Text = p.ToString(), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("FaintBrush"), FontFamily = (FontFamily)FindResource("MonoFont"),
                });
            var chip = new ChamferBorder
            {
                Child = panel, Cut = 4, Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand,
                ToolTip = prefix is { } q ? $"Type {q} first, or Ctrl+Tab" : "Ctrl+Tab",
            };
            chip.MouseLeftButtonUp += (_, e) => { SetScope(scope); e.Handled = true; };
            ScopeStrip.Children.Add(chip);
            _chips.Add((scope, chip, label));
        }
        UpdateScopeStrip();
    }

    private void UpdateScopeStrip()
    {
        ScopeStrip.Visibility = InActionMode || Browsing ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (scope, chip, name) in _chips)
        {
            bool on = scope == _scope;
            // Transparent, not null, so the whole chip takes the click.
            chip.Background = on ? (Brush)FindResource("FocusFaceBrush") : Brushes.Transparent;
            chip.BorderBrush = on ? (Brush)FindResource("AccentBrush") : null;
            name.Foreground = (Brush)FindResource(on ? "FocusTextBrush" : "MutedBrush");
            name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Switches scope; <paramref name="text"/> replaces the query (what followed a typed prefix).</summary>
    private void SetScope(SearchScope scope, string? text = null)
    {
        _scope = scope;
        if (text is not null) SetQueryText(text);
        Placeholder.Text = PlaceholderText;
        Refresh(keepSelection: false);
    }

    private void CycleScope(int delta)
    {
        int index = Math.Max(0, _available.ToList().IndexOf(_scope));
        int count = _available.Count;
        SetScope(_available[((index + delta) % count + count) % count]);
    }

    /// <summary>Settings that apply when the launcher opens (it's hidden while the settings window is used):
    /// the most the window's width may be (<see cref="PlaceOn"/> fits it to the screen) and which scope chips are offered.</summary>
    private void ApplySettings()
    {
        _widthDip = _settings?.Current.WindowWidth ?? LauncherSettings.DefaultWindowWidth;
        var available = _search.AvailableScopes();
        if (available.SequenceEqual(_available)) return;
        _available = available;
        foreach (var (scope, chip, _) in _chips)
            chip.Visibility = available.Contains(scope) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Results_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ResultItem item) return;
        Results.SelectedItem = item;
        HandleEnter(Keyboard.Modifiers);
        e.Handled = true;
    }

    private void ActionList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ActionRow row) return;
        ActionList.SelectedItem = row;
        HandleEnter(Keyboard.Modifiers);
        e.Handled = true;
    }
}

/// <summary>The Emacs-style selection keys (<c>navigation.emacsKeys</c>): Ctrl+J and Ctrl+N down, Ctrl+P up. Ctrl alone,
/// so Ctrl+Shift+N and the like stay free; Ctrl+K keeps opening the action list.</summary>
internal static class NavigationKeys
{
    /// <summary>+1 (down), -1 (up), or null when the chord isn't one of them or the keys are off.</summary>
    public static int? Step(Key key, ModifierKeys modifiers, bool enabled)
    {
        if (!enabled || modifiers != ModifierKeys.Control) return null;
        return key switch
        {
            Key.J or Key.N => 1,
            Key.P => -1,
            _ => null,
        };
    }
}

/// <summary>One row of the action list.</summary>
internal sealed class ActionRow(ResultAction action, bool isDefault, int[]? matches, string? title = null) : INotifyPropertyChanged
{
    private bool _armed;

    public ResultAction Action => action;

    /// <summary>Ctrl+N runs this row (1‒9, then 0 for the tenth); null past the tenth.</summary>
    public int? Number { get; set; }
    public string NumberLabel => Number?.ToString() ?? "";
    public Visibility NumberVisibility => Number is null ? Visibility.Collapsed : Visibility.Visible;
    public string Glyph => action.Glyph;
    public string Detail => action.Detail ?? "";
    public Visibility DetailVisibility => Detail.Length > 0 && !IsArmed ? Visibility.Visible : Visibility.Collapsed;
    public bool IsDestructive => action.Flags.HasFlag(ActionFlags.Destructive);
    public bool IsInert => action.IsInert;

    public string ShortcutLabel => action.IsSubmenu
        ? (action.Hint is { } hint ? hint + "  ›" : "›")
        : action.IsInert ? ""
        // Ctrl+digit labels are left out: in this list Ctrl+N runs row N, shown by the number on the left.
        : (action.Shortcut is { } chord && !IsCtrlDigit(chord) ? chord.Label : null) ?? action.Hint ?? (isDefault ? "↵" : "");

    private static bool IsCtrlDigit(KeyChord chord) =>
        chord.Key is >= Key.D0 and <= Key.D9 && chord.Modifiers == ModifierKeys.Control;
    public Visibility ShortcutVisibility => ShortcutLabel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public HighlightedText TitleText => IsArmed
        ? new(action.ConfirmTitle ?? "Press ↵ again: " + action.Title, null)
        : new(title ?? action.Title, matches);

    public bool IsArmed
    {
        get => _armed;
        set
        {
            _armed = value;
            PropertyChanged?.Invoke(this, new(nameof(IsArmed)));
            PropertyChanged?.Invoke(this, new(nameof(TitleText)));
            PropertyChanged?.Invoke(this, new(nameof(DetailVisibility)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
