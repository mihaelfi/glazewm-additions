namespace GlazeLauncher;

/// <summary>
/// The rows of Recent windows that name an exact tab or document (roadmap W4): built from the plugin's live list, so the
/// title is today's and an item the plugin no longer lists gives no row (the caller shows its window instead). Enter
/// asks the plugin to bring the item to the front, waits for its answer, then focuses the remembered window; a closed
/// or refused item says so on the row and is forgotten. Nothing is reopened, and no address or title is kept.
/// </summary>
internal sealed class RecentItemRows(PluginHost host, FocusHistory history)
{
    public const string IdPrefix = "recent-item:";

    /// <summary>The row for <paramref name="entry"/>'s item, or null when its plugin doesn't list it any more.</summary>
    public ResultItem? Row(RecentEntry entry, SearchContext context)
    {
        if (entry.Item is not { } item || Find(item) is not { } row) return null;
        var window = entry.Window;
        var declaration = row.Instance.Declaration;
        var source = declaration.Instance ?? declaration.Name;
        return new ResultItem
        {
            Target = declaration.Searches.Any(s => s.Id == item.Search && s.Scope == "tabs") ? ResultTarget.Tab : ResultTarget.Plugin,
            Id = IdPrefix + item.Key,
            Title = row.Item.Title,
            Subtitle = row.Item.Subtitle.Length > 0 ? row.Item.Subtitle : source,
            Badge = "ws " + context.Wm.LabelFor(window.WorkspaceName),
            BadgeHere = window.WorkspaceName is { } ws && ws == context.Wm.FocusedWorkspace?.Name,
            Glyph = row.Item.Icon?.Glyph ?? Glyphs.Web,
            IconPath = row.Item.Icon?.Path ?? row.Item.Path,
            SourceIconPath = declaration.Icon?.Path,
            NoHistory = true,
            UsageKey = $"{PluginSearchProvider.KeyPrefix}{item.PluginId}:{item.Search}:{item.Item}",
            Preview = PreviewTargets.ForWindow(window),
            Actions = ctx => Actions(item, row, window, ctx),
        };
    }

    private PluginRow? Find(ItemRef item)
    {
        var row = host.Rows(item.PluginId, item.Search).FirstOrDefault(r => r.Instance.Order == item.Instance && r.Item.Id == item.Item);
        return row is null || row.Instance.Rpc.IsClosed || row.Item.Private ? null : row;
    }

    /// <summary>Enter: the plugin's own default action (Switch to tab, Focus tab), then the remembered window; Ctrl+K also
    /// has Switch to its window, for when the item is gone.</summary>
    private IReadOnlyList<ResultAction> Actions(ItemRef item, PluginRow row, WmWindow window, ActionContext ctx)
    {
        var list = new List<ResultAction>(2);
        var type = row.Type;
        var defaultId = type.Default ?? (type.Actions.Count > 0 ? type.Actions[0].Id : null);
        if (type.Actions.FirstOrDefault(a => a.Id == defaultId) is { } action)
            list.Add(new ResultAction(action.Title, action.Glyph, async () =>
                {
                    // Checked again now: the list may have changed since the row was shown.
                    if (Find(item) is not { } live)
                    {
                        history.ForgetItem(item);
                        throw new ActionFailedException("That one was closed");
                    }
                    try { await host.InvokeAsync(live, item.Search, action.Id, shift: false, query: ""); }
                    catch (ActionFailedException)
                    {
                        history.ForgetItem(item);
                        throw;
                    }
                },
                Flags: ActionFlags.WaitForReply | (action.CountsAsUse ? ActionFlags.None : ActionFlags.NoUsage),
                Glance: action.Glance ?? action.Title, Id: "recent.item",
                Then: () => host.Services.Actions is { } actions && history.StillThere(window, ctx.Wm) ? actions.FocusWindow(window) : Task.CompletedTask));
        if (host.Services.Actions is { } a && history.StillThere(window, ctx.Wm))
            list.Add(new ResultAction("Switch to its window", Glyphs.Switch, () => a.FocusWindow(window), Detail: window.Title, Id: "window.focus"));
        return list;
    }
}
