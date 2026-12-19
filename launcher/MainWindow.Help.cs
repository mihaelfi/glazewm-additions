using System.Windows;
using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>
/// The launcher window: Help (F1, the Help button, the "help" command; roadmap D3). Help is a view over whatever was on
/// screen: it remembers the scope, the text and caret, the selected row, an open action list (with its submenus) and a
/// folder being browsed, and F1 or Esc puts all of it back. Its search box searches the feature catalog; Enter on a row
/// only prepares the feature (a scope with text, an action list at an action, a setting), never runs it.
/// </summary>
public partial class MainWindow
{
    /// <summary>What Help came over, to put back on F1 or Esc. Memory only; cleared when the launcher closes.</summary>
    private sealed record HelpFrame(SearchScope Scope, string Text, int Caret, ResultItem? Selected, ResultItem? ActionItem,
        List<ActionLevel>? Levels, string SavedQuery, string? BrowsePath);

    private HelpFrame? _help;
    private IReadOnlyList<FeatureDefinition> _helpFeatures = [];

    private bool InHelp => _help is not null;

    /// <summary>The launcher's settings window on one control (Help's route to a setting).</summary>
    public event Action<string?>? SettingRequested;
    internal Func<IReadOnlyList<PluginStatus>>? PluginStatuses { get; set; }
    internal Func<bool>? Presenting { get; set; }

    /// <summary>The "help" command, or the pipe: opens Help (showing the launcher if needed).</summary>
    internal void ShowHelp()
    {
        if (!IsVisible) ShowLauncher();
        if (!InHelp) EnterHelp();
    }

    /// <summary>F1 and the Help button: Help, or back to where it was opened.</summary>
    private void ToggleHelp()
    {
        if (InHelp) { Explain("Leave Help", new KeyChord(Key.F1, ModifierKeys.None)); LeaveHelp(restore: true); }
        else EnterHelp();
    }

    private FeatureContext HelpContext() => new(_available.ToHashSet(), !PrivateView && _front?.Enabled == true, _glaze.IsConnected,
        _settings?.Current.Search.Providers.WebSearch ?? true, _settings?.Current.WindowActions.RecentWindows ?? false,
        _settings?.Current.Projects.Enabled ?? false);

    /// <summary>The "How to…" row in All (roadmap S3): Help over the search, with the typed question in its box and that
    /// feature selected. Esc or F1 puts the search back as it was; nothing is prepared until Enter in Help.</summary>
    private void ShowOfferInHelp(string featureId)
    {
        var text = QueryBox.Text;
        Log.Info($"help offer: {featureId}");
        EnterHelp();
        SetQueryText(text);
        RenderHelp();
        if (_rows.IndexOf(HelpSearch.RowPrefix + featureId) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
            UpdateFooter();
        }
    }

    private void EnterHelp()
    {
        Explain("Open Help", new KeyChord(Key.F1, ModifierKeys.None));
        KeysTipUsed();
        HintUsed(Hints.Help);
        if (_armed is not null) _armed.IsArmed = false;
        _armed = null;
        _confirm.Cancel();
        var selected = InActionMode ? _actionItem : Results.SelectedItem as ResultItem;
        _help = new HelpFrame(_scope, QueryBox.Text, QueryBox.CaretIndex, selected, _actionItem,
            InActionMode ? [.. _levels] : null, _savedQuery, _browser.Path);
        // The action list and the folder stay as they were, only out of the way.
        _actionItem = null;
        _levels.Clear();
        _actionRows.Show([]);
        ActionList.Visibility = Visibility.Collapsed;
        if (_browser.Path is not null) _browser.Close();

        _helpFeatures = FeatureCatalog.For(PrivateView ? [] : _search.PluginScopes());
        SearchGlyph.Visibility = Visibility.Collapsed;
        Crumb.Visibility = Visibility.Visible;
        CrumbIcon.Source = null;
        CrumbGlyph.Text = "\uE897";
        CrumbText.Text = "Help";
        Placeholder.Text = "What do you want to do?";
        UpdateScopeStrip();
        SetQueryText("");
        RenderHelp();
    }

    private void RenderHelp()
    {
        if (_help is not { } frame) return;
        var rows = HelpSearch.Rows(_helpFeatures, HelpContext(), QueryBox.Text, frame.Selected?.Kind, PrivateView ? null : PluginStatuses,
            _settings?.Current, Presenting?.Invoke(), Presenter?.StateLabel);
        ShowRows(rows);
        int first = ResultItem.FirstSelectable(rows);
        if (first >= 0)
        {
            Results.SelectedIndex = first;
            Results.ScrollIntoView(rows[0]);
        }
        UpdateFooter();
    }

    /// <summary>The help row's feature, or null (the Keyboard shortcuts row, a header).</summary>
    private FeatureDefinition? SelectedFeature() => (Results.SelectedItem as ResultItem)?.HelpFeature;

    private void UpdateHelpFooter()
    {
        if (Results.SelectedItem is ResultItem { Id: HelpSearch.KeysRowId } keys)
        {
            keys.EnterHint = "↵ Show the keys";
            Footer.Text = "↵ show the keys   Esc back   F1 back";
            return;
        }
        if (SelectedFeature() is not { } feature)
        {
            Footer.Text = QueryBox.Text.Length > 0 ? "Nothing matches: try other words   Esc back" : "Esc back   F1 back";
            return;
        }
        var verb = HelpSearch.Verb(feature, feature.StateIn(HelpContext()).State);
        if (Results.SelectedItem is ResultItem row) ShowEnterHint(row, null);
        if (Results.SelectedItem is ResultItem shown) shown.EnterHint = "↵ " + verb;
        Footer.Text = $"↵ {verb.ToLowerInvariant()}   Esc back   F1 back";
    }

