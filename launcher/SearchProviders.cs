namespace GlazeLauncher;

/// <param name="AliasHits">The user's aliases that match the query, by target usage key.</param>
internal readonly record struct SearchContext(
    Query Query, WmSnapshot Wm, IReadOnlyDictionary<string, double> Recents, IReadOnlyDictionary<string, AliasHit> AliasHits,
    SearchScope Scope = SearchScope.All)
{
    public bool IsHome => Query.Text.Length == 0;

    private readonly SearchTerms? _terms;

    /// <summary>The query split into words, once per keystroke (the engine sets it; built from <see cref="Query"/> otherwise).</summary>
    public SearchTerms Terms
    {
        get => _terms ?? new SearchTerms(Query.Text, Query.Loose);
        init => _terms = value;
    }

    private readonly string? _typedText;

    /// <summary>The query text as typed, case kept (<see cref="Query"/>'s text is lower case once the engine has it); only
    /// query-mode plugins get it. Like <see cref="Query"/>, without the scope prefix, the loose <c>*</c> and an "@N" token.</summary>
    public string TypedText
    {
        get => _typedText ?? Query.Text;
        init => _typedText = value;
    }

    /// <summary>This search combines duplicate destinations (All, text typed, <c>search.combineDuplicates</c> on; set by the
    /// engine): only then does a provider need <see cref="ResultItem.Destination"/>, which nothing else reads.</summary>
    public bool CombinesDuplicates { get; init; }

    /// <summary>How the query matches a title (or any text that ranks as one).</summary>
    public TextMatch Match(string text) => Fuzzy.Match(Terms, text);

    /// <summary>How the query (or <paramref name="terms"/>, e.g. a URL query without its scheme) matches a subtitle field (a
    /// URL, a path). In All no letter-by-letter match: <see cref="Hides"/> would drop it, and it's the slowest on long text.</summary>
    public TextMatch MatchSubtitle(string text, SearchTerms? terms = null) =>
        Fuzzy.Match(terms ?? Terms, text, subsequence: Scope != SearchScope.All);

    /// <summary>When the displayed subtitle beats the current match, it ranks below a title of the same quality.</summary>
    public TextMatch BetterSubtitle(string title, string subtitle, TextMatch current)
    {
        if (IsHome || subtitle.Length == 0 || current.Quality == MatchQuality.Exact) return default;
        var match = MatchSubtitle(subtitle);
        match = match with { Score = match.Score - 60 };
        var across = MatchAcross(title, subtitle, match.CompareTo(current) > 0 ? match : current);
        if (across.CompareTo(match) > 0) match = across;
        return match.CompareTo(current) > 0 ? match : default;
    }

    /// <summary>A loose query's words split between the title and a subtitle field (<see cref="Fuzzy.MatchAcross"/>), when
    /// that's better than <paramref name="current"/>'s tier.</summary>
    public TextMatch MatchAcross(string title, string subtitle, TextMatch current = default) =>
        !SplitsWords || current.Quality > MatchQuality.AnyOrder ? default : Fuzzy.MatchAcross(Terms, title, subtitle);

    /// <summary>A loose query of several words: <see cref="MatchAcross"/> can match (check it before building a subtitle).</summary>
    public bool SplitsWords => Terms.Loose && Terms.MultiWord;

    /// <summary>Left out of the mixed results: a letter-by-letter match, which long text makes of almost anything. A loose
    /// query (<c>*</c>) keeps them for titles; a scope shows them always (below the better ones).</summary>
    public bool Hides(TextMatch match, bool bySubtitle = false) =>
        Scope == SearchScope.All && match.Quality == MatchQuality.Subsequence && (!Terms.Loose || bySubtitle);

    /// <summary>An empty query in one scope (just <c>.</c> or <c>&gt;</c>): list everything, not only recent items.</summary>
    public bool ListAll => IsHome && Scope != SearchScope.All;

    /// <summary>The better of a result's name match and its alias match; <paramref name="alias"/> is set when the alias won.</summary>
    public TextMatch WithAlias(string usageKey, TextMatch nameMatch, out string? alias)
    {
        alias = null;
        if (!AliasHits.TryGetValue(usageKey, out var hit) || hit.Match.CompareTo(nameMatch) <= 0) return nameMatch;
        alias = hit.Alias;
        return hit.Match;
    }
}

