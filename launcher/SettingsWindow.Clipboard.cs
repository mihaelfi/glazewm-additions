using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The Clipboard page: the history's switch, keeping it after a restart, images and files, the size cap with the
/// space in use, the optional count and age limits, apps never recorded, and clearing.</summary>
public partial class SettingsWindow
{
    private readonly ClipboardHistory? _clipboard;
    private Button? _armedClear;
    private DispatcherTimer? _clearTimer;

    private void LoadClipboard()
    {
        var options = _settings.Current.Clipboard;
        ClipboardOn.IsChecked = _settings.Current.Search.Providers.Clipboard;
        ClipboardKeep.IsChecked = options.KeepAfterRestart;
        ClipboardImagesOn.IsChecked = options.Images;
        ClipboardFilesOn.IsChecked = options.Files;
        ClipboardRichOn.IsChecked = options.RichText;
        ClipboardPlainFirst.IsChecked = options.PastePlainByDefault;
        bool gb = options.MaxSizeMB % 1024 == 0;
        ClipboardSizeBox.Text = (gb ? options.MaxSizeMB / 1024 : options.MaxSizeMB).ToString();
        ClipboardSizeUnit.Content = gb ? "GB" : "MB";
        ClipboardEntriesBox.Text = options.KeepEntries.ToString();
        ClipboardDaysBox.Text = options.KeepDays.ToString();
        ClipboardAppList.ItemsSource = options.ExcludedApps.Select(app => new Row(app, "", Value: app)).ToList();
        ClipboardAppList.Visibility = options.ExcludedApps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ClipboardAppsEmpty.Visibility = options.ExcludedApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowClipboardUsage();
    }

    private void ShowClipboardUsage()
    {
        if (!_settings.Current.Search.Providers.Clipboard) { ClipboardUsage.Text = "The clipboard history is off."; return; }
        if (_clipboard is null) { ClipboardUsage.Text = ""; return; }
        var usage = _clipboard.Usage;
        var cap = _settings.Current.Clipboard.MaxSizeBytes;
        var parts = new List<string>
        {
            $"Using {WindowsActionSearchProvider.FormatSize(usage.Bytes)} of {WindowsActionSearchProvider.FormatSize(cap)}",
            usage.Entries == 1 ? "1 entry" : $"{usage.Entries:N0} entries",
        };
        if (usage.Images > 0) parts.Add(usage.Images == 1 ? "1 image" : $"{usage.Images:N0} images");
        if (usage.Pinned > 0) parts.Add($"{usage.Pinned:N0} pinned");
        ClipboardUsage.Text = string.Join(" · ", parts);
    }

    private bool ConfirmClipboardChange(CheckBox box)
    {
        if (box.IsChecked == true || MessageBox.Show(this,
                "Turning off clipboard history deletes all its entries and images now. Continue?",
                "Delete clipboard history", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            return true;
        box.IsChecked = true;
        return false;
    }

    private void ClipboardOn_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmClipboardChange(ClipboardOn)) return;
        SaveToggle(ClipboardOn, (s, on) => s.Search.Providers.Set(ProviderSwitches.ClipboardKey, on), ClipboardStatus, clearOnSave: true);
        if (ClipboardOn.IsChecked != true) ClipboardStatus.Text = "Off: the history is deleted.";
    }

