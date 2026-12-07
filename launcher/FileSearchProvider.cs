namespace GlazeLauncher;

/// <summary>
/// Files and folders from GlazeIndex. Search never waits on the pipe: a query is sent in the background,
/// results arrive a few ms later and <see cref="Changed"/> asks the window to re-run the search, which then finds them
/// in the cache. Until then the previous query's results that still match are shown, so the list doesn't flicker.
/// Only the newest query is ever in flight. On the home screen, recently opened files and folders are listed.
/// An alias on a file or folder (<c>path:…</c>, any file result, also Explorer tabs and folder browsing) finds it
/// whatever its name, while it exists (<see cref="Existence"/>, checked in the background).
/// </summary>
internal sealed class FileSearchProvider(IndexClient client, ShellIndex shell, SettingsStore? settings = null) : ISearchProvider, IAliasTargets
{
    public const string KeyPrefix = "path:";
    private const int MinLimit = 12;
    private const int ScopedLimit = 60; // the Files scope (?)
    private const int MinLetters = 3;
    private const int MaxRecents = 8;

    private readonly Lock _gate = new();
    private (string Text, int Limit)? _wanted;
    private bool _running;
    private (string Text, int Limit)? _cachedQuery;
    private IReadOnlyList<IndexHit> _cached = [];

    /// <summary>Raised on a background thread when results for the latest query arrived.</summary>
    public event Action? Changed;

    public int Priority => 0;
    public ResultKind Kind => ResultKind.File;
    public string SettingKey => ProviderSwitches.FilesKey;

