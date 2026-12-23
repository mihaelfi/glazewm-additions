using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: the action list (Ctrl+K): levels, filter, confirm and shortcuts.</summary>
public partial class MainWindow
{
    // ---- result actions ---------------------------------------------------------

    /// <summary>One level of the action list. A text-entry level (<paramref name="input"/>) builds its rows from the
    /// typed text instead of filtering a fixed list.</summary>
    private sealed class ActionLevel(string title, Func<IReadOnlyList<ResultAction>> source, ResultAction? input = null)
    {
        public string Title => title;
        public ResultAction? Input => input;
        public IReadOnlyList<ResultAction> Actions { get; private set; } = [];

        /// <summary>(Re)builds the list, e.g. after an action changed what it shows.</summary>
        public ActionLevel Load()
        {
            if (input is null) Actions = source();
            return this;
        }
    }

    private readonly List<ActionLevel> _levels = [];
    private ResultItem? _actionItem;
    private string _savedQuery = "";
    private ActionRow? _armed;
    /// <summary>The second-Enter confirmation on the result list (<see cref="_armed"/> is the action list's).</summary>
    private readonly ResultConfirmation _confirm = new();
    private bool _settingText;

    private bool InActionMode => _actionItem is not null;

    /// <summary>Replaces the results with the selected result's actions (Ctrl+K, or → at the end of the query).</summary>
    private void OpenActions()
    {
        if (InActionMode) return;
        _openAfterSearch = null;
        var actions = SelectedActions(out var item);
        if (item is null || actions.Count == 0) return;
        Explain("Open actions", new KeyChord(Key.K, ModifierKeys.Control));
        KeysTipUsed();
        // The search box becomes the filter, so the "@N" context is captured now for rebuilding the list.
        OpenActionsFor(item, CurrentContext(), QueryBox.Text, "");
    }

    /// <summary><c>#</c> typed first in All: the action list of the window that was in front, filtered by the rest of the
    /// text. Back (Esc, or ← with an empty filter) returns to All with an empty box.</summary>
    private void OpenFrontActions(string filter, string savedQuery = "")
    {
        if (PrivateView) return;
        Explain("This window actions", prefix: "#");
        var item = _front?.Item(_wm) ?? FrontWindowSource.NoneItem();
        LoadIcon(item);
        OpenActionsFor(item, new ActionContext(_wm, null), savedQuery, filter);
    }

    /// <summary>The selected result when a button opened another list (This window): Back selects it again.</summary>
    private string? _returnSelection;

    private void ThisWindowButton_Click(object sender, RoutedEventArgs e)
    {
        if (InActionMode) CloseActions();
        if (Browsing) CloseBrowse(restore: false);
        _returnSelection = (Results.SelectedItem as ResultItem)?.Id;
        OpenFrontActions("", QueryBox.Text);
        QueryBox.Focus();
    }

