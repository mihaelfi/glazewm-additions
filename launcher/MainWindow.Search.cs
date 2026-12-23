using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: running the search and rendering the results, the footer and the row icons.</summary>
public partial class MainWindow
{
    // ---- search ----------------------------------------------------------------

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = QueryBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_settingText) return;
        _openAfterSearch = null;
        // Help searches the feature catalog; "#", "??" and the prefixes are just characters there.
        if (InHelp) { RenderHelp(); return; }
        // "#" typed first in All: the actions of the window that was in front (FrontWindow.cs).
        if (_scope == SearchScope.All && !InActionMode && !Browsing && !PrivateView && _front is { Enabled: true }
            && QueryBox.Text.Length > 0 && QueryBox.Text[0] == FrontWindowSource.Prefix)
        {
            OpenFrontActions(QueryBox.Text[1..]);
            return;
        }
        // A prefix typed first in the All scope (. < ? >) picks that scope and becomes its chip; not the . of a pasted .\path.
        if (_scope == SearchScope.All && !InActionMode && !Browsing && QueryBox.Text.Length > 0
            && QueryBox.Text is not (['.', '\\' or '/', ..] or ['.', '.', '\\' or '/', ..])
            // A quoted path pasted whole ("C:\x\"): a path, not the clipboard prefix.
            && !(QueryBox.Text.Length > 3 && QueryBox.Text[0] == '"' && TypedPath.LooksLikePath(QueryBox.Text))
            && _search.ForPrefix(QueryBox.Text[0]) is { } prefixed && _available.Contains(prefixed))
        {
            SetScope(prefixed, QueryBox.Text[1..]);
            return;
        }
        // ".\" or "..\" typed in All: the . became the Apps chip, but it's a relative path (typed paths are in All).
        if (_scope == SearchScope.Apps && !InActionMode && !Browsing && _available.Contains(SearchScope.All)
            && QueryBox.Text is ['\\' or '/', ..] or ['.', '\\' or '/', ..])
        {
            SetScope(SearchScope.All, "." + QueryBox.Text);
            return;
        }
        if (InActionMode) RenderActions();
        else Refresh(keepSelection: false);
    }

    private bool SupportsWorkspacePicker => !InActionMode && AllowsFreeWorkspace;
    private bool AllowsFreeWorkspace => !PrivateView && !Browsing &&
        _scope is SearchScope.All or SearchScope.Apps or SearchScope.Windows or SearchScope.Tabs;

    private Query CurrentQuery => Query.Parse(QueryBox.Text, allowFree: SupportsWorkspacePicker);

    /// <summary>The "loose" chip next to the workspace chip: on while the query starts with <c>*</c>.</summary>
    private void UpdateLooseChip() =>
        LooseChip.Visibility = !InActionMode && !Browsing && CurrentQuery.Loose ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The "Try *…" row: puts <c>*</c> before the words and searches again.</summary>
    private void ApplyLoose()
    {
        SetQueryText(Query.WithLoose(QueryBox.Text));
        Refresh(keepSelection: false);
    }

    /// <summary>The footer's "* any order" hint: shown while two or more words are typed without <c>*</c>, where the loose
    /// search is offered (<see cref="SearchEngine.OffersLoose"/>).</summary>
    private string LooseHint => CurrentQuery is { Loose: false } q && new SearchTerms(q.Text).MultiWord && SearchEngine.OffersLoose(q, _scope)
        ? $"{Query.LoosePrefix} any order   " : "";

    /// <summary>Which row stays selected when the results are rebuilt, and whether the user moved the selection.</summary>
    private readonly SelectionTracker _selection = new();

    /// <summary>The latest search's top result, its text and scope (for <see cref="TopHold"/>), and the trace of top
    /// results while typing (for the pick log).</summary>
    private string? _topId;
    private string? _alternativeId;
    private string _topText = "";
    private SearchScope _topScope;
    private readonly RankingSession _rankingSession = new();

    /// <summary>Where <paramref name="item"/> was picked, for the learned order and the pick log: the query, the scope, its
    /// rank among the result rows and the typing trace. Null for rows that aren't search results (folder browsing, the
    /// window in front).</summary>
    private PickContext? PickFor(ResultItem item)
    {
        if (Browsing || item.WorkspaceChoice) return null;
        var rows = _rows;
        int index = rows.IndexOf(item);
        if (index < 0) return null;
        int rank = 1;
        for (int i = 0; i < index; i++)
            if (NumberedResults.IsPick(rows[i])) rank++;
        var box = InActionMode ? _savedQuery : QueryBox.Text;
        var text = Query.Parse(box, allowFree: AllowsFreeWorkspace).Text;
        return _rankingSession.Pick(text, _scope, item, rank, _search.LastCandidates) with { Box = box };
    }

    private void Refresh(bool keepSelection)
    {
        // Late results while Help is shown only update the caches; Help keeps its rows.
        if (InHelp) { RenderHelp(); return; }
        UpdateLooseChip();
        // The search box holds the action filter while the action list is open; the results wait.
        if (InActionMode) return;
        if (Browsing) { RenderBrowse(keepSelection); return; }

        UpdateScopeStrip();
        var query = CurrentQuery;
        string subject = "", filter = "";
        bool picker = SupportsWorkspacePicker && WorkspacePicker.TrySuffix(QueryBox.Text, out subject, out filter)
            && query.WorkspaceToken is null && !query.FreeWorkspace
            && (subject.Length > 0 || _scope == SearchScope.All);
        if (picker) query = Query.Parse(subject);
        // Keep a selection the user moved; the first row follows the new results. Right after the query changed, a
        // refresh (a provider answering late) keeps the selected row even when it's the first, so the row the user
        // sees selected is the one Enter runs; an automatic "Try *…" hint gives way to real results (SelectionTracker).
        var previous = Results.SelectedItem as ResultItem;
        // The top result doesn't jump while typing on or when late results come (TopHold).
        var hold = TopHold.For(keepSelection, keepSelection && _selection.Moved, _topId, _topText, query.Text, _topScope == _scope, _alternativeId);
        if (query.WorkspaceToken is not null) HintUsed(Hints.OnWorkspace);
        if (query.Text.StartsWith("??", StringComparison.Ordinal)) HintUsed(Hints.WebSearch);
        // In All prefer launching an app over moving a similarly named window, including partial names.
        // Explicit < and ^ keep the window or tab selected before the space and @.
        var searchScope = picker && _scope == SearchScope.All && subject.Length > 0 ? SearchScope.Apps : _scope;
        if (PrivateView || picker) _rankingSession.Reset();
        var items = PrivateView ? _search.PublicCommands(query, _wm) : picker && subject.Length == 0
            ? WorkspacePicker.Rows(_actions, _wm, null, filter) : _search.Search(query, _wm, searchScope, hold, picker ? null : _rankingSession);
        if (picker && subject.Length > 0)
        {
            var owner = items.FirstOrDefault(i => i.Id == (previous?.WorkspaceOwnerId ?? previous?.Id))
                ?? items.FirstOrDefault(i => !i.IsHeader && !i.NotDefault && i.ScopeLink is null && !i.IsHint);
            if (owner is not null)
            {
                try { items = WorkspacePicker.Rows(_actions, _wm, owner, filter); }
                catch (Exception e) { Log.Info($"workspace picker failed ({e.GetType().Name})"); items = []; }
            }
            else items = _search.Search(CurrentQuery, _wm, _scope);
        }
        (_topId, _alternativeId, _topText, _topScope) = (_search.LastTopId, _search.LastAlternativeId, query.Text, _scope);
        foreach (var item in items) LoadIcon(item);
        ApplyRowError(items);

        ShowRows(items);
        int chosen = _selection.Choose(items, previous, keepSelection);
        if (previous?.WorkspaceOwnerId is { } ownerId && !picker && (query.FreeWorkspace || query.WorkspaceToken is not null)
            && _rows.IndexOf(ownerId) is >= 0 and var restored)
        {
            chosen = restored;
            _selection.UserMoved();
        }
        if (chosen >= 0)
        {
            Results.SelectedIndex = chosen;
            // Near the top, the "Top hit" header (or the tip) shows too: the list goes to the top, without the layout
            // pass ScrollIntoView forces.
            if (Results.SelectedIndex <= 2) ScrollResultsToTop(items[0]);
            else Results.ScrollIntoView(Results.SelectedItem);
        }
        // A pending second Enter stays on the same result through late results; a new query or scope cancels it.
        if (keepSelection) _confirm.Carry(Results.SelectedItem as ResultItem);
        else _confirm.Cancel();

        if (PrivateView) ShowTarget("Private view", TargetStyle.Plain);
        else if (items.FirstOrDefault()?.WorkspaceChoice == true) ShowTarget("Workspace", TargetStyle.Target);
        else if (query.FreeWorkspace) ShowTarget("@free", TargetStyle.Target);
        else if (query.WorkspaceToken is { } token)
            ShowTarget("→ ws " + _wm.LabelFor(_wm.ResolveWorkspace(token)), TargetStyle.Target);
        else if (_glaze.IsConnected)
            ShowTarget("ws " + (_wm.FocusedWorkspace?.Label ?? "?"), TargetStyle.Current);
        else
            ShowTarget("GlazeWM offline", TargetStyle.Plain);
        UpdateFooter();
        if (_openAfterSearch is not null) OpenAfterSearch();
    }

    private enum TargetStyle { Plain, Current, Target }

    /// <summary>The result list's rows, bound once (<see cref="ResultRows"/>): updated in place, so the list keeps its row
    /// containers between keystrokes.</summary>
    private readonly ResultRows _rows = new();

    /// <summary>The Ctrl+K action list's rows, bound once and updated in place like <see cref="_rows"/>.</summary>
    private readonly InPlaceRows<ActionRow> _actionRows = new();

    /// <summary>Puts <paramref name="rows"/> in the result list. Running selection motion stops first, so a reused row
    /// never shows a fading fill that belonged to another result.</summary>
    private void ShowRows(IReadOnlyList<ResultItem> rows)
    {
        StopSelectionMotion();
        _rows.Show(rows);
        if (_numbered.Count > 0 || Keyboard.Modifiers == ModifierKeys.Control)
            ShowResultNumbers(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        Results.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private ScrollViewer? _resultsScroller;

    /// <summary>Scrolls the result list to its first row. The offset is set directly (applied in the next layout pass);
    /// <paramref name="first"/> is brought into view the old way only before the list has its scroll viewer.</summary>
    private void ScrollResultsToTop(ResultItem first)
    {
        _resultsScroller ??= FindScrollViewer(Results);
        if (_resultsScroller is null) Results.ScrollIntoView(first);
        else _resultsScroller.ScrollToVerticalOffset(0);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>The chip at the right of the search box: the current workspace, the "@N" target, or plain info
    /// (GlazeWM offline, the folder sort).</summary>
    private void ShowTarget(string text, TargetStyle style)
    {
        TargetText.Text = text;
        bool strong = style != TargetStyle.Plain;
        TargetChip.Background = (Brush)FindResource(strong ? "FocusFaceBrush" : "ChipBrush");
        TargetChip.BorderBrush = (Brush)FindResource(strong ? "AccentBrush" : "ChipEdgeBrush");
        TargetText.Foreground = (Brush)FindResource(style switch
        {
            TargetStyle.Target => "MatchBrush",
            TargetStyle.Current => "FocusTextBrush",
            _ => "MutedBrush",
        });
    }

    /// <summary>A result row's tooltip is about to open: it says why the result is where it is (<see cref="ResultItem.Why"/>),
    /// worked out now for the row's current result (rows are reused); no tooltip when there's nothing to say.</summary>
    private void ResultRow_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        // The category mark and profile badge have their own tooltips.
        if (e.OriginalSource is FrameworkElement { DataContext: ResultMark or BrowserProfileBadge }) return;
        if (sender is FrameworkElement row && !PrepareWhyTooltip(row)) e.Handled = true;
    }

    /// <summary>Sets <paramref name="row"/>'s tooltip to its result's <see cref="ResultItem.Why"/>; false when there is none.</summary>
    internal static bool PrepareWhyTooltip(FrameworkElement row)
    {
        string? why = null;
        try { why = (row.DataContext as ResultItem)?.Why; }
        catch (Exception ex) { Log.Error("ranking explanation", ex); }
        if (why is null) return false;
        row.ToolTip = why;
        return true;
    }

    private void LoadIcon(ResultItem item)
    {
        if (item.SourceIconPath is { } source && item.SourceIcon is null)
        {
            if (_icons.TryGet(source, out var badge)) item.SourceIcon = badge;
            else _icons.Request(source, img => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => item.SourceIcon = img));
        }
        bool preferredShown = false;
        if (item.PreferredIcon is { } preferred)
        {
            if (preferred.Cached() is { } known) { item.Icon = known; return; }
            preferred.Request(img => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                preferredShown = true;
                item.Icon = img;
            }));
        }
        if (item.IconPath is not { } path) return;
        if (_icons.TryGet(path, out var cached, item.IconFolderId)) { item.Icon = cached; return; }
        _icons.Request(path, img => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!preferredShown) item.Icon = img;
        }), item.IconFolderId);
    }

    /// <summary>The selected result's actions, built for the current query's "@N" target.</summary>
    private IReadOnlyList<ResultAction> SelectedActions(out ResultItem? item)
    {
        item = Results.SelectedItem as ResultItem;
        if (item is null) return [];
        try { return PrivateView ? item.Actions(CurrentContext()) : _search.ActionsFor(item, CurrentContext()); }
        catch (Exception e)
        {
            Log.Info($"actions for {item.Kind} failed ({e.GetType().Name})");
            return [];
        }
    }

    private ActionContext CurrentContext()
    {
        var query = CurrentQuery;
        return new(_wm, query.WorkspaceToken is { } token ? _wm.ResolveWorkspace(token) : null)
            { Query = Browsing ? null : QueryBox.Text, FreeWorkspace = query.FreeWorkspace };
    }

    private void UpdateFooter()
    {
        _footerActions = null;
        UpdateFooterText();
        UpdateDiscoveryButtons();
        QueueAnnouncement();
    }

    /// <summary>The selected result's actions the footer just built (null when it built none), for the Actions button.</summary>
    private IReadOnlyList<ResultAction>? _footerActions;

    private bool DiscoveryButtonsOn => _settings?.Current.Home.DiscoveryButtons ?? true;

    /// <summary>This window (#), Actions (Ctrl+K) and Help (F1) as buttons (roadmap D2, <c>home.discoveryButtons</c>).</summary>
    private void UpdateDiscoveryButtons()
    {
        bool on = DiscoveryButtonsOn;
        ThisWindowButton.Visibility = on && !PrivateView && _front is { Enabled: true } ? Visibility.Visible : Visibility.Collapsed;
        HelpButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ActionsButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        ActionsButtonText.Text = Scopes.ActionsButtonText(_footerActions, InActionMode);
        ActionsButton.IsEnabled = !InHelp && (InActionMode || _footerActions is { Count: > 0 });
    }

    private void UpdateFooterText()
    {
        UpdateFooterParts();
        if (_scope == SearchScope.Clipboard && !InHelp && !InActionMode && _confirm.Armed is null && _rowError is null
            && _settings?.Current.Clipboard.KeepAfterRestart == false)
            Footer.Text = "History clears on restart   " + Footer.Text;
        // Files: how the file results are sorted when not by relevance, and whether GlazeIndex's answer is incomplete.
        if (_scope == SearchScope.Files && !InActionMode && !Browsing && FileStatus?.Invoke(CurrentQuery.Text) is { } status)
            Footer.Text = status + "   " + Footer.Text;
        // One hint where there's room (the footer leaves out its last parts first), never over a confirmation or an error.
        if (!PrivateView && !InHelp && !InActionMode && _settings?.Current is { } current && _confirm.Armed is null && _rowError is null
            && Hints.For(current.Home, QueryBox.Text, Results.SelectedItem as ResultItem, _footerActions,
                current.Search.Providers.WebSearch, ResultNumbersOn && _rows.Count > 1, _scope is SearchScope.Windows or SearchScope.Tabs,
                belowTop: _selection.Moved && Results.SelectedIndex > ResultItem.FirstSelectable(_rows)) is { } hint)
        {
            // Put new shortcuts immediately after Enter, before the footer starts dropping optional parts.
            int split = Footer.Text.IndexOf("   ", StringComparison.Ordinal);
            Footer.Text = split > 0 && (hint.StartsWith("@free") || hint.StartsWith("Hold Ctrl"))
                ? Footer.Text.Insert(split, "   " + hint) : Footer.Text + "   " + hint;
        }
    }

    /// <summary>Save at most one date per hint per day. No search text is stored.</summary>
    private void HintUsed(string? id)
    {
        if (PrivateView || id is null || _settings is not { } settings) return;
        int day = Hints.Today;
        if (settings.Current.Home.HintDays.GetValueOrDefault(id) == day) return;
        settings.Update(s =>
        {
            if (!s.Home.SeenHints.Contains(id)) s.Home.SeenHints.Add(id);
            s.Home.HintDays[id] = day;
        });
    }

    /// <summary>The file index's note for a text (<see cref="FileSearchProvider.StatusFor"/>); set by the app.</summary>
    internal Func<string, string?>? FileStatus { get; set; }

    private void UpdateFooterParts()
    {
        if (InHelp) { UpdateHelpFooter(); return; }
        if (InActionMode) { UpdateActionFooter(); return; }
        if (Browsing) { UpdateBrowseFooter(); return; }

        if (Results.SelectedItem is ResultItem { LooseSuggestion: true } suggestion)
        {
            ShowEnterHint(suggestion, null);
            suggestion.EnterHint = "↵ Search loosely";
            Footer.Text = $"↵ search with * (any order)   {LauncherKeys.ScopeHint}   {LauncherKeys.CloseHint}";
            return;
        }
        if (Results.SelectedItem is ResultItem { FeatureOffer: not null } offer)
        {
            ShowEnterHint(offer, null);
            offer.EnterHint = "↵ Show in Help";
            Footer.Text = $"↵ show how in Help (nothing runs)   {LauncherKeys.ScopeHint}   {LauncherKeys.CloseHint}";
            return;
        }
        if (Results.SelectedItem is ResultItem { ScopeLink: not null } link)
        {
            ShowEnterHint(link, null);
            Footer.Text = $"↵ or → show all   {LauncherKeys.ScopeHint}   {LauncherKeys.CloseHint}";
            return;
        }
        var actions = SelectedActions(out var item);
        _footerActions = actions;
        if (item?.WorkspaceChoice == true && actions.FirstOrDefault() is { } choice)
        {
            ShowEnterHint(item, choice.IsInert ? null : choice);
            Footer.Text = choice.IsInert ? choice.Detail + "   ↑ ↓ choose workspace" :
                "↵ " + (choice.Shifted is null ? "switch" : "follow   Shift+↵ stay here") + "   ↑ ↓ choose workspace   @free next empty";
            return;
        }
        if (actions.FirstOrDefault() is { Id: "app.free" or "window.free" } free && item?.WorkspaceChoice != true)
        {
            if (free.IsInert)
            {
                ShowTarget("@free", TargetStyle.Plain);
                ShowEnterHint(item, null);
                Footer.Text = free.Detail + "   Ctrl+K for other actions";
                return;
            }
            ShowTarget($"@free → ws {free.UsageWorkspace}", TargetStyle.Target);
        }
        if (item is not null && ReferenceEquals(item, _confirm.Armed))
        {
            item.EnterHint = "";
            Footer.Text = "↵ again to confirm   any other key cancels";
            return;
        }
        ShowEnterHint(item, actions.Count > 0 ? actions[0] : null);
        if (item is { OpensActions: true } && actions.Count > 0)
        {
            item.EnterHint = "↵ Actions";
            Footer.Text = "↵ actions" + (actions[0].Id == "window.moveTo" ? ResultNumbersOn ? "   #@ choose workspace" : "   Ctrl+1‒9 move to workspace" : "") + "   " + LauncherKeys.CloseHint;
            return;
        }
        if (item is null || actions.Count == 0)
        {
            var scopeName = _search.Info(_scope).Name.ToLowerInvariant();
            Footer.Text = (_scope, QueryBox.Text.Length) switch
            {
                (SearchScope.All, 0) => Scopes.HomeFooter(_available, _search.PluginScopes(), _front?.Enabled == true,
                    _settings?.Current.Search.Providers.WebSearch == true),
                _ when CurrentQuery.FreeWorkspace => "No matching " + scopeName + " result   " + LauncherKeys.CloseHint,
                (SearchScope.All, _) when CurrentQuery.WorkspaceToken is { } ws =>
                    $"Nothing here opens on ws {_wm.LabelFor(_wm.ResolveWorkspace(ws) ?? ws)}: apps, windows, tabs, files, folders, favorites and settings pages can   {LauncherKeys.CloseHint}",
                (SearchScope.All, _) => $"No matches   {LooseHint}{LauncherKeys.CloseHint}",
                (_, 0) => Scopes.EmptyFooter(_scope),
                _ => $"No {scopeName} match   {LooseHint}{LauncherKeys.ScopeHint}   {LauncherKeys.CloseHint}",
            };
            return;
        }

        // The default, then the action list key, then everything reachable by a shortcut. A default that does nothing
        // (a launcher key in the cheat sheet) isn't offered on ↵.
        var parts = new List<string>();
        if (!actions[0].IsInert) parts.Add("↵ " + actions[0].Title);
        // With the Actions button shown, it says this (and counts them); the footer keeps its room for the keys.
        if (actions.Count > 1 && !DiscoveryButtonsOn) parts.Add(Scopes.ActionsHint(actions));
        foreach (var action in actions.Skip(1))
        {
            if (action.IsInert) continue; // e.g. "Run as administrator" on a Store app: listed in Ctrl+K with the reason
            if (action.Shortcut is { } chord) parts.Add($"{chord.Label} {action.Title}");
            else if (action.IsSubmenu && action.Hint is { } hint)
                parts.Add(ResultNumbersOn && hint == "Ctrl+1‒9" ? "@ choose workspace" : $"{hint} {action.Title}");
            else if (action.Children is { } children && !action.Flags.HasFlag(ActionFlags.NoShortcuts))
            {
                // A submenu without a summary hint (Open shell ›): list its own shortcuts.
                try
                {
                    foreach (var child in children())
                        if (!child.IsInert && child.Shortcut is { } inner) parts.Add($"{inner.Label} {child.Title}");
                }
                catch (Exception e) { Log.Info($"footer failed ({e.GetType().Name})"); }
            }
        }
        if (actions[0].Shifted is { } shifted) parts.Add(ActionKits.ShiftHint(shifted));
        if (item.BrowsePath is not null) parts.Insert(Math.Min(1, parts.Count), "→ browse");
        else if (item.CompletePath is not null) parts.Insert(Math.Min(1, parts.Count), "→ list it");
        else if (ImageRowSelected && QueryBox.Text.Length == 0) parts.Insert(Math.Min(1, parts.Count), LauncherKeys.Footer(LauncherKeys.ViewImage));
        // Not for the calculator's row: "* any order" means nothing to "12 * 7".
        if (LooseHint.Length > 0 && !CalculatorSearchProvider.IsRow(item)) parts.Add(LooseHint.TrimEnd());
        parts.Add(LauncherKeys.ScopeHint);
        Footer.Text = string.Join("   ", parts);
    }

    private ResultItem? _hinted;

    /// <summary>The selected row's glance hint: what Enter does there ("↵ Switch to ws 31"). Only the selected result
    /// carries one, from the actions the footer already built for it.</summary>
    private void ShowEnterHint(ResultItem? item, ResultAction? action)
    {
        if (_hinted is not null && !ReferenceEquals(_hinted, item)) _hinted.EnterHint = "";
        _hinted = item;
        if (item is not null) item.EnterHint = action is null || action.IsInert ? "" : "↵ " + (action.Glance ?? action.Title);
    }
}
