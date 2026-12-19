namespace GlazeLauncher;

internal static class NumberedResults
{
    // Decorative sections, suggestions and "show all" rows must not consume keyboard positions.
    internal static IEnumerable<ResultItem> Picks(IEnumerable<ResultItem> rows) =>
        rows.Where(row => !row.IsHeader && !row.NotDefault && row.ScopeLink is null && !row.IsHint).Take(10);
}
