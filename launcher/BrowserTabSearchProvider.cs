namespace GlazeLauncher;

/// <summary>
/// Open tabs of every Chrome and Edge window GlazeWM manages, from the shared <see cref="BrowserTabReader"/> (read on a
/// background thread when the launcher opens). Titles lose the browser's status suffixes (" - Sleeping"); with
/// <c>browserTabs.matchUrls</c> the window's address bar gives its active tab's URL, which is matched and shown too.
/// Enter selects the tab by its runtime ID within its original window. An alias on an active tab names its page
/// (<c>url:…</c>): it finds the tab while the page is open in it, and otherwise a row that opens the page.
/// </summary>
internal sealed class BrowserTabSearchProvider(GlazeClient glaze, WindowIdentity identity, Actions actions, SettingsStore? settings = null,
    SiteIcons? siteIcons = null, IReadOnlyList<BrowserProfile>? browsers = null, BrowserTabReader? reader = null, TabUrls? tabUrls = null,
    TabCaptures? captures = null, Func<IReadOnlySet<int>>? superseded = null, Func<IReadOnlyList<string>>? supersedingPages = null)
    : IRefreshableSearchProvider, IAliasTargets
{
    private const string PageGlyph = "\uE774";
    /// <summary>Marks a URL guessed from History (<see cref="TabUrls"/>), in the subtitle.</summary>
    internal const string InferredMark = "≈ ";
    /// <param name="IsActive">The window's selected tab.</param>
    /// <param name="Url">The address bar's text, on the active tab only, and only when it was read.</param>
    /// <param name="Profile">The window's browser profile and private state (null: not read).</param>
    internal sealed record BrowserTab(WmWindow Host, uint ProcessId, string RuntimeId, string Title, bool IsActive = false, string? Url = null,
        WindowProfile? Profile = null)
    {
        public bool IsPrivate => Profile?.IsPrivate == true;
    }

    private readonly BrowserTabReader _reader = reader ?? new BrowserTabReader(browsers);

    /// <summary>The tab cache (tests set it; the app fills it from UI Automation in <see cref="RefreshAsync"/>).</summary>
    internal IReadOnlyList<BrowserTab> Tabs { get => _reader.Tabs; set => _reader.Tabs = value; }

    public int Priority => 72;
    public ResultKind Kind => ResultKind.Tab;
    public string SettingKey => ProviderSwitches.TabsKey;

    private BrowserTabSettings Options => settings?.Current.BrowserTabs ?? new();

    private IReadOnlyList<BrowserProfile> Browsers => _reader.Browsers;

    private static readonly IReadOnlyDictionary<string, InferredUrl> NoGuesses = new Dictionary<string, InferredUrl>();
    private IReadOnlyDictionary<string, InferredUrl> _inferred = NoGuesses;
    private int _generation;

    /// <summary>Background tabs' URLs guessed from History, by <see cref="TabUrls.Key"/> (tests set them).</summary>
    internal IReadOnlyDictionary<string, InferredUrl> InferredUrls { get => _inferred; set => _inferred = value; }

    /// <summary>The last History lookup started by <see cref="RefreshAsync"/> (tests wait for it).</summary>
    internal Task UrlsLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>Guessed URLs arrived after the results were shown. Raised on a pool thread.</summary>
    public event Action? Changed;

    public async Task RefreshAsync(WmSnapshot snapshot)
    {
        var options = Options;
        bool readAddress = options.MatchUrls || options.SiteIcons && siteIcons is not null || HasPageAliases;
        await _reader.RefreshAsync(snapshot, readAddress);
        // Look the site icons up now (on their own thread), so most are ready by the time something is typed.
        if (options.SiteIcons && siteIcons is not null)
            foreach (var tab in _reader.Tabs.Where(t => !t.IsPrivate))
                if (BrowserProfile.For(tab.Host.ProcessName, Browsers) is { } browser) siteIcons.Request(browser, tab.Url, tab.Title);
        if (options.InferUrls && tabUrls is not null) LoadUrls(_reader.Tabs);
        else _inferred = NoGuesses;
        // Each window's front tab is pictured now (in the background), for when it's a background tab later.
        captures?.AfterRead(_reader.Tabs);
    }

    private void LoadUrls(IReadOnlyList<BrowserTab> tabs)
    {
        int generation = Interlocked.Increment(ref _generation);
        var browsers = Browsers;
        UrlsLoaded = Task.Run(() => tabUrls!.For(tabs, browsers)).ContinueWith(task =>
        {
            if (task.Exception is { } error)
            {
                Log.Error("browser tabs: guessing URLs from History", error.GetBaseException());
                return;
            }
            if (generation != Volatile.Read(ref _generation)) return;
            bool same = task.Result.Count == _inferred.Count && task.Result.All(kv => _inferred.TryGetValue(kv.Key, out var old) && old == kv.Value);
            _inferred = task.Result;
            if (!same) Changed?.Invoke();
        }, TaskScheduler.Default);
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var tabs = _reader.Tabs;
        if ((context.IsHome && !context.ListAll) || tabs.Count == 0) yield break;

        bool matchUrls = Options.MatchUrls;
        var icons = Options.SiteIcons ? siteIcons : null;
        var urlQuery = context.Query.Text.Contains("://", StringComparison.Ordinal)
            ? UrlMatch.WithoutScheme(context.Query.Text)
            : context.Query.Text;
        var urlTerms = context.Terms.With(urlQuery);
        var windows = context.Wm.Windows.GroupBy(window => window.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var pageAliases = PageAliasHits(context);
        var saved = SavedPages;
        var inferred = Options.InferUrls ? _inferred : NoGuesses;
        // Browsers whose extension is connected (a plugin that supersedes these rows) list their own tabs.
        var replaced = superseded?.Invoke();
        foreach (var tab in tabs)
        {
            if (replaced is { Count: > 0 } && replaced.Contains((int)tab.ProcessId)) continue;
            // The tab's page: the address bar's (exact) or, for a background tab, History's guess.
            var guess = tab.Url is null && inferred.Count > 0 ? inferred.GetValueOrDefault(TabUrls.Key(tab)) : null;
            var page = tab.IsActive && tab.Url is { Length: > 0 } exact ? exact : guess?.Url;
            // The page alias key: the saved target for this page when there is one (so Aliases › lists it), else its URL.
            string? aliasKey = null;
            AliasHit pageHit = default;
            if (!tab.IsPrivate && page is not null)
            {
                var normalized = UrlMatch.Normalize(page);
                aliasKey = saved.GetValueOrDefault(normalized) ?? PageKey(page);
                if (pageAliases is not null && pageAliases.TryGetValue(normalized, out var h)) pageHit = h;
            }
            var url = matchUrls && page is not null && UrlMatch.WithoutScheme(page) is { Length: > 0 } shown ? shown : null;
            var match = context.IsHome ? default : context.Match(tab.Title);
            int? subtitleMatch = null;
            if (!windows.TryGetValue(tab.Host.Id, out var host) || host.Handle != tab.Host.Handle) continue;
            var browserProfile = BrowserProfile.For(host.ProcessName, Browsers);
            var browser = browserProfile?.Name ?? host.ProcessName;
            var profileName = browserProfile is not null ? tab.Profile?.Label(browserProfile) : null;
            var prefix = url is null || guess is not null
                ? $"{browser} tab" + (profileName is not null ? $" ({profileName})" : "") + (url is null ? "" : " · " + InferredMark)
                : $"{browser} tab ({(profileName is not null ? profileName + ", " : "")}active) · ";
            var subtitle = url is null ? prefix : prefix + url + (guess?.Ambiguous == true ? " ?" : "");
            if (!context.IsHome && url is not null && urlQuery.Length > 0)
            {
                // The URL finds the tab by its site or path; a title match of similar quality wins, and a guessed URL
                // ranks a little lower than one read from the address bar.
                var byUrl = context.MatchSubtitle(url, urlTerms);
                byUrl = byUrl with { Score = byUrl.Score - (guess is null ? 60 : 70) };
                if (byUrl.CompareTo(match) > 0)
                {
                    match = byUrl;
                    subtitleMatch = prefix.Length;
                }
                var across = context.MatchAcross(tab.Title, url, match);
                if (across.CompareTo(match) > 0)
                {
                    match = across;
                    subtitleMatch = prefix.Length;
                }
            }
            var displayed = context.BetterSubtitle(tab.Title, subtitle, match);
            if (displayed.Found) { match = displayed; subtitleMatch = 0; }
            string? alias = null;
            if (pageHit.Alias is not null && pageHit.Match.CompareTo(match) > 0)
            {
                match = pageHit.Match;
                alias = pageHit.Alias;
                subtitleMatch = null;
            }
            // A title matched letter by letter stays in All, as windows' titles do; a subtitle matched that way doesn't.
            if (subtitleMatch is not null && context.Hides(match, bySubtitle: true) || !context.IsHome && !match.Found) continue;

            var browserKey = "browser-tabs:" + host.ProcessName.ToLowerInvariant();
            var profileId = tab.Profile?.Directory;
            var transient = tab.IsPrivate || string.IsNullOrWhiteSpace(profileId);
            var (rankKey, groupKey) = transient ? (null, null) :
                Ranking.ProfileTabKeys(host.ProcessName, profileId!, guess is null ? page : null, tab.Title);
            var (adjustKey, adjustLabel) = transient ? (null, null)
                : RankAdjustments.ForTab(host.ProcessName, profileId!, page, tab.Title, browser, rankKey);
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.Tab,
                Id = $"tab:{host.Id}:{tab.RuntimeId}",
                Title = tab.Title,
                Subtitle = subtitle,
                SubtitleMatchStart = subtitleMatch,
                ProfileBadge = profileName is null ? null : new(profileName, tab.Profile?.Avatar),
                Badge = "ws " + context.Wm.LabelFor(host.WorkspaceName),
                UsageKey = browserKey,
                NoHistory = transient,
                RankKey = rankKey,
                GroupKey = groupKey,
                AdjustKey = adjustKey,
                AdjustLabel = adjustLabel,
                MatchedAlias = alias,
                AliasKey = tab.IsPrivate ? null : aliasKey,
                // The tab glyph says "tab" at a glance (the row's own icon); the browser is the badge on its corner.
                SourceIconPath = identity.ExePath(host),
                Glyph = "\uE774",
                // With site icons, the page's own icon replaces the glyph once found; the browser stays the badge.
                PreferredIcon = !tab.IsPrivate && icons is not null && browserProfile is not null
                    ? new ResultIcon(() => icons.Cached(browserProfile, tab.Url, tab.Title),
                        loaded => icons.Request(browserProfile, tab.Url, tab.Title, loaded))
                    : null,
                Actions = ctx => ActionKits.Tab(actions, host, ctx, "\uE774", () => ActivateTabAsync(tab), () => SelectTabAsync(tab),
                    page is null ? null : page.Contains("://", StringComparison.Ordinal) ? page : "https://" + page, inferredUrl: guess is not null),
                Preview = PreviewTargets.ForTab(host, tab.IsActive, captures?.PictureFor(tab, browser)),
                BadgeHere = host.WorkspaceName is not null && host.WorkspaceName == context.Wm.FocusedWorkspace?.Name,
                // Only the address bar's own URL is exact (never History's guess), in a profile that was told apart.
                Destination = guess is null && tab.IsActive && !tab.IsPrivate && tab.Profile?.Directory is { } directory
                    ? Destinations.Page(tab.Url, host.ProcessName, directory) : null,
                IsOpenDestination = true,
                DestinationSource = "tab",
            }, match, host);
        }
    }

    // ---- page aliases ----

    /// <summary>The alias key of a page: <c>url:</c> and its address as the browser shows it.</summary>
    internal static string PageKey(string address) => AliasKinds.Url + address.Trim();

    /// <summary>The address to open for a page key (the address bar may leave out https://).</summary>
    internal static string PageAddress(string key)
    {
        var address = key[AliasKinds.Url.Length..];
        return address.Contains("://", StringComparison.Ordinal) ? address : "https://" + address;
    }

    /// <summary>Saved page aliases exist (so the active tabs' addresses are read even without matchUrls or site icons).</summary>
    private bool HasPageAliases => settings?.Current is { AliasesEverywhere: true } s
        && s.Aliases.Values.Any(t => t.StartsWith(AliasKinds.Url, StringComparison.Ordinal));

    /// <summary>The saved page targets by normalized address (<see cref="UrlMatch.Normalize"/>), case-insensitively.</summary>
    private Dictionary<string, string> SavedPages
    {
        get
        {
            var current = settings?.Current;
            if (ReferenceEquals(current, _savedFor)) return _saved;
            var saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in current?.Aliases.Values ?? Enumerable.Empty<string>())
                if (target.StartsWith(AliasKinds.Url, StringComparison.Ordinal)) saved.TryAdd(UrlMatch.Normalize(target[AliasKinds.Url.Length..]), target);
            _savedFor = current;
            return _saved = saved;
        }
    }

    private LauncherSettings? _savedFor;
    private Dictionary<string, string> _saved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The query's page alias hits by normalized address; null when there are none.</summary>
    private static Dictionary<string, AliasHit>? PageAliasHits(SearchContext context)
    {
        Dictionary<string, AliasHit>? hits = null;
        foreach (var (target, hit) in context.AliasHits)
        {
            if (!target.StartsWith(AliasKinds.Url, StringComparison.Ordinal)) continue;
            hits ??= new(StringComparer.OrdinalIgnoreCase);
            hits[UrlMatch.Normalize(target[AliasKinds.Url.Length..])] = hit;
        }
        return hits;
    }

    public string? DescribeAlias(string key) =>
        key.StartsWith(AliasKinds.Url, StringComparison.Ordinal) ? UrlMatch.WithoutScheme(key[AliasKinds.Url.Length..]) : null;

    /// <summary>A row that opens the page, for each page alias hit whose page no tab row can show: not in an active tab
    /// read here, nor in a tab of a browser whose extension supersedes these rows (<c>supersedingPages</c>:
    /// the extension's row is the result then).</summary>
    public IEnumerable<ProviderResult> AliasResults(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        // Tabs of a browser whose extension took over aren't rows here: what the extension lists counts instead.
        var replaced = superseded?.Invoke();
        var open = _reader.Tabs.Where(t => !t.IsPrivate && t.IsActive && t.Url is { Length: > 0 } && !(replaced is { Count: > 0 } && replaced.Contains((int)t.ProcessId)))
            .Select(t => UrlMatch.Normalize(t.Url!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var page in supersedingPages?.Invoke() ?? []) open.Add(UrlMatch.Normalize(page));
        // A page in a background tab (History's guess) is found by that tab's row.
        if (Options.InferUrls)
            foreach (var guess in _inferred.Values) open.Add(UrlMatch.Normalize(guess.Url));
        foreach (var (target, hit) in context.AliasHits)
        {
            if (!target.StartsWith(AliasKinds.Url, StringComparison.Ordinal)) continue;
            if (open.Contains(UrlMatch.Normalize(target[AliasKinds.Url.Length..]))) continue;
            var address = PageAddress(target);
            var shown = UrlMatch.WithoutScheme(address);
            yield return new ProviderResult(new ResultItem
            {
                Id = target,
                Title = shown,
                Target = ResultTarget.Web,
                Subtitle = "Page · not open · opens in the default browser",
                Glyph = PageGlyph,
                UsageKey = "",
                MatchedAlias = hit.Alias,
                AliasKey = target,
                Actions = _ =>
                [
                    new ResultAction("Open", PageGlyph, () => Task.Run(() => Actions.OpenShellItem(address)), Detail: shown),
                    new ResultAction("Copy URL", "\uE8C8", () => { Actions.CopyText(address); return Task.CompletedTask; },
                        Detail: address, Flags: ActionFlags.NoUsage),
                ],
            }, hit.Match);
        }
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        var host = glaze.Snapshot.Windows.FirstOrDefault(window => window.Id == tab.Host.Id && window.Handle == tab.Host.Handle);
        if (host is null) { Log.Info("browser tab: its window is gone"); ActionOutcome.Fail(); return; }

        await actions.FocusWindow(host);
        await SelectTabAsync(tab);
    }

    private async Task SelectTabAsync(BrowserTab tab)
    {
        if (!await Task.Run(() => _reader.Select(tab))) { Log.Info("browser tab is no longer available"); ActionOutcome.Fail(); }
    }
}
