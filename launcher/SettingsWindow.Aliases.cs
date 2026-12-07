using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's Aliases page: every alias with its target and kind, a filter, rename and remove, and
/// the switch for aliases on every kind of result.</summary>
public partial class SettingsWindow
{
    // ==================================== Aliases ====================================

    /// <summary>An alias row: whether its target was found (a deleted file, a closed page's provider gone…).</summary>
    private sealed record AliasTarget(string Key, bool Found);

    private System.Windows.Threading.DispatcherTimer? _aliasRecheck;

    private void LoadAliases()
    {
        AliasesEverywhere.IsChecked = _settings.Current.AliasesEverywhere;
        var selected = (AliasList.SelectedItem as Row)?.Title;
        var filter = AliasFilter.Text.Trim();
        bool everywhere = _settings.Current.AliasesEverywhere;
        var all = _aliases.All.Select(a => RowFor(a.Alias, a.Target, everywhere)).ToList();
        var rows = filter.Length == 0 ? all : all.Where(r =>
            r.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || r.Subtitle.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (r.Tag ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        AliasList.ItemsSource = rows;
        AliasList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AliasEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AliasEmpty.Text = all.Count == 0 ? "No aliases yet." : "No alias matches the filter.";
        RemoveMissingAliases.IsEnabled = all.Any(r => r.Value is AliasTarget { Found: false } t && SurelyGone(t.Key));
        int index = selected is null ? -1 : rows.FindIndex(r => r.Title == selected);
        AliasList.SelectedIndex = index >= 0 ? index : rows.Count > 0 ? 0 : -1;
        ShowAlias();
    }

    private Row RowFor(string alias, string target, bool everywhere)
    {
        var kind = AliasKinds.NameOf(target);
        var title = _aliases.Describe(target);
        string shown = target.StartsWith(FileSearchProvider.KeyPrefix, StringComparison.Ordinal)
            ? target[FileSearchProvider.KeyPrefix.Length..]
            : title ?? target;
        var subtitle = "→ " + shown;
        if (title is null) subtitle += " (not found)";
        else if (!everywhere && AliasKinds.IsExtended(target)) subtitle += " (off: aliases for every kind of result)";
        return new Row(alias, subtitle, kind, new AliasTarget(target, title is not null));
    }

    /// <summary>Whether files and folders exist is checked in the background; look again once the answers are in.</summary>
    private void RecheckAliasesSoon()
    {
        if (!_aliases.All.Any(a => a.Target.StartsWith(FileSearchProvider.KeyPrefix, StringComparison.Ordinal))) return;
        _aliasRecheck?.Stop();
        _aliasRecheck = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _aliasRecheck.Tick += (_, _) =>
        {
            _aliasRecheck?.Stop();
            if (IsLoaded) LoadAliases();
        };
        _aliasRecheck.Start();
    }

    /// <summary>"Not found" means gone for good only for these kinds: a file known to be missing, a deleted clipboard
    /// entry, a command or Settings page this build lacks. Apps, favorites, shortcuts, keys and plugin items may only be
    /// unavailable for now (an index still loading, a config with an error, a plugin not connected), so they stay.</summary>
    private static bool SurelyGone(string target) =>
        target.StartsWith(FileSearchProvider.KeyPrefix, StringComparison.Ordinal) || target.StartsWith(AliasKinds.Clip, StringComparison.Ordinal)
        || target.StartsWith("cmd:", StringComparison.Ordinal)
        || target.StartsWith("set:", StringComparison.Ordinal);

    private void AliasFilter_TextChanged(object sender, TextChangedEventArgs e) => LoadAliases();

    private void AliasesEverywhere_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(AliasesEverywhere, (s, on) => s.AliasesEverywhere = on, AliasStatus, clearOnSave: true);

    private void RemoveMissingAliases_Click(object sender, RoutedEventArgs e)
    {
        var missing = _aliases.All.Where(a => SurelyGone(a.Target) && _aliases.Describe(a.Target) is null).Select(a => a.Alias).ToList();
        if (missing.Count == 0) return;
        if (!_aliases.CanSave) { AliasStatus.Text = "Not saved: settings.json has a JSON error. Fix it first."; return; }
        int removed = missing.Count(alias => _aliases.Remove(alias));
        AliasStatus.Text = removed == 1 ? $"Removed “{missing[0]}”." : $"Removed {removed} aliases whose target wasn't found.";
        LoadAliases();
    }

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
        if (AliasList.SelectedItem is not Row { Value: AliasTarget { Key: var target } } row) return;
        if (AliasBook.Validate(AliasName.Text, out var alias) is { } error) { AliasStatus.Text = error; return; }
        if (alias.Length == 0 || alias == row.Title) { AliasStatus.Text = ""; return; }
        if (!_aliases.CanSave) { AliasStatus.Text = "Not saved: settings.json has a JSON error. Fix it first."; return; }
        if (_aliases.TargetOf(alias) is { } owner && !AliasTargetComparer.Instance.Equals(owner, target))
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
