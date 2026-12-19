namespace GlazeLauncher;

/// <summary>
/// Every tab of every File Explorer window GlazeWM manages (any workspace, any screen), matched by folder name and then
/// path (from the older launcher). Read on the shell STA worker when the launcher opens, like browser tabs. Enter switches
/// to the window's workspace, selects the tab and focuses the window. A tab on a folder shares the folder's alias
/// (<c>path:…</c>): the alias finds the open tab and the folder.
/// </summary>
internal sealed class ExplorerTabSearchProvider(GlazeClient glaze, WindowIdentity identity, Actions actions, ExplorerTabs explorer)
    : IRefreshableSearchProvider
{
    public const string UsageKey = "explorer-tabs";
    private const string SubtitlePrefix = "Explorer tab";

    private IReadOnlyList<ExplorerTab> _tabs = [];
    private WmSnapshot? _requestedSnapshot;
    private Task? _refresh;

    /// <summary>The tab cache (tests set it; the app fills it in <see cref="RefreshAsync"/>).</summary>
    internal IReadOnlyList<ExplorerTab> Tabs { get => _tabs; set => _tabs = value; }

    public int Priority => 70;
    public ResultKind Kind => ResultKind.ExplorerTab;
    public string SettingKey => ProviderSwitches.ExplorerTabsKey;

    public Task RefreshAsync(WmSnapshot snapshot)
    {
        _requestedSnapshot = snapshot;
        return _refresh is { IsCompleted: false } ? _refresh : _refresh = RefreshPendingAsync();
    }

    private async Task RefreshPendingAsync()
    {
        while (_requestedSnapshot is { } snapshot)
        {
            _requestedSnapshot = null;
            // No Explorer window, no COM call.
            _tabs = snapshot.Windows.Any(ExplorerTabs.IsExplorer) ? await explorer.ReadAsync() : [];
        }
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if ((context.IsHome && !context.ListAll) || _tabs.Count == 0) yield break;

        foreach (var (tab, host) in ExplorerTabs.Managed(_tabs, context.Wm))
        {
            var title = tab.Name.Length > 0 ? tab.Name : tab.Path;
            var match = default(TextMatch);
            int? subtitleMatch = null;
            var label = SubtitlePrefix + (tab.IsActive ? " (active)" : "");
            var prefix = label + " · ";
            string? aliasKey = !tab.IsShellOnly && Path.IsPathFullyQualified(tab.Path) ? FileSearchProvider.KeyPrefix + tab.Path : null;
            string? alias = null;
            if (!context.IsHome)
            {
                match = context.Match(title);
                // The path finds a tab by a parent folder ("projects" → …\Projects\launcher); a name of similar quality wins.
                var path = context.MatchSubtitle(tab.Path);
                path = path with { Score = path.Score - 60 };
                if (path.CompareTo(match) > 0)
                {
                    match = path;
                    subtitleMatch = prefix.Length;
                }
                var across = context.MatchAcross(title, tab.Path, match);
                if (across.CompareTo(match) > 0)
                {
                    match = across;
                    subtitleMatch = prefix.Length;
                }
                var subtitle = context.BetterSubtitle(title, prefix + tab.Path, match);
                if (subtitle.Found) { match = subtitle; subtitleMatch = 0; }
                if (aliasKey is not null)
                {
                    match = context.WithAlias(aliasKey, match, out alias);
                    if (alias is not null) subtitleMatch = null;
                }
                // Long paths match almost anything letter by letter; in the mixed results that's noise (as for browser tabs).
                if (context.Hides(match, subtitleMatch is not null)) continue;
                if (!match.Found) continue;
            }

            var here = context.Wm.FocusedWorkspace?.Name;
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.ExplorerTab,
                Id = $"explorer-tab:{tab.Handle}:{tab.TabHandle}:{tab.Path}",
                Title = title,
                Subtitle = prefix + tab.Path,
                SubtitleMatchStart = subtitleMatch,
                Badge = "ws " + context.Wm.LabelFor(host.WorkspaceName),
                BadgeHere = host.WorkspaceName is not null && host.WorkspaceName == here,
                UsageKey = UsageKey,
                RankKey = "explorer-tab:" + tab.Path,
                GroupKey = UsageKey,
                MatchedAlias = alias,
                AliasKey = aliasKey,
                AliasTitle = aliasKey is null ? null : Path.GetFileName(tab.Path.TrimEnd('\\')) is { Length: > 0 } folderName ? folderName : tab.Path,
                // The folder's own icon (never asked of a network server), with Explorer as the badge on its corner.
                Glyph = "\uE8B7",
                IconPath = tab.IsNetwork ? null : tab.Path,
                SourceIconPath = identity.ExePath(host),
                BrowsePath = !tab.IsNetwork && !tab.IsShellOnly && Path.IsPathFullyQualified(tab.Path) ? tab.Path : null,
                Preview = PreviewTargets.ForTab(host, tab.IsActive),
                Actions = ctx => ActionKits.ExplorerTab(actions, host, ctx, tab, () => ActivateTabAsync(tab, host), () => SelectTabAsync(tab)),
            }, match, host);
        }
    }

    private async Task ActivateTabAsync(ExplorerTab tab, WmWindow host)
    {
        // The window may have moved to another workspace since the launcher opened.
        var current = glaze.Snapshot.Windows.FirstOrDefault(window => window.Id == host.Id && window.Handle == host.Handle) ?? host;
        await actions.FocusWindow(current);
        await SelectTabAsync(tab);
    }

    private async Task SelectTabAsync(ExplorerTab tab)
    {
        if (!await explorer.SelectAsync(tab)) Log.Info($"Explorer tab {tab.Path} is no longer available");
    }
}