/// <param name="Pinned">Shown above every ranked result, e.g. the action a query asks for directly.</param>
/// <param name="HomeSection">Home screen only: shown under this header (e.g. "Recently opened") instead of with the
/// launcher's own recents, ordered by <paramref name="HomeRank"/> (higher first).</param>
/// <param name="SortedAt">Its place in a list its source already sorted on purpose (a file search sorted by size or date):
/// such rows keep that order among themselves (<see cref="SearchEngine"/>).</param>
/// <param name="ScopeSection">A scope's own list with nothing typed: shown first under this header, ordered by
/// <paramref name="HomeRank"/> (higher first), above the rest of the list (Recent windows in Open windows).</param>
internal readonly record struct ProviderResult(ResultItem Item, TextMatch Match, WmWindow? TargetWindow = null, bool Pinned = false,
    string? HomeSection = null, double HomeRank = 0, int? SortedAt = null, string? ScopeSection = null);

/// <summary>Searches data already in memory. Each result supplies its own actions (see ResultActions.cs).</summary>
internal interface ISearchProvider
{
    int Priority { get; }
    /// <summary>Its section in the mixed results and the scopes that show it.</summary>
    ResultKind Kind { get; }
    /// <summary>Its on/off switch in settings.json (<see cref="ProviderSwitches"/>); null means always on.</summary>
    string? SettingKey => null;
    /// <summary>False while it has nothing to search at all (favorites without a bookmark folder of the configured names),
    /// so it doesn't keep a scope chip on its own.</summary>
    bool Offers => true;
    IEnumerable<ProviderResult> Search(SearchContext context);
}

/// <summary>Updates the cached data when the launcher opens.</summary>
internal interface IRefreshableSearchProvider : ISearchProvider
{
    Task RefreshAsync(WmSnapshot snapshot);
}

