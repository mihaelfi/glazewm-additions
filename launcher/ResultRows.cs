using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace GlazeLauncher;

/// <summary>
/// The result list's rows, bound once and updated in place. A new <c>ItemsSource</c> on every keystroke made WPF throw
/// away every row container and build its template again (most of a keystroke's cost); replacing the rows slot by slot
/// lets the list keep its containers and only rebind them. The search builds new <see cref="ResultItem"/>s each time
/// (they carry the query's highlights), so rows are matched by position, not by id: a slot with a new object is a
/// Replace, which keeps that slot's container; extra rows are added or removed at the end.
/// </summary>
internal sealed class ResultRows : InPlaceRows<ResultItem>
{
    /// <summary>The position of the row with <paramref name="id"/>, or -1.</summary>
    public int IndexOf(string id)
    {
        for (int i = 0; i < Count; i++)
            if (this[i].Id == id) return i;
        return -1;
    }
}

/// <summary>Rows bound once and updated in place, slot by slot (<see cref="ResultRows"/>; the Ctrl+K action list too).</summary>
internal class InPlaceRows<T> : ObservableCollection<T> where T : class
{
    /// <summary>Past this many rows (a folder with thousands of items) one Reset costs less than an event per row.</summary>
    internal const int ResetAbove = 300;

    /// <summary>Shows <paramref name="rows"/>: unchanged slots stay as they are, the others are replaced in place.</summary>
    public void Show(IReadOnlyList<T> rows)
    {
        if (Count > ResetAbove || rows.Count > ResetAbove || Moves(rows))
        {
            Items.Clear();
            foreach (var row in rows) Items.Add(row);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            return;
        }
        int common = Math.Min(Count, rows.Count);
        for (int i = 0; i < common; i++)
            if (!ReferenceEquals(this[i], rows[i])) this[i] = rows[i];
        while (Count > rows.Count) RemoveAt(Count - 1);
        for (int i = Count; i < rows.Count; i++) Add(rows[i]);
    }

    /// <summary>A row object shown now comes back at another position: replacing slot by slot would list it twice for a
    /// moment, which confuses the list's selection, so that update is a Reset.</summary>
    private bool Moves(IReadOnlyList<T> rows)
    {
        if (Count == 0 || rows.Count == 0) return false;
        Dictionary<T, int>? shown = null;
        for (int i = 0; i < rows.Count; i++)
        {
            if (i < Count && ReferenceEquals(this[i], rows[i])) continue;
            if (shown is null)
            {
                shown = new Dictionary<T, int>(Count, ReferenceEqualityComparer.Instance);
                for (int j = 0; j < Count; j++) shown.TryAdd(this[j], j);
            }
            if (shown.ContainsKey(rows[i])) return true;
        }
        return false;
    }
}

/// <summary>A row part that most rows don't have (a tab's browser profile badge): its template is built only when the row
/// has one, instead of a collapsed copy in every row.</summary>
internal sealed class WhenPresentTemplateSelector : System.Windows.Controls.DataTemplateSelector
{
    public System.Windows.DataTemplate? Template { get; set; }

    public override System.Windows.DataTemplate? SelectTemplate(object? item, System.Windows.DependencyObject container) =>
        item is null ? null : Template;
}
