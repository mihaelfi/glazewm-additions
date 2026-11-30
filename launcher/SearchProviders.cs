namespace GlazeLauncher;

/// <param name="AliasHits">The user's aliases that match the query, by target usage key.</param>
internal readonly record struct SearchContext(
    Query Query, WmSnapshot Wm, IReadOnlyDictionary<string, double> Recents, IReadOnlyDictionary<string, AliasHit> AliasHits,
    SearchScope Scope = SearchScope.All)
{
    public bool IsHome => Query.Text.Length == 0;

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
internal readonly record struct ProviderResult(ResultItem Item, TextMatch Match, WmWindow? TargetWindow = null, bool Pinned = false,
    string? HomeSection = null, double HomeRank = 0);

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

internal sealed class AppSearchProvider(ShellIndex index, WindowIdentity identity, Actions actions, AliasBook aliases) : ISearchProvider
{
    private WmSnapshot? _previousSnapshot;
    private IReadOnlyList<AppEntry>? _previousApps;
    private Dictionary<AppEntry, List<WmWindow>> _running = [];

    public int Priority => 12;
    public ResultKind Kind => ResultKind.App;
    public string SettingKey => ProviderSwitches.AppsKey;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var apps = index.Apps;
        var runningByApp = RunningWindows(apps, context.Wm);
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
                match = Fuzzy.Match(context.Query.Text, app.Name);
                // Prefer the canonical app for its executable or app ID, e.g. Chrome over Chrome Remote Desktop.
                if (match.Found && app.MatchIds.Contains(context.Query.Text))
                    match = new TextMatch(MatchQuality.Exact, Math.Max(match.Score, 980));
                match = context.WithAlias(app.UsageKey, match, out alias);
                if (!match.Found) continue;
            }

            IReadOnlyList<WmWindow> running = runningByApp.GetValueOrDefault(app) ?? [];
            string badge = running.Count == 0 ? "" : "● " + string.Join(" ", running
                .Select(window => context.Wm.LabelFor(window.WorkspaceName))
                .Distinct().OrderBy(label => label, StringComparer.Ordinal));
            yield return new ProviderResult(new ResultItem
            {
                Id = app.UsageKey,
                Title = app.Name,
                Subtitle = running.Count == 0 ? "Application" : $"Application · {running.Count} open",
                Badge = badge,
                UsageKey = app.UsageKey,
                MatchedAlias = alias,
                IconPath = app.IconPath,
                Actions = ctx => [.. ActionKits.App(actions, app, running, ctx), .. ActionKits.Aliases(aliases, app.UsageKey, app.Name)],
            }, match);
        }
    }

    private Dictionary<AppEntry, List<WmWindow>> RunningWindows(IReadOnlyList<AppEntry> apps, WmSnapshot wm)
    {
        if (ReferenceEquals(apps, _previousApps) && ReferenceEquals(wm, _previousSnapshot)) return _running;

        var running = new Dictionary<AppEntry, List<WmWindow>>();
        foreach (var window in wm.Windows)
        {
            var ids = identity.For(window);
            foreach (var app in apps)
            {
                if (!app.MatchIds.Overlaps(ids)) continue;
                if (!running.TryGetValue(app, out var windows)) running[app] = windows = [];
                windows.Add(window);
                break;
            }
        }
        _previousApps = apps;
        _previousSnapshot = wm;
        _running = running;
        return running;
    }
}

internal sealed class WindowSearchProvider(WindowIdentity identity, Actions actions) : ISearchProvider
{
    private const string SubtitlePrefix = "Window · ";

    public int Priority => 24;
    public ResultKind Kind => ResultKind.Window;
    public string SettingKey => ProviderSwitches.WindowsKey;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        foreach (var window in context.Wm.Windows)
        {
            var title = string.IsNullOrWhiteSpace(window.Title) ? window.ProcessName : window.Title;
            var match = default(TextMatch);
            bool matchedProcess = false;
            if (!context.IsHome)
            {
                match = Fuzzy.Match(context.Query.Text, title);
                var process = Fuzzy.Match(context.Query.Text, window.ProcessName);
                // A process name is useful when a window has a generic title. Prefer a title of similar quality.
                process = process with { Score = process.Score - 60 };
                if (process.CompareTo(match) > 0)
                {
                    match = process;
                    matchedProcess = true;
                }
                if (!match.Found) continue;
            }

            yield return new ProviderResult(new ResultItem
            {
                Id = "window:" + window.Id,
                Title = title,
                Subtitle = SubtitlePrefix + window.ProcessName,
                SubtitleMatchStart = matchedProcess ? SubtitlePrefix.Length : null,
                Badge = "ws " + context.Wm.LabelFor(window.WorkspaceName),
                BadgeHere = window.WorkspaceName is not null && window.WorkspaceName == context.Wm.FocusedWorkspace?.Name,
                UsageKey = "win:" + window.ProcessName,
                IconPath = identity.ExePath(window),
                Actions = ctx => ActionKits.Window(actions, window, identity.ExePath(window), ctx),
            }, match, window);
        }
    }
}

internal sealed class FolderSearchProvider(ShellIndex index, AliasBook aliases) : ISearchProvider
{
    public int Priority => 16;
    public ResultKind Kind => ResultKind.File;
    public string SettingKey => ProviderSwitches.FoldersKey;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;

        foreach (var folder in index.Folders)
        {
            var id = $"folder:{folder.Id:D}";
            var match = context.WithAlias(id, Fuzzy.Match(context.Query.Text, folder.Name), out var alias);
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(id) : !match.Found) continue;

            yield return new ProviderResult(new ResultItem
            {
                Id = id,
                Title = folder.Name,
                Subtitle = $"Folder · {folder.Path}",
                Glyph = "\uE8B7",
                IconPath = folder.Path,
                IconFolderId = folder.Id,
                UsageKey = id,
                MatchedAlias = alias,
                BrowsePath = Path.IsPathFullyQualified(folder.Path) ? folder.Path : null,
                Actions = ActionKits.WithAliases(aliases, id, folder.Name, _ =>
                    [ActionKits.OpenFolder("Open in File Explorer", folder.Path, () => Actions.OpenShellItem(folder.Path))]),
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

internal sealed class CommandSearchProvider(Actions actions, AliasBook aliases) : ISearchProvider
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
        new("Re-index apps", "Launcher", "", null, "reindex"),
        new("Quit launcher", "Launcher", "", null, "quit"),
    ];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.CommandsKey;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;

        foreach (var command in Commands)
        {
            var match = context.WithAlias(command.UsageKey, Fuzzy.Match(context.Query.Text, command.Title), out var alias);
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(command.UsageKey) : !match.Found) continue;

            yield return new ProviderResult(new ResultItem
            {
                Id = command.UsageKey,
                Title = command.Title,
                Subtitle = command.Subtitle,
                Glyph = command.Glyph,
                UsageKey = command.UsageKey,
                MatchedAlias = alias,
                Actions = ActionKits.WithAliases(aliases, command.UsageKey, command.Title,
                    ActionKits.Single("Run", command.Glyph, () => actions.RunCommand(command))),
            }, match);
        }
    }
}
