using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: folder browsing (→ on a folder).</summary>
public partial class MainWindow
{
    // ---- folder browsing --------------------------------------------------------

    private bool Browsing => _browser.Path is not null;
    private string _browseSavedQuery = "";
    private string? _browseSavedId;
    /// <summary>The row to select after the next render (the folder we just came up from).</summary>
    private string? _browseSelectId;
    /// <summary>The action list a "Search inside this folder" row came from (the <c>#</c> list): Esc goes back to it.</summary>
    private (ResultItem Item, string Filter, string SavedQuery, string? ReturnSelection, string? ActionId)? _browseFromActions;

    /// <summary>Enter on an action that browses a folder (<see cref="ResultAction.BrowseFolder"/>): browse it here, with the
    /// action list to come back to. Nothing runs; a folder that's gone says so and stays in the list.</summary>
    private void BrowseFromActions(ResultAction action, string folder)
    {
        if (_actionItem is not { } item) return;
        if (!Directory.Exists(folder))
        {
            Footer.Text = "That folder isn't there any more   " + LauncherKeys.BackHint;
            return;
        }
        var origin = (item, QueryBox.Text, _savedQuery, _returnSelection, action.Id);
        _returnSelection = null;
        CloseActions();
        OpenFolder(folder);
        _browseSavedQuery = origin.Item3;
        _browseSavedId = null;
        _browseFromActions = origin;
        Placeholder.Text = "Search inside this folder…";
    }

    /// <summary>Ctrl+F while browsing (or the crumb's ✕): the same text in Files, everywhere; the folder is dropped.</summary>
    private void WidenBrowse()
    {
        if (!Browsing) return;
        var text = QueryBox.Text;
        _browseFromActions = null;
        CloseBrowse(restore: false);
        SetScope(_available.Contains(SearchScope.Files) ? SearchScope.Files : SearchScope.All, text);
    }

    private void CrumbClear_Click(object sender, RoutedEventArgs e)
    {
        WidenBrowse();
        QueryBox.Focus();
    }

    /// <summary>→ on a folder: list its items in place of the results; the search box filters them.</summary>
    private void OpenFolder(string path)
    {
        if (!Browsing)
        {
            _browseSavedQuery = QueryBox.Text;
            _browseSavedId = (Results.SelectedItem as ResultItem)?.Id;
        }
        _browser.Open(path);
        _browseSelectId = null;
        SetQueryText("");
        ShowBrowseChrome();
        Refresh(keepSelection: false);
    }

    /// <summary>→ on a typed network folder: its path in the search box, which lists its items (browsing needs GlazeIndex,
    /// which doesn't index the network). The % scope's paths go back to All, where typed paths are.</summary>
    private void CompletePath(string path)
    {
        if (!Browsing && _scope is not (SearchScope.All or SearchScope.Files) && _available.Contains(SearchScope.All))
        {
            SetScope(SearchScope.All, path);
            return;
        }
        SetQueryText(path);
        Refresh(keepSelection: false);
    }

    /// <summary>← or Backspace with an empty filter: the parent folder, selecting the one we came from.</summary>
    private void BrowseUp()
    {
        if (_browser.Path is not { } path) return;
        var trimmed = path.TrimEnd('\\');
        // "D:" is the root: GetDirectoryName("D:\") is null, so there's nothing above it.
        if (Path.GetDirectoryName(trimmed.Length == 2 ? trimmed + "\\" : trimmed) is not { Length: > 0 } parent) return;
        _browser.Open(parent);
        _browseSelectId = FileSearchProvider.KeyPrefix + trimmed;
        SetQueryText("");
        ShowBrowseChrome();
        Refresh(keepSelection: false);
    }

