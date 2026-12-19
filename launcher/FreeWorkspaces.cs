namespace GlazeLauncher;

/// <summary>Choose the next unused slot on the invoking monitor. GlazeWM omits inactive slots from its tree.</summary>
internal static class FreeWorkspaces
{
    internal static bool Available(WmSnapshot wm, string name) =>
        !wm.Workspaces.Any(w => w.Name == name && (w.IsDisplayed || w.HasFocus)) &&
        !wm.Windows.Any(w => w.WorkspaceName == name);

    internal static string? Next(WmSnapshot wm, Func<string, bool>? reserved = null)
    {
        var monitor = wm.TargetMonitor ?? wm.FocusedMonitor;
        if (monitor is null) return null;
        int index = WorkspaceGroups.IndexOf(wm, monitor);
        int group = WorkspaceGroups.GroupOf(wm, monitor);
        var current = wm.Workspaces.FirstOrDefault(w => w.MonitorIndex == index && (w.IsDisplayed || w.HasFocus));
        if (current is null || !WorkspaceGroups.TryParse(current.Name, out int actual, out int slot) || actual != group)
            return null;
        for (int step = 1; step < 10; step++)
        {
            string name = $"{group}{(slot + step) % 10}";
            if (Available(wm, name) && reserved?.Invoke(name) != true) return name;
        }
        return null;
    }
}

internal sealed partial class Actions
{
    // Caller holds _pending. A slow launch counts as occupying the destination until it arrives or expires.
    private bool Reserved(string name) => _pending.Any(p => p.Workspace == name && p.Deadline >= DateTime.UtcNow);

    internal ResultAction OpenOnFree(AppEntry app, WmSnapshot wm, bool running)
    {
        string title = running ? "Open new window on a free workspace" : "Open on a free workspace";
        return OnFree(wm, title, "app.free", running ? "New window" : "Open",
            (slot, follow) => () => LaunchOn(app, slot, follow, requireFree: true));
    }

    internal ResultAction MoveOnFree(WmSnapshot wm, ResultAction menu)
    {
        string title = menu.Id == "tab.moveTo" ? "Move whole window to a free workspace" : "Move to a free workspace";
        return OnFree(wm, title, "window.free", "Move", (slot, follow) => async () =>
        {
            var row = menu.Children!().First(a => a.UsageWorkspace == slot);
            var choice = follow ? row : row.Shifted!;
            await choice.Run!();
        }, menu.MoveSource);
    }

    internal ResultAction GoToFree(WmSnapshot wm) =>
        OnFree(wm, "Go to a free workspace", "workspace.free", "Go", (slot, _) => () => GoToWorkspace(slot));

    private ResultAction OnFree(WmSnapshot wm, string title, string id, string verb,
        Func<string, bool, Func<Task>> run, WmWindow? source = null)
    {
        string? slot;
        lock (_pending) slot = IsConnected ? FreeWorkspaces.Next(wm, Reserved) : null;
        if (slot is null)
            return new ResultAction(title, Glyphs.Move, null, Flags: ActionFlags.Disabled, Id: id,
                Detail: IsConnected ? "No free workspace on this monitor" : "GlazeWM is offline");

        // Recheck the displayed destination before closing the launcher. Never quietly substitute another slot.
        async Task Validate()
        {
            if (!IsConnected) throw new ActionFailedException("GlazeWM is offline");
            var latest = await _glaze.RefreshAsync();
            if (source is not null && !latest.Windows.Any(w => w.Id == source.Id && w.Handle == source.Handle
                && w.WorkspaceName == source.WorkspaceName))
                throw new ActionFailedException("The window moved or closed. Choose it again.");
            var original = wm.TargetMonitor ?? wm.FocusedMonitor;
            var monitor = latest.Monitors.FirstOrDefault(m => m.X == original?.X && m.Y == original.Y);
            lock (_pending)
            {
                if (monitor is null || !WorkspaceGroups.TryParse(slot, out int group, out _) ||
                    WorkspaceGroups.GroupOf(latest, monitor) != group ||
                    !FreeWorkspaces.Available(latest, slot) || Reserved(slot))
                    throw new ActionFailedException("Workspace changed. Choose a free workspace again.");
            }
        }

        ResultAction Make(bool follow, ResultAction? stay = null) =>
            new(title + (follow ? "" : ActionKits.StayHere), Glyphs.Move, Validate,
                Detail: $"Workspace {slot} on this monitor · @free", Glance: verb is "Move" or "Go" ? $"{verb} to ws {slot}" : $"{verb} on ws {slot}",
                UsageWorkspace: slot, Flags: ActionFlags.WaitForReply, Shifted: stay,
                Then: run(slot, follow), Id: follow ? id : id + ".stay");
        return Make(true, id == "workspace.free" ? null : Make(false));
    }
}
