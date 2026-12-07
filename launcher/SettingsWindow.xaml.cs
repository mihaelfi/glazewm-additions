using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>
/// The launcher's settings, in a normal window (the launcher popup closes when it loses focus, so it can't hold
/// them). Opened by the "Launcher settings" command, Ctrl+, in the launcher, or <c>GlazeLauncher.exe --settings</c>.
/// Pages: General (hotkey, width, home screen, ranking), Search (providers, section sizes), Clipboard (history), Present mode, Open with (rules in
/// settings.json), Aliases (settings.json through <see cref="AliasBook"/>), File index (GlazeIndex's own settings,
/// through its pipe). Every change is saved at once; there is no Save button.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>A list row: title, a muted line, an optional tag at the right, and what it stands for.</summary>
    public sealed record Row(string Title, string Subtitle, string? Tag = null, object? Value = null)
    {
        public Visibility TagVisibility => string.IsNullOrEmpty(Tag) ? Visibility.Collapsed : Visibility.Visible;
    }

    public sealed record PageItem(string Key, string Title, string Glyph);

    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;
    private readonly HotkeyService _hotkey;
    private readonly HotkeyService _keysHotkey;
    private readonly PluginHost? _plugins;
    /// <summary>The hotkey field waiting for new keys, if any.</summary>
    private TextBox? _capturing;
    private IndexClient _index = new(); // its own back-off: a new one on Refresh retries at once
    private List<OpenWithRule> _rules = [];
    private bool _loading;
    private bool _indexLoaded;

    internal SettingsWindow(SettingsStore settings, AliasBook aliases, HotkeyService hotkey, HotkeyService keysHotkey,
        PluginHost? plugins = null, ClipboardHistory? clipboard = null, PresentMode? present = null)
    {
        _clipboard = clipboard;
        _present = present;
        _settings = settings;
        _aliases = aliases;
        _hotkey = hotkey;
        _keysHotkey = keysHotkey;
        _plugins = plugins;
        InitializeComponent();
        Pages.ItemsSource = new List<PageItem>
        {
            new("general", "General", "\uE713"),
            new("search", "Search", "\uE721"),
            new("clipboard", "Clipboard", ClipboardSearchProvider.PasteGlyph),
            new("present", "Present mode", "\uE7F4"),
            new("openwith", "Open with", OpenWith.Glyph),
            new("aliases", "Aliases", ""),
            new("index", "File index", ""),
        };
        FileHint.Text = "Edit settings.json ›";
        SourceInitialized += (_, _) => Native.DarkTitleBar(new WindowInteropHelper(this).Handle);
        _settings.Changed += OnSettingsChanged;
        Action hotkeyStatus = () => Dispatcher.BeginInvoke(() => HotkeyStatus.Text = _hotkey.Status);
        Action keysHotkeyStatus = () => Dispatcher.BeginInvoke(() => KeysHotkeyStatus.Text = _keysHotkey.Status);
        _hotkey.StatusChanged += hotkeyStatus;
        _keysHotkey.StatusChanged += keysHotkeyStatus;
        Action clipboardUsage = () => Dispatcher.BeginInvoke(ShowClipboardUsage);
        if (_clipboard is not null) _clipboard.Changed += clipboardUsage;
        Closed += (_, _) =>
        {
            if (_clipboard is not null) _clipboard.Changed -= clipboardUsage;
            _settings.Changed -= OnSettingsChanged;
            _hotkey.StatusChanged -= hotkeyStatus;
            _keysHotkey.StatusChanged -= keysHotkeyStatus;
            if (_capturing is { } box) ServiceFor(box).Resume();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !IsTyping) Close(); };
        BuildProviderRows();
        LoadGeneral();
        LoadSearch();
        LoadClipboard();
        LoadPresent();
        LoadPlugins();
        LoadRules(0);
        LoadAliases();
        Pages.SelectedIndex = 0;
        var unwatch = AccessibleNames.Apply(Root);
        Closed += (_, _) => unwatch();
    }

    /// <summary>Shows a page by key ("general", "search", "clipboard", "present", "openwith", "aliases", "index"; "plugins" is the Search page
    /// scrolled to its plugins).</summary>
    public void ShowPage(string key)
    {
        bool plugins = key == "plugins";
        if (plugins) key = "search";
        if (Pages.ItemsSource is List<PageItem> pages && pages.FindIndex(p => p.Key == key) is >= 0 and var i) Pages.SelectedIndex = i;
        if (plugins) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => PluginPanel.BringIntoView());
    }

    private bool IsTyping => Keyboard.FocusedElement is TextBox;

    /// <summary>settings.json changed (a hand edit, the launcher, or our own save): show it, unless a field is being typed in.</summary>
    private void OnSettingsChanged(LauncherSettings _) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsLoaded || IsTyping) return;
        LoadGeneral();
        LoadSearch();
        LoadClipboard();
        LoadPresent();
        LoadPlugins();
        LoadRules(null);
        LoadAliases();
    });

    private void Pages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var key = (Pages.SelectedItem as PageItem)?.Key;
        GeneralPage.Visibility = key == "general" ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = key == "search" ? Visibility.Visible : Visibility.Collapsed;
        ClipboardPage.Visibility = key == "clipboard" ? Visibility.Visible : Visibility.Collapsed;
        if (key == "clipboard") ShowClipboardUsage();
        PresentPage.Visibility = key == "present" ? Visibility.Visible : Visibility.Collapsed;
        OpenWithPage.Visibility = key == "openwith" ? Visibility.Visible : Visibility.Collapsed;
        AliasPage.Visibility = key == "aliases" ? Visibility.Visible : Visibility.Collapsed;
        if (key == "aliases") { LoadAliases(); RecheckAliasesSoon(); }
        IndexPage.Visibility = key == "index" ? Visibility.Visible : Visibility.Collapsed;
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
    /// <paramref name="status"/> says why; <paramref name="clearOnSave"/> empties it after a save.</summary>
    private void SaveToggle(CheckBox box, Action<LauncherSettings, bool> set, TextBlock status, bool clearOnSave = false)
    {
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
