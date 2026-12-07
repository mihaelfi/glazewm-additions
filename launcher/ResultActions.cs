using System.Windows.Input;

namespace GlazeLauncher;

[Flags]
internal enum ActionFlags
{
    None = 0,
    /// <summary>Needs a second press in the action list. Never runs from a shortcut on the result list.</summary>
    Confirm = 1,
    /// <summary>Shown in the danger colour (End task).</summary>
    Destructive = 2,
    /// <summary>Doesn't count towards frecency (Close, End task, Open file location).</summary>
    NoUsage = 4,
    /// <summary>Gives focus back to the window that was in front when the launcher opened.</summary>
    RestoreFocus = 8,
    /// <summary>The launcher stays open: afterwards it searches <see cref="ResultAction.ThenQuery"/> if set,
    /// otherwise it rebuilds the action list (e.g. after removing an alias).</summary>
    KeepOpen = 16,
    /// <summary>A row that only informs (e.g. why an alias can't be saved); Enter does nothing.</summary>
    Disabled = 32,
    /// <summary>A submenu whose rows have no shortcuts and cost something to build (Open with ›, which asks Windows):
    /// the footer and the shortcut lookup don't open it.</summary>
    NoShortcuts = 64,
    /// <summary>Runs while the launcher stays open and waits for it (a plugin's reply): on success the launcher closes
    /// (or, with <see cref="KeepOpen"/>, stays) and runs <see cref="ResultAction.Then"/>; an
    /// <see cref="ActionFailedException"/> keeps it open and shows the message on the row.</summary>
    WaitForReply = 128,
}

/// <summary>An action couldn't be done; the message is shown to the user on the result's row.</summary>
internal sealed class ActionFailedException(string message) : Exception(message);

/// <summary>A key with modifiers that runs an action without opening the action list.</summary>
internal readonly record struct KeyChord(Key Key, ModifierKeys Modifiers)
{
    public static readonly KeyChord CtrlEnter = new(Key.Enter, ModifierKeys.Control);
    /// <summary>Run as administrator, as in the Start menu.</summary>
    public static readonly KeyChord CtrlShiftEnter = new(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift);

    public static KeyChord CtrlDigit(int digit) => new(Key.D0 + digit, ModifierKeys.Control);

    /// <summary>Number-pad digits count as the digit keys; Alt is ignored (the launcher never sees it as a chord).</summary>
    public static KeyChord From(Key key, ModifierKeys modifiers)
    {
        if (key is >= Key.NumPad0 and <= Key.NumPad9) key = Key.D0 + (key - Key.NumPad0);
        return new KeyChord(key, modifiers & (ModifierKeys.Control | ModifierKeys.Shift));
    }

    public KeyChord WithoutShift => this with { Modifiers = Modifiers & ~ModifierKeys.Shift };

    /// <summary>The label; the record's generated ToString would print <see cref="WithoutShift"/> forever.</summary>
    public override string ToString() => Label;

    public string Label
    {
        get
        {
            var key = Key switch
            {
                Key.Enter => "↵",
                >= Key.D0 and <= Key.D9 => ((int)(Key - Key.D0)).ToString(),
                _ => Key.ToString(),
            };
            var prefix = (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "");
            return prefix + key;
        }
    }
}

/// <summary>
/// Something a result can do. Providers build these on demand (only for the selected result), so the
/// first one in a result's list is its default (Enter).
/// </summary>
/// <param name="Run">Null when the action only opens <paramref name="Children"/>.</param>
/// <param name="Shortcut">Runs it straight from the result list. Shift added to it runs <paramref name="Shifted"/>.</param>
/// <param name="Hint">Shown where the shortcut goes when the action has none of its own (e.g. "Ctrl+1‒9" on a submenu).</param>
/// <param name="Detail">Muted text after the title.</param>
/// <param name="Shifted">The variant run with Shift held (Shift+Enter, Ctrl+Shift+N), e.g. "stay on this workspace".</param>
/// <param name="UsageWorkspace">Workspace the frecency is recorded for; null means the current one.</param>
/// <param name="Input">Opens a text-entry level: the search box takes text (placeholder <paramref name="InputPlaceholder"/>)
/// and the rows are built from it as you type, e.g. "Add alias".</param>
/// <param name="ThenQuery">With <see cref="ActionFlags.KeepOpen"/>: the query the launcher shows afterwards.</param>
/// <param name="Glance">What Enter does, said short for the selected row's hint ("Switch to ws 31"); null uses the title.</param>
/// <param name="Then">With <see cref="ActionFlags.WaitForReply"/>: runs after the launcher has closed (focus a window).</param>
internal sealed record ResultAction(
    string Title,
    string Glyph,
    Func<Task>? Run,
    KeyChord? Shortcut = null,
    Func<IReadOnlyList<ResultAction>>? Children = null,
    ActionFlags Flags = ActionFlags.None,
    string? Hint = null,
    string? Detail = null,
    string? ConfirmTitle = null,
    ResultAction? Shifted = null,
    string? UsageWorkspace = null,
    Func<string, IReadOnlyList<ResultAction>>? Input = null,
    string? InputPlaceholder = null,
    string? ThenQuery = null,
    string? Glance = null,
    Func<Task>? Then = null)
{
    public bool IsSubmenu => Run is null && (Children is not null || Input is not null);

    /// <summary>Does nothing on Enter: an informational row.</summary>
    public bool IsInert => Flags.HasFlag(ActionFlags.Disabled) || (Run is null && !IsSubmenu);

    /// <summary>Finds the action for a chord in a list and its submenus. With Shift held, an action whose
    /// shortcut lacks Shift runs its <see cref="Shifted"/> variant (or itself when it has none).</summary>
    public static ResultAction? Find(IReadOnlyList<ResultAction> actions, KeyChord chord, bool allowConfirm)
    {
        var exact = FindExact(actions, chord, allowConfirm, depth: 0);
        if (exact is not null || !chord.Modifiers.HasFlag(ModifierKeys.Shift)) return exact;
        var plain = FindExact(actions, chord.WithoutShift, allowConfirm, depth: 0);
        return plain?.Shifted ?? plain;
    }

    private static ResultAction? FindExact(IReadOnlyList<ResultAction> actions, KeyChord chord, bool allowConfirm, int depth)
    {
        foreach (var action in actions)
        {
            if (action.Shortcut == chord && (allowConfirm || !action.Flags.HasFlag(ActionFlags.Confirm))) return action;
        }
        if (depth >= 2) return null;
        foreach (var action in actions)
        {
            if (action.Children is { } children && !action.Flags.HasFlag(ActionFlags.NoShortcuts)
                && FindExact(children(), chord, allowConfirm, depth + 1) is { } hit) return hit;
        }
        return null;
    }
}

