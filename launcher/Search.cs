using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>A built-in action (GlazeWM command, script, or launcher control).</summary>
internal sealed record LauncherCommand(string Title, string Subtitle, string Glyph, string? WmCommand, string? Internal = null)
{
    public string UsageKey => "cmd:" + Title;
}

/// <summary>What a provider returns; decides its section and which scopes show it.</summary>
internal enum ResultKind { App, Window, Tab, File, Command, Workspace, ExplorerTab, Favorite, Shortcut, Key, Clipboard }

/// <summary>The chip under the search box: everything, or one kind of result.</summary>
internal enum SearchScope { All, Apps, Windows, Tabs, Files, Commands, Keys, Clipboard }

internal static class Scopes
{
    /// <summary>The chips in order, with the prefix that selects each (PowerToys Run's keywords where they fit:
    /// <c>.</c> programs, <c>&lt;</c> Window Walker, <c>?</c> file search; <c>&gt;</c> commands as in VS Code; <c>^</c> tabs,
    /// which PowerToys doesn't have; <c>!</c> the keyboard-shortcut cheat sheet; <c>"</c> clipboard history, "quoted" text).</summary>
    public static readonly (SearchScope Scope, string Name, char? Prefix, string Placeholder)[] List =
    [
        (SearchScope.All, "All", null, "Apps, windows, files, commands…   @3 → workspace 3"),
        (SearchScope.Apps, "Apps", '.', "Search apps…"),
        (SearchScope.Windows, "Windows", '<', "Search open windows and tabs…"),
        (SearchScope.Tabs, "Tabs", '^', "Search browser and Explorer tabs…"),
        (SearchScope.Files, "Files", '?', "Search files and folders…"),
        (SearchScope.Commands, "Commands", '>', "Search commands…"),
        (SearchScope.Keys, "Keys", '!', "Search GlazeWM and launcher keys…"),
        (SearchScope.Clipboard, "Clipboard", '"', "Search clipboard history…"),
    ];

    public static SearchScope? ForPrefix(char c) =>
        List.FirstOrDefault(s => s.Prefix == c) is { Prefix: not null } hit ? hit.Scope : null;

    public static string Placeholder(SearchScope scope) => List.First(s => s.Scope == scope).Placeholder;

    private static readonly Dictionary<SearchScope, string> LegendNames = new()
    {
        [SearchScope.Apps] = "apps",
        [SearchScope.Windows] = "windows and tabs",
        [SearchScope.Tabs] = "tabs",
        [SearchScope.Files] = "files",
        [SearchScope.Commands] = "commands",
        [SearchScope.Keys] = "keys",
        [SearchScope.Clipboard] = "clipboard",
    };

    /// <summary>The footer of an empty All scope: the prefixes of the scopes that are available (plugin scopes from
    /// <paramref name="extra"/>, by their chip name).</summary>
    public static string HomeFooter(IEnumerable<SearchScope> available, IEnumerable<ScopeInfo>? extra = null)
    {
        var parts = new List<string> { "Type to search" };
        foreach (var (scope, _, prefix, _) in List)
            if (prefix is { } p && available.Contains(scope)) parts.Add($"{p} {LegendNames[scope]}");
        foreach (var info in extra ?? [])
            if (info.Prefix is { } p && available.Contains(info.Scope)) parts.Add($"{p} {info.Name}");
        parts.Add("Ctrl+Tab scope");
        parts.Add("Esc close");
        return string.Join("   ", parts);
    }

    /// <summary>The Windows scope (<c>&lt;</c>) covers everything already open: windows, browser tabs and Explorer tabs. The
    /// Tabs scope (<c>^</c>) covers both kinds of tab and browser favorites; Files (<c>?</c>) files, folders and the
    /// shortcut folders' contents.</summary>
    public static bool Includes(SearchScope scope, ResultKind kind) => scope switch
    {
        SearchScope.All => true,
        SearchScope.Apps => kind == ResultKind.App,
        SearchScope.Windows => kind is ResultKind.Window or ResultKind.Tab or ResultKind.ExplorerTab,
        SearchScope.Tabs => kind is ResultKind.Tab or ResultKind.ExplorerTab or ResultKind.Favorite,
        SearchScope.Files => kind is ResultKind.File or ResultKind.Shortcut,
        SearchScope.Commands => kind == ResultKind.Command,
        SearchScope.Keys => kind == ResultKind.Key,
        SearchScope.Clipboard => kind == ResultKind.Clipboard,
        // A plugin search's scope shows exactly that search (PluginKinds gives both the same number).
        _ => PluginKinds.IsPlugin(scope) && (int)kind == (int)scope,
    };
}

