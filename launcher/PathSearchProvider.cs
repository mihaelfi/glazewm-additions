namespace GlazeLauncher;

/// <summary>
/// The rows for a typed path (<see cref="TypedPath"/>), shared by the typed-path provider (All and <c>?</c>), the
/// <c>%</c> scope (<c>appdata%\Code</c>) and the folder-browse filter: the path itself, then the items of its folder that
/// complete the last name (<c>C:\Win</c> → Windows, WinSxS), from <see cref="PathChildren"/>. <c>%VAR% words</c> and
/// <c>~ words</c> search the file index inside that folder. Nothing here waits on a disk or a server: existence and
/// listings come from caches filled in the background, and <see cref="Changed"/> asks for a refresh when they arrive.
/// </summary>
internal sealed class PathRows
{
    public const int MaxChildren = 200;
    private const int ScopedLimit = 40;
    private const string WaitGlyph = "\uE916";
    private const string MissingGlyph = "\uE7BA";

    private readonly EnvironmentTable _env;
    private readonly PathChildren _children;
    private readonly PathExistence _existence;
    private readonly IndexClient? _index;
    private readonly Func<string?> _explorerFolder;
    private readonly Func<string, bool> _isNetwork;
    private readonly string? _home;
    private readonly Lock _gate = new();
    private (string Folder, string Words)? _scopedFor, _scopedWanted;
    private IReadOnlyList<IndexHit> _scoped = [];
    private string _scopedSort = FileQuery.ByScore;

    public PathRows(EnvironmentTable env, PathChildren children, PathExistence existence, IndexClient? index,
        Func<string?>? explorerFolder = null, Func<string, bool>? isNetwork = null, string? home = null)
    {
        _env = env;
        _children = children;
        _existence = existence;
        _index = index;
        _explorerFolder = explorerFolder ?? (() => null);
        _isNetwork = isNetwork ?? NetworkPath.Is;
        _home = home;
        children.Changed += () => Changed?.Invoke();
        existence.Changed += () => Changed?.Invoke();
    }

    /// <summary>A listing, an existence check or a folder search arrived (any thread).</summary>
    public event Action? Changed;

    public string Home => _home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>What <paramref name="text"/> means as a path; relative ones from <paramref name="relativeBase"/>, else the
    /// Explorer folder in front, else the profile.</summary>
    public TypedPathResult? Resolve(string text, string? relativeBase = null) =>
        TypedPath.Resolve(text, _env.ValueForPath, Home, relativeBase ?? _explorerFolder());

    /// <summary>The query is a typed path or a folder search (<c>%VAR% words</c>).</summary>
    public static bool Wants(string text) => TypedPath.LooksLikePath(text.Trim()) || TypedPath.SplitScoped(text, out _, out _);

    public List<ProviderResult> Search(string text, string? relativeBase = null)
    {
        text = text.Trim();
        if (TypedPath.SplitScoped(text, out var folder, out var words)) return InFolder(folder, words);
        return Resolve(text, relativeBase) is { } typed ? Rows(typed) : [];
    }

    /// <summary>The folder-browse filter: a typed path's rows (relative ones from the folder being browsed); null when
    /// the filter isn't a path.</summary>
    public List<ResultItem>? BrowseRows(string filter, string browsed)
    {
        filter = filter.Trim();
        if (!TypedPath.LooksLikePath(filter) || Resolve(filter, browsed) is not { } typed) return null;
        var rows = Rows(typed).Select(r => r.Item).ToList();
        foreach (var row in rows) row.Highlight("");
        return rows;
    }

    private List<ProviderResult> Rows(TypedPathResult typed)
    {
        var list = new List<ProviderResult>();
        bool network = _isNetwork(typed.Full);
        if (typed.Parent is null)
        {
            // A server or a share: never checked or listed here; Explorer opens it.
            list.Add(new ProviderResult(NetworkPlace(typed.Full), Self));
            return list;
        }

        var state = _existence.Get(typed.Full);
        bool self = state is PathState.Folder || state is PathState.File && !typed.ListsFolder;
        if (self) list.Add(new ProviderResult(ItemFor(typed.Full, NameOf(typed.Full), state == PathState.Folder, network, null,
            $"{(state == PathState.Folder ? "Folder" : "File")} · {typed.Full}"), Self));

        if (!typed.ListsFolder || state != PathState.Missing)
        {
            var items = _children.Get(typed.Parent);
            if (items is not null) AddChildren(list, items, typed, network, self);
        }

        if (list.Count == 0)
        {
            bool listed = _children.Get(typed.Parent) is not null;
            if (state == PathState.Missing && (typed.ListsFolder || listed))
                list.Add(new ProviderResult(Info("Not found", typed.Full, MissingGlyph), Self));
            else if (state is null || !listed)
                list.Add(new ProviderResult(Info("Looking…", typed.Full, WaitGlyph), Self));
        }
        return list;
    }

