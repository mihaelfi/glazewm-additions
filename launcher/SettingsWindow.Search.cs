using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's Search &amp; ranking page (providers, section sizes, order in All, web search), and the
/// Browser &amp; tabs and Files &amp; folders pages' favorites, browser tabs and shortcut folders.</summary>
public partial class SettingsWindow
{
    // ==================================== Search ====================================

    private readonly Dictionary<string, CheckBox> _providerBoxes = [];
    private readonly Dictionary<string, TextBox> _sizeBoxes = [];

    private void BuildProviderRows()
    {
        var header = new[] { "", "ROWS IN ALL", "PREFIX" };
        ProviderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 1; c < header.Length; c++)
            AddCell(new TextBlock { Text = header[c], Style = (Style)FindResource("Label"), Margin = new Thickness(16, 0, 0, 4) }, 0, c);

        for (int i = 0; i < SettingsIndex.ProviderRows.Length; i++)
        {
            var (key, title, detail) = SettingsIndex.ProviderRows[i];
            var section = Sections.ForSwitch(key);
            var chip = Scopes.Chip(section.Scope);
            // The first switch behind a section owns its size; the others share it (Known folders with Files).
            string? sizeKey = section.Switches[0] == key ? Sections.SizeField(section) : null;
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
                    Text = $"with {chip.Name}", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                }, row, 1);
            else
            {
                var size = new TextBox { Width = 60, Tag = sizeKey, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(size, $"{title}: rows in All");
                size.LostKeyboardFocus += Number_LostFocus;
                size.KeyDown += Field_KeyDown;
                _sizeBoxes[sizeKey] = size;
                AddCell(size, row, 1);
            }
            AddCell(new TextBlock
            {
                Text = key == ProviderSwitches.WebSearchKey ? WebSearchProvider.Prefix : chip.Prefix?.ToString() ?? "", FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"), FontSize = 14,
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
        if (!WebSearchUrlBox.IsKeyboardFocusWithin) WebSearchUrlBox.Text = _settings.Current.Search.WebSearchUrl;
        LoadFavoriteFolders();
        LoadShortcutFolders();
        LoadRankAdjustments();
    }

    // ---- ranking adjustments ----

    private System.Windows.Threading.DispatcherTimer? _removeAdjustTimer;

    private void LoadRankAdjustments()
    {
        var selected = (RankAdjustList.SelectedItem as Row)?.Value as string;
        var rows = _settings.Current.Search.RankAdjustments
            .Select(a => new Row(a.Title.Length > 0 ? a.Title : "(unnamed)", a.Kind, RankAdjustments.Describe(a.Steps), a.Key)).ToList();
        if (RankAdjustList.ItemsSource is List<Row> shown && shown.SequenceEqual(rows)) return;
        RankAdjustList.ItemsSource = rows;
        RankAdjustList.SelectedItem = rows.FirstOrDefault(r => (string?)r.Value == selected);
        if (rows.Count == 0) RankAdjustStatus.Text = "Nothing adjusted yet: select a result in the launcher, then Ctrl+K › Ranking.";
        else if (RankAdjustStatus.Text.StartsWith("Nothing adjusted", StringComparison.Ordinal)) RankAdjustStatus.Text = "";
    }

    private void AdjustLower_Click(object sender, RoutedEventArgs e) =>
        ChangeAdjustment(steps => RankAdjustments.IsFirst(steps) ? RankAdjustments.Max - 1 : steps - 1);
    private void AdjustHigher_Click(object sender, RoutedEventArgs e) =>
        ChangeAdjustment(steps => RankAdjustments.IsLast(steps) ? -(RankAdjustments.Max - 1) : steps + 1);
    private void AdjustLast_Click(object sender, RoutedEventArgs e) => ChangeAdjustment(_ => -RankAdjustments.Max);
    private void AdjustFirst_Click(object sender, RoutedEventArgs e) => ChangeAdjustment(_ => RankAdjustments.Max);
    private void AdjustRemove_Click(object sender, RoutedEventArgs e) => ChangeAdjustment(_ => 0);

    /// <summary>Changes the selected adjustment's steps (0 removes it) and keeps it selected.</summary>
    private void ChangeAdjustment(Func<int, int> next)
    {
        if ((RankAdjustList.SelectedItem as Row)?.Value is not string key
            || _settings.Current.Search.RankAdjustments.FirstOrDefault(a => a.Key == key) is not { } current)
        {
            RankAdjustStatus.Text = "Select a result first.";
            return;
        }
        int steps = RankAdjustments.Clamp(next(current.Steps));
        if (!_settings.Update(s => RankAdjustments.Set(s.Search.RankAdjustments, key, steps, "", "")))
        {
            RankAdjustStatus.Text = NotSaved;
            return;
        }
        RankAdjustStatus.Text = steps == 0 ? $"{current.Title}: ranked as normal again." : $"{current.Title}: {RankAdjustments.Describe(steps)!.ToLowerInvariant()}.";
        LoadRankAdjustments();
    }

    private void AdjustRemoveAll_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.Current.Search.RankAdjustments.Count == 0) { RankAdjustStatus.Text = "Nothing to remove."; return; }
        if (_removeAdjustTimer is null)
        {
            AdjustRemoveAll.Content = "Click again to remove all";
            _removeAdjustTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _removeAdjustTimer.Tick += (_, _) => DisarmRemoveAdjust();
            _removeAdjustTimer.Start();
            return;
        }
        DisarmRemoveAdjust();
        RankAdjustStatus.Text = _settings.Update(s => s.Search.RankAdjustments.Clear()) ? "Every result ranks as normal again." : NotSaved;
        LoadRankAdjustments();
    }

    private void DisarmRemoveAdjust()
    {
        _removeAdjustTimer?.Stop();
        _removeAdjustTimer = null;
        AdjustRemoveAll.Content = "Remove all";
    }

    // ---- web search ----

    private void WebSearchUrl_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveWebSearchUrl(WebSearchUrlBox.Text.Trim());

    private void WebSearchUrlDefault_Click(object sender, RoutedEventArgs e)
    {
        WebSearchUrlBox.Text = WebSearchProvider.DefaultUrl;
        SaveWebSearchUrl(WebSearchProvider.DefaultUrl);
    }

    /// <summary>Saves a usable address; refuses anything else with the reason, keeping the saved one.</summary>
    private void SaveWebSearchUrl(string url)
    {
        if (url == _settings.Current.Search.WebSearchUrl) return;
        if (!WebSearchProvider.IsValidTemplate(url))
        {
            WebSearchStatus.Text = $"Not saved: it must be an http or https address containing {WebSearchProvider.QueryToken}.";
            return;
        }
        WebSearchStatus.Text = _settings.Update(s => s.Search.WebSearchUrl = url)
            ? $"Saved. ?? opens {new Uri(WebSearchProvider.UrlFor(url, "x")).Host}."
            : "Not saved: settings.json has a JSON error.";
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
            FilesStatus.Text = "That's a network folder. Shortcut folders must be on this PC; put shortcuts to network folders in one.";
            return;
        }
        if (_settings.Current.IndexedFolders.Any(f => PathMatch.Same(f.Path, path)))
        {
            FilesStatus.Text = $"{path} is already in the list.";
            return;
        }
        if (!_settings.Update(s => s.IndexedFolders = IndexedFolder.Clean([.. s.IndexedFolders, new IndexedFolder { Path = path }])))
        {
            FilesStatus.Text = NotSaved;
            return;
        }
        FilesStatus.Text = "Its contents show in the launcher in a moment (type ? to see them all).";
        LoadShortcutFolders();
        ShortcutFolderList.SelectedItem = (ShortcutFolderList.ItemsSource as List<Row>)?.LastOrDefault();
    }

    private void RemoveShortcutFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShortcutFolder is not { } folder) { FilesStatus.Text = "Select a folder first."; return; }
        if (!_settings.Update(s => s.IndexedFolders = s.IndexedFolders.Where(f => !PathMatch.Same(f.Path, folder.Path)).ToList()))
        {
            FilesStatus.Text = NotSaved;
            return;
        }
        FilesStatus.Text = "";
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
            FilesStatus.Text = NotSaved;
            return;
        }
        FilesStatus.Text = badge is null ? $"Its results say “{Shortcut.DefaultBadge}”." : "";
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
        if (name.Length == 0) { BrowserStatus.Text = "Type the name of a bookmarks folder first."; return; }
        if (_settings.Current.Favorites.Folders.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            BrowserStatus.Text = $"“{name}” is already in the list.";
            return;
        }
        if (!_settings.Update(s => s.Favorites.Folders = FavoriteSettings.CleanFolders([.. s.Favorites.Folders, name])))
        {
            BrowserStatus.Text = NotSaved;
            return;
        }
        FavoriteFolderName.Clear();
        BrowserStatus.Text = "Favorites from that folder show the next time the launcher opens.";
        LoadFavoriteFolders();
    }

    private void RemoveFavoriteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FavoriteFolderList.SelectedItem is not Row { Value: string folder }) { BrowserStatus.Text = "Select a folder first."; return; }
        if (!_settings.Update(s => s.Favorites.Folders = s.Favorites.Folders
                .Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList()))
        {
            BrowserStatus.Text = NotSaved;
            return;
        }
        BrowserStatus.Text = "";
        LoadFavoriteFolders();
    }

    private void DetectOpenFavorites_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(DetectOpenFavorites, (s, on) => s.Favorites.DetectOpen = on, BrowserStatus, clearOnSave: true);

    private void TabSiteIcons_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(TabSiteIcons, (s, on) => s.BrowserTabs.SiteIcons = on, BrowserStatus, clearOnSave: true);

    private void InferTabUrls_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(InferTabUrls, (s, on) => s.BrowserTabs.InferUrls = on, BrowserStatus, clearOnSave: true);

    private void MatchTabUrls_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(MatchTabUrls, (s, on) => s.BrowserTabs.MatchUrls = on, BrowserStatus, clearOnSave: true);

    private void Provider_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box) return;
        if (key == ProviderSwitches.ClipboardKey && !ConfirmClipboardChange(box)) return;
        bool on = box.IsChecked == true;
        if (!_settings.Update(s => s.Search.Providers.Set(key, on)))
        {
            box.IsChecked = !on;
            SearchStatus.Text = NotSaved;
        }
        else SearchStatus.Text = "";
    }

    // ---- order in All ----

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
            if (Sections.ForKey(key) is not { Ordered: true } section)
            {
                rows.Add(new Row(SectionOrder.PluginSearchKey(key) ?? key, "plugin search · not connected", null, key));
                continue;
            }
            bool on = section.Switches.Any(search.Providers.IsOn);
            var prefix = Scopes.Chip(section.Scope).Prefix;
            rows.Add(new Row(section.Title, on ? RowsNote(search.SectionSizes.For(section.Kind)) : "off", prefix?.ToString(), key));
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
