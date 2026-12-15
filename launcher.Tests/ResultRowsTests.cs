using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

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
}
