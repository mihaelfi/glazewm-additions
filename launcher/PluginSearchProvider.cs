using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>
/// One search of one plugin as a launcher provider: its own scope chip (and prefix), a section in All, and the items the
/// plugin pushed (matched here, like every other provider) or answers to queries (asked in the background, like file
/// search: results that arrive later re-run the search). Configured by <see cref="PluginHost"/>.
/// </summary>
internal sealed class PluginSearchProvider : IScopedProvider, IRefreshableSearchProvider
{
    public const string KeyPrefix = "plugin:";
    private static readonly TimeSpan QueryPause = TimeSpan.FromMilliseconds(60), SlowQueryPause = TimeSpan.FromMilliseconds(300);
    private const int ScopedLimit = 60;

    private sealed record Config(PluginDeclaration Declaration, PluginSearch Search, ScopeInfo Scope, int SectionSize);

    private readonly PluginHost _host;
    private Config _config = null!;

    // Query mode: the newest wanted query, the one in flight, and the last answer.
    private readonly Lock _gate = new();
    private (string Text, int Limit, bool Own, bool Loose)? _wanted;
    private bool _running;
    private (string Text, int Limit, bool Own, bool Loose)? _cachedQuery;
    private IReadOnlyList<PluginRow> _cached = [];
    private bool _cachedMore;
    private CancellationTokenSource? _inFlight;

    public PluginSearchProvider(PluginHost host, string pluginId, string key)
    {
        _host = host;
        PluginId = pluginId;
        Key = key;
        Kind = (ResultKind)PluginKinds.For(key);
    }

    public string PluginId { get; }
    /// <summary>"plugin id:search id".</summary>
    public string Key { get; }
    public PluginSearch Search => Volatile.Read(ref _config).Search;

    public void Configure(PluginDeclaration declaration, PluginSearch search, char? prefix, int sectionSize) =>
        Volatile.Write(ref _config, new Config(declaration, search,
            new ScopeInfo((SearchScope)(int)Kind, search.Chip, prefix, search.Placeholder), sectionSize));

    public int Priority => 10;
    public ResultKind Kind { get; }
    public ScopeInfo ScopeInfo => Volatile.Read(ref _config).Scope;
    public string SectionTitle => Search.Title;
    public int SectionSize => Volatile.Read(ref _config).SectionSize;
    public bool HasMore { get { lock (_gate) return _cachedMore && Search.Mode == PluginSearchMode.Query; } }

    public string UsageKey(PluginItem item) => $"{KeyPrefix}{Key}:{item.Id}";

    public Task RefreshAsync(WmSnapshot snapshot)
    {
        if (Search.RefreshOnOpen && Search.Mode == PluginSearchMode.Push) _host.RequestRefresh(PluginId, Search.Id);
        return Task.CompletedTask;
    }

    IEnumerable<ProviderResult> ISearchProvider.Search(SearchContext context)
    {
        var config = Volatile.Read(ref _config);
        if (context.Query.WorkspaceToken is not null &&
            (config.Search.Scope != "tabs" || config.Search.Mode != PluginSearchMode.Push)) return [];
        bool own = context.Scope == config.Scope.Scope;
        if (!context.IsHome || own) _host.Touch(PluginId);
        return config.Search.Mode == PluginSearchMode.Push ? SearchPushed(context, config) : SearchQuery(context, config, own);
    }

    // ---- push ----