/// <summary>What a result's actions are built for: the snapshot at open time and the resolved "@N" target.</summary>
internal readonly record struct ActionContext(WmSnapshot Wm, string? TargetWorkspace);

/// <summary>Shared action sets, so providers compose them instead of repeating them.</summary>
internal static class ActionKits
{
    internal const string StayHere = ", stay here";
    private const string AdminGlyph = ""; // Admin (shield)
    private static readonly int[] Slots = [1, 2, 3, 4, 5, 6, 7, 8, 9, 0];

    /// <summary>Slots 1‒9 and then 0 for each connected monitor, with the target monitor first. Only its slots
    /// get direct Ctrl+N shortcuts. Include empty slots that GlazeWM leaves out of its active workspace list.</summary>
    public static IReadOnlyList<ResultAction> WorkspaceSlots(WmSnapshot wm, string verb, string? current,
        Func<string, bool, Task> run, bool shortcuts = true, bool allowStay = true)
    {
        int localGroup = WorkspaceGroups.GroupOf(wm, wm.TargetMonitor ?? wm.FocusedMonitor);
        int groupCount = Math.Clamp(wm.Monitors.Count, 1, WorkspaceGroups.MaxGroups);
        var groups = Enumerable.Range(1, groupCount).Where(group => group != localGroup).Prepend(localGroup);
        var slots = groups.SelectMany(group => Slots.Select(slot => (Name: $"{group}{slot}",
            Shortcut: shortcuts && group == localGroup ? KeyChord.CtrlDigit(slot) : (KeyChord?)null)));
        var destinations = slots.Concat(wm.Workspaces.Select(ws => (Name: ws.Name, Shortcut: (KeyChord?)null)))
            .DistinctBy(ws => ws.Name, StringComparer.Ordinal);
        var list = new List<ResultAction>(groupCount * Slots.Length);
        foreach (var (name, shortcut) in destinations)
        {
            var label = wm.LabelFor(name);
            var apps = wm.Windows.Where(w => w.WorkspaceName == name)
                .Select(w => w.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
            var detail = name == current ? "current" : apps.Count == 0 ? "empty" : string.Join(", ", apps);
            list.Add(new ResultAction($"{verb} {label}", "\uE7C4", () => run(name, true),
                Shortcut: shortcut, Detail: detail, UsageWorkspace: name,
                Shifted: allowStay
                    ? new ResultAction($"{verb} {label}{StayHere}", "\uE7C4", () => run(name, false), UsageWorkspace: name)
                    : null));
        }
        return list;
    }

    /// <summary>The selected row's hint for focusing a window: "Focus" when it's on the current workspace (or GlazeWM's
    /// workspaces are unknown), otherwise "Switch to ws 31".</summary>
    private static string FocusGlance(WmSnapshot wm, WmWindow window, string? here) =>
        here is null || window.WorkspaceName is null || window.WorkspaceName == here ? "Focus" : $"Switch to ws {wm.LabelFor(window.WorkspaceName)}";

    private static ResultAction BringHere(Actions actions, WmWindow window, string here, KeyChord? shortcut = null,
        string? detail = null) => new("Bring to this workspace", "\uE896", () => actions.MoveWindow(window, here, follow: true),
            Shortcut: shortcut, Detail: detail, UsageWorkspace: here);

    /// <summary>Actions for an application. <paramref name="running"/> are its open windows; <paramref name="hidden"/> the
    /// ones its app hid (tray apps), offered only when none is open.</summary>
    public static IReadOnlyList<ResultAction> App(Actions actions, AppEntry app, IReadOnlyList<WmWindow> running, ActionContext ctx,
        IReadOnlyList<WmWindow>? hidden = null)
    {
        var list = new List<ResultAction>(5);
        var here = ctx.Wm.FocusedWorkspace?.Name;
        if (ctx.TargetWorkspace is { } target)
        {
            var label = ctx.Wm.LabelFor(target);
            list.Add(new ResultAction($"Open on workspace {label}", "\uE7C4", () => actions.LaunchOn(app, target, follow: true),
                UsageWorkspace: target, Glance: $"Open on ws {label}",
                Shifted: new ResultAction($"Open on workspace {label}{StayHere}", "\uE7C4", () => actions.LaunchOn(app, target, follow: false),
                    UsageWorkspace: target)));
        }
        else if (running.Count > 0)
        {
            list.Add(new ResultAction(running.Count == 1 ? "Focus open window" : "Focus next open window", "\uE8A7",
                () => actions.FocusOrCycle(running, ctx.Wm), Glance: running.Count == 1 ? FocusGlance(ctx.Wm, running[0], here) : null));
            list.Add(new ResultAction("Open new window", "\uE710", () => { actions.Launch(app); return Task.CompletedTask; },
                Shortcut: KeyChord.CtrlEnter));
        }
        else if (hidden is { Count: > 0 })
        {
            list.Add(ShowHidden(actions, hidden[0], here is null ? null : $"Show on ws {ctx.Wm.LabelFor(here)}"));
            list.Add(new ResultAction("Open new window", "\uE710", () => { actions.Launch(app); return Task.CompletedTask; },
                Shortcut: KeyChord.CtrlEnter));
        }
        else
        {
            list.Add(new ResultAction("Open", "\uE8E5", () => { actions.Launch(app); return Task.CompletedTask; },
                Glance: here is null ? null : $"Open on ws {ctx.Wm.LabelFor(here)}"));
        }

        list.Add(new ResultAction("Open on workspace", "\uE7C4", null, Hint: "Ctrl+1‒9",
            Children: () => WorkspaceSlots(ctx.Wm, "Open on workspace", null,
                (ws, follow) => actions.LaunchOn(app, ws, follow))));

        if (running.Count > 0)
        {
            var window = Actions.NextAppWindow(running, ctx.Wm);
            if (here is not null)
            {
                var remote = window.WorkspaceName is { } source && source != here ? window
                    : running.FirstOrDefault(w => w.WorkspaceName is not null && w.WorkspaceName != here);
                if (remote is not null)
                    list.Add(BringHere(actions, remote, here, detail: running.Count > 1 ? remote.Title : null));
            }
            list.Add(new ResultAction("Move to workspace", "\uE7C4", null, Flags: ActionFlags.NoShortcuts,
                Detail: running.Count > 1 ? window.Title : null,
                Children: () => WorkspaceSlots(ctx.Wm, "Move to workspace", window.WorkspaceName,
                    (ws, follow) => actions.MoveWindow(window, ws, follow), shortcuts: false)));
        }

        // Programs and desktop-bridge packaged apps. UWP apps can't be elevated: an inert row says so, and keeps
        // Ctrl+Shift+Enter from falling back to an ordinary launch. Documents and links (.url, .pdf) don't get it.
        if (app.CanRunAsAdmin)
            list.Add(new ResultAction("Run as administrator", AdminGlyph, () => actions.RunAsAdmin(app),
                Shortcut: KeyChord.CtrlShiftEnter));
        else if (app.IsPackaged)
            list.Add(new ResultAction("Run as administrator", AdminGlyph, null, Shortcut: KeyChord.CtrlShiftEnter,
                Detail: "not possible for this Store app", Flags: ActionFlags.Disabled));

        // Win32 apps only: a packaged app's files sit in WindowsApps, which Explorer can't show.
        if (app.TargetPath is { } path && Actions.CanShowInExplorer(path))
            list.Add(new ResultAction("Open file location", "\uE838", () => { Actions.ShowInExplorer(path); return Task.CompletedTask; },
                Detail: path, Flags: ActionFlags.NoUsage));
        return list;
    }

    /// <summary>Actions for an open window.</summary>
    public static IReadOnlyList<ResultAction> Window(Actions actions, WmWindow window, string? exePath, ActionContext ctx)
    {
        if (window.State == HiddenWindows.HiddenState) return HiddenWindow(actions, window, exePath, ctx);
        var list = new List<ResultAction>(7);
        var here = ctx.Wm.FocusedWorkspace?.Name;
        if (ctx.TargetWorkspace is { } target)
        {
            var label = ctx.Wm.LabelFor(target);
            list.Add(new ResultAction($"Move to workspace {label}", "\uE7C4", () => actions.MoveWindow(window, target, follow: true),
                UsageWorkspace: target, Glance: $"Move to ws {label}",
                Shifted: new ResultAction($"Move to workspace {label}{StayHere}", "\uE7C4", () => actions.MoveWindow(window, target, follow: false),
                    UsageWorkspace: target)));
        }
        else
        {
            list.Add(new ResultAction("Focus window", "\uE8A7", () => actions.FocusWindow(window), Glance: FocusGlance(ctx.Wm, window, here)));
        }

        if (here is not null && window.WorkspaceName != here)
            list.Add(BringHere(actions, window, here, KeyChord.CtrlEnter));

        list.Add(new ResultAction("Move to workspace", "\uE7C4", null, Hint: "Ctrl+1‒9",
            Children: () => WorkspaceSlots(ctx.Wm, "Move to workspace", window.WorkspaceName,
                (ws, follow) => actions.MoveWindow(window, ws, follow))));

        if (exePath is not null && Actions.CanShowInExplorer(exePath))
            list.Add(new ResultAction("Open file location", "\uE838", () => { Actions.ShowInExplorer(exePath); return Task.CompletedTask; },
                Detail: exePath, Flags: ActionFlags.NoUsage));

        if (actions.Elevation is { } elevation && elevation.Offer(window) is { } admin)
        {
            list.Add(new ResultAction("Open another as administrator", AdminGlyph, () => elevation.OpenAnother(admin),
                Detail: admin.Name));
            if (admin.CanRestart)
            {
                var windows = admin.WindowCount == 1 ? "closes its window" : $"closes all {admin.WindowCount} windows";
                list.Add(new ResultAction("Restart as administrator", AdminGlyph, () => elevation.Restart(admin),
                    Detail: admin.Name,
                    ConfirmTitle: $"Press ↵ again to restart {admin.Name} as administrator ({windows}; unsaved work may be lost)",
                    Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage));
            }
        }
        list.Add(new ResultAction("Close window", "\uE8BB", () => actions.CloseWindow(window),
            Shortcut: new KeyChord(Key.W, ModifierKeys.Control), Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus));
        list.Add(EndTask(actions, window));
        return list;
    }

    private static ResultAction EndTask(Actions actions, WmWindow window) =>
        new("End task", "\uE71A", () => { actions.EndTask(window); return Task.CompletedTask; },
            Detail: window.ProcessName + ".exe",
            ConfirmTitle: $"Press ↵ again to end {window.ProcessName}.exe (unsaved work is lost)",
            Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage | ActionFlags.RestoreFocus);

    private static ResultAction ShowHidden(Actions actions, WmWindow window, string? glance) =>
        new("Show window", "\uE8A7", () => actions.ShowHiddenWindow(window), Glance: glance);

    /// <summary>A window its app hid (GlazeWM no longer manages it): show it here, or close or end it. Nothing that needs
    /// a GlazeWM container until it's shown.</summary>
    private static IReadOnlyList<ResultAction> HiddenWindow(Actions actions, WmWindow window, string? exePath, ActionContext ctx)
    {
        var here = ctx.Wm.FocusedWorkspace?.Name;
        var list = new List<ResultAction>(4) { ShowHidden(actions, window, here is null ? null : $"Show on ws {ctx.Wm.LabelFor(here)}") };
        if (exePath is not null && Actions.CanShowInExplorer(exePath))
            list.Add(new ResultAction("Open file location", "\uE838", () => { Actions.ShowInExplorer(exePath); return Task.CompletedTask; },
                Detail: exePath, Flags: ActionFlags.NoUsage));
        list.Add(new ResultAction("Close window", "\uE8BB", () => actions.CloseWindow(window),
            Shortcut: new KeyChord(Key.W, ModifierKeys.Control), Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus));
        list.Add(EndTask(actions, window));
        return list;
    }

    private const string TerminalGlyph = "";
    private const string CopyGlyph = "";
    internal static readonly string[] Runnable = [".exe", ".bat", ".cmd", ".com", ".msi"];
    private const string VsCodeGlyph = "\uE943";

    /// <summary>
    /// The window that was in front when the launcher opened (the <c>#</c> list and the "This window" row). First Move to
    /// workspace › (Enter on an unfiltered list opens it; Ctrl+1‒9 as on a window result), then for Explorer its selection
    /// and folder, then GlazeWM's window commands (by ID, so the window needn't have focus), copying, its exe, the
    /// administrator rows, Close and End task. A window GlazeWM doesn't manage gets only what needs just its handle.
    /// </summary>
    public static IReadOnlyList<ResultAction> FrontWindow(Actions actions, FrontWindow front, ActionContext ctx)
    {
        var list = new List<ResultAction>(24);
        var wm = ctx.Wm;
        var window = actions.IsConnected ? front.Managed(wm) : null;
        if (window is not null)
            list.Add(new ResultAction("Move to workspace", "\uE7C4", null, Hint: "Ctrl+1‒9",
                Children: () => WorkspaceSlots(wm, "Move to workspace", window.WorkspaceName,
                    (ws, follow) => actions.MoveWindow(window, ws, follow))));

        if (front.Explorer is { } explorer) list.AddRange(ExplorerFront(explorer));

        if (window is not null)
        {
            if (MoveToMonitor(actions, window, wm) is { } monitors) list.Add(monitors);
            const ActionFlags toggle = ActionFlags.NoUsage | ActionFlags.RestoreFocus;
            list.Add(new ResultAction("Toggle floating", "\uE8A7", () => actions.ToggleFloating(window),
                Detail: window.State == "floating" ? "floating now" : null, Flags: toggle));
            list.Add(new ResultAction("Toggle fullscreen", "\uE740", () => actions.ToggleFullscreen(window),
                Detail: window.State == "fullscreen" ? "fullscreen now" : null, Flags: toggle));
            list.Add(new ResultAction("Minimize", "\uE921", () => actions.Minimize(window), Flags: ActionFlags.NoUsage));
            // GlazeWM 3.10.1 reports shownOnTop as false even when it keeps the window on top; WS_EX_TOPMOST tells.
            bool onTop = window.ShownOnTop || (front.IsTopmost && window.State == "floating");
            list.Add(onTop
                ? new ResultAction("Stop keeping on top", "\uE718", () => actions.SetShownOnTop(window, false),
                    Detail: "stays floating", Flags: toggle)
                : new ResultAction("Keep on top", "\uE718", () => actions.SetShownOnTop(window, true),
                    Detail: window.State == "floating" ? null : "floats it", Flags: toggle));
        }

        if (front.Title.Length > 0)
            list.Add(new ResultAction("Copy title", CopyGlyph, () => { Actions.CopyText(front.Title); return Task.CompletedTask; },
                Detail: front.Title, Flags: ActionFlags.NoUsage));
        if (front.ExePath is { } exe)
        {
            list.Add(new ResultAction("Copy exe path", CopyGlyph, () => { Actions.CopyText(exe); return Task.CompletedTask; },
                Detail: exe, Flags: ActionFlags.NoUsage));
            if (Actions.CanShowInExplorer(exe))
                list.Add(new ResultAction("Open file location", "\uE838", () => { Actions.ShowInExplorer(exe); return Task.CompletedTask; },
                    Detail: exe, Flags: ActionFlags.NoUsage));
        }

        // Close, End task and the administrator rows act on the handle, so they work for unmanaged windows too.
        var any = window ?? front.AsWindow(wm);
        list.AddRange(Window(actions, any, null, new ActionContext(wm, null)).Where(a => a.Title is "Open another as administrator"
            or "Restart as administrator" or "Close window" or "End task"));
        return list;
    }

    /// <summary>One row per other monitor: moves the window to the workspace shown there.</summary>
    private static ResultAction? MoveToMonitor(Actions actions, WmWindow window, WmSnapshot wm)
    {
        if (wm.Monitors.Count < 2) return null;
        int own = wm.Workspaces.FirstOrDefault(ws => ws.Name == window.WorkspaceName)?.MonitorIndex ?? -1;
        var rows = new List<ResultAction>(wm.Monitors.Count);
        for (int i = 0; i < wm.Monitors.Count; i++)
        {
            if (i == own) continue;
            var shown = wm.Workspaces.FirstOrDefault(ws => ws.MonitorIndex == i && ws.IsDisplayed);
            if (shown is null) continue;
            var name = shown.Name;
            var title = $"Move to monitor {WorkspaceGroups.GroupOf(wm, wm.Monitors[i])}";
            rows.Add(new ResultAction(title, "\uE7F4", () => actions.MoveWindow(window, name, follow: true),
                Detail: $"ws {shown.Label}", UsageWorkspace: name,
                Shifted: new ResultAction(title + StayHere, "\uE7F4", () => actions.MoveWindow(window, name, follow: false),
                    UsageWorkspace: name)));
        }
        return rows.Count == 0 ? null : new ResultAction("Move to monitor", "\uE7F4", null, Children: () => rows,
            Flags: ActionFlags.NoShortcuts);
    }

    /// <summary>Explorer in front: its selection (copy the paths; one file: Open with ›, Run as administrator), then its
    /// folder (a shell there, Copy folder path, Duplicate this folder), and VS Code for both when it's installed.</summary>
    private static IEnumerable<ResultAction> ExplorerFront(ExplorerContext explorer)
    {
        bool vsCode = Actions.FindVsCode() is not null;
        var selected = explorer.Selected;
        if (selected.Count > 0)
        {
            var paths = selected.Select(item => item.Path).ToList();
            var copyTitle = paths.Count == 1 ? "Copy selected path" : $"Copy {paths.Count} selected paths";
            yield return new ResultAction(copyTitle, CopyGlyph,
                () => { Actions.CopyText(string.Join(Environment.NewLine, paths)); return Task.CompletedTask; },
                Detail: paths.Count == 1 ? paths[0]
                    : explorer.SelectedCount > paths.Count ? $"the first {paths.Count} of {explorer.SelectedCount}, one per line" : "one per line",
                Flags: ActionFlags.NoUsage);
            if (selected is [{ IsFolder: false } file] && Path.IsPathFullyQualified(file.Path))
            {
                if (OpenWith.Shared is { } openWith) yield return openWith.Menu(file.Path);
                if (Runnable.Contains(Path.GetExtension(file.Path), StringComparer.OrdinalIgnoreCase))
                    yield return new ResultAction("Run as administrator", AdminGlyph, () => Actions.RunFileAsAdmin(file.Path),
                        Detail: Path.GetFileName(file.Path), Shortcut: KeyChord.CtrlShiftEnter);
            }
            var local = paths.Where(Path.IsPathFullyQualified).ToList();
            if (vsCode && local.Count > 0)
                yield return new ResultAction(local.Count == 1 ? "Open selected in VS Code" : $"Open {local.Count} selected in VS Code",
                    VsCodeGlyph, () => { Actions.OpenInVsCode(local); return Task.CompletedTask; },
                    Detail: local.Count == 1 ? Path.GetFileName(local[0].TrimEnd('\\')) : null);
        }

        var folder = explorer.Folder;
        bool fileSystem = !explorer.IsShellOnly && Path.IsPathFullyQualified(folder);
        if (fileSystem && !explorer.IsNetwork) yield return ShellMenu(folder, "Open shell here", mainShortcuts: true);
        if (!explorer.IsShellOnly) yield return CopyPath(folder) with { Title = "Copy folder path" };
        // A second window on the same folder; with focus back on the first, GlazeWM tiles it next to it.
        yield return new ResultAction("Duplicate this folder", "\uE8F4", () => { Actions.OpenShellItem(folder); return Task.CompletedTask; },
            Detail: explorer.Name.Length > 0 ? explorer.Name : folder, Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus);
        if (vsCode && fileSystem)
            yield return new ResultAction("Open folder in VS Code", VsCodeGlyph, () => { Actions.OpenInVsCode([folder]); return Task.CompletedTask; },
                Detail: folder);
    }

    /// <summary>
    /// One "Open shell" row whose submenu has every shell in <paramref name="folder"/>, normal and elevated: Windows
    /// Terminal when installed, PowerShell (7 when on PATH) and Command Prompt. Filtering the action list also searches
    /// submenus, so "admin" still finds the elevated rows. <paramref name="title"/> is "Open shell here" (folders) or
    /// "Open shell in its folder" (files). <paramref name="mainShortcuts"/> puts Ctrl+Enter / Ctrl+Shift+Enter on the
    /// first shell (folders; files use those keys for Open file location and Run as administrator); shortcuts are found in
    /// submenus. Each normal row also runs its elevated twin with Shift+Enter.
    /// </summary>
    internal static ResultAction ShellMenu(string folder, string title, bool mainShortcuts)
    {
        var shells = new List<(string Name, Actions.ShellKind Kind)>(3);
        if (Actions.HasWindowsTerminal) shells.Add(("Terminal", Actions.ShellKind.Terminal));
        shells.Add((Actions.PowerShellName, Actions.ShellKind.PowerShell));
        shells.Add(("Command Prompt", Actions.ShellKind.Cmd));

        var rows = new List<ResultAction>(shells.Count * 2);
        for (int i = 0; i < shells.Count; i++)
        {
            var (name, kind) = shells[i];
            bool main = mainShortcuts && i == 0;
            var admin = new ResultAction($"{name} as administrator", AdminGlyph,
                () => Actions.OpenShell(folder, kind, admin: true), Shortcut: main ? KeyChord.CtrlShiftEnter : null);
            rows.Add(new ResultAction(name, TerminalGlyph, () => Actions.OpenShell(folder, kind, admin: false),
                Shortcut: main ? KeyChord.CtrlEnter : null, Shifted: admin with { Shortcut = null }));
            rows.Add(admin);
        }
        return new ResultAction(title, TerminalGlyph, null, Children: () => rows,
            Detail: mainShortcuts ? null : folder);
    }

    /// <summary>Actions for a folder from the file index: open, a shell in it (Ctrl+Enter, elevated with Ctrl+Shift+Enter).</summary>
    public static IReadOnlyList<ResultAction> Folder(string path, bool excluded = false) =>
    [
        OpenFolder("Open", path, () => Actions.OpenPath(path)),
        ShellMenu(path, "Open shell here", mainShortcuts: true),
        ShowInFolder(path),
        CopyPath(path),
        IndexExclusion(path, excluded),
    ];

    /// <summary>
    /// A folder result's Enter. With <c>folders.openIn = tab</c> (<see cref="ExplorerFolders"/>) it switches to an Explorer
    /// tab showing the folder or opens a new tab, and Shift+Enter runs <paramref name="openWindow"/>; otherwise it is
    /// <paramref name="openWindow"/>, a new Explorer window, exactly as before (no Shift variant, so Shift+Enter does the same).
    /// </summary>
    public static ResultAction OpenFolder(string title, string path, Action openWindow) =>
        ExplorerFolders.Shared is { OpenInTab: true } folders
            ? new(title, FolderGlyph, () => folders.OpenAsync(path, openWindow),
                Shifted: new("Open in new window", FolderGlyph, () => { openWindow(); return Task.CompletedTask; }))
            : new(title, FolderGlyph, () => { openWindow(); return Task.CompletedTask; });

    private const string FolderGlyph = "\uE838";

    /// <summary>The footer's note for a default action's Shift variant: "+ ⇧ stay" for the workspace ones, otherwise its
    /// key and title ("Shift+↵ Open in new window").</summary>
    public static string ShiftHint(ResultAction shifted) =>
        shifted.Title.EndsWith(StayHere, StringComparison.Ordinal) ? "+ ⇧ stay" : "Shift+↵ " + shifted.Title;

    /// <summary>Switch to the tab, or move its containing window and then switch to the tab. With the tab's
    /// <paramref name="url"/> (the address bar's, or History's guess when <paramref name="inferredUrl"/>), Copy URL.</summary>
    public static List<ResultAction> Tab(Actions actions, WmWindow host, ActionContext ctx, string glyph,
        Func<Task> switchTo, Func<Task> selectTab, string? url = null, bool inferredUrl = false)
    {
        const string moveTitle = "Move window to workspace";
        const string detail = "Switch to this tab after moving the window";
        var here = ctx.Wm.FocusedWorkspace?.Name;
        var bringHere = host.WorkspaceName is { } ws && ws != here ? here : null;
        var list = new List<ResultAction>(3)
        {
            new("Switch to tab", glyph, switchTo,
                Glance: bringHere is not null ? $"Switch to tab · ws {ctx.Wm.LabelFor(host.WorkspaceName)}" : null),
        };
        if (bringHere is not null)
            list.Add(new ResultAction("Bring window to this workspace", "\uE896", () => actions.MoveTab(host, bringHere, selectTab),
                Detail: detail, UsageWorkspace: bringHere));
        list.Add(new ResultAction(moveTitle, "\uE7C4", null, Detail: detail, Flags: ActionFlags.NoShortcuts,
            Children: () => WorkspaceSlots(ctx.Wm, moveTitle, host.WorkspaceName,
                (workspace, _) => actions.MoveTab(host, workspace, selectTab), shortcuts: false, allowStay: false)));
        if (url is not null)
            list.Add(new ResultAction(inferredUrl ? "Copy URL (guessed from History)" : "Copy URL", "\uE8C8",
                () => { Actions.CopyText(url); return Task.CompletedTask; }, Detail: url, Flags: ActionFlags.NoUsage));
        return list;
    }

    /// <summary>An Explorer tab also has shell and Copy path actions for its folder.</summary>
    public static IReadOnlyList<ResultAction> ExplorerTab(Actions actions, WmWindow host, ActionContext ctx, ExplorerTab tab,
        Func<Task> switchTo, Func<Task> selectTab)
    {
        var list = Tab(actions, host, ctx, "\uE8A7", switchTo, selectTab);
        if (!tab.IsShellOnly && !tab.IsNetwork && Path.IsPathFullyQualified(tab.Path))
            list.Add(ShellMenu(tab.Path, "Open shell here", mainShortcuts: true));
        if (!tab.IsShellOnly) list.Add(CopyPath(tab.Path));
        return list;
    }

    /// <summary>Hides a folder from file search (its size still counts), or brings it back; GlazeIndex's <c>exclude</c>
    /// request, which any signed-in user may send. Excluding asks for a second Enter.</summary>
    private static ResultAction IndexExclusion(string path, bool excluded) => excluded
        ? new("Include in the index again", "\uE8FB", () => IndexClient.Shared.ExcludeAsync(path, false),
            Detail: "search finds its contents again", Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus)
        : new("Exclude from the index", "\uE8D8", () => IndexClient.Shared.ExcludeAsync(path, true),
            Detail: "search skips it; its size still counts",
            ConfirmTitle: $"Press \u21B5 again to hide {Path.GetFileName(path.TrimEnd('\\'))} from file search",
            Flags: ActionFlags.Confirm | ActionFlags.NoUsage | ActionFlags.RestoreFocus);

    /// <summary>Actions for a file from the file index: open (or the user's Enter app, see <see cref="OpenWith"/>), its
    /// folder in Explorer (Ctrl+Enter), Open with ›, run elevated (Ctrl+Shift+Enter, programs only), and a shell in its
    /// folder, normal and elevated.</summary>
    public static IReadOnlyList<ResultAction> File(string path)
    {
        var open = new ResultAction("Open", "\uE8E5", () => { Actions.OpenPath(path); return Task.CompletedTask; });
        var openWith = OpenWith.Shared;
        // A rule that is the Enter action for this extension comes first ("Open with VS Code"), the default app after it.
        var list = new List<ResultAction>(10);
        list.AddRange(openWith?.DefaultActions(path, open) ?? [open]);
        list.AddRange(FileExtras(path));
        return list;
    }

    /// <summary>A file's actions after its Enter ones: Open file location (Ctrl+Enter), Open with ›, Run as administrator
    /// (programs), a shell in its folder ›, Copy path. Shortcuts to a file reuse them for the target.</summary>
    public static IReadOnlyList<ResultAction> FileExtras(string path)
    {
        var folder = Path.GetDirectoryName(path) ?? path;
        var openWith = OpenWith.Shared;
        var list = new List<ResultAction>(6);
        list.Add(ShowInFolder(path) with { Shortcut = KeyChord.CtrlEnter });
        if (openWith is not null) list.Add(openWith.Menu(path));
        if (Runnable.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            list.Add(new("Run as administrator", AdminGlyph, () => Actions.RunFileAsAdmin(path), Shortcut: KeyChord.CtrlShiftEnter));
        list.Add(ShellMenu(folder, "Open shell in its folder", mainShortcuts: false));
        list.Add(CopyPath(path));
        return list;
    }

    internal static ResultAction ShowInFolder(string path) =>
        new("Open file location", "", () => { Actions.ShowInExplorer(path); return Task.CompletedTask; }, Detail: Path.GetDirectoryName(path));

    internal static ResultAction CopyPath(string path) =>
        new("Copy path", CopyGlyph, () => { Actions.CopyText(path); return Task.CompletedTask; }, Detail: path, Flags: ActionFlags.NoUsage);

    /// <summary>A result with one thing to do.</summary>
    public static Func<ActionContext, IReadOnlyList<ResultAction>> Single(string title, string glyph, Func<Task> run) =>
        _ => [new ResultAction(title, glyph, run)];

    /// <summary>A result's own actions followed by its alias actions.</summary>
    public static Func<ActionContext, IReadOnlyList<ResultAction>> WithAliases(AliasBook book, string target, string title,
        Func<ActionContext, IReadOnlyList<ResultAction>> actions) =>
        ctx => [.. actions(ctx), .. Aliases(book, target, title)];

    private const string AliasGlyph = ""; // Tag

    /// <summary>"Add alias…" (a text-entry level), and "Aliases ›" to remove one when the result has any.</summary>
    public static IReadOnlyList<ResultAction> Aliases(AliasBook book, string target, string title)
    {
        var list = new List<ResultAction>(2)
        {
            new("Add alias…", AliasGlyph, null, Flags: ActionFlags.NoUsage,
                Input: text => AliasInput(book, target, title, text),
                InputPlaceholder: $"Alias for {title}, ↵ saves"),
        };
        var existing = book.AliasesFor(target);
        if (existing.Count > 0)
        {
            list.Add(new ResultAction("Aliases", AliasGlyph, null, Detail: string.Join(", ", existing),
                Children: () => book.AliasesFor(target).Select(alias => new ResultAction(
                    $"Remove alias “{alias}”", "", () => { book.Remove(alias); return Task.CompletedTask; },
                    Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen)).ToList()));
        }
        return list;
    }

    /// <summary>The row for the text typed in "Add alias…": save it, move it from another result, or why it can't be saved.</summary>
    private static IReadOnlyList<ResultAction> AliasInput(AliasBook book, string target, string title, string text)
    {
        if (AliasBook.Validate(text, out var alias) is { } error) return [Inert(error)];
        if (alias.Length == 0) return [];
        if (!book.CanSave) return [Inert("settings.json has a JSON error; fix it to save aliases")];

        var owner = book.TargetOf(alias);
        if (owner is not null && AliasTargetComparer.Instance.Equals(owner, target)) return [Inert($"“{alias}” is already an alias of {title}")];
        return
        [
            new ResultAction(owner is null ? $"Add alias “{alias}”" : $"Move alias “{alias}” here", AliasGlyph,
                () => { book.Add(alias, target); return Task.CompletedTask; },
                Detail: owner is null ? $"for {title}" : $"from {book.Describe(owner) ?? owner}",
                Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen, ThenQuery: alias),
        ];
    }

    private static ResultAction Inert(string title) => new(title, "", null, Flags: ActionFlags.Disabled);
}

/// <summary>
/// The second-Enter confirmation on the result list (the action list has its own, per row). The first Enter on a result
/// whose action has <see cref="ActionFlags.Confirm"/> arms that result: it reads the action's
/// <see cref="ResultAction.ConfirmTitle"/> in the danger colour. Enter on the same result again runs it; anything else
/// (another key, another row, a new query or scope, the launcher closing) cancels.
/// </summary>
internal sealed class ResultConfirmation
{
    public ResultItem? Armed { get; private set; }

    /// <summary>Enter on <paramref name="item"/> with <paramref name="action"/>: true when it should run now.</summary>
    public bool Press(ResultItem item, ResultAction action)
    {
        if (!action.Flags.HasFlag(ActionFlags.Confirm) || ReferenceEquals(Armed, item))
        {
            Cancel();
            return true;
        }
        Cancel();
        Armed = item;
        item.ArmedTitle = action.ConfirmTitle ?? "Press Enter again: " + action.Title;
        return false;
    }

    public void Cancel()
    {
        if (Armed is null) return;
        Armed.ArmedTitle = null;
        Armed = null;
    }

    /// <summary>The rows were rebuilt with the selection kept (a provider's late results): the same result, if it's still
    /// the selected one, stays armed; anything else cancels.</summary>
    public void Carry(ResultItem? selected)
    {
        if (Armed is not { } armed || ReferenceEquals(armed, selected)) return;
        var title = armed.ArmedTitle;
        Cancel();
        if (selected is null || selected.Id != armed.Id) return;
        Armed = selected;
        selected.ArmedTitle = title;
    }
}