/// <summary>A scope chip: its name, prefix and the search box's placeholder.</summary>
internal sealed record ScopeInfo(SearchScope Scope, string Name, char? Prefix, string Placeholder);

/// <summary>A provider with a scope chip and a section of its own, known only at run time (a plugin search).</summary>
internal interface IScopedProvider : ISearchProvider
{
    ScopeInfo ScopeInfo { get; }
    /// <summary>The section header in All.</summary>
    string SectionTitle { get; }
    /// <summary>Rows in All; 0 keeps it out of All.</summary>
    int SectionSize { get; }
    /// <summary>The latest query had more results than were asked for ("Show more").</summary>
    bool HasMore { get; }
}

/// <summary>
/// Scopes and kinds for plugin searches. <see cref="SearchScope"/> and <see cref="ResultKind"/> are enums for the built-in
/// ones; a plugin search gets one number above <see cref="Base"/>, used as both its scope and its kind, stable for the
/// process's life (by "plugin id:search id").
/// </summary>
internal static class PluginKinds
{
    public const int Base = 1000;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Numbers = new(StringComparer.Ordinal);
    private static int _next = Base;

    public static int For(string key) => Numbers.GetOrAdd(key, _ => Interlocked.Increment(ref _next));
    public static bool IsPlugin(SearchScope scope) => (int)scope > Base;
    public static bool IsPlugin(ResultKind kind) => (int)kind > Base;
}

/// <summary>A result's own icon source (<see cref="ResultItem.PreferredIcon"/>).</summary>
/// <param name="Cached">The icon if it's already known (called on the UI thread; must not block).</param>
/// <param name="Request">Looks it up in the background; calls back on any thread, only when one is found.</param>
internal sealed record ResultIcon(Func<ImageSource?> Cached, Action<Action<ImageSource>> Request);