internal sealed class AppSearchProvider(ShellIndex index, WindowIdentity identity, Actions actions, HiddenWindows? hidden = null)
    : ISearchProvider, IAliasTargets
{
    private readonly AppMatcher _matcher = new();
    private WmSnapshot? _previousSnapshot;
    private IReadOnlyList<AppEntry>? _previousApps;
    private Dictionary<AppEntry, List<WmWindow>> _running = [];

    public int Priority => 12;
    public ResultKind Kind => ResultKind.App;
    public string SettingKey => ProviderSwitches.AppsKey;

    public string? DescribeAlias(string key) =>
        key.StartsWith("app:", StringComparison.Ordinal) ? index.Apps.FirstOrDefault(app => app.UsageKey == key)?.Name : null;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var apps = index.Apps;
        var runningByApp = RunningWindows(apps, context.Wm);
        // Windows their app hid (tray apps): the app counts as open, and Enter shows the window again.
        var hiddenByApp = hidden?.Current() is { Count: > 0 } hiddenWindows ? ByApp(apps, hiddenWindows) : null;
        foreach (var app in apps)
        {
            var match = default(TextMatch);
            string? alias = null;
            if (context.IsHome)
            {
                if (!context.ListAll && !context.Recents.ContainsKey(app.UsageKey)) continue;
            }
            else
            {
                match = context.Match(app.Name);
                // Prefer the canonical app for its executable or app ID, e.g. Chrome over Chrome Remote Desktop.
                if (match.Found && app.MatchIds.Contains(context.Query.Text))
                    match = new TextMatch(MatchQuality.Exact, Math.Max(match.Score, 980));
                match = context.WithAlias(app.UsageKey, match, out alias);
                if (!match.Found) continue;
            }

            IReadOnlyList<WmWindow> running = runningByApp.GetValueOrDefault(app) ?? [];
            IReadOnlyList<WmWindow> hiddenOnes = running.Count == 0 ? hiddenByApp?.GetValueOrDefault(app) ?? [] : [];
            string badge = running.Count > 0 ? "● " + string.Join(" ", running
                    .Select(window => context.Wm.LabelFor(window.WorkspaceName))
                    .Distinct().OrderBy(label => label, StringComparer.Ordinal))
                : hiddenOnes.Count > 0 ? "● hidden" : "";
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.App,
                Id = app.UsageKey,
                Title = app.Name,
                Subtitle = running.Count > 0 ? $"Application · {running.Count} open"
                    : hiddenOnes.Count > 0 ? "Application · running, window hidden" : "Application",
                Badge = badge,
                UsageKey = app.UsageKey,
                MatchedAlias = alias,
                AliasKey = app.UsageKey,
                IconPath = app.IconPath,
                Preview = PreviewTargets.ForApp(running, context.Wm),
                Running = running.Count > 0 || hiddenOnes.Count > 0,
                Actions = ctx => ActionKits.App(actions, app, running, ctx, hiddenOnes, context.Query.FreeWorkspace),
            }, match);
        }
    }

    private Dictionary<AppEntry, List<WmWindow>> ByApp(IReadOnlyList<AppEntry> apps, IEnumerable<WmWindow> windows)
    {
        var byApp = new Dictionary<AppEntry, List<WmWindow>>();
        foreach (var window in windows)
        {
            var app = _matcher.Best(apps, identity.For(window), identity.ExePath(window));
            if (app is not null) Add(app, window);
            // A Terminal window also counts for the shell in its active tab (Windows PowerShell, Command Prompt…).
            if (TerminalShells.For(window) is { } shell && _matcher.Best(apps, shell.Ids, shell.ExePath) is { } hosted && hosted != app)
                Add(hosted, window);
        }
        return byApp;

        void Add(AppEntry app, WmWindow window)
        {
            if (!byApp.TryGetValue(app, out var list)) byApp[app] = list = [];
            list.Add(window);
        }
    }

    private Dictionary<AppEntry, List<WmWindow>> RunningWindows(IReadOnlyList<AppEntry> apps, WmSnapshot wm)
    {
        if (ReferenceEquals(apps, _previousApps) && ReferenceEquals(wm, _previousSnapshot)) return _running;

        var running = ByApp(apps, wm.Windows);
        _previousApps = apps;
        _previousSnapshot = wm;
        _running = running;
        return running;
    }
}

