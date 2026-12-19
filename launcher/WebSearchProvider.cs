namespace GlazeLauncher;

/// <summary>
/// Web search, as PowerToys Run's <c>??</c>: typed in All, the first <c>?</c> picks the Files scope and the second makes the
/// rest a web search. One pinned row, "Search the web for “words”"; Enter opens <c>search.webSearchUrl</c> (Bing by default)
/// in the default browser. Nothing is sent anywhere while typing: no suggestions, no icon, no lookup; only Enter opens the
/// page. Its own switch (<see cref="ProviderSwitches.WebSearch"/>); off, <c>??</c> searches files for "?words" as before.
/// </summary>
internal sealed class WebSearchProvider(Func<LauncherSettings> settings) : ISearchProvider
{
    /// <summary>What the user types in All: the Files prefix, then <c>?</c>.</summary>
    public const string Prefix = "??";
    public const string DefaultUrl = "https://www.bing.com/search?q={query}";
    public const string QueryToken = "{query}";
    public const string Id = "web:search";
    private const string Glyph = "\uE774"; // Globe

    public int Priority => 0;
    public ResultKind Kind => ResultKind.File;
    public string SettingKey => ProviderSwitches.WebSearchKey;

    /// <summary>The Files scope with a query starting with <c>?</c>: what <c>??</c> typed in All becomes.</summary>
    public static bool IsWebQuery(SearchContext context) =>
        context.Scope == SearchScope.Files && context.Query.WorkspaceToken is null && context.Query.Text.StartsWith('?');

    /// <summary>The words to search for: the typed text after the <c>?</c>, case kept.</summary>
    public static string Words(SearchContext context) => context.TypedText.TrimStart().TrimStart('?').Trim();

    /// <summary>A usable template: an absolute http or https address containing <see cref="QueryToken"/>.</summary>
    public static bool IsValidTemplate(string? template) =>
        template is { Length: > 0 and < 2048 } && template.Contains(QueryToken, StringComparison.Ordinal)
        && Uri.TryCreate(template.Replace(QueryToken, "x", StringComparison.Ordinal), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https";

    /// <summary>The page for <paramref name="words"/>: the template (or <see cref="DefaultUrl"/> when it isn't usable) with
    /// the words URL-encoded in place of every <see cref="QueryToken"/>.</summary>
    public static string UrlFor(string? template, string words) =>
        (IsValidTemplate(template) ? template! : DefaultUrl).Replace(QueryToken, Uri.EscapeDataString(words), StringComparison.Ordinal);

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (!IsWebQuery(context)) yield break;
        var words = Words(context);
        var template = settings().Search.WebSearchUrl;
        var host = new Uri(UrlFor(template, "x")).Host;
        if (words.Length == 0)
        {
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.Web,
                Id = Id,
                Title = "Search the web",
                Subtitle = $"Type what to search for · {host} in your browser",
                Glyph = Glyph,
                UsageKey = "",
                Actions = _ => [new ResultAction("Type what to search for", Glyph, null, Flags: ActionFlags.Disabled)],
            }, default, Pinned: true);
            yield break;
        }
        var url = UrlFor(template, words);
        yield return new ProviderResult(new ResultItem
        {
            Target = ResultTarget.Web,
            Id = Id,
            Title = $"Search the web for “{words}”",
            Subtitle = $"{host} · opens in your browser",
            Glyph = Glyph,
            UsageKey = "",
            Actions = _ =>
            [
                new ResultAction("Search", Glyph, () => Task.Run(() => Actions.OpenShellItem(url)), Flags: ActionFlags.NoUsage,
                    Glance: "Search the web"),
                new ResultAction("Copy search address", "\uE8C8", () => { Actions.CopyText(url); return Task.CompletedTask; },
                    Detail: url, Flags: ActionFlags.NoUsage),
            ],
        }, default, Pinned: true);
    }
}
