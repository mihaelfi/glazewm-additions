namespace GlazeLauncher;

/// <summary>Which result stays selected when the results are rebuilt (pure, so it's testable).</summary>
internal static class SelectionHold
{
    /// <summary>How long after a new query a refresh keeps the selected first row, instead of selecting whatever comes
    /// first now: a provider answering late (file search, a plugin) must not change what Enter runs under the user's
    /// fingers.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(300);

    /// <summary>The id of the row to keep selected, or null to select the first row. A new query or scope
    /// (<paramref name="keepSelection"/> false) always starts at the first row. A refresh keeps a row the user moved to
    /// (<paramref name="userMoved"/>, even back onto the first row) while it's there, and within <see cref="Hold"/> of the
    /// new query also the automatically selected first row, unless that's the "Try *…" hint (<paramref name="hint"/>): a
    /// real result that arrives late takes over from it.</summary>
    public static string? KeepId(bool keepSelection, bool userMoved, string? selectedId, bool hint, TimeSpan sinceNewQuery)
    {
        if (!keepSelection || selectedId is null) return null;
        if (userMoved) return selectedId;
        return !hint && sinceNewQuery < Hold ? selectedId : null;
    }
}

/// <summary>
/// Which result row the window selects when it rebuilds the results (pure, so it's testable): it remembers when the
/// current query or scope started and whether the user moved the selection since (arrows, Tab, Page keys, a click).
/// Rebuilding the list, scrolling or a late provider never counts as a move, so a row only stays put below the first
/// because the user put it there (<see cref="SelectionHold.KeepId"/>).
/// </summary>
internal sealed class SelectionTracker(Func<DateTime>? clock = null)
{
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private DateTime _started;

    /// <summary>The user moved the selection since the query or scope last changed.</summary>
    public bool Moved { get; private set; }

    /// <summary>The user moved the selection (or picked a row the window restores, such as the one whose actions were open).</summary>
    public void UserMoved() => Moved = true;

    /// <summary>The index to select in <paramref name="rows"/> (-1 when empty). <paramref name="selected"/> is the row
    /// selected before; <paramref name="keepSelection"/> false is a new query or scope.</summary>
    public int Choose(IReadOnlyList<ResultItem> rows, ResultItem? selected, bool keepSelection)
    {
        if (!keepSelection)
        {
            _started = _now();
            Moved = false;
        }
        if (rows.Count == 0) return -1;
        var keep = SelectionHold.KeepId(keepSelection, Moved, selected?.Id, selected?.IsHint == true, _now() - _started);
        if (keep is not null)
            for (int i = 0; i < rows.Count; i++)
                if (!rows[i].IsHeader && rows[i].Is(keep)) return i;
        // The chosen row is gone: the first result again, and later refreshes follow it.
        if (keep is not null) Moved = false;
        return Math.Max(0, ResultItem.FirstSelectable(rows));
    }
}

/// <summary>
/// Keeps the top result from jumping while the user types or late results arrive (pure, so it's testable). The window
/// passes the previous top result's id: typing on (the new text extends the old) or a refresh keeps it first while it's
/// still in the same group of the comparator (pin/latch, tier, title or subtitle, starts with the query, open window) and
/// the challenger leads by no more than <see cref="Ranking.StableLead"/>. After the user moved the selection with the
/// arrows (<see cref="Hard"/>), a refresh can't change the top at all. A pin or latch always takes it.
/// </summary>
internal readonly record struct TopHold(string? Id, bool Hard = false, string? Alternative = null)
{
    public static readonly TopHold None = default;

    public static bool Keeps(bool hard, int heldLead, int challengerLead, bool sameGroup, double heldScore, double challengerScore)
    {
        if (challengerLead > heldLead) return false;
        if (hard) return true;
        return sameGroup && challengerScore - heldScore <= Ranking.StableLead;
    }

    /// <summary>The hold for the next search: a refresh (<paramref name="refresh"/>) of the same text holds the top, hard
    /// when the user moved the selection off the first row; a new text that extends the previous one holds it softly;
    /// anything else (a new scope, deleting, another text) starts fresh. <paramref name="previousAlternative"/> (the other
    /// strong match shown second, <see cref="SearchEngine.LastAlternativeId"/>) is carried along the same way.</summary>
    public static TopHold For(bool refresh, bool movedSelection, string? previousTopId, string previousText, string text,
        bool sameScope, string? previousAlternative = null)
    {
        if (previousTopId is null || !sameScope || text.Length == 0) return None;
        if (refresh) return new TopHold(previousTopId, movedSelection, previousAlternative);
        return previousText.Length > 0 && text.Length > previousText.Length && text.StartsWith(previousText, StringComparison.OrdinalIgnoreCase)
            ? new TopHold(previousTopId, Alternative: previousAlternative) : None;
    }
}

/// <summary>Whether losing activation should close the launcher.</summary>
internal static class DeactivationGuard
{
    /// <summary>False when the launcher is still the foreground window once the activation messages have settled (the
    /// deactivation was spurious), or when the foreground is one of its own <paramref name="own"/> windows (the preview or
    /// the image view: they never take activation, but touch or a screen reader might give it to them).</summary>
    public static bool ShouldHide(IntPtr foreground, IntPtr launcher, params ReadOnlySpan<IntPtr> own)
    {
        if (launcher == IntPtr.Zero) return true;
        if (foreground == launcher) return false;
        foreach (var window in own)
            if (window != IntPtr.Zero && foreground == window) return false;
        return true;
    }
}