/// <summary>Open windows. A window's aliases are its app's (<c>app:…</c>, so an app alias finds the app and its windows),
/// or <c>win:&lt;process&gt;</c> for a window of no known app; only while <see cref="AliasBook.Everywhere"/> is on.
/// <paramref name="history"/>: with Recent windows on, <c>&lt;</c> alone starts with the windows used before this one;
/// <paramref name="recentItems"/> builds the rows of their exact tabs and documents (W4).</summary>
internal sealed class WindowSearchProvider(WindowIdentity identity, Actions actions, ShellIndex? index = null, AliasBook? aliases = null,
    HiddenWindows? hidden = null, FocusHistory? history = null, RecentItemRows? recentItems = null, Func<WmWindow, WindowProfile>? browserProfile = null)
    : ISearchProvider, IAliasTargets
{
    private const string SubtitlePrefix = "Window · ";
    public const string RecentSection = "Recent windows";
    public const string RecentPrefix = "recent:";

    private readonly AppMatcher _matcher = new();
    private WmSnapshot? _aliasSnapshot;
    private IReadOnlyList<AppEntry>? _aliasApps;
    private Dictionary<string, (string Key, string Title)> _aliasTargets = [];

    public int Priority => 24;
    public ResultKind Kind => ResultKind.Window;
    public string SettingKey => ProviderSwitches.WindowsKey;

    public string? DescribeAlias(string key) =>
        key.StartsWith(AliasKinds.Window, StringComparison.Ordinal) ? key[AliasKinds.Window.Length..] : null;

    /// <summary>The key a window's aliases are saved under, and the name "Add alias…" shows (by window id; worked out
    /// once per snapshot).</summary>
    private Dictionary<string, (string Key, string Title)> AliasTargets(WmSnapshot wm)
    {
        var apps = index?.Apps ?? [];
        if (ReferenceEquals(wm, _aliasSnapshot) && ReferenceEquals(apps, _aliasApps)) return _aliasTargets;
        var targets = new Dictionary<string, (string Key, string Title)>(StringComparer.Ordinal);
        foreach (var window in wm.Windows) targets[window.Id] = AliasTarget(window, apps);
        _aliasSnapshot = wm;
        _aliasApps = apps;
        return _aliasTargets = targets;
    }

    private (string Key, string Title) AliasTarget(WmWindow window, IReadOnlyList<AppEntry> apps)
    {
        var app = _matcher.Best(apps, identity.For(window), identity.ExePath(window));
        return app is not null
            ? (app.UsageKey, app.Name)
            : (AliasKinds.Window + window.ProcessName.ToLowerInvariant(), window.ProcessName);
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var targets = aliases?.Everywhere == true ? AliasTargets(context.Wm) : null;
        // Recent windows (W2): the Open windows scope with nothing typed starts with the windows used before this one, and
        // with their exact tabs or documents when known (W4).
        if (history is { Enabled: true } && context.ListAll && context.Scope == SearchScope.Windows)
        {
            var recent = history.Entries(context.Wm);
            var shown = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < recent.Count; i++)
            {
                var (window, item) = recent[i];
                var row = item is not null ? recentItems?.Row(recent[i], context) : null;
                // An item its plugin no longer lists shows as its window (once).
                if (row is null && !shown.Add(window.Id)) continue;
                row ??= Row(window, context, null, default, false, null, RecentPrefix + window.Id, ctx => RecentActions(window, ctx));
                yield return new ProviderResult(row, default, window, ScopeSection: RecentSection, HomeRank: recent.Count - i);
            }
        }
        // Windows their app hid (tray apps): searchable, and listed by "<" alone, but not among the home screen's open windows.
        IEnumerable<WmWindow> windows = context.Wm.Windows;
        if (hidden is not null && (!context.IsHome || context.ListAll)) windows = windows.Concat(hidden.Current());
        foreach (var window in windows)
        {
            bool isHidden = window.State == HiddenWindows.HiddenState;
            var title = string.IsNullOrWhiteSpace(window.Title) ? window.ProcessName : window.Title;
            var match = default(TextMatch);
            bool matchedProcess = false;
            string? alias = null;
            (string Key, string Title)? target = targets is null ? null
                : isHidden ? AliasTarget(window, index?.Apps ?? [])
                : targets.TryGetValue(window.Id, out var t) ? t : null;
            if (!context.IsHome)
            {
                match = context.Match(title);
                var process = context.Match(window.ProcessName);
                // A process name is useful when a window has a generic title. Prefer a title of similar quality.
                process = process with { Score = process.Score - 60 };
                if (process.CompareTo(match) > 0)
                {
                    match = process;
                    matchedProcess = true;
                }
                var across = context.MatchAcross(title, window.ProcessName, match);
                if (across.CompareTo(match) > 0)
                {
                    match = across;
                    matchedProcess = true;
                }
                if (target is { } aliasTarget)
                {
                    match = context.WithAlias(aliasTarget.Key, match, out alias);
                    if (alias is not null) matchedProcess = false;
                }
                if (!match.Found) continue;
            }

            yield return new ProviderResult(Row(window, context, target, match, matchedProcess, alias), match, window);
        }
    }

    /// <summary>A window's row (as <c>&lt;</c> and All show it).</summary>
    private ResultItem Row(WmWindow window, SearchContext context, (string Key, string Title)? target, TextMatch match, bool matchedProcess,
        string? alias, string? id = null, Func<ActionContext, IReadOnlyList<ResultAction>>? rowActions = null)
    {
        bool isHidden = window.State == HiddenWindows.HiddenState;
        var browser = BrowserProfile.For(window.ProcessName) is not null;
        var profile = browser ? browserProfile?.Invoke(window) : null;
        bool transient = browser && (profile?.IsPrivate != false || string.IsNullOrWhiteSpace(profile.Directory));
        var title = string.IsNullOrWhiteSpace(window.Title) ? window.ProcessName : window.Title;
        return new ResultItem
        {
            Target = ResultTarget.Window,
            Id = id ?? (isHidden ? $"hidden:{window.Handle:X}" : "window:" + window.Id),
            Title = title,
            Subtitle = SubtitlePrefix + window.ProcessName
                + (actions.Elevation?.IsElevated(window) == true ? " · administrator" : "")
                + (isHidden ? " · hidden by its app" : ""),
            SubtitleMatchStart = matchedProcess ? SubtitlePrefix.Length : null,
            Badge = isHidden ? "hidden"
                : "ws " + context.Wm.LabelFor(window.WorkspaceName) + (window.State == "minimized" ? " · minimized" : ""),
            BadgeHere = !isHidden && window.WorkspaceName is not null && window.WorkspaceName == context.Wm.FocusedWorkspace?.Name,
            UsageKey = "win:" + window.ProcessName,
            // The window itself by its title; its app's score (the usage key) helps every window of the app.
            NoHistory = transient,
            RankKey = browser ? transient ? null : $"win:{window.ProcessName}|" + Ranking.Opaque(profile!.Directory + "|" + title)
                : $"win:{window.ProcessName}|{title}",
            GroupKey = "win:" + window.ProcessName,
            MatchedAlias = alias,
            AliasKey = transient ? null : target?.Key,
            AliasTitle = target?.Title,
            IconPath = identity.ExePath(window),
            // A hidden window has nothing for DWM to show.
            Preview = isHidden ? null : PreviewTargets.ForWindow(window),
            Actions = rowActions ?? (ctx => ActionKits.Window(actions, window, identity.ExePath(window), ctx)),
        };
    }

    /// <summary>A recent row's actions: the window's own, with Enter first making sure it's still that window (a closed one
    /// says so on its row, and is forgotten); nothing is reopened or guessed.</summary>
    private IReadOnlyList<ResultAction> RecentActions(WmWindow window, ActionContext ctx)
    {
        var list = ActionKits.Window(actions, window, identity.ExePath(window), ctx).ToList();
        if (list.Count == 0 || list[0].Run is not { } focus || history is null) return list;
        var wm = ctx.Wm;
        list[0] = list[0] with
        {
            Run = () => history.StillThere(window, wm) && Native.IsWindow((IntPtr)window.Handle)
                ? Task.CompletedTask
                : throw new ActionFailedException("That window was closed"),
            Then = focus,
            Flags = list[0].Flags | ActionFlags.WaitForReply,
        };
        return list;
    }
}