    private static readonly TextMatch Self = new(MatchQuality.Exact, 1000);

    private void AddChildren(List<ProviderResult> list, IReadOnlyList<PathChild> items, TypedPathResult typed, bool network, bool self)
    {
        var leaf = typed.Leaf;
        int added = 0;
        // Names that start with the typed part first, then names that contain it (folders first, then by name, as listed).
        for (int pass = 0; pass < (leaf.Length == 0 ? 1 : 2) && added < MaxChildren; pass++)
        {
            for (int i = 0; i < items.Count && added < MaxChildren; i++)
            {
                var child = items[i];
                // Hidden items only when their name is being typed from its start (~\AppD → AppData; not My Documents).
                if (child.Hidden && (leaf.Length == 0 || pass == 1)) continue;
                int at = leaf.Length == 0 ? 0 : child.Name.IndexOf(leaf, StringComparison.OrdinalIgnoreCase);
                if (pass == 0 ? at != 0 : at <= 0) continue;
                if (self && string.Equals(child.Path.TrimEnd('\\'), typed.Full.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                var matches = leaf.Length == 0 ? [] : Enumerable.Range(at, leaf.Length).ToArray();
                // A typed path is what's wanted: its completions outrank a window whose title happens to start the same.
                var match = pass == 0
                    ? new TextMatch(MatchQuality.Exact, 900 - added * 0.01)
                    : new TextMatch(MatchQuality.Substring, 600 - added * 0.01);
                list.Add(new ProviderResult(ItemFor(child.Path, child.Name, child.Folder, network, matches), match));
                added++;
            }
        }
    }

    private static ResultItem ItemFor(string path, string name, bool folder, bool network, int[]? matches, string? subtitle = null) =>
        FileSearchProvider.Item(path, name, folder, null, null, subtitle, matches ?? [], browsable: !network,
            completePath: folder && network ? path.TrimEnd('\\') + "\\" : null);

    private static string NameOf(string path) => Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;

    private static ResultItem NetworkPlace(string path) => new()
    {
        Target = ResultTarget.Path,
        Id = FileSearchProvider.KeyPrefix + path,
        Title = path,
        Subtitle = "Network location · Enter opens it in File Explorer",
        Glyph = "\uE968",
        UsageKey = FileSearchProvider.KeyPrefix + path,
        FixedTitleMatches = [],
        CompletePath = path + "\\",
        Actions = _ =>
        [
            ActionKits.OpenFolder("Open", path, () => Actions.OpenPath(path)),
            ActionKits.CopyPath(path),
        ],
    };

    private static ResultItem Info(string title, string path, string glyph) => new()
    {
        Target = ResultTarget.Info,
        Id = "path-info:" + path,
        Title = title,
        Subtitle = path,
        Glyph = glyph,
        UsageKey = "",
        FixedTitleMatches = [],
        Actions = _ => [new ResultAction(title, glyph, null, Flags: ActionFlags.Disabled)],
    };

    // ---- a file search inside a folder: "%appdata% code", "~ notes" ----

    private List<ProviderResult> InFolder(string token, string words)
    {
        var folder = token == "~" ? Home : TypedPath.Expand(token, _env.ValueForPath);
        if (_index is null || folder is null || !Path.IsPathFullyQualified(folder) || _isNetwork(folder)) return [];
        folder = folder.Length > 3 ? folder.TrimEnd('\\') : folder;
        var key = (folder, words.ToLowerInvariant());
        IReadOnlyList<IndexHit> hits;
        string sort;
        lock (_gate)
        {
            if (_scopedFor != key && _scopedWanted != key)
            {
                _scopedWanted = key;
                _ = LoadInFolderAsync(key);
            }
            hits = _scopedFor == key ? _scoped : [];
            sort = _scopedFor == key ? _scopedSort : FileQuery.ByScore;
        }
        var list = new List<ProviderResult>(hits.Count);
        foreach (var hit in hits)
        {
            if (hit.Hidden) continue;
            var parent = Path.GetDirectoryName(hit.Path) ?? "";
            var inside = parent.Length > folder.TrimEnd('\\').Length ? parent[(folder.TrimEnd('\\').Length + 1)..] : "";
            var subtitle = $"{(hit.Folder ? "Folder" : "File")} · in {token}{(inside.Length > 0 ? "\\" + inside : "")}";
            // The words GlazeIndex found in the folders under the typed one are marked there (not in the typed folder itself).
            var item = FileSearchProvider.Item(hit.Path, hit.Name, hit.Folder, null, hit.Highlight, subtitle,
                folderStart: inside.Length > 0 ? subtitle.Length - inside.Length : null);
            // Sorted by size or date (sort:size, or filters only): GlazeIndex's order stays.
            list.Add(new ProviderResult(item, new TextMatch(MatchQuality.Substring, 300 + Math.Clamp(hit.Score, 0, 1200) / 4.0),
                SortedAt: sort == FileQuery.ByScore ? null : list.Count));
        }
        return list;
    }

    private async Task LoadInFolderAsync((string Folder, string Words) key)
    {
        IndexReply? reply = null;
        try { reply = await _index!.SearchInAsync(key.Folder, key.Words, ScopedLimit).ConfigureAwait(false); }
        catch (Exception e) { Log.Error("folder search (typed path)", e); }
        lock (_gate)
        {
            if (_scopedWanted != key) return; // the user moved on
            _scopedFor = key;
            _scoped = reply?.Hits ?? [];
            _scopedSort = reply?.SortFor(key.Words) ?? FileQuery.ByScore;
            _scopedWanted = null;
        }
        Changed?.Invoke();
    }
}

/// <summary>Typed paths in All and in Files (<c>?</c>): <c>C:\Win</c>, <c>\\server\share</c>, <c>~\Docs</c>, <c>.\</c>,
/// <c>%VAR%\sub</c> (when the <c>%</c> scope is off, or in <c>?</c>), and <c>~ words</c> / <c>%VAR% words</c>.</summary>
internal sealed class PathSearchProvider(PathRows rows, EnvironmentTable env) : IRefreshableSearchProvider
{
    public int Priority => 0;
    public ResultKind Kind => ResultKind.Path;
    public string SettingKey => ProviderSwitches.PathsKey;

    public Task RefreshAsync(WmSnapshot snapshot) => env.RefreshAsync();

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.IsHome || !PathRows.Wants(context.TypedText)) return [];
        return rows.Search(context.TypedText);
    }
}

