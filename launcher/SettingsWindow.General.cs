using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings controls once on the General page, now on General, Home screen, Appearance, Keys, Windows &amp; preview,
/// Files &amp; folders and Accessibility: the hotkeys, opening through GlazeWM, the keyboard, folders, width, the home screen
/// and the number fields of every page.</summary>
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
        NumberedResults.IsChecked = s.Navigation.NumberedResults;
        WordStartActionFilter.IsChecked = s.Navigation.WordStartActionFilter;
        ConsistentActions.IsChecked = s.Actions.Consistent;
        AnnounceResults.IsChecked = s.Accessibility.AnnounceResults;
        ReduceMotion.IsChecked = s.Accessibility.ReduceMotion;
        OpenFoldersInTab.IsChecked = s.Folders.OpenIn == FolderSettings.Tab;
        WorkspaceOrderLeftToRight.IsChecked = s.WorkspaceOrder == WorkspaceGroups.LeftToRightOrder;
        ShowShellDefault(s.Shell.Default);
        FileMinLettersBox.Text = s.Search.FileMinLetters.ToString();
        WindowRunAsAdmin.IsChecked = s.WindowActions.RunAsAdmin;
        WindowRecent.IsChecked = s.WindowActions.RecentWindows;
        WindowRecentItems.IsChecked = s.WindowActions.RecentItems;
        ProjectsOn.IsChecked = s.Projects.Enabled;
        RestartTimeoutBox.Text = s.WindowActions.RestartTimeoutSeconds.ToString();
        ProcessesGroup.IsChecked = s.Processes.GroupByExe;
        ProcessesShowAll.IsChecked = s.Processes.ShowAllUsers;
        ProcessesRefreshBox.Text = s.Processes.RefreshSeconds.ToString();
        FrontWindowOn.IsChecked = s.FrontWindow.Enabled;
        FrontWindowHomeRow.IsChecked = s.FrontWindow.HomeRow;
        WidthBox.Text = s.WindowWidth.ToString();
        PreviewOn.IsChecked = s.Preview.Enabled;
        PreviewClipboardOn.IsChecked = s.Preview.Clipboard;
        PreviewWrap.IsChecked = s.Preview.Wrap;
        PreviewTabCaptures.IsChecked = s.Preview.TabCaptures;
        PreviewWidthBox.Text = s.Preview.Width.ToString();
        ShowPreviewPosition(s.Preview.Position);
        HomeRecentBox.Text = s.Home.Recent.ToString();
        HomeOpenedBox.Text = s.Home.RecentlyOpened.ToString();
        HomeWindowsBox.Text = s.Home.OpenWindows.ToString();
        HomeSearchesBox.Text = s.Home.RecentSearches.ToString();
        RecentSearchesKeepBox.Text = s.Search.RecentSearchesKeep.ToString();
        ShowRecentSearches();
        HomeFavorites.IsChecked = s.Home.Favorites;
        HomeKeysTip.IsChecked = s.Home.KeysTip;
        DiscoveryButtons.IsChecked = s.Home.DiscoveryButtons;
        HomeHints.IsChecked = Hints.On(s.Home);
        HomeHintsReset.IsEnabled = s.Home.SeenHints.Count > 0;
        HiddenRecentText.Text = s.Home.HiddenRecent.Count == 0
            ? "None. Ctrl+Delete (Remove from Recent) on a home screen row takes it off; Windows' own list stays as it is."
            : $"{s.Home.HiddenRecent.Count} files and folders are left out of Recently opened.";
        HiddenRecentReset.IsEnabled = s.Home.HiddenRecent.Count > 0;
        HomePinsText.Text = s.Home.Pinned.Count == 0
            ? "None. Ctrl+K › Pin to Home on an app, file, folder, favorite, command or setting keeps it on top of the home screen."
            : "Pinned: " + string.Join(", ", s.Home.Pinned.Select(p => p.Title.Length > 0 ? p.Title : p.Key));
        HomePinsClear.IsEnabled = s.Home.Pinned.Count > 0;
        OpenWindowsFirst.IsChecked = s.Search.OpenWindowsFirst;
        LearnFromPicks.IsChecked = s.Search.LearnFromPicks;
        RankingDiagnostics.IsChecked = s.Search.RankingDiagnostics;
        DemoteBuildFolders.IsChecked = s.Search.DemoteBuildFolders;
        FeatureSuggestions.IsChecked = s.Search.FeatureSuggestions;
        CombineDuplicates.IsChecked = s.Search.CombineDuplicates;
        if (!BuildFoldersBox.IsKeyboardFocusWithin) BuildFoldersBox.Text = string.Join(", ", s.Search.BuildFolders);
        if (!ReviewLinksBox.IsKeyboardFocusWithin) ReviewLinksBox.Text = ReviewLink.Format(s.ReviewLinks);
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
            AppearanceStatus.Text = "Enter a colour as #rrggbb (or #rrggbbaa); empty uses GlazeWM's.";
            return;
        }
        // Empty follows GlazeWM again. Leaving GlazeWM's colour as shown keeps following it (no copy of it is saved).
        string color = FocusBorderSettings.ParseColor(text) is not { } argb ? ""
            : border.Color.Length == 0 && argb == border.Argb(App.GlazeBorderColor) ? ""
            : FocusBorderSettings.FormatColor(argb);
        if (color == border.Color) { ShowFocusBorderColor(border); return; }
        if (!_settings.Update(s => s.FocusBorder.Color = color)) AppearanceStatus.Text = NotSaved;
        else AppearanceStatus.Text = "";
        ShowFocusBorderColor(_settings.Current.FocusBorder);
    }

    private void FocusBorderColorReset_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.Current.FocusBorder.Color.Length > 0 && !_settings.Update(s => s.FocusBorder.Color = ""))
            AppearanceStatus.Text = NotSaved;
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
    private static readonly Dictionary<string, (int Min, int Max, Func<LauncherSettings, int> Get, Action<LauncherSettings, int> Set)> Numbers = WithSectionSizes(new()
    {
        ["width"] = (LauncherSettings.MinWindowWidth, LauncherSettings.MaxWindowWidth, s => s.WindowWidth, (s, v) => s.WindowWidth = v),
        ["preview.width"] = (PreviewSettings.MinWidth, PreviewSettings.MaxWidth, s => s.Preview.Width, (s, v) => s.Preview.Width = v),
        ["home.recent"] = (0, HomeSettings.MaxRows, s => s.Home.Recent, (s, v) => s.Home.Recent = v),
        ["search.fileMinLetters"] = (1, GlazeLauncher.SearchSettings.MaxFileMinLetters, s => s.Search.FileMinLetters, (s, v) => s.Search.FileMinLetters = v),
        ["home.recentlyOpened"] = (0, HomeSettings.MaxRows, s => s.Home.RecentlyOpened, (s, v) => s.Home.RecentlyOpened = v),
        ["home.openWindows"] = (0, HomeSettings.MaxOpenWindows, s => s.Home.OpenWindows, (s, v) => s.Home.OpenWindows = v),
        ["home.recentSearches"] = (0, HomeSettings.MaxRows, s => s.Home.RecentSearches, (s, v) => s.Home.RecentSearches = v),
        ["search.recentSearchesKeep"] = (1, SearchHistory.MaxKeep, s => s.Search.RecentSearchesKeep, (s, v) => s.Search.RecentSearchesKeep = v),
        ["clipboard.keepEntries"] = (0, ClipboardSettings.KeepEntriesLimit, s => s.Clipboard.KeepEntries, (s, v) => s.Clipboard.KeepEntries = v),
        ["focusBorder.width"] = (FocusBorderSettings.MinWidth, FocusBorderSettings.MaxWidth, s => s.FocusBorder.Width, (s, v) => s.FocusBorder.Width = v),
        ["focusBorder.cornerRadius"] = (0, FocusBorderSettings.MaxRadius, s => s.FocusBorder.CornerRadius, (s, v) => s.FocusBorder.CornerRadius = v),
        ["clipboard.keepDays"] = (0, ClipboardSettings.KeepDaysLimit, s => s.Clipboard.KeepDays, (s, v) => s.Clipboard.KeepDays = v),
        ["present.idleSeconds"] = (PresentModeSettings.MinIdleSeconds, PresentModeSettings.MaxIdleSeconds, s => s.PresentMode.IdleSeconds, (s, v) => s.PresentMode.IdleSeconds = v),
        ["present.maxLines"] = (PresentModeSettings.MinLines, PresentModeSettings.MaxLinesLimit, s => s.PresentMode.MaxLines, (s, v) => s.PresentMode.MaxLines = v),
        ["windowActions.restartTimeoutSeconds"] = (WindowActionSettings.MinTimeoutSeconds, WindowActionSettings.MaxTimeoutSeconds,
            s => s.WindowActions.RestartTimeoutSeconds, (s, v) => s.WindowActions.RestartTimeoutSeconds = v),
        ["processes.refreshSeconds"] = (0, ProcessSettings.MaxRefreshSeconds, s => s.Processes.RefreshSeconds, (s, v) => s.Processes.RefreshSeconds = v),
    });

    /// <summary>Each section's rows in All (<c>size.&lt;key&gt;</c>), from <see cref="Sections"/>.</summary>
    private static Dictionary<string, (int Min, int Max, Func<LauncherSettings, int> Get, Action<LauncherSettings, int> Set)> WithSectionSizes(
        Dictionary<string, (int Min, int Max, Func<LauncherSettings, int> Get, Action<LauncherSettings, int> Set)> numbers)
    {
        foreach (var section in Sections.All)
        {
            var size = SectionSizes.ByKind[section.Kind];
            numbers[Sections.SizeField(section)] = (0, section.MaxRows, s => size.Get(s.Search.SectionSizes), (s, v) => size.Set(s.Search.SectionSizes, v));
        }
        return numbers;
    }

    /// <summary>Saves a number field when it loses focus (or on Enter): clamped to its range, refused if not a number.</summary>
    private void Number_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { Tag: string key } box || !Numbers.TryGetValue(key, out var field)) return;
        var status = PageStatusFor(box);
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
        SaveToggle(SwitchToEnglish, (s, on) => s.SwitchToEnglish = on);

    private void EmacsKeys_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(EmacsKeys, (s, on) => s.Navigation.EmacsKeys = on);

    private void NumberedResults_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(NumberedResults, (s, on) => s.Navigation.NumberedResults = on);

    private void WordStartActionFilter_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(WordStartActionFilter, (s, on) => s.Navigation.WordStartActionFilter = on);

    private void ConsistentActions_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ConsistentActions, (s, on) => s.Actions.Consistent = on);

    private void AnnounceResults_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(AnnounceResults, (s, on) => s.Accessibility.AnnounceResults = on);

    private void ReduceMotion_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ReduceMotion, (s, on) => s.Accessibility.ReduceMotion = on);

    private void WindowRunAsAdmin_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(WindowRunAsAdmin, (s, on) => s.WindowActions.RunAsAdmin = on);

    private void WindowRecent_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(WindowRecent, (s, on) => s.WindowActions.RecentWindows = on);

    private void ProcessesGroup_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ProcessesGroup, (s, on) => s.Processes.GroupByExe = on);

    private void ProcessesShowAll_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ProcessesShowAll, (s, on) => s.Processes.ShowAllUsers = on);

    private void WindowRecentItems_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(WindowRecentItems, (s, on) => s.WindowActions.RecentItems = on);

    private void ProjectsOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(ProjectsOn, (s, on) => s.Projects.Enabled = on);

    private void FrontWindowOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FrontWindowOn, (s, on) => s.FrontWindow.Enabled = on);

    private void FrontWindowHomeRow_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FrontWindowHomeRow, (s, on) => s.FrontWindow.HomeRow = on);

    private void OpenFoldersInTab_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(OpenFoldersInTab, (s, on) => s.Folders.OpenIn = on ? FolderSettings.Tab : FolderSettings.Window);

    private void FocusBorderOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FocusBorderOn, (s, on) => s.FocusBorder.Enabled = on);

    private void OpenWindowsFirst_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(OpenWindowsFirst, (s, on) => s.Search.OpenWindowsFirst = on);

    private void LearnFromPicks_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(LearnFromPicks, (s, on) => s.Search.LearnFromPicks = on);

    private void RankingDiagnostics_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(RankingDiagnostics, (s, on) => s.Search.RankingDiagnostics = on);

    private void EraseRanking_Click(object sender, RoutedEventArgs e)
    {
        DisarmResetRanking();
        if (_usage is null || MessageBox.Show(this,
            "Erase local usage, Recent scores, learned searches, ranking pins and diagnostics? Home pins and aliases stay.",
            "Erase ranking history", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _usage.ClearHistory();
        ShowRankingStatus();
    }

    /// <summary>How many recent searches there are; Clear is on only when there are some.</summary>
    private void ShowRecentSearches()
    {
        int count = _searches?.Entries.Count ?? 0;
        RecentSearchesText.Text = _searches is null ? "" : count == 0 ? "No recent searches."
            : count == 1 ? "1 recent search." : $"{count:N0} recent searches.";
        RecentSearchesClear.IsEnabled = count > 0;
    }

    private void RecentSearchesClear_Click(object sender, RoutedEventArgs e)
    {
        if (_searches is null || _searches.Entries.Count == 0 || MessageBox.Show(this,
            "Clear every recent search (the ; list)? The learned order and ranking history stay.",
            "Clear recent searches", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _searches.Clear();
        ShowRecentSearches();
    }

    private void FeatureSuggestions_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(FeatureSuggestions, (s, on) => s.Search.FeatureSuggestions = on);

    private void DemoteBuildFolders_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(DemoteBuildFolders, (s, on) => s.Search.DemoteBuildFolders = on, BuildFoldersStatus, clearOnSave: true);

    private void CombineDuplicates_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(CombineDuplicates, (s, on) => s.Search.CombineDuplicates = on);

    private void BuildFolders_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) =>
        SaveBuildFolders(BuildFolderRule.Parse(BuildFoldersBox.Text));

    private void BuildFoldersDefault_Click(object sender, RoutedEventArgs e) => SaveBuildFolders([.. BuildFolderRule.Defaults]);

    /// <summary>Saves the folder names (an empty box ranks nothing lower) and shows them as saved.</summary>
    /// <summary>Review links (W6): the box's lines that are valid are saved; the others are named and left in the box.</summary>
    private void ReviewLinks_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        var problems = new List<string>();
        var links = ReviewLink.Parse(ReviewLinksBox.Text, problems);
        var missing = links.Where(l => !l.Folder.StartsWith(@"\\", StringComparison.Ordinal) && !Directory.Exists(l.Folder)).Select(l => l.Folder).ToList();
        bool same = ReviewLink.Format(links) == ReviewLink.Format(_settings.Current.ReviewLinks);
        bool saved = same || _settings.Update(s => s.ReviewLinks = links);
        if (problems.Count == 0) ReviewLinksBox.Text = ReviewLink.Format(links);
        ReviewLinksStatus.Text = !saved ? NotSaved
            : (links.Count == 0 ? "No review links." : $"{links.Count} review link{(links.Count == 1 ? "" : "s")}.")
              + (problems.Count > 0 ? " Not saved: " + string.Join("; ", problems.Take(3)) + "." : "")
              + (missing.Count > 0 ? $" Folder not found (yet): {string.Join(", ", missing.Take(2))}." : "");
    }

    private void SaveBuildFolders(List<string> names)
    {
        BuildFoldersBox.Text = string.Join(", ", names);
        if (names.SequenceEqual(_settings.Current.Search.BuildFolders, StringComparer.Ordinal)) return;
        BuildFoldersStatus.Text = _settings.Update(s => s.Search.BuildFolders = names)
            ? names.Count == 0 ? "Saved: no folder is ranked lower." : $"Saved: {names.Count} folder names."
            : NotSaved;
    }

    private System.Windows.Threading.DispatcherTimer? _resetRankingTimer;

    /// <summary>"Reset learned ordering": the first click arms the button, a second within 4 s resets learned choices and keeps manual pins.</summary>
    private void ResetRanking_Click(object sender, RoutedEventArgs e)
    {
        if (_usage is null) return;
        if (_resetRankingTimer is null)
        {
            if (_usage.LearnedCounts.Pairs == 0) { RankingStatus.Text = "Nothing learned yet."; return; }
            ResetRanking.Content = "Click again to reset";
            _resetRankingTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _resetRankingTimer.Tick += (_, _) => DisarmResetRanking();
            _resetRankingTimer.Start();
            return;
        }
        DisarmResetRanking();
        _usage.ResetLearned(preservePins: true);
        ShowRankingStatus();
    }

    private void DisarmResetRanking()
    {
        _resetRankingTimer?.Stop();
        _resetRankingTimer = null;
        ResetRanking.Content = "Reset learned ordering";
    }

    private void OldPins_Click(object sender, RoutedEventArgs e)
    {
        if (_usage is null || _usage.AmbiguousPins() is not { Length: > 0 } prefixes) return;
        var list = string.Join("\n", prefixes.Take(12).Select(p => p + "…"));
        if (prefixes.Length > 12) list += $"\n… and {prefixes.Length - 12} more";
        if (MessageBox.Show(this, $"Older versions saved only the start of these searches. Their pins no longer force first place. " +
            $"Pin the full search again to restore it.\n\n{list}\n\nRemove all {prefixes.Length} old pin records?",
            "Review older pins", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _usage.RetireAmbiguousPins();
        ShowRankingStatus();
    }

    private void ShowRankingStatus()
    {
        if (_usage is null) { RankingStatus.Text = ""; return; }
        OldPins.Visibility = _usage.AmbiguousPins().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_usage.SaveFailed) { RankingStatus.Text = "Ranking changes are unsaved. Check available disk space and permissions."; return; }
        var (pairs, pins) = _usage.LearnedCounts;
        RankingStatus.Text = pairs == 0 ? "Nothing learned for typed text yet."
            : $"Learned {pairs} text → result pairs" + (pins > 0 ? $", {pins} pinned." : ".");
    }

    private void HomeFavorites_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(HomeFavorites, (s, on) => s.Home.Favorites = on);

    private void WorkspaceOrderLeftToRight_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(WorkspaceOrderLeftToRight, (s, on) => s.WorkspaceOrder = on ? WorkspaceGroups.LeftToRightOrder : WorkspaceGroups.PrimaryFirst);

    private void ShellDefault_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string shell }) return;
        if (shell != _settings.Current.Shell.Default && !_settings.Update(s => s.Shell.Default = shell)) FilesStatus.Text = NotSaved;
        ShowShellDefault(_settings.Current.Shell.Default);
    }

    private void ShowShellDefault(string shell)
    {
        ShellAuto.IsChecked = shell == ShellSettings.Auto;
        ShellTerminal.IsChecked = shell == ShellSettings.Terminal;
        ShellPowerShell.IsChecked = shell == ShellSettings.PowerShell;
        ShellCmd.IsChecked = shell == ShellSettings.Cmd;
    }

    private void HomeHints_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(HomeHints, (s, on) => s.Home.Hints = on);

    private void HomeHintsReset_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.Update(s => { s.Home.SeenHints.Clear(); s.Home.HintDays.Clear(); })) HomeStatus.Text = NotSaved;
    }

    private void HomePinsClear_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.Update(s => s.Home.Pinned.Clear())) HomeStatus.Text = NotSaved;
    }

    private void HiddenRecentReset_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.Update(s => s.Home.HiddenRecent.Clear())) HomeStatus.Text = NotSaved;
    }

    private void DiscoveryButtons_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(DiscoveryButtons, (s, on) => s.Home.DiscoveryButtons = on);

    private void HomeKeysTip_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(HomeKeysTip, (s, on) => s.Home.KeysTip = on);

    private void PreviewOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewOn, (s, on) => s.Preview.Enabled = on);

    private void PreviewClipboardOn_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewClipboardOn, (s, on) => s.Preview.Clipboard = on);

    private void PreviewWrap_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewWrap, (s, on) => s.Preview.Wrap = on);

    private void PreviewTabCaptures_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(PreviewTabCaptures, (s, on) => s.Preview.TabCaptures = on);

    /// <summary>The position boxes work as one choice: the clicked one is the setting.</summary>
    private void PreviewPosition_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string position }) return;
        var current = _settings.Current.Preview.Position;
        if (position != current && !_settings.Update(s => s.Preview.Position = position)) WindowsStatus.Text = NotSaved;
        ShowPreviewPosition(_settings.Current.Preview.Position);
    }

    private void ShowPreviewPosition(string position)
    {
        foreach (var box in new[] { PreviewAuto, PreviewRight, PreviewLeft, PreviewBelow })
            box.IsChecked = (string)box.Tag == position;
    }
}
