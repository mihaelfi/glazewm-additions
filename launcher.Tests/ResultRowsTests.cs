using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace GlazeLauncher.Tests;

/// <summary>The result list's rows updated in place (ResultRows.cs): which collection events a new search raises, and
/// that a real list keeps its row containers through them.</summary>
public sealed class ResultRowsTests
{
    private static ResultItem Row(string id) => new() { Id = id, Title = id, UsageKey = id, Actions = _ => [] };

    private static List<ResultItem> Rows(params string[] ids) => ids.Select(Row).ToList();

    private static List<NotifyCollectionChangedAction> Record(ResultRows rows)
    {
        var events = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => events.Add(e.Action);
        return events;
    }

    private static void OnSta(Action work)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { work(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("STA work failed", error);
    }

    [Fact]
    public void The_same_row_objects_raise_nothing()
    {
        var shown = Rows("a", "b", "c");
        var rows = new ResultRows();
        rows.Show(shown);
        var events = Record(rows);

        rows.Show([.. shown]);

        Assert.Empty(events);
        Assert.Equal(shown, rows);
    }

    [Fact]
    public void New_rows_replace_their_slots_in_place()
    {
        var rows = new ResultRows();
        var first = Rows("a", "b", "c");
        rows.Show(first);
        var events = Record(rows);

        // A new search: new objects, partly the same ids, in another order; the first row is the same object.
        var next = new List<ResultItem> { first[0], Row("c"), Row("b") };
        rows.Show(next);

        Assert.Equal([NotifyCollectionChangedAction.Replace, NotifyCollectionChangedAction.Replace], events);
        Assert.Equal(next, rows);
    }

    [Fact]
    public void More_rows_are_added_and_fewer_removed_at_the_end()
    {
        var rows = new ResultRows();
        rows.Show(Rows("a", "b"));
        var events = Record(rows);

        rows.Show(Rows("a", "b", "c", "d"));
        Assert.Equal([.. Enumerable.Repeat(NotifyCollectionChangedAction.Replace, 2), NotifyCollectionChangedAction.Add,
            NotifyCollectionChangedAction.Add], events);
        Assert.Equal(["a", "b", "c", "d"], rows.Select(r => r.Id));

        events.Clear();
        rows.Show(Rows("x"));
        Assert.Equal([NotifyCollectionChangedAction.Replace, .. Enumerable.Repeat(NotifyCollectionChangedAction.Remove, 3)], events);
        Assert.Equal(["x"], rows.Select(r => r.Id));

        events.Clear();
        rows.Show([]);
        Assert.Equal([NotifyCollectionChangedAction.Remove], events);
        Assert.Empty(rows);
    }

    [Fact]
    public void A_row_object_that_moves_or_a_long_list_is_one_reset()
    {
        var rows = new ResultRows();
        var shown = Rows("a", "b", "c");
        rows.Show(shown);
        var events = Record(rows);

        rows.Show([shown[2], shown[0]]);
        Assert.Equal([NotifyCollectionChangedAction.Reset], events);
        Assert.Equal(["c", "a"], rows.Select(r => r.Id));

        events.Clear();
        var folder = Enumerable.Range(0, ResultRows.ResetAbove + 1).Select(i => Row("f" + i)).ToList();
        rows.Show(folder);
        Assert.Equal([NotifyCollectionChangedAction.Reset], events);
        Assert.Equal(folder, rows);
    }

    [Fact]
    public void Rows_are_found_by_id_and_by_object()
    {
        var rows = new ResultRows();
        var shown = Rows("a", "b");
        rows.Show(shown);

        Assert.Equal(1, rows.IndexOf("b"));
        Assert.Equal(-1, rows.IndexOf("z"));
        Assert.Equal(1, rows.IndexOf(shown[1]));
        Assert.Equal(-1, rows.IndexOf(Row("b")));
    }

    [Fact]
    public void A_list_keeps_its_row_containers_and_their_names_follow_the_new_rows() => OnSta(() =>
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(ResultItem.AccessibleName))));
        var rows = new ResultRows();
        var list = new ListBox { ItemsSource = rows, ItemContainerStyle = style, Height = 400, Width = 300 };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        // Rows are only realized in a shown window: one off-screen that never takes focus.
        var window = new Window
        {
            Content = list, Width = 320, Height = 420, Left = -20000, Top = -20000, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        };
        window.Show();
        try
        {
            rows.Show(Rows("a", "b", "c"));
            list.UpdateLayout();
            list.SelectedIndex = 1;
            var containers = Enumerable.Range(0, 3).Select(i => list.ItemContainerGenerator.ContainerFromIndex(i)).ToList();
            Assert.All(containers, Assert.NotNull);

            rows.Show(Rows("x", "y", "z"));
            list.SelectedIndex = 2;
            list.UpdateLayout();

            for (int i = 0; i < 3; i++) Assert.Same(containers[i], list.ItemContainerGenerator.ContainerFromIndex(i));
            Assert.Equal(["x", "y", "z"], containers.Select(c => AutomationProperties.GetName(c)));
            Assert.Same(rows[2], list.SelectedItem);
            Assert.True(((ListBoxItem)containers[2]).IsSelected);
            Assert.False(((ListBoxItem)containers[1]).IsSelected);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_rows_tooltip_is_worked_out_when_it_opens_for_the_rows_current_result() => OnSta(() =>
    {
        int asked = 0;
        var learned = Row("a");
        learned.Explain = () => { asked++; return "Picked 3× for 'co'"; };
        var row = new System.Windows.Controls.Grid { DataContext = learned };
        Assert.Equal(0, asked);

        Assert.True(MainWindow.PrepareWhyTooltip(row));
        Assert.Equal("Picked 3× for 'co'", row.ToolTip);
        Assert.Equal(1, asked);

        // The row now shows another result (a reused container): its own explanation, or none.
        row.DataContext = Row("b");
        Assert.False(MainWindow.PrepareWhyTooltip(row));
        var other = Row("c");
        other.Explain = () => "Pinned";
        row.DataContext = other;
        Assert.True(MainWindow.PrepareWhyTooltip(row));
        Assert.Equal("Pinned", row.ToolTip);
    });

    [Fact]
    public void A_row_part_is_built_only_while_the_row_has_it() => OnSta(() =>
    {
        var badge = new System.Windows.DataTemplate { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        var part = new ContentPresenter { ContentTemplateSelector = new WhenPresentTemplateSelector { Template = badge } };
        var window = new Window
        {
            Content = part, Width = 100, Height = 100, Left = -20000, Top = -20000, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        };
        bool Built()
        {
            part.UpdateLayout();
            return VisualTreeHelper.GetChildrenCount(part) > 0 && VisualTreeHelper.GetChild(part, 0) is Border;
        }
        window.Show();
        try
        {
            Assert.False(Built());
            part.Content = new BrowserProfileBadge("Work", null);
            Assert.True(Built());
            part.Content = null; // the row was reused for a result without one
            Assert.False(Built());
        }
        finally { window.Close(); }
    });
}