internal sealed class FolderSearchProvider(ShellIndex index) : ISearchProvider, IAliasTargets
{
    private const string FolderSubtitle = "Folder · ";

    public int Priority => 16;
    public ResultKind Kind => ResultKind.File;
    public string SettingKey => ProviderSwitches.FoldersKey;

    public string? DescribeAlias(string key) =>
        key.StartsWith("folder:", StringComparison.Ordinal) ? index.Folders.FirstOrDefault(folder => $"folder:{folder.Id:D}" == key)?.Name : null;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null && context.IsHome) yield break;

        foreach (var folder in index.Folders)
        {
            var id = $"folder:{folder.Id:D}";
            var match = context.IsHome ? default : context.Match(folder.Name);
            bool byPath = false;
            if (!context.IsHome)
            {
                // The path finds it by a folder above it; letter by letter a path matches almost anything, so not that.
                var path = context.MatchSubtitle(folder.Path);
                path = path with { Score = path.Score - 60 };
                if (path.Quality > MatchQuality.Subsequence && path.CompareTo(match) > 0) { match = path; byPath = true; }
                var across = context.MatchAcross(folder.Name, folder.Path, match);
                if (across.CompareTo(match) > 0) { match = across; byPath = true; }
            }
            match = context.WithAlias(id, match, out var alias);
            if (alias is not null) byPath = false;
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(id) : !match.Found) continue;

            yield return new ProviderResult(new ResultItem
            {
                Id = id,
                Title = folder.Name,
                Target = ResultTarget.Folder,
                Subtitle = FolderSubtitle + folder.Path,
                SubtitleMatchStart = byPath ? FolderSubtitle.Length : null,
                Glyph = "\uE8B7",
                IconPath = folder.Path,
                IconFolderId = folder.Id,
                UsageKey = id,
                MatchedAlias = alias,
                AliasKey = id,
                BrowsePath = Path.IsPathFullyQualified(folder.Path) ? folder.Path : null,
                Actions = _ => ActionKits.KnownFolder(folder.Path),
                LaunchTarget = folder.Path,
            }, match);
        }
    }
}

