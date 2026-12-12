namespace GlazeLauncher;

/// <summary>An alias that matched the query, and how well.</summary>
internal readonly record struct AliasHit(TextMatch Match, string Alias);

/// <summary>
/// A provider whose results can have aliases. A result opts in with <see cref="ResultItem.AliasKey"/> (the alias actions
/// are added for it by <see cref="SearchEngine.ActionsFor"/>), and matches its aliases with
/// <see cref="SearchContext.WithAlias"/>. This interface adds what the provider knows about its targets.
/// </summary>
internal interface IAliasTargets
{
    /// <summary>The title of an alias target (Settings › Aliases, "Move alias … from X"); null when the key isn't this
    /// provider's or the target is gone.</summary>
    string? DescribeAlias(string key);

    /// <summary>Rows for the alias hits in <paramref name="context"/> that this provider owns, also those its
    /// <see cref="ISearchProvider.Search"/> wouldn't return (a file whose name doesn't match, a kind kept out of All).
    /// The engine drops a row whose id Search already returned.</summary>
    IEnumerable<ProviderResult> AliasResults(SearchContext context) => [];

    /// <summary>An alias was added to <paramref name="key"/> (a clipboard entry pins itself). Any thread.</summary>
    void AliasAdded(string key) { }
}

/// <summary>The kinds of alias targets, by key prefix. <c>Extended</c> kinds have aliases only while
/// <see cref="LauncherSettings.AliasesEverywhere"/> is on; the others always.</summary>
internal static class AliasKinds
{
    public const string Url = "url:", Window = "win:", Clip = "clip:", Key = "key:";

    public static readonly (string Prefix, string Name, bool Extended)[] All =
    [
        ("app:", "app", false),
        ("folder:", "folder", false),
        ("fav:", "favorite", false),
        (Shortcut.KeyPrefix, "shortcut", false),
        ("cmd:win:", "Windows action", false),
        ("cmd:", "command", false),
        ("set:", "setting", false),
        (PluginSearchProvider.KeyPrefix, "plugin", false),
        (FileSearchProvider.KeyPrefix, "file or folder", true),
        (EnvSearchProvider.KeyPrefix, "environment variable", true),
        (Url, "page", true),
        (Window, "window", true),
        (Clip, "clipboard", true),
        (Key, "key", true),
    ];

    /// <summary>The kind's name ("app", "file or folder"), or "" for an unknown prefix.</summary>
    public static string NameOf(string key)
    {
        foreach (var (prefix, name, _) in All)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) return name;
        return "";
    }

    public static bool IsExtended(string key)
    {
        foreach (var (prefix, _, extended) in All)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) return extended;
        return false;
    }
}

/// <summary>Compares alias targets: a <c>path:</c> target ignores case and a trailing backslash (Windows paths, which
/// GlazeIndex, Explorer and the user may spell differently); every other key is compared exactly.</summary>
internal sealed class AliasTargetComparer : IEqualityComparer<string>
{
    public static readonly AliasTargetComparer Instance = new();

    private static bool IsPath(string key) => key.StartsWith(FileSearchProvider.KeyPrefix, StringComparison.Ordinal);

    private static ReadOnlySpan<char> PathPart(string key) => key.AsSpan(FileSearchProvider.KeyPrefix.Length).TrimEnd('\\');

    public bool Equals(string? a, string? b)
    {
        if (a is null || b is null) return a == b;
        if (IsPath(a) && IsPath(b)) return PathPart(a).Equals(PathPart(b), StringComparison.OrdinalIgnoreCase);
        return string.Equals(a, b, StringComparison.Ordinal);
    }

    public int GetHashCode(string key) =>
        IsPath(key) ? string.GetHashCode(PathPart(key), StringComparison.OrdinalIgnoreCase) : StringComparer.Ordinal.GetHashCode(key);
}

/// <summary>
/// The user's aliases: extra names for a result, stored in <c>settings.json</c> as alias → the result's
/// alias key (its usage key: <c>app:…</c>, <c>folder:…</c>, <c>cmd:…</c>, <c>path:…</c>; see <see cref="AliasKinds"/>).
/// One target per alias. An alias matches a query exactly or by prefix only, so short aliases don't turn up for
/// unrelated queries. Reads build a small immutable index from the current settings on first use after a change, so
/// there's no event wiring or locking.
/// </summary>
internal sealed class AliasBook(SettingsStore settings, Func<string, string?> describe)
{
    public const int MaxLength = 40;

    /// <summary>An alias was added (after it's saved); the engine passes it on to the target's provider.</summary>
    public event Action<string>? Added;

    /// <summary>The kinds behind <see cref="LauncherSettings.AliasesEverywhere"/> (files, pages, windows, clipboard
    /// entries, keys) have aliases.</summary>
    public bool Everywhere => settings.Current.AliasesEverywhere;

    /// <summary>Results with this key may have aliases now (an extended kind only while <see cref="Everywhere"/> is on).</summary>
    public bool Allows(string key) => !AliasKinds.IsExtended(key) || Everywhere;

    private sealed record Index(LauncherSettings Source, (string Alias, string Target)[] Entries,
        Dictionary<string, string> ByAlias, Dictionary<string, List<string>> ByTarget);

    private Index? _index;