    private List<ProviderResult> SearchPushed(SearchContext context, Config config)
    {
        var rows = _host.Rows(PluginId, config.Search.Id);
        var results = new List<ProviderResult>();
        var profiles = PluginId == "browser" && config.Search.Id == "tabs" ? BrowserBadges(rows, context.Wm) : null;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (context.Query.WorkspaceToken is not null && (row.Type.Extends != PluginBase.Url ||
                !row.Type.WindowActions || PluginWindows.Resolve(row.Item.Window, context.Wm) is null)) continue;
            var key = UsageKey(row.Item);
            if (context.IsHome && !context.ListAll && !context.Recents.ContainsKey(key)) continue;
            var profile = profiles?.GetValueOrDefault(row.Instance.Order);
            var subtitle = DisplaySubtitle(row, profile);
            if (context.IsHome)
            {
                // Its own scope lists everything in the plugin's order; the home screen in All only what was used before.
                var owner = config.Search.Scope == "tabs" ? PluginWindows.Resolve(row.Item.Window, context.Wm) : null;
                var item = Item(row, key, context, config, null, owner, subtitle, profile: profile);
                if (!context.ListAll && item.NoHistory) continue;
                if (context.ListAll)
                    results.Add(new ProviderResult(item, default, HomeSection: config.Search.Title, HomeRank: rows.Count - i));
                else results.Add(new ProviderResult(item, default));
                continue;
            }

            var match = context.Match(row.Item.Title);
            string? keyword = null;
            foreach (var k in row.Item.Keywords)
            {
                var km = context.Match(k);
                if (km.Quality < MatchQuality.Substring) continue;
                km = km with { Score = km.Score - 40 };
                if (km.CompareTo(match) > 0) { match = km; keyword = k; }
            }
            int? subtitleMatch = null;
            var displayed = context.BetterSubtitle(row.Item.Title, subtitle, match);
            if (displayed.Found) { match = displayed; subtitleMatch = 0; keyword = null; }
            var window = PluginWindows.Resolve(row.Item.Window, context.Wm);
            bool privateRow = row.Item.Private || config.Search.Scope == "tabs" && window is not null &&
                _host.Services.ProfileForWindow?.Invoke(window)?.IsPrivate == true;
            string? alias = null;
            if (!privateRow) match = context.WithAlias(key, match, out alias);
            // A saved page alias (url:…) finds the tab showing that page, as it does the built-in tab rows.
            string? pageAlias = null;
            if (!privateRow && alias is null && config.Search.Scope == "tabs" && PageAlias(context, row.Item.Url) is { } page && page.Hit.Match.CompareTo(match) > 0)
            {
                match = page.Hit.Match;
                alias = page.Hit.Alias;
                pageAlias = page.Target;
            }
            if (alias is not null) { keyword = null; subtitleMatch = null; }
            // The browser's tabs keep a title matched letter by letter in All, as the built-in tab rows and windows do.
            bool tabs = config.Search.Scope == "tabs";
            if (!match.Found || (tabs ? subtitleMatch is not null && context.Hides(match, bySubtitle: true) : context.Hides(match, subtitleMatch is not null))) continue;
            results.Add(new ProviderResult(Item(row, key, context, config, alias, window, subtitle, subtitleMatch, keyword,
                profile: profile, aliasKey: pageAlias), match, window));
        }
        return results;
    }

    /// <summary>The address <paramref name="url"/> when it's a web page (http or https), else null.</summary>
    internal static string? WebPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? url : null;

    /// <summary>The query's saved page alias (<c>url:…</c>) for the web page <paramref name="url"/>, compared as
    /// <see cref="UrlMatch.Normalize"/> does; null when there's none.</summary>
    private static (string Target, AliasHit Hit)? PageAlias(SearchContext context, string? url)
    {
        if (context.AliasHits.Count == 0 || WebPage(url) is not { } page) return null;
        var normalized = UrlMatch.Normalize(page);
        foreach (var (target, hit) in context.AliasHits)
            if (target.StartsWith(AliasKinds.Url, StringComparison.Ordinal)
                && string.Equals(UrlMatch.Normalize(target[AliasKinds.Url.Length..]), normalized, StringComparison.OrdinalIgnoreCase))
                return (target, hit);
        return null;
    }

    // ---- query ----

    private List<ProviderResult> SearchQuery(SearchContext context, Config config, bool own)
    {
        // The plugin gets the text as typed (case kept); the launcher's own matching below stays lower case.
        var text = context.TypedText;
        if (context.IsHome && !own) return [];
        if (!own && text.Length < config.Search.MinQueryLength) return [];
        var wanted = (text, own ? ScopedLimit : Math.Max(1, SearchEngine.Rows(config.SectionSize, context.Query.Loose) + 1), own,
            context.Query.Loose);

        IReadOnlyList<PluginRow> rows;
        lock (_gate)
        {
            if (_cachedQuery == wanted) rows = _cached;
            else
            {
                Request(wanted);
                // Until the answer comes, the previous one's rows that still match stay (no flicker).
                rows = _cached.Where(r => text.Length == 0 || r.Item.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || DisplaySubtitle(r).Contains(text, StringComparison.OrdinalIgnoreCase)
                    || r.Item.Keywords.Any(k => k.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();
            }
        }
        var results = new List<ProviderResult>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var key = UsageKey(row.Item);
            // The plugin's order is kept: every row counts as a substring match, scored by its place.
            var local = text.Length == 0 ? default : context.Match(row.Item.Title);
            var match = new TextMatch(MatchQuality.Substring, 900 - i * 40);
            var subtitle = DisplaySubtitle(row);
            var item = Item(row, key, context, config, null, PluginWindows.Resolve(row.Item.Window, context.Wm), subtitle,
                fixedMatches: local.Found ? null : row.Item.Highlight ?? []);
            results.Add(new ProviderResult(item, match));
        }
        // Its own scope says why answers may be missing, instead of only the log (Settings › Plugins says it too).
        if (own && _host.NotAnswering(PluginId))
            results.Add(new ProviderResult(new ResultItem
            {
                Target = ResultTarget.Info,
                Id = $"plugin-status:{Key}",
                Title = $"{_host.PluginName(PluginId) ?? PluginId} isn't answering",
                Subtitle = "Its last searches took too long; results may be missing · Settings › Plugins",
                Glyph = Glyphs.Info,
                UsageKey = "",
                Actions = _ => [],
            }, new TextMatch(MatchQuality.Substring, -1000)));
        return results;
    }

    private void Request((string Text, int Limit, bool Own, bool Loose) key)
    {
        if (_wanted == key) return;
        _wanted = key;
        _inFlight?.Cancel();
        if (_running) return;
        _running = true;
        Background.Run("plugin search", PumpAsync);
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            await Task.Delay(_host.NotAnswering(PluginId) ? SlowQueryPause : QueryPause);
            (string Text, int Limit, bool Own, bool Loose) query;
            CancellationTokenSource cancel;
            lock (_gate)
            {
                query = _wanted!.Value;
                cancel = _inFlight = new CancellationTokenSource();
            }
            (IReadOnlyList<PluginRow> Rows, bool More) answer = ([], false);
            try { answer = await _host.QueryAsync(PluginId, Search, query.Text, query.Limit, query.Own, cancel.Token, query.Loose); }
            catch (Exception e) { Log.Error($"plugin {Key}: query", e); }
            bool latest;
            lock (_gate)
            {
                latest = _wanted == query;
                if (!cancel.IsCancellationRequested || latest)
                {
                    _cachedQuery = query;
                    _cached = answer.Rows;
                    _cachedMore = answer.More;
                }
                if (latest) _running = false;
            }
            if (latest)
            {
                _host.RaiseResultsChanged();
                return;
            }
        }
    }

    // ---- rows ----

    private Dictionary<long, BrowserProfileBadge> BrowserBadges(IReadOnlyList<PluginRow> rows, WmSnapshot wm)
    {
        // Each extension connection belongs to one profile. A uniquely matched window identifies all its tabs.
        var badges = new Dictionary<long, BrowserProfileBadge>();
        foreach (var instance in rows.GroupBy(row => row.Instance))
        {
            if (_host.Services.ProfileForWindow is not { } readProfile) break;
            var known = instance.Select(row => row.Item.Window).OfType<WindowRef>().Distinct()
                .Where(reference => reference.Hwnd is not null || reference.TitleContains is not null)
                .Select(reference => PluginWindows.Resolve(reference, wm, requireUnique: true))
                .OfType<WmWindow>().Select(window => readProfile(window))
                .Where(profile => profile.MultipleProfiles && profile.Directory is not null && profile.Name is not null)
                .DistinctBy(profile => profile.Directory).Take(2).ToList();
            if (known.Count == 1) badges.Add(instance.Key.Order, new BrowserProfileBadge(known[0].Name!, known[0].Avatar));
        }
        foreach (var group in rows.Where(row => row.ShowInstance).Select(row => row.Instance).DistinctBy(instance => instance.Order)
            .GroupBy(instance => (instance.Declaration.Pid, Label: instance.Declaration.Pid is null ? instance.Declaration.Instance : null)))
        {
            var instances = group.OrderBy(i => i.Order).ToList();
            if (instances.Count < 2) continue;
            for (int i = 0; i < instances.Count; i++)
                badges.TryAdd(instances[i].Order, new BrowserProfileBadge($"Profile {i + 1}", null, $"{i + 1}"));
        }
        return badges;
    }

    private static string DisplaySubtitle(PluginRow row, BrowserProfileBadge? profile = null)
    {
        var subtitle = row.Item.Subtitle;
        if (profile is not null)
        {
            int end = subtitle.IndexOf(" · ", StringComparison.Ordinal);
            if (end < 0) end = subtitle.Length;
            return end == 0 ? profile.Name : subtitle.Insert(end, $" · {profile.Name}");
        }
        if (row.ShowInstance && row.Instance.Declaration.Instance is { } instance && !subtitle.Contains(instance, StringComparison.OrdinalIgnoreCase))
            subtitle = subtitle.Length == 0 ? instance : $"{subtitle} · {instance}";
        return subtitle;
    }

    private ResultItem Item(PluginRow row, string key, SearchContext context, Config config, string? alias, WmWindow? window,
        string subtitle, int? subtitleMatch = null, string? keyword = null, int[]? fixedMatches = null, BrowserProfileBadge? profile = null,
        string? aliasKey = null)
    {
        var item = row.Item;
        if (keyword is not null)
        {
            // A subtitle that already shows the keyword (a tab's URL) gets it highlighted in place, not repeated.
            int at = subtitle.IndexOf(keyword, StringComparison.Ordinal);
            if (at >= 0) subtitleMatch = at;
            else
            {
                var lead = subtitle.Length == 0 ? "" : subtitle + " · ";
                subtitle = lead + keyword;
                subtitleMatch = lead.Length;
            }
        }
        var pluginIcon = row.Instance.Declaration.Icon;
        // The glyph shows until (or unless) an icon loads: a missing file has none.
        string glyph = item.Icon?.Glyph
            ?? (item.Path is not null ? (item.IsFolder == true ? "\uE8B7" : "\uE8A5") : pluginIcon?.Glyph ?? PluginParser.DefaultItemGlyph);
        string? iconPath = item.Icon?.Path ?? item.Path ?? (item.Icon is null ? pluginIcon?.Path : null);
        string? windowLabel = window is null ? null : "ws " + context.Wm.LabelFor(window.WorkspaceName);
        // Row ids are unique per instance; the usage key (frecency, aliases) is the same for every instance.
        var id = row.ShowInstance ? $"{key}#{row.Instance.Order}" : key;
        var search = config.Search.Id;
        var services = _host.Services;
        // A tab from the browser extension: learned by its page and site, as the built-in tab rows are (its id changes).
        bool browserTab = config.Search.Scope == "tabs";
        var known = browserTab && window is not null ? services.ProfileForWindow?.Invoke(window) : null;
        bool isPrivate = item.Private || known?.IsPrivate == true;
        // Prefer the extension's stable identifier even after the UI Automation cache warms up.
        var profileId = item.Profile ?? known?.Directory;
        bool transient = isPrivate || browserTab && string.IsNullOrWhiteSpace(profileId);
        var (rankKey, groupKey) = browserTab && !transient
            ? Ranking.ProfileTabKeys(window?.ProcessName ?? row.Instance.Declaration.Instance ?? PluginId, profileId!, item.Url, item.Title)
            : ((string?)null, (string?)null);
        var (adjustKey, adjustLabel) = browserTab && !transient
            ? RankAdjustments.ForTab(window?.ProcessName ?? row.Instance.Declaration.Instance ?? PluginId, profileId!, item.Url, item.Title,
                window?.ProcessName ?? row.Instance.Declaration.Name, rankKey)
            : ((string?)null, (string?)null);
        return new ResultItem
        {
            Target = browserTab ? ResultTarget.Tab : ResultTarget.Other,
            Id = id,
            Title = item.Title,
            Subtitle = subtitle,
            SubtitleMatchStart = subtitleMatch,
            Badge = windowLabel ?? item.Badge,
            BadgeHere = window?.WorkspaceName is { } ws && ws == context.Wm.FocusedWorkspace?.Name,
            Glyph = glyph,
            IconPath = iconPath,
            SourceIconPath = pluginIcon?.Path,
            ProfileBadge = profile,
            UsageKey = key,
            NoHistory = transient,
            RankKey = rankKey,
            GroupKey = groupKey,
            AdjustKey = adjustKey,
            AdjustLabel = adjustLabel,
            MatchedAlias = alias,
            AliasKey = isPrivate ? null : aliasKey ?? key,
            FixedTitleMatches = fixedMatches,
            BrowsePath = item.IsFolder == true && item.Path is { } folder ? folder : null,
            Preview = PreviewTargets.ForPlugin(window, item.Window, Picture(row, search, window), item.Preview?.Front == true),
            Actions = ctx => PluginActions.Build(_host, row, search, ctx, context.Query.Text, services),
            Destination = isPrivate ? null : Destination(row, window, services),
            // A tab or editor tab is open in its window; a recent file isn't.
            IsOpenDestination = window is not null,
            DestinationSource = window is null ? row.Instance.Declaration.Name : config.Search.Scope == "tabs" ? "tab" : "editor tab",
        };
    }

    /// <summary>The exact page or file an item names (<see cref="Destinations"/>), only from a plugin that agreed to send
    /// exact identities, never for a private item: a page needs its window's browser profile told apart.</summary>
    private static string? Destination(PluginRow row, WmWindow? window, PluginServices services)
    {
        var item = row.Item;
        if (item.Private || !row.Instance.Declaration.Has(PluginCapabilities.Identity)) return null;
        if (WebPage(item.Url) is { } page)
            return window is not null && services.ProfileForWindow?.Invoke(window) is { IsPrivate: false, Directory: { } directory }
                ? Destinations.Page(page, window.ProcessName, directory) : null;
        return item.IsFolder == true ? null : Destinations.File(item.Path);
    }

    /// <summary>The widest picture the launcher asks a plugin for, in pixels (the preview is at most 640 DIPs wide).</summary>
    internal const int PictureWidth = 640;

    /// <summary>An item's picture, when the plugin says it can send one.</summary>
    private PreviewPicture? Picture(PluginRow row, string search, WmWindow? window)
    {
        if (row.Item.Preview is not { } hint) return null;
        var key = $"{PluginId}#{row.Instance.Order}:{search}:{row.Item.Id}@{hint.CapturedAt?.ToString() ?? "-"}";
        bool visible = window is { Shown: true } && window.State != "minimized";
        // The caption names the instance ("Edge", "Edge · Work") when there is one: it says more than the plugin's name.
        var source = row.Instance.Declaration.Instance ?? row.Instance.Declaration.Name;
        return new PreviewPicture(key, row.Item.Title, source, visible,
            cancel => _host.PreviewAsync(row, search, PictureWidth, visible, cancel));
    }
}

