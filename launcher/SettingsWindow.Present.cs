using System.Windows;
using System.Windows.Controls;

namespace GlazeLauncher;

/// <summary>Settings › Present mode: the runtime on/off switch (never saved) and <c>presentMode</c> in settings.json.</summary>
public partial class SettingsWindow
{
    private PresentMode? _present;

    /// <summary>Present mode turned on or off elsewhere (the tray menu).</summary>
    internal void RefreshPresentMode() => Dispatcher.BeginInvoke(() =>
    {
        RefreshSpeaker();
        LoadPresentDisplays(_settings.Current.PresentMode);
    });

    private void RefreshSpeaker()
    {
        PresentOn.IsChecked = _present?.IsOn == true;
        PresentPause.IsEnabled = _present?.IsOn == true;
        PresentPause.Content = _present?.Paused == true ? "Resume" : "Pause";
        PresentClear.IsEnabled = PresentReplay.IsEnabled = _present?.Active == true;
        PresentHealth.Text = _present?.Status + _present?.ShortcutStatus;
    }

    private void PresentPause_Click(object sender, RoutedEventArgs e) => _present?.Pause(!_present.Paused);
    private void PresentClear_Click(object sender, RoutedEventArgs e) => _present?.Clear();
    private void PresentReplay_Click(object sender, RoutedEventArgs e) => _present?.Replay();
    private void PresentPreview_Click(object sender, RoutedEventArgs e) => PresentSample.Text = _present?.Preview();
    private void PresentTeaching_Click(object sender, RoutedEventArgs e) => SavePresent(p => p.Teaching = PresentTeaching.IsChecked == true);
    private void PresentBar_Click(object sender, RoutedEventArgs e) => SavePresent(p => p.BarActions = PresentBar.IsChecked == true);
    private void PresentStrict_Click(object sender, RoutedEventArgs e) => SavePresent(p => p.StrictDisplay = PresentStrict.IsChecked == true);
    private void PresentPrivate_Click(object sender, RoutedEventArgs e) => SavePresent(p => p.PrivateView = PresentPrivate.IsChecked == true);
    private void PresentAlignment_Click(object sender, RoutedEventArgs e) => SavePresent(p =>
        p.Alignment = p.Alignment switch { "left" => "center", "center" => "right", _ => "left" });
    private void PresentPauseKey_Click(object sender, RoutedEventArgs e) => SavePresent(p =>
        p.PauseKey = p.PauseKey switch { "" => "Ctrl+Shift+F9", "Ctrl+Shift+F9" => "Ctrl+Shift+F10", "Ctrl+Shift+F10" => "Ctrl+Shift+F11", _ => "" });
    private void PresentCompact_Click(object sender, RoutedEventArgs e) => SavePresent(p =>
    {
        p.Size = PresentModeSettings.Small;
        p.MaxLines = 1;
        p.IdleSeconds = 2;
        p.KeepUntilNextKey = p.Teaching = false;
    });
    private void PresentLesson_Click(object sender, RoutedEventArgs e) => SavePresent(p =>
    {
        p.Size = PresentModeSettings.Large;
        p.MaxLines = 3;
        p.IdleSeconds = 6;
        p.KeepUntilNextKey = false;
        p.Teaching = true;
    });

    private void LoadPresent()
    {
        var p = _settings.Current.PresentMode;
        RefreshSpeaker();
        PresentSample.Text = "";
        PresentTeaching.IsChecked = p.Teaching;
        PresentStrict.IsChecked = p.StrictDisplay;
        PresentBar.IsChecked = p.BarActions;
        PresentPrivate.IsChecked = p.PrivateView;
        PresentAlignment.Content = "Align " + p.Alignment;
        PresentPauseKey.Content = "Pause key · " + (p.PauseKey == "" ? "Off" : p.PauseKey);
        PresentOn.IsEnabled = _present is not null;
        PresentPosition.Content = p.Position == PresentModeSettings.Top ? "Top" : "Bottom";
        PresentSize.Content = p.Size switch { PresentModeSettings.Small => "Small", PresentModeSettings.Large => "Large", _ => "Medium" };
        PresentIdleBox.Text = p.IdleSeconds.ToString();
        PresentLinesBox.Text = p.MaxLines.ToString();
        PresentKeep.IsChecked = p.KeepUntilNextKey;
        LoadPresentDisplays(p);
        PresentWindows.IsChecked = p.WindowsShortcuts;
        PresentOutcome.IsChecked = p.Outcome;
        PresentRipple.IsChecked = p.ClickRipple;
    }

