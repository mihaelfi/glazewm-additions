namespace GlazeLauncher;

/// <summary>
/// The "Ranking ›" submenu every learnable result gets in Ctrl+K (<see cref="SearchEngine.ActionsFor"/>): why it's where it
/// is, Pin first for / Unpin for the typed text, Forget for the typed text, and Forget usage. Each keeps the launcher open
/// and searches the same text again, so the new order shows at once.
/// </summary>
internal static class RankingActions
{
    public const string Title = "Ranking";

    public static ResultAction? Menu(UsageStore usage, ResultItem item, string? rawQuery, bool learn, SettingsStore? settings = null)
    {
        if (item.NoHistory || item.IsHeader || item.UsageKey.Length == 0 || item.ScopeLink is not null || item.IsHint) return null;
        var kind = item.Kind ?? Ranking.KindOf(item.UsageKey);
        if (Ranking.IsPrivate(kind)) return null;
        var text = Query.Parse(rawQuery ?? "").Text.Trim().ToLowerInvariant();
        var key = item.ItemKey;
        var why = item.WithRankNote(usage.Explain(key, item.GroupKey, text, learn));
        var then = rawQuery ?? "";
        return new ResultAction(Title, "\uE8CB", null, Children: () => Children(usage, item, kind, text, key, why, then, settings),
            Flags: ActionFlags.NoShortcuts, Detail: why, Id: "ranking.menu");
    }

    private static IReadOnlyList<ResultAction> Children(UsageStore usage, ResultItem item, ResultKind kind, string text, string key,
        string? why, string then, SettingsStore? settings)
    {
        const ActionFlags keep = ActionFlags.KeepOpen | ActionFlags.NoUsage;
        var list = new List<ResultAction>
        {
            new(why ?? "Not learned yet: picking it teaches the launcher", "\uE946", null, Flags: ActionFlags.Disabled),
        };
        list.AddRange(Adjust(settings, item, then));
        if (text.Length > 0 && !item.ExplicitSort)
        {
            var label = text.Length > 48 ? text[..45] + "…" : text;
            list.Add(usage.IsPinned(text, key)
                ? new ResultAction($"Unpin for '{label}'", "\uE77A", Do(() => usage.Unpin(text, key)), Flags: keep, ThenQuery: then)
                : new ResultAction($"Pin first for '{label}'", "\uE718", Do(() => usage.Pin(text, key, kind)), Flags: keep, ThenQuery: then,
                    Detail: "until unpinned"));
            if (usage.HasQueryMemory(text, key))
                list.Add(new ResultAction($"Forget for '{label}'", "\uE74D", Do(() => usage.ForgetForQuery(text, key)), Flags: keep, ThenQuery: then));
        }
        if (usage.HasUsage(key))
            list.Add(new ResultAction("Forget usage", "\uE74D", Do(() => usage.ForgetUsage(key, item.GroupKey)),
                Flags: keep | ActionFlags.Confirm, ThenQuery: then, ConfirmTitle: ConfirmText.Again("forget everything learned about it")));
        return list;
    }

    /// <summary>Rank lower / Rank higher / Always last / Reset rank (<see cref="RankAdjustments"/>): every search, not only
    /// this text. Empty without settings (tests) or for a row that can't be adjusted.</summary>
    internal static IEnumerable<ResultAction> Adjust(SettingsStore? settings, ResultItem item, string then)
    {
        if (settings is null || RankAdjustments.KeyFor(item) is not { } key) yield break;
        const ActionFlags keep = ActionFlags.KeepOpen | ActionFlags.NoUsage;
        int now = settings.Current.Search.RankAdjustments.FirstOrDefault(a => a.Key == key)?.Steps ?? 0;
        var scope = RankAdjustments.Scope(item);
        string Detail(int next) => (RankAdjustments.Describe(next) ?? "as normal") + (scope is null ? "" : " · " + scope) + " · in every search";
        var title = RankAdjustments.LabelFor(item);
        var kind = RankAdjustments.KindName(item);
        Func<Task> To(int steps) => Do(() => settings.Update(s => RankAdjustments.Set(s.Search.RankAdjustments, key, steps, title, kind)));
        if (!RankAdjustments.IsLast(now))
        {
            int lower = RankAdjustments.IsFirst(now) ? RankAdjustments.Max - 1 : now - 1;
            yield return new ResultAction("Rank lower", "\uE74B", To(lower), Flags: keep, ThenQuery: then, Detail: Detail(lower), Id: "ranking.lower");
        }
        if (!RankAdjustments.IsFirst(now))
        {
            int higher = RankAdjustments.IsLast(now) ? -(RankAdjustments.Max - 1) : now + 1;
            yield return new ResultAction("Rank higher", "\uE74A", To(higher), Flags: keep, ThenQuery: then, Detail: Detail(higher), Id: "ranking.higher");
        }
        if (!RankAdjustments.IsLast(now))
            yield return new ResultAction("Always last", "\uE70D", To(-RankAdjustments.Max), Flags: keep, ThenQuery: then,
                Detail: Detail(-RankAdjustments.Max), Id: "ranking.last");
        if (now != 0)
            yield return new ResultAction("Reset rank", "\uE777", To(0), Flags: keep, ThenQuery: then,
                Detail: "now " + RankAdjustments.Describe(now)!.ToLowerInvariant(), Id: "ranking.reset");
    }

    private static Func<Task> Do(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };
}