/// <summary>
/// A plugin push search that joins a built-in scope (<c>scope</c> in its declaration; the browser extension's tabs join
/// <c>^</c>): its rows take that scope's kind, so they show in its chip and its section in All, follow its switch and rank
/// like its own rows; there's no chip, prefix or section of its own. The search itself is the plugin's
/// <see cref="PluginSearchProvider"/>, which never breaks the search: a failure is logged and gives no rows.
/// </summary>
internal sealed class PluginScopeMember(PluginSearchProvider inner, ResultKind kind) : IRefreshableSearchProvider
{
    public PluginSearchProvider Inner => inner;
    public ResultKind Kind => kind;
    /// <summary>As the built-in provider of that kind (<see cref="BrowserTabSearchProvider"/> for tabs).</summary>
    public int Priority => kind == ResultKind.Tab ? 72 : inner.Priority;
    public string? SettingKey => kind == ResultKind.Tab ? ProviderSwitches.TabsKey : null;

    public Task RefreshAsync(WmSnapshot snapshot) => inner.RefreshAsync(snapshot);

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        try { return ((ISearchProvider)inner).Search(context).ToList(); }
        catch (Exception e)
        {
            Log.Error($"plugin {inner.Key}: search", e);
            return [];
        }
    }
}
/// <summary>The actions of a plugin item: the plugin's own (sent back as <c>invoke</c>) and its base type's built-ins.</summary>
internal static class PluginActions
{
    public static IReadOnlyList<ResultAction> Build(PluginHost host, PluginRow row, string searchId, ActionContext ctx, string query,
        PluginServices services)
    {
        var item = row.Item;
        var type = row.Type;
        var named = new List<(string Id, ResultAction Action)>();
        var declared = type.Actions.ToDictionary(a => a.Id, a => PluginAction(host, row, searchId, a, query, services, ctx));
        // "shifted": Shift runs another of its actions.
        foreach (var action in type.Actions)
            named.Add((action.Id, action.Shifted is { } shifted && declared.TryGetValue(shifted, out var variant)
                ? declared[action.Id] with { Shifted = variant } : declared[action.Id]));
        foreach (var (id, action) in Builtins(type.Extends, item, ctx, services))
            if (type.Builtins is null || type.Builtins.Contains(id)) named.Add((id, action));
        if (type.Builtins is { } order)
        {
            // The offered built-ins in the plugin's order, after its own actions.
            var own = named.Where(n => type.Actions.Any(a => a.Id == n.Id)).ToList();
            var built = named.Where(n => !type.Actions.Any(a => a.Id == n.Id)).OrderBy(n => order.TakeWhile(x => x != n.Id).Count()).ToList();
            named = [.. own, .. built];
        }
        if (item.Actions is { } allowed) named = named.Where(n => allowed.Contains(n.Id)).ToList();
        named.AddRange(WindowBuiltins(type, item, ctx, services));
        if (named.Count == 0) return [];

        // The default first; the plugin's shortcuts win over a built-in's on the same keys.
        var defaultId = type.Default ?? (type.Actions.Count > 0 ? type.Actions[0].Id : null);
        int index = defaultId is null ? -1 : named.FindIndex(n => n.Id == defaultId);
        if (index > 0) { var d = named[index]; named.RemoveAt(index); named.Insert(0, d); }
        var taken = type.Actions.Select(a => a.Shortcut).OfType<KeyChord>().ToHashSet();
        return named.Select(n => type.Actions.Any(a => a.Id == n.Id) || n.Action.Shortcut is not { } s || !taken.Contains(s)
            ? n.Action : n.Action with { Shortcut = null }).ToList();
    }

