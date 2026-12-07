using System.Windows;

namespace GlazeLauncher;

/// <summary>Settings › Present mode: the runtime on/off switch (never saved) and <c>presentMode</c> in settings.json.</summary>
public partial class SettingsWindow
{
    private PresentMode? _present;

    /// <summary>Present mode turned on or off elsewhere (the tray menu).</summary>
    internal void RefreshPresentMode() => Dispatcher.BeginInvoke(() => PresentOn.IsChecked = _present?.IsOn == true);

    private void LoadPresent()
    {
        var p = _settings.Current.PresentMode;
        PresentOn.IsChecked = _present?.IsOn == true;
        PresentOn.IsEnabled = _present is not null;
        PresentPosition.Content = p.Position == PresentModeSettings.Top ? "Top" : "Bottom";
        PresentSize.Content = p.Size switch { PresentModeSettings.Small => "Small", PresentModeSettings.Large => "Large", _ => "Medium" };
        PresentIdleBox.Text = p.IdleSeconds.ToString();
        PresentLinesBox.Text = p.MaxLines.ToString();
        PresentWindows.IsChecked = p.WindowsShortcuts;
        PresentOutcome.IsChecked = p.Outcome;
        PresentRipple.IsChecked = p.ClickRipple;
    }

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
