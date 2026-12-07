namespace GlazeLauncher;

/// <summary>
/// Open tabs of every Chrome and Edge window GlazeWM manages, from the shared <see cref="BrowserTabReader"/> (read on a
/// background thread when the launcher opens). Titles lose the browser's status suffixes (" - Sleeping"); with
/// <c>browserTabs.matchUrls</c> the window's address bar gives its active tab's URL, which is matched and shown too.
/// Enter selects the tab by its runtime ID within its original window.
/// </summary>
internal sealed class BrowserTabSearchProvider(GlazeClient glaze, WindowIdentity identity, Actions actions, SettingsStore? settings = null,
    SiteIcons? siteIcons = null, IReadOnlyList<BrowserProfile>? browsers = null, BrowserTabReader? reader = null)
    : IRefreshableSearchProvider
{
    /// <param name="IsActive">The window's selected tab.</param>
    /// <param name="Url">The address bar's text, on the active tab only, and only when it was read.</param>
    internal sealed record BrowserTab(WmWindow Host, uint ProcessId, string RuntimeId, string Title, bool IsActive = false, string? Url = null);

    private readonly BrowserTabReader _reader = reader ?? new BrowserTabReader(browsers);

    /// <summary>The tab cache (tests set it; the app fills it from UI Automation in <see cref="RefreshAsync"/>).</summary>
    internal IReadOnlyList<BrowserTab> Tabs { get => _reader.Tabs; set => _reader.Tabs = value; }

    public int Priority => 72;
    public ResultKind Kind => ResultKind.Tab;
    public string SettingKey => ProviderSwitches.TabsKey;

    private BrowserTabSettings Options => settings?.Current.BrowserTabs ?? new();

    private IReadOnlyList<BrowserProfile> Browsers => _reader.Browsers;

    public async Task RefreshAsync(WmSnapshot snapshot)
    {
        var options = Options;
        bool readAddress = options.MatchUrls || options.SiteIcons && siteIcons is not null;
        await _reader.RefreshAsync(snapshot, readAddress);
        // Look the site icons up now (on their own thread), so most are ready by the time something is typed.
        if (options.SiteIcons && siteIcons is not null)
            foreach (var tab in _reader.Tabs)
                if (BrowserProfile.For(tab.Host.ProcessName, Browsers) is { } browser) siteIcons.Request(browser, tab.Url, tab.Title);
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var tabs = _reader.Tabs;
        if ((context.IsHome && !context.ListAll) || context.Query.WorkspaceToken is not null || tabs.Count == 0) yield break;

        bool matchUrls = Options.MatchUrls;
        var icons = Options.SiteIcons ? siteIcons : null;
        var urlQuery = context.Query.Text.Contains("://", StringComparison.Ordinal)
            ? UrlMatch.WithoutScheme(context.Query.Text)
            : context.Query.Text;
        var urlTerms = context.Terms.With(urlQuery);
        var windows = context.Wm.Windows.GroupBy(window => window.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var tab in tabs)
        {
            var url = matchUrls && tab.IsActive && tab.Url is { } raw && UrlMatch.WithoutScheme(raw) is { Length: > 0 } shown ? shown : null;
            var match = context.IsHome ? default : context.Match(tab.Title);
            bool matchedUrl = false;
            if (!context.IsHome && url is not null && urlQuery.Length > 0)
            {
                // The URL finds the active tab by its site or path; a title match of similar quality wins.
                var byUrl = context.MatchSubtitle(url, urlTerms);
                byUrl = byUrl with { Score = byUrl.Score - 60 };
                if (byUrl.CompareTo(match) > 0)
                {
                    match = byUrl;
                    matchedUrl = true;
                }
                var across = context.MatchAcross(tab.Title, url, match);
                if (across.CompareTo(match) > 0)
                {
                    match = across;
                    matchedUrl = true;
                }
            }
            // Long tab titles match almost anything letter by letter; in the mixed results that's noise. A scope
            // (^ or <) still shows those loose matches, below the better ones, and so does a loose query (*) for titles.
            if (context.Hides(match, matchedUrl)) continue;
            if (!context.IsHome && !match.Found || !windows.TryGetValue(tab.Host.Id, out var host) || host.Handle != tab.Host.Handle) continue;

            var browserProfile = BrowserProfile.For(host.ProcessName, Browsers);
            var browser = browserProfile?.Name ?? host.ProcessName;
            var prefix = url is null ? $"{browser} tab" : $"{browser} tab (active) · ";
            yield return new ProviderResult(new ResultItem
            {
                Id = $"tab:{host.Id}:{tab.RuntimeId}",
                Title = tab.Title,
                Subtitle = url is null ? prefix : prefix + url,
                SubtitleMatchStart = matchedUrl ? prefix.Length : null,
                Badge = "ws " + context.Wm.LabelFor(host.WorkspaceName),
                UsageKey = "browser-tabs:" + host.ProcessName.ToLowerInvariant(),
                // The tab glyph says "tab" at a glance (the row's own icon); the browser is the badge on its corner.
                SourceIconPath = identity.ExePath(host),
                Glyph = "\uE774",
                // With site icons, the page's own icon replaces the glyph once found; the browser stays the badge.
                PreferredIcon = icons is not null && browserProfile is not null
                    ? new ResultIcon(() => icons.Cached(browserProfile, tab.Url, tab.Title),
                        loaded => icons.Request(browserProfile, tab.Url, tab.Title, loaded))
                    : null,
                Actions = ctx => ActionKits.Tab(actions, host, ctx, "\uE774", () => ActivateTabAsync(tab), () => SelectTabAsync(tab)),
                BadgeHere = host.WorkspaceName is not null && host.WorkspaceName == context.Wm.FocusedWorkspace?.Name,
            }, match, host);
        }
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        var host = glaze.Snapshot.Windows.FirstOrDefault(window => window.Id == tab.Host.Id && window.Handle == tab.Host.Handle);
        if (host is null) return;

        await actions.FocusWindow(host);
        await SelectTabAsync(tab);
    }

    private async Task SelectTabAsync(BrowserTab tab)
    {
        if (!await Task.Run(() => _reader.Select(tab))) Log.Info("browser tab is no longer available");
    }
}