internal sealed class ResultItem : INotifyPropertyChanged
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public string Badge { get; init; } = "";
    /// <summary>The badge names the current workspace (a window here): drawn as the highlighted chip.</summary>
    public bool BadgeHere { get; init; }
    public string Glyph { get; init; } = "";
    public required string UsageKey { get; init; }
    /// <summary>What this result can do, built on demand. The first action is the default (Enter).</summary>
    public required Func<ActionContext, IReadOnlyList<ResultAction>> Actions { get; init; }
    public string? IconPath { get; init; }
    public Guid? IconFolderId { get; init; }
    /// <summary>The app this result lives in (the browser of a tab), drawn as a small badge on the icon's bottom-right
    /// corner. Any result kind can set it; null for no badge.</summary>
    public string? SourceIconPath { get; init; }
    /// <summary>An icon the provider looks up itself (a browser tab's site icon). It replaces the glyph (or
    /// <see cref="IconPath"/>'s icon) once found; until then the row shows those as before.</summary>
    public ResultIcon? PreferredIcon { get; init; }
    public int? SubtitleMatchStart { get; init; }
    /// <summary>The user's alias that found this result; shown as a tag after the title, which isn't highlighted then.</summary>
    public string? MatchedAlias { get; init; }
    /// <summary>Title positions the provider already knows (GlazeIndex matches words anywhere in a path, which the
    /// local matcher can't reproduce); used instead of matching the query again.</summary>
    public int[]? FixedTitleMatches { get; init; }
    /// <summary>A folder → can open inside the launcher (folder browsing).</summary>
    public string? BrowsePath { get; init; }
    /// <summary>A section header in the mixed results: not selectable, no actions.</summary>
    public bool IsHeader { get; init; }
    /// <summary>A "Show all …" row: Enter switches to this scope.</summary>
    public SearchScope? ScopeLink { get; init; }
    /// <summary>Keycaps at the right of the row (a cheat-sheet row's key combinations, <see cref="KeyEntry.KeycapText"/>),
    /// in place of the badge.</summary>
    public string Keys { get; init; } = "";

    public Visibility RowVisibility => IsHeader ? Visibility.Collapsed : Visibility.Visible;
    public Visibility HeaderVisibility => IsHeader ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeysVisibility => Keys.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static ResultItem Header(string title, string hint = "") => new()
    {
        Id = "header:" + title,
        Title = title,
        Subtitle = hint,
        UsageKey = "",
        IsHeader = true,
        Actions = _ => [],
    };

    private int[]? _titleMatches;
    private int[]? _subtitleMatches;
    private int[]? _aliasMatches;

    public HighlightedText TitleText => _armedTitle is { } armed ? new(armed, null) : new(Title, _titleMatches);

    private string? _armedTitle;
    /// <summary>Set after the first Enter on an action that needs a second (<see cref="ResultConfirmation"/>): the row
    /// reads this instead of its title, in the danger colour. Null when not armed.</summary>
    public string? ArmedTitle
    {
        get => _armedTitle;
        set
        {
            if (_armedTitle == value) return;
            _armedTitle = value;
            PropertyChanged?.Invoke(this, new(nameof(ArmedTitle)));
            PropertyChanged?.Invoke(this, new(nameof(IsArmed)));
            PropertyChanged?.Invoke(this, new(nameof(TitleText)));
        }
    }

    public bool IsArmed => _armedTitle is not null;
    public HighlightedText SubtitleText => new(Subtitle, _subtitleMatches, SubtitleMatchStart ?? 0);
    public HighlightedText AliasText => new(MatchedAlias ?? "", _aliasMatches);

    public void Highlight(string query)
    {
        if (FixedTitleMatches is { } fixedMatches)
            _titleMatches = fixedMatches;
        else if (MatchedAlias is { } alias)
            _aliasMatches = Fuzzy.FindPositions(query, alias);
        else if (SubtitleMatchStart is { } start)
            _subtitleMatches = Fuzzy.FindPositions(query, Subtitle[start..]);
        else
            _titleMatches = Fuzzy.FindPositions(query, Title);
    }

    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
            PropertyChanged?.Invoke(this, new(nameof(GlyphVisibility)));
        }
    }

    private ImageSource? _sourceIcon;
    /// <summary>The loaded <see cref="SourceIconPath"/> icon.</summary>
    public ImageSource? SourceIcon
    {
        get => _sourceIcon;
        set
        {
            _sourceIcon = value;
            PropertyChanged?.Invoke(this, new(nameof(SourceIcon)));
            PropertyChanged?.Invoke(this, new(nameof(SourceIconVisibility)));
        }
    }

    public Visibility SourceIconVisibility => SourceIcon is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility SubtitleVisibility => Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AliasVisibility => MatchedAlias is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GlyphVisibility => Icon is null && Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string _enterHint = "";
    /// <summary>What Enter does ("↵ Switch to ws 31"), set by the window on the selected row only, so unselected rows
    /// never build their actions.</summary>
    public string EnterHint
    {
        get => _enterHint;
        set
        {
            if (_enterHint == value) return;
            _enterHint = value;
            PropertyChanged?.Invoke(this, new(nameof(EnterHint)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Parsed query: free text plus an optional "@N" workspace target.</summary>
internal readonly record struct Query(string Text, string? WorkspaceToken)
{
    private static readonly Regex Target = new(@"(?:^|\s)@(\d{1,2})(?=\s|$)", RegexOptions.Compiled);

    public static Query Parse(string raw)
    {
        var m = Target.Match(raw);
        if (!m.Success) return new Query(raw.Trim(), null);
        var text = (raw[..m.Index] + " " + raw[(m.Index + m.Length)..]).Trim();
        return new Query(text, m.Groups[1].Value);
    }
}

internal enum MatchQuality { None, Subsequence, Substring, Initials, WordStart, Strong, Exact }

internal readonly record struct TextMatch(MatchQuality Quality, double Score) : IComparable<TextMatch>
{
    public bool Found => Quality != MatchQuality.None;

    public int CompareTo(TextMatch other) => Quality == other.Quality
        ? Score.CompareTo(other.Score)
        : Quality.CompareTo(other.Quality);
}

internal static class Fuzzy
{
    /// <summary>Matches text against a nonempty, lower-case query.</summary>
    public static TextMatch Match(string query, string text, Span<int> positions = default)
    {
        if (query.Length == 0 || query.Length > text.Length) return default;
        var t = text.ToLowerInvariant();

        int idx = t.IndexOf(query, StringComparison.Ordinal);
        if (idx == 0)
        {
            RecordRange(positions, idx);
            return new(query.Length == t.Length ? MatchQuality.Exact : MatchQuality.Strong,
                1000 - Math.Min(t.Length - query.Length, 100));
        }
        if (idx > 0)
        {
            bool wordStart = !char.IsLetterOrDigit(t[idx - 1]) || (char.IsUpper(text[idx]) && char.IsLower(text[idx - 1]));
            if (wordStart)
            {
                int end = idx + query.Length;
                bool wordEnd = end == t.Length || !char.IsLetterOrDigit(t[end]);
                RecordRange(positions, idx);
                return new(wordEnd ? MatchQuality.Strong : MatchQuality.WordStart,
                    (wordEnd ? 950 : 850) - Math.Min(idx, 50));
            }
        }

        if (MatchesInitials(query, text, positions)) return new(MatchQuality.Initials, 780);
        if (idx > 0)
        {
            RecordRange(positions, idx);
            return new(MatchQuality.Substring, 600 - Math.Min(idx, 100));
        }

        // Subsequence: every query char in order; reward consecutive runs and word starts.
        double score = 300;
        int ti = 0, run = 0;
        for (int i = 0; i < query.Length; i++)
        {
            int found = t.IndexOf(query[i], ti);
            if (found < 0) return default;
            if (!positions.IsEmpty) positions[i] = found;
            if (found == ti && ti > 0) { run++; score += 8 * run; } else { run = 0; score -= Math.Min(found - ti, 20); }
            if (found == 0 || !char.IsLetterOrDigit(t[found - 1])) score += 15;
            ti = found + 1;
        }
        return new(MatchQuality.Subsequence, Math.Max(score, 1));
    }

    public static int[]? FindPositions(string query, string text)
    {
        if (query.Length == 0 || query.Length > text.Length) return null;
        Span<int> positions = query.Length <= 128 ? stackalloc int[query.Length] : new int[query.Length];
        return Match(query, text, positions).Found ? positions.ToArray() : null;
    }

    private static void RecordRange(Span<int> positions, int start)
    {
        for (int i = 0; i < positions.Length; i++) positions[i] = start + i;
    }

    private static bool MatchesInitials(string query, string text, Span<int> positions)
    {
        if (query.Length > 64) return false;

        int matched = 0;
        bool previousSeparator = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool separator = !char.IsLetterOrDigit(c);
            bool camel = i > 0 && char.IsUpper(c) && char.IsLower(text[i - 1]);
            if (!separator && (previousSeparator || camel))
            {
                if (char.ToLowerInvariant(c) != query[matched]) return false;
                if (!positions.IsEmpty) positions[matched] = i;
                if (++matched == query.Length) return true;
            }
            previousSeparator = separator;
        }
        return false;
    }
}

/// <summary>Merges provider results with one ranking policy. <paramref name="settings"/> (optional) supplies the
/// provider switches, section sizes, home-screen limits and ranking option; without it, the defaults apply.</summary>
internal sealed class SearchEngine(IReadOnlyList<ISearchProvider> providers, UsageStore usage, AliasBook aliases,
    SettingsStore? settings = null, Func<IReadOnlyList<ISearchProvider>>? dynamicProviders = null)
{
    private static readonly LauncherSettings Defaults = new();

    private LauncherSettings Options => settings?.Current ?? Defaults;

    /// <summary>The compiled-in providers, then the ones that come and go (plugin searches, <paramref name="dynamicProviders"/>).</summary>
    private IReadOnlyList<ISearchProvider> Providers =>
        dynamicProviders?.Invoke() is { Count: > 0 } extra ? [.. providers, .. extra] : providers;

    private IEnumerable<IScopedProvider> Scoped => dynamicProviders?.Invoke().OfType<IScopedProvider>() ?? [];

    /// <summary>Refreshes the caches of the providers that are on (a provider switched off costs nothing), each on its
    /// own: <paramref name="refreshed"/> is called (on any thread) as soon as one of them is done, so a slow provider
    /// (a busy browser's accessibility tree) never holds back the others' results. A provider that fails is logged and
    /// skipped; the returned task never faults.</summary>
    public Task RefreshAsync(WmSnapshot snapshot, Action? refreshed = null)
    {
        var switches = Options.Search.Providers;
        return Task.WhenAll(Providers.OfType<IRefreshableSearchProvider>()
            .Where(provider => switches.IsOn(provider.SettingKey))
            .Select(provider => RefreshOne(provider, snapshot, refreshed)));
    }

    private static async Task RefreshOne(IRefreshableSearchProvider provider, WmSnapshot snapshot, Action? refreshed)
    {
        try { await provider.RefreshAsync(snapshot); }
        catch (Exception e)
        {
            Log.Error($"search provider refresh ({provider.GetType().Name})", e);
            return;
        }
        refreshed?.Invoke();
    }

    /// <summary>The scope chips to offer: All, each scope with at least one provider switched on, then the plugin scopes.</summary>
    public IReadOnlyList<SearchScope> AvailableScopes()
    {
        var switches = Options.Search.Providers;
        var all = Providers;
        return Scopes.List.Select(s => s.Scope)
            .Where(scope => scope == SearchScope.All || all.Any(provider => provider.Kind != ResultKind.Workspace
                && Scopes.Includes(scope, provider.Kind) && switches.IsOn(provider.SettingKey) && provider.Offers))
            .Concat(Scoped.Where(p => p.Offers).Select(p => p.ScopeInfo.Scope))
            .ToList();
    }

    /// <summary>Every scope chip there is (built-in, then plugin), whether or not it's available now.</summary>
    public IReadOnlyList<ScopeInfo> ScopeList() =>
        [.. Scopes.List.Select(s => new ScopeInfo(s.Scope, s.Name, s.Prefix, s.Placeholder)), .. Scoped.Select(p => p.ScopeInfo)];

    /// <summary>A scope's chip, or All's when it's gone (a plugin that disconnected).</summary>
    public ScopeInfo Info(SearchScope scope) => ScopeList().FirstOrDefault(s => s.Scope == scope) ?? ScopeList()[0];

    /// <summary>The scope a prefix typed first selects, built-in or plugin.</summary>
    public SearchScope? ForPrefix(char c) =>
        Scopes.ForPrefix(c) ?? Scoped.FirstOrDefault(p => p.ScopeInfo.Prefix == c)?.ScopeInfo.Scope;

    /// <summary>The plugin scopes' chips (for the home footer).</summary>
    public IReadOnlyList<ScopeInfo> PluginScopes() => Scoped.Select(p => p.ScopeInfo).ToList();

    /// <summary>Rows a provider gets in All: its own size for a plugin search, the settings' for the rest.</summary>
    private static int SectionSize(ISearchProvider provider, SectionSizes sizes) =>
        provider is IScopedProvider scoped ? scoped.SectionSize : sizes.For(provider.Kind);

    private const int MaxListed = 400;

    /// <summary>Sections of the mixed results, in order; how many rows each shows before "Show all" is a setting
    /// (<see cref="SectionSizes"/>).</summary>
    private static readonly (ResultKind Kind, string Name, SearchScope Scope)[] Sections =
    [
        (ResultKind.Window, "Windows", SearchScope.Windows),
        (ResultKind.App, "Apps", SearchScope.Apps),
        (ResultKind.Shortcut, "Shortcuts", SearchScope.Files),
        (ResultKind.Tab, "Browser tabs", SearchScope.Tabs),
        (ResultKind.Favorite, "Favorites", SearchScope.Tabs),
        (ResultKind.ExplorerTab, "Explorer tabs", SearchScope.Tabs),
        (ResultKind.Command, "Commands", SearchScope.Commands),
        (ResultKind.File, "Files and folders", SearchScope.Files),
        (ResultKind.Key, "Keys", SearchScope.Keys),
        (ResultKind.Clipboard, "Clipboard", SearchScope.Clipboard),
    ];

    /// <summary>
    /// The rows for a query. In the All scope with text, the best match comes first as the top hit, then a section per
    /// kind of result with a few rows each and a "Show all" row that opens that scope. In one scope, everything matching
    /// is ranked in one list, and an empty query lists all of it. Header rows (<see cref="ResultItem.IsHeader"/>) are
    /// part of the list.
    /// </summary>
    public List<ResultItem> Search(Query query, WmSnapshot wm, SearchScope scope = SearchScope.All)
    {
        query = query with { Text = query.Text.ToLowerInvariant() };
        var options = Options;
        var sizes = options.Search.SectionSizes;
        var switches = options.Search.Providers;
        bool openFirst = options.Search.OpenWindowsFirst;
        var currentWs = wm.FocusedWorkspace?.Name;
        bool home = query.Text.Length == 0;
        var recents = home
            ? usage.Top(currentWs, int.MaxValue).ToDictionary(entry => entry.Key, entry => entry.Score)
            : [];
        var context = new SearchContext(query, wm, recents, home ? AliasBook.NoHits : aliases.Match(query.Text), scope);

        var results = new List<(ProviderResult Result, double Score, ResultKind Kind)>(64);
        var pinned = new List<ResultItem>();
        var all = Providers;
        foreach (var provider in all)
        {
            if (!Scopes.Includes(scope, provider.Kind) || !switches.IsOn(provider.SettingKey)) continue;
            // Section size 0: that kind shows only through its own scope, never in All (not even the home screen).
            if (scope == SearchScope.All && SectionSize(provider, sizes) == 0) continue;
            IEnumerable<ProviderResult> found;
            // A plugin's provider must never break the search (its data comes from another program).
            if (provider is IScopedProvider)
            {
                try { found = provider.Search(context).ToList(); }
                catch (Exception e)
                {
                    Log.Error($"search provider {provider.GetType().Name} ({provider.Kind})", e);
                    continue;
                }
            }
            else found = provider.Search(context);
            foreach (var result in found)
            {
                if (result.Pinned) pinned.Add(result.Item);
                else if (home || result.Match.Found)
                {
                    double score = home
                        ? (result.HomeSection is null ? recents.GetValueOrDefault(result.Item.UsageKey) : result.HomeRank)
                        : result.Match.Score + provider.Priority + UsageBoost(result.Item.UsageKey, currentWs);
                    results.Add((result, score, provider.Kind));
                }
            }
        }

        if (home && scope == SearchScope.All)
        {
            var recentItems = results.Where(entry => entry.Result.TargetWindow is null && entry.Result.HomeSection is null && entry.Score > 0)
                .OrderByDescending(entry => entry.Score)
                .Take(options.Home.Recent).Select(entry => entry.Result.Item).ToList();
            // Provider sections such as "Recently opened" (Windows' Recent items), without what Recent already shows.
            var shownIds = recentItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var homeSections = results.Where(entry => entry.Result.HomeSection is not null && !shownIds.Contains(entry.Result.Item.Id))
                .GroupBy(entry => entry.Result.HomeSection!)
                .Select(group => (Name: group.Key, Items: group.OrderByDescending(entry => entry.Score)
                    .Take(options.Home.RecentlyOpened).Select(entry => entry.Result.Item).ToList()))
                .ToList();
            var openItems = results.Where(entry => entry.Result.TargetWindow is not null)
                .OrderByDescending(entry => OpenPriority(entry.Result.TargetWindow, currentWs))
                .ThenBy(entry => entry.Result.TargetWindow?.WorkspaceName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(options.Home.OpenWindows).Select(entry => entry.Result.Item).ToList();
            var rows = pinned;
            if (recentItems.Count > 0) rows.AddRange([ResultItem.Header("Recent"), .. recentItems]);
            foreach (var (name, items) in homeSections)
                if (items.Count > 0) rows.AddRange([ResultItem.Header(name, "? for all"), .. items]);
            if (openItems.Count > 0) rows.AddRange([ResultItem.Header("Open windows"), .. openItems]);
            return rows;
        }

        if (home)
        {
            // One scope, nothing typed: list all of it (open things in workspace order, the rest recent first, then A–Z).
            var listed = pinned;
            listed.AddRange(results
                .OrderByDescending(entry => OpenPriority(entry.Result.TargetWindow, currentWs))
                .ThenByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Result.TargetWindow?.WorkspaceName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(MaxListed)
                .Select(entry => entry.Result.Item));
            return listed;
        }

        // Within a tier, a title that starts with the query comes first ("app-notes" → app-notes.txt before
        // my-app-notes.txt), then open windows (other workspaces first), then the score.
        var ordered = results.OrderByDescending(entry => entry.Result.Match.Quality)
            .ThenByDescending(entry => entry.Result.Item.Title.StartsWith(query.Text, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(entry => openFirst ? OpenPriority(entry.Result.TargetWindow, currentWs) : 0)
            .ThenByDescending(entry => entry.Score)
            .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Result.Item.Id, StringComparer.Ordinal)
            .ToList();

        var ranked = pinned;
        if (scope != SearchScope.All)
        {
            ranked.AddRange(ordered.Take(MaxListed).Select(entry => entry.Result.Item));
        }
        else if (ordered.Count > 0)
        {
            // The top hit, then the sections without it.
            var top = ordered[0];
            ranked.Add(ResultItem.Header("Top hit"));
            ranked.Add(top.Result.Item);
            foreach (var (kind, name, sectionScope) in Sections)
            {
                int cap = sizes.For(kind);
                var inSection = ordered.Where(entry => entry.Kind == kind && !ReferenceEquals(entry.Result.Item, top.Result.Item)).ToList();
                if (inSection.Count == 0) continue;
                var prefix = Scopes.List.First(s => s.Scope == sectionScope).Prefix;
                ranked.Add(ResultItem.Header(name, prefix is { } p ? $"{p} for all" : "Ctrl+Tab for all"));
                ranked.AddRange(inSection.Take(cap).Select(entry => entry.Result.Item));
                // Files come 12 at a time from the service, so their total isn't known here.
                int total = inSection.Count + (kind == top.Kind ? 1 : 0);
                if (inSection.Count > cap || kind == ResultKind.File && inSection.Count >= cap)
                    ranked.Add(ShowAll(kind == ResultKind.File ? "Show more files and folders" : $"Show all {total} {name.ToLowerInvariant()}", sectionScope));
            }
            // Plugin searches: a section each, after the launcher's own, in the plugins' order.
            foreach (var provider in all.OfType<IScopedProvider>())
            {
                var kind = provider.Kind;
                int cap = provider.SectionSize;
                var inSection = ordered.Where(entry => entry.Kind == kind && !ReferenceEquals(entry.Result.Item, top.Result.Item)).ToList();
                if (inSection.Count == 0 || cap == 0) continue;
                var info = provider.ScopeInfo;
                ranked.Add(ResultItem.Header(provider.SectionTitle, info.Prefix is { } p ? $"{p} for all" : "Ctrl+Tab for all"));
                ranked.AddRange(inSection.Take(cap).Select(entry => entry.Result.Item));
                int total = inSection.Count + (kind == top.Kind ? 1 : 0);
                if (provider.HasMore) ranked.Add(ShowAll($"Show more in {provider.SectionTitle}", info.Scope));
                else if (inSection.Count > cap) ranked.Add(ShowAll($"Show all {total} in {provider.SectionTitle}", info.Scope));
            }
        }
        foreach (var item in ranked) if (!item.IsHeader) item.Highlight(query.Text);
        return ranked;
    }

    private static ResultItem ShowAll(string title, SearchScope scope) => new()
    {
        Id = "showall:" + scope,
        Title = title,
        Glyph = "", // chevron right
        UsageKey = "",
        ScopeLink = scope,
        Actions = _ => [],
    };

    private static int OpenPriority(WmWindow? window, string? currentWorkspace)
    {
        if (window is null) return 0;
        return currentWorkspace is not null && window.WorkspaceName is not null && window.WorkspaceName != currentWorkspace
            ? 2 : 1;
    }

    private double UsageBoost(string key, string? workspace) =>
        Math.Min(usage.Global(key) * 4, 12) + Math.Min(usage.ForWorkspace(workspace, key) * 8, 24);
}

/// <summary>
/// Lower-case identifiers for a window (process name, packaged AUMID, window AUMID), cached
/// per HWND. Used to tell which app a window belongs to.
/// </summary>
internal sealed class WindowIdentity
{
    private readonly Dictionary<long, (HashSet<string> Ids, string? ExePath)> _cache = new();

    public HashSet<string> For(WmWindow w) => Get(w).Ids;

    public string? ExePath(WmWindow w) => Get(w).ExePath;

    /// <summary>Tests: what a window's process is, for windows whose handle no real window has.</summary>
    internal void Remember(WmWindow w, string? exePath)
    {
        lock (_cache) _cache[w.Handle] = (new HashSet<string>(StringComparer.OrdinalIgnoreCase) { w.ProcessName.ToLowerInvariant() }, exePath);
    }

    private (HashSet<string> Ids, string? ExePath) Get(WmWindow w)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(w.Handle, out var hit)) return hit;
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (w.ProcessName.Length > 0) ids.Add(w.ProcessName.ToLowerInvariant());
        var hwnd = new IntPtr(w.Handle);
        var (exe, packaged) = Native.GetProcessIdentity(hwnd);
        if (packaged is not null) ids.Add(packaged.ToLowerInvariant());
        if (Native.GetWindowAumid(hwnd) is { } aumid) ids.Add(aumid.ToLowerInvariant());

        var entry = (ids, exe);
        lock (_cache)
        {
            if (_cache.Count > 500) _cache.Clear();
            _cache[w.Handle] = entry;
        }
        return entry;
    }
}
