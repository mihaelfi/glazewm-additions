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
internal readonly record struct ProviderResult(ResultItem Item, TextMatch Match, WmWindow? TargetWindow = null, bool Pinned = false,
    string? HomeSection = null, double HomeRank = 0, int? SortedAt = null);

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
                Actions = ctx => ActionKits.App(actions, app, running, ctx, hiddenOnes),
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
/// or <c>win:&lt;process&gt;</c> for a window of no known app; only while <see cref="AliasBook.Everywhere"/> is on.</summary>
internal sealed class WindowSearchProvider(WindowIdentity identity, Actions actions, ShellIndex? index = null, AliasBook? aliases = null,
    HiddenWindows? hidden = null)
    : ISearchProvider, IAliasTargets
{
    private const string SubtitlePrefix = "Window · ";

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

            yield return new ProviderResult(new ResultItem
            {
                Id = isHidden ? $"hidden:{window.Handle:X}" : "window:" + window.Id,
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
                RankKey = $"win:{window.ProcessName}|{title}",
                GroupKey = "win:" + window.ProcessName,
                MatchedAlias = alias,
                AliasKey = target?.Key,
                AliasTitle = target?.Title,
                IconPath = identity.ExePath(window),
                // A hidden window has nothing for DWM to show.
                Preview = isHidden ? null : PreviewTargets.ForWindow(window),
                Actions = ctx => ActionKits.Window(actions, window, identity.ExePath(window), ctx),
            }, match, window);
        }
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
internal sealed class CommandSearchProvider(Actions actions, KeyCatalogCache? keys = null) : ISearchProvider, IAliasTargets
{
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
        new("Re-index apps", "Launcher", "", null, "reindex"),
        new("Quit launcher", "Launcher", "", null, "quit"),
    ];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.CommandsKey;

    public string? DescribeAlias(string key) => Commands.FirstOrDefault(command => command.UsageKey == key)?.Title;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;

        foreach (var command in Commands)
        {
            var byName = context.Match(command.Title);
            if (command.Words?.Contains(context.Query.Text) == true) byName = new TextMatch(MatchQuality.Exact, 1000);
            var match = context.WithAlias(command.UsageKey, byName, out var alias);
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(command.UsageKey) : !match.Found) continue;

            yield return new ProviderResult(new ResultItem
            {
                Id = command.UsageKey,
                Title = command.Title,
                Subtitle = KeysFor(command) is { } bound ? $"{command.Subtitle} · {bound}" : command.Subtitle,
                Glyph = command.Glyph,
                UsageKey = command.UsageKey,
                MatchedAlias = alias,
                AliasKey = command.UsageKey,
                Actions = _ => CommandActions(command),
            }, match);
        }
    }

    /// <summary>Run, and for a GlazeWM command Copy command, as the Keys scope's rows have.</summary>
    private IReadOnlyList<ResultAction> CommandActions(LauncherCommand command)
    {
        // Help stays in the launcher: it opens over the results instead of closing them.
        var run = command.Internal == "help"
            ? new ResultAction("Open Help", command.Glyph, () => actions.RunCommand(command), Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage,
                Id: "command.run")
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
