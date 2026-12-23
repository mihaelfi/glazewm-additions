using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>
/// The launcher's settings, in a normal window (the launcher popup closes when it loses focus, so it can't hold
/// them). Opened by the "Launcher settings" command, Ctrl+, in the launcher, or <c>GlazeLauncher.exe --settings</c>.
/// Its pages are <see cref="SettingsPageList.All"/> (one partial file per area: General, Search, Clipboard, Present,
/// Open with, Aliases, Plugins, File index through GlazeIndex's pipe); the search box above them finds any setting
/// (<see cref="SettingsIndex"/>, SettingsWindow.Find.cs). Every change is saved at once; there is no Save button.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>A list row: title, a muted line, an optional tag at the right, and what it stands for.</summary>
    public sealed record Row(string Title, string Subtitle, string? Tag = null, object? Value = null)
    {
        public Visibility TagVisibility => string.IsNullOrEmpty(Tag) ? Visibility.Collapsed : Visibility.Visible;
    }

    public sealed record PageItem(string Key, string Title, string Glyph)
    {
        /// <summary>What UI Automation reads for a row the list hasn't drawn yet.</summary>
        public override string ToString() => Title;
    }

    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;
    private readonly HotkeyService _hotkey;
    private readonly HotkeyService _keysHotkey;
    private readonly PluginHost? _plugins;
    /// <summary>The learned order (Search &amp; ranking's Reset button and counts); null in tests.</summary>
    private readonly UsageStore? _usage;
    /// <summary>Recent searches (Search &amp; ranking's count and Clear button); null in tests.</summary>
    private readonly SearchHistory? _searches;
    /// <summary>The hotkey field waiting for new keys, if any.</summary>
    private TextBox? _capturing;
    private IndexClient _index = new(); // its own back-off: a new one on Refresh retries at once
    private List<OpenWithRule> _rules = [];
    private bool _loading;
    private bool _indexLoaded;

    internal SettingsWindow(SettingsStore settings, AliasBook aliases, HotkeyService hotkey, HotkeyService keysHotkey,
        PluginHost? plugins = null, ClipboardHistory? clipboard = null, PresentMode? present = null, UsageStore? usage = null,
        SearchHistory? searches = null)
    {
        _usage = usage;
        _searches = searches;
        _clipboard = clipboard;
        _present = present;
        _settings = settings;
        _aliases = aliases;
        _hotkey = hotkey;
        _keysHotkey = keysHotkey;
        _plugins = plugins;
        InitializeComponent();
        foreach (var page in SettingsPageList.All)
            _pagePanels[page.Key] = ((FrameworkElement)FindName(page.Panel), (TextBlock)FindName(page.Status));
        Pages.ItemsSource = SettingsPageList.All.Select(p => new PageItem(p.Key, p.Title, p.Glyph)).ToList();
        FileHint.Text = "Edit settings.json ›";
        SourceInitialized += (_, _) => Native.DarkTitleBar(new WindowInteropHelper(this).Handle);
        _settings.Changed += OnSettingsChanged;
        Action hotkeyStatus = () => Dispatcher.BeginInvoke(() => HotkeyStatus.Text = _hotkey.Status);
        Action keysHotkeyStatus = () => Dispatcher.BeginInvoke(() => KeysHotkeyStatus.Text = _keysHotkey.Status);
        _hotkey.StatusChanged += hotkeyStatus;
        _keysHotkey.StatusChanged += keysHotkeyStatus;
        Action rankingStatus = () => Dispatcher.BeginInvoke(ShowRankingStatus);
        if (_usage is not null) _usage.SaveStatusChanged += rankingStatus;
        Action clipboardUsage = () => Dispatcher.BeginInvoke(ShowClipboardUsage);
        if (_clipboard is not null) _clipboard.Changed += clipboardUsage;
        Action searchesCount = () => Dispatcher.BeginInvoke(ShowRecentSearches);
        if (_searches is not null) _searches.Changed += searchesCount;
        Closed += (_, _) =>
        {
            if (_usage is not null) _usage.SaveStatusChanged -= rankingStatus;
            if (_clipboard is not null) _clipboard.Changed -= clipboardUsage;
            if (_searches is not null) _searches.Changed -= searchesCount;
            _settings.Changed -= OnSettingsChanged;
            _hotkey.StatusChanged -= hotkeyStatus;
            _keysHotkey.StatusChanged -= keysHotkeyStatus;
            if (_capturing is { } box) ServiceFor(box).Resume();
        };
        PreviewKeyDown += Window_PreviewKeyDown;
        BuildProviderRows();
        LoadGeneral();
        LoadSearch();
        ShowRankingStatus();
        LoadClipboard();
        LoadPresent();
        LoadPlugins();
        LoadRules(0);
        LoadAliases();
        Pages.SelectedIndex = 0;
        var unwatch = AccessibleNames.Apply(Root);
        Closed += (_, _) => unwatch();
        // Opened without a page (Ctrl+, or the command): the search box has the keys, so typing finds a setting.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
        {
            if (!_pageRequested) SearchBox.Focus();
        });
    }

    /// <summary>The page panels and their status lines, by page key.</summary>
    private readonly Dictionary<string, (FrameworkElement Panel, TextBlock Status)> _pagePanels = [];
    /// <summary>A page was asked for (a deep link), so the search box doesn't take the focus on open.</summary>
    private bool _pageRequested;

    /// <summary>Shows a page by its key, title or another name (<see cref="SettingsPageList.Resolve"/>; every key the
    /// window ever had still works). Anything else is searched for, as if typed into the search box.</summary>
    public void ShowPage(string key)
    {
        _pageRequested = true;
        if (SettingsPageList.Resolve(key) is not { } page)
        {
            Log.Info($"settings: no page '{key}', searching for it");
            SearchBox.Text = key;
            SearchBox.Focus();
            SearchBox.CaretIndex = SearchBox.Text.Length;
            return;
        }
        SelectPage(page.Key);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            (Pages.ItemContainerGenerator.ContainerFromIndex(Pages.SelectedIndex) as ListBoxItem)?.Focus());
    }

    /// <summary>Shows a page (clearing the search).</summary>
    private void SelectPage(string key)
    {
        ClearSearch();
        int i = SettingsPageList.IndexOf(key);
        if (i < 0) return;
        if (Pages.SelectedIndex == i) ShowSelectedPage();
        else Pages.SelectedIndex = i;
    }

    /// <summary>The status line of the page that holds <paramref name="element"/> (General's when it's on none).</summary>
    private TextBlock PageStatusFor(DependencyObject element)
    {
        for (var at = element; at is not null; at = LogicalTreeHelper.GetParent(at) ?? System.Windows.Media.VisualTreeHelper.GetParent(at))
            foreach (var (panel, status) in _pagePanels.Values)
                if (at == panel) return status;
        return GeneralStatus;
    }

    private bool IsTyping => Keyboard.FocusedElement is TextBox && Keyboard.FocusedElement != SearchBox;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // A hotkey field waiting for new keys takes every key, Ctrl+F and Esc too.
        if (_capturing is not null) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !IsTyping)
        {
            if (SearchBox.Text.Length > 0)
            {
                ClearSearch();
                SearchBox.Focus();
            }
            else Close();
            e.Handled = true;
        }
    }

    /// <summary>settings.json changed (a hand edit, the launcher, or our own save): show it, unless a field is being typed in.</summary>
    private void OnSettingsChanged(LauncherSettings changed) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsLoaded || IsTyping) return;
        LoadGeneral();
        LoadSearch();
        ShowRankingStatus();
        LoadClipboard();
        LoadPresent();
        LoadPlugins();
        if (StatisticsPage.IsVisible) _ = LoadStatisticsAsync();
        LoadRules(null);
        LoadAliases();
    });

    private void Pages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Picking a page (click, keys, a deep link) ends a search.
        if (!_jumping) ClearSearch();
        ShowSelectedPage();
        if (!_jumping) PageScroll.ScrollToTop();
    }

    private void Pages_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // A click on the page already selected changes nothing in the list, but still ends a search.
        if (SearchBox.Text.Length > 0) ClearSearch();
    }

    /// <summary>Shows the selected page, or the search results while the search box has text.</summary>
    private void ShowSelectedPage()
    {
        var key = (Pages.SelectedItem as PageItem)?.Key;
        bool searching = Searching;
        Unmark();
        foreach (var (page, (panel, _)) in _pagePanels)
            panel.Visibility = !searching && page == key ? Visibility.Visible : Visibility.Collapsed;
        ResultsPage.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        if (searching) return;
        if (key == "statistics") _ = LoadStatisticsAsync();
        if (key == "clipboard") ShowClipboardUsage();
        if (key == "aliases") { LoadAliases(); RecheckAliasesSoon(); }
        if (key == "index" && !_indexLoaded) _ = LoadIndexAsync();
    }

    private void FileHint_Click(object sender, MouseButtonEventArgs e) => OpenSettingsFile();

    private void FileHint_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        OpenSettingsFile();
        e.Handled = true;
    }

    private void OpenSettingsFile()
    {
        try { Actions.OpenPath(_settings.FilePath); }
        catch (Exception ex) { Log.Error("open settings.json", ex); }
    }

    private void Field_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter commits a field: leaving it runs its LostFocus save.
        if (e.Key == Key.Enter) { Keyboard.ClearFocus(); e.Handled = true; }
    }

    private const string NotSaved = SettingsStore.NotSavedText;

    /// <summary>Saves a check box's setting when it's clicked. When settings.json can't be saved, the box goes back and
    /// <paramref name="status"/> (by default the status line of the box's page) says why; <paramref name="clearOnSave"/> empties it after a save.</summary>
    private void SaveToggle(CheckBox box, Action<LauncherSettings, bool> set, TextBlock? status = null, bool clearOnSave = false)
    {
        status ??= PageStatusFor(box);
        bool on = box.IsChecked == true;
        if (_settings.Update(s => set(s, on)))
        {
            if (clearOnSave) status.Text = "";
            return;
        }
        box.IsChecked = !on;
        status.Text = NotSaved;
    }

    // ==================================== debug ====================================

    /// <summary>Renders the window to a PNG (the pipe's <c>snapshot:settings</c>), like the launcher's own snapshot.</summary>
    public void SaveSnapshot(string path)
    {
        UpdateLayout();
        var root = (FrameworkElement)Content;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        Log.Info($"settings snapshot saved: {path}");
    }
}