    private void ClipboardKeep_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ClipboardKeep, (s, on) => s.Clipboard.KeepAfterRestart = on, ClipboardStatus, clearOnSave: true);

    private void ClipboardImagesOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ClipboardImagesOn, (s, on) => s.Clipboard.Images = on, ClipboardStatus, clearOnSave: true);

    private void ClipboardFilesOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ClipboardFilesOn, (s, on) => s.Clipboard.Files = on, ClipboardStatus, clearOnSave: true);

    private void ClipboardRichOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ClipboardRichOn, (s, on) => s.Clipboard.RichText = on, ClipboardStatus, clearOnSave: true);

    private void ClipboardPlainFirst_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ClipboardPlainFirst, (s, on) => s.Clipboard.PastePlainByDefault = on, ClipboardStatus, clearOnSave: true);

    private void ClipboardSize_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveClipboardSize();

    /// <summary>MB ⇄ GB: the number stays, so "1" goes from 1 GB to 1 MB (clamped to 10 MB) and back.</summary>
    private void ClipboardSizeUnit_Click(object sender, RoutedEventArgs e)
    {
        ClipboardSizeUnit.Content = IsGb ? "MB" : "GB";
        SaveClipboardSize();
    }

    private bool IsGb => ClipboardSizeUnit.Content as string == "GB";

    private void SaveClipboardSize()
    {
        int current = _settings.Current.Clipboard.MaxSizeMB;
        if (!double.TryParse(ClipboardSizeBox.Text.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out double value) || value <= 0)
        {
            LoadClipboard();
            ClipboardStatus.Text = "Enter a size, like 500 MB or 2 GB.";
            return;
        }
        double mb = IsGb ? value * 1024 : value;
        int clamped = (int)Math.Clamp(Math.Round(mb), ClipboardSettings.MinSizeMB, ClipboardSettings.MaxSizeLimitMB);
        ClipboardStatus.Text = clamped != (int)Math.Round(mb) ? "Kept within 10 MB – 1024 GB." : "";
        if (clamped == current) { LoadClipboard(); return; }
        if (!_settings.Update(s => s.Clipboard.MaxSizeMB = clamped)) ClipboardStatus.Text = NotSaved;
        else if (clamped < current) ClipboardStatus.Text = "Saved. If the history is larger, its oldest entries go now.";
        LoadClipboard();
    }

    private void ClipboardAppName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddClipboardApp();
    }

    private void AddClipboardApp_Click(object sender, RoutedEventArgs e) => AddClipboardApp();

    private void AddClipboardApp()
    {
        var name = ClipboardSettings.CleanApps([ClipboardAppName.Text]).FirstOrDefault();
        if (name is null) { ClipboardStatus.Text = "Type a program's process name first (KeePass, not KeePass.exe)."; return; }
        if (_settings.Current.Clipboard.IsExcluded(name)) { ClipboardStatus.Text = $"“{name}” is already in the list."; return; }
        if (!_settings.Update(s => s.Clipboard.ExcludedApps = ClipboardSettings.CleanApps([.. s.Clipboard.ExcludedApps, name])))
        {
            ClipboardStatus.Text = NotSaved;
            return;
        }
        ClipboardAppName.Clear();
        ClipboardStatus.Text = $"Copies from {name} aren't recorded from now on.";
        LoadClipboard();
    }

    private void RemoveClipboardApp_Click(object sender, RoutedEventArgs e)
    {
        if (ClipboardAppList.SelectedItem is not Row { Value: string app }) { ClipboardStatus.Text = "Select a program first."; return; }
        if (!_settings.Update(s => s.Clipboard.ExcludedApps = s.Clipboard.ExcludedApps
                .Where(a => !string.Equals(a, app, StringComparison.OrdinalIgnoreCase)).ToList()))
        {
            ClipboardStatus.Text = NotSaved;
            return;
        }
        ClipboardStatus.Text = "";
        LoadClipboard();
    }

    /// <summary>The first click arms the button ("Click again to clear"), a second within 4 s clears.</summary>
    private void ClipboardClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string range } button || _clipboard is null) return;
        TimeSpan? within = range switch { "hour" => TimeSpan.FromHours(1), "day" => TimeSpan.FromDays(1), _ => null };
        if (_armedClear != button)
        {
            DisarmClear();
            if (_clipboard.Clearable(within) == 0) { ClipboardStatus.Text = "Nothing to clear."; return; }
            _armedClear = button;
            button.Content = "Click again to clear";
            _clearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _clearTimer.Tick += (_, _) => DisarmClear();
            _clearTimer.Start();
            return;
        }
        DisarmClear();
        _clipboard.Clear(within);
        ClipboardStatus.Text = within is null ? "Cleared (pinned entries stay)." : $"Cleared the last {range} (pinned entries stay).";
    }

    private void DisarmClear()
    {
        _clearTimer?.Stop();
        _clearTimer = null;
        ClipboardClearHour.Content = "Clear the last hour";
        ClipboardClearDay.Content = "Clear the last day";
        ClipboardClearAll.Content = "Clear everything";
        _armedClear = null;
    }
}