    private static ResultAction PluginAction(PluginHost host, PluginRow row, string searchId, PluginAction action, string query,
        PluginServices services, ActionContext ctx)
    {
        var flags = ActionFlags.WaitForReply;
        if (action.Confirm) flags |= ActionFlags.Confirm;
        if (action.Destructive) flags |= ActionFlags.Destructive;
        if (!action.CountsAsUse) flags |= ActionFlags.NoUsage;
        if (!action.ClosesLauncher) flags |= ActionFlags.KeepOpen;
        if (action.RestoreFocus && !action.FocusWindow) flags |= ActionFlags.RestoreFocus;
        WindowRef? focus = null;
        return new ResultAction(action.Title, action.Glyph, async () =>
            {
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                focus = await host.InvokeAsync(row, searchId, action.Id, shift, query);
            },
            Shortcut: action.Shortcut, Flags: flags,
            // A trusted local identifier for the default tab focus action. Never expose plugin text to the overlay.
            Id: searchId == "tabs" && action.FocusWindow && action.Id == (row.Type.Default ?? row.Type.Actions.FirstOrDefault()?.Id)
                ? "plugin.switchTab" : null,
            ConfirmTitle: action.Confirm ? action.ConfirmTitle ?? ConfirmText.Again(action.Title.ToLowerInvariant()) : null,
            Glance: action.Glance, Detail: action.Detail,
            Then: () => focus is not null || action.FocusWindow ? FocusAsync(focus ?? row.Item.Window, ctx, services) : Task.CompletedTask);
    }

