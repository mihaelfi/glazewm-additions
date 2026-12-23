using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: the scope chips and the mouse on the results.</summary>
public partial class MainWindow
{
    // ---- scopes ----------------------------------------------------------------

    private readonly List<(SearchScope Scope, ChamferBorder Chip, TextBlock Name)> _chips = [];
    /// <summary>The chips <see cref="BuildScopeChips"/> last built (plugin chips come and go).</summary>
    private IReadOnlyList<ScopeInfo> _chipInfos = [];

    /// <summary>The chip strip under the search box: the always-visible legend of the prefixes. Rebuilt when a plugin's
    /// chips change.</summary>
    private void BuildScopeChips()
    {
        var infos = _search.ScopeList();
        if (infos.SequenceEqual(_chipInfos)) return;
        _chipInfos = infos;
        ScopeStrip.Children.Clear();
        _chips.Clear();
        foreach (var (scope, name, prefix, _) in infos)
        {
            var label = new TextBlock { Text = name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(label);
            if (prefix is { } p)
                panel.Children.Add(new TextBlock
                {
                    Text = p.ToString(), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("FaintBrush"), FontFamily = (FontFamily)FindResource("MonoFont"),
                });
            var chip = new ChamferBorder
            {
                Child = panel, Cut = 4, Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand,
                ToolTip = prefix is { } q ? $"Type {q} first, or Ctrl+Tab" : "Ctrl+Tab",
            };
            chip.MouseLeftButtonUp += (_, e) => { SetScope(scope); e.Handled = true; };
            chip.Visibility = _available.Contains(scope) ? Visibility.Visible : Visibility.Collapsed;
            ScopeStrip.Children.Add(chip);
            _chips.Add((scope, chip, label));
        }
        UpdateScopeStrip();
    }

    private void UpdateScopeStrip()
    {
        ScopeRow.Visibility = InActionMode || Browsing || InHelp ? Visibility.Collapsed : Visibility.Visible;
        UpdateLooseChip();
        foreach (var (scope, chip, name) in _chips)
        {
            bool on = scope == _scope;
            // Transparent, not null, so the whole chip takes the click.
            chip.Background = on ? (Brush)FindResource("FocusFaceBrush") : Brushes.Transparent;
            chip.BorderBrush = on ? (Brush)FindResource("AccentBrush") : null;
            name.Foreground = (Brush)FindResource(on ? "FocusTextBrush" : "MutedBrush");
            name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        // After layout: a chip just shown or rebuilt has no position yet.
        if (!_chipScrollQueued)
        {
            _chipScrollQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { _chipScrollQueued = false; ShowActiveChip(); });
        }
    }

    // ---- the chip row's scrolling (when the chips don't fit) ----

    private bool _chipScrollQueued;

    /// <summary>Wires the row: the wheel scrolls it sideways, the edge hints page it, and size changes keep the selected
    /// chip in view.</summary>
    private void SetUpChipScrolling()
    {
        ScopeRow.PreviewMouseWheel += (_, e) =>
        {
            if (ScopeScroller.ScrollableWidth <= 0) return;
            ScopeScroller.ScrollToHorizontalOffset(ChipScroll.AfterWheel(ScopeScroller.HorizontalOffset, e.Delta,
                ScopeScroller.ViewportWidth, ScopeScroller.ExtentWidth));
            e.Handled = true;
        };
        ScopeHintLeft.MouseLeftButtonUp += (_, e) => { PageChips(-1); e.Handled = true; };
        ScopeHintRight.MouseLeftButtonUp += (_, e) => { PageChips(1); e.Handled = true; };
        ScopeScroller.ScrollChanged += (_, e) =>
        {
            UpdateChipHints();
            if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) ShowActiveChip();
        };
    }

    private void PageChips(int direction) =>
        ScopeScroller.ScrollToHorizontalOffset(Math.Clamp(ScopeScroller.HorizontalOffset + direction * ScopeScroller.ViewportWidth * 0.8,
            0, ScopeScroller.ScrollableWidth));

