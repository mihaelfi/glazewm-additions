using System.Windows;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: what a screen reader hears, and motion the user can turn off.</summary>
public partial class MainWindow
{
    private readonly SelectionAnnouncer _announcer = new();
    private DispatcherTimer? _announceTimer;

    /// <summary>The launcher's own animations: off when Windows' "Show animations" is off or the launcher's
    /// <c>accessibility.reduceMotion</c> is on.</summary>
    private bool Animations => Motion.On(_settings?.Current);

    /// <summary>After the footer changes (any selection, query, scope or level change): reads the selected row, and a new
    /// list's count, through the hidden live region. Waits a moment so fast typing reads only the last result.</summary>
    private void QueueAnnouncement()
    {
        if (!IsVisible || !(_settings?.Current.Accessibility.AnnounceResults ?? true)) return;
        if (_announceTimer is null)
        {
            _announceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _announceTimer.Tick += (_, _) => { _announceTimer.Stop(); Announce(); };
        }
        _announceTimer.Stop();
        _announceTimer.Start();
    }

    private void Announce()
    {
        if (!IsVisible) return;
        string list = $"{InActionMode}|{Browsing}|{_scope}|{_levels.Count}|{QueryBox.Text}";
        string? key;
        string name, noun;
        int count;
        if (InActionMode)
        {
            var row = ActionList.SelectedItem as ActionRow;
            key = row is null ? null : ActionList.SelectedIndex + ":" + row.Action.Title;
            name = row?.AccessibleName ?? "";
            count = ActionList.Items.Count;
            noun = "action";
        }
        else
        {
            var item = Results.SelectedItem as ResultItem;
            key = item?.Id;
            name = item?.AccessibleName ?? "";
            count = Results.Items.OfType<ResultItem>().Count(i => !i.IsHeader);
            noun = Browsing ? "item" : "result";
        }
        if (_announcer.Next(list, key, name, count, noun, Spoken.Keys(Footer.Text)) is not { } text) return;
        Announcer.Text = text;
        AccessibleNames.RaiseLiveRegion(Announcer, text);
    }

    /// <summary>The launcher hid: the next open reads its list afresh.</summary>
    private void ResetAnnouncements()
    {
        _announceTimer?.Stop();
        _announcer.Reset();
    }

    /// <summary>Says <paramref name="text"/> now through the live region (the image view opening, its zoom), when
    /// <c>accessibility.announceResults</c> is on.</summary>
    private void AnnounceText(string text)
    {
        if (!IsVisible || !(_settings?.Current.Accessibility.AnnounceResults ?? true)) return;
        Announcer.Text = text;
        AccessibleNames.RaiseLiveRegion(Announcer, text);
    }
}