    private void ActionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (InActionMode) Back();
        else OpenActions();
        QueryBox.Focus();
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleHelp();
        QueryBox.Focus();
    }

    private void OpenActionsFor(ResultItem item, ActionContext context, string savedQuery, string filter)
    {
        _actionItem = item;
        _savedQuery = savedQuery;
        _levels.Clear();
        _levels.Add(new ActionLevel(item.Title, () => PrivateView ? item.Actions(context) : _search.ActionsFor(item, context)).Load());

        Results.Visibility = Visibility.Collapsed;
        ActionList.Visibility = Visibility.Visible;
        SearchGlyph.Visibility = Visibility.Collapsed;
        Crumb.Visibility = Visibility.Visible;
        CrumbClear.Visibility = Visibility.Collapsed;
        Crumb.ToolTip = null;
        CrumbIcon.Source = item.Icon;
        CrumbGlyph.Text = item.Icon is null ? item.Glyph : "";
        if (item.Icon is null && item.IconPath is not null)
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ResultItem.Icon) && ReferenceEquals(_actionItem, item))
                {
                    CrumbIcon.Source = item.Icon;
                    CrumbGlyph.Text = "";
                }
            };
        UpdateScopeStrip();
        SetQueryText(filter);
        RenderActions();
        // `#` opens another window's actions without moving the selection: the preview follows the list's window.
        QueuePreview();
    }

    /// <summary>The Explorer folder and selection of the window in front arrived: rebuild its open action list (keeping
    /// the filter), or the home row.</summary>
    private void OnFrontWindowRead()
    {
        if (!IsVisible) return;
        if (InActionMode && _actionItem?.Id.StartsWith("front:", StringComparison.Ordinal) == true)
        {
            try { foreach (var level in _levels) level.Load(); }
            catch (Exception e) { Log.Error("rebuilding the front window's actions", e); return; }
            int selected = ActionList.SelectedIndex;
            RenderActions();
            if (selected > 0 && selected < ActionList.Items.Count) ActionList.SelectedIndex = selected;
        }
        else if (!InActionMode && _front?.HomeRow == true && QueryBox.Text.Length == 0) Refresh(keepSelection: true);
    }

    private void OpenSubmenu(ResultAction submenu)
    {
        ActionLevel level;
        try
        {
            level = submenu.Input is not null
                ? new ActionLevel(submenu.Title, () => [], submenu)
                : new ActionLevel(submenu.Title, submenu.Children!).Load();
        }
        catch (Exception e) { Log.Info($"submenu failed ({e.GetType().Name})"); return; }
        _levels.Add(level);
        SetQueryText("");
        RenderActions();
    }

    /// <summary>One level up: from a submenu to the actions, from the actions to the results.</summary>
    private void Back()
    {
        if (_levels.Count > 1)
        {
            _levels.RemoveAt(_levels.Count - 1);
            SetQueryText("");
            RenderActions();
            return;
        }

        var selectedId = _returnSelection ?? _actionItem?.Id;
        _returnSelection = null;
        CloseActions();
        SetQueryText(_savedQuery);
        Refresh(keepSelection: false);
        if (selectedId is not null && _rows.IndexOf(selectedId) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            _selection.UserMoved();
            Results.ScrollIntoView(Results.SelectedItem);
            UpdateFooter();
        }
    }

    /// <summary>Leaves the action list without touching the search box (used when hiding).</summary>
    private void CloseActions()
    {
        if (!InActionMode) return;
        _actionItem = null;
        _levels.Clear();
        _armed = null;
        _actionRows.Show([]);
        ActionList.Visibility = Visibility.Collapsed;
        Results.Visibility = Results.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Crumb.Visibility = Visibility.Collapsed;
        SearchGlyph.Visibility = Visibility.Visible;
        Placeholder.Text = PlaceholderText;
        UpdateScopeStrip();
        if (Browsing) ShowBrowseChrome();
        QueuePreview();
    }

    private string PlaceholderText => Scopes.ShownPlaceholder(_search.Info(_scope));

    private void SetQueryText(string text)
    {
        _settingText = true;
        try
        {
            QueryBox.Text = text;
            QueryBox.CaretIndex = text.Length;
        }
        finally { _settingText = false; }
        Placeholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderActions()
    {
        _armed = null;
        var level = _levels[^1];
        var filter = QueryBox.Text.Trim().ToLowerInvariant();
        bool top = _levels.Count == 1;
        Placeholder.Text = level.Input is { } prompt ? prompt.InputPlaceholder ?? "Type…" : "Filter actions…";

        List<ActionRow> rows;
        if (level.Input is { } input)
        {
            IReadOnlyList<ResultAction> built;
            try { built = input.Input!(QueryBox.Text); }
            catch (Exception e)
            {
                Log.Info($"input failed ({e.GetType().Name})");
                built = [];
            }
            rows = built.Select((action, i) => new ActionRow(action, i == 0 && !action.IsInert, null)).ToList();
        }
        else if (top && WorkspacePicker.FilterActions(_actions, _wm, level.Actions,
            _actionItem?.Id.StartsWith("front:", StringComparison.Ordinal) == true, filter) is { } targets)
        {
            rows = targets.Select(a => new ActionRow(a, false, null)).ToList();
        }
        else if (filter.Length == 0)
        {
            rows = level.Actions.Select((action, i) => new ActionRow(action, top && i == 0, null)).ToList();
        }
        else
        {
            // This level's rows, plus the rows of its submenus ("admin" finds Open shell › Terminal as administrator).
            // Submenu rows must match at least as a substring, so loose subsequence matches don't flood the list.
            var candidates = new List<ActionFilter.Candidate>();
            for (int i = 0; i < level.Actions.Count; i++)
            {
                var action = level.Actions[i];
                candidates.Add(new(action, action.Title, i * 100, false));
                if (action.Input is not null || action.Children is not { } children) continue;
                IReadOnlyList<ResultAction> inner;
                try { inner = children(); }
                catch (Exception e) { Log.Info($"submenu failed ({e.GetType().Name})"); continue; }
                for (int j = 0; j < inner.Count; j++)
                {
                    var child = inner[j];
                    var title = child.Title.StartsWith(action.Title, StringComparison.OrdinalIgnoreCase)
                        ? child.Title : $"{action.Title} › {child.Title}";
                    candidates.Add(new(child, title, i * 100 + j + 1, true));
                }
            }
            rows = ActionFilter.Apply(candidates, filter, _settings?.Current.Navigation.WordStartActionFilter ?? true)
                .Select(h => new ActionRow(h.Candidate.Action, top && h.Candidate.Order == 0, Fuzzy.FindPositions(filter, h.Candidate.Title),
                    h.Candidate.Title))
                .ToList();
        }

        for (int i = 0; i < rows.Count && i < 10; i++) rows[i].Number = (i + 1) % 10;
        StopSelectionMotion();
        _actionRows.Show(rows);
        if (rows.Count > 0) ActionList.SelectedIndex = 0;
        CrumbText.Text = string.Join("  ›  ", _levels.Select(l => l.Title));
        UpdateFooter();
    }

    private void UpdateActionFooter()
    {
        bool input = _levels.Count > 0 && _levels[^1].Input is not null;
        if (ActionList.SelectedItem is not ActionRow row)
        {
            // ← goes back only with an empty box; one back hint either way.
            Footer.Text = (input ? "Type, then ↵   " : "No matching actions   ") + (QueryBox.Text.Length == 0 ? LauncherKeys.BothBackHint : LauncherKeys.BackHint);
            return;
        }
        if (row.Action.IsInert)
        {
            Footer.Text = LauncherKeys.BackHint;
            return;
        }
        if (row.IsArmed)
        {
            Footer.Text = "↵ again to confirm   any other key cancels";
            return;
        }
        if (row.Action.Flags.HasFlag(ActionFlags.Toggle))
        {
            Footer.Text = LauncherKeys.Footer(LauncherKeys.Checklist);
            return;
        }
        var parts = new List<string> { row.Action.IsSubmenu ? "↵ or → open" : "↵ run" };
        if (row.Action.Shifted is { } shifted) parts.Add("Shift+↵ " + shifted.Title);
        if (_levels.Count == 1 && QueryBox.Text.Length == 0 && WorkspacePicker.MoveMenu(_levels[0].Actions) is not null)
            parts.Insert(1, "@ workspaces   @free next empty");
        if (ActionList.Items.Count > 1) parts.Add(LauncherKeys.RowHint);
        // ← only goes back with an empty box; in a text-entry level it moves the caret otherwise.
        parts.Add(QueryBox.Text.Length == 0 ? LauncherKeys.BothBackHint : LauncherKeys.BackHint);
        Footer.Text = string.Join("   ", parts);
    }

    /// <summary>Runs an action: opens a submenu, arms a confirmation, or hides the launcher and runs it.
    /// <paramref name="confirmed"/>: the result list's second Enter already confirmed it.</summary>
    private async Task Execute(ResultItem item, ResultAction action, ActionRow? row, bool confirmed = false)
    {
        _openAfterSearch = null;
        if (action.IsInert) return;
        if (action.BrowseFolder is { } folder)
        {
            Explain("Browse folder");
            BrowseFromActions(action, folder);
            return;
        }
        if (action.IsSubmenu)
        {
            if (!InActionMode) return;
            Explain(PresentCaptions.Action(item, action), action.Shortcut);
            OpenSubmenu(action);
            return;
        }
        if (action.Flags.HasFlag(ActionFlags.Confirm) && !confirmed)
        {
            // Only from the list, and only on a second press of the same row.
            if (row is null) return;
            if (!ReferenceEquals(_armed, row))
            {
                if (_armed is not null) _armed.IsArmed = false;
                _armed = row;
                Explain("Press again to confirm");
                row.IsArmed = true;
                UpdateFooter();
                return;
            }
        }

        var wm = _wm;
        var where = PickFor(item);
        var hint = Hints.RetiredBy(action, viaShortcut: false);
        long invocation = 0;
        if (Presenter is { Active: true } && !item.Id.StartsWith("present:", StringComparison.Ordinal)
            && (item.Id != CommandSearchProvider.PresentCommand.UsageKey || action.Id == "present.configure"))
        {
            var title = PresentCaptions.Action(item, action);
            if (InActionMode && _trigger is { Vk: >= '0' and <= '9' } digit)
                title = $"Action {(digit.Vk == '0' ? 10 : digit.Vk - '0')} · {title}";
            invocation = Explain(title, action.Shortcut ?? new KeyChord(Key.Enter, ModifierKeys.None),
                waiting: action.Flags.HasFlag(ActionFlags.WaitForReply));
        }
        if (action.Flags.HasFlag(ActionFlags.WaitForReply))
        {
            bool success = await ExecuteWaiting(item, action, wm, where);
            if (success) HintUsed(hint);
            Presenter?.Complete(invocation, success);
            return;
        }
        if (action.Flags.HasFlag(ActionFlags.KeepOpen))
        {
            var result = await _actions.Run(item, action, wm, where);
            if (result == Actions.RunOutcome.Succeeded) HintUsed(hint);
            Presenter?.ReportFailure(invocation, result);
            if (IsVisible) AfterKeepOpen(action);
            return;
        }
        HideLauncher(restoreFocus: action.Flags.HasFlag(ActionFlags.RestoreFocus), "ran action");
        var outcome = await _actions.Run(item, action, wm, where);
        if (outcome == Actions.RunOutcome.Succeeded) HintUsed(hint);
        Presenter?.ReportFailure(invocation, outcome);
    }

    /// <summary>The launcher stays open while a plugin replies or a local action checks its target. Then it
    /// closes and runs <see cref="ResultAction.Then"/> (focus the plugin's window), or stays open; a failure is shown on
    /// the row for a few seconds. Closing the launcher meanwhile (Esc) stops waiting. The pick is recorded once it all
    /// worked: not for a failure, a wait the user closed, or a follow-up that failed.</summary>
    private async Task<bool> ExecuteWaiting(ResultItem item, ResultAction action, WmSnapshot wm, PickContext? where)
    {
        item.EnterHint = "working…";
        long version = _openVersion;
        var error = await _actions.RunWaiting(item, action, wm, where);
        bool same = IsVisible && version == _openVersion;
        if (error is not null)
        {
            if (same) ShowRowError(item.Id, error);
            return false;
        }
        if (action.Flags.HasFlag(ActionFlags.KeepOpen))
        {
            _actions.Commit(item, action, wm, where);
            if (same) AfterKeepOpen(action);
            return true;
        }
        if (!same) return false;
        HideLauncher(restoreFocus: action.Flags.HasFlag(ActionFlags.RestoreFocus), "ran action");
        if (action.Then is { } then)
        {
            var outcome = ActionOutcome.Begin();
            try { await then(); }
            catch (Exception e)
            {
                Log.Info($"after failed ({e.GetType().Name})");
                return false;
            }
            if (outcome.Failed || outcome.Declined) return false;
        }
        _actions.Commit(item, action, wm, where);
        return true;
    }

    private (string Id, string Text)? _rowError;
    private DispatcherTimer? _rowErrorTimer;

    /// <summary>Open again on a recent search: the result to run once the search shows it, and until when to wait for it
    /// (a provider answering late, file search). Typing, another action or closing the launcher cancels it.</summary>
    private (string Id, DateTime Until)? _openAfterSearch;
    private static readonly TimeSpan OpenAfterSearchWait = TimeSpan.FromSeconds(3);

    /// <summary>Runs <see cref="_openAfterSearch"/>'s result once it's among the rows: selects it and presses Enter on it.</summary>
    private void OpenAfterSearch()
    {
        if (_openAfterSearch is not { } pending || InActionMode || InHelp || Browsing) return;
        if (DateTime.UtcNow > pending.Until) { _openAfterSearch = null; return; }
        if (_rows.IndexOf(pending.Id) is not (>= 0 and var index)) return;
        _openAfterSearch = null;
        Results.SelectedIndex = index;
        _selection.UserMoved();
        Results.ScrollIntoView(Results.SelectedItem);
        Dispatcher.BeginInvoke(() => { if (IsVisible) HandleEnter(ModifierKeys.None); });
    }

    /// <summary>Shows a failed action's message on its result row, in the danger colour, for 4 s (from the action list,
    /// the results come back first).</summary>
    private void ShowRowError(string id, string text)
    {
        _rowError = (id, text);
        if (InActionMode)
        {
            CloseActions();
            SetQueryText(_savedQuery);
        }
        Refresh(keepSelection: true);
        if (_rows.IndexOf(id) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            _selection.UserMoved();
        }
        _rowErrorTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _rowErrorTimer.Stop();
        _rowErrorTimer.Tick -= ClearRowError;
        _rowErrorTimer.Tick += ClearRowError;
        _rowErrorTimer.Start();
    }

    private void ClearRowError(object? sender, EventArgs e)
    {
        _rowErrorTimer?.Stop();
        if (_rowError is not { } shown) return;
        _rowError = null;
        foreach (var item in _rows.Where(i => i.Id == shown.Id && i.ArmedTitle == shown.Text)) item.ArmedTitle = null;
        UpdateFooter();
    }

    /// <summary>Puts a pending row error back on the rebuilt rows.</summary>
    private void ApplyRowError(List<ResultItem> items)
    {
        if (_rowError is not { } shown) return;
        foreach (var item in items) if (item.Id == shown.Id) item.ArmedTitle = shown.Text;
    }

    /// <summary>After an action that keeps the launcher open: search its follow-up query (e.g. a new alias, to show
    /// it working), or rebuild the action list, whose rows may have changed (e.g. a removed alias).</summary>
    private void AfterKeepOpen(ResultAction action)
    {
        if (action.ThenQuery is { } query && action.ThenScope is { } scope)
        {
            // A recent search run again: its scope (All when that's not offered now), its text, maybe its result.
            CloseActions();
            SetScope(_available.Contains(scope) ? scope : SearchScope.All, query);
            _openAfterSearch = action.ThenOpen is { } id ? (id, DateTime.UtcNow + OpenAfterSearchWait) : null;
            OpenAfterSearch();
            return;
        }
        if (action.ThenQuery is { } then)
        {
            CloseActions();
            SetQueryText(then);
            Refresh(keepSelection: false);
            return;
        }
        if (!InActionMode) { Refresh(keepSelection: true); return; }

        if (action.Flags.HasFlag(ActionFlags.Toggle))
        {
            // A checklist row: same filter, same row.
            int row = ActionList.SelectedIndex;
            try { foreach (var level in _levels) level.Load(); }
            catch (Exception e) { Log.Error("rebuilding the checklist", e); }
            RenderActions();
            if (row > 0 && row < ActionList.Items.Count)
            {
                ActionList.SelectedIndex = row;
                ActionList.ScrollIntoView(ActionList.SelectedItem);
                UpdateFooter();
            }
            return;
        }

        try { foreach (var level in _levels) level.Load(); }
        catch (Exception e) { Log.Error("rebuilding the action list", e); }
        // A submenu that's now empty (its last alias removed) closes.
        while (_levels.Count > 1 && _levels[^1].Input is null && _levels[^1].Actions.Count == 0) _levels.RemoveAt(_levels.Count - 1);
        SetQueryText("");
        RenderActions();
    }

    /// <summary>Enter on the result list or the action list: a matching shortcut (Ctrl+↵, …) or the default (in the
    /// list, the highlighted row); Shift picks the "stay" variant.</summary>
    private void HandleEnter(ModifierKeys modifiers)
    {
        if (InHelp) { RunHelpRow(); return; }
        if (InActionMode)
        {
            if (ActionList.SelectedItem is not ActionRow row || _actionItem is not { } owner) return;
            var action = ResultAction.ForEnterInList(_levels[^1].Actions, row.Action, modifiers);
            if (ReferenceEquals(action, row.Action) || ReferenceEquals(action, row.Action.Shifted)) { _ = Execute(owner, action, row); return; }
            // A chord's action: highlight its row when it's shown, then run it as Ctrl+W would.
            var shown = ActionList.Items.OfType<ActionRow>().FirstOrDefault(r => ReferenceEquals(r.Action, action) || ReferenceEquals(r.Action.Shifted, action));
            if (shown is not null)
            {
                ActionList.SelectedItem = shown;
                ActionList.ScrollIntoView(shown);
            }
            _ = Execute(owner, action, shown);
            return;
        }

        if (Results.SelectedItem is ResultItem { ScopeLink: { } link }) { SetScope(link); return; }
        if (Results.SelectedItem is ResultItem { LooseSuggestion: true }) { ApplyLoose(); return; }
        if (Results.SelectedItem is ResultItem { FeatureOffer: { } feature }) { ShowOfferInHelp(feature); return; }
        // A row whose Enter opens its actions still runs what a shortcut armed on it (Ctrl+Delete on a process).
        if (Results.SelectedItem is ResultItem { OpensActions: true } opener && modifiers == ModifierKeys.None
            && !ReferenceEquals(opener, _confirm.Armed)) { OpenActions(); return; }
        var actions = SelectedActions(out var item);
        if (item is null || actions.Count == 0) return;
        // An expiring reservation can change the next free slot between the preview and Enter.
        if (actions[0].Id is "app.free" or "window.free" && _footerActions?.FirstOrDefault() is { Id: "app.free" or "window.free" } shownFree
            && shownFree.UsageWorkspace != actions[0].UsageWorkspace)
        {
            ShowRowError(item.Id, "Free workspace changed. Check the new destination.");
            return;
        }
        var chord = KeyChord.From(Key.Enter, modifiers);
        var chosen = chord.Modifiers == ModifierKeys.None ? null : ResultAction.Find(actions, chord, allowConfirm: false);
        chosen ??= chord.Modifiers.HasFlag(ModifierKeys.Shift) && actions[0].Shifted is { } stay ? stay : actions[0];
        // A shortcut (Ctrl+Delete) armed another action on this row: the second Enter runs that one.
        chosen = _confirm.For(item, actions, chosen);
        // An action that needs confirming: the first Enter arms the row, the second runs it.
        if (chosen.IsInert) return;
        if (!_confirm.Press(item, chosen)) { Explain("Press again to confirm"); UpdateFooter(); return; }
        _ = Execute(item, chosen, null, confirmed: true);
    }

    /// <summary>A Ctrl chord: runs the matching action of the selected result (or of the open list).</summary>
    private bool TryShortcut(Key key, ModifierKeys modifiers)
    {
        var chord = KeyChord.From(key, modifiers);
        if (!chord.Modifiers.HasFlag(ModifierKeys.Control)) return false;

        ResultItem? item;
        IReadOnlyList<ResultAction> actions;
        if (InActionMode) { item = _actionItem; actions = _levels[^1].Actions; }
        else actions = SelectedActions(out item);
        if (item is null) return false;
        if (ResultAction.Find(actions, chord, allowConfirm: false) is not { } action)
        {
            // On the result list a shortcut of an action that needs confirming (End process, Ctrl+Delete) only arms it.
            if (InActionMode || ResultAction.Find(actions, chord, allowConfirm: true) is not { IsInert: false } risky
                || !risky.Flags.HasFlag(ActionFlags.Confirm)) return false;
            if (!_confirm.Press(item, risky)) Explain("Press again to confirm");
            UpdateFooter();
            return true;
        }
        if (chord == Chords.Copy) HintUsed(Hints.Copy);
        _ = Execute(item, action, null);
        return true;
    }
}