    /// <summary>Scrolls just enough to show the selected scope's chip (back to the start for All).</summary>
    private void ShowActiveChip()
    {
        var chip = _chips.FirstOrDefault(c => c.Scope == _scope).Chip;
        if (chip is null || !chip.IsVisible || ScopeStrip.ActualWidth <= 0) { UpdateChipHints(); return; }
        double left = chip.TranslatePoint(new Point(0, 0), ScopeStrip).X;
        double offset = ChipScroll.OffsetToShow(left, chip.ActualWidth, ScopeScroller.HorizontalOffset,
            ScopeScroller.ViewportWidth, ScopeScroller.ExtentWidth);
        if (Math.Abs(offset - ScopeScroller.HorizontalOffset) > 0.5) ScopeScroller.ScrollToHorizontalOffset(offset);
        UpdateChipHints();
    }

    private void UpdateChipHints()
    {
        var (left, right) = ChipScroll.Hidden(ScopeScroller.HorizontalOffset, ScopeScroller.ViewportWidth, ScopeScroller.ExtentWidth);
        ScopeHintLeft.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        ScopeHintRight.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Switches scope; <paramref name="text"/> replaces the query (what followed a typed prefix).</summary>
    private void SetScope(SearchScope scope, string? text = null)
    {
        _openAfterSearch = null;
        if (Presenter is { Active: true })
        {
            var hint = Enum.IsDefined(scope) ? _chipInfos.FirstOrDefault(c => c.Scope == scope)?.Prefix : null;
            Explain(scope == SearchScope.All ? "Search everything" :
                Enum.IsDefined(scope) ? $"Search {scope}" : "Search plugin", prefix: hint?.ToString());
        }
        _scope = PrivateView && scope != SearchScope.Commands ? SearchScope.All : scope;
        // The cheat sheet found (F1, !, the tip's own Enter): the home screen's tip has done its job.
        if (scope == SearchScope.Keys) KeysTipUsed();
        if (text is not null) SetQueryText(text);
        Placeholder.Text = PlaceholderText;
        Refresh(keepSelection: false);
    }

    private void CycleScope(int delta)
    {
        int index = Math.Max(0, _available.ToList().IndexOf(_scope));
        int count = _available.Count;
        SetScope(_available[((index + delta) % count + count) % count]);
    }

    /// <summary>Settings that apply when the launcher opens (it's hidden while the settings window is used):
    /// the most the window's width may be (<see cref="PlaceOn"/> fits it to the screen) and which scope chips are offered.</summary>
    private void ApplySettings()
    {
        _widthDip = _settings?.Current.WindowWidth ?? LauncherSettings.DefaultWindowWidth;
        ApplyScopes();
    }

    /// <summary>Which scope chips are offered, and the chips themselves (a plugin connected, disconnected or changed). A
    /// scope that went away while shown falls back to All.</summary>
    private void ApplyScopes()
    {
        IReadOnlyList<SearchScope> available = PrivateView ? [SearchScope.All, SearchScope.Commands] : _search.AvailableScopes();
        bool rebuilt = !_search.ScopeList().SequenceEqual(_chipInfos);
        if (!rebuilt && available.SequenceEqual(_available)) return;
        _available = available;
        BuildScopeChips();
        foreach (var (scope, chip, _) in _chips)
            chip.Visibility = available.Contains(scope) ? Visibility.Visible : Visibility.Collapsed;
        if (!available.Contains(_scope))
        {
            _scope = SearchScope.All;
            if (!InActionMode) Placeholder.Text = PlaceholderText;
        }
        UpdateScopeStrip();
    }

    /// <summary>The plugins changed (any thread): new chips, and the results if open.</summary>
    public void RefreshScopes() => Dispatcher.BeginInvoke(() =>
    {
        ApplyScopes();
        if (IsVisible) Refresh(keepSelection: true);
    });

    private void Results_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Marks and profile badges have their own data contexts. Resolve the whole row.
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Results, source) is not ListBoxItem { Content: ResultItem item } ||
            item.IsHeader) return;
        Results.SelectedItem = item;
        _selection.UserMoved();
        HandleEnter(Keyboard.Modifiers);
        e.Handled = true;
    }

    private void ActionList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ActionRow row) return;
        ActionList.SelectedItem = row;
        // The clicked row, even with Ctrl held (Ctrl+↵'s chord would pick another row); Shift picks its variant.
        HandleEnter(Keyboard.Modifiers & ModifierKeys.Shift);
        e.Handled = true;
    }
}
