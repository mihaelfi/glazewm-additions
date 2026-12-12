namespace GlazeLauncher;

/// <summary>
/// Exact destinations for combining duplicate rows in All (roadmap W5, <c>search.combineDuplicates</c>): a web page in one
/// browser profile, or a local file. A key is made only when the place is known exactly (the address bar's or the
/// extension's URL, never one guessed from History; a profile that was told apart; a fully qualified local path), so two
/// rows with the same key are the same page or file. Keys live only for one search.
/// </summary>
internal static class Destinations
{
    /// <summary>A web page open or saved in a browser profile: <c>page:msedge|default|example.com/a?b#c</c>. The scheme is
    /// left out (the address bar may hide <c>https://</c>), the host is compared ignoring case, and the path, query (in its
    /// order), port and fragment are kept as they are; a lone trailing slash is dropped. Null for anything else.</summary>
    public static string? Page(string? url, string? browserProcess, string? profileDirectory)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(browserProcess) || string.IsNullOrWhiteSpace(profileDirectory))
            return null;
        var text = url.Trim();
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0)
        {
            if (text[..scheme].ToLowerInvariant() is not ("http" or "https")) return null;
            text = text[(scheme + 3)..];
        }
        int end = text.IndexOfAny(['/', '?', '#']);
        var host = end < 0 ? text : text[..end];
        var rest = end < 0 ? "" : text[end..];
        // "about:blank", "mailto:x": a colon in the host that isn't a port.
        int colon = host.IndexOf(':');
        if (host.Length == 0 || host.Contains('@') || colon >= 0 && !host[(colon + 1)..].All(char.IsAsciiDigit)) return null;
        if (rest == "/") rest = "";
        return $"page:{browserProcess.Trim().ToLowerInvariant()}|{profileDirectory.Trim().ToLowerInvariant()}|{host.ToLowerInvariant()}{rest}";
    }

    /// <summary>A local file by its full path (any case): <c>file:C:\SRC\MAIN.TS</c>. Null for a share, a relative or a
    /// device path.</summary>
    public static string? File(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length > 3 && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
            ? "file:" + path.TrimEnd('\\').ToUpperInvariant()
            : null;

    /// <summary>The pairs to combine among <paramref name="items"/>: for each destination, exactly one open row
    /// (<see cref="ResultItem.IsOpenDestination"/>) and exactly one other; two open tabs of a page, or two favorites of it,
    /// leave its rows alone. A row an alias found is never combined.</summary>
    public static List<(int Open, int Other)> Pairs(IReadOnlyList<ResultItem> items)
    {
        Dictionary<string, (int Open, int Opens, int Other, int Others)>? seen = null;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Destination is not { } key || item.MatchedAlias is not null || item.IsHeader) continue;
            seen ??= new(StringComparer.Ordinal);
            var e = seen.TryGetValue(key, out var found) ? found : (Open: -1, Opens: 0, Other: -1, Others: 0);
            if (item.IsOpenDestination) e = (i, e.Opens + 1, e.Other, e.Others);
            else e = (e.Open, e.Opens, i, e.Others + 1);
            seen[key] = e;
        }
        var pairs = new List<(int, int)>();
        if (seen is null) return pairs;
        foreach (var (open, opens, other, others) in seen.Values)
            if (opens == 1 && others == 1) pairs.Add((open, other));
        return pairs;
    }

    /// <summary>The other row's actions for the combined row's Ctrl+K: those the open row doesn't have already (by id), each
    /// saying where it comes from and counting for that row when used.</summary>
    public static IEnumerable<ResultAction> Joined(ResultItem other, IReadOnlyList<ResultAction> own, ActionContext context)
    {
        var ids = own.Select(a => a.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        // Some built-ins have no id (a plugin url item's Copy URL): the same title on the same target is the same action.
        var titles = own.Select(a => (a.Title, a.Detail)).ToHashSet();
        var source = other.DestinationSource ?? "other";
        foreach (var action in other.Actions(context))
        {
            // A favorite's Open switches to its open tab: the row's own Enter already does that.
            if (action.Id is { } id && (ids.Contains(id) || id == "favorite.open") || titles.Contains((action.Title, action.Detail))) continue;
            yield return action with
            {
                Detail = action.Detail is { Length: > 0 } detail ? $"{source} · {detail}" : source,
                CreditTo = other,
                Shifted = action.Shifted is { } shifted ? shifted with { CreditTo = other } : null,
                // The open row keeps its own keys; the other row's run from Ctrl+K.
                Shortcut = null,
                AlsoShortcut = null,
            };
        }
    }
}