    private Index Current
    {
        get
        {
            var source = settings.Current;
            var index = _index;
            if (index is not null && ReferenceEquals(index.Source, source)) return index;

            var byAlias = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (alias, target) in source.Aliases)
            {
                var key = Normalize(alias);
                if (key.Length > 0) byAlias[key] = target;
            }
            var byTarget = new Dictionary<string, List<string>>(AliasTargetComparer.Instance);
            foreach (var (alias, target) in byAlias)
            {
                if (!byTarget.TryGetValue(target, out var list)) byTarget[target] = list = [];
                list.Add(alias);
            }
            foreach (var list in byTarget.Values) list.Sort(StringComparer.Ordinal);
            _index = index = new Index(source, byAlias.Select(e => (e.Key, e.Value)).ToArray(), byAlias, byTarget);
            return index;
        }
    }

    /// <summary>Best alias hit per target for a lower-case query: exact, or the query is a prefix of the alias. Targets of
    /// a kind that has no aliases now (<see cref="Allows"/>) don't match. Keyed with <see cref="AliasTargetComparer"/>.</summary>
    public IReadOnlyDictionary<string, AliasHit> Match(string query)
    {
        var entries = Current.Entries;
        if (query.Length == 0 || entries.Length == 0) return NoHits;
        bool everywhere = Everywhere;

        Dictionary<string, AliasHit>? hits = null;
        foreach (var (alias, target) in entries)
        {
            TextMatch match;
            if (alias == query) match = new TextMatch(MatchQuality.Exact, 1000);
            else if (alias.StartsWith(query, StringComparison.Ordinal))
                match = new TextMatch(MatchQuality.Strong, 1000 - Math.Min(alias.Length - query.Length, 100));
            else continue;
            if (!everywhere && AliasKinds.IsExtended(target)) continue;

            hits ??= new(AliasTargetComparer.Instance);
            if (!hits.TryGetValue(target, out var best) || match.CompareTo(best.Match) > 0) hits[target] = new AliasHit(match, alias);
        }
        return hits ?? NoHits;
    }

    public IReadOnlyList<string> AliasesFor(string target) => Current.ByTarget.GetValueOrDefault(target) ?? [];

    /// <summary>Every alias and its target, by alias (Settings › Aliases).</summary>
    public IReadOnlyList<(string Alias, string Target)> All =>
        Current.Entries.OrderBy(e => e.Alias, StringComparer.Ordinal).ToList();

    public string? TargetOf(string alias) => Current.ByAlias.GetValueOrDefault(Normalize(alias));

    /// <summary>A display name for a target (the result's title), or null when it isn't known (e.g. uninstalled).</summary>
    public string? Describe(string target) => describe(target);

    /// <summary>False while settings.json has a JSON error: saving is refused until it's fixed.</summary>
    public bool CanSave => !settings.IsBroken;

    /// <summary>Adds an alias, moving it if another result had it.</summary>
    public bool Add(string alias, string target)
    {
        alias = Normalize(alias);
        bool saved = settings.Update(s =>
        {
            RemoveKey(s, alias);
            s.Aliases[alias] = target;
        });
        Log.Info(saved ? $"alias '{alias}' → {LogTarget(target)}" : $"alias '{alias}' not saved");
        if (saved) Added?.Invoke(target);
        return saved;
    }

    public bool Remove(string alias)
    {
        alias = Normalize(alias);
        bool saved = settings.Update(s => RemoveKey(s, alias));
        Log.Info(saved ? $"alias '{alias}' removed" : $"alias '{alias}' not removed");
        return saved;
    }

    /// <summary>Removes every alias of <paramref name="target"/> (its result is gone for good: a deleted clipboard entry).
    /// True when there were none or they're removed.</summary>
    public bool RemoveTarget(string target)
    {
        if (AliasesFor(target).Count == 0) return true;
        bool saved = settings.Update(s =>
        {
            foreach (var key in s.Aliases.Where(a => AliasTargetComparer.Instance.Equals(a.Value, target)).Select(a => a.Key).ToList())
                s.Aliases.Remove(key);
        });
        Log.Info(saved ? $"aliases of {LogTarget(target)} removed" : $"aliases of {LogTarget(target)} not removed");
        return saved;
    }

    /// <summary>A path target logs as its kind only: the log is shared in bug reports, paths may be private.</summary>
    private static string LogTarget(string target) =>
        target.StartsWith(FileSearchProvider.KeyPrefix, StringComparison.Ordinal) || target.StartsWith(AliasKinds.Url, StringComparison.Ordinal)
            ? AliasKinds.NameOf(target) : target;

    /// <summary>Checks typed text. Returns an error message, or null when <paramref name="alias"/> is usable
    /// (it's empty when nothing was typed).</summary>
    public static string? Validate(string text, out string alias)
    {
        alias = Normalize(text);
        if (alias.Contains('@')) return "An alias can't contain @ (it's the workspace target)";
        if (alias.Length > MaxLength) return $"An alias can be at most {MaxLength} characters";
        return null;
    }

    /// <summary>Lower case, trimmed, inner whitespace collapsed to single spaces: the form queries are matched in.</summary>
    public static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    // A copy made by SettingsStore.Update may compare keys case-sensitively, and hand edits may use any case.
    private static void RemoveKey(LauncherSettings s, string alias)
    {
        foreach (var key in s.Aliases.Keys.Where(k => Normalize(k) == alias).ToList()) s.Aliases.Remove(key);
    }

    public static readonly IReadOnlyDictionary<string, AliasHit> NoHits = new Dictionary<string, AliasHit>();
}
