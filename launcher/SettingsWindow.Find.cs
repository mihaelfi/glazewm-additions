using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>
/// The search box above the page list (Ctrl+F): finds any setting by its name, its section, other words for it
/// (<see cref="SettingsIndex"/>) or its description, and lists the hits grouped by page in place of the page. Enter or a
/// click opens the setting's page, scrolls to it, focuses it and marks it for a moment. Esc clears the box.
/// </summary>
public partial class SettingsWindow
{
    /// <summary>A setting the search can jump to: its entry, its control, and its section's header.</summary>
    private sealed record Findable(SettingEntry Entry, FrameworkElement Target, FrameworkElement? Header);

    private static readonly TimeSpan MarkTime = TimeSpan.FromSeconds(2.5);

    /// <summary>Built at the first search; again after the plugin rows change.</summary>
    private List<Findable>? _findables;
    /// <summary>A jump is selecting a page: keep the search's page change from clearing or scrolling.</summary>
    private bool _jumping;
    private (AdornerLayer Layer, Adorner Mark)? _mark;
    private DispatcherTimer? _markTimer;

    private bool Searching => SearchBox.Text.Trim().Length > 0;

    private void ClearSearch()
    {
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Searching)
        {
            ShowResults(SearchBox.Text);
            PageScroll.ScrollToTop();
        }
        else
        {
            ResultList.Items.Clear();
            SettingsSearchStatus.Text = "";
        }
        ShowSelectedPage();
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!Searching) return;
        if (e.Key == Key.Down && Hits().FirstOrDefault() is { } first)
        {
            var item = ResultList.SelectedItem as ListBoxItem ?? first;
            ResultList.SelectedItem = item;
            item.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if ((ResultList.SelectedItem as ListBoxItem ?? Hits().FirstOrDefault()) is { } item) Jump(item);
            e.Handled = true;
        }
    }

    private void ResultList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not ListBoxItem item) return;
        if (e.Key is Key.Enter or Key.Space)
        {
            Jump(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && item == Hits().FirstOrDefault())
        {
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private IEnumerable<ListBoxItem> Hits() => ResultList.Items.OfType<ListBoxItem>().Where(i => i.Tag is Findable);

    /// <summary>Lists what matches, a heading per page, the first hit selected (Enter in the box opens it).</summary>
    private void ShowResults(string query)
    {
        var findables = _findables ??= BuildFindables();
        var byEntry = findables.ToDictionary(f => f.Entry);
        var hits = SettingsSearch.Find(findables.Select(f => f.Entry), query, _plugins is null ? null : _plugins.Statuses);
        ResultList.Items.Clear();
        string? page = null;
        foreach (var hit in hits)
        {
            if (hit.Entry.Page != page)
            {
                page = hit.Entry.Page;
                ResultList.Items.Add(Heading(PageTitle(page), first: ResultList.Items.Count == 0));
            }
            ResultList.Items.Add(HitRow(hit, byEntry[hit.Entry]));
        }
        int pages = hits.Select(h => h.Entry.Page).Distinct().Count();
        SettingsSearchStatus.Text = hits.Count == 0
            ? $"No settings match “{query.Trim()}”. Try another word, such as what the setting does."
            : $"{(hits.Count == 1 ? "1 setting" : $"{hits.Count} settings")} on {(pages == 1 ? PageTitle(page!) : $"{pages} pages")}. "
              + "Enter opens the first; ↓ moves to the list.";
        ResultList.SelectedItem = Hits().FirstOrDefault();
    }

    private static string PageTitle(string key) => SettingsPageList.All.FirstOrDefault(p => p.Key == key)?.Title ?? key;

    private ListBoxItem Heading(string title, bool first)
    {
        var item = new ListBoxItem
        {
            Content = new TextBlock
            {
                Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentBrush"), Margin = new Thickness(-8, first ? 0 : 10, 0, 0),
            },
            Focusable = false, IsHitTestVisible = false,
        };
        AutomationProperties.SetName(item, title);
        AutomationProperties.SetHeadingLevel(item, AutomationHeadingLevel.Level2);
        return item;
    }

    private ListBoxItem HitRow(SettingHit hit, Findable target)
    {
        var lines = new StackPanel();
        lines.Children.Add(Highlighted(hit.Entry.Title, hit.TitleMatch, 14, null));
        if (hit.Subtitle.Length > 0)
            lines.Children.Add(Highlighted(hit.Subtitle, hit.SubtitleMatch, 12, (Brush)FindResource("MutedBrush")));
        var item = new ListBoxItem { Content = lines, Tag = target };
        AutomationProperties.SetName(item, $"{hit.Entry.Title}, {PageTitle(hit.Entry.Page)}"
            + (hit.Entry.Section.Length > 0 ? $", {hit.Entry.Section}" : ""));
        if (hit.Subtitle.Length > 0) AutomationProperties.SetHelpText(item, hit.Subtitle);
        item.PreviewMouseLeftButtonUp += (_, e) =>
        {
            Jump(item);
            e.Handled = true;
        };
        return item;
    }

    /// <summary>One line with the matched letters in the match colour, like the launcher's results.</summary>
    private TextBlock Highlighted(string text, int[] positions, double size, Brush? foreground)
    {
        var block = new TextBlock { FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        if (foreground is not null) block.Foreground = foreground;
        var match = (Brush)FindResource("MatchBrush");
        int at = 0, p = 0;
        while (at < text.Length)
        {
            bool hit = p < positions.Length && positions[p] == at;
            int end = at;
            if (hit)
                while (p < positions.Length && positions[p] == end) { p++; end++; }
            else
                end = p < positions.Length ? Math.Min(positions[p], text.Length) : text.Length;
            if (end <= at) { p++; continue; } // a stray position past the text
            var run = new Run(text[at..end]);
            if (hit) { run.Foreground = match; run.FontWeight = FontWeights.SemiBold; }
            block.Inlines.Add(run);
            at = end;
        }
        return block;
    }

    /// <summary>Shows a setting by its control name (the launcher's Help): its page, scrolled to, focused and marked.</summary>
    public void ShowSetting(string control)
    {
        _pageRequested = true;
        _findables ??= BuildFindables();
        if (_findables.FirstOrDefault(f => f.Entry.Id == control) is not { } found)
        {
            // A plugin can disconnect between the search and Enter.
            ShowPage(control.StartsWith("plugin:", StringComparison.Ordinal) ? "plugins" : control);
            return;
        }
        Jump(new ListBoxItem { Tag = found });
    }

    /// <summary>Opens the hit's page, scrolls to the setting, focuses it and marks it.</summary>
    private void Jump(ListBoxItem item)
    {
        if (item.Tag is not Findable found) return;
        // The statistics link opens the whole report. Refresh is only its focusable anchor.
        if (found.Target == RefreshStatistics) { ShowPage("statistics"); PageScroll.ScrollToTop(); return; }
        Log.Info($"settings: search opened {found.Entry.Page} › {found.Entry.Id}");
        _jumping = true;
        try { SelectPage(found.Entry.Page); }
        finally { _jumping = false; }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var shown = found.Target.IsVisible ? found.Target : found.Header ?? found.Target;
            Focus(found.Target.IsVisible ? found.Target : null, shown);
            // F1 links to learning for reset and erase questions too. Reveal the whole group
            // when it fits, keeping the requested control in view on smaller screens.
            var reveal = LearningControls.IsAncestorOf(shown) && LearningControls.ActualHeight <= PageScroll.ViewportHeight
                ? LearningControls : shown;
            reveal.BringIntoView();
            Mark(shown);
        });
    }

    /// <summary>Focuses the setting's control (a panel: its first control); when it can't take the focus (hidden, or
    /// off until something is selected), the first control after <paramref name="shown"/>.</summary>
    private void Focus(FrameworkElement? target, FrameworkElement shown)
    {
        if (target is not null && FirstFocusable(target) is { } control && control.Focus()) return;
        if (LogicalTreeHelper.GetParent(shown) is Panel panel)
            foreach (var next in panel.Children.OfType<FrameworkElement>().SkipWhile(c => c != shown).Skip(1))
                if (FirstFocusable(next) is { } after && after.Focus()) return;
    }

    private static Control? FirstFocusable(DependencyObject element)
    {
        if (element is Control { Focusable: true, IsEnabled: true, IsVisible: true } control) return control;
        int count = VisualTreeHelper.GetChildrenCount(element);
        for (int i = 0; i < count; i++)
            if (FirstFocusable(VisualTreeHelper.GetChild(element, i)) is { } found) return found;
        return null;
    }

    /// <summary>A band across the page behind the setting for a moment, so the eye finds it.</summary>
    private void Mark(FrameworkElement element)
    {
        Unmark();
        var page = _pagePanels.Values.Select(p => p.Panel).FirstOrDefault(p => p.IsVisible && p.IsAncestorOf(element));
        if (page is null || AdornerLayer.GetAdornerLayer(page) is not { } layer) return;
        var mark = new SettingMark(page, element, (Brush)FindResource("AccentBrush"));
        layer.Add(mark);
        _mark = (layer, mark);
        _markTimer ??= new DispatcherTimer { Interval = MarkTime };
        _markTimer.Tick -= MarkTimer_Tick;
        _markTimer.Tick += MarkTimer_Tick;
        _markTimer.Stop();
        _markTimer.Start();
    }

    private void MarkTimer_Tick(object? sender, EventArgs e) => Unmark();

    private void Unmark()
    {
        _markTimer?.Stop();
        if (_mark is { } mark) mark.Layer.Remove(mark.Mark);
        _mark = null;
    }

    /// <summary>Every setting in <see cref="SettingsIndex"/> that's on a page, with its section, name and description as
    /// the window shows them (names from <see cref="AccessibleNames"/>), plus the provider and plugin rows.</summary>
    private List<Findable> BuildFindables()
    {
        var list = new List<Findable>();
        var sectionStyle = (Style)FindResource("Section");
        foreach (var setting in SettingsIndex.All)
        {
            if (FindName(setting.Control) is not FrameworkElement element || PageOf(element) is not { } page)
            {
                Log.Info($"settings: search index has {setting.Control}, which isn't on a page");
                continue;
            }
            var (header, section, note) = SectionOf(element, _pagePanels[page.Key].Panel, sectionStyle);
            var name = AutomationProperties.GetName(element);
            if (string.IsNullOrEmpty(name) && element is ContentControl { Content: string content }) name = Spoken.ShortName(content);
            var title = setting.Title ?? (string.IsNullOrEmpty(name) ? section : name);
            var detail = AutomationProperties.GetHelpText(element);
            if (string.IsNullOrEmpty(detail)) detail = element is ContentControl { Content: string text } && text != title ? text : note;
            list.Add(new Findable(new SettingEntry(setting.Control, page.Key, section, title, detail ?? "", setting.Keywords,
                setting.ExactNames), element, header));
        }
        foreach (var (key, title, detail) in SettingsIndex.ProviderRows)
        {
            if (!_providerBoxes.TryGetValue(key, out var box)) continue;
            list.Add(new Findable(new SettingEntry($"provider:{key}", "search", "Providers", title, detail,
                "provider source search switch on off rows in all prefix"), box, null));
        }
        foreach (var box in PluginPanel.Children.OfType<CheckBox>())
        {
            if (box.Tag is not string id) continue;
            list.Add(new Findable(new SettingEntry($"plugin:{id}", "plugins", "Installed", AutomationProperties.GetName(box),
                AutomationProperties.GetHelpText(box), "plugin on off rows prefix"), box, null));
        }
        return list;
    }

    private SettingsPageInfo? PageOf(FrameworkElement element)
    {
        foreach (var page in SettingsPageList.All)
            if (_pagePanels[page.Key].Panel.IsAncestorOf(element)) return page;
        return null;
    }

    /// <summary>The section header above an element on its page (the nearest one before it, at any depth), its name in
    /// sentence case, and the first note after the header (what a list is for).</summary>
    private static (FrameworkElement? Header, string Section, string? Note) SectionOf(FrameworkElement element,
        FrameworkElement page, Style sectionStyle)
    {
        DependencyObject child = element;
        for (var parent = LogicalTreeHelper.GetParent(child); parent is not null; child = parent, parent = LogicalTreeHelper.GetParent(parent))
        {
            if (parent is Panel panel)
            {
                for (int i = panel.Children.IndexOf((UIElement)child) - 1; i >= 0; i--)
                {
                    if (panel.Children[i] is not ContentControl { Content: string label } header || header.Style != sectionStyle) continue;
                    var note = panel.Children.Count > i + 1 && panel.Children[i + 1] is TextBlock { Text.Length: > 0 } t ? t.Text : null;
                    return (header, SettingsIndex.SectionName(label), note);
                }
            }
            if (parent == page) break;
        }
        return (null, "", null);
    }

    /// <summary>The plugin rows changed: the search reads them again.</summary>
    private void ForgetFindables() => _findables = null;

    /// <summary>The mark behind a setting a search jumped to: a light band across the page with an accent bar at its left.</summary>
    private sealed class SettingMark : Adorner
    {
        private readonly FrameworkElement _page, _setting;
        private readonly Brush _accent;

        public SettingMark(FrameworkElement page, FrameworkElement setting, Brush accent) : base(page)
        {
            (_page, _setting, _accent) = (page, setting, accent);
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_setting.IsVisible || !_page.IsAncestorOf(_setting)) return;
            var bounds = _setting.TransformToAncestor(_page).TransformBounds(new Rect(_setting.RenderSize));
            var band = new Rect(-12, bounds.Top - 4, _page.ActualWidth + 18, bounds.Height + 8);
            var fill = _accent.Clone();
            fill.Opacity = 0.12;
            dc.DrawRectangle(fill, null, band);
            dc.DrawRectangle(_accent, null, new Rect(band.Left, band.Top, 3, band.Height));
        }
    }
}
