using System.Windows;

namespace GlazeLauncher;

/// <summary>A built-in action (GlazeWM command, script, or launcher control).</summary>
/// <param name="Words">Other words that find it exactly ("tips", "shortcuts" for Help).</param>
internal sealed record LauncherCommand(string Title, string Subtitle, string Glyph, string? WmCommand, string? Internal = null,
    string[]? Words = null)
{
    public string UsageKey => "cmd:" + Title;
}

/// <summary>What a provider returns; decides its section and which scopes show it.</summary>
internal enum ResultKind { App, Window, Tab, File, Command, Workspace, ExplorerTab, Favorite, Shortcut, Key, Clipboard, Setting, Calculation, Path, Env, RecentSearch, Process }

/// <summary>The chip under the search box: everything, or one kind of result.</summary>
internal enum SearchScope { All, Apps, Windows, Tabs, Files, Commands, Keys, Clipboard, Settings, Calculator, Env, RecentSearches, Processes }

/// <summary>A provider with a scope chip and a section of its own, known only at run time (a plugin search).</summary>
internal interface IScopedProvider : ISearchProvider
{
    ScopeInfo ScopeInfo { get; }
    /// <summary>"plugin id:search id": where its section goes in All (<see cref="SectionOrder.ForPlugin"/>).</summary>
    string Key { get; }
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

/// <summary>Merges provider results with one ranking policy. <paramref name="settings"/> (optional) supplies the
/// provider switches, section sizes, home-screen limits and ranking option; without it, the defaults apply.</summary>
internal sealed class SearchEngine(IReadOnlyList<ISearchProvider> providers, UsageStore usage, AliasBook aliases,
    SettingsStore? settings = null, Func<IReadOnlyList<ISearchProvider>>? dynamicProviders = null)
{
    private static readonly LauncherSettings Defaults = new();

    private LauncherSettings Options => settings?.Current ?? Defaults;

    private readonly RankAdjustmentIndex _adjustments = new();

    // An alias added to a result tells its provider (a clipboard entry pins itself).
    private readonly bool _subscribed = Subscribe(aliases, providers, dynamicProviders);

    private static bool Subscribe(AliasBook aliases, IReadOnlyList<ISearchProvider> providers, Func<IReadOnlyList<ISearchProvider>>? dynamicProviders)
    {
        aliases.Added += key =>
        {
            foreach (var provider in providers.Concat(dynamicProviders?.Invoke() ?? []).OfType<IAliasTargets>())
            {
                try { provider.AliasAdded(key); }
                catch (Exception e) { Log.Error($"alias added ({provider.GetType().Name})", e); }
            }
        };
        return true;
    }

    /// <summary>The title of an alias target, from the provider that has it; null when none does (gone, or its provider
    /// isn't there).</summary>
    public string? DescribeAlias(string key)
    {
        foreach (var provider in Providers.OfType<IAliasTargets>())
        {
            try
            {
                if (provider.DescribeAlias(key) is { } title) return title;
            }
            catch (Exception e) { Log.Error($"alias target ({provider.GetType().Name})", e); }
        }
        return null;
    }

    /// <summary>A result's actions: its own, then "Add alias…" and "Aliases ›" when it can have aliases
    /// (<see cref="ResultItem.AliasKey"/>, and its kind allowed by <see cref="AliasBook.Allows"/>).</summary>
    public IReadOnlyList<ResultAction> ActionsFor(ResultItem item, ActionContext context)
    {
        if (item.WorkspaceChoice) return item.Actions(context);
        var own = Chords.WithShared(WithWorkspaceTarget(item, item.Actions(context), context));
        // A row combined into this one (search.combineDuplicates): its actions after this row's own.
        if (item.CombinedWith is { } other) own = [.. own, .. Destinations.Joined(other, own, context)];
        var ranking = RankingActions.Menu(usage, item, context.Query, Options.Search.LearnFromPicks, settings);
        if (PinToHome(item, context) is { } pin) own = [.. own, pin];
        if (RemoveFromRecent(item) is { } remove) own = [.. own, remove];
        IReadOnlyList<ResultAction> all = item.AliasKey is not { Length: > 0 } key || !aliases.Allows(key)
            ? ranking is null ? own : [.. own, ranking]
            : [.. own, .. ActionKits.Aliases(aliases, key, item.AliasTitle ?? item.Title), .. ranking is null ? [] : new[] { ranking }];
        return Options.Actions.Consistent ? ActionContract.Apply(all) : all;
    }

    private const string RecentList = "Recent", PinnedList = "Pinned";

    /// <summary>The score a pinned key gets in the home screen's <see cref="SearchContext.Recents"/>: above any use.</summary>
    public const double PinScore = 1e9;

    /// <summary>The kinds Pin to Home offers (what a provider lists on the home screen by its key).</summary>
    private static readonly HashSet<ResultKind> Pinnable =
        [ResultKind.App, ResultKind.File, ResultKind.Command, ResultKind.Favorite, ResultKind.Shortcut, ResultKind.Setting,
            ResultKind.Path, ResultKind.Env];

    /// <summary>A pin whose result isn't there now (a file gone, a plugin away): its title, and Unpin.</summary>
    private ResultItem Unavailable(HomePin pin) => new()
    {
        Target = ResultTarget.Info,
        Id = "pin:" + pin.Key,
        Title = pin.Title.Length > 0 ? pin.Title : pin.Key,
        Subtitle = "Pinned · not available now",
        Glyph = Glyphs.Pin,
        UsageKey = pin.Key,
        Actions = _ => [PinAction(pin.Key, pin.Title, pinned: true, "") with { Title = "Unpin from Home" }],
    };

    /// <summary>Pin to Home / Unpin from Home (Ctrl+K): the result keeps a row on top of the home screen, in pin order.</summary>
    private ResultAction? PinToHome(ResultItem item, ActionContext context)
    {
        if (settings is null || item.NoHistory || item.IsHeader || item.ScopeLink is not null || item.IsHint || item.UsageKey.Length == 0) return null;
        bool pinned = Options.Home.Pinned.Any(p => p.Key == item.UsageKey);
        if (!pinned && (item.Kind is not { } kind || !Pinnable.Contains(kind) || Options.Home.Pinned.Count >= HomeSettings.MaxPinned)) return null;
        return PinAction(item.UsageKey, item.AliasTitle ?? item.Title, pinned, context.Query ?? "");
    }

    private ResultAction PinAction(string key, string title, bool pinned, string then) => pinned
        ? new ResultAction("Unpin from Home", Glyphs.Unpin, () =>
            {
                settings?.Update(s => s.Home.Pinned.RemoveAll(p => p.Key == key));
                return Task.CompletedTask;
            }, Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage, ThenQuery: then, Id: "home.unpin")
        : new ResultAction("Pin to Home", Glyphs.Pin, () =>
            {
                settings?.Update(s => s.Home.Pinned.Add(new HomePin { Key = key, Title = title }));
                return Task.CompletedTask;
            }, Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage, ThenQuery: then, Detail: "on top of the home screen", Id: "home.pin");

    /// <summary>Remove from Recent (Ctrl+Delete) on a home screen row of Recent or Recently opened: its score goes (it
    /// comes back once used again), and a path is also hidden from Recently opened (<c>home.hiddenRecent</c>).</summary>
    private ResultAction? RemoveFromRecent(ResultItem item)
    {
        if (item.HomeList is not { } list) return null;
        var path = item.LaunchTarget is { } target && Path.IsPathFullyQualified(target) ? target : null;
        if (list != RecentList && path is null) return null;
        return new ResultAction("Remove from Recent", Glyphs.Remove, () =>
            {
                if (list == RecentList) usage.ForgetRecent(item.UsageKey);
                if (path is not null && settings is not null)
                    settings.Update(s => { if (!s.Home.HiddenRecent.Contains(path, StringComparer.OrdinalIgnoreCase)) s.Home.HiddenRecent.Add(path); });
                return Task.CompletedTask;
            },
            AlsoShortcut: Chords.Remove, Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage, ThenQuery: "", Id: "recent.remove",
            Detail: list == RecentList ? "until you use it again" : "Windows' list stays as it is");
    }

    /// <summary>Opens results on a workspace (<see cref="OpenOn"/>); set by the app, null in tests that don't need it.</summary>
    public Actions? Launcher { get; set; }

    /// <summary>"@N" in the query and a result that opens something (<see cref="ResultItem.LaunchTarget"/>): first Open on
    /// workspace N (Shift: open it here and send its window there). Apps, windows and tabs handle "@N" themselves.</summary>
    private IReadOnlyList<ResultAction> WithWorkspaceTarget(ResultItem item, IReadOnlyList<ResultAction> own, ActionContext context)
    {
        if (context.FreeWorkspace && own.FirstOrDefault()?.Id != "app.free")
        {
            // An explicit move must never fall through to opening a favorite or focusing a tab.
            var menu = WorkspacePicker.MoveMenu(own);
            var move = menu is not null && Launcher is { } mover ? mover.MoveOnFree(context.Wm, menu)
                : WorkspacePicker.Unavailable("Choose a managed window or a tab with a known window");
            return [move, .. own];
        }
        if (context.TargetWorkspace is null && Launcher is { } host && WorkspacePicker.MoveMenu(own) is { } moveMenu)
            return [.. own, host.MoveOnFree(context.Wm, moveMenu)];
        // Browser extension rows supply the host-window submenu but no direct @N action.
        if (context.TargetWorkspace is { } numeric && own.FirstOrDefault()?.Id != "tab.moveToTarget"
            && WorkspacePicker.MoveMenu(own) is { Id: "tab.moveTo", Children: { } slots })
        {
            var slot = slots().FirstOrDefault(a => a.UsageWorkspace == numeric);
            return slot is null ? [WorkspacePicker.Unavailable("That workspace is unavailable"), .. own]
                : [slot with { Shortcut = null, Id = "tab.moveToTarget" }, .. own];
        }
        if (context.TargetWorkspace is not { } target || item.LaunchTarget is not { } launch || Launcher is not { } actions) return own;
        if (ActionKits.OpenTarget(own) is not { Run: { } open }) return own;
        return [ActionKits.OpenOnWorkspace(actions, context.Wm, target, open, Associations.ProcessFor(launch)), .. own];
    }

    /// <summary>The rows a provider gives for the query's alias hits (<see cref="IAliasTargets.AliasResults"/>).</summary>
    private static IEnumerable<ProviderResult> AliasRows(ISearchProvider provider, SearchContext context, bool aliasHits) =>
        aliasHits && provider is IAliasTargets targets ? targets.AliasResults(context) : [];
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
        [.. Scopes.List.Select(s => s.Info), .. Scoped.Select(p => p.ScopeInfo)];

    /// <summary>A scope's chip, or All's when it's gone (a plugin that disconnected).</summary>
    public ScopeInfo Info(SearchScope scope) => ScopeList().FirstOrDefault(s => s.Scope == scope) ?? ScopeList()[0];

    /// <summary>The scope a prefix typed first selects, built-in or plugin.</summary>
    public SearchScope? ForPrefix(char c) =>
        Scopes.ForPrefix(c) ?? Scoped.FirstOrDefault(p => p.ScopeInfo.Prefix == c)?.ScopeInfo.Scope;

    /// <summary>The plugin scopes' chips (for the home footer).</summary>
    public IReadOnlyList<ScopeInfo> PluginScopes() => Scoped.Select(p => p.ScopeInfo).ToList();

    /// <summary>A scope as <see cref="SearchHistory"/> stores it (a plugin search by its key).</summary>
    public string ScopeToken(SearchScope scope) =>
        SearchHistory.ScopeToken(scope, PluginKinds.IsPlugin(scope) ? Scoped.FirstOrDefault(p => p.ScopeInfo.Scope == scope)?.Key : null);

    /// <summary>The chip a stored scope token names: a built-in scope, or a plugin search that's connected now; null when
    /// it's unknown or gone.</summary>
    public ScopeInfo? ScopeFor(string token)
    {
        if (SectionOrder.PluginSearchKey(token) is { } key)
            return Scoped.FirstOrDefault(p => p.Key == key)?.ScopeInfo;
        return Enum.TryParse<SearchScope>(token, out var scope) && Enum.IsDefined(scope) && token == scope.ToString()
            ? Scopes.List.FirstOrDefault(s => s.Scope == scope)?.Info : null;
    }

    /// <summary>Rows a provider gets in All: its own size for a plugin search, the settings' for the rest.</summary>
    private static int SectionSize(ISearchProvider provider, SectionSizes sizes) =>
        provider is IScopedProvider scoped ? scoped.SectionSize : sizes.For(provider.Kind);

    /// <summary>The id of the first ranked result of the latest search (the top hit in All), for <see cref="TopHold"/>.</summary>
    public string? LastTopId { get; private set; }

    /// <summary>The other strong match the latest search showed second under Top matches (null: none), for
    /// <see cref="TopHold"/>.</summary>
    public string? LastAlternativeId { get; private set; }

    /// <summary>How many results the latest search ranked (for the pick log).</summary>
    public int LastCandidates { get; private set; }

    private const int MaxListed = 400;

    // A search's candidate lists, kept for the next one: a one-letter query has thousands of candidates, and building
    // these lists anew (one growing by doubling) was about 2 MB per keystroke on the large object heap, which only a
    // full collection frees. Taken and given back with Interlocked, so overlapping searches each get their own.
    private List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)>? _spareResults;
    private List<Ranked>? _spareKeyed;
    private List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)>? _spareLegacy;

    // Separate source for screen sharing. No history, plugins, aliases, personal results or preview subjects.
    internal List<ResultItem> PublicCommands(Query query, WmSnapshot wm)
    {
        if (providers.OfType<CommandSearchProvider>().FirstOrDefault() is not { } commands) return [];
        query = query with { Text = query.Text.ToLowerInvariant() };
        var context = new SearchContext(query, wm, new Dictionary<string, double>(), AliasBook.NoHits, SearchScope.Commands)
            { Terms = new SearchTerms(query.Text) };
        return commands.Search(context, audience: true).OrderByDescending(r => r.Match.Quality)
            .Select(r => r.Item).ToList();
    }

    /// <summary>
    /// The rows for a query. In the All scope with text, the best match comes first as the top hit, then a section per
    /// kind of result with a few rows each and a "Show all" row that opens that scope. In one scope, everything matching
    /// is ranked in one list, and an empty query lists all of it. Header rows (<see cref="ResultItem.IsHeader"/>) are
    /// part of the list. <paramref name="hold"/> keeps the previous top result first while typing (<see cref="TopHold"/>).
    /// </summary>
    public List<ResultItem> Search(Query query, WmSnapshot wm, SearchScope scope = SearchScope.All, TopHold hold = default,
        RankingSession? session = null)
    {
        var results = Interlocked.Exchange(ref _spareResults, null) ?? new(64);
        var keyed = Interlocked.Exchange(ref _spareKeyed, null) ?? [];
        try { return Search(query, wm, scope, hold, results, keyed, session); }
        finally
        {
            // Cleared, so the rows they held can go; kept unless a huge list (a folder of everything) made them big.
            results.Clear();
            keyed.Clear();
            if (results.Capacity <= SpareCapacity) Volatile.Write(ref _spareResults, results);
            if (keyed.Capacity <= SpareCapacity) Volatile.Write(ref _spareKeyed, keyed);
        }
    }

    private const int SpareCapacity = 32_768;

    private List<ResultItem> Search(Query query, WmSnapshot wm, SearchScope scope, TopHold hold,
        List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)> results, List<Ranked> keyed, RankingSession? session)
    {
        // In All, @free starts an app. Explicit Windows/Tabs scopes move the chosen window.
        if (query.FreeWorkspace && scope == SearchScope.All) scope = SearchScope.Apps;
        var typed = query.Text;
        LastAlternativeId = null;
        query = query with { Text = query.Text.ToLowerInvariant() };
        var terms = new SearchTerms(query.Text, query.Loose);
        var options = Options;
        var sizes = options.Search.SectionSizes;
        var switches = options.Search.Providers;
        bool openFirst = options.Search.OpenWindowsFirst;
        bool learn = options.Search.LearnFromPicks;
        var currentWs = wm.FocusedWorkspace?.Name;
        bool home = query.Text.Length == 0;
        if (session is not null && (home || !learn || !options.Search.RankingDiagnostics || Ranking.IsPrivate(scope)))
        {
            session.Reset();
            session = null;
        }
        var legacyHold = session?.Begin(typed, scope, hold.Hard) ?? default;
        List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)>? legacy = null;
        var recents = home
            ? usage.Top(currentWs, int.MaxValue).ToDictionary(entry => entry.Key, entry => entry.Score)
            : [];
        // Pinned to Home: providers list a home row for a key in Recents, so the pins go in too (ahead of everything).
        var pins = home && scope == SearchScope.All ? options.Home.Pinned : [];
        foreach (var pin in pins) recents[pin.Key] = PinScore;
        var view = home ? QueryView.Empty : usage.ForQuery(query.Text, learn);
        var usageNow = home ? default : usage.Now();
        var adjusted = home ? null : _adjustments.For(options.Search.RankAdjustments) is { Count: > 0 } steps ? steps : null;
        var context = new SearchContext(query, wm, recents, home ? AliasBook.NoHits : aliases.Match(query.Text), scope)
        {
            Terms = terms,
            TypedText = typed,
            CombinesDuplicates = !home && scope == SearchScope.All && options.Search.CombineDuplicates,
        };

        var pinned = new List<ResultItem>();
        var all = Providers;
        bool searched = false;
        bool aliasHits = context.AliasHits.Count > 0;
        // Kinds kept out of All (section size 0) that an alias still finds, and how many rows it found.
        Dictionary<ResultKind, int>? aliasOnly = null;
        foreach (var provider in all)
        {
            if (!Scopes.Includes(scope, provider.Kind) || !switches.IsOn(provider.SettingKey)) continue;
            // Section size 0: that kind shows only through its own scope, never in All (not even the home screen); only
            // the user's alias for one of its results finds it there. Recent searches have a home screen size of their own.
            bool hidden = scope == SearchScope.All
                && (home && provider.Kind == ResultKind.RecentSearch ? options.Home.RecentSearches : SectionSize(provider, sizes)) == 0;
            if (hidden && !(aliasHits && provider is IAliasTargets)) continue;
            if (!hidden) searched = true;
            IEnumerable<ProviderResult> found, extra;
            // A plugin's provider must never break the search (its data comes from another program).
            if (provider is IScopedProvider)
            {
                try
                {
                    found = hidden ? [] : provider.Search(context).ToList();
                    extra = AliasRows(provider, context, aliasHits).ToList();
                }
                catch (Exception e)
                {
                    Log.Error($"search provider {provider.GetType().Name} ({provider.Kind})", e);
                    continue;
                }
            }
            else
            {
                found = hidden ? [] : provider.Search(context);
                extra = AliasRows(provider, context, aliasHits);
            }
            HashSet<string>? ids = aliasHits && provider is IAliasTargets ? new(StringComparer.OrdinalIgnoreCase) : null;
            foreach (var result in found)
            {
                ids?.Add(result.Item.Id);
                Add(provider, result, hidden);
            }
            // An alias row for a result Search already returned (the alias matched there too) is left out.
            foreach (var result in extra)
                if (ids is null || ids.Add(result.Item.Id)) Add(provider, result, hidden);
        }

        void Add(ISearchProvider provider, ProviderResult result, bool hidden)
        {
            result.Item.Kind = provider.Kind;
            result.Item.ExplicitSort = result.SortedAt is not null;
            result.Item.RankSteps = 0;
            if (result.Pinned) pinned.Add(result.Item);
            else if (home || result.Match.Found)
            {
                double boost = 0, oldBoost = 0;
                int lead = 0;
                if (!home && !result.Item.NoHistory && result.SortedAt is null)
                {
                    var item = result.Item;
                    long hash = view.IsEmpty ? 0 : usage.HashOf(item.ItemKey);
                    boost = usage.Boost(item.ItemKey, item.GroupKey, provider.Kind, currentWs, view, hash, learn, usageNow, out oldBoost);
                    if (!view.IsEmpty) lead = view.Lead(hash);
                    // The user's ranking adjustment; a learned latch doesn't lift a result they ranked lower.
                    if (adjusted is not null && RankAdjustments.KeyFor(item) is { } adjustKey && adjusted.TryGetValue(adjustKey, out int steps))
                    {
                        item.RankSteps = steps;
                        if (steps < 0 && lead == 1) lead = 0;
                    }
                }
                double score = home
                    ? (result.HomeSection is null ? recents.GetValueOrDefault(result.Item.UsageKey) : result.HomeRank)
                    : result.Match.Score + provider.Priority + boost;
                // Copy only from the first difference onward. Explicit pins (2) apply to both rules.
                if (session is not null && (legacy is not null || oldBoost != boost || lead == 1))
                {
                    if (legacy is null)
                    {
                        legacy = Interlocked.Exchange(ref _spareLegacy, null) ?? new(64);
                        legacy.AddRange(results);
                    }
                    legacy.Add((result, result.Match.Score + provider.Priority + oldBoost, provider.Kind, oldBoost, lead == 2 ? 2 : 0));
                }
                results.Add((result, score, provider.Kind, boost, lead));
                if (hidden)
                {
                    aliasOnly ??= [];
                    aliasOnly[provider.Kind] = aliasOnly.GetValueOrDefault(provider.Kind) + 1;
                }
            }
        }

        int pinnedCount = pinned.Count;
        if (context.CombinesDuplicates)
        {
            CombineDuplicates(results);
            if (legacy is not null) CombineDuplicates(legacy, decorate: false);
        }

        if (home && scope == SearchScope.All)
        {
            var pinKeys = pins.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            var pinnedItems = pins.Select(pin => results.Where(entry => entry.Result.Item.UsageKey == pin.Key
                    && entry.Result.TargetWindow is null && entry.Result.HomeSection is null).Select(entry => entry.Result.Item)
                    .FirstOrDefault() ?? Unavailable(pin))
                .ToList();
            var recentItems = results.Where(entry => entry.Result.TargetWindow is null && entry.Result.HomeSection is null && entry.Score > 0
                    && !pinKeys.Contains(entry.Result.Item.UsageKey))
                .OrderByDescending(entry => entry.Score)
                .Take(options.Home.Recent).Select(entry => entry.Result.Item).ToList();
            // Provider sections such as "Recently opened" (Windows' Recent items), without what Recent already shows.
            var shownIds = recentItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var homeSections = results.Where(entry => entry.Result.HomeSection is not null && !shownIds.Contains(entry.Result.Item.Id))
                .GroupBy(entry => entry.Result.HomeSection!)
                .Select(group => (Name: group.Key, Items: group.OrderByDescending(entry => entry.Score)
                    .Take(group.Key == RecentSearchProvider.Section ? options.Home.RecentSearches : options.Home.RecentlyOpened)
                    .Select(entry => entry.Result.Item).ToList()))
                .ToList();
            // search.openWindowsFirst: windows on other workspaces before this one's, as when typing; off, workspace order alone.
            var openItems = results.Where(entry => entry.Result.TargetWindow is not null)
                .OrderByDescending(entry => openFirst ? OpenPriority(entry.Result.TargetWindow, currentWs) : 0)
                .ThenBy(entry => entry.Result.TargetWindow?.WorkspaceName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(options.Home.OpenWindows).Select(entry => entry.Result.Item).ToList();
            var rows = pinned;
            foreach (var item in pinnedItems) item.HomeList = PinnedList;
            if (pinnedItems.Count > 0) rows.AddRange([ResultItem.Header(PinnedList), .. pinnedItems]);
            foreach (var item in recentItems) item.HomeList = RecentList;
            foreach (var (name, items) in homeSections) foreach (var item in items) item.HomeList = name;
            if (recentItems.Count > 0) rows.AddRange([ResultItem.Header(RecentList), .. recentItems]);
            foreach (var (name, items) in homeSections)
                if (items.Count > 0)
                    rows.AddRange([ResultItem.Header(name, name == RecentSearchProvider.Section ? "; for all" : "? for all"), .. items]);
            if (openItems.Count > 0) rows.AddRange([ResultItem.Header("Open windows"), .. openItems]);
            return Finish(rows, null, results.Count + pinnedCount, "", learn);
        }

        if (home)
        {
            // One scope, nothing typed: list all of it (open things in workspace order, the rest recent first, then A–Z).
            // A provider's own section (Recent windows) comes first, under its header, then the rest under the scope's.
            var listed = pinned;
            var sectioned = results.Where(entry => entry.Result.ScopeSection is not null).ToList();
            foreach (var group in sectioned.GroupBy(entry => entry.Result.ScopeSection!))
            {
                listed.Add(ResultItem.Header(group.Key));
                listed.AddRange(group.OrderByDescending(entry => entry.Result.HomeRank).Select(entry => entry.Result.Item));
            }
            if (sectioned.Count > 0)
            {
                results.RemoveAll(entry => entry.Result.ScopeSection is not null);
                listed.Add(ResultItem.Header(Scopes.List.FirstOrDefault(s => s.Scope == scope)?.Name ?? "Everything else"));
            }
            listed.AddRange(results
                .OrderByDescending(entry => openFirst ? OpenPriority(entry.Result.TargetWindow, currentWs) : 0)
                .ThenByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Result.TargetWindow?.WorkspaceName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(MaxListed)
                .Select(entry => entry.Result.Item));
            return Finish(listed, null, results.Count + sectioned.Count + pinnedCount, "", learn);
        }

        // Both orders use the same provider snapshot, merge pairs, caps, holds and section layout.
        // Reuse the scratch keys, and skip the second pass entirely when scores and holds agree.
        List<ResultItem>? comparison = null;
        string? oldTop = null, oldAlternative = null;
        if (session is not null && (legacy is not null || legacyHold != hold))
        {
            (comparison, oldTop, oldAlternative) = Order(legacy ?? results, [.. pinned], legacyHold);
            keyed.Clear();
            if (legacy is not null)
            {
                legacy.Clear();
                if (legacy.Capacity <= SpareCapacity) Volatile.Write(ref _spareLegacy, legacy);
            }
        }
        var (ranked, topId, alternativeId) = Order(results, pinned, hold);
        LastAlternativeId = alternativeId;
        if (session is not null)
            session.Observe(typed, ranked, comparison ?? ranked, comparison is null ? topId : oldTop,
                comparison is null ? alternativeId : oldAlternative, id => keyed.Any(entry => entry.Result.Item.Is(id)));

        bool answered = pinnedCount > 0;
        // A pinned row (a calculator result) already answers the query. Files never get it (GlazeIndex matches the words in
        // any order already), nor does a query with file filters (*.zip, sort:size), where "*" would only rewrite it.
        // A clear task phrase with no good ordinary answer gets "How to…" instead (search.featureSuggestions; never both).
        if (!query.FreeWorkspace && !answered && options.Search.FeatureSuggestions && Offer(query, typed, scope, aliasHits, keyed) is { } offer) ranked.Add(offer);
        else if (searched && !answered && OffersLoose(query, scope) && SuggestsLoose(query, terms, keyed)) ranked.Add(LooseSuggestionRow(query.Text));
        foreach (var item in ranked) if (!item.IsHeader) item.Highlight(terms);
        return Finish(ranked, topId, keyed.Count + pinnedCount, query.Text, learn);

        (List<ResultItem>, string?, string?) Order(
            List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)> results,
            List<ResultItem> pinned, TopHold hold)
        {
            // Within a tier, a title match comes before a subtitle match (a URL, a path), then a title that starts with the
            // query ("app-notes" → app-notes.txt before my-app-notes.txt), then open windows (other workspaces first), then
            // the score. The keys are worked out once per result.
            keyed.EnsureCapacity(results.Count);
            foreach (var (result, score, kind, boost, lead) in results)
                keyed.Add(new Ranked(result, score, kind, result.Item.Title.StartsWith(query.Text, StringComparison.OrdinalIgnoreCase),
                    openFirst ? OpenPriority(result.TargetWindow, currentWs) : 0, boost, lead));
            KeepSourceOrder(keyed);
            string? topId = null;

            string? alternativeId = null;
            var ranked = pinned;
            if (scope != SearchScope.All)
            {
                keyed.Sort(Ranked.Compare);
                if (keyed.Count > 1 && Held(keyed, keyed[0], hold) is { } kept)
                {
                    keyed.Remove(kept);
                    keyed.Insert(0, kept);
                }
                if (keyed.Count > 0) topId = keyed[0].Result.Item.Id;
                ranked.AddRange(keyed.Take(MaxListed).Select(entry => entry.Result.Item));
            }
            else if (keyed.Count > 0)
            {
                // Only a few rows of each section show, so each kind keeps just its best (one more than its rows, in case the
                // top hit is among them) and its count, instead of sorting thousands of loose matches for a short query.
                var caps = new Dictionary<ResultKind, int>();
                foreach (var section in Sections.Ordered) caps[section.Kind] = Rows(sizes.For(section.Kind), query.Loose);
                foreach (var provider in all.OfType<IScopedProvider>()) caps[provider.Kind] = Rows(provider.SectionSize, query.Loose);
                // A kind kept out of All still shows the rows its aliases found.
                if (aliasOnly is not null)
                    foreach (var (kind, count) in aliasOnly) caps[kind] = Math.Max(caps.GetValueOrDefault(kind), count);
                var best = new Dictionary<ResultKind, (List<Ranked> Top, int Count)>();
                foreach (var entry in keyed)
                {
                    int keep = caps.GetValueOrDefault(entry.Kind) + 1;
                    if (!best.TryGetValue(entry.Kind, out var group)) group = ([], 0);
                    Ranked.KeepBest(group.Top, entry, keep);
                    best[entry.Kind] = (group.Top, group.Count + 1);
                }

                // The top hit, then the sections without it. With a strong title winner from a browser tab or the desktop (an
                // app or a window), the other family's strong match with the same leading name comes second, under Top matches
                // (Alternative): typing on mustn't bury it under earlier sections or past its section's rows.
                var top = best.Values.Select(group => group.Top[0]).Aggregate((a, b) => Ranked.Compare(a, b) <= 0 ? a : b);
                if (Held(keyed, top, hold) is { } kept) top = kept;
                topId = top.Result.Item.Id;
                var alternative = pinned.Count == 0 && PlainText(query, typed) ? Alternative(keyed, top, hold, caps, query.Text) : null;
                alternativeId = alternative?.Result.Item.Id;
                var sections = SectionRows(null);
                // Already first after the winner: nothing to move.
                if (alternative is { } other && sections.FirstOrDefault(row => !row.IsHeader && row.ScopeLink is null) is { } next
                    && !ReferenceEquals(next, other.Result.Item))
                {
                    ranked.Add(ResultItem.Header("Top matches"));
                    ranked.Add(top.Result.Item);
                    ranked.Add(other.Result.Item);
                    ranked.AddRange(SectionRows(other));
                }
                else
                {
                    ranked.Add(ResultItem.Header("Top hit"));
                    ranked.Add(top.Result.Item);
                    ranked.AddRange(sections);
                }

                // The sections in the user's order (SectionOrder): the built-in ones, and a section per plugin search. A
                // promoted row is left out of its section and takes one of its rows; the totals still count it.
                List<ResultItem> SectionRows(Ranked? promoted)
                {
                    var rows = new List<ResultItem>();
                    List<Ranked> InSection(ResultKind kind, out int count, out int cap)
                    {
                        cap = caps[kind];
                        if (!best.TryGetValue(kind, out var group)) { count = 0; return []; }
                        count = group.Count - (kind == top.Kind ? 1 : 0);
                        if (promoted is { } p && kind == p.Kind) { count--; cap = Math.Max(0, cap - 1); }
                        return group.Top.Where(entry => !ReferenceEquals(entry.Result.Item, top.Result.Item)
                            && !(promoted is { } shown && ReferenceEquals(entry.Result.Item, shown.Result.Item))).ToList();
                    }
                    int Shown(ResultKind kind) => (kind == top.Kind ? 1 : 0) + (promoted is { } p && p.Kind == kind ? 1 : 0);
                    var plugins = new Dictionary<string, IScopedProvider>(StringComparer.Ordinal);
                    var pluginKeys = new List<string>();
                    foreach (var provider in all.OfType<IScopedProvider>())
                        if (plugins.TryAdd(SectionOrder.ForPlugin(provider.Key), provider)) pluginKeys.Add(SectionOrder.ForPlugin(provider.Key));
                    foreach (var key in SectionOrder.Resolve(options.Search.SectionOrder, pluginKeys))
                    {
                        if (plugins.TryGetValue(key, out var provider)) { AddPluginSection(provider); continue; }
                        if (Sections.ForKey(key) is not { Ordered: true } section) continue; // a plugin search that isn't connected
                        var (kind, name, sectionScope) = (section.Kind, section.Title, section.Scope);
                        var inSection = InSection(kind, out int count, out int cap);
                        if (count == 0) continue;
                        var prefix = Scopes.Chip(sectionScope).Prefix;
                        var rowsBefore = rows.Count;
                        rows.Add(ResultItem.Header(name, prefix is { } p ? $"{p} for all" : "Ctrl+Tab for all"));
                        rows.AddRange(inSection.Take(cap).Select(entry => entry.Result.Item));
                        // Files come 12 at a time from GlazeIndex, so their total isn't known here.
                        int total = count + Shown(kind);
                        if (count > cap || kind == ResultKind.File && count >= cap)
                            rows.Add(ShowAll(kind == ResultKind.File ? "Show more files and folders" : $"Show all {total} {name.ToLowerInvariant()}", sectionScope));
                        if (rows.Count == rowsBefore + 1) rows.RemoveAt(rowsBefore); // only its header: everything is promoted
                    }
                    return rows;

                    void AddPluginSection(IScopedProvider provider)
                    {
                        var kind = provider.Kind;
                        var inSection = InSection(kind, out int count, out int cap);
                        if (count == 0 || cap == 0) return;
                        var info = provider.ScopeInfo;
                        rows.Add(ResultItem.Header(provider.SectionTitle, info.Prefix is { } p ? $"{p} for all" : "Ctrl+Tab for all"));
                        rows.AddRange(inSection.Take(cap).Select(entry => entry.Result.Item));
                        int total = count + Shown(kind);
                        if (provider.HasMore) rows.Add(ShowAll($"Show more in {provider.SectionTitle}", info.Scope));
                        else if (count > cap) rows.Add(ShowAll($"Show all {total} in {provider.SectionTitle}", info.Scope));
                    }
                }
            }
            return (ranked, topId, alternativeId);
        }
    }

    /// <summary>Records the search for the pick log and <see cref="TopHold"/>, and lets each row explain its place.</summary>
    private List<ResultItem> Finish(List<ResultItem> rows, string? topId, int candidates, string text, bool learn)
    {
        LastTopId = topId;
        LastCandidates = candidates;
        foreach (var item in rows)
            if (!item.NoHistory && !item.IsHeader && item.UsageKey.Length > 0 && !(item.Kind is { } kind && Ranking.IsPrivate(kind)))
                item.Explain = () => item.WithRankNote(usage.Explain(item.ItemKey, item.GroupKey, text, learn));
        return rows;
    }

    /// <summary>
    /// Rows a source sorted on purpose (<see cref="ProviderResult.SortedAt"/>: GlazeIndex by size or date) keep that order:
    /// those of one kind all take the best of their ranking keys (tier, title start, open window, score) and differ only by
    /// their place, without usage. So among themselves they stay in the source's order, the group sits where its best row
    /// would, and the comparator stays one consistent order. Explicit ordering takes precedence over usage, pins and latches.
    /// </summary>
    private static void KeepSourceOrder(List<Ranked> keyed)
    {
        Dictionary<ResultKind, (MatchQuality Quality, double Score, bool Starts, int Open)>? best = null;
        foreach (var entry in keyed)
        {
            if (entry.Result.SortedAt is null || entry.Lead != 0) continue;
            best ??= [];
            var quality = entry.Result.Match.Quality;
            best[entry.Kind] = best.TryGetValue(entry.Kind, out var b)
                ? (quality > b.Quality ? quality : b.Quality, Math.Max(b.Score, entry.Score), b.Starts || entry.StartsWithQuery, Math.Max(b.Open, entry.Open))
                : (quality, entry.Score, entry.StartsWithQuery, entry.Open);
        }
        if (best is null) return;
        for (int i = 0; i < keyed.Count; i++)
        {
            var entry = keyed[i];
            if (entry.Result.SortedAt is not { } at || entry.Lead != 0) continue;
            var group = best[entry.Kind];
            keyed[i] = entry with
            {
                Result = entry.Result with { Match = entry.Result.Match with { Quality = group.Quality } },
                Score = group.Score - at * 1e-6,
                StartsWithQuery = group.Starts,
                Open = group.Open,
                Usage = 0,
            };
        }
    }

    /// <summary>Plain typed words, at least two letters: not loose, no <c>@N</c>, no file filters, not a path.</summary>
    private static bool PlainText(Query query, string typed) =>
        query.Text.Length >= 2 && !query.Loose && query.WorkspaceToken is null && !FileQuery.HasFilter(query.Text)
        && !TypedPath.LooksLikePath(typed);

    /// <summary>Destination families for <see cref="Alternative"/>: a browser tab, or the desktop (an app or its window).</summary>
    private static int FamilyOf(ResultKind kind) => kind switch
    {
        ResultKind.Tab => 1,
        ResultKind.App or ResultKind.Window => 2,
        _ => 0,
    };

    /// <summary>A match on the row's own title of at least <paramref name="floor"/>, not through its subtitle or an alias.</summary>
    private static bool TitleMatch(Ranked entry, MatchQuality floor) =>
        entry.Result.Match.Quality >= floor && entry.Result.Match.Found && entry.Result.Item.SubtitleMatchStart is null
        && entry.Result.Item.MatchedAlias is null && !entry.Result.Item.IsHeader;

    /// <summary>The title word (letters and digits) the query's first word starts, and how many words come before it:
    /// ("Copilot", 1) for "cop" in "GitHub Copilot". Null when no word of the title starts with it.</summary>
    internal static (string Word, int Index)? MatchedWord(string title, string query)
    {
        var first = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is null) return null;
        var t = title.AsSpan();
        int words = 0;
        for (int i = 0; i < t.Length; i++)
        {
            if (!char.IsLetterOrDigit(t[i])) continue;
            if (i == 0 || !char.IsLetterOrDigit(t[i - 1])) words++;
            if (!Fuzzy.IsWordStart(t, i) || !t[i..].StartsWith(first, StringComparison.OrdinalIgnoreCase)) continue;
            int end = i;
            while (end < t.Length && char.IsLetterOrDigit(t[end])) end++;
            return (title[i..end], words - 1);
        }
        // A looser match ("coilot", "pilot"): the word holding every matched letter, when they're all in one word.
        if (Fuzzy.FindPositions(query, title) is not { Length: > 0 } at) return null;
        int start = at[0], stop = at[0];
        while (start > 0 && char.IsLetterOrDigit(t[start - 1])) start--;
        while (stop < t.Length && char.IsLetterOrDigit(t[stop])) stop++;
        if (at[^1] >= stop || !char.IsLetterOrDigit(t[at[0]])) return null;
        int index = 0;
        for (int i = 0; i < start; i++)
            if (char.IsLetterOrDigit(t[i]) && (i == 0 || !char.IsLetterOrDigit(t[i - 1]))) index++;
        return (title[start..stop], index);
    }

    /// <summary>A desktop row that's running: a window, or an app with an open window.</summary>
    private static bool Running(Ranked entry) => entry.Result.TargetWindow is not null || entry.Result.Item.Running;

    /// <summary>
    /// The other strong match to show second under Top matches, or null. When the winner is a browser tab or a desktop
    /// app or window matched by its own title at a word start, a row of the other family qualifies when its own title
    /// matches the same way and the query starts the same whole word in both ("Copilot" in "Copilot" and "GitHub
    /// Copilot", not "Copy"); never a window of the tab's own browser (or a tab of the winning browser window), and never
    /// from a section kept out of All. Among those: the winner just displaced (the hold's previous top), then the one
    /// shown second before (both only while typing on); then a running window or an app with an open window before one
    /// that isn't running, the word nearer the start of the title, and the usual order. No score changes, nothing stored:
    /// it's worked out from this search's rows each time.
    /// </summary>
    private static Ranked? Alternative(List<Ranked> keyed, Ranked top, TopHold hold, Dictionary<ResultKind, int> caps, string text)
    {
        int family = FamilyOf(top.Kind);
        // A strong winner (the query starts a word) needs a counterpart as strong; a looser one ("coilot") one at least as good.
        var floor = top.Result.Match.Quality < MatchQuality.Words ? top.Result.Match.Quality : MatchQuality.Words;
        if (family == 0 || !TitleMatch(top, floor) || MatchedWord(top.Result.Item.Title, text) is not { } lead) return null;
        var host = top.Result.TargetWindow;
        Ranked? best = null, displaced = null, previous = null;
        (bool Running, int Index) bestKey = default;
        foreach (var entry in keyed)
        {
            int other = FamilyOf(entry.Kind);
            if (other == 0 || other == family || caps.GetValueOrDefault(entry.Kind) == 0 || !TitleMatch(entry, floor)) continue;
            // A result the user ranked lower isn't brought back up beside the winner.
            if (entry.Result.Item.RankSteps < 0) continue;
            if (MatchedWord(entry.Result.Item.Title, text) is not { } word
                || !string.Equals(word.Word, lead.Word, StringComparison.OrdinalIgnoreCase)) continue;
            // A tab and its browser's windows are one place, not two.
            if (host is not null && entry.Result.TargetWindow is { } window
                && (window.Handle == host.Handle || string.Equals(window.ProcessName, host.ProcessName, StringComparison.OrdinalIgnoreCase)))
                continue;
            var item = entry.Result.Item;
            if (item.Is(hold.Id)) displaced = entry;
            else if (item.Is(hold.Alternative)) previous = entry;
            var key = (Running(entry), word.Index);
            if (best is null || Better(key, entry, bestKey, best.Value))
            {
                best = entry;
                bestKey = key;
            }
        }
        return displaced ?? previous ?? best;

        // Running first, then the word nearer the title's start, then the usual order.
        static bool Better((bool Running, int Index) a, Ranked entry, (bool Running, int Index) b, Ranked current) =>
            a.Running != b.Running ? a.Running : a.Index != b.Index ? a.Index < b.Index : Ranked.Compare(entry, current) < 0;
    }
    /// <summary>
    /// Combines duplicate destinations in All (roadmap W5, <c>search.combineDuplicates</c>): an open tab or editor tab and
    /// exactly one other row for the same page or file (a favorite, a file result) become one row, the open one, which
    /// takes the better match and score of the two and the other's actions after its own (<see cref="Destinations"/>).
    /// The other row's id stays reachable (<see cref="ResultItem.AlsoIds"/>), so a selection or held top on it stays put.
    /// One dictionary pass over this search's rows; nothing is stored.
    /// </summary>
    internal static void CombineDuplicates(List<(ProviderResult Result, double Score, ResultKind Kind, double Usage, int Lead)> results, bool decorate = true)
    {
        var items = new List<ResultItem>(results.Count);
        foreach (var entry in results) items.Add(entry.Result.Item);
        var pairs = Destinations.Pairs(items);
        if (pairs.Count == 0) return;
        var gone = new bool[results.Count];
        bool any = false;
        foreach (var (open, other) in pairs)
        {
            var (a, b) = (results[open], results[other]);
            if (a.Result.Pinned || b.Result.Pinned || a.Result.Item.NoHistory || b.Result.Item.NoHistory ||
                a.Result.SortedAt is not null || b.Result.SortedAt is not null ||
                a.Result.Item.RankSteps != b.Result.Item.RankSteps) continue;
            var item = a.Result.Item;
            var extra = b.Result.Item;
            if (decorate)
            {
                item.CombinedWith = extra;
                item.AlsoIds = [extra.Id];
                if (extra.DestinationSource == "favorite" && !item.Badge.StartsWith('★')) item.Badge = "★ " + item.Badge;
            }
            var match = b.Result.Match.CompareTo(a.Result.Match) > 0 ? b.Result.Match : a.Result.Match;
            results[open] = a with
            {
                Result = a.Result with { Match = match },
                Score = Math.Max(a.Score, b.Score),
                Usage = Math.Max(a.Usage, b.Usage),
                Lead = Math.Max(a.Lead, b.Lead),
            };
            gone[other] = any = true;
        }
        if (!any) return;
        // One pass that keeps the order (RemoveAt per row was quadratic on a one-letter query's thousands of rows).
        int kept = 0;
        for (int i = 0; i < results.Count; i++)
            if (!gone[i]) results[kept++] = results[i];
        results.RemoveRange(kept, results.Count - kept);
    }

    /// <summary>The previous top result when <paramref name="hold"/> keeps it first over <paramref name="challenger"/>
    /// (<see cref="TopHold.Keeps"/>); null to let the challenger lead.</summary>
    private static Ranked? Held(List<Ranked> keyed, Ranked challenger, TopHold hold)
    {
        if (hold.Id is not { } id || challenger.Result.Item.Is(id) || challenger.Result.SortedAt is not null) return null;
        foreach (var entry in keyed)
        {
            if (!entry.Result.Item.Is(id)) continue;
            bool sameGroup = Ranked.CompareGroup(entry, challenger) == 0;
            return TopHold.Keeps(hold.Hard, entry.Lead, challenger.Lead, sameGroup, entry.Score, challenger.Score) ? entry : null;
        }
        return null;
    }

    /// <summary>A result with its ranking keys worked out once. <paramref name="Usage"/> is its usage boost (also in
    /// <paramref name="Score"/>), <paramref name="Lead"/> 2 when pinned for the query, 1 when latched.</summary>
    private readonly record struct Ranked(ProviderResult Result, double Score, ResultKind Kind, bool StartsWithQuery, int Open,
        double Usage = 0, int Lead = 0)
    {
        /// <summary>Best first: pinned or latched, tier, title before subtitle, title starting with the query, open
        /// windows, score, usage, title, id.</summary>
        public static int Compare(Ranked a, Ranked b)
        {
            int c = CompareGroup(a, b);
            if (c != 0) return c;
            c = b.Score.CompareTo(a.Score);
            if (c != 0) return c;
            c = b.Usage.CompareTo(a.Usage);
            if (c != 0) return c;
            c = StringComparer.OrdinalIgnoreCase.Compare(a.Result.Item.Title, b.Result.Item.Title);
            return c != 0 ? c : StringComparer.Ordinal.Compare(a.Result.Item.Id, b.Result.Item.Id);
        }

        /// <summary>The keys that come before the score: 0 when only the score (and below) tells them apart. A file in a
        /// dependency or build folder (<see cref="ResultItem.RankedLowerIn"/>) comes after everything else of its lead. The
        /// user's ranking adjustment (<see cref="ResultItem.RankSteps"/>, <see cref="RankAdjustments"/>) moves the match level
        /// by its steps and, on an equal level, the one moved higher comes first; always first / last go before the level.</summary>
        public static int CompareGroup(Ranked a, Ranked b)
        {
            int c = b.Lead.CompareTo(a.Lead);
            if (c != 0) return c;
            int sa = a.Result.Item.RankSteps, sb = b.Result.Item.RankSteps;
            if (sa != 0 || sb != 0)
            {
                c = Edge(sb).CompareTo(Edge(sa));
                if (c != 0) return c;
            }
            c = (a.Result.Item.RankedLowerIn is not null).CompareTo(b.Result.Item.RankedLowerIn is not null);
            if (c != 0) return c;
            if (sa != 0 || sb != 0)
            {
                c = Level(b.Result.Match.Quality, sb).CompareTo(Level(a.Result.Match.Quality, sa));
                if (c != 0) return c;
                c = Inner(sb).CompareTo(Inner(sa));
                if (c != 0) return c;
            }
            c = b.Result.Match.Quality.CompareTo(a.Result.Match.Quality);
            if (c != 0) return c;
            c = (a.Result.Item.SubtitleMatchStart is not null).CompareTo(b.Result.Item.SubtitleMatchStart is not null);
            if (c != 0) return c;
            c = b.StartsWithQuery.CompareTo(a.StartsWithQuery);
            if (c != 0) return c;
            return b.Open.CompareTo(a.Open);
        }

        private static int Edge(int steps) => RankAdjustments.IsFirst(steps) ? 1 : RankAdjustments.IsLast(steps) ? -1 : 0;
        private static int Inner(int steps) => Edge(steps) != 0 ? 0 : steps;
        private static int Level(MatchQuality quality, int steps) => (int)quality + Inner(steps);

        /// <summary>Keeps the <paramref name="limit"/> best in <paramref name="top"/>, best first.</summary>
        public static void KeepBest(List<Ranked> top, Ranked entry, int limit)
        {
            if (top.Count == limit && Compare(entry, top[^1]) >= 0) return;
            int at = top.Count;
            while (at > 0 && Compare(entry, top[at - 1]) < 0) at--;
            top.Insert(at, entry);
            if (top.Count > limit) top.RemoveAt(limit);
        }
    }

    /// <summary>At most this many weak results still offer the loose search (<see cref="SuggestsLoose"/>).</summary>
    public const int LooseSuggestionMaxResults = 2;

    /// <summary>The "How to…" row for this search (<see cref="FeatureOffers"/>), or null: none when the text isn't a plain
    /// question, when an ordinary result matches it well (every word in order, or pinned or latched for the text), or when the
    /// matcher isn't clear. Built-in features only: plugin text is never read for it.</summary>
    private static ResultItem? Offer(Query query, string typed, SearchScope scope, bool aliasHit, List<Ranked> found)
    {
        if (!FeatureOffers.Eligible(query, typed, scope, aliasHit)) return null;
        foreach (var entry in found)
            if (entry.Lead > 0 || entry.Result.Match.Quality >= MatchQuality.Words) return null;
        var matches = FeatureMatcher.For(FeatureCatalog.BuiltIn).Match(typed, typos: true);
        return FeatureOffers.Pick(matches) is { } top ? FeatureOffers.Row(top, matches.Text) : null;
    }

    /// <summary>The scope and query can offer the loose search at all ("Try *…" and the footer's "* any order"): not in
    /// Files, and not for a query with file filters (<see cref="FileQuery.HasFilter"/>).</summary>
    public static bool OffersLoose(Query query, SearchScope scope) =>
        !query.Loose && scope != SearchScope.Files && !FileQuery.HasFilter(query.Text);

    /// <summary>Offer "Try *…" (when some provider was searched at all) for a query of two or more words that isn't loose already and found nothing, or at most
    /// <see cref="LooseSuggestionMaxResults"/> results that are all weak: below <see cref="MatchQuality.Words"/> (no word of
    /// the query at a word start in the typed order).</summary>
    private static bool SuggestsLoose(Query query, SearchTerms terms, List<Ranked> found)
    {
        if (query.Loose || !terms.MultiWord || found.Count > LooseSuggestionMaxResults) return false;
        foreach (var entry in found)
            if (entry.Result.Match.Quality >= MatchQuality.Words) return false;
        return true;
    }

    private static ResultItem LooseSuggestionRow(string text)
    {
        const string lead = "Try ";
        return new ResultItem
        {
            Id = "suggest:loose",
            Title = $"{lead}{Query.LoosePrefix}{text} for a looser search",
            Subtitle = "Any word order, looser matching",
            Glyph = "", // search
            UsageKey = "",
            LooseSuggestion = true,
            FixedTitleMatches = [lead.Length],
            Actions = _ => [],
        };
    }

    /// <summary>Rows a section shows in All: a loose query (<c>*</c>) shows <see cref="LooseExtraRows"/> more; a section of
    /// size 0 stays out.</summary>
    public static int Rows(int size, bool loose) => size > 0 && loose ? size + LooseExtraRows : size;

    public const int LooseExtraRows = 2;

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
    internal void Remember(WmWindow w, string? exePath, params string[] moreIds)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { w.ProcessName.ToLowerInvariant() };
        ids.UnionWith(moreIds);
        lock (_cache) _cache[w.Handle] = (ids, exePath);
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
