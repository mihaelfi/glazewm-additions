using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>
/// <c>actions.consistent</c> (off by default): the same chord means the same thing on every kind of result, and the Ctrl+K
/// list has one order. Ctrl+↵ opens another one (a new window or tab; a window result keeps Bring to this workspace, since
/// "another" of a window doesn't exist), Ctrl+Shift+↵ is only ever "as administrator", the file location and a shell are
/// Ctrl+Shift+E and Ctrl+Shift+C (<see cref="Chords"/>), and Shift on a shell row no longer means administrator. A plugin's
/// own actions keep the chords it declared.
/// </summary>
internal static class ActionContract
{
    /// <summary>The actions Ctrl+↵ may stay on: each opens another one of the result (or brings a window here).</summary>
    private static readonly HashSet<string> Alternates =
        ["app.newWindow", "folder.newWindow", "favorite.newTab", "window.bringHere"];

    /// <summary>Actions whose Ctrl+↵ is their list's own key, not "another one" (the project checklist's Save checked,
    /// <see cref="LauncherKeys.Checklist"/>; a clipboard image's View large).</summary>
    private static readonly HashSet<string> OwnChords = ["project.saveChecked", "clipboard.viewImage"];

    /// <summary>The Ctrl+K groups, in order. An action without an ID stays with the one before it.</summary>
    internal enum Group { Primary, Alternate, Workspace, WindowState, Elevated, Location, Copy, Organise, Close }

    public static IReadOnlyList<ResultAction> Apply(IReadOnlyList<ResultAction> actions)
    {
        var list = actions.Select(a => Clean(a, depth: 0)).ToList();
        if (!list.Any(a => a.Shortcut == Chords.Alternate || a.AlsoShortcut == Chords.Alternate))
        {
            int other = list.FindIndex(a => a.Id is { } id && Alternates.Contains(id) && !a.IsInert);
            if (other >= 0) list[other] = list[other] with { Shortcut = Chords.Alternate };
            // Folders in Explorer-tab mode: Shift+↵ already opens a new window; Ctrl+↵ does the same, as its own row.
            else if (list.Count > 0 && list[0].Shifted is { Id: "folder.newWindow" } newWindow)
                list.Insert(1, newWindow with { Shortcut = Chords.Alternate, Flags = newWindow.Flags | ActionFlags.NoUsage });
        }
        return Order(list);
    }

    /// <summary>Drops a chord that means something else elsewhere; submenus are cleaned as they open.</summary>
    private static ResultAction Clean(ResultAction action, int depth)
    {
        // A plugin's own action (it waits for the plugin's reply) keeps what the plugin declared.
        if (action.Flags.HasFlag(ActionFlags.WaitForReply)) return action;
        var result = action;
        if (result.Shortcut == Chords.Alternate && (result.Id is null || !(Alternates.Contains(result.Id) || OwnChords.Contains(result.Id))))
            result = result with { Shortcut = null };
        if (result.Shortcut == Chords.Admin && result.Glyph != Glyphs.Admin) result = result with { Shortcut = null };
        if (result.Id == "shell.open") result = result with { Shifted = null };
        if (depth < 2 && result.Children is { } children && !result.Flags.HasFlag(ActionFlags.NoShortcuts))
            result = result with { Children = () => children().Select(c => Clean(c, depth + 1)).ToList() };
        return result;
    }

    /// <summary>The canonical Ctrl+K order: the default first, then <see cref="Group"/> order, list order within a group.</summary>
    internal static IReadOnlyList<ResultAction> Order(IReadOnlyList<ResultAction> actions)
    {
        if (actions.Count < 3) return actions;
        var groups = new Group[actions.Count];
        var last = Group.Primary;
        for (int i = 1; i < actions.Count; i++) groups[i] = last = GroupOf(actions[i]) ?? last;
        return actions.Skip(1).Select((a, i) => (Action: a, Group: groups[i + 1], Index: i))
            .OrderBy(x => x.Group).ThenBy(x => x.Index)
            .Select(x => x.Action).Prepend(actions[0]).ToList();
    }

    internal static Group? GroupOf(ResultAction action)
    {
        if (action.Flags.HasFlag(ActionFlags.Destructive)) return Group.Close;
        if (action.Glyph == Glyphs.Admin) return Group.Elevated;
        if (action.Glyph == Glyphs.Copy) return Group.Copy;
        return action.Id switch
        {
            null => null,
            "app.newWindow" or "folder.newWindow" or "favorite.newTab" or "favorite.newWindow" or "file.openWith"
                or "file.openWithRule" or "explorer.duplicate" or "folder.open" or "file.open" => Group.Alternate,
            "app.openOn" or "app.openOnTarget" or "app.free" or "window.free" or "app.bringHere" or "app.moveTo" or "window.bringHere" or "window.moveTo"
                or "window.moveToTarget" or "window.monitor" or "tab.bringHere" or "tab.moveTo" => Group.Workspace,
            "window.float" or "window.fullscreen" or "window.minimize" or "window.onTop" => Group.WindowState,
            "path.location" or "app.location" or "window.location" or "shell.menu" or "explorer.vsCodeSelected"
                or "explorer.vsCodeFolder" => Group.Location,
            "alias.add" or "alias.menu" or "ranking.menu" or "index.exclude" or "index.include" or "home.pin" or "home.unpin"
                or "recent.remove" => Group.Organise,
            "window.close" or "window.endTask" or "clipboard.delete" => Group.Close,
            _ when action.Id.EndsWith("Admin", StringComparison.Ordinal) => Group.Elevated,
            _ when action.Id.Contains("copy", StringComparison.OrdinalIgnoreCase) => Group.Copy,
            _ => null,
        };
    }
}