/// <summary>
/// The <c>%</c> scope: environment variables (user, machine, session and the launcher's own) and well-known folders,
/// matched by name (<c>%user</c> → USERPROFILE, USERNAME…; <c>%appd</c> → APPDATA, LOCALAPPDATA), and in the scope by value
/// too. A path value shows whether it exists; Enter opens it, → browses it. Other values: Enter copies. Secrets
/// (<see cref="EnvSecrets"/>) are masked, never matched by value, and copying one asks for a second Enter and keeps it out
/// of clipboard history. <c>appdata%\Code</c> and <c>appdata% code</c> are typed paths (<see cref="PathRows"/>).
/// </summary>
internal sealed class EnvSearchProvider(EnvironmentTable env, PathRows rows, PathExistence existence, Func<string, bool>? isNetwork = null)
    : IRefreshableSearchProvider, IAliasTargets
{
    public const string KeyPrefix = "env:";
    private const string FolderGlyph = "\uE8B7";
    private const string VariableGlyph = "\uE943";
    private const string SecretGlyph = "\uE72E";
    public const string Masked = "•••••••• hidden: the name looks like a secret";

    private readonly Func<string, bool> _isNetwork = isNetwork ?? NetworkPath.Is;

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Env;
    public string SettingKey => ProviderSwitches.EnvKey;

    public Task RefreshAsync(WmSnapshot snapshot) => env.RefreshAsync();

    /// <summary>An alias's target: <c>%NAME%</c>, or a well-known folder's name.</summary>
    public string? DescribeAlias(string key)
    {
        if (!key.StartsWith(KeyPrefix, StringComparison.Ordinal)) return null;
        var rest = key[KeyPrefix.Length..];
        if (rest.StartsWith("folder:", StringComparison.Ordinal))
            return env.Folders.FirstOrDefault(f => f.Name == rest["folder:".Length..])?.Name;
        return env.Variables.FirstOrDefault(v => v.Name == rest) is { } v ? $"%{v.Name}%" : null;
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null && context.IsHome) return [];
        bool scope = context.Scope == SearchScope.Env;
        var text = context.TypedText.Trim();
        if (scope)
        {
            // The chip took the first %: "appdata%\Code" and "appdata% code" are a path and a folder search.
            int close = text.IndexOf('%');
            if (close > 0 && close < text.Length - 1) return rows.Search("%" + text);
            text = text.Trim('%');
        }
        else if (text.Contains('%') || TypedPath.LooksLikePath(text)) return [];
        return Matches(context, text, scope);
    }

    private List<ProviderResult> Matches(SearchContext context, string text, bool scope)
    {
        var byName = new List<ProviderResult>();
        var byValue = new List<ProviderResult>();
        bool home = text.Length == 0;
        if (home && !context.IsHome) return byName; // just "%%"
        var terms = home ? SearchTerms.Empty : new SearchTerms(text.ToLowerInvariant(), context.Query.Loose);
        foreach (var v in env.Variables)
        {
            var key = KeyPrefix + v.Name;
            if (!Matches(context, terms, home, key, v.Name, v.Secret ? null : v.Value, scope, out var match, out var positions, out bool value,
                    out var alias))
                continue;
            (value ? byValue : byName).Add(new ProviderResult(Row(v, positions, value, alias), match));
        }
        foreach (var folder in env.Folders)
        {
            var key = KeyPrefix + "folder:" + folder.Name;
            if (!Matches(context, terms, home, key, folder.Name, scope ? folder.Path : null, scope, out var match, out var positions, out bool value,
                    out var alias))
                continue;
            var state = existence.Get(folder.Path);
            if (state == PathState.Missing) continue;
            (value ? byValue : byName).Add(new ProviderResult(FolderRow(folder, key, state, positions, value, alias), match));
        }
        // Values only when no name matches: "%user" would otherwise list every path under C:\Users; "%roaming" finds APPDATA.
        return byName.Count > 0 ? byName : byValue;
    }

    private static bool Matches(SearchContext context, SearchTerms terms, bool home, string key, string name, string? value, bool scope,
        out TextMatch match, out int[] positions, out bool byValue, out string? alias)
    {
        match = default;
        positions = [];
        byValue = false;
        alias = null;
        if (home) return context.ListAll || context.Recents.ContainsKey(key);
        match = Fuzzy.Match(terms, name);
        if (match.Found && context.Hides(match)) match = default;
        if (scope && value is not null && !match.Found)
        {
            var inValue = Fuzzy.Match(terms, value, subsequence: false);
            inValue = inValue with { Score = inValue.Score - 60 };
            if (inValue.Quality > MatchQuality.Subsequence) { match = inValue; byValue = true; }
        }
        var named = context.WithAlias(key, match, out alias);
        if (alias is not null) { match = named; byValue = false; positions = []; return true; }
        if (!match.Found) return false;
        if (!byValue) positions = Fuzzy.FindPositions(terms, name) ?? [];
        return true;
    }

    /// <summary>A path value: one fully qualified path (not a list such as PATH).</summary>
    internal static bool IsPathValue(string value) =>
        !value.Contains(';') && value.IndexOfAny(['<', '>', '|', '"', '?', '*']) < 0 && Path.IsPathFullyQualified(value.Trim());

    private ResultItem Row(EnvVar v, int[] positions, bool byValue, string? alias)
    {
        var value = v.Value.Trim();
        bool pathLike = !v.Secret && IsPathValue(value);
        var state = pathLike ? existence.Get(value) : null;
        bool network = pathLike && _isNetwork(value);
        var suffix = state switch
        {
            PathState.Folder => " · folder",
            PathState.File => " · file",
            PathState.Missing => " · not found",
            _ => "",
        };
        return new ResultItem
        {
            Id = KeyPrefix + v.Name,
            Title = $"%{v.Name}%",
            Subtitle = v.Secret ? Masked : value + suffix,
            SubtitleMatchStart = byValue ? 0 : null,
            Badge = v.Badge,
            Glyph = v.Secret ? SecretGlyph : state == PathState.Folder ? FolderGlyph : VariableGlyph,
            IconPath = state is PathState.Folder or PathState.File && !network ? value : null,
            UsageKey = KeyPrefix + v.Name,
            AliasKey = KeyPrefix + v.Name,
            MatchedAlias = alias,
            FixedTitleMatches = byValue ? null : positions.Select(p => p + 1).ToArray(),
            BrowsePath = state == PathState.Folder && !network ? value : null,
            CompletePath = state == PathState.Folder && network ? value.TrimEnd('\\') + "\\" : null,
            Actions = _ => EnvActions.For(v, value, state, network),
            LaunchTarget = state is PathState.Folder or PathState.File ? value : null,
        };
    }

    private ResultItem FolderRow(ShellFolder folder, string key, PathState? state, int[] positions, bool byValue, string? alias)
    {
        bool network = _isNetwork(folder.Path);
        return new ResultItem
        {
            Id = key,
            Target = ResultTarget.Folder,
            Title = folder.Name,
            Subtitle = "Folder · " + folder.Path,
            SubtitleMatchStart = byValue ? "Folder · ".Length : null,
            Badge = "folder",
            Glyph = FolderGlyph,
            IconPath = network ? null : folder.Path,
            UsageKey = key,
            AliasKey = key,
            MatchedAlias = alias,
            FixedTitleMatches = byValue ? null : positions,
            BrowsePath = state == PathState.Folder && !network ? folder.Path : null,
            Actions = _ => EnvActions.ForFolder(folder.Path, network),
            LaunchTarget = folder.Path,
        };
    }
}

