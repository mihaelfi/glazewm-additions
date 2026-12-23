namespace GlazeLauncher;

/// <summary>
/// Files and folders from GlazeIndex. Search never waits on the pipe: a query is sent in the background,
/// results arrive a few ms later and <see cref="Changed"/> asks the window to re-run the search, which then finds them
/// in the cache. Until then the previous query's results that still match are shown, so the list doesn't flicker.
/// Only the newest query is ever in flight. On the home screen, recently opened files and folders are listed.
/// An alias on a file or folder (<c>path:…</c>, any file result, also Explorer tabs and folder browsing) finds it
/// whatever its name, while it exists (<see cref="Existence"/>, checked in the background).
/// </summary>
internal sealed class FileSearchProvider(IndexClient client, ShellIndex shell, SettingsStore? settings = null)
    : IRefreshableSearchProvider, IAliasTargets
{
    public const string KeyPrefix = "path:";
    private const int MinLimit = 12;
    private const int ScopedLimit = 60; // the Files scope (?)
    private int MinLetters => settings?.Current.Search.FileMinLetters ?? SearchSettings.DefaultFileMinLetters;
    private const int MaxRecents = 8;

    /// <summary>How soon an answer GlazeIndex gave while still indexing is asked for again.</summary>
    internal static readonly TimeSpan IndexingRetry = TimeSpan.FromSeconds(1);

    /// <summary>One request: the text, how many results, and the launcher open it belongs to (a new open asks again).</summary>
    private readonly record struct Request(string Text, int Limit, int Generation);

    private readonly Lock _gate = new();
    private Request? _wanted;
    private bool _running;
    private Request? _cachedQuery;
    private IReadOnlyList<IndexHit> _cached = [];
    private FileIndexState _cachedState = FileIndexState.Ready;
    private string _cachedSort = FileQuery.ByScore;
    private DateTime _cachedAt;
    private Request? _recheckFor;
    private int _generation;

    /// <summary>Raised on a background thread when what the latest query shows changed (results arrived, or none did).</summary>
    public event Action? Changed;

    /// <summary>The pipe search (tests answer it themselves).</summary>
    internal Func<string, int, Task<IndexReply?>> Searcher { get; init; } = (text, limit) => client.SearchAsync(text, limit);

    internal Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>Until when GlazeIndex isn't asked again after it was down (<see cref="IndexClient.RetryAfter"/>).</summary>
    internal Func<DateTime> RetryAfter { get; init; } = () => client.RetryAfter;

    /// <summary>Runs the action once after the delay (tests run it themselves).</summary>
    internal Action<TimeSpan, Action> Later { get; init; } = (delay, action) =>
        _ = Task.Delay(delay).ContinueWith(_ => action(), TaskScheduler.Default);

    public int Priority => 0;
    public ResultKind Kind => ResultKind.File;
    public string SettingKey => ProviderSwitches.FilesKey;

    /// <summary>A new launcher open: each text is asked again once, so a file deleted or created since shows as it is now.</summary>
    public Task RefreshAsync(WmSnapshot snapshot)
    {
        lock (_gate) _generation++;
        return Task.CompletedTask;
    }

    /// <summary>The Files footer's note about the answer for <paramref name="text"/>: how it's sorted when that isn't by
    /// relevance, and whether it's incomplete (GlazeIndex still indexing, or not reachable). Null when there's nothing to say.</summary>
    public string? StatusFor(string text)
    {
        lock (_gate)
        {
            if (_cachedQuery is not { } cached || cached.Text != text.ToLowerInvariant()) return null;
            var sorted = _cachedSort switch
            {
                FileQuery.BySize => "Sorted by size",
                FileQuery.ByModified => "Sorted by date modified",
                _ => null,
            };
            var state = _cachedState switch
            {
                FileIndexState.Indexing => "Indexing… file results may be incomplete",
                FileIndexState.Unreachable => "File index not reachable; retrying shortly",
                _ => null,
            };
            return sorted is null ? state : state is null ? sorted : sorted + "   " + state;
        }
    }

    /// <summary>A request is on its way (tests wait for it to settle).</summary>
    internal bool Busy { get { lock (_gate) return _running; } }

    /// <summary>Results asked for in the All scope: 12, or one more than a larger section shows (so "Show more" still appears;
    /// a loose query's section is larger).</summary>
    private int Limit(bool loose) => Math.Max(MinLimit, SearchEngine.Rows(settings?.Current.Search.SectionSizes.Files ?? 0, loose) + 1);

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.IsHome) { Forget(); return context.Query.WorkspaceToken is null ? Recents(context) : []; }
        // "%appdata% code" is a search inside that folder (PathRows), not words for the whole index.
        if (TypedPath.SplitScoped(context.TypedText, out _, out _)) return [];
        // "??words" is a web search (WebSearchProvider), not a file name with a ?.
        if (settings?.Current.Search.Providers.WebSearch == true && WebSearchProvider.IsWebQuery(context)) return [];
        // A loose query's * is already off the text (Query.Parse); "*.zip" stays GlazeIndex's extension filter. Files stay
        // strict either way: GlazeIndex matches whole words in any order, never letter by letter.
        var text = context.Query.Text;
        if (text.Count(c => !char.IsWhiteSpace(c)) < MinLetters) { Forget(); return []; }

        IReadOnlyList<IndexHit> hits;
        string sort = FileQuery.ByScore;
        lock (_gate)
        {
            var key = new Request(text, context.Scope == SearchScope.Files ? ScopedLimit : Limit(context.Query.Loose), _generation);
            if (_cachedQuery == key)
            {
                hits = _cached;
                sort = _cachedSort;
                // Incomplete (indexing, or GlazeIndex was down): asked again once that's worth it, showing what there is.
                if (Stale()) Ask(key);
            }
            else
            {
                Ask(key);
                hits = Interim(text);
            }
        }
        var known = shell.Folders.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shortcutRoots = ShortcutRoots(settings?.Current);
        // Sorted by size or date, GlazeIndex's order stands; by relevance, hits in node_modules, bin … come last.
        var buildFolders = sort == FileQuery.ByScore ? BuildFolderRule.For(settings?.Current.Search ?? DefaultSearch, text) : null;
        var list = new List<ProviderResult>(hits.Count);
        foreach (var hit in hits)
            if (!known.Contains(hit.Path) && !IsInside(hit.Path, shortcutRoots)) list.Add(ToResult(hit, context, sort, list.Count, buildFolders));
        // GlazeIndex didn't answer: say so where the files would be, with a way to start it, instead of an empty section.
        bool down;
        lock (_gate) down = _cachedState == FileIndexState.Unreachable && _cachedQuery?.Text == text;
        if (down) list.Add(new ProviderResult(StatusRow(), new TextMatch(MatchQuality.Substring, -1000)));
        return list;
    }

    /// <summary>The row shown while GlazeIndex can't be reached: Enter starts it (<see cref="IndexStarter.StartNow"/>).</summary>
    internal static ResultItem StatusRow() => new()
    {
        Target = ResultTarget.Info,
        Id = "files:status",
        Title = "File search isn't running",
        Subtitle = "↵ starts GlazeIndex · it starts by itself with Settings › File index › Start automatically",
        Glyph = Glyphs.Info,
        UsageKey = "",
        Actions = _ => [new ResultAction("Start file search", Glyphs.Run, () => { IndexStarter.StartNow(); return Task.CompletedTask; },
            Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage, Id: "files.start")],
    };

    private static readonly SearchSettings DefaultSearch = new();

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

    /// <summary>The text no longer asks GlazeIndex (too short, or the home screen): an answer on its way is dropped, and
    /// typing the same text again asks again instead of reusing the old answer.</summary>
    private void Forget()
    {
        lock (_gate)
        {
            if (_cachedQuery is null && !_running) return;
            _cachedQuery = null;
            _generation++;
        }
    }

    /// <summary>While the answer for a new text is on its way: the previous answer's hits that GlazeIndex would also return
    /// (every word in the path, at least one in the name), so the list doesn't flicker. None when the text has filters
    /// (<c>*.zip</c>, <c>sort:</c>…), which the previous hits weren't checked against. Called under the lock.</summary>
    private IReadOnlyList<IndexHit> Interim(string text)
    {
        if (_cached.Count == 0 || FileQuery.HasFilter(text)) return [];
        var words = FileQuery.Tokens(text);
        return _cached.Where(h => words.TrueForAll(w => h.Path.Contains(w, StringComparison.OrdinalIgnoreCase))
            && words.Exists(w => h.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>The cached answer is incomplete and worth asking for again now. Called under the lock.</summary>
    private bool Stale() => _cachedState switch
    {
        FileIndexState.Indexing => Clock() - _cachedAt >= IndexingRetry,
        FileIndexState.Unreachable => Clock() >= RetryAfter(),
        _ => false,
    };

    /// <summary>Asks for <paramref name="key"/>: only the newest request is wanted; one pump sends them one at a time.
    /// Called under the lock.</summary>
    private void Ask(Request key)
    {
        _wanted = key;
        if (_running) return;
        _running = true;
        Background.Run("file search", PumpAsync);
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            Request query;
            lock (_gate) query = _wanted!.Value;
            IndexReply? reply = null;
            // Never leave the pump marked running: a failure would stop file search until a restart.
            try { reply = await Searcher(query.Text, query.Limit); }
            catch (Exception e) { Log.Error("file search", e); }
            var state = reply is null ? FileIndexState.Unreachable : reply.Ready ? FileIndexState.Ready : FileIndexState.Indexing;
            var hits = reply?.Hits ?? [];
            var sort = reply?.SortFor(query.Text) ?? FileQuery.ByScore;
            bool latest, changed = false, recheck = false;
            lock (_gate)
            {
                latest = _wanted == query;
                // An answer for an earlier open is dropped; one for an earlier text of this open is kept (shown while
                // typing on, as the interim rows) without telling the window.
                if (query.Generation == _generation)
                {
                    changed = _cachedQuery != query || state != _cachedState || sort != _cachedSort || !SameHits(hits, _cached);
                    (_cachedQuery, _cached, _cachedState, _cachedAt, _cachedSort) = (query, hits, state, Clock(), sort);
                }
                if (latest)
                {
                    _running = false;
                    // Incomplete: one more look while the launcher is open (the next render asks again, see Stale).
                    if (state != FileIndexState.Ready && _recheckFor != query && query.Generation == _generation)
                    {
                        _recheckFor = query;
                        recheck = true;
                    }
                }
            }
            if (!latest) continue;
            // Outside the lock: the window searches again, which takes it.
            if (changed) Changed?.Invoke();
            if (recheck)
            {
                var delay = state == FileIndexState.Unreachable ? RetryAfter() - Clock() : IndexingRetry;
                Later(delay < IndexingRetry ? IndexingRetry : delay, () =>
                {
                    lock (_gate) if (_wanted != query) return;
                    Changed?.Invoke();
                });
            }
            return;
        }
    }

    private static bool SameHits(IReadOnlyList<IndexHit> a, IReadOnlyList<IndexHit> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    /// <param name="sort">How GlazeIndex sorted the hits: by size or date, each row carries its place
    /// (<see cref="ProviderResult.SortedAt"/>).</param>
    /// <param name="buildFolders">Marks a hit inside a dependency or build folder to rank last (not one an alias found).</param>
    private static ProviderResult ToResult(IndexHit hit, SearchContext context, string sort = FileQuery.ByScore, int at = 0,
        BuildFolderRule? buildFolders = null)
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
        string? subtitle = null;
        if (sort == FileQuery.ByModified && hit.ModifiedUnixMs > 0)
        {
            var modified = DateTimeOffset.FromUnixTimeMilliseconds(hit.ModifiedUnixMs).LocalDateTime;
            subtitle = $"{(hit.Folder ? "Folder" : "File")} · modified {modified:yyyy-MM-dd HH:mm} · {Format.Size(hit.Size)} · "
                + (Path.GetDirectoryName(hit.Path) ?? hit.Path);
        }
        return new ProviderResult(Item(hit.Path, hit.Name, hit.Folder, hit.Size, hit.Highlight, subtitle, matches: matches, alias: alias,
                rankedLowerIn: alias is null ? buildFolders?.FolderOf(hit.Path) : null, markFolder: true), match,
            SortedAt: sort != FileQuery.ByScore ? at : null);
    }

    /// <summary>The query's words in a file index result's folder path, the way GlazeIndex matched them
    /// (indexer/src/search.rs): a word in <paramref name="name"/> matched there and isn't marked; any other word matched
    /// because a folder above holds it, and any such folder does, so every place it's in is marked (not the drive). A path
    /// fragment as the whole query (<c>tools\setup</c>) marks the folders it names at the end of the path. The path is
    /// <paramref name="text"/> from <paramref name="start"/> on; positions are from there, ascending; null for none.</summary>
    internal static int[]? FolderMatches(string phrase, string name, string text, int start)
    {
        if (phrase.Length == 0 || start < 0 || start >= text.Length) return null;
        var folders = text.AsSpan(start);
        if (PathFragmentParents(phrase) is { } fragment)
        {
            if (fragment.Parents.Length == 0 || !folders.EndsWith(fragment.Parents, StringComparison.OrdinalIgnoreCase)) return null;
            int from = folders.Length - fragment.Parents.Length;
            if (fragment.Anchored && (from == 0 || folders[from - 1] != '\\')) return null;
            return Enumerable.Range(from, fragment.Parents.Length).ToArray();
        }
        int root = Path.GetPathRoot(folders).Length;
        List<int>? marks = null;
        foreach (var token in FileQuery.Tokens(phrase))
        {
            if (FileQuery.IsFilter(token)) continue;
            var word = token.TrimStart('*');
            // GlazeIndex looks for a word in each folder's name, so one with a separator is never found there.
            if (word.Length == 0 || word.AsSpan().IndexOfAny('\\', '/') >= 0 || name.Contains(word, StringComparison.OrdinalIgnoreCase)) continue;
            for (int at = root; at <= folders.Length - word.Length;)
            {
                int found = folders[at..].IndexOf(word, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                found += at;
                marks ??= [];
                for (int i = 0; i < word.Length; i++) marks.Add(found + i);
                at = found + word.Length;
            }
        }
        if (marks is null) return null;
        marks.Sort();
        return marks.Distinct().ToArray();
    }

    /// <summary>The query read as GlazeIndex's path fragment (<c>parse</c>/<c>path_fragment</c> in search.rs): the folders
    /// before the last part, joined with <c>\</c>, and whether a leading separator anchors the first to its full name. Null
    /// when the query isn't one.</summary>
    private static (string Parents, bool Anchored)? PathFragmentParents(string phrase)
    {
        var text = phrase.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') text = text[1..^1];
        if (!IsFragmentText(text)) return null;
        bool anchored = text[0] is '\\' or '/';
        if (anchored) text = text[1..];
        if (text.Length > 0 && text[0] is '\\' or '/') return null; // a UNC path
        var parts = text.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part is "." or "..")) return null;
        return (string.Join('\\', parts[..^1]), anchored);
    }

    private static bool IsFragmentText(string text) =>
        text.AsSpan().IndexOfAny('\\', '/') >= 0 && text.AsSpan().IndexOfAny(":\"<>|?*") < 0 && !text.Any(char.IsControl);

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
    /// in the search box instead. <paramref name="markFolder"/>: a GlazeIndex search result, whose subtitle ends with its
    /// folder, where the query's words found there are marked (<see cref="ResultItem.FolderStart"/>);
    /// <paramref name="folderStart"/> says where that path starts when the subtitle shows it another way.</summary>
    internal static ResultItem Item(string path, string name, bool folder, long? size, (int Start, int Length)? highlight,
        string? subtitle = null, int[]? matches = null, bool excluded = false, string? alias = null, bool browsable = true,
        string? completePath = null, string? rankedLowerIn = null, bool markFolder = false, int? folderStart = null)
    {
        var parent = Path.GetDirectoryName(path) ?? path;
        var sizeText = size is { } bytes ? Format.Size(bytes) + " · " : "";
        var shown = subtitle ?? $"{(folder ? "Folder" : "File")} · {sizeText}{parent}";
        return new ResultItem
        {
            Target = folder ? ResultTarget.Folder : ResultTarget.File,
            Id = KeyPrefix + path,
            Title = name.Length > 0 ? name : path,
            Subtitle = shown,
            FolderStart = folderStart ?? (markFolder && shown.EndsWith(parent, StringComparison.Ordinal) ? shown.Length - parent.Length : null),
            Glyph = folder ? "" : "",
            IconPath = path,
            UsageKey = KeyPrefix + path,
            AliasKey = KeyPrefix + path,
            LaunchTarget = path,
            MatchedAlias = alias,
            RankedLowerIn = rankedLowerIn,
            BrowsePath = folder && browsable ? path : null,
            CompletePath = completePath,
            FixedTitleMatches = matches ?? (highlight is { Length: > 0 } h && h.Start + h.Length <= name.Length
                ? Enumerable.Range(h.Start, h.Length).ToArray() : null),
            Actions = folder ? _ => ActionKits.Folder(path, excluded) : _ => ActionKits.File(path),
            Destination = folder ? null : Destinations.File(path),
            DestinationSource = "file",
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

        // What the user opened anywhere (Windows' Recent items), under its own header; newest first. Paths taken off with
        // Remove from Recent (home.hiddenRecent) stay off.
        var items = Opened.Items;
        var hidden = settings?.Current.Home.HiddenRecent is { Count: > 0 } paths ? paths.ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        for (int i = 0; i < items.Count; i++)
        {
            var (path, folder, opened, isUnchecked) = items[i];
            if (hidden is not null && hidden.Contains(path)) continue;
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

/// <summary>What GlazeIndex's latest answer was: complete, partial while it's still indexing, or none (not reachable).</summary>
internal enum FileIndexState { Ready, Indexing, Unreachable }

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
