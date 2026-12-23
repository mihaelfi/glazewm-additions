using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>
/// The launcher's parts and how they're wired together (the composition root). The order matters: the settings come
/// first (the statics and the providers read them), then the providers, the window, and last the hotkeys and the pipe,
/// so nothing reaches a part that isn't there yet. <c>App.xaml.cs</c> keeps the process's lifetime: the single instance,
/// crash handling, the pipe's commands and quitting.
/// </summary>
public partial class App
{
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_window), nameof(_settings), nameof(_glaze), nameof(_usage),
        nameof(_workspaces), nameof(_aliases), nameof(_shellIndex), nameof(_hotkey), nameof(_keysHotkey))]
    private void Compose()
    {
        var sta = new StaWorker("shell");
        var icons = new IconCache(sta);
        var shellIndex = _shellIndex = new ShellIndex(sta);
        _usage = new UsageStore();
        _usage.Load();
        // Aliases, the hotkey, the search options, the window width and the shortcut folders read the settings.
        _settings = new SettingsStore();
        _settings.Load();
        _settings.Watch();
        var learningSettings = _settings;
        _usage.Learning = () => learningSettings.Current.Search.LearnFromPicks;
        _usage.Diagnostics = () => learningSettings.Current.Search.RankingDiagnostics;
        _settings.Changed += s =>
        {
            if (!s.Search.LearnFromPicks || !s.Search.RankingDiagnostics) _usage.BreakSequence();
        };
        WorkspaceGroups.LeftToRight = _settings.Current.WorkspaceOrder == WorkspaceGroups.LeftToRightOrder;
        ActionKits.PreferredShell = () => _settings.Current.Shell.Default;
        _settings.Changed += s => Dispatcher.BeginInvoke(() => OnWorkspaceOrderChanged(s));
        // An alias's target is described by the provider that has it (IAliasTargets), or by its plugin.
        SearchEngine? search = null;
        var aliases = _aliases = new AliasBook(_settings, target => search?.DescribeAlias(target) ?? _plugins?.Describe(target));
        // Reads the build, the Settings app's pages and the policies in the background, ready before the first $.
        var settingsProvider = new SettingsPageSearchProvider(new WindowsSettingsSystem(), new ShellSettingsOpener());
        var siteIcons = new SiteIcons();
        bool siteIconsOn = _settings.Current.BrowserTabs.SiteIcons;
        _settings.Changed += s =>
        {
            // Only when the setting turns off (Changed comes one at a time, in order): not on every later change.
            bool on = s.BrowserTabs.SiteIcons;
            if (siteIconsOn && !on) siteIcons.Clear();
            siteIconsOn = on;
        };
        _glaze = new GlazeClient();
        var glaze = _glaze;
        var identity = new WindowIdentity();
        var actions = new Actions(_glaze, _usage, identity);
        // Windows their app hid (tray apps), which GlazeWM drops from its tree: remembered from its snapshots.
        var hiddenWindows = actions.Hidden = new HiddenWindows(Win32WindowStates.Instance);
        hiddenWindows.Attach(_glaze);
        // Open another / Restart as administrator on window results; a restart that didn't happen is said in the tray.
        var settingsForElevation = _settings;
        var elevation = actions.Elevation = new WindowElevation(new Win32Elevation(), () => settingsForElevation.Current.WindowActions,
            () => shellIndex.Apps);
        elevation.Notify += (title, text) => Dispatcher.BeginInvoke(() => _tray?.Notify(title, text));
        var index = new IndexClient();
        var settingsStore = _settings;
        IndexStarter.Configure(() => settingsStore.Current.FileIndex);
        IndexStarter.EnsureRunningSoon();
        var files = new FileSearchProvider(index, shellIndex, _settings);
        // Typed paths and environment variables (%): the registry's variables are read in the background on each open.
        var environment = new EnvironmentTable();
        _ = environment.RefreshAsync();
        var openWith = OpenWith.Shared = new OpenWith(_settings, shellIndex, index);
        // Explorer's tabs are read and switched on the shell worker, as icons are: COM and UI Automation, never the UI thread.
        var explorerTabs = new ExplorerTabs(sta);
        ExplorerFolders.Shared = new ExplorerFolders(_settings, explorerTabs, _glaze, actions);
        // Browser tabs are read once per launcher open, for every result that needs them.
        var browserTabs = new BrowserTabReader();
        // One private copy of each profile's History, read by favorites (open detection) and tab URLs; deleted only
        // when neither needs it.
        var favoriteHistory = new FavoriteHistory();
        var tabUrls = new TabUrls(favoriteHistory.Copies);
        bool detectOpen = _settings.Current.Favorites.DetectOpen, inferUrls = _settings.Current.BrowserTabs.InferUrls;
        _settings.Changed += s =>
        {
            bool detect = s.Favorites.DetectOpen, infer = s.BrowserTabs.InferUrls;
            if (inferUrls && !infer) tabUrls.Clear();
            if (detectOpen && !detect) Background.Run("favorites: clearing History copies", () => favoriteHistory.Clear(deleteCopies: !infer));
            else if (inferUrls && !infer && !detect) Background.Run("favorites: clearing History copies", () => favoriteHistory.Clear());
            (detectOpen, inferUrls) = (detect, infer);
        };
        // Screenshots of browser tabs while in front, for background tabs' previews: in memory only, never private windows.
        var tabCaptures = new TabCaptures(new PrintWindowCapturer(), () => settingsStore.Current.Preview is { Enabled: true, TabCaptures: true });
        bool capturing = tabCaptures.Enabled;
        _settings.Changed += s =>
        {
            bool on = s.Preview is { Enabled: true, TabCaptures: true };
            if (capturing && !on) tabCaptures.Clear();
            capturing = on;
        };
        long focused = 0;
        _glaze.FocusChanged += handle =>
        {
            // Focus left a browser window: picture its front tab as it was.
            long left = Interlocked.Exchange(ref focused, handle);
            if (left == 0 || left == handle) return;
            if (glaze.Snapshot.Windows.FirstOrDefault(w => w.Handle == left) is { } window && BrowserProfile.For(window.ProcessName) is not null)
                tabCaptures.FocusLeft(window, browserTabs.TabsOf);
        };
        // Recent windows (W2): memory only; forgotten when GlazeWM goes away, the session is locked or the setting is off.
        var history = new FocusHistory(handle => Native.GetWindowThreadProcessId((IntPtr)handle, out uint pid) == 0 ? 0 : (int)pid)
        {
            Enabled = _settings.Current.WindowActions.RecentWindows,
            // A browser window is private, not, or not known yet (its profile is read when the launcher opens).
            Privacy = window =>
            {
                if (BrowserProfile.For(window.ProcessName) is null) return false;
                var profile = browserTabs.CachedProfile(window);
                return profile.IsPrivate ? true : profile.Settled ? false : null;
            },
        };
        _settings.Changed += s => history.Enabled = s.WindowActions.RecentWindows;
        history.ItemsEnabled = _settings.Current.WindowActions.RecentItems;
        _settings.Changed += s => history.ItemsEnabled = s.WindowActions.RecentItems;
        _glaze.FocusChanged += handle => history.Focused(handle, glaze.Snapshot);
        _glaze.ConnectionChanged += connected => { if (!connected) history.Clear(); };
        Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect
                or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect or Microsoft.Win32.SessionSwitchReason.SessionLogoff)
                history.Clear();
        };
        var favorites = new FavoriteSearchProvider(_glaze, actions, _settings, browserTabs, siteIcons, favoriteHistory);
        // The window in front when the launcher opens (#, Alt+Shift+N while open, @N, the home row); Explorer's folder
        // and selection are read on the shell worker.
        var front = _front = new FrontWindowSource(actions, () => settingsStore.Current.FrontWindow, new Win32WindowFacts(),
            handle => explorerTabs.ReadFrontAsync(handle));
        // .\ and ..\ start from the Explorer folder in front, else the profile.
        var pathRows = new PathRows(environment, new PathChildren(index), files.Existence, index,
            () => front.Current?.Explorer is { IsShellOnly: false } explorer ? explorer.Folder : null);
        // Shortcut folders: scanned on the shell worker (.lnk files are COM) and watched for changes, never polled.
        var shortcutIndex = new ShortcutFolderIndex(_settings, sta);
        var shortcuts = new ShortcutSearchProvider(shortcutIndex);
        // Clipboard history: clipboard.db and clipboard-images\ in the data folder, written on its own thread; the
        // listener starts below.
        var clipboard = _clipboard = new ClipboardHistory(() => settingsStore.Current.Clipboard, Paths.DataDir);
        clipboard.Configure(_settings.Current.Search.Providers.Clipboard, _settings.Current.Clipboard.KeepAfterRestart);
        var paster = new ClipboardPaster(new WpfClipboardWriter(), new Win32PasteInput());
        // Recent searches (;): search-history.db in the data folder, written in the background; recorded after a pick below.
        var searches = _searches = new SearchHistory(Paths.File(SearchHistory.FileName), () => settingsStore.Current.Search.RecentSearchesKeep);
        searches.Load();
        // Plugins (docs/plugins.md): live ones connect to their pipe, stdio ones are described in the plugins folder.
        var plugins = _plugins = new PluginHost(_settings,
            new PluginServices(actions, paster, () => _window?.PreviousForeground ?? IntPtr.Zero, identity, browserTabs.CachedProfile),
            manifestDir: Paths.File("plugins"));
        // W4: a tab or document the user brought to the front joins the window visit it belongs to (never a private one).
        plugins.ItemActivated += a =>
        {
            if (a.Cause != ActivationCause.Other && a.Instance.ProcessId is { } pid)
                history.ItemActivated(new ItemRef(a.PluginId, a.Instance.Order, a.SearchId, a.Item.Id, a.Item.Profile), pid);
        };
        // W6: the # list's review rows, from the user's review links.
        ReviewLinkActions.Shared = new ReviewLinkActions(() => settingsStore.Current, plugins, actions,
            hwnd => browserTabs.Tabs.Where(t => t.Host.Handle == hwnd && t.IsActive && !t.IsPrivate && t.Url is { Length: > 0 }).Select(t => t.Url!));
        var tabProvider = new BrowserTabSearchProvider(_glaze, identity, actions, _settings, siteIcons, reader: browserTabs, tabUrls: tabUrls,
            captures: tabCaptures, superseded: () => plugins.SupersededProcesses(PluginParser.BrowserTabsBuiltin),
            supersedingPages: () => plugins.SupersedingPages(PluginParser.BrowserTabsBuiltin));
        var explorerTabRows = new ExplorerTabSearchProvider(_glaze, identity, actions, explorerTabs);
        // W7: saved projects (projects.json), only while projects.enabled is on.
        var projects = ProjectService.Shared = new ProjectService(() => settingsStore.Current.Projects.Enabled,
            new ProjectStore(Paths.File("projects.json")), new LiveProjectWorld(_glaze, () => explorerTabRows.Tabs, plugins, actions),
            new ShellProjectOpener());
        var keyCatalog = new KeyCatalogCache();
        // Running processes (&): one system call per sample, only while the list is shown (ProcessTable.cs).
        var processTable = new ProcessTable(new Win32ProcessSystem());
        _settings.Changed += s => { if (!s.Search.Providers.Processes) processTable.Clear(); };
        search = new SearchEngine(
            [
                new AppSearchProvider(shellIndex, identity, actions, hiddenWindows),
                new WindowSearchProvider(identity, actions, shellIndex, aliases, hiddenWindows, history, new RecentItemRows(plugins, history), browserTabs.CachedProfile),
                tabProvider,
                favorites,
                explorerTabRows,
                new FolderSearchProvider(shellIndex),
                shortcuts,
                new CommandSearchProvider(actions, keyCatalog, () => settingsStore.Current.WindowActions.RecentWindows,
                    () => _present?.IsOn == true, plugins.Statuses, () => _present?.Paused == true),
                new ProjectSearchProvider(projects),
                // Lock, sleep, shut down…: Win32 calls on the launcher's own window and token (WindowsSession.cs).
                new WindowsActionSearchProvider(new WindowsSession(() => _window?.Handle ?? IntPtr.Zero), _usage.Save),
                new ClipboardCommandProvider(clipboard),
                // Windows Settings pages and classic tools ($): the table narrowed to this build and its policies.
                settingsProvider,
                new WorkspaceSearchProvider(actions),
                // Under "Go to workspace N": "Move notepad to workspace N" for the window in front; the home row.
                new FrontWindowSearchProvider(front, actions),
                files,
                // Typed paths (C:\Win, \\server\share, ~\Docs, .\) and the % scope; nothing waits on a disk or server.
                new PathSearchProvider(pathRows, environment),
                new EnvSearchProvider(environment, pathRows, files.Existence),
                // The cheat sheet (!): reads GlazeWM's config.yaml (never writes it); Enter sends a binding's commands as they are.
                new KeySearchProvider(_settings, command => glaze.RunCommand(command), () => _hotkey?.Text, keyCatalog,
                    pluginKeys: plugins.DeclaredShortcuts),
                // Clipboard history ("): Enter pastes into the window that was in front when the launcher opened.
                new ClipboardSearchProvider(clipboard, paster, () => _window?.PreviousForeground ?? IntPtr.Zero)
                {
                    Aliases = aliases,
                    // Copy / Paste selection: the text selected in the preview; View large: an image over the screen.
                    PreviewSelection = id => _window?.PreviewSelection(id),
                    ViewImage = target => _window?.OpenImageView(target),
                },
                // The calculator (=, and math typed in All): its own parser, no eval; Enter copies the result.
                new CalculatorSearchProvider(paster, () => _window?.PreviousForeground ?? IntPtr.Zero),
                // Task Manager in the launcher (&): End process takes a second Enter; never the launcher's own stack.
                new ProcessSearchProvider(processTable, actions, () => settingsStore.Current),
                // Web search (??): one row; Enter opens the search page in the default browser, nothing is sent before.
                new WebSearchProvider(() => settingsStore.Current),
                // Recent searches (;): Enter searches again, Ctrl+Enter opens what it found last time.
                new RecentSearchProvider(searches, token => search?.ScopeFor(token), text => paster.Copy(text)),
                new RecentSearchCommandProvider(searches),
                // The first-run tip on top of the home screen (F1, Ctrl+K); using either key hides it for good.
                new KeysTipSearchProvider(() => settingsStore.Current is { Home.KeysTip: true, Search.Providers.Keys: true },
                    () => _window?.KeysTipUsed()),
            ],
            _usage, aliases, _settings, () => plugins.Providers) { Launcher = actions };

        _workspaces = new WorkspaceManager(_glaze);
        _ = new WindowRescue(_glaze, Dispatcher);

        _window = new MainWindow(_glaze, shellIndex, search, actions, icons, new FolderBrowser(index) { TypedPaths = pathRows.BrowseRows },
            _settings, front);
        files.Changed += _window.RefreshResults;
        _window.FileStatus = files.StatusFor;
        pathRows.Changed += _window.RefreshResults;
        environment.Changed += _window.RefreshResults;
        favorites.Changed += _window.RefreshResults;
        tabProvider.Changed += _window.RefreshResults;
        shortcutIndex.Changed += _window.RefreshResults;
        _ = shortcutIndex.StartAsync();
        openWith.CandidatesChanged += _window.RefreshActionInput;
        _window.SettingsRequested += () => OpenSettings(null);
        _window.PluginStatuses = plugins.Statuses;
        _window.SettingRequested += control => Execute(control is null ? "settings" : "setting:" + control);
        var hwnd = _window.Prepare();
        HwndSource.FromHwnd(hwnd)!.AddHook(WndProc);
        // WM_CLIPBOARDUPDATE on the launcher's own window (no polling); the switch starts and stops it.
        var clipboardListener = new ClipboardListener(hwnd, capture => clipboard.Add(capture), () => settingsStore.Current.Clipboard);
        clipboardListener.SetListening(_settings.Current.Search.Providers.Clipboard);
        _settings.Changed += s => Dispatcher.BeginInvoke(() =>
        {
            clipboardListener.SetListening(s.Search.Providers.Clipboard);
            clipboard.Configure(s.Search.Providers.Clipboard, s.Clipboard.KeepAfterRestart);
        });
        clipboard.Changed += _window.RefreshResults;
        // A search that opened a result is remembered (RecentSearchProvider.Remember says when).
        var engine = search;
        actions.Committed += (item, where) => RecentSearchProvider.Remember(searches, item, where,
            settingsStore.Current.Search.Providers.RecentSearches, _present?.PrivateView == true, engine.ScopeToken);
        processTable.Changed += _window.RefreshResults;
        plugins.ResultsChanged += _window.RefreshResults;
        plugins.PluginsChanged += _window.RefreshScopes;
        plugins.PluginsChanged += () => Dispatcher.BeginInvoke(() => _settingsWindow?.RefreshPlugins());
        plugins.Start();
        StartHotkeys(hwnd, _settings);
        // The notification-area icon: shows the launcher is running and opens Settings without knowing the hotkey.
        _tray = new TrayIcon(OnTrayCommand, () => _hotkey?.Text ?? "", () => _present?.IsOn == true, () => _present?.Paused == true, () => _present?.Status);
        _hotkey.StatusChanged += () => _tray?.Refresh();
        StartPresentMode(_glaze, _settings, _window, hwnd);
        StartFocusBorder(_glaze, _settings);
        // The workspace keys only mean something while GlazeWM runs; otherwise leave Alt+digits to other apps.
        _glaze.ConnectionChanged += connected => Dispatcher.BeginInvoke(() => SetWorkspaceHotkeys(hwnd, connected));
        _glaze.BindingModesChanged += OnBindingModesChanged;

        actions.InternalCommand += cmd => Dispatcher.BeginInvoke(() => Execute(cmd));

        _glaze.Start();
        // Warm the icons in the background, with known folders ahead of the larger app catalog.
        Background.Run("warming icons", async () =>
        {
            try { await shellIndex.Refresh(); }
            catch (Exception e) { Log.Error("app index", e); }
            foreach (var folder in shellIndex.Folders) icons.Request(folder.Path, knownFolderId: folder.Id);
            foreach (var app in shellIndex.Apps) icons.Request(app.IconPath);
        });
        Background.Run("launcher pipe", () => PipeServer(_cts.Token));
        // The first open after a start, and after the session was locked (Windows trims an idle launcher's pages), would
        // build and draw the window then; do it beforehand, once things have settled.
        var window = _window;
        void WarmUpSoon(string why) => _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => window.WarmUp(why)), TaskScheduler.Default);
        WarmUpSoon("start");
        Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock) WarmUpSoon("unlock");
        };
        // The browser extension's host runs from a copy of its own, so a browser never locks this folder (BrowserHost.cs).
        Background.Run("browser host", () => Log.Info($"browser host: {BrowserHostSetup.Refresh(AppContext.BaseDirectory, Paths.DataDir, DateTime.Now)}"));
    }

    /// <summary>
    /// The focused-window border (<see cref="FocusBorder"/>), the same on Windows 10 and 11 (GlazeWM's own border is off in
    /// its config). GlazeWM's focus events say which window; its config's border colour is the default colour.
    /// </summary>
    private void StartFocusBorder(GlazeClient glaze, SettingsStore settings)
    {
        var border = _focusBorder = new FocusBorder();
        string? glazeColor = GlazeBorderColor = FocusBorder.GlazeBorderColor(KeyCatalog.ConfigPath);
        bool? wasOn = null;
        void Apply(LauncherSettings s)
        {
            bool on = s.FocusBorder.Enabled;
            if (on != wasOn) Log.Info($"focus border: {(on ? "on" : "off")}");
            wasOn = on;
            border.Configure(on, s.FocusBorder.Argb(glazeColor), s.FocusBorder.Width, s.FocusBorder.CornerRadius);
            if (on) border.Track(FocusedWindow(glaze));
        }
        Apply(settings.Current);
        settings.Changed += s => Dispatcher.BeginInvoke(() => Apply(s));
        glaze.FocusChanged += handle => Dispatcher.BeginInvoke(() => border.Track((IntPtr)handle));
        // Connected: the snapshot says what has focus. Disconnected: GlazeWM isn't managing anything, so no border.
        glaze.ConnectionChanged += connected => Dispatcher.BeginInvoke(() => border.Track(connected ? FocusedWindow(glaze) : IntPtr.Zero));
        glaze.EventReceived += type =>
        {
            if (type != "user_config_changed") return;
            var color = FocusBorder.GlazeBorderColor(KeyCatalog.ConfigPath);
            Dispatcher.BeginInvoke(() => { glazeColor = GlazeBorderColor = color; Apply(settings.Current); });
        };
    }

    /// <summary>
    /// Present mode (<see cref="PresentMode"/>): off until the launcher command, tray or settings turns it on. It follows the
    /// launcher window (its own keys count while it's open) and the results it runs (what Enter did).
    /// </summary>
    private void StartPresentMode(GlazeClient glaze, SettingsStore settings, MainWindow window, IntPtr hwnd)
    {
        var present = _present = new PresentMode(glaze, settings, () => _hotkey?.Text, Dispatcher) { HotkeyWindow = hwnd };
        window.Presenting = () => present.IsOn;
        window.IsVisibleChanged += (_, e) => present.LauncherVisibilityChanged((bool)e.NewValue);
        window.Presenter = present;
        bool privateView = false;
        present.Changed += () =>
        {
            if (privateView != present.PrivateView)
            {
                privateView = present.PrivateView;
                window.HideLauncher(restoreFocus: true, "presentation view changed");
            }
            _tray?.Refresh();
            _settingsWindow?.RefreshPresentMode();
            window.RefreshResults();
        };
    }

    /// <summary>GlazeWM's focused border colour as its config has it (the settings window shows it as the default).</summary>
    internal static string? GlazeBorderColor { get; private set; }

    private static IntPtr FocusedWindow(GlazeClient glaze) =>
        (IntPtr)(glaze.Snapshot.Windows.FirstOrDefault(w => w.HasFocus)?.Handle ?? 0);

    /// <summary>A tray icon click or menu choice (UI thread).</summary>
    private void OnTrayCommand(TrayIcon.Command command)
    {
        Log.Info($"tray: {command}");
        switch (command)
        {
            case TrayIcon.Command.OpenLauncher: _window?.ShowLauncher(); break;
            case TrayIcon.Command.Settings: OpenSettings(null); break;
            case TrayIcon.Command.Keys: _window?.ShowLauncher(SearchScope.Keys); break;
            case TrayIcon.Command.Pause: if (_present is { } p) p.Pause(!p.Paused); break;
            case TrayIcon.Command.Clear: _present?.Clear(); break;
            case TrayIcon.Command.Replay: _present?.Replay(); break;
            case TrayIcon.Command.Present: _present?.Toggle(); break;
            case TrayIcon.Command.Quit: Quit(); break;
        }
    }

    /// <summary>The <c>workspaceOrder</c> setting changed (UI thread, like the workspace keys that read it).</summary>
    private void OnWorkspaceOrderChanged(LauncherSettings s)
    {
        bool leftToRight = s.WorkspaceOrder == WorkspaceGroups.LeftToRightOrder;
        if (leftToRight == WorkspaceGroups.LeftToRight) return;
        WorkspaceGroups.LeftToRight = leftToRight;
        Log.Info($"settings: workspace order is now {s.WorkspaceOrder}; syncing workspaces");
        _ = _workspaces?.SyncNow();
    }

    /// <summary>The launcher hotkey and the optional Keys hotkey, on the launcher window.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_hotkey), nameof(_keysHotkey))]
    private void StartHotkeys(IntPtr hwnd, SettingsStore settings)
    {
        var hotkey = _hotkey = new HotkeyService(hwnd, HotkeyId, settings, Dispatcher);
        var keysHotkey = _keysHotkey = new HotkeyService(hwnd, KeysHotkeyId, settings, Dispatcher, HotkeySpec.Keys);
        // The two keys can't be the same (Windows would refuse the second registration with a misleading reason); a
        // hand edit may still swap them (Partner).
        hotkey.Conflict = key => keysHotkey.Current == key ? "it's the Keys hotkey" : null;
        keysHotkey.Conflict = key => hotkey.Current == key ? "it's the launcher hotkey" : null;
        hotkey.Partner = keysHotkey;
        keysHotkey.Partner = hotkey;
        hotkey.Start();
        keysHotkey.Start();
    }
}