/// <summary>The actions of the <c>%</c> scope's rows.</summary>
internal static class EnvActions
{
    private const string CopyGlyph = "\uE8C8";
    private const string EditGlyph = "\uE70F";

    public static IReadOnlyList<ResultAction> For(EnvVar v, string value, PathState? state, bool network)
    {
        var list = new List<ResultAction>(8);
        if (state == PathState.Folder)
        {
            list.Add(ActionKits.OpenFolder("Open", value, () => Actions.OpenPath(value)));
            list.AddRange(ActionKits.FolderWith(value));
            list.Add(CopyValue(v));
            list.Add(CopyName(v));
            if (!network) list.Add(ActionKits.ShellMenu(value, "Open shell here", mainShortcuts: true));
            list.Add(ActionKits.ShowInFolder(value));
        }
        else if (state == PathState.File)
        {
            list.AddRange(ActionKits.File(value));
            list.Add(CopyName(v));
        }
        else
        {
            list.Add(CopyValue(v));
            list.Add(CopyName(v));
        }
        list.Add(Edit());
        return list;
    }

    public static IReadOnlyList<ResultAction> ForFolder(string path, bool network)
    {
        var list = new List<ResultAction>(5) { ActionKits.OpenFolder("Open", path, () => Actions.OpenPath(path)) };
        list.AddRange(ActionKits.FolderWith(path));
        if (!network) list.Add(ActionKits.ShellMenu(path, "Open shell here", mainShortcuts: true));
        list.Add(ActionKits.CopyPath(path));
        return list;
    }