    /// <summary>Focuses the window an item names: through GlazeWM when it manages it (switching workspace), else directly.</summary>
    internal static async Task FocusAsync(WindowRef? reference, ActionContext ctx, PluginServices services)
    {
        if (reference is null) return;
        if (PluginWindows.Resolve(reference, ctx.Wm) is { } managed && services.Actions is { } actions)
        {
            await actions.FocusWindow(managed);
            return;
        }
        var hwnd = PluginWindows.FindUnmanaged(reference);
        if (hwnd == IntPtr.Zero) { Log.Info("plugin: the window to focus wasn't found"); return; }
        if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Native.ForceForeground(hwnd);
    }

    /// <summary>A base type's built-in actions for an item, by id, in the launcher's order (only those the item can have).</summary>
    internal static IEnumerable<(string Id, ResultAction Action)> Builtins(PluginBase extends, PluginItem item, ActionContext ctx,
        PluginServices services)
    {
        switch (extends)
        {
            case PluginBase.Path when item.Path is { } path:
                bool folder = item.IsFolder ?? (!path.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(path));
                if (folder)
                {
                    yield return ("path.open", ActionKits.OpenFolder("Open", path, () => Actions.OpenPath(path)));
                    yield return ("path.openLocation", ActionKits.ShowInFolder(path));
                    yield return ("path.terminal", ActionKits.ShellMenu(path, "Open shell here", mainShortcuts: true));
                    yield return ("path.copyPath", ActionKits.CopyPath(path));
                    yield break;
                }
                var open = new ResultAction("Open", "\uE8E5", () => { Actions.OpenPath(path); return Task.CompletedTask; });
                var defaults = OpenWith.Shared?.DefaultActions(path, open) ?? [open];
                foreach (var d in defaults) yield return ("path.open", d);
                yield return ("path.openLocation", ActionKits.ShowInFolder(path) with { Shortcut = KeyChord.CtrlEnter });
                if (OpenWith.Shared is { } openWith) yield return ("path.openWith", openWith.Menu(path));
                if (ActionKits.Runnable.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    yield return ("path.runAsAdmin", new ResultAction("Run as administrator", Glyphs.Admin, () => Actions.RunFileAsAdmin(path),
                        Shortcut: KeyChord.CtrlShiftEnter));
                yield return ("path.terminal", ActionKits.ShellMenu(Path.GetDirectoryName(path) ?? path, "Open shell in its folder", mainShortcuts: false));
                yield return ("path.copyPath", ActionKits.CopyPath(path));
                break;

            case PluginBase.Url when item.Url is { } url:
                yield return ("url.open", new ResultAction("Open", "\uE774", () => { Actions.OpenShellItem(url); return Task.CompletedTask; }));
                yield return ("url.copy", new ResultAction("Copy URL", "\uE8C8", () => { Actions.CopyText(url); return Task.CompletedTask; },
                    Detail: url, Flags: ActionFlags.NoUsage));
                break;

            case PluginBase.Window when item.Window is { } reference:
                if (PluginWindows.Resolve(reference, ctx.Wm) is { } window && services.Actions is { } actions)
                {
                    var exe = services.Identity?.ExePath(window);
                    foreach (var action in ActionKits.Window(actions, window, exe, ctx))
                        if (WindowActionId(action) is { } id) yield return (id, action);
                }
                else if (PluginWindows.FindUnmanaged(reference) != IntPtr.Zero)
                    yield return ("window.focus", new ResultAction("Switch to window", Glyphs.Switch, () => FocusAsync(reference, ctx, services),
                        Id: "window.focus"));
                break;

            case PluginBase.Text when item.Text is { } text && services.Paster is { } paster:
                var copy = new ResultAction("Copy only", "\uE8C8", () => { paster.Copy(text); return Task.CompletedTask; },
                    Hint: "Shift+↵", Flags: ActionFlags.RestoreFocus);
                yield return ("text.paste", new ResultAction("Paste", "\uE77F", () => paster.PasteAsync(text, services.PreviousWindow()),
                    Shifted: copy, Flags: ActionFlags.RestoreFocus, Glance: "Paste"));
                yield return ("text.copy", copy);
                break;
        }
    }

    /// <summary>The protocol's built-in id for a window action (its launcher <see cref="ResultAction.Id"/>, with two
    /// renames the protocol keeps for compatibility).</summary>
    /// <summary>A <c>url</c> item in a window the launcher knows (the browser extension's tabs) can move that window, as the
    /// built-in tab rows can: Bring window to this workspace (when it's elsewhere) and Move window to workspace › (Ctrl+1‒9,
    /// Shift stays). After the plugin's own actions and built-ins, unless the type says <c>"windowActions": false</c>.</summary>
    internal static IEnumerable<(string Id, ResultAction Action)> WindowBuiltins(PluginType type, PluginItem item, ActionContext ctx,
        PluginServices services)
    {
        if (type.Extends != PluginBase.Url || !type.WindowActions || services.Actions is not { } actions
            || PluginWindows.Resolve(item.Window, ctx.Wm) is not { } window) yield break;
        const string detail = "moves the browser window";
        var here = ctx.Wm.FocusedWorkspace?.Name;
        if (here is not null && window.WorkspaceName is { } ws && ws != here)
            yield return ("url.bringHere", new ResultAction("Bring window to this workspace", Glyphs.Bring,
                () => actions.MoveWindow(window, here, follow: true), Detail: detail, UsageWorkspace: here, Id: "tab.bringHere"));
        yield return ("url.moveTo", new ResultAction("Move window to workspace", Glyphs.Move, null, Hint: "Ctrl+1‒9", Detail: detail, Id: "tab.moveTo",
            Children: () => ActionKits.WorkspaceSlots(ctx.Wm, "Move window to workspace", window.WorkspaceName,
                (target, follow) => actions.MoveWindow(window, target, follow))) { MoveSource = window });
    }

    private static string? WindowActionId(ResultAction action) => action.Id switch
    {
        "window.focus" or "window.moveToTarget" => "window.focus", // "@N" in the query moves it instead
        "window.location" => "window.openLocation",
        "window.bringHere" or "window.moveTo" or "window.runAsAdmin" or "window.restartAsAdmin" or "window.close"
            or "window.endTask" => action.Id,
        _ => null,
    };
}

/// <summary>Finds the window a <see cref="WindowRef"/> names: among GlazeWM's windows (for the workspace chip and focus), or
/// any visible top-level window.</summary>
internal static class PluginWindows
{
    private static readonly ConditionalWeakTable<WmSnapshot, Dictionary<long, uint>> Pids = new();