    private bool _loadingDisplays;

    /// <summary>Follow focus, Primary display, then each connected display; a chosen display that isn't connected is
    /// listed too, marked, with a note that focus is followed meanwhile.</summary>
    private void LoadPresentDisplays(PresentModeSettings p)
    {
        var displays = Displays.List();
        var (resolved, missing) = Displays.Resolve(p.Display, displays);
        var rows = new List<Row>
        {
            new("Follow focus", "The screen you're working on (the default)", Value: Displays.Focus),
            new("Primary display", displays.FirstOrDefault(d => d.Primary)?.Label ?? "Windows' main display", Value: Displays.Primary),
        };
        rows.AddRange(displays.Select(d => new Row($"Display {d.Label}", Capitalize(Displays.Position(d, displays)), Value: d.Id)));
        if (missing) rows.Add(new Row(p.DisplayName.Length > 0 ? $"Display {p.DisplayName}" : "The chosen display", "Not connected now", "missing", p.Display));

        object selected = p.Display == Displays.Focus || p.Display == Displays.Primary ? p.Display : missing ? p.Display : resolved?.Id ?? p.Display;
        _loadingDisplays = true;
        PresentDisplays.ItemsSource = rows;
        PresentDisplays.SelectedItem = rows.FirstOrDefault(r => Equals(r.Value, selected));
        _loadingDisplays = false;
        PresentDisplayNote.Text = missing
            ? p.StrictDisplay ? "Reconnect this display or choose another before resuming." : "That display isn't connected, so present mode follows focus until it's back."
            : displays.Count == 0 ? "Windows didn't list the displays; present mode follows focus." : "";
    }

    private void PresentDisplays_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingDisplays || PresentDisplays.SelectedItem is not Row { Value: string value } row) return;
        if (value == _settings.Current.PresentMode.Display) return;
        var name = value is Displays.Focus or Displays.Primary ? "" : row.Title.StartsWith("Display ", StringComparison.Ordinal) ? row.Title[8..] : "";
        SavePresent(p => { p.Display = value; p.DisplayName = name; });
    }

    private void PresentKeep_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PresentKeep, (s, on) => s.PresentMode.KeepUntilNextKey = on, PresentStatus, clearOnSave: true);

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private void PresentOn_Click(object sender, RoutedEventArgs e) => _present?.SetOn(PresentOn.IsChecked == true);

    private void PresentPosition_Click(object sender, RoutedEventArgs e) => SavePresent(p =>
        p.Position = p.Position == PresentModeSettings.Top ? PresentModeSettings.Bottom : PresentModeSettings.Top);

    private void PresentSize_Click(object sender, RoutedEventArgs e) => SavePresent(p => p.Size = p.Size switch
    {
        PresentModeSettings.Small => PresentModeSettings.Medium,
        PresentModeSettings.Medium => PresentModeSettings.Large,
        _ => PresentModeSettings.Small,
    });

    private void PresentWindows_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PresentWindows, (s, on) => s.PresentMode.WindowsShortcuts = on, PresentStatus, clearOnSave: true);

    private void PresentOutcome_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PresentOutcome, (s, on) => s.PresentMode.Outcome = on, PresentStatus, clearOnSave: true);

    private void PresentRipple_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PresentRipple, (s, on) => s.PresentMode.ClickRipple = on, PresentStatus, clearOnSave: true);

    private void SavePresent(Action<PresentModeSettings> change)
    {
        if (_settings.Update(s => change(s.PresentMode)))
        {
            PresentStatus.Text = "";
            LoadPresent();
        }
        else PresentStatus.Text = NotSaved;
    }
}
