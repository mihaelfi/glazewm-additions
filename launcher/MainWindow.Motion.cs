using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: the selection motion (↑ ↓ animate the selected row).</summary>
public partial class MainWindow
{
    // ---- selection motion --------------------------------------------------------

    private static readonly Duration FillIn = new(TimeSpan.FromMilliseconds(90)), FillOut = new(TimeSpan.FromMilliseconds(120)),
        BarIn = new(TimeSpan.FromMilliseconds(180)), BarOut = new(TimeSpan.FromMilliseconds(80));
    private static readonly BackEase Spring = CreateSpring();
    private readonly HashSet<ListBoxItem> _moving = [];

    private static BackEase CreateSpring()
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 };
        ease.Freeze();
        return ease;
    }

    /// <summary>↑ ↓ moved the selection: the new row's 3 px accent bar springs up from its centre (180 ms, a small
    /// overshoot) while its fill and Enter hint fade in (90 ms); the old row's fill fades out (120 ms) and its bar
    /// collapses (80 ms). Typing re-selects without motion, so the list stays calm while the results change.</summary>
    private void AnimateSelection(ListBox list, ListBoxItem? from, int index)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var to = list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
        if (from is not null && !ReferenceEquals(from, to)) PlaySelection(from, selected: false);
        if (to is not null)
        {
            if (!ReferenceEquals(from, to)) PlaySelection(to, selected: true);
            return;
        }
        // Wrapping past an end scrolls a row into view that has no container yet.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (IsVisible && list.SelectedIndex == index && list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row)
                PlaySelection(row, selected: true);
        });
    }

    private void PlaySelection(ListBoxItem row, bool selected)
    {
        var template = row.Template;
        if (template?.FindName("RowSurface", row) is not UIElement surface || template.FindName("SelectionAccent", row) is not UIElement bar) return;
        if (bar.RenderTransform is not ScaleTransform { IsFrozen: false } scale) bar.RenderTransform = scale = new ScaleTransform();
        // Stop: when done, the template's IsSelected setters hold the end state.
        if (selected)
        {
            surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, FillIn) { FillBehavior = FillBehavior.Stop });
            bar.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0, 1, BarIn) { EasingFunction = Spring, FillBehavior = FillBehavior.Stop });
            EnterHintOf(row)?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, FillIn) { FillBehavior = FillBehavior.Stop });
        }
        else
        {
            surface.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, FillOut) { FillBehavior = FillBehavior.Stop });
            bar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 1, BarOut) { FillBehavior = FillBehavior.Stop });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0, BarOut) { FillBehavior = FillBehavior.Stop });
        }
        _moving.Add(row);
    }

    private static UIElement? EnterHintOf(ListBoxItem row) =>
        row.Template?.FindName("RowContent", row) is ContentPresenter content
            ? content.ContentTemplate?.FindName("EnterHint", content) as UIElement
            : null;

    /// <summary>Ends running selection motion before the rows are replaced, so a recycled row never shows a fading
    /// fill that belonged to another result.</summary>
    private void StopSelectionMotion()
    {
        if (_moving.Count == 0) return;
        foreach (var row in _moving)
        {
            var template = row.Template;
            (template?.FindName("RowSurface", row) as UIElement)?.BeginAnimation(OpacityProperty, null);
            if (template?.FindName("SelectionAccent", row) is UIElement bar)
            {
                bar.BeginAnimation(OpacityProperty, null);
                (bar.RenderTransform as ScaleTransform)?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
            EnterHintOf(row)?.BeginAnimation(OpacityProperty, null);
        }
        _moving.Clear();
    }
}
