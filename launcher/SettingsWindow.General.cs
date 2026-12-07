using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's General page: the hotkeys, opening through GlazeWM, the keyboard, folders, width and the home screen.</summary>
public partial class SettingsWindow
{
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
        WindowRunAsAdmin.IsChecked = s.WindowActions.RunAsAdmin;
        RestartTimeoutBox.Text = s.WindowActions.RestartTimeoutSeconds.ToString();
        FrontWindowOn.IsChecked = s.FrontWindow.Enabled;
        FrontWindowHomeRow.IsChecked = s.FrontWindow.HomeRow;
        WidthBox.Text = s.WindowWidth.ToString();
        PreviewOn.IsChecked = s.Preview.Enabled;
        PreviewClipboardOn.IsChecked = s.Preview.Clipboard;
        PreviewTabCaptures.IsChecked = s.Preview.TabCaptures;
        PreviewWidthBox.Text = s.Preview.Width.ToString();
        ShowPreviewPosition(s.Preview.Position);
        HomeRecentBox.Text = s.Home.Recent.ToString();
        HomeOpenedBox.Text = s.Home.RecentlyOpened.ToString();
        HomeWindowsBox.Text = s.Home.OpenWindows.ToString();
        HomeFavorites.IsChecked = s.Home.Favorites;
        OpenWindowsFirst.IsChecked = s.Search.OpenWindowsFirst;
        FocusBorderOn.IsChecked = s.FocusBorder.Enabled;
        FocusBorderWidthBox.Text = s.FocusBorder.Width.ToString();
        FocusBorderRadiusBox.Text = s.FocusBorder.CornerRadius.ToString();
        ShowFocusBorderColor(s.FocusBorder);
    }

    /// <summary>The colour field shows the setting, or GlazeWM's colour (the one in use) when the setting is empty.</summary>
    private void ShowFocusBorderColor(FocusBorderSettings border)
    {
        uint argb = border.Argb(App.GlazeBorderColor);
        bool own = FocusBorderSettings.ParseColor(border.Color) is not null;
        FocusBorderColorBox.Text = FocusBorderSettings.FormatColor(argb);
        FocusBorderSwatch.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(
            (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        FocusBorderColorNote.Text = own
            ? "Your colour: #rrggbb, or #rrggbbaa to make it see-through."
            : App.GlazeBorderColor is null ? "The default colour (GlazeWM's config has none)." : "GlazeWM's focused border colour, from its config.";
    }

    /// <summary>Saves the colour when the field loses focus (or on Enter): <c>#rrggbb</c> or <c>#rrggbbaa</c>; empty goes
    /// back to GlazeWM's. Anything else is refused and the field shows the colour in use again.</summary>
    private void FocusBorderColor_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var border = _settings.Current.FocusBorder;
        var text = FocusBorderColorBox.Text.Trim();
        if (text.Length > 0 && FocusBorderSettings.ParseColor(text) is null)
        {
            ShowFocusBorderColor(border);
            GeneralStatus.Text = "Enter a colour as #rrggbb (or #rrggbbaa); empty uses GlazeWM's.";
            return;
        }
        // Empty follows GlazeWM again. Leaving GlazeWM's colour as shown keeps following it (no copy of it is saved).
        string color = FocusBorderSettings.ParseColor(text) is not { } argb ? ""
            : border.Color.Length == 0 && argb == border.Argb(App.GlazeBorderColor) ? ""
            : FocusBorderSettings.FormatColor(argb);
        if (color == border.Color) { ShowFocusBorderColor(border); return; }
        if (!_settings.Update(s => s.FocusBorder.Color = color)) GeneralStatus.Text = NotSaved;
        else GeneralStatus.Text = "";
        ShowFocusBorderColor(_settings.Current.FocusBorder);
    }

    private void FocusBorderColorReset_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.Current.FocusBorder.Color.Length > 0 && !_settings.Update(s => s.FocusBorder.Color = ""))
            GeneralStatus.Text = NotSaved;
        ShowFocusBorderColor(_settings.Current.FocusBorder);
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
        ["preview.width"] = (PreviewSettings.MinWidth, PreviewSettings.MaxWidth, s => s.Preview.Width, (s, v) => s.Preview.Width = v),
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
        ["size.settings"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Settings, (s, v) => s.Search.SectionSizes.Settings = v),
        ["size.files"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Files, (s, v) => s.Search.SectionSizes.Files = v),
        ["size.keys"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Keys, (s, v) => s.Search.SectionSizes.Keys = v),
        ["size.clipboard"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Clipboard, (s, v) => s.Search.SectionSizes.Clipboard = v),
        ["size.calculator"] = (0, 1, s => s.Search.SectionSizes.Calculator, (s, v) => s.Search.SectionSizes.Calculator = v),
        ["size.paths"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Paths, (s, v) => s.Search.SectionSizes.Paths = v),
        ["size.env"] = (0, SectionSizes.Max, s => s.Search.SectionSizes.Env, (s, v) => s.Search.SectionSizes.Env = v),
        ["clipboard.keepEntries"] = (0, ClipboardSettings.KeepEntriesLimit, s => s.Clipboard.KeepEntries, (s, v) => s.Clipboard.KeepEntries = v),
        ["focusBorder.width"] = (FocusBorderSettings.MinWidth, FocusBorderSettings.MaxWidth, s => s.FocusBorder.Width, (s, v) => s.FocusBorder.Width = v),
        ["focusBorder.cornerRadius"] = (0, FocusBorderSettings.MaxRadius, s => s.FocusBorder.CornerRadius, (s, v) => s.FocusBorder.CornerRadius = v),
        ["clipboard.keepDays"] = (0, ClipboardSettings.KeepDaysLimit, s => s.Clipboard.KeepDays, (s, v) => s.Clipboard.KeepDays = v),
        ["present.idleSeconds"] = (PresentModeSettings.MinIdleSeconds, PresentModeSettings.MaxIdleSeconds, s => s.PresentMode.IdleSeconds, (s, v) => s.PresentMode.IdleSeconds = v),
        ["present.maxLines"] = (PresentModeSettings.MinLines, PresentModeSettings.MaxLinesLimit, s => s.PresentMode.MaxLines, (s, v) => s.PresentMode.MaxLines = v),
        ["windowActions.restartTimeoutSeconds"] = (WindowActionSettings.MinTimeoutSeconds, WindowActionSettings.MaxTimeoutSeconds,
            s => s.WindowActions.RestartTimeoutSeconds, (s, v) => s.WindowActions.RestartTimeoutSeconds = v),
    };

    /// <summary>Saves a number field when it loses focus (or on Enter): clamped to its range, refused if not a number.</summary>
    private void Number_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { Tag: string key } box || !Numbers.TryGetValue(key, out var field)) return;
        var status = key.StartsWith("clipboard.", StringComparison.Ordinal) ? ClipboardStatus
            : key.StartsWith("size.", StringComparison.Ordinal) ? SearchStatus
            : key.StartsWith("present.", StringComparison.Ordinal) ? PresentStatus : GeneralStatus;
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
            status.Text = NotSaved;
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
            GeneralStatus.Text = NotSaved;
            return;
        }
        GeneralStatus.Text = mode.Length == 0 ? "Opening through GlazeWM is off." : $"GlazeWM binding mode '{mode}' now opens the launcher.";
    }

    private void IndexAutoStart_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(IndexAutoStart, (s, on) => s.FileIndex.AutoStart = on, IndexMessage);

    private void SwitchToEnglish_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(SwitchToEnglish, (s, on) => s.SwitchToEnglish = on, GeneralStatus);

    private void EmacsKeys_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(EmacsKeys, (s, on) => s.Navigation.EmacsKeys = on, GeneralStatus);

    private void WindowRunAsAdmin_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(WindowRunAsAdmin, (s, on) => s.WindowActions.RunAsAdmin = on, GeneralStatus);

    private void FrontWindowOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FrontWindowOn, (s, on) => s.FrontWindow.Enabled = on, GeneralStatus);

    private void FrontWindowHomeRow_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FrontWindowHomeRow, (s, on) => s.FrontWindow.HomeRow = on, GeneralStatus);

    private void OpenFoldersInTab_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(OpenFoldersInTab, (s, on) => s.Folders.OpenIn = on ? FolderSettings.Tab : FolderSettings.Window, GeneralStatus);

    private void FocusBorderOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FocusBorderOn, (s, on) => s.FocusBorder.Enabled = on, GeneralStatus);

    private void OpenWindowsFirst_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(OpenWindowsFirst, (s, on) => s.Search.OpenWindowsFirst = on, GeneralStatus);

    private void HomeFavorites_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(HomeFavorites, (s, on) => s.Home.Favorites = on, GeneralStatus);

    private void PreviewOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewOn, (s, on) => s.Preview.Enabled = on, GeneralStatus);

    private void PreviewClipboardOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewClipboardOn, (s, on) => s.Preview.Clipboard = on, GeneralStatus);

    private void PreviewTabCaptures_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewTabCaptures, (s, on) => s.Preview.TabCaptures = on, GeneralStatus);

    /// <summary>The position boxes work as one choice: the clicked one is the setting.</summary>
    private void PreviewPosition_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string position }) return;
        var current = _settings.Current.Preview.Position;
        if (position != current && !_settings.Update(s => s.Preview.Position = position)) GeneralStatus.Text = NotSaved;
        ShowPreviewPosition(_settings.Current.Preview.Position);
    }

    private void ShowPreviewPosition(string position)
    {
        foreach (var box in new[] { PreviewAuto, PreviewRight, PreviewLeft, PreviewBelow })
            box.IsChecked = (string)box.Tag == position;
    }
}
