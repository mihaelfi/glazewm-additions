namespace GlazeLauncher;

/// <summary>
/// Recent searches as results (the <c>;</c> scope, the "Recent searches" chip): what was typed before a result was opened,
/// newest first (<see cref="SearchHistory"/>). Typing matches the search's text, or the title of the result it opened. A
/// "Recent searches" section in All and on the home screen only when their sizes are above 0
/// (<c>search.sectionSizes.recentSearches</c>, <c>home.recentSearches</c>). Enter puts the search back in the box, in its
/// scope; Ctrl+Enter also opens the result it led to; Ctrl+Delete forgets it. Nothing here is ever recorded in the usage
/// store: every action is NoUsage.
/// </summary>
/// <param name="scopes">The scope a stored token names (<see cref="SearchEngine.ScopeFor"/>); null when it's gone.</param>
/// <param name="copy">Puts text on the clipboard.</param>
internal sealed class RecentSearchProvider(SearchHistory history, Func<string, ScopeInfo?> scopes, Action<string> copy,
    Func<DateTime>? now = null) : ISearchProvider
{
    public const string Section = "Recent searches";
    /// <summary>Segoe's History icon (a clock with an arrow).</summary>
    public const string HistoryGlyph = "\uE81C";
    internal const string IdPrefix = "search:";

    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);

    public int Priority => 0;
    public ResultKind Kind => ResultKind.RecentSearch;
    public string SettingKey => ProviderSwitches.RecentSearchesKey;

    /// <summary>Whether a pick made in <paramref name="scope"/> of a result of <paramref name="kind"/> is remembered: not in
    /// the scopes the user chose to keep private (Clipboard, Env), not a pick from this scope itself, nor a private kind
    /// found through an alias in All (<see cref="Ranking.IsPrivate(ResultKind)"/>).</summary>
    public static bool Records(SearchScope scope, ResultKind? kind) =>
        scope is not (SearchScope.Clipboard or SearchScope.Env or SearchScope.RecentSearches)
        && !(kind is { } k && Ranking.IsPrivate(k));

    /// <summary>Records the search a pick was made from (<see cref="Actions.Committed"/>), when it should be: recent
    /// searches on, not the Private launcher view, typed text (not the home screen or a bare <c>@N</c>), and
    /// <see cref="Records"/>. Returns the entry, or null when nothing was recorded.</summary>
    public static RecentSearch? Remember(SearchHistory history, ResultItem item, PickContext? where, bool on, bool privateView,
        Func<SearchScope, string> token)
    {
        if (!on || privateView || where is not { Box: { } box } pick || pick.Query.Trim().Length == 0) return null;
        if (!Records(pick.Scope, item.Kind) || item.NoHistory || item.Id == RecentSearchCommandProvider.UsageKey) return null;
        return history.Record(box, token(pick.Scope), item.Id, item.AliasTitle ?? item.Title);
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var entries = history.Entries;
        var now = _now();
        if (context.IsHome)
        {
            // Newest first (the engine orders a listing and a home section by HomeRank).
            for (int i = 0; i < entries.Count; i++)
                yield return new ProviderResult(Item(entries[i], now, null), default, HomeSection: Section, HomeRank: entries.Count - i);
            yield break;
        }
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var match = context.Match(entry.Text);
            int? subtitleStart = null;
            if (!match.Found || context.Hides(match))
            {
                // The result it opened: "notepad" finds the search "np" that opened Notepad.
                if (entry.ResultTitle is not { Length: > 0 } opened) continue;
                var hit = context.MatchSubtitle(opened);
                if (!hit.Found || context.Hides(hit, bySubtitle: true)) continue;
                match = hit with { Score = hit.Score - 60 };
                subtitleStart = ScopeName(entry).Length + 3;
            }
            // Newer searches win a tie.
            match = match with { Score = match.Score + Math.Max(0, 40 - i) };
            yield return new ProviderResult(Item(entry, now, subtitleStart), match);
        }
    }

    private string ScopeName(RecentSearch entry) => scopes(entry.Scope)?.Name ?? "All";

    /// <summary>"Files · report.docx · 3× · 5 min ago": the scope, the result it opened last, how often, when.</summary>
    internal string Describe(RecentSearch entry, DateTime now)
    {
        var parts = new List<string>(4) { ScopeName(entry) };
        if (entry.ResultTitle is { Length: > 0 } opened) parts.Add(opened);
        if (entry.Count > 1) parts.Add($"{entry.Count}×");
        parts.Add(ClipboardSearchProvider.Age(now - entry.Last));
        return string.Join(" · ", parts);
    }

    private ResultItem Item(RecentSearch entry, DateTime now, int? subtitleStart) => new()
    {
        Id = IdPrefix + entry.Id,
        Title = entry.Text,
        Subtitle = Describe(entry, now),
        SubtitleMatchStart = subtitleStart,
        Glyph = HistoryGlyph,
        // Never recorded: every action is NoUsage, and the key isn't a usage key of anything.
        UsageKey = IdPrefix + entry.Id,
        NoHistory = true,
        Actions = context => ActionsFor(entry, context),
    };

    internal IReadOnlyList<ResultAction> ActionsFor(RecentSearch entry, ActionContext context)
    {
        var scope = scopes(entry.Scope)?.Scope ?? SearchScope.All;
        const ActionFlags Stay = ActionFlags.KeepOpen | ActionFlags.NoUsage;
        var list = new List<ResultAction>(5)
        {
            new("Search again", Glyphs.Search, () => Task.CompletedTask, Flags: Stay, ThenQuery: entry.Text, Glance: "Search again",
                Id: "recentSearch.again") { ThenScope = scope },
        };
        if (entry.ResultId is { Length: > 0 } id)
            list.Add(new ResultAction($"Open {entry.ResultTitle ?? "the result"} again", Glyphs.Open, () => Task.CompletedTask,
                Shortcut: Chords.Alternate, Flags: Stay, ThenQuery: entry.Text, Detail: "if the search still finds it",
                Glance: "Open again", Id: "recentSearch.open") { ThenScope = scope, ThenOpen = id });
        list.Add(new ResultAction("Copy search text", Glyphs.Copy, () => { copy(entry.Text); return Task.CompletedTask; },
            Detail: entry.Text, Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus, Id: "recentSearch.copy"));
        list.Add(new ResultAction("Remove from recent searches", Glyphs.Remove, () => { history.Delete(entry.Id); return Task.CompletedTask; },
            AlsoShortcut: Chords.Remove, Flags: Stay, ThenQuery: context.Query ?? "", Id: "recentSearch.remove"));
        list.Add(RecentSearchCommandProvider.ClearAction(history, recordUsage: false) with { ThenQuery = "" });
        return list;
    }
}

