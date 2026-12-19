namespace GlazeLauncher;

internal static class NumberedResults
{
    // Decorative sections, suggestions and "show all" rows must not consume keyboard positions.
    internal static bool IsPick(ResultItem row) =>
        !row.IsHeader && !row.NotDefault && row.ScopeLink is null && !row.IsHint;

    internal static IEnumerable<ResultItem> Picks(IEnumerable<ResultItem> rows) =>
        rows.Where(IsPick).Take(10);
}