    public static WmWindow? Resolve(WindowRef? reference, WmSnapshot wm, bool requireUnique = false)
    {
        if (reference is null || wm.Windows.Count == 0) return null;
        if (reference.Hwnd is { } hwnd) return wm.Windows.FirstOrDefault(w => w.Handle == hwnd);
        Dictionary<long, uint>? pids = null;
        if (reference.Pid is not null)
            lock (Pids)
                pids = Pids.GetValue(wm, s => s.Windows.ToDictionary(w => w.Handle, w =>
                {
                    Native.GetWindowThreadProcessId(new IntPtr(w.Handle), out uint pid);
                    return pid;
                }));
        WmWindow? match = null;
        foreach (var window in wm.Windows)
        {
            if (!Matches(reference, window.Title, window.ProcessName, pids?.GetValueOrDefault(window.Handle) ?? 0)) continue;
            if (!requireUnique) return window;
            if (match is not null) return null;
            match = window;
        }
        return match;
    }

    internal static bool Matches(WindowRef reference, string title, string process, uint pid)
    {
        if (reference.Pid is { } wanted && pid != wanted) return false;
        if (reference.Process is { } name && !string.Equals(StripExe(process), name, StringComparison.OrdinalIgnoreCase)) return false;
        if (reference.TitleContains is { } part && !title.Contains(part, StringComparison.OrdinalIgnoreCase)) return false;
        if (reference.TitleSegment is { } segment && !title.Split(reference.TitleSeparator ?? WindowRef.DefaultSeparator)
                .Any(s => s.Trim().Equals(segment, StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    private static string StripExe(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>A visible top-level window that matches (not only GlazeWM's): for focusing.</summary>
    public static IntPtr FindUnmanaged(WindowRef reference)
    {
        if (reference.Hwnd is { } h) return Native.IsWindow(new IntPtr(h)) ? new IntPtr(h) : IntPtr.Zero;
        IntPtr found = IntPtr.Zero;
        var names = new Dictionary<uint, string>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd)) return true;
            var text = Native.WindowText(hwnd);
            if (text.Length == 0) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (!names.TryGetValue(pid, out var process))
            {
                try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); process = p.ProcessName; }
                catch (Exception) { process = ""; }
                names[pid] = process;
            }
            if (!Matches(reference, text, process, pid)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