/// <summary>"Clear recent searches" as a command (<c>&gt;</c> and All's Commands section), on the recent searches switch.
/// A second Enter clears.</summary>
internal sealed class RecentSearchCommandProvider(SearchHistory history) : ISearchProvider, IAliasTargets
{
    public const string UsageKey = "cmd:recent-searches:clear";
    public const string Title = "Clear recent searches";
    private const string ClearGlyph = "\uE894";
    private static readonly string[] Keywords = ["search history", "forget searches", "delete search history"];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.RecentSearchesKey;

    public string? DescribeAlias(string key) => key == UsageKey ? Title : null;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        var match = context.WithAlias(UsageKey, context.Match(Title), out var alias);
        string? keyword = null;
        if (!context.IsHome && alias is null)
        {
            foreach (var word in Keywords)
            {
                var hit = context.Match(word);
                hit = hit with { Score = hit.Score - 30 };
                if (hit.CompareTo(match) > 0) { match = hit; keyword = word; }
            }
        }
        if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(UsageKey) : !match.Found) yield break;
        if (!context.IsHome && context.Hides(match)) yield break;
        int count = history.Entries.Count;
        const string source = RecentSearchProvider.Section;
        yield return new ProviderResult(new ResultItem
        {
            Id = UsageKey,
            Title = Title,
            Subtitle = keyword is not null ? $"{source} · {keyword}" : $"{source} · {(count == 0 ? "empty" : count == 1 ? "1 search" : $"{count:N0} searches")}",
            SubtitleMatchStart = keyword is not null ? source.Length + 3 : null,
            Glyph = ClearGlyph,
            UsageKey = UsageKey,
            MatchedAlias = alias,
            AliasKey = UsageKey,
            Actions = _ => [ClearAction(history, recordUsage: true)],
        }, match);
    }

    /// <summary>Clears after a second Enter; inert when there's nothing to clear.</summary>
    internal static ResultAction ClearAction(SearchHistory history, bool recordUsage) =>
        history.Entries.Count == 0
            ? new ResultAction("There are no recent searches", ClearGlyph, null, Flags: ActionFlags.Disabled)
            : new ResultAction(Title, ClearGlyph, () => { history.Clear(); return Task.CompletedTask; },
                Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.KeepOpen | (recordUsage ? ActionFlags.None : ActionFlags.NoUsage),
                ConfirmTitle: ConfirmText.Again("clear every recent search"), Detail: history.Entries.Count == 1 ? "1 search" : $"{history.Entries.Count:N0} searches",
                Id: "recentSearch.clear");
}
