namespace GlazeLauncher;

/// <summary>URLs as the launcher shows and compares them (from the older launcher). Chrome's address bar leaves out
/// <c>https://</c> and Edge's doesn't, so everything here ignores the scheme.</summary>
internal static class UrlMatch
{
    /// <summary>"https://example.com/a/" → "example.com/a": what a tab's subtitle shows and what the query is matched
    /// against.</summary>
    public static string WithoutScheme(string url)
    {
        var text = url.Trim();
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0 && text[..scheme].All(char.IsAsciiLetter)) text = text[(scheme + 3)..];
        return text.TrimEnd('/');
    }

    /// <summary>"HTTPS://www.Example.com/a/b/#x" → "Example.com/a/b": scheme, "www.", the #fragment and trailing slashes
    /// dropped, for comparing two URLs (case-insensitively).</summary>
    public static string Normalize(string url)
    {
        var text = WithoutScheme(url);
        var hash = text.IndexOf('#');
        if (hash >= 0) text = text[..hash];
        if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) text = text[4..];
        return text.TrimEnd('/');
    }

    /// <summary>Whether two URLs name the same page, ignoring the scheme, "www.", host case, the fragment and trailing
    /// slashes.</summary>
    public static bool SamePage(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="openUrl"/> is the page <paramref name="favoriteUrl"/> or a page below it (an item
    /// inside a bookmarked site section), compared as <see cref="Normalize"/> does. <c>example.com/app</c> isn't under
    /// <c>example.com/ap</c>: the next character must start a path, query or fragment.</summary>
    public static bool IsSameOrUnder(string? openUrl, string? favoriteUrl)
    {
        if (string.IsNullOrWhiteSpace(openUrl) || string.IsNullOrWhiteSpace(favoriteUrl)) return false;
        var open = Normalize(openUrl);
        var favorite = Normalize(favoriteUrl);
        if (favorite.Length == 0 || !open.StartsWith(favorite, StringComparison.OrdinalIgnoreCase)) return false;
        return open.Length == favorite.Length || open[favorite.Length] is '/' or '?' or '#';
    }
}
