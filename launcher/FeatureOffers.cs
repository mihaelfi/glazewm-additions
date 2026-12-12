namespace GlazeLauncher;

/// <summary>
/// "How to…" in All (roadmap S3): when <c>search.featureSuggestions</c> is on, a question or task phrase with no good ordinary
/// answer gets one row after every ordinary row that opens Help on the feature it means. It never goes above a result,
/// never takes the selection from one, runs nothing and prepares nothing; a plain search keeps its own rules. Pure, so the
/// rules are tested on their own.
/// </summary>
internal static class FeatureOffers
{
    public const string IdPrefix = "help:offer:";

    /// <summary>The matcher's top feature needs this score, this lead over the next and this many independent signals
    /// (verb, object, qualifier, phrase), from at least <see cref="MinWords"/> typed words. Starting values (roadmap S3).</summary>
    public const int MinScore = 60, MinMargin = 15, MinSignals = 2, MinWords = 2;

    /// <summary>Characters that make the text something other than a question: paths, math, URLs, filters and syntax.</summary>
    private static readonly char[] Syntax = ['\\', '/', ':', '*', '=', '+', '^', '%', '$', '#', '@', '&', '|', '<', '>', '~', '`', '{', '}', '[', ']', '(', ')', '_'];

    /// <summary>Whether the text in this scope may get an offer at all: All, plain words (two or more, not loose, no
    /// <c>@N</c>, no file filter, no path, URL, math or other syntax), and no alias of the user's matching it.</summary>
    public static bool Eligible(Query query, string typed, SearchScope scope, bool aliasHit)
    {
        if (scope != SearchScope.All || aliasHit || query.Loose || query.WorkspaceToken is not null) return false;
        var text = typed.Trim();
        if (text.Length == 0 || text.Length > FeatureWords.MaxChars || text.IndexOfAny(Syntax) >= 0) return false;
        if (FileQuery.HasFilter(text) || TypedPath.LooksLikePath(text) || text.Contains("www.", StringComparison.OrdinalIgnoreCase)) return false;
        int words = 0;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (word.Any(char.IsLetter)) words++;
        return words >= MinWords;
    }

    /// <summary>The feature to offer, or null: the matcher's top one when it's clear (score, lead, signals), not negated or
    /// asking for two directions at once.</summary>
    public static FeatureMatch? Pick(FeatureMatches matches)
    {
        if (matches.Top is not { } top || matches.Negated || matches.Conflicting || top.Literal) return null;
        return top.Score >= MinScore && matches.Margin >= MinMargin && top.Signals >= MinSignals ? top : null;
    }

    /// <summary>The row: the feature's title, its example of today's syntax and why (the typed words it matched).</summary>
    public static ResultItem Row(FeatureMatch match, string text)
    {
        var feature = match.Feature;
        var because = match.Because(text);
        var how = feature.Examples[0];
        return new ResultItem
        {
            Id = IdPrefix + feature.Id,
            Title = $"How to: {feature.Title}",
            Subtitle = $"Help · {how}" + (because.Length > 0 ? $" · matched {because}" : ""),
            Glyph = "\uE897",
            UsageKey = "",
            FeatureOffer = feature.Id,
            Actions = _ => [],
        };
    }
}
