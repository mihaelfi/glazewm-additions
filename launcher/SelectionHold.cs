namespace GlazeLauncher;

/// <summary>Which result stays selected when the results are rebuilt (pure, so it's testable).</summary>
internal static class SelectionHold
{
    /// <summary>How long after a new query a refresh keeps the selected first row, instead of selecting whatever comes
    /// first now: a provider answering late (file search, a plugin) must not change what Enter runs under the user's
    /// fingers.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(300);

    /// <summary>The id of the row to keep selected, or null to select the first row. A new query or scope
    /// (<paramref name="keepSelection"/> false) always starts at the first row; a refresh keeps a row the user moved to,
    /// and within <see cref="Hold"/> of the new query also the first row.</summary>
    public static string? KeepId(bool keepSelection, int selectedIndex, int firstRow, string? selectedId, TimeSpan sinceNewQuery)
    {
        if (!keepSelection || selectedId is null || selectedIndex < 0) return null;
        return selectedIndex > firstRow || sinceNewQuery < Hold ? selectedId : null;
    }
}

/// <summary>
/// Keeps the top result from jumping while the user types or late results arrive (pure, so it's testable). The window
/// passes the previous top result's id: typing on (the new text extends the old) or a refresh keeps it first while it's
/// still in the same group of the comparator (pin/latch, tier, title or subtitle, starts with the query, open window) and
/// the challenger leads by no more than <see cref="Ranking.StableLead"/>. After the user moved the selection with the
/// arrows (<see cref="Hard"/>), a refresh can't change the top at all. A pin or latch always takes it.
/// </summary>
internal readonly record struct TopHold(string? Id, bool Hard = false)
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
    /// anything else (a new scope, deleting, another text) starts fresh.</summary>
    public static TopHold For(bool refresh, bool movedSelection, string? previousTopId, string previousText, string text,
        bool sameScope)
    {
        if (previousTopId is null || !sameScope || text.Length == 0) return None;
        if (refresh) return new TopHold(previousTopId, movedSelection);
        return previousText.Length > 0 && text.Length > previousText.Length && text.StartsWith(previousText, StringComparison.OrdinalIgnoreCase)
            ? new TopHold(previousTopId) : None;
    }
}

/// <summary>Whether losing activation should close the launcher.</summary>
internal static class DeactivationGuard
{
    /// <summary>False when the launcher is still the foreground window once the activation messages have settled: the
    /// deactivation was spurious.</summary>
    public static bool ShouldHide(IntPtr foreground, IntPtr launcher) => foreground != launcher || launcher == IntPtr.Zero;
}