    /// <summary>Leaves browsing; with <paramref name="restore"/>, back to the search and result it started from (or the
    /// action list it came from).</summary>
    private void CloseBrowse(bool restore)
    {
        if (!Browsing) return;
        _browser.Close();
        var origin = _browseFromActions;
        _browseFromActions = null;
        Crumb.Visibility = Visibility.Collapsed;
        CrumbClear.Visibility = Visibility.Collapsed;
        Crumb.ToolTip = null;
        SearchGlyph.Visibility = Visibility.Visible;
        Placeholder.Text = PlaceholderText;
        UpdateScopeStrip();
        if (!restore) return;
        if (origin is { } from)
        {
            _returnSelection = from.ReturnSelection;
            OpenActionsFor(from.Item, new ActionContext(_wm, null), from.SavedQuery, from.Filter);
            if (from.ActionId is { } actionId && ActionList.Items.OfType<ActionRow>().FirstOrDefault(r => r.Action.Id == actionId) is { } row)
            {
                ActionList.SelectedItem = row;
                ActionList.ScrollIntoView(row);
                UpdateFooter();
            }
            return;
        }
        SetQueryText(_browseSavedQuery);
        Refresh(keepSelection: false);
        if (_browseSavedId is { } id && Results.ItemsSource is List<ResultItem> items && items.FindIndex(i => i.Id == id) is >= 0 and var index)
        {
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
            UpdateFooter();
        }
    }

    private void ShowBrowseChrome()
    {
        if (_browser.Path is not { } path) return;
        SearchGlyph.Visibility = Visibility.Collapsed;
        Crumb.Visibility = Visibility.Visible;
        CrumbClear.Visibility = Visibility.Visible;
        Crumb.ToolTip = path;
        CrumbIcon.Source = null;
        CrumbGlyph.Text = "";
        CrumbText.Text = ShortPath(path);
        Placeholder.Text = _browseFromActions is null ? "Filter this folder…" : "Search inside this folder…";
        UpdateScopeStrip();
    }

    /// <summary>Keeps the end of a long path, which says where you are: <c>…\Mods\Detailed Tooltips-248</c>.</summary>
    private static string ShortPath(string path)
    {
        const int Max = 38; // what fits the crumb's 330 px
        if (path.Length <= Max) return path;
        var tail = path[^(Max - 1)..];
        int cut = tail.IndexOf('\\');
        return "…" + (cut >= 0 ? tail[cut..] : tail);
    }

    private void RenderBrowse(bool keepSelection)
    {
        var previousId = keepSelection ? (Results.SelectedItem as ResultItem)?.Id : null;
        var items = _browser.Items(QueryBox.Text);
        foreach (var item in items)
        {
            if (item.FixedTitleMatches is not null) item.Highlight("");
            LoadIcon(item);
        }

        StopSelectionMotion();
        Results.ItemsSource = items;
        Results.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count > 0)
        {
            var wanted = _browseSelectId ?? previousId;
            int index = wanted is null ? 0 : Math.Max(0, items.FindIndex(i => i.Id == wanted));
            if (_browseSelectId is not null && items.Any(i => i.Id == _browseSelectId)) _browseSelectId = null;
            Results.SelectedIndex = index;
            Results.ScrollIntoView(Results.SelectedItem);
        }
        ShowTarget(_browser.SortLabel, TargetStyle.Plain);
        UpdateFooter();
    }

    private void UpdateBrowseFooter()
    {
        var parts = new List<string>();
        var item = Results.SelectedItem as ResultItem;
        var actions = SelectedActions(out _);
        _footerActions = actions;
        ShowEnterHint(item, actions.Count > 0 ? actions[0] : null);
        if (actions.Count > 0) parts.Add("↵ " + actions[0].Title);
        if (item?.BrowsePath is not null) parts.Add("→ open here");
        else if (item?.CompletePath is not null) parts.Add("→ list it");
        if (QueryBox.Text.Length == 0) parts.Add("← up");
        parts.Add("Ctrl+S sort");
        parts.Add("Ctrl+Shift+S reverse");
        if (QueryBox.Text.Length > 0) parts.Add(LauncherKeys.Footer(LauncherKeys.BrowseWiden));
        if (actions.Count > 1 && !DiscoveryButtonsOn) parts.Add(LauncherKeys.ActionsHint);
        parts.Add(LauncherKeys.BackHint);
        Footer.Text = string.Join("   ", parts);
    }
}
