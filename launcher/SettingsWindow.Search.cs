using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's Search page: providers, section sizes, favorites, browser tabs and shortcut folders.</summary>
public partial class SettingsWindow
{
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
        (ProviderSwitches.PathsKey, "Typed paths", "C:\\Win, \\\\server\\share, ~\\Docs, .\\ (from the Explorer folder in front): the path and the items that complete it; ~ notes searches inside a folder", "size.paths", "?"),
        (ProviderSwitches.EnvKey, "Environment variables", "%user, %appd, %temp: user, system and session variables and folders such as Startup and SendTo; a path value opens, others copy. Secret-looking names are hidden. 0 rows = only after %", "size.env", "%"),
        (ProviderSwitches.CommandsKey, "Commands", "GlazeWM and launcher commands", "size.commands", ">"),
        (ProviderSwitches.WindowsActionsKey, "Windows actions", "Lock, sleep, shut down, restart, sign out, screen off, empty the Recycle Bin", null, ">"),
        (ProviderSwitches.SettingsPagesKey, "Windows Settings", "Settings pages and Control Panel tools for this Windows version (Display, Wi-Fi, Device Manager, environment variables…)", "size.settings", "$"),
        (ProviderSwitches.CalculatorKey, "Calculator", "Math: 2^10, sqrt(2), 200 + 15%, 0xff in bin, 1.5GB in MB; Enter copies the result. Rows in All: 1 = a result on top when you type math, 0 = only after =", "size.calculator", "="),
        (ProviderSwitches.KeysKey, "Keyboard shortcuts", "GlazeWM's keybindings (from its config.yaml) and the launcher's keys; Enter runs a GlazeWM binding. 0 rows = only after !", "size.keys", "!"),
        (ProviderSwitches.ClipboardKey, "Clipboard history", "Text, images and files you copy (more on the Clipboard page); Enter pastes into the window you were in. Off deletes the history. 0 rows = only after \"", "size.clipboard", "\""),
    ];

    private readonly Dictionary<string, CheckBox> _providerBoxes = [];
    private readonly Dictionary<string, TextBox> _sizeBoxes = [];

    /// <summary>Providers without a section size of their own (SizeKey null): the section they share.</summary>
    private static readonly Dictionary<string, string> SharedSections = new()
    {
        [ProviderSwitches.FoldersKey] = "with Files",
        [ProviderSwitches.WindowsActionsKey] = "with Commands",
    };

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
                    Text = SharedSections.GetValueOrDefault(key, ""), Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 0, 0, 0),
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
        InferTabUrls.IsChecked = _settings.Current.BrowserTabs.InferUrls;
        LoadFavoriteFolders();
        LoadShortcutFolders();
    }

    // ---- shortcut folders ----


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
            SearchStatus.Text = NotSaved;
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
            SearchStatus.Text = NotSaved;
            return;
        }
        SearchStatus.Text = "";
        LoadFavoriteFolders();
    }

    private void DetectOpenFavorites_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(DetectOpenFavorites, (s, on) => s.Favorites.DetectOpen = on, SearchStatus, clearOnSave: true);

    private void TabSiteIcons_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(TabSiteIcons, (s, on) => s.BrowserTabs.SiteIcons = on, SearchStatus, clearOnSave: true);

    private void InferTabUrls_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(InferTabUrls, (s, on) => s.BrowserTabs.InferUrls = on, SearchStatus, clearOnSave: true);

    private void MatchTabUrls_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(MatchTabUrls, (s, on) => s.BrowserTabs.MatchUrls = on, SearchStatus, clearOnSave: true);

    private void Provider_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box) return;
        bool on = box.IsChecked == true;
        if (!_settings.Update(s => s.Search.Providers.Set(key, on)))
        {
            box.IsChecked = !on;
            SearchStatus.Text = NotSaved;
        }
        else SearchStatus.Text = "";
    }

    // ---- order in All ----

    /// <summary>The provider switches behind each built-in section: it's off when all of them are.</summary>
    private static readonly Dictionary<string, string[]> SectionSwitches = new()
    {
        [SectionOrder.Windows] = [ProviderSwitches.WindowsKey],
        [SectionOrder.Apps] = [ProviderSwitches.AppsKey],
        [SectionOrder.Shortcuts] = [ProviderSwitches.ShortcutsKey],
        [SectionOrder.Tabs] = [ProviderSwitches.TabsKey],
        [SectionOrder.Favorites] = [ProviderSwitches.FavoritesKey],
        [SectionOrder.ExplorerTabs] = [ProviderSwitches.ExplorerTabsKey],
        [SectionOrder.Commands] = [ProviderSwitches.CommandsKey, ProviderSwitches.WindowsActionsKey],
        [SectionOrder.Settings] = [ProviderSwitches.SettingsPagesKey],
        [SectionOrder.Files] = [ProviderSwitches.FilesKey, ProviderSwitches.FoldersKey],
        [SectionOrder.Keys] = [ProviderSwitches.KeysKey],
        [SectionOrder.Clipboard] = [ProviderSwitches.ClipboardKey],
        [SectionOrder.Paths] = [ProviderSwitches.PathsKey],
        [SectionOrder.Env] = [ProviderSwitches.EnvKey],
    };

    private static string RowsNote(int rows) => rows == 0 ? "0 rows: not in All" : rows == 1 ? "1 row" : $"{rows} rows";

    /// <summary>Fills the list: every section in the current order, with whether it shows in All and its prefix.</summary>
    private void LoadSectionOrder()
    {
        var search = _settings.Current.Search;
        var plugins = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var status in _plugins?.Statuses() ?? [])
            foreach (var s in status.Searches)
            {
                if (s.Scope is not null) continue; // in the section of the scope it joins
                var note = !status.Enabled ? "plugin off" : RowsNote(s.SectionSize);
                plugins.TryAdd(SectionOrder.ForPlugin($"{status.Id}:{s.Id}"),
                    new Row(s.Title, $"{status.Name} · {note}", s.Prefix?.ToString(), SectionOrder.ForPlugin($"{status.Id}:{s.Id}")));
            }

        var rows = new List<Row>();
        foreach (var key in SectionOrder.Resolve(search.SectionOrder, plugins.Keys))
        {
            if (plugins.TryGetValue(key, out var pluginRow)) { rows.Add(pluginRow); continue; }
            int index = Array.FindIndex(SearchEngine.Sections, s => s.Key == key);
            if (index < 0)
            {
                rows.Add(new Row(SectionOrder.PluginSearchKey(key) ?? key, "plugin search · not connected", null, key));
                continue;
            }
            var (kind, name, scope, _) = SearchEngine.Sections[index];
            bool on = SectionSwitches[key].Any(search.Providers.IsOn);
            var prefix = Scopes.List.First(s => s.Scope == scope).Prefix;
            rows.Add(new Row(name, on ? RowsNote(search.SectionSizes.For(kind)) : "off", prefix?.ToString(), key));
        }

        var selected = (SectionOrderList.SelectedItem as Row)?.Value as string;
        if (SectionOrderList.ItemsSource is List<Row> shown && shown.SequenceEqual(rows)) return;
        bool focused = SectionOrderList.IsKeyboardFocusWithin;
        SectionOrderList.ItemsSource = rows;
        SelectSection(selected, focused);
    }

    /// <summary>Selects a section by key, and gives it the keyboard focus when the list had it (so Alt+↑ can repeat).</summary>
    private void SelectSection(string? key, bool focus)
    {
        if (SectionOrderList.ItemsSource is not List<Row> rows || rows.FirstOrDefault(r => (string?)r.Value == key) is not { } row) return;
        SectionOrderList.SelectedItem = row;
        SectionOrderList.ScrollIntoView(row);
        if (focus)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                () => (SectionOrderList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus());
    }

    private void SectionUp_Click(object sender, RoutedEventArgs e) => MoveSection(-1);
    private void SectionDown_Click(object sender, RoutedEventArgs e) => MoveSection(1);

    private void SectionOrderList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt) return;
        int delta = e.SystemKey switch { Key.Up => -1, Key.Down => 1, _ => 0 };
        if (delta == 0) return;
        e.Handled = true;
        MoveSection(delta);
    }

    private void MoveSection(int delta)
    {
        if (SectionOrderList.ItemsSource is not List<Row> rows) return;
        int i = SectionOrderList.SelectedIndex, j = i + delta;
        if (i < 0) { SectionOrderStatus.Text = "Select a section first."; return; }
        if (j < 0 || j >= rows.Count) return;
        var keys = rows.Select(r => (string)r.Value!).ToList();
        (keys[i], keys[j]) = (keys[j], keys[i]);
        SaveSectionOrder(keys, keys[j]);
    }

    private void SectionOrderReset_Click(object sender, RoutedEventArgs e) =>
        SaveSectionOrder(null, (SectionOrderList.SelectedItem as Row)?.Value as string);

    private void SaveSectionOrder(List<string>? keys, string? select)
    {
        if (!_settings.Update(s => s.Search.SectionOrder = SectionOrder.Clean(keys)))
        {
            SectionOrderStatus.Text = NotSaved;
            return;
        }
        SectionOrderStatus.Text = keys is null ? "Back to the default order." : "";
        bool focused = SectionOrderList.IsKeyboardFocusWithin;
        LoadSectionOrder();
        SelectSection(select, focused);
    }
}
