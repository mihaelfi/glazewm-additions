using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's Aliases page.</summary>
public partial class SettingsWindow
{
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
        : target.StartsWith("cmd:", StringComparison.Ordinal) ? "command"
        : target.StartsWith("set:", StringComparison.Ordinal) ? "setting" : "";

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
}
