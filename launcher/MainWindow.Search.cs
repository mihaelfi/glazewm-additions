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
        // Help searches the feature catalog; "#", "??" and the prefixes are just characters there.
        if (InHelp) { RenderHelp(); return; }
        // "#" typed first in All: the actions of the window that was in front (FrontWindow.cs).
        if (_scope == SearchScope.All && !InActionMode && !Browsing && _front is { Enabled: true }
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

    private Query CurrentQuery => Query.Parse(QueryBox.Text);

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
    private readonly TypingTrace _trace = new();

    /// <summary>Where <paramref name="item"/> was picked, for the learned order and the pick log: the query, the scope, its
    /// rank among the result rows and the typing trace. Null for rows that aren't search results (folder browsing, the
    /// window in front).</summary>
    private PickContext? PickFor(ResultItem item)
    {
        if (Browsing) return null;
        var rows = _rows;
        int index = rows.IndexOf(item);
        if (index < 0) return null;
        int rank = 1;
        for (int i = 0; i < index; i++)
            if (!rows[i].IsHeader && rows[i].ScopeLink is null && !rows[i].IsHint) rank++;
        var text = Query.Parse(InActionMode ? _savedQuery : QueryBox.Text).Text;
        var (topAt, changes) = _trace.For(text, item.Id);
        return new PickContext(text, _scope, rank, _search.LastCandidates, topAt, changes);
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
        // Keep a selection the user moved; the first row follows the new results. Right after the query changed, a
        // refresh (a provider answering late) keeps the selected row even when it's the first, so the row the user
        // sees selected is the one Enter runs; an automatic "Try *…" hint gives way to real results (SelectionTracker).
        var previous = Results.SelectedItem as ResultItem;
        // The top result doesn't jump while typing on or when late results come (TopHold).
        var hold = TopHold.For(keepSelection, keepSelection && _selection.Moved, _topId, _topText, query.Text, _topScope == _scope, _alternativeId);
        if (query.WorkspaceToken is not null) HintUsed(Hints.OnWorkspace);
        if (query.Text.StartsWith("??", StringComparison.Ordinal)) HintUsed(Hints.WebSearch);
        var items = _search.Search(query, _wm, _scope, hold);
        (_topId, _alternativeId, _topText, _topScope) = (_search.LastTopId, _search.LastAlternativeId, query.Text, _scope);
        if (query.Text.Length == 0) _trace.Reset();
        _trace.Add(query.Text, _topId);
        foreach (var item in items) LoadIcon(item);
        ApplyRowError(items);

        ShowRows(items);
        int chosen = _selection.Choose(items, previous, keepSelection);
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

        if (query.WorkspaceToken is { } token)
            ShowTarget("→ ws " + _wm.LabelFor(_wm.ResolveWorkspace(token)), TargetStyle.Target);
        else if (_glaze.IsConnected)
            ShowTarget("ws " + (_wm.FocusedWorkspace?.Label ?? "?"), TargetStyle.Current);
        else
            ShowTarget("GlazeWM offline", TargetStyle.Plain);
        UpdateFooter();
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
        try { return _search.ActionsFor(item, CurrentContext()); }
        catch (Exception e)
        {
            Log.Info($"actions for {item.Kind} failed ({e.GetType().Name})");
            return [];
        }
    }

    private ActionContext CurrentContext() =>
        new(_wm, CurrentQuery.WorkspaceToken is { } token ? _wm.ResolveWorkspace(token) : null) { Query = Browsing ? null : QueryBox.Text };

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
        ThisWindowButton.Visibility = on && _front is { Enabled: true } ? Visibility.Visible : Visibility.Collapsed;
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
        if (!InHelp && !InActionMode && _settings?.Current is { } current && _confirm.Armed is null && _rowError is null
            && Hints.For(current.Home, QueryBox.Text, Results.SelectedItem as ResultItem, _footerActions,
                current.Search.Providers.WebSearch) is { } hint)
            Footer.Text += "   " + hint;
    }

    /// <summary>A hint's feature was used: the hint retires for good (<c>home.seenHints</c>).</summary>
    private void HintUsed(string? id)
    {
        if (id is null || _settings is not { } settings || settings.Current.Home.SeenHints.Contains(id)) return;
        if (settings.Update(s => s.Home.SeenHints.Add(id))) Log.Info($"hints: '{id}' used, retired");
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
            Footer.Text = "↵ actions" + (actions[0].Id == "window.moveTo" ? "   Ctrl+1‒9 move to workspace" : "") + "   " + LauncherKeys.CloseHint;
            return;
        }
        if (item is null || actions.Count == 0)
        {
            var scopeName = _search.Info(_scope).Name.ToLowerInvariant();
            Footer.Text = (_scope, QueryBox.Text.Length) switch
            {
                (SearchScope.All, 0) => Scopes.HomeFooter(_available, _search.PluginScopes(), _front?.Enabled == true,
                    _settings?.Current.Search.Providers.WebSearch == true),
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
            else if (action.IsSubmenu && action.Hint is { } hint) parts.Add($"{hint} {action.Title}");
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