    /// <summary>F1 or Esc: back to exactly what Help came over. <paramref name="restore"/> false: a route takes over.</summary>
    private void LeaveHelp(bool restore)
    {
        if (_help is not { } frame) return;
        _help = null;
        Crumb.Visibility = Visibility.Collapsed;
        SearchGlyph.Visibility = Visibility.Visible;
        Placeholder.Text = PlaceholderText;
        if (!restore)
        {
            _scope = frame.Scope;
            UpdateScopeStrip();
            return;
        }

        _scope = frame.Scope;
        if (frame.BrowsePath is { } folder)
        {
            _browser.Open(folder);
            ShowBrowseChrome();
        }
        if (frame.ActionItem is { } owner && frame.Levels is { Count: > 0 } levels)
        {
            // The action list as it was (its submenus too), with its filter; Back from it goes where it went before.
            _actionItem = owner;
            _savedQuery = frame.SavedQuery;
            _levels.AddRange(levels);
            Results.Visibility = Visibility.Collapsed;
            ActionList.Visibility = Visibility.Visible;
            SearchGlyph.Visibility = Visibility.Collapsed;
            Crumb.Visibility = Visibility.Visible;
            CrumbIcon.Source = owner.Icon;
            CrumbGlyph.Text = owner.Icon is null ? owner.Glyph : "";
            Placeholder.Text = PlaceholderText;
            UpdateScopeStrip();
            SetQueryText(frame.Text);
            RenderActions();
            return;
        }
        UpdateScopeStrip();
        SetQueryText(frame.Text);
        QueryBox.CaretIndex = Math.Min(frame.Caret, QueryBox.Text.Length);
        Refresh(keepSelection: false);
        if (frame.Selected?.Id is { } id && _rows.IndexOf(id) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
            _selection.UserMoved();
            UpdateFooter();
        }
    }

    /// <summary>Enter on a help row: prepares the feature, never runs it.</summary>
    private void RunHelpRow()
    {
        if (_help is not { } frame) return;
        if (Results.SelectedItem is ResultItem { Id: HelpSearch.KeysRowId })
        {
            LeaveHelp(restore: false);
            SetScope(SearchScope.Keys, "");
            return;
        }
        if (SelectedFeature() is not { } feature) return;
        var (state, _) = feature.StateIn(HelpContext());
        Log.Info($"help: {feature.Id} ({state})");
        if (state == FeatureState.Disabled && feature.Route is not FeatureRoute.LauncherSetting) return;
        switch (feature.Route)
        {
            case FeatureRoute.Scope { Target: var scope, Text: var text }:
                if (!_available.Contains(scope)) return;
                LeaveHelp(restore: false);
                SetScope(scope, text);
                break;
            case FeatureRoute.FrontActions { ActionId: var actionId }:
                LeaveHelp(restore: false);
                OpenFrontActions(feature.Id == "window.free" ? "@free" : "", frame.Text);
                if (feature.Id != "window.free") SelectAction(actionId);
                break;
            case FeatureRoute.ResultActions { ActionId: var actionId }:
                // About the result that was selected when Help opened: its Ctrl+K list at that action.
                if (frame.Selected is null || frame.ActionItem is not null) return;
                LeaveHelp(restore: true);
                OpenActions();
                SelectAction(actionId);
                break;
            case FeatureRoute.LauncherSetting { Control: var control }:
                LeaveHelp(restore: true);
                Explain(PresentCaptions.Setting(control ?? ""));
                SettingRequested?.Invoke(control);
                break;
            case FeatureRoute.Keys { Filter: var filter }:
                LeaveHelp(restore: false);
                SetScope(SearchScope.Keys, filter);
                break;
            // Instructions: the steps are on the row; nothing to prepare in the launcher.
        }
    }

    /// <summary>Highlights the row of the action with this ID in the open list (it isn't run).</summary>
    private void SelectAction(string? actionId)
    {
        if (!InActionMode || string.IsNullOrEmpty(actionId)) return;
        var rows = ActionList.Items.OfType<ActionRow>().ToList();
        if (rows.FindIndex(r => r.Action.Id == actionId) is >= 0 and var index)
        {
            ActionList.SelectedIndex = index;
            ActionList.ScrollIntoView(ActionList.SelectedItem);
            UpdateFooter();
        }
    }

    /// <summary>Keys while Help is shown: move, Enter, Esc and F1; everything else types (or is ignored).</summary>
    private bool HandleHelpKey(Key key, ModifierKeys mods, KeyState state)
    {
        switch (LauncherKeys.Match(key, mods, state))
        {
            case KeyCommand.Escape or KeyCommand.Help: Explain("Leave Help"); LeaveHelp(restore: true); return true;
            case KeyCommand.Enter: RunHelpRow(); return true;
            case KeyCommand.SelectNext: Move(1, wrap: true); return true;
            case KeyCommand.SelectPrevious: Move(-1, wrap: true); return true;
            case KeyCommand.PageDown: Move(8); return true;
            case KeyCommand.PageUp: Move(-8); return true;
        }
        // Ctrl chords (Ctrl+K, Ctrl+Tab…) mean nothing here; plain keys go to the search box.
        return mods.HasFlag(ModifierKeys.Control) && key is not (Key.C or Key.V or Key.X or Key.A or Key.Z or Key.Left or Key.Right or Key.Back or Key.Delete);
    }
}