/// <summary>A query that is only "@N" offers to switch to that workspace.</summary>
internal sealed class WorkspaceSearchProvider(Actions actions) : ISearchProvider
{
    public int Priority => 0;
    public ResultKind Kind => ResultKind.Workspace;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (!context.IsHome || context.Query.WorkspaceToken is not { } token) yield break;

        // Same rule as "@N" for apps: one digit is a slot on the focused monitor, two are literal.
        var workspace = context.Wm.ResolveWorkspace(token);
        var label = context.Wm.LabelFor(workspace);
        yield return new ProviderResult(new ResultItem
        {
            Id = "workspace:goto",
            Title = $"Go to workspace {label}",
            Subtitle = context.Wm.Workspaces.Any(ws => ws.Name == workspace && ws.IsDisplayed)
                ? "GlazeWM · already shown"
                : "GlazeWM · switch workspace",
            Glyph = "",
            UsageKey = "cmd:Go to workspace",
            Actions = ActionKits.Single($"Go to workspace {label}", "\uE7C4", () => actions.GoToWorkspace(workspace)),
        }, default, Pinned: true);
    }
}

/// <param name="keys">GlazeWM's keybindings (shared with the Keys scope): a GlazeWM command shows the key that runs it.</param>
/// <param name="recentWindows">Whether Recent windows is on: its command is listed only then.</param>
/// <param name="presenting">Current session state, read when building the row so its label and action agree.</param>
internal sealed class CommandSearchProvider(Actions actions, KeyCatalogCache? keys = null, Func<bool>? recentWindows = null,
    Func<bool>? presenting = null, Func<IReadOnlyList<PluginStatus>>? plugins = null, Func<bool>? paused = null) : ISearchProvider, IAliasTargets
{
    // This title determines the stable usage and alias key. Only the visible title changes.
    internal static readonly LauncherCommand PresentCommand = new("Present mode",
        "Launcher · show shortcuts and mouse clicks during a demo · Ctrl+K to configure", "\uE7F4", null, "present",
        ["present", "present mode", "presentation", "presentation mode", "presenting", "presenting mode",
         "demo", "screencast", "show keys", "show keystrokes", "show keys on screen", "start presenting",
         "stop presenting", "hide keys", "hide keystrokes", "turn off present mode", "turn on present mode", "turn off presenting", "turn on presenting"]);

    internal static bool? DesiredState(string text) => text switch
    {
        "stop presenting" or "hide keys" or "hide keystrokes" or "turn off present mode" or "turn off presenting" => false,
        "start presenting" or "show keys" or "show keystrokes" or "show keys on screen" or "turn on present mode" or "turn on presenting" => true,
        _ => null,
    };

    internal static readonly (string Id, string Label, string Alias)[] Speaker =
    [
        ("pause", "Pause presenting", "pause present mode"),
        ("resume", "Resume presenting", "resume present mode"),
        ("clear", "Clear presentation cards", "clear keys"),
        ("replay", "Replay last shortcut", "repeat last key"),
        ("preview", "Preview Present mode", "preview keys"),
    ];

    /// <summary>Opens Open windows (<c>&lt;</c>) with its Recent windows section; listed only while that's on.</summary>
    public static readonly LauncherCommand RecentWindowsCommand = new("Return to recent windows",
        "Launcher · the windows you used before this one, in Open windows", "\uE81C", null, "recentWindows",
        ["recent windows", "previous window", "last window", "go back", "return"]);

    public static readonly LauncherCommand[] Commands =
    [
        new("Toggle tiling direction", "GlazeWM", "", "toggle-tiling-direction"),
        new("Toggle floating", "GlazeWM · focused window", "", "toggle-floating --centered"),
        new("Toggle fullscreen", "GlazeWM · focused window", "", "toggle-fullscreen"),
        new("Redraw windows", "GlazeWM", "", "wm-redraw"),
        new("Reload GlazeWM config", "GlazeWM", "", "wm-reload-config"),
        new("Pause / resume GlazeWM", "GlazeWM", "", "wm-toggle-pause"),
        new("Sync workspaces to monitors", "Launcher · Ctrl+Alt+R", "",
            null, "sync"),
        new("Launcher settings", "Launcher · Ctrl+,", "", null, "settings"),
        new("Help", "Launcher · F1 · what the launcher can do, searchable", "", null, "help", ["help", "tips", "shortcuts", "?"]),
        new("Aliases", "Launcher settings · every alias and its target", "\uE8EC", null, "aliases"),
        PresentCommand,
        new("Re-index apps", "Launcher", "", null, "reindex"),
        new("Quit launcher", "Launcher", "", null, "quit"),
        RecentWindowsCommand,
    ];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.CommandsKey;

    public string? DescribeAlias(string key) => Commands.FirstOrDefault(command => command.UsageKey == key)?.Title;

    public IEnumerable<ProviderResult> Search(SearchContext context) => Search(context, audience: false);

    internal IEnumerable<ProviderResult> Search(SearchContext context, bool audience)
    {
        if (context.Query.WorkspaceToken is not null) yield break;

        if (!context.IsHome && context.Query.Text.Length >= 3)
        {
            foreach (var (id, label, alias) in Speaker)
            {
                if (!Available(id)) continue;
                var text = context.Query.Text;
                bool exact = alias == text || (id is "pause" or "resume" && text == id + " presentation") || label.Equals(text, StringComparison.OrdinalIgnoreCase);
                if (!exact && !alias.StartsWith(text, StringComparison.Ordinal) && !label.StartsWith(text, StringComparison.OrdinalIgnoreCase)) continue;
                var control = PresentCommand with { Title = label, Internal = "present:" + id };
                yield return new ProviderResult(new ResultItem
                {
                    Target = ResultTarget.Command,
                    Id = control.Internal, Title = label, NoHistory = true, UsageKey = "", Glyph = control.Glyph,
                    Subtitle = id == "preview" ? "Sample cards for four seconds" : "Present mode · this session",
                    Actions = _ => [new ResultAction(label, control.Glyph, () => actions.RunCommand(control), Flags: ActionFlags.NoUsage)],
                }, new TextMatch(exact ? MatchQuality.Exact : MatchQuality.WordStart, exact ? 1000 : 800));
                if (exact) yield break;
            }
        }

        // A navigation result, never a toggle or a learned command. Clipboard clears already have confirmed commands.
        if (!context.IsHome && !context.Query.Loose && context.Scope is SearchScope.All or SearchScope.Commands
            && DesiredState(context.Query.Text) is null
            && SettingLinks.Find(context.Query.Text, audience ? null : plugins) is { Control: not "ClipboardClearHour" } link)
        {
            var command = new LauncherCommand(link.Title, link.Description ?? "Open this setting to review or change it",
                "\uE713", null, link.Id);
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.LauncherSetting,
                Id = link.Id, Title = link.Title, Subtitle = command.Subtitle, Glyph = command.Glyph,
                NoHistory = true, UsageKey = "",
                Actions = _ => [new ResultAction("Open the setting", command.Glyph, () => actions.RunCommand(command),
                    Flags: ActionFlags.NoUsage, Id: "setting.open")],
            }, new TextMatch(context.Terms.MultiWord ? MatchQuality.Strong : MatchQuality.WordStart, 800));
        }

        foreach (var command in Commands)
        {
            if (ReferenceEquals(command, RecentWindowsCommand) && (audience || recentWindows?.Invoke() != true)) continue;
            var display = command;
            if (ReferenceEquals(command, PresentCommand))
            {
                // Use the requested end state even if the tray changes while this menu is open.
                bool on = presenting?.Invoke() == true;
                bool desired = DesiredState(context.Query.Text) ?? !on;
                display = command with { Title = desired == on ? (on ? "Present mode is already on" : "Present mode is already off")
                        : desired ? "Turn on Present mode" : "Turn off Present mode",
                    Internal = desired ? "present:on" : "present:off" };
            }
            var byName = context.Match(display.Title);
            if (command.Words?.Contains(context.Query.Text) == true) byName = new TextMatch(MatchQuality.Exact, 1000);
            else if (ReferenceEquals(command, PresentCommand) && context.Query.Text.Length >= 3 && byName.Quality < MatchQuality.WordStart
                && command.Words?.Any(word => word.StartsWith(context.Query.Text, StringComparison.Ordinal)) == true)
                byName = new TextMatch(MatchQuality.WordStart, 800);
            var match = context.WithAlias(command.UsageKey, byName, out var alias);
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(command.UsageKey) : !match.Found) continue;

            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.Command,
                Id = command.UsageKey,
                Title = display.Title,
                NoHistory = audience,
                Subtitle = !audience && KeysFor(command) is { } bound ? $"{command.Subtitle} · {bound}" : command.Subtitle,
                Glyph = command.Glyph,
                UsageKey = command.UsageKey,
                MatchedAlias = alias,
                AliasKey = command.UsageKey,
                Actions = _ => CommandActions(display),
            }, match);
        }
    }

    /// <summary>Run, and for a GlazeWM command Copy command, as the Keys scope's rows have.</summary>
    private bool Available(string id) => id == "preview" || presenting?.Invoke() == true &&
        (id == "resume") == (paused?.Invoke() == true);

    private IReadOnlyList<ResultAction> CommandActions(LauncherCommand command)
    {
        if (command.Internal is "present:on" or "present:off")
            return
            [
                new ResultAction(command.Title, command.Glyph, () => actions.RunCommand(command), Id: "command.run"),
                new ResultAction("Configure Present mode", "\uE713",
                    () => actions.RunCommand(command with { Internal = "setting:PresentOn" }),
                    Flags: ActionFlags.NoUsage, Id: "present.configure"),
                .. Speaker.Where(s => Available(s.Id)).Select(s => new ResultAction(s.Label, command.Glyph,
                    () => actions.RunCommand(command with { Internal = "present:" + s.Id }),
                    Flags: ActionFlags.NoUsage, Id: "present." + s.Id)),
            ];
        // Help and Recent windows stay in the launcher: they open over the results instead of closing them.
        var run = command.Internal is "help" or "recentWindows"
            ? new ResultAction(command.Internal == "help" ? "Open Help" : "Show recent windows", command.Glyph, () => actions.RunCommand(command),
                Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage, Id: "command.run")
            : new ResultAction("Run", command.Glyph, () => actions.RunCommand(command), Id: "command.run");
        if (command.WmCommand is not { } wm) return [run];
        return
        [
            run,
            new ResultAction("Copy command", Glyphs.Copy, () => { Actions.CopyText(wm); return Task.CompletedTask; },
                Detail: wm, Flags: ActionFlags.NoUsage, Id: "command.copy"),
        ];
    }

    /// <summary>The key GlazeWM's config binds to exactly this command ("Alt+Shift+Space"), when the Keys scope has read it.</summary>
    internal string? KeysFor(LauncherCommand command) =>
        command.WmCommand is { } wm && keys?.Glaze.FirstOrDefault(e => e.Commands is [var only] && only == wm) is { } entry
            ? string.Join("+", entry.Combos[0])
            : null;
}
