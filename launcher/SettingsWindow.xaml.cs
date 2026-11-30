using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>
/// The launcher's settings, in a normal window (the launcher popup closes when it loses focus, so it can't hold
/// them). Opened by the "Launcher settings" command, Ctrl+, in the launcher, or <c>GlazeLauncher.exe --settings</c>.
/// Pages: General (hotkey, width, home screen, ranking) and Search (providers, section sizes), Open with (rules in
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
    /// <summary>The hotkey field waiting for new keys, if any.</summary>
    private TextBox? _capturing;
    private IndexClient _index = new(); // its own back-off: a new one on Refresh retries at once
    private List<OpenWithRule> _rules = [];
    private bool _loading;
    private bool _indexLoaded;

    internal SettingsWindow(SettingsStore settings, AliasBook aliases, HotkeyService hotkey, HotkeyService keysHotkey)
    {
        _settings = settings;
        _aliases = aliases;
        _hotkey = hotkey;
        _keysHotkey = keysHotkey;
        InitializeComponent();
        Pages.ItemsSource = new List<PageItem>
        {
            new("general", "General", "\uE713"),
            new("search", "Search", "\uE721"),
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
        Closed += (_, _) =>
        {
            _settings.Changed -= OnSettingsChanged;
            _hotkey.StatusChanged -= hotkeyStatus;
            _keysHotkey.StatusChanged -= keysHotkeyStatus;
            if (_capturing is { } box) ServiceFor(box).Resume();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !IsTyping) Close(); };
        BuildProviderRows();
        LoadGeneral();
        LoadSearch();
        LoadRules(0);
        LoadAliases();
        Pages.SelectedIndex = 0;
    }

    /// <summary>Shows a page by key ("general", "search", "openwith", "aliases", "index").</summary>
    public void ShowPage(string key)
    {
        if (Pages.ItemsSource is List<PageItem> pages && pages.FindIndex(p => p.Key == key) is >= 0 and var i) Pages.SelectedIndex = i;
    }

    private bool IsTyping => Keyboard.FocusedElement is TextBox;

    /// <summary>settings.json changed (a hand edit, the launcher, or our own save): show it, unless a field is being typed in.</summary>
    private void OnSettingsChanged(LauncherSettings _) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsLoaded || IsTyping) return;
        LoadGeneral();
        LoadSearch();
        LoadRules(null);
        LoadAliases();
    });

    private void Pages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var key = (Pages.SelectedItem as PageItem)?.Key;
        GeneralPage.Visibility = key == "general" ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = key == "search" ? Visibility.Visible : Visibility.Collapsed;
        OpenWithPage.Visibility = key == "openwith" ? Visibility.Visible : Visibility.Collapsed;
        AliasPage.Visibility = key == "aliases" ? Visibility.Visible : Visibility.Collapsed;
        IndexPage.Visibility = key == "index" ? Visibility.Visible : Visibility.Collapsed;
        if (key == "index" && !_indexLoaded) _ = LoadIndexAsync();
    }

    private void FileHint_Click(object sender, MouseButtonEventArgs e)
    {
        try { Actions.OpenPath(_settings.FilePath); }
        catch (Exception ex) { Log.Error("open settings.json", ex); }
    }

    private void Field_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter commits a field: leaving it runs its LostFocus save.
        if (e.Key == Key.Enter) { Keyboard.ClearFocus(); e.Handled = true; }
    }

    // ==================================== General ====================================

    private void LoadGeneral()
    {
        var s = _settings.Current;
        if (_capturing != HotkeyBox) HotkeyBox.Text = _hotkey.Text;
        HotkeyStatus.Text = _hotkey.Status;
        if (_capturing != KeysHotkeyBox) KeysHotkeyBox.Text = KeysHotkeyText;
        KeysHotkeyStatus.Text = _keysHotkey.Status;
        GlazeSignalBox.Text = s.GlazeSignalMode;
        SwitchToEnglish.IsChecked = s.SwitchToEnglish;
        IndexAutoStart.IsChecked = s.FileIndex.AutoStart;
        EmacsKeys.IsChecked = s.Navigation.EmacsKeys;
        OpenFoldersInTab.IsChecked = s.Folders.OpenIn == FolderSettings.Tab;
        WidthBox.Text = s.WindowWidth.ToString();
        HomeRecentBox.Text = s.Home.Recent.ToString();
        HomeOpenedBox.Text = s.Home.RecentlyOpened.ToString();
        HomeWindowsBox.Text = s.Home.OpenWindows.ToString();
        OpenWindowsFirst.IsChecked = s.Search.OpenWindowsFirst;
    }

    private string KeysHotkeyText => _keysHotkey.Current is null ? "None" : _keysHotkey.Text;

    private HotkeyService ServiceFor(TextBox box) => box == KeysHotkeyBox ? _keysHotkey : _hotkey;

    private TextBlock StatusFor(TextBox box) => box == KeysHotkeyBox ? KeysHotkeyStatus : HotkeyStatus;

    private string ShownText(TextBox box) => box == KeysHotkeyBox ? KeysHotkeyText : _hotkey.Text;

    /// <summary>Change… (or Enter / Space on a hotkey field): wait for the new keys in that field.</summary>
    private void HotkeyChange_Click(object sender, RoutedEventArgs e)
    {
        var box = sender switch
        {
            TextBox field => field,
            FrameworkElement { Tag: "keys" } => KeysHotkeyBox,
            _ => HotkeyBox,
        };
        if (_capturing is { } other && other != box) EndCapture(other);
        // The current key is released meanwhile, so pressing it again reaches this field instead of the launcher.
        ServiceFor(box).Suspend();
        _capturing = box;
        box.Text = "Press the new keys…";
        StatusFor(box).Text = "Hold Ctrl, Alt or Win and press a key. Esc cancels.";
        box.Focus();
        Keyboard.Focus(box);
    }

    private void HotkeyReset_Click(object sender, RoutedEventArgs e) => ChangeHotkey(HotkeyBox, LauncherHotkey.Default);

    private void KeysHotkeyClear_Click(object sender, RoutedEventArgs e) => ChangeHotkey(KeysHotkeyBox, null);

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (_capturing != box)
        {
            if (e.Key is Key.Enter or Key.Space) { HotkeyChange_Click(box, e); e.Handled = true; }
            return;
        }
        e.Handled = true;
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        var modifiers = Keyboard.Modifiers;
        if (key == Key.Escape && modifiers == ModifierKeys.None) { EndCapture(box); return; }
        if (LauncherHotkey.IsModifierKey(key))
        {
            box.Text = LauncherHotkey.Format(modifiers, Key.None) + "+…";
            return;
        }
        if (LauncherHotkey.Check(modifiers, key) is { } problem)
        {
            box.Text = LauncherHotkey.Format(modifiers, key);
            StatusFor(box).Text = $"{box.Text} can't be used: {problem}. Try again, or Esc.";
            return;
        }
        ChangeHotkey(box, new LauncherHotkey(modifiers, key));
    }

    private void HotkeyBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box && _capturing == box) EndCapture(box);
    }

    /// <summary>Leaves "press the new keys" without a change.</summary>
    private void EndCapture(TextBox box)
    {
        _capturing = null;
        var service = ServiceFor(box);
        service.Resume();
        box.Text = ShownText(box);
        StatusFor(box).Text = service.Status;
    }

    /// <summary>Takes <paramref name="hotkey"/> for that field (null clears the optional Keys hotkey).</summary>
    private void ChangeHotkey(TextBox box, LauncherHotkey? hotkey)
    {
        if (_capturing == box) _capturing = null;
        var service = ServiceFor(box);
        service.TryChange(hotkey, out var message);
        box.Text = ShownText(box);
        StatusFor(box).Text = message;
    }
    /// <summary>The number fields: their range, and where each lives in the settings.</summary>
    private static readonly Dictionary<string, (int Min, int Max, Func<LauncherSettings, int> Get, Action<LauncherSettings, int> Set)> Numbers = new()
    {
        ["width"] = (LauncherSettings.MinWindowWidth, LauncherSettings.MaxWindowWidth, s => s.WindowWidth, (s, v) => s.WindowWidth = v),
        ["home.recent"] = (0, HomeSettings.MaxRows, s => s.Home.Recent, (s, v) => s.Home.Recent = v),
        ["home.recentlyOpened"] = (0, HomeSettings.MaxRows, s => s.Home.RecentlyOpened, (s, v) => s.Home.RecentlyOpened = v),
        ["home.openWindows"] = (0, HomeSettings.MaxOpenWindows, s => s.Home.OpenWindows, (s, v) => s.Home.OpenWindows = v),
        ["size.windows"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Windows, (s, v) => s.Search.SectionSizes.Windows = v),
        ["size.apps"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Apps, (s, v) => s.Search.SectionSizes.Apps = v),
        ["size.shortcuts"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Shortcuts, (s, v) => s.Search.SectionSizes.Shortcuts = v),
        ["size.tabs"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Tabs, (s, v) => s.Search.SectionSizes.Tabs = v),
        ["size.explorerTabs"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.ExplorerTabs, (s, v) => s.Search.SectionSizes.ExplorerTabs = v),
        ["size.favorites"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Favorites, (s, v) => s.Search.SectionSizes.Favorites = v),
        ["size.commands"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Commands, (s, v) => s.Search.SectionSizes.Commands = v),
        ["size.files"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Files, (s, v) => s.Search.SectionSizes.Files = v),
        ["size.keys"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Keys, (s, v) => s.Search.SectionSizes.Keys = v),
    };

    /// <summary>Saves a number field when it loses focus (or on Enter): clamped to its range, refused if not a number.</summary>
    private void Number_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { Tag: string key } box || !Numbers.TryGetValue(key, out var field)) return;
        var status = key.StartsWith("size.", StringComparison.Ordinal) ? SearchStatus : GeneralStatus;
        int current = field.Get(_settings.Current);
        if (!int.TryParse(box.Text.Trim(), out int value))
        {
            box.Text = current.ToString();
            status.Text = $"Enter a whole number from {field.Min} to {field.Max}.";
            return;
        }
        int clamped = Math.Clamp(value, field.Min, field.Max);
        box.Text = clamped.ToString();
        status.Text = clamped != value ? $"Kept within {field.Min}–{field.Max}: {clamped}." : "";
        if (clamped == current) return;
        if (!_settings.Update(s => field.Set(s, clamped)))
        {
            box.Text = current.ToString();
            status.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
    }

    /// <summary>Saves the GlazeWM binding-mode name when the field loses focus (or on Enter); empty turns the signal off.</summary>
    private void GlazeSignal_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var current = _settings.Current.GlazeSignalMode;
        var mode = GlazeSignalBox.Text.Trim();
        GlazeSignalBox.Text = mode;
        if (mode == current) return;
        if (!_settings.Update(s => s.GlazeSignalMode = mode))
        {
            GlazeSignalBox.Text = current;
            GeneralStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
            return;
        }
        GeneralStatus.Text = mode.Length == 0 ? "Opening through GlazeWM is off." : $"GlazeWM binding mode '{mode}' now opens the launcher.";
    }

    private void IndexAutoStart_Click(object sender, RoutedEventArgs e)
    {
        bool on = IndexAutoStart.IsChecked == true;
        if (!_settings.Update(s => s.FileIndex.AutoStart = on))
        {
            IndexAutoStart.IsChecked = !on;
            IndexMessage.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
    }

    private void SwitchToEnglish_Click(object sender, RoutedEventArgs e)
    {
        bool on = SwitchToEnglish.IsChecked == true;
        if (!_settings.Update(s => s.SwitchToEnglish = on))
        {
            SwitchToEnglish.IsChecked = !on;
            GeneralStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
    }

    private void EmacsKeys_Click(object sender, RoutedEventArgs e)
    {
        bool on = EmacsKeys.IsChecked == true;
        if (!_settings.Update(s => s.Navigation.EmacsKeys = on))
        {
            EmacsKeys.IsChecked = !on;
            GeneralStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
    }

    private void OpenFoldersInTab_Click(object sender, RoutedEventArgs e)
    {
        bool on = OpenFoldersInTab.IsChecked == true;
        if (!_settings.Update(s => s.Folders.OpenIn = on ? FolderSettings.Tab : FolderSettings.Window))
        {
            OpenFoldersInTab.IsChecked = !on;
            GeneralStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
    }

    private void OpenWindowsFirst_Click(object sender, RoutedEventArgs e)
    {
        bool on = OpenWindowsFirst.IsChecked == true;
        if (!_settings.Update(s => s.Search.OpenWindowsFirst = on))
        {
            OpenWindowsFirst.IsChecked = !on;
            GeneralStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
    }

    // ==================================== Search ====================================

    /// <summary>One row per provider switch: name, what it finds, its section size (or what it shares) and its prefix.</summary>
    private static readonly (string Key, string Title, string Detail, string? SizeKey, string Prefix)[] ProviderRows =
    [
        (ProviderSwitches.AppsKey, "Apps", "Start menu and Store apps", "size.apps", "."),
        (ProviderSwitches.WindowsKey, "Open windows", "Windows GlazeWM manages, by title or program", "size.windows", "<"),
        (ProviderSwitches.TabsKey, "Browser tabs", "Open Chrome and Edge tabs", "size.tabs", "^"),
        (ProviderSwitches.FavoritesKey, "Browser favorites", "Bookmarks in the folders named below, from Edge and Chrome", "size.favorites", "^"),
        (ProviderSwitches.ExplorerTabsKey, "Explorer tabs", "Open File Explorer tabs, by folder name or path", "size.explorerTabs", "^"),
        (ProviderSwitches.FoldersKey, "Known folders", "Home, Desktop, Downloads, Documents, Pictures, Music, Videos", null, "?"),
        (ProviderSwitches.FilesKey, "Files and folders", "From the file index (GlazeIndex), and Windows' recently opened items", "size.files", "?"),
        (ProviderSwitches.ShortcutsKey, "Shortcut folders", "Everything in the folders listed below: shortcuts, links and files", "size.shortcuts", "?"),
        (ProviderSwitches.CommandsKey, "Commands", "GlazeWM and launcher commands", "size.commands", ">"),
        (ProviderSwitches.KeysKey, "Keyboard shortcuts", "GlazeWM's keybindings (from its config.yaml) and the launcher's keys; Enter runs a GlazeWM binding. 0 rows = only after !", "size.keys", "!"),
    ];

    private readonly Dictionary<string, CheckBox> _providerBoxes = [];
    private readonly Dictionary<string, TextBox> _sizeBoxes = [];

    private void BuildProviderRows()
    {
        var header = new[] { "", "ROWS IN ALL", "PREFIX" };
        ProviderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 1; c < header.Length; c++)
            AddCell(new TextBlock { Text = header[c], Style = (Style)FindResource("Label"), Margin = new Thickness(16, 0, 0, 4) }, 0, c);

        for (int i = 0; i < ProviderRows.Length; i++)
        {
            var (key, title, detail, sizeKey, prefix) = ProviderRows[i];
            int row = i + 1;
            ProviderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontSize = 14 });
            text.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("Muted") });
            var box = new CheckBox { Content = text, Tag = key, Margin = new Thickness(0, 6, 0, 6) };
            box.Click += Provider_Click;
            _providerBoxes[key] = box;
            AddCell(box, row, 0);

            if (sizeKey is null)
                AddCell(new TextBlock
                {
                    Text = "with Files", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                }, row, 1);
            else
            {
                var size = new TextBox { Width = 60, Tag = sizeKey, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                size.LostKeyboardFocus += Number_LostFocus;
                size.KeyDown += Field_KeyDown;
                _sizeBoxes[sizeKey] = size;
                AddCell(size, row, 1);
            }
            AddCell(new TextBlock
            {
                Text = prefix, FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"), FontSize = 14,
                Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"), Margin = new Thickness(24, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            }, row, 2);
        }
    }

    private void AddCell(UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        ProviderGrid.Children.Add(element);
    }

    private void LoadSearch()
    {
        var search = _settings.Current.Search;
        foreach (var (key, box) in _providerBoxes) box.IsChecked = search.Providers.IsOn(key);
        foreach (var (key, box) in _sizeBoxes) box.Text = Numbers[key].Get(_settings.Current).ToString();
        MatchTabUrls.IsChecked = _settings.Current.BrowserTabs.MatchUrls;
        TabSiteIcons.IsChecked = _settings.Current.BrowserTabs.SiteIcons;
        LoadFavoriteFolders();
        LoadShortcutFolders();
    }

    // ---- shortcut folders ----

    private const string NotSaved = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";

    private void LoadShortcutFolders()
    {
        var selected = (ShortcutFolderList.SelectedItem as Row)?.Value as string;
        var folders = _settings.Current.IndexedFolders;
        var rows = folders.Select(f => new Row(f.Path, "", f.Badge ?? Shortcut.DefaultBadge, f.Path)).ToList();
        ShortcutFolderList.ItemsSource = rows;
        ShortcutFolderList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Value as string, selected, StringComparison.OrdinalIgnoreCase));
        ShortcutFolderList.Visibility = folders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShortcutFoldersEmpty.Visibility = folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowShortcutBadge();
    }

    private IndexedFolder? SelectedShortcutFolder => ShortcutFolderList.SelectedItem is Row { Value: string path }
        ? _settings.Current.IndexedFolders.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))
        : null;

    private void ShowShortcutBadge()
    {
        var folder = SelectedShortcutFolder;
        ShortcutBadge.IsEnabled = folder is not null;
        ShortcutBadge.Text = folder?.Badge ?? "";
    }

    private void ShortcutFolderList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowShortcutBadge();

    private void AddShortcutFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Shortcut folder: everything in it becomes a result" };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FolderName;
        // The launcher never reads a network folder (an unreachable server would stall it).
        if (ShortcutFolders.IsNetwork(path, RealPathProbe.Instance))
        {
            SearchStatus.Text = "That's a network folder. Shortcut folders must be on this PC; put shortcuts to network folders in one.";
            return;
        }
        if (_settings.Current.IndexedFolders.Any(f => PathMatch.Same(f.Path, path)))
        {
            SearchStatus.Text = $"{path} is already in the list.";
            return;
        }
        if (!_settings.Update(s => s.IndexedFolders = IndexedFolder.Clean([.. s.IndexedFolders, new IndexedFolder { Path = path }])))
        {
            SearchStatus.Text = NotSaved;
            return;
        }
        SearchStatus.Text = "Its contents show in the launcher in a moment (type ? to see them all).";
        LoadShortcutFolders();
        ShortcutFolderList.SelectedItem = (ShortcutFolderList.ItemsSource as List<Row>)?.LastOrDefault();
    }

    private void RemoveShortcutFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShortcutFolder is not { } folder) { SearchStatus.Text = "Select a folder first."; return; }
        if (!_settings.Update(s => s.IndexedFolders = s.IndexedFolders.Where(f => !PathMatch.Same(f.Path, folder.Path)).ToList()))
        {
            SearchStatus.Text = NotSaved;
            return;
        }
        SearchStatus.Text = "";
        LoadShortcutFolders();
    }

    private void ShortcutBadge_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveShortcutBadge();
    }

    private void ShortcutBadge_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveShortcutBadge();

    private void SaveShortcutBadge()
    {
        if (SelectedShortcutFolder is not { } folder) return;
        var badge = string.IsNullOrWhiteSpace(ShortcutBadge.Text) ? null : ShortcutBadge.Text.Trim();
        if (badge == folder.Badge) return;
        if (!_settings.Update(s =>
            {
                foreach (var f in s.IndexedFolders.Where(f => PathMatch.Same(f.Path, folder.Path))) f.Badge = badge;
            }))
        {
            SearchStatus.Text = NotSaved;
            return;
        }
        SearchStatus.Text = badge is null ? $"Its results say “{Shortcut.DefaultBadge}”." : "";
        LoadShortcutFolders();
    }

    private void LoadFavoriteFolders()
    {
        var favorites = _settings.Current.Favorites;
        FavoriteFolderList.ItemsSource = favorites.Folders.Select(folder => new Row(folder, "", Value: folder)).ToList();
        FavoriteFolderList.Visibility = favorites.Folders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FavoriteFoldersEmpty.Visibility = favorites.Folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DetectOpenFavorites.IsChecked = favorites.DetectOpen;
    }

    private void FavoriteFolderName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddFavoriteFolder();
    }

    private void AddFavoriteFolder_Click(object sender, RoutedEventArgs e) => AddFavoriteFolder();

    private void AddFavoriteFolder()
    {
        var name = FavoriteFolderName.Text.Trim();
        if (name.Length == 0) { SearchStatus.Text = "Type the name of a bookmarks folder first."; return; }
        if (_settings.Current.Favorites.Folders.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            SearchStatus.Text = $"“{name}” is already in the list.";
            return;
        }
        if (!_settings.Update(s => s.Favorites.Folders = FavoriteSettings.CleanFolders([.. s.Favorites.Folders, name])))
        {
            SearchStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
            return;
        }
        FavoriteFolderName.Clear();
        SearchStatus.Text = "Favorites from that folder show the next time the launcher opens.";
        LoadFavoriteFolders();
    }

    private void RemoveFavoriteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FavoriteFolderList.SelectedItem is not Row { Value: string folder }) { SearchStatus.Text = "Select a folder first."; return; }
        if (!_settings.Update(s => s.Favorites.Folders = s.Favorites.Folders
                .Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList()))
        {
            SearchStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
            return;
        }
        SearchStatus.Text = "";
        LoadFavoriteFolders();
    }

    private void DetectOpenFavorites_Click(object sender, RoutedEventArgs e)
    {
        bool on = DetectOpenFavorites.IsChecked == true;
        if (!_settings.Update(s => s.Favorites.DetectOpen = on))
        {
            DetectOpenFavorites.IsChecked = !on;
            SearchStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
        else SearchStatus.Text = "";
    }

    private void TabSiteIcons_Click(object sender, RoutedEventArgs e)
    {
        bool on = TabSiteIcons.IsChecked == true;
        if (!_settings.Update(s => s.BrowserTabs.SiteIcons = on))
        {
            TabSiteIcons.IsChecked = !on;
            SearchStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
        else SearchStatus.Text = "";
    }

    private void MatchTabUrls_Click(object sender, RoutedEventArgs e)
    {
        bool on = MatchTabUrls.IsChecked == true;
        if (!_settings.Update(s => s.BrowserTabs.MatchUrls = on))
        {
            MatchTabUrls.IsChecked = !on;
            SearchStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
        else SearchStatus.Text = "";
    }

    private void Provider_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box) return;
        bool on = box.IsChecked == true;
        if (!_settings.Update(s => s.Search.Providers.Set(key, on)))
        {
            box.IsChecked = !on;
            SearchStatus.Text = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
        }
        else SearchStatus.Text = "";
    }

    // ==================================== Open with ====================================

    private static OpenWithRule Copy(OpenWithRule r) => new()
    {
        Name = r.Name, Exe = r.Exe, Arguments = r.Arguments, Extensions = [.. r.Extensions], Enter = r.Enter, Unknown = r.Unknown,
    };

    private static string Types(OpenWithRule r) => r.Extensions.Count == 0 ? "no file types yet" : string.Join(" ", r.Extensions);

    private void LoadRules(int? select)
    {
        _loading = true;
        int wanted = select ?? RuleList.SelectedIndex;
        _rules = _settings.Current.OpenWith.Select(Copy).ToList();
        RuleList.ItemsSource = _rules.Select(r => new Row(r.Name,
            $"{Types(r)}  ·  {(File.Exists(r.Exe) ? r.Exe : "not found: " + r.Exe)}", r.Enter ? "↵ Enter" : null)).ToList();
        RuleList.Visibility = _rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RuleEmpty.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RuleList.SelectedIndex = _rules.Count == 0 ? -1 : Math.Clamp(wanted, 0, _rules.Count - 1);
        _loading = false;
        ShowRule();
    }

    private OpenWithRule? SelectedRule => RuleList.SelectedIndex is >= 0 and var i && i < _rules.Count ? _rules[i] : null;

    private void RuleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) ShowRule();
    }

    private void ShowRule()
    {
        var rule = SelectedRule;
        RuleEditor.Visibility = rule is null ? Visibility.Collapsed : Visibility.Visible;
        RemoveRule.IsEnabled = rule is not null;
        RuleUp.IsEnabled = RuleList.SelectedIndex > 0;
        RuleDown.IsEnabled = rule is not null && RuleList.SelectedIndex < _rules.Count - 1;
        if (rule is null) return;
        _loading = true;
        RuleName.Text = rule.Name;
        RuleExe.Text = rule.Exe;
        RuleArgs.Text = rule.Arguments;
        RuleExts.Text = string.Join(", ", rule.Extensions);
        RuleEnter.IsChecked = rule.Enter;
        _loading = false;
    }

    /// <summary>Saves the whole list as shown; refused while settings.json has a JSON error.</summary>
    private bool SaveRules(string done)
    {
        int selected = RuleList.SelectedIndex;
        bool saved = _settings.Update(s => s.OpenWith = _rules.Select(Copy).ToList());
        RuleStatus.Text = saved ? done : "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json, at the bottom left).";
        LoadRules(selected);
        return saved;
    }

    private void RuleField_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitRule();

    private void RuleEnter_Click(object sender, RoutedEventArgs e) => CommitRule();

    private void CommitRule()
    {
        if (_loading || SelectedRule is not { } rule) return;
        var exe = RuleExe.Text.Trim().Trim('"');
        var notes = new List<string>();
        if (exe.Length == 0)
        {
            RuleStatus.Text = "A program is needed; the old one is kept.";
            RuleExe.Text = rule.Exe;
            exe = rule.Exe;
        }
        else if (!File.Exists(exe)) notes.Add($"{exe} doesn't exist (yet)");

        var types = new List<string>();
        foreach (var part in RuleExts.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (OpenWithRule.NormalizeExtension(part) is { } ext) { if (!types.Contains(ext)) types.Add(ext); }
            else notes.Add($"“{part}” isn't a file type");
        }
        var name = RuleName.Text.Trim();
        var updated = new OpenWithRule
        {
            Name = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(exe),
            Exe = exe,
            Arguments = RuleArgs.Text.Trim().Length == 0 ? OpenWithRule.DefaultArguments : RuleArgs.Text.Trim(),
            Extensions = types,
            Enter = RuleEnter.IsChecked == true,
            Unknown = rule.Unknown,
        };
        if (updated.Name == rule.Name && updated.Exe == rule.Exe && updated.Arguments == rule.Arguments
            && updated.Enter == rule.Enter && updated.Extensions.SequenceEqual(rule.Extensions))
        {
            if (notes.Count > 0) RuleStatus.Text = string.Join("; ", notes) + ".";
            return;
        }
        if (updated.Enter && updated.Extensions.Count == 0) notes.Add("add file types for Enter to apply");
        _rules[RuleList.SelectedIndex] = updated;
        SaveRules(notes.Count > 0 ? "Saved. " + string.Join("; ", notes) + "." : $"Saved {updated.Name}.");
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the program",
            Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        if (dialog.ShowDialog(this) != true) return;
        var exe = dialog.FileName;
        string name = Path.GetFileNameWithoutExtension(exe);
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
            var described = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
            if (!string.IsNullOrWhiteSpace(described) && described.Length <= 40) name = described.Trim();
        }
        catch (Exception) { }
        _rules.Add(new OpenWithRule { Name = name, Exe = exe });
        if (SaveRules($"Added {name}. Now type the file types it should open."))
        {
            RuleList.SelectedIndex = _rules.Count - 1;
            RuleExts.Focus();
        }
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRule is not { } rule) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the program",
            Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            FileName = rule.Exe,
            InitialDirectory = Path.GetDirectoryName(rule.Exe) is { } d && Directory.Exists(d) ? d : "",
        };
        if (dialog.ShowDialog(this) != true) return;
        RuleExe.Text = dialog.FileName;
        CommitRule();
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRule is not { } rule) return;
        _rules.RemoveAt(RuleList.SelectedIndex);
        SaveRules($"Removed {rule.Name}.");
    }

    private void RuleUp_Click(object sender, RoutedEventArgs e) => MoveRule(-1);
    private void RuleDown_Click(object sender, RoutedEventArgs e) => MoveRule(1);

    private void MoveRule(int delta)
    {
        int i = RuleList.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _rules.Count) return;
        (_rules[i], _rules[j]) = (_rules[j], _rules[i]);
        RuleList.SelectedIndex = j; // SaveRules keeps the selection
        SaveRules("Order saved.");
    }

    // ==================================== Aliases ====================================

    private void LoadAliases()
    {
        var selected = (AliasList.SelectedItem as Row)?.Title;
        var rows = _settings.Current.Aliases.OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => new Row(a.Key, "→ " + (_aliases.Describe(a.Value) ?? $"{a.Value} (not found)"), KindOf(a.Value), a.Value))
            .ToList();
        AliasList.ItemsSource = rows;
        AliasList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AliasEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int index = selected is null ? -1 : rows.FindIndex(r => r.Title == selected);
        AliasList.SelectedIndex = index >= 0 ? index : rows.Count > 0 ? 0 : -1;
        ShowAlias();
    }

    private static string KindOf(string target) =>
        target.StartsWith("app:", StringComparison.Ordinal) ? "app"
        : target.StartsWith("folder:", StringComparison.Ordinal) ? "folder"
        : target.StartsWith("fav:", StringComparison.Ordinal) ? "favorite"
        : target.StartsWith(Shortcut.KeyPrefix, StringComparison.Ordinal) ? "shortcut"
        : target.StartsWith("cmd:", StringComparison.Ordinal) ? "command" : "";

    private void AliasList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowAlias();

    private void ShowAlias()
    {
        var row = AliasList.SelectedItem as Row;
        AliasEditor.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        if (row is not null) AliasName.Text = row.Title;
    }

    private void AliasName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { RenameAlias(); e.Handled = true; }
    }

    private void RenameAlias_Click(object sender, RoutedEventArgs e) => RenameAlias();

    private void RenameAlias()
    {
        if (AliasList.SelectedItem is not Row { Value: string target } row) return;
        if (AliasBook.Validate(AliasName.Text, out var alias) is { } error) { AliasStatus.Text = error; return; }
        if (alias.Length == 0 || alias == row.Title) { AliasStatus.Text = ""; return; }
        if (!_aliases.CanSave) { AliasStatus.Text = "Not saved: settings.json has a JSON error. Fix it first."; return; }
        if (_aliases.TargetOf(alias) is { } owner && owner != target)
        {
            AliasStatus.Text = $"“{alias}” is already the alias of {_aliases.Describe(owner) ?? owner}; remove it there first.";
            return;
        }
        _aliases.Remove(row.Title);
        _aliases.Add(alias, target);
        AliasStatus.Text = $"Renamed “{row.Title}” to “{alias}”.";
        Keyboard.ClearFocus();
        LoadAliases();
        if (AliasList.ItemsSource is List<Row> rows && rows.FindIndex(r => r.Title == alias) is >= 0 and var i) AliasList.SelectedIndex = i;
    }

    private void RemoveAlias_Click(object sender, RoutedEventArgs e)
    {
        if (AliasList.SelectedItem is not Row row) return;
        AliasStatus.Text = _aliases.Remove(row.Title) ? $"Removed “{row.Title}”." : "Not saved: settings.json has a JSON error. Fix it first.";
        Keyboard.ClearFocus();
        LoadAliases();
    }

    // ==================================== File index ====================================

    private static bool Ok(JsonObject reply) => reply["ok"]?.GetValue<bool>() == true;
    private static string Error(JsonObject reply) => reply["error"]?.ToString() ?? "failed";

    private void RefreshIndex_Click(object sender, RoutedEventArgs e)
    {
        _index = new IndexClient();
        _ = LoadIndexAsync();
    }

    private async Task LoadIndexAsync(string? message = null)
    {
        _indexLoaded = true;
        IndexMessage.Text = message ?? "";
        var status = await _index.StatusAsync();
        if (!Ok(status))
        {
            IndexBody.Visibility = Visibility.Collapsed;
            IndexStatus.Text = $"{Error(status)}. The index service GlazeIndex runs as a Windows service; install or start it " +
                               "from an administrator terminal (GlazeIndex.exe --install), then press Refresh.";
            return;
        }
        var settings = await _index.SettingsAsync();
        IndexBody.Visibility = Visibility.Visible;
        long memory = status["private_memory"]?.GetValue<long>() ?? 0;
        IndexStatus.Text = $"GlazeIndex {status["version"]} · {Format.Size(memory)} in memory · settings in {status["settings_file"]}. " +
                           "Changes apply at once, for every user of this PC.";

        DriveList.Children.Clear();
        foreach (var node in status["drives"]?.AsArray() ?? [])
        {
            if (node is not JsonObject d) continue;
            DriveList.Children.Add(DriveRow(d));
        }

        if (Ok(settings) && settings["settings"] is JsonObject s)
        {
            var excluded = (s["excluded"]?.AsArray() ?? []).Select(n => n?.ToString() ?? "").Where(p => p.Length > 0).ToList();
            ExcludedList.ItemsSource = excluded.Select(p => new Row(p, Directory.Exists(p) ? "" : "not found", Value: p)).ToList();
            ExcludedList.Visibility = excluded.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            ExcludedEmpty.Visibility = excluded.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Demoted.Text = string.Join(", ", (s["demoted"]?.AsArray() ?? []).Select(n => n?.ToString()));
            DemotedAtRoot.Text = string.Join(", ", (s["demoted_at_root"]?.AsArray() ?? []).Select(n => n?.ToString()));
            SearchHidden.IsChecked = s["search_hidden"]?.GetValue<bool>() == true;
        }
        else IndexMessage.Text = $"Couldn't read the settings: {Error(settings)}";
    }

    private CheckBox DriveRow(JsonObject d)
    {
        string drive = d["drive"]?.ToString() ?? "?";
        string label = d["label"]?.ToString() ?? "";
        bool enabled = d["enabled"]?.GetValue<bool>() == true;
        bool supported = d["supported"]?.GetValue<bool>() ?? true;
        string state = d["state"]?.ToString() ?? "";
        var facts = new List<string>();
        if (d["file_system"]?.ToString() is { Length: > 0 } fs) facts.Add(fs + (d["usb"]?.GetValue<bool>() == true ? " · USB" : ""));
        if (d["total"]?.GetValue<long>() is > 0 and var total)
            facts.Add($"{Format.Size(d["free"]?.GetValue<long>() ?? 0)} free of {Format.Size(total)}");
        if (enabled && state.Length > 0) facts.Add(state);
        if (d["entries"]?.GetValue<long>() is > 0 and var entries) facts.Add($"{entries:N0} entries");
        if (!supported && d["reason"]?.ToString() is { Length: > 0 } reason) facts.Add(reason);

        var title = new TextBlock { Text = label.Length > 0 && label != drive ? $"{drive}  {label}" : drive, FontSize = 14 };
        var detail = new TextBlock { Text = string.Join("  ·  ", facts), FontSize = 12, Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush") };
        var box = new CheckBox
        {
            IsChecked = enabled,
            IsEnabled = supported && state != "not connected",
            Margin = new Thickness(0, 5, 0, 5),
            Content = new StackPanel { Children = { title, detail } },
        };
        box.Click += async (_, _) =>
        {
            bool on = box.IsChecked == true;
            IndexMessage.Text = on ? $"Turning on {drive}…" : $"Turning off {drive}…";
            var reply = await _index.SetDriveAsync(drive, on);
            await LoadIndexAsync(Ok(reply) ? (on ? $"{drive} is on; it is being scanned." : $"{drive} is off; its index was dropped.")
                : $"Couldn't change {drive}: {Error(reply)}");
        };
        return box;
    }

    private async void AddExcluded_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder to leave out of search" };
        if (dialog.ShowDialog(this) != true) return;
        var reply = await _index.SetExcludedAsync(dialog.FolderName, true);
        await LoadIndexAsync(Ok(reply) ? $"{dialog.FolderName} is left out of search." : $"Couldn't exclude it: {Error(reply)}");
    }

    private async void RemoveExcluded_Click(object sender, RoutedEventArgs e)
    {
        if (ExcludedList.SelectedItem is not Row { Value: string path }) { IndexMessage.Text = "Select a folder first."; return; }
        var reply = await _index.SetExcludedAsync(path, false);
        await LoadIndexAsync(Ok(reply) ? $"{path} shows in search again." : $"Couldn't include it: {Error(reply)}");
    }

    private static JsonArray Names(string text) =>
        [.. text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(n => (JsonNode)n)];

    private async void SaveDemoted_Click(object sender, RoutedEventArgs e)
    {
        var reply = await _index.SetSettingsAsync(new JsonObject
        {
            ["demoted"] = Names(Demoted.Text),
            ["demoted_at_root"] = Names(DemotedAtRoot.Text),
        });
        await LoadIndexAsync(Ok(reply) ? "Saved; search ranks with the new names now." : $"Couldn't save: {Error(reply)}");
    }

    private async void SearchHidden_Click(object sender, RoutedEventArgs e)
    {
        bool on = SearchHidden.IsChecked == true;
        var reply = await _index.SetSettingsAsync(new JsonObject { ["search_hidden"] = on });
        await LoadIndexAsync(Ok(reply) ? (on ? "Hidden and system files show in search." : "Hidden and system files are left out of search.")
            : $"Couldn't save: {Error(reply)}");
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
