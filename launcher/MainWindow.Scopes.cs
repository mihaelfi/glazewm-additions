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
        ScopeStrip.Visibility = InActionMode || Browsing ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (scope, chip, name) in _chips)
        {
            bool on = scope == _scope;
            // Transparent, not null, so the whole chip takes the click.
            chip.Background = on ? (Brush)FindResource("FocusFaceBrush") : Brushes.Transparent;
            chip.BorderBrush = on ? (Brush)FindResource("AccentBrush") : null;
            name.Foreground = (Brush)FindResource(on ? "FocusTextBrush" : "MutedBrush");
            name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Switches scope; <paramref name="text"/> replaces the query (what followed a typed prefix).</summary>
    private void SetScope(SearchScope scope, string? text = null)
    {
        _scope = scope;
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
        var available = _search.AvailableScopes();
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
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ResultItem item) return;
        Results.SelectedItem = item;
        HandleEnter(Keyboard.Modifiers);
        e.Handled = true;
    }

    private void ActionList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ActionRow row) return;
        ActionList.SelectedItem = row;
        HandleEnter(Keyboard.Modifiers);
        e.Handled = true;
    }
}
