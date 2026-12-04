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

/// <summary>Whether losing activation should close the launcher.</summary>
internal static class DeactivationGuard
{
    /// <summary>False when the launcher is still the foreground window once the activation messages have settled: the
    /// deactivation was spurious.</summary>
    public static bool ShouldHide(IntPtr foreground, IntPtr launcher) => foreground != launcher || launcher == IntPtr.Zero;
}