/// <summary>One row of the action list.</summary>
internal sealed class ActionRow(ResultAction action, bool isDefault, int[]? matches, string? title = null) : INotifyPropertyChanged
{
    private bool _armed;

    public ResultAction Action => action;

    /// <summary>Ctrl+N runs this row (1‒9, then 0 for the tenth); null past the tenth.</summary>
    public int? Number { get; set; }
    public string NumberLabel => Number?.ToString() ?? "";
    public Visibility NumberVisibility => Number is null ? Visibility.Collapsed : Visibility.Visible;
    public string Glyph => action.Glyph;
    public string Detail => action.Detail ?? "";
    public Visibility DetailVisibility => Detail.Length > 0 && !IsArmed ? Visibility.Visible : Visibility.Collapsed;
    public bool IsDestructive => action.Flags.HasFlag(ActionFlags.Destructive);
    public bool IsInert => action.IsInert;

    public string ShortcutLabel => action.IsSubmenu
        ? (action.Hint is { } hint ? (hint == "Ctrl+1‒9" ? "@" : hint) + "  ›" : "›")
        : action.IsInert ? ""
        // Ctrl+digit labels are left out: in this list Ctrl+N runs row N, shown by the number on the left.
        : Join(action.Shortcut is { } chord && !IsCtrlDigit(chord) ? chord.Label : null, action.AlsoShortcut?.Label)
            ?? action.Hint ?? (isDefault ? "↵" : "");

    private static string? Join(string? first, string? second) =>
        first is null ? second : second is null ? first : first + "   " + second;

    private static bool IsCtrlDigit(KeyChord chord) =>
        chord.Key is >= Key.D0 and <= Key.D9 && chord.Modifiers == ModifierKeys.Control;
    public Visibility ShortcutVisibility => ShortcutLabel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public HighlightedText TitleText => IsArmed
        ? new(ConfirmText.For(action), null)
        : new(title ?? action.Title, matches);

    /// <summary>What a screen reader reads for this row (<see cref="Spoken.Action"/>).</summary>
    public string AccessibleName => Spoken.Action(TitleText.Text, IsArmed ? "" : Detail,
        action.IsSubmenu ? action.Hint == "Ctrl+1‒9" ? "@" : action.Hint ?? "" : ShortcutLabel, action.IsSubmenu, IsInert);

    public bool IsArmed
    {
        get => _armed;
        set
        {
            _armed = value;
            PropertyChanged?.Invoke(this, new(nameof(IsArmed)));
            PropertyChanged?.Invoke(this, new(nameof(TitleText)));
            PropertyChanged?.Invoke(this, new(nameof(DetailVisibility)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
