namespace GlazeLauncher;

/// <summary>
/// The "Ranking ›" submenu every learnable result gets in Ctrl+K (<see cref="SearchEngine.ActionsFor"/>): why it's where it
/// is, Pin first for / Unpin for the typed text, Forget for the typed text, and Forget usage. Each keeps the launcher open
/// and searches the same text again, so the new order shows at once.
/// </summary>
internal static class RankingActions
{
    public const string Title = "Ranking";

    public static ResultAction? Menu(UsageStore usage, ResultItem item, string? rawQuery, bool learn)
    {
        if (item.NoHistory || item.IsHeader || item.UsageKey.Length == 0 || item.ScopeLink is not null || item.IsHint) return null;
        var kind = item.Kind ?? Ranking.KindOf(item.UsageKey);
        if (Ranking.IsPrivate(kind)) return null;
        var text = Query.Parse(rawQuery ?? "").Text.Trim().ToLowerInvariant();
        var key = item.ItemKey;
        var why = item.WithRankNote(usage.Explain(key, item.GroupKey, text, learn));
        var then = rawQuery ?? "";
        return new ResultAction(Title, "\uE8CB", null, Children: () => Children(usage, item, kind, text, key, why, then),
            Flags: ActionFlags.NoShortcuts, Detail: why, Id: "ranking.menu");
    }

    private static IReadOnlyList<ResultAction> Children(UsageStore usage, ResultItem item, ResultKind kind, string text, string key,
        string? why, string then)
    {
        const ActionFlags keep = ActionFlags.KeepOpen | ActionFlags.NoUsage;
        var list = new List<ResultAction>
        {
            new(why ?? "Not learned yet: picking it teaches the launcher", "\uE946", null, Flags: ActionFlags.Disabled),
        };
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

    private static Func<Task> Do(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };
}
