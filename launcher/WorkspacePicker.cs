namespace GlazeLauncher;

/// <summary>Use the actual workspace submenu so the destination, monitor order and Shift variant agree with Ctrl+K.</summary>
internal static class WorkspacePicker
{
    internal static ResultAction? MoveMenu(IReadOnlyList<ResultAction> actions) =>
        actions.FirstOrDefault(a => a.MoveSource is not null && a.Children is not null && !a.IsInert);

    internal static ResultAction Unavailable(string reason) =>
        new("Move to a free workspace", Glyphs.Move, null, Id: "window.free", Flags: ActionFlags.Disabled, Detail: reason);

    // A token at a word boundary only. Keep email addresses, numeric targets and completed @free searches intact.
    internal static bool TrySuffix(string raw, out string subject, out string filter)
    {
        subject = filter = "";
        int index = raw.LastIndexOf('@');
        if (index < 0 || index > 0 && !char.IsWhiteSpace(raw[index - 1])) return false;
        var suffix = raw[(index + 1)..];
        if (suffix.Length >= 4 || !"free".StartsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
        subject = raw[..index].TrimEnd();
        filter = suffix;
        return true;
    }

    internal static IReadOnlyList<ResultAction>? FilterActions(Actions actions, WmSnapshot wm,
        IReadOnlyList<ResultAction> rows, bool front, string filter)
    {
        bool at = filter.StartsWith('@');
        if (!at && !(front && filter.Length is 1 or 2 && filter.All(char.IsAsciiDigit))) return null;
        var menu = rows.FirstOrDefault(a => a.Id == "app.openOn") ?? MoveMenu(rows);
        if (!front && menu is null) return null;
        var free = menu?.Id == "app.openOn" ? rows.FirstOrDefault(a => a.Id == "app.free")
            : menu is null ? null : actions.MoveOnFree(wm, menu);
        return Choices(actions, wm, menu, free, at ? filter[1..] : filter);
    }

    internal static IReadOnlyList<ResultAction> Choices(Actions actions, WmSnapshot wm, ResultAction? menu,
        ResultAction? free, string filter)
    {
        if (!actions.IsConnected) return [Unavailable("GlazeWM is offline")];
        if (menu is null && free is null) return [Unavailable("This window cannot be moved")];
        if (filter.Length > 0 && "free".StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            return free is null ? [] : [free];
        var slots = menu?.Children?.Invoke() ?? [];
        if (filter.Length == 0) return free is null ? slots : [free, .. slots];
        if (filter.Length > 2 || !filter.All(char.IsAsciiDigit)) return [];
        string? target = wm.ResolveWorkspace(filter);
        return slots.Where(a => a.UsageWorkspace == target).ToList();
    }

    internal static List<ResultItem> Rows(Actions actions, WmSnapshot wm, ResultItem? owner, string filter)
    {
        ResultAction? menu, free;
        if (owner is null)
        {
            menu = new("Go to workspace", Glyphs.Move, null, Children: () => ActionKits.WorkspaceSlots(wm,
                "Go to workspace", wm.FocusedWorkspace?.Name, (slot, _) => actions.GoToWorkspace(slot), allowStay: false));
            free = actions.GoToFree(wm);
        }
        else
        {
            var own = owner.Actions(new(wm, null));
            menu = own.FirstOrDefault(a => a.Id == "app.openOn") ?? MoveMenu(own);
            free = menu?.Id == "app.openOn" ? own.FirstOrDefault(a => a.Id == "app.free")
                : menu is null ? null : actions.MoveOnFree(wm, menu);
        }
        string subject = owner is null ? "Switch workspace" : menu?.Id == "tab.moveTo" ? $"Move whole window · {owner.Title}" : owner.Title;
        return Choices(actions, wm, menu, free, filter).Select(action =>
        {
            var choice = action with { Shortcut = null, CreditTo = owner,
                Shifted = action.Shifted is { } stay ? stay with { CreditTo = owner } : null };
            return new ResultItem
            {
                Id = $"destination:{owner?.Id}:{action.Id}:{action.UsageWorkspace}", WorkspaceChoice = true,
                WorkspaceOwnerId = owner?.Id, Title = action.Title, Subtitle = $"{subject} · {action.Detail}", Glyph = action.Glyph,
                Badge = action == free ? "@free" : "@" + action.UsageWorkspace,
                UsageKey = owner?.UsageKey ?? "ws:" + action.UsageWorkspace, NoHistory = owner?.NoHistory ?? true,
                Actions = _ => [choice],
            };
        }).ToList();
    }
}
