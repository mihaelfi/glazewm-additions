using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's File index page: GlazeIndex's drives, excluded folders and ranking.</summary>
public partial class SettingsWindow
{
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
}