    /// <summary>Copies the value. A secret's needs a second Enter, its value is never shown as the detail, and the copy
    /// is marked private so no clipboard history (the launcher's or Windows') keeps it.</summary>
    internal static ResultAction CopyValue(EnvVar v) => v.Secret
        ? new ResultAction("Copy value", CopyGlyph, () => { Actions.CopyPrivateText(v.Value); return Task.CompletedTask; },
            Detail: "hidden", ConfirmTitle: ConfirmText.Again($"copy the secret value of {v.Name}"),
            Flags: ActionFlags.Confirm | ActionFlags.NoUsage, Glance: "Copy value")
        : new ResultAction("Copy value", CopyGlyph, () => { Actions.CopyText(v.Value); return Task.CompletedTask; },
            Detail: v.Value, Glance: "Copy value");

    private static ResultAction CopyName(EnvVar v)
    {
        var name = $"%{v.Name}%";
        return new ResultAction($"Copy {name}", CopyGlyph, () => { Actions.CopyText(name); return Task.CompletedTask; },
            Flags: ActionFlags.NoUsage);
    }

    private static ResultAction Edit() => new("Edit environment variables", EditGlyph, () =>
        new ShellSettingsOpener().Open(SettingsPages.All.First(p => p.Id == "envvars"), elevated: false),
        Detail: "Windows' dialog", Flags: ActionFlags.NoUsage);
}
