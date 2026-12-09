using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>The Plugins page's rows: each plugin's switch and state, and per search its rows in All and its prefix.</summary>
public partial class SettingsWindow
{
    /// <summary>The plugins changed (connected, disconnected, a manifest): rebuild their rows unless a field is being typed in.</summary>
    internal void RefreshPlugins()
    {
        if (!IsLoaded || IsTyping) return;
        LoadPlugins();
    }

    private void LoadPlugins()
    {
        PluginPanel.Children.Clear();
        var statuses = _plugins?.Statuses() ?? [];
        PluginsEmpty.Visibility = statuses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var status in statuses)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = status.Version is null ? status.Name : $"{status.Name}  {status.Version}", FontSize = 14 });
            text.Children.Add(new TextBlock { Text = $"{status.Id} · {status.State}", Style = (Style)FindResource("Muted") });
            foreach (var problem in status.Problems)
                text.Children.Add(new TextBlock { Text = problem, Style = (Style)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
            var box = new CheckBox { Content = text, Tag = status.Id, IsChecked = status.Enabled, Margin = new Thickness(0, 8, 0, 4) };
            box.Click += Plugin_Click;
            PluginPanel.Children.Add(box);

            var grid = new Grid { Margin = new Thickness(28, 0, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int row = 0;
            foreach (var search in status.Searches)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                // A search that joins a built-in scope follows that scope's section and prefix (Settings › Search).
                bool joined = search.Scope is not null;
                var label = new TextBlock
                {
                    Text = joined ? $"{search.Title}  ({search.Mode}, in {search.Scope})" : $"{search.Title}  ({search.Mode})",
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 3),
                };
                var size = new TextBox
                {
                    Width = 60, Text = joined ? "" : search.SectionSize.ToString(), Tag = (status.Id, search.Id, search.SectionSize.ToString()), Margin = new Thickness(16, 2, 0, 2),
                    ToolTip = joined ? "Shows in the section of the scope it joins" : "Rows in All (0 = only through its chip or prefix)",
                    IsEnabled = status.Enabled && !joined,
                };
                size.LostKeyboardFocus += PluginSize_LostFocus;
                size.KeyDown += Field_KeyDown;
                var prefix = new TextBox
                {
                    Width = 40, Text = search.Prefix?.ToString() ?? "", Tag = (status.Id, search.Id, search.Prefix?.ToString() ?? ""), MaxLength = 1,
                    Margin = new Thickness(16, 2, 8, 2), FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"),
                    ToolTip = joined ? "Uses the prefix of the scope it joins"
                        : search.DeclaredPrefix is { } own ? $"The plugin's own prefix is {own}" : "The plugin has no prefix of its own",
                    IsEnabled = status.Enabled && !joined,
                };
                prefix.LostKeyboardFocus += PluginPrefix_LostFocus;
                prefix.KeyDown += Field_KeyDown;
                System.Windows.Automation.AutomationProperties.SetName(size, $"{search.Title}: rows in All");
                System.Windows.Automation.AutomationProperties.SetName(prefix, $"{search.Title}: prefix");
                Place(grid, label, row, 0);
                Place(grid, size, row, 1);
                Place(grid, prefix, row, 2);
                row++;
            }
            if (row > 0) PluginPanel.Children.Add(grid);
        }
        AccessibleNames.Apply(PluginPanel);
        ForgetFindables();
        LoadSectionOrder();
    }

    private static void Place(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private PluginSearchSettings SearchSettings(LauncherSettings s, string plugin, string search)
    {
        if (!s.Plugins.TryGetValue(plugin, out var p)) s.Plugins[plugin] = p = new PluginSettings();
        if (!p.Searches.TryGetValue(search, out var x)) p.Searches[search] = x = new PluginSearchSettings();
        return x;
    }

    private void Plugin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string id } box) return;
        bool on = box.IsChecked == true;
        if (!_settings.Update(s =>
            {
                if (!s.Plugins.TryGetValue(id, out var p)) s.Plugins[id] = p = new PluginSettings();
                p.Enabled = on;
            }))
        {
            box.IsChecked = !on;
            PluginStatusText.Text = NotSaved;
            return;
        }
        PluginStatusText.Text = "";
        LoadPlugins();
    }

    private void PluginSize_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { Tag: (string plugin, string search, string shown) } box || box.Text.Trim() == shown) return;
        if (!int.TryParse(box.Text.Trim(), out int size)) { PluginStatusText.Text = "Rows in All: a number from 0 to 20."; return; }
        size = Math.Clamp(size, 0, SectionSizes.Max);
        box.Text = size.ToString();
        PluginStatusText.Text = _settings.Update(s => SearchSettings(s, plugin, search).SectionSize = size) ? "" : NotSaved;
    }

    private void PluginPrefix_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { Tag: (string plugin, string search, string shown) } box || box.Text.Trim() == shown) return;
        var text = box.Text.Trim();
        if (text.Length == 1 && !PluginParser.IsAllowedPrefix(text[0]))
        {
            PluginStatusText.Text = $"“{text}” can't be a prefix: letters, digits, spaces and {PluginParser.TakenPrefixes} are taken.";
            return;
        }
        PluginStatusText.Text = _settings.Update(s => SearchSettings(s, plugin, search).Prefix = text) ? "" : NotSaved;
    }
}
