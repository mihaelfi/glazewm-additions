namespace GlazeLauncher;

/// <summary>
/// The Ctrl+K list's filter: which actions (and submenu rows) a typed filter keeps, best first. The list is short, so
/// by default (<c>navigation.wordStartActionFilter</c>) only matches at the start of the title or of its words count
/// ("end" → End task, not Close window); initials count too ("raa" → Run as administrator). When nothing matches that
/// way, the looser matches show instead, so a filter that found an action before still finds it.
/// </summary>
internal static class ActionFilter
{
    /// <param name="Order">The row's place in the unfiltered list (ties keep it).</param>
    /// <param name="Nested">A submenu's row: it must match at least as a substring, so loose matches don't flood the list.</param>
    internal readonly record struct Candidate(ResultAction Action, string Title, int Order, bool Nested);

    internal readonly record struct Hit(Candidate Candidate, TextMatch Match);

    /// <summary>The weakest match the word-start filter keeps.</summary>
    internal const MatchQuality WordStartFloor = MatchQuality.Initials;

    public static List<Hit> Apply(IEnumerable<Candidate> candidates, string filter, bool wordStarts)
    {
        var found = candidates
            .Select(c => new Hit(c, Fuzzy.Match(filter, c.Title)))
            .Where(h => h.Match.Found && (!h.Candidate.Nested || h.Match.Quality >= MatchQuality.Substring))
            .ToList();
        if (wordStarts && found.Any(h => h.Match.Quality >= WordStartFloor))
            found = found.Where(h => h.Match.Quality >= WordStartFloor).ToList();
        return found.OrderByDescending(h => h.Match).ThenBy(h => h.Candidate.Order).ToList();
    }
}