    /// <summary>Results asked for in the All scope: 12, or one more than a larger section shows (so "Show more" still appears;
    /// a loose query's section is larger).</summary>
    private int Limit(bool loose) => Math.Max(MinLimit, SearchEngine.Rows(settings?.Current.Search.SectionSizes.Files ?? 0, loose) + 1);

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.IsHome) return Recents(context);
        if (context.Query.WorkspaceToken is not null) return [];
        // "%appdata% code" is a search inside that folder (PathRows), not words for the whole index.
        if (TypedPath.SplitScoped(context.TypedText, out _, out _)) return [];
        // "??words" is a web search (WebSearchProvider), not a file name with a ?.
        if (settings?.Current.Search.Providers.WebSearch == true && WebSearchProvider.IsWebQuery(context)) return [];
        // A loose query's * is already off the text (Query.Parse); "*.zip" stays GlazeIndex's extension filter. Files stay
        // strict either way: GlazeIndex matches whole words in any order, never letter by letter.
        var text = context.Query.Text;
        if (text.Count(c => !char.IsWhiteSpace(c)) < MinLetters) return [];

        IReadOnlyList<IndexHit> hits;
        lock (_gate)
        {
            var key = (text, context.Scope == SearchScope.Files ? ScopedLimit : Limit(context.Query.Loose));
            if (_cachedQuery == key) hits = _cached;
            else
            {
                Request(key);
                var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                hits = _cached.Where(h => terms.All(t => h.Path.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
            }
        }
        var known = shell.Folders.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shortcutRoots = ShortcutRoots(settings?.Current);
        return hits.Where(h => !known.Contains(h.Path) && !IsInside(h.Path, shortcutRoots)).Select(h => ToResult(h, context)).ToList();
    }

    /// <summary>The shortcut folders (<c>indexedFolders</c>), each ending in a backslash, while the shortcuts provider is
    /// on: what's inside them shows as shortcut results, not again as plain index hits.</summary>
    internal static string[] ShortcutRoots(LauncherSettings? current)
    {
        if (current is null || current.IndexedFolders.Count == 0 || !current.Search.Providers.Shortcuts) return [];
        return current.IndexedFolders.Select(f => PathMatch.Normalize(f.Path).TrimEnd('\\') + "\\").ToArray();
    }

    internal static bool IsInside(string path, string[] roots)
    {
        foreach (var root in roots)
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void Request((string Text, int Limit) key)
    {
        if (_wanted == key) return;
        _wanted = key;
        if (_running) return;
        _running = true;
        Background.Run("file search", PumpAsync);
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            (string Text, int Limit) query;
            lock (_gate) query = _wanted!.Value;
            IndexReply? reply = null;
            // Never leave the pump marked running: a failure would stop file search until a restart.
            try { reply = await client.SearchAsync(query.Text, query.Limit); }
            catch (Exception e) { Log.Error("file search", e); }
            bool latest;
            lock (_gate)
            {
                // Unreachable: cache "nothing" for this query, so the re-search doesn't ask again.
                _cachedQuery = query;
                _cached = reply?.Hits ?? [];
                latest = _wanted == query;
                if (latest) _running = false;
            }
            if (latest)
            {
                if (reply is { Hits.Count: > 0 }) Changed?.Invoke();
                return;
            }
        }
    }

    private static ProviderResult ToResult(IndexHit hit, SearchContext context)
    {
        var terms = context.Terms;
        // Below every app that matches by name or word start; above loose (subsequence) matches. GlazeIndex matches words
        // in any order; when they aren't in the typed order along the path, it ranks like the launcher's own any-order
        // matches, so a weak file doesn't become the top hit of a loose query ("*base tfs" → …\Tfs.Tools\…\pre-rebase.sample).
        var tier = terms.MultiWord && !InTypedOrder(hit.Path, terms.Words) ? MatchQuality.AnyOrder : MatchQuality.Substring;
        var match = new TextMatch(tier, 300 + Math.Clamp(hit.Score, 0, 1200) / 4.0);
        // GlazeIndex marks one word; with several, each one found in the name is marked here.
        var matches = terms.MultiWord ? Fuzzy.WordPositions(terms, hit.Name) : null;
        match = context.WithAlias(KeyPrefix + hit.Path, match, out var alias);
        return new ProviderResult(Item(hit.Path, hit.Name, hit.Folder, hit.Size, hit.Highlight, matches: matches, alias: alias), match);
    }

    /// <summary>The query's words appear in <paramref name="path"/> in the typed order. Filters (<c>*.zip</c>, <c>ext:</c>,
    /// <c>in:</c>, <c>file:</c> …) aren't words of the path and are skipped.</summary>
    internal static bool InTypedOrder(string path, string[] words)
    {
        int at = 0;
        foreach (var word in words)
        {
            if (word.StartsWith("*.", StringComparison.Ordinal) || word.Contains(':')) continue;
            int found = path.IndexOf(word, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return false;
            at = found + word.Length;
        }
        return true;
    }

    /// <summary>A file or folder result (also used by folder browsing, which passes its own subtitle and title matches).
    /// <paramref name="browsable"/> false: no → browsing (a network folder); <paramref name="completePath"/> is what → puts
    /// in the search box instead.</summary>
    internal static ResultItem Item(string path, string name, bool folder, long? size, (int Start, int Length)? highlight,
        string? subtitle = null, int[]? matches = null, bool excluded = false, string? alias = null, bool browsable = true,
        string? completePath = null)
    {
        var parent = Path.GetDirectoryName(path) ?? path;
        var sizeText = size is { } bytes ? Format.Size(bytes) + " · " : "";
        return new ResultItem
        {
            Id = KeyPrefix + path,
            Title = name.Length > 0 ? name : path,
            Subtitle = subtitle ?? $"{(folder ? "Folder" : "File")} · {sizeText}{parent}",
            Glyph = folder ? "" : "",
            IconPath = path,
            UsageKey = KeyPrefix + path,
            AliasKey = KeyPrefix + path,
            MatchedAlias = alias,
            BrowsePath = folder && browsable ? path : null,
            CompletePath = completePath,
            FixedTitleMatches = matches ?? (highlight is { Length: > 0 } h && h.Start + h.Length <= name.Length
                ? Enumerable.Range(h.Start, h.Length).ToArray() : null),
            Actions = folder ? _ => ActionKits.Folder(path, excluded) : _ => ActionKits.File(path),
        };
    }

    /// <summary>Recently opened files and folders that still exist, for the home screen. Whether they exist comes from
    /// <see cref="Existence"/> (checked in the background): this runs on the UI thread, where a path on a server that's
    /// gone would freeze the launcher for the network timeout.</summary>
    private IEnumerable<ProviderResult> Recents(SearchContext context)
    {
        Hook();
        var list = new List<ProviderResult>();
        foreach (var (key, _) in context.Recents.Where(r => r.Key.StartsWith(KeyPrefix, StringComparison.Ordinal))
                     .OrderByDescending(r => r.Value).Take(MaxRecents))
        {
            var path = key[KeyPrefix.Length..];
            var state = Existence.Get(path);
            if (state is not (PathState.File or PathState.Folder)) continue;
            bool folder = state == PathState.Folder;
            list.Add(new ProviderResult(Item(path, Path.GetFileName(path.TrimEnd('\\')), folder, null, null), default));
        }

        // What the user opened anywhere (Windows' Recent items), under its own header; newest first.
        var items = Opened.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var (path, folder, opened, isUnchecked) = items[i];
            if (isUnchecked)
            {
                var state = Existence.Get(path);
                if (state is not (PathState.File or PathState.Folder)) continue;
                folder = state == PathState.Folder;
            }
            if (list.Any(r => r.Item.Id == KeyPrefix + path)) continue; // already a launcher recent
            var parent = Path.GetDirectoryName(path) ?? path;
            var subtitle = $"{(folder ? "Folder" : "File")} · opened {When(opened)} · {parent}";
            list.Add(new ProviderResult(Item(path, Path.GetFileName(path.TrimEnd('\\')), folder, null, null, subtitle), default,
                HomeSection: "Recently opened", HomeRank: 1000 - i));
        }
        return list;
    }

    private void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        Opened.Changed += () => Changed?.Invoke();
        Existence.Changed += () => Changed?.Invoke();
    }

    // ---- aliases ----

    /// <summary>The file or folder's name; null when it's known to be gone (unknown yet counts as there: the check runs in
    /// the background).</summary>
    public string? DescribeAlias(string key)
    {
        if (!key.StartsWith(KeyPrefix, StringComparison.Ordinal)) return null;
        var path = key[KeyPrefix.Length..];
        if (Existence.Get(path) == PathState.Missing) return null;
        return Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;
    }

    /// <summary>A row for each file or folder alias the query matched, while it exists; one not checked yet shows once
    /// the background check finds it (<see cref="Changed"/>).</summary>
    public IEnumerable<ProviderResult> AliasResults(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        Hook();
        foreach (var (target, hit) in context.AliasHits)
        {
            if (!target.StartsWith(KeyPrefix, StringComparison.Ordinal)) continue;
            var path = target[KeyPrefix.Length..];
            var state = Existence.Get(path);
            if (state is not (PathState.File or PathState.Folder)) continue;
            var name = Path.GetFileName(path.TrimEnd('\\'));
            yield return new ProviderResult(Item(path, name, state == PathState.Folder, null, null, alias: hit.Alias), hit.Match);
        }
    }

    /// <summary>Windows' Recent items (tests use their own folder).</summary>
    internal WindowsRecent Opened { get; init; } = new();

    /// <summary>Whether recent paths still exist (tests give it their own check).</summary>
    internal PathExistence Existence { get; init; } = new();

    private bool _hooked;

    private static string When(DateTime time)
    {
        var today = DateTime.Today;
        if (time >= today) return time.ToString("HH:mm");
        if (time >= today.AddDays(-1)) return "yesterday " + time.ToString("HH:mm");
        return time.ToString(time.Year == today.Year ? "d MMM" : "d MMM yyyy");
    }
}

internal static class Format
{
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.#} MB",
        < 1024L * 1024 * 1024 * 1024 => $"{bytes / 1073741824.0:0.#} GB",
        _ => $"{bytes / 1099511627776.0:0.##} TB",
    };
}
