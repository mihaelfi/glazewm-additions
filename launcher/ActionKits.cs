using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>Shared action sets, so providers compose them instead of repeating them.</summary>
internal static class ActionKits
{
    internal const string StayHere = ", stay here";
    private const string AdminGlyph = Glyphs.Admin;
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
            list.Add(new ResultAction($"{verb} {label}", Glyphs.Move, () => run(name, true),
                Shortcut: shortcut, Detail: detail, UsageWorkspace: name, Id: "workspace.slot",
                Shifted: allowStay
                    ? new ResultAction($"{verb} {label}{StayHere}", Glyphs.Move, () => run(name, false), UsageWorkspace: name, Id: "workspace.slot.stay")
                    : null));
        }
        return list;
    }

    /// <summary>The selected row's hint for focusing a window: "Focus" when it's on the current workspace (or GlazeWM's
    /// workspaces are unknown), otherwise "Switch to ws 31".</summary>
    private static string FocusGlance(WmSnapshot wm, WmWindow window, string? here) =>
        here is null || window.WorkspaceName is null || window.WorkspaceName == here ? "Focus" : $"Switch to ws {wm.LabelFor(window.WorkspaceName)}";

    private static ResultAction BringHere(Actions actions, WmWindow window, string here, KeyChord? shortcut = null,
        string? detail = null, string id = "window.bringHere") => new("Bring to this workspace", Glyphs.Bring,
            () => actions.MoveWindow(window, here, follow: true), Shortcut: shortcut, Detail: detail, UsageWorkspace: here, Id: id);

    /// <summary>Actions for an application. <paramref name="running"/> are its open windows; <paramref name="hidden"/> the
    /// ones its app hid (tray apps), offered only when none is open.</summary>
    public static IReadOnlyList<ResultAction> App(Actions actions, AppEntry app, IReadOnlyList<WmWindow> running, ActionContext ctx,
        IReadOnlyList<WmWindow>? hidden = null, bool freeWorkspace = false)
    {
        var list = new List<ResultAction>(6);
        var here = ctx.Wm.FocusedWorkspace?.Name;
        var free = actions.OpenOnFree(app, ctx.Wm, running.Count > 0 || hidden is { Count: > 0 });
        if (freeWorkspace) list.Add(free);
        else if (ctx.TargetWorkspace is { } target)
        {
            var label = ctx.Wm.LabelFor(target);
            list.Add(new ResultAction($"Open on workspace {label}", Glyphs.Move, () => actions.LaunchOn(app, target, follow: true),
                UsageWorkspace: target, Glance: $"Open on ws {label}", Id: "app.openOnTarget",
                Shifted: new ResultAction($"Open on workspace {label}{StayHere}", Glyphs.Move, () => actions.LaunchOn(app, target, follow: false),
                    UsageWorkspace: target, Id: "app.openOnTarget.stay")));
        }
        else if (running.Count > 0)
        {
            list.Add(new ResultAction(running.Count == 1 ? "Switch to its window" : "Switch to its next window", Glyphs.Switch,
                () => actions.FocusOrCycle(running, ctx.Wm), Glance: running.Count == 1 ? FocusGlance(ctx.Wm, running[0], here) : null,
                Id: "app.focus"));
            list.Add(new ResultAction("Open new window", Glyphs.OpenNew, () => { actions.Launch(app); return Task.CompletedTask; },
                Shortcut: KeyChord.CtrlEnter, Id: "app.newWindow"));
        }
        else if (hidden is { Count: > 0 })
        {
            list.Add(ShowHidden(actions, hidden[0], here is null ? null : $"Show on ws {ctx.Wm.LabelFor(here)}") with { Id = "app.show" });
            list.Add(new ResultAction("Open new window", Glyphs.OpenNew, () => { actions.Launch(app); return Task.CompletedTask; },
                Shortcut: KeyChord.CtrlEnter, Id: "app.newWindow"));
        }
        else
        {
            list.Add(new ResultAction("Open", Glyphs.Open, () => { actions.Launch(app); return Task.CompletedTask; },
                Glance: here is null ? null : $"Open on ws {ctx.Wm.LabelFor(here)}", Id: "app.open"));
        }

        list.Add(new ResultAction("Open on workspace", Glyphs.Move, null, Hint: "Ctrl+1‒9", Id: "app.openOn",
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
                    list.Add(BringHere(actions, remote, here, detail: running.Count > 1 ? remote.Title : null, id: "app.bringHere"));
            }
            list.Add(new ResultAction("Move to workspace", Glyphs.Move, null, Flags: ActionFlags.NoShortcuts,
                Detail: running.Count > 1 ? window.Title : null, Id: "app.moveTo",
                Children: () => WorkspaceSlots(ctx.Wm, "Move to workspace", window.WorkspaceName,
                    (ws, follow) => actions.MoveWindow(window, ws, follow), shortcuts: false)));
        }

        // Programs and desktop-bridge packaged apps. UWP apps can't be elevated: an inert row says so, and keeps
        // Ctrl+Shift+Enter from falling back to an ordinary launch. Documents and links (.url, .pdf) don't get it.
        if (app.CanRunAsAdmin)
            list.Add(new ResultAction("Run as administrator", AdminGlyph, () => actions.RunAsAdmin(app),
                Shortcut: KeyChord.CtrlShiftEnter, Id: "app.runAsAdmin"));
        else if (app.IsPackaged)
            list.Add(new ResultAction("Run as administrator", AdminGlyph, null, Shortcut: KeyChord.CtrlShiftEnter,
                Detail: "not possible for this Store app", Flags: ActionFlags.Disabled, Id: "app.runAsAdmin"));

        // Win32 apps only: a packaged app's files sit in WindowsApps, which Explorer can't show.
        if (app.TargetPath is { } path && Actions.CanShowInExplorer(path))
            list.Add(new ResultAction("Open file location", Glyphs.Location, () => { Actions.ShowInExplorer(path); return Task.CompletedTask; },
                Detail: path, Flags: ActionFlags.NoUsage, Id: "app.location"));
        // Preserve the existing numbered rows in the default menu, including Run as administrator.
        if (!freeWorkspace) list.Add(free);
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
            list.Add(new ResultAction($"Move to workspace {label}", Glyphs.Move, () => actions.MoveWindow(window, target, follow: true),
                UsageWorkspace: target, Glance: $"Move to ws {label}", Id: "window.moveToTarget",
                Shifted: new ResultAction($"Move to workspace {label}{StayHere}", Glyphs.Move, () => actions.MoveWindow(window, target, follow: false),
                    UsageWorkspace: target, Id: "window.moveToTarget.stay")));
        }
        else
        {
            list.Add(new ResultAction("Switch to window", Glyphs.Switch, () => actions.FocusWindow(window), Glance: FocusGlance(ctx.Wm, window, here),
                Id: "window.focus"));
        }

        if (here is not null && window.WorkspaceName != here)
            list.Add(BringHere(actions, window, here, KeyChord.CtrlEnter));

        list.Add(new ResultAction("Move to workspace", Glyphs.Move, null, Hint: "Ctrl+1‒9", Id: "window.moveTo",
            Children: () => WorkspaceSlots(ctx.Wm, "Move to workspace", window.WorkspaceName,
                (ws, follow) => actions.MoveWindow(window, ws, follow))) { MoveSource = window });

        if (exePath is not null && Actions.CanShowInExplorer(exePath))
            list.Add(new ResultAction("Open file location", Glyphs.Location, () => { Actions.ShowInExplorer(exePath); return Task.CompletedTask; },
                Detail: exePath, Flags: ActionFlags.NoUsage, Id: "window.location"));

        if (actions.Elevation is { } elevation && elevation.Offer(window) is { } admin)
        {
            list.Add(new ResultAction("Open another as administrator", AdminGlyph, () => elevation.OpenAnother(admin),
                Detail: admin.Name, Id: "window.runAsAdmin"));
            if (admin.CanRestart)
            {
                var windows = admin.WindowCount == 1 ? "closes its window" : $"closes all {admin.WindowCount} windows";
                list.Add(new ResultAction("Restart as administrator", AdminGlyph, () => elevation.Restart(admin),
                    Detail: admin.Name,
                    ConfirmTitle: ConfirmText.Again($"restart {admin.Name} as administrator ({windows}; unsaved work may be lost)"),
                    Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage, Id: "window.restartAsAdmin"));
            }
        }
        // What the # list has for the window in front, for any window: by its GlazeWM ID, so it needn't have focus.
        if (actions.IsConnected)
        {
            if (MoveToMonitor(actions, window, ctx.Wm) is { } monitors) list.Add(monitors);
            list.AddRange(WindowState(actions, window, window.Handle != 0 && Native.IsTopmost((IntPtr)window.Handle)));
        }
        list.AddRange(WindowCopies(window.Title, exePath));
        list.Add(new ResultAction("Close window", Glyphs.Close, () => actions.CloseWindow(window),
            Shortcut: new KeyChord(Key.W, ModifierKeys.Control), Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus, Id: "window.close"));
        list.Add(EndTask(actions, window));
        return list;
    }

    /// <summary>GlazeWM's window toggles: floating, fullscreen, minimize, keep on top. <paramref name="topmost"/>: the window
    /// has <c>WS_EX_TOPMOST</c> (GlazeWM 3.10.1 reports shownOnTop as false even when it keeps a window on top).</summary>
    private static IEnumerable<ResultAction> WindowState(Actions actions, WmWindow window, bool topmost)
    {
        const ActionFlags toggle = ActionFlags.NoUsage | ActionFlags.RestoreFocus;
        yield return new ResultAction("Toggle floating", "\uE8A7", () => actions.ToggleFloating(window),
            Detail: window.State == "floating" ? "floating now" : null, Flags: toggle, Id: "window.float");
        yield return new ResultAction("Toggle fullscreen", "\uE740", () => actions.ToggleFullscreen(window),
            Detail: window.State == "fullscreen" ? "fullscreen now" : null, Flags: toggle, Id: "window.fullscreen");
        yield return new ResultAction("Minimize", "\uE921", () => actions.Minimize(window), Flags: ActionFlags.NoUsage, Id: "window.minimize");
        bool onTop = window.ShownOnTop || (topmost && window.State == "floating");
        yield return onTop
            ? new ResultAction("Stop keeping on top", Glyphs.Pin, () => actions.SetShownOnTop(window, false),
                Detail: "stays floating", Flags: toggle, Id: "window.onTop")
            : new ResultAction("Keep on top", Glyphs.Pin, () => actions.SetShownOnTop(window, true),
                Detail: window.State == "floating" ? null : "floats it", Flags: toggle, Id: "window.onTop");
    }

    /// <summary>Copy title and Copy exe path.</summary>
    private static IEnumerable<ResultAction> WindowCopies(string title, string? exe)
    {
        if (title.Length > 0)
            yield return new ResultAction("Copy title", CopyGlyph, () => { Actions.CopyText(title); return Task.CompletedTask; },
                Detail: title, Flags: ActionFlags.NoUsage, Id: "window.copyTitle");
        if (exe is not null)
            yield return new ResultAction("Copy exe path", CopyGlyph, () => { Actions.CopyText(exe); return Task.CompletedTask; },
                Detail: exe, Flags: ActionFlags.NoUsage, Id: "window.copyExe");
    }

    private static ResultAction EndTask(Actions actions, WmWindow window) =>
        new("End task", Glyphs.EndTask, () => { actions.EndTask(window); return Task.CompletedTask; },
            Detail: window.ProcessName + ".exe",
            ConfirmTitle: ConfirmText.Again($"end {window.ProcessName}.exe (unsaved work is lost)"),
            Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage | ActionFlags.RestoreFocus, Id: "window.endTask");

    private static ResultAction ShowHidden(Actions actions, WmWindow window, string? glance) =>
        new("Show window", Glyphs.Switch, () => actions.ShowHiddenWindow(window), Glance: glance, Id: "window.show");

    /// <summary>A window its app hid (GlazeWM no longer manages it): show it here, or close or end it. Nothing that needs
    /// a GlazeWM container until it's shown.</summary>
    private static IReadOnlyList<ResultAction> HiddenWindow(Actions actions, WmWindow window, string? exePath, ActionContext ctx)
    {
        var here = ctx.Wm.FocusedWorkspace?.Name;
        var list = new List<ResultAction>(4) { ShowHidden(actions, window, here is null ? null : $"Show on ws {ctx.Wm.LabelFor(here)}") };
        if (exePath is not null && Actions.CanShowInExplorer(exePath))
            list.Add(new ResultAction("Open file location", Glyphs.Location, () => { Actions.ShowInExplorer(exePath); return Task.CompletedTask; },
                Detail: exePath, Flags: ActionFlags.NoUsage, Id: "window.location"));
        list.Add(new ResultAction("Close window", Glyphs.Close, () => actions.CloseWindow(window),
            Shortcut: new KeyChord(Key.W, ModifierKeys.Control), Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus, Id: "window.close"));
        list.Add(EndTask(actions, window));
        return list;
    }

    private const string TerminalGlyph = Glyphs.Terminal;
    private const string CopyGlyph = Glyphs.Copy;
    internal static readonly string[] Runnable = [".exe", ".bat", ".cmd", ".com", ".msi"];
    private const string VsCodeGlyph = Glyphs.VsCode;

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
            list.Add(new ResultAction("Move to workspace", Glyphs.Move, null, Hint: "Ctrl+1‒9", Id: "window.moveTo",
                Children: () => WorkspaceSlots(wm, "Move to workspace", window.WorkspaceName,
                    (ws, follow) => actions.MoveWindow(window, ws, follow))) { MoveSource = window });

        if (front.Explorer is { } explorer) list.AddRange(ExplorerFront(explorer));
        // A review page and its local checkout, both ways (W6; only with the user's review links).
        if (ReviewLinkActions.Shared is { } review)
        {
            try { list.AddRange(review.For(front, ctx)); }
            catch (Exception e) { Log.Error("review links", e); }
        }
        // Save project… (W7, only with projects.enabled): what's open now, as a checklist.
        if (ProjectService.Shared?.SaveRow() is { } saveProject) list.Add(saveProject);

        if (window is not null)
        {
            if (MoveToMonitor(actions, window, wm) is { } monitors) list.Add(monitors);
            list.AddRange(WindowState(actions, window, front.IsTopmost));
        }

        list.AddRange(WindowCopies(front.Title, front.ExePath));
        if (front.ExePath is { } exe)
        {
            if (Actions.CanShowInExplorer(exe))
                list.Add(new ResultAction("Open file location", Glyphs.Location, () => { Actions.ShowInExplorer(exe); return Task.CompletedTask; },
                    Detail: exe, Flags: ActionFlags.NoUsage, Id: "window.location"));
        }

        // Close, End task and the administrator rows act on the handle, so they work for unmanaged windows too.
        var any = window ?? front.AsWindow(wm);
        list.AddRange(Window(actions, any, null, new ActionContext(wm, null)).Where(a => a.Id is "window.runAsAdmin"
            or "window.restartAsAdmin" or "window.close" or "window.endTask"));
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
            rows.Add(new ResultAction(title, Glyphs.Monitor, () => actions.MoveWindow(window, name, follow: true),
                Detail: $"ws {shown.Label}", UsageWorkspace: name, Id: "window.monitor.slot",
                Shifted: new ResultAction(title + StayHere, Glyphs.Monitor, () => actions.MoveWindow(window, name, follow: false),
                    UsageWorkspace: name, Id: "window.monitor.slot.stay")));
        }
        return rows.Count == 0 ? null : new ResultAction("Move to monitor", Glyphs.Monitor, null, Children: () => rows,
            Flags: ActionFlags.NoShortcuts, Id: "window.monitor");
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
                Flags: ActionFlags.NoUsage, Id: "explorer.copySelected");
            if (selected is [{ IsFolder: false } file] && Path.IsPathFullyQualified(file.Path))
            {
                if (OpenWith.Shared is { } openWith) yield return openWith.Menu(file.Path);
                if (Runnable.Contains(Path.GetExtension(file.Path), StringComparer.OrdinalIgnoreCase))
                    yield return new ResultAction("Run as administrator", AdminGlyph, () => Actions.RunFileAsAdmin(file.Path),
                        Detail: Path.GetFileName(file.Path), Shortcut: KeyChord.CtrlShiftEnter, Id: "file.runAsAdmin");
            }
            var local = paths.Where(Path.IsPathFullyQualified).ToList();
            if (vsCode && local.Count > 0)
                yield return new ResultAction(local.Count == 1 ? "Open selected in VS Code" : $"Open {local.Count} selected in VS Code",
                    VsCodeGlyph, () => { Actions.OpenInVsCode(local); return Task.CompletedTask; },
                    Detail: local.Count == 1 ? Path.GetFileName(local[0].TrimEnd('\\')) : null, Id: "explorer.vsCodeSelected");
        }

        var folder = explorer.Folder;
        bool fileSystem = !explorer.IsShellOnly && Path.IsPathFullyQualified(folder);
        // Browsing needs GlazeIndex, which indexes local drives only: not for a share or a shell location.
        if (fileSystem && !explorer.IsNetwork)
            yield return new ResultAction("Search inside this folder", Glyphs.Search, null, Detail: folder,
                Glance: "Search inside this folder", Flags: ActionFlags.NoUsage, Id: "explorer.searchIn", BrowseFolder: folder);
        if (fileSystem && !explorer.IsNetwork) yield return ShellMenu(folder, "Open shell here", mainShortcuts: true);
        if (!explorer.IsShellOnly) yield return CopyPath(folder) with { Title = "Copy folder path", Id = "explorer.copyFolder" };
        // A second window on the same folder; with focus back on the first, GlazeWM tiles it next to it.
        yield return new ResultAction("Duplicate this folder", "\uE8F4", () => { Actions.OpenShellItem(folder); return Task.CompletedTask; },
            Detail: explorer.Name.Length > 0 ? explorer.Name : folder, Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus,
            Id: "explorer.duplicate");
        if (vsCode && fileSystem)
            yield return new ResultAction("Open folder in VS Code", VsCodeGlyph, () => { Actions.OpenInVsCode([folder]); return Task.CompletedTask; },
                Detail: folder, Id: "explorer.vsCodeFolder");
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
        // shell.default: the chosen one first, so its row gets Ctrl+↵ and Ctrl+Shift+C.
        var first = PreferredShell() switch
        {
            ShellSettings.PowerShell => Actions.ShellKind.PowerShell,
            ShellSettings.Cmd => Actions.ShellKind.Cmd,
            _ => (Actions.ShellKind?)null,
        };
        if (first is { } preferred && shells.FindIndex(s => s.Kind == preferred) is > 0 and var at)
        {
            var chosen = shells[at];
            shells.RemoveAt(at);
            shells.Insert(0, chosen);
        }

        var rows = new List<ResultAction>(shells.Count * 2);
        for (int i = 0; i < shells.Count; i++)
        {
            var (name, kind) = shells[i];
            bool main = mainShortcuts && i == 0;
            var admin = new ResultAction($"{name} as administrator", AdminGlyph,
                () => Actions.OpenShell(folder, kind, admin: true), Shortcut: main ? KeyChord.CtrlShiftEnter : null, Id: "shell.admin");
            rows.Add(new ResultAction(name, TerminalGlyph, () => Actions.OpenShell(folder, kind, admin: false),
                Shortcut: main ? KeyChord.CtrlEnter : null, Shifted: admin with { Shortcut = null }, Id: "shell.open",
                AlsoShortcut: i == 0 ? Chords.Shell : null));
            rows.Add(admin);
        }
        return new ResultAction(title, TerminalGlyph, null, Children: () => rows,
            Detail: mainShortcuts ? null : folder, Id: "shell.menu");
    }

    /// <summary><c>shell.default</c> (set by the app; tests leave the default order).</summary>
    internal static Func<string> PreferredShell { get; set; } = () => ShellSettings.Auto;

    /// <summary>Actions for a folder from the file index: open, a shell in it (Ctrl+Enter, elevated with Ctrl+Shift+Enter).</summary>
    public static IReadOnlyList<ResultAction> Folder(string path, bool excluded = false) =>
    [
        OpenFolder("Open", path, () => Actions.OpenPath(path)),
        .. FolderWith(path),
        ShellMenu(path, "Open shell here", mainShortcuts: true),
        ShowInFolder(path),
        CopyPath(path),
        IndexExclusion(path, excluded),
    ];

    /// <summary>"Open folder with ›" (<see cref="OpenWith.FolderMenu"/>) for a folder on this PC; none in tests without it.</summary>
    internal static IEnumerable<ResultAction> FolderWith(string path) =>
        OpenWith.Shared is { } openWith && Path.IsPathFullyQualified(path) ? [openWith.FolderMenu(path)] : [];

    /// <summary>What "@N" opens for a result that isn't an app: a new window where the result has that variant (a favorite,
    /// a folder in Explorer-tab mode, whose own Enter would use a window that may be elsewhere), else its Enter.</summary>
    internal static ResultAction? OpenTarget(IReadOnlyList<ResultAction> own)
    {
        string[] newWindow = ["favorite.newWindow", "folder.newWindow"];
        return own.FirstOrDefault(a => a.Id is { } id && newWindow.Contains(id) && a.Run is not null)
            ?? (own.Count > 0 && own[0].Shifted is { Id: { } shifted, Run: not null } variant && newWindow.Contains(shifted) ? variant : null)
            ?? (own.Count > 0 && !own[0].IsInert && own[0].Run is not null ? own[0] : null);
    }

    /// <summary>Open on workspace N (Enter follows it there; Shift+Enter stays here and sends its window there).</summary>
    internal static ResultAction OpenOnWorkspace(Actions actions, WmSnapshot wm, string target, Func<Task> open, string? process)
    {
        var label = wm.LabelFor(target);
        return new ResultAction($"Open on workspace {label}", Glyphs.Move, () => actions.OpenOn(target, follow: true, open, process),
            UsageWorkspace: target, Glance: $"Open on ws {label}", Id: "open.onTarget",
            Shifted: new ResultAction($"Open on workspace {label}{StayHere}", Glyphs.Move, () => actions.OpenOn(target, follow: false, open, process),
                UsageWorkspace: target, Id: "open.onTarget.stay"));
    }

    /// <summary>A known folder (Downloads, Documents…): opened as a shell item (it may be redirected), plus what an
    /// indexed folder has when it's a real path: a shell in it (not on a network share), its location and Copy path.</summary>
    public static IReadOnlyList<ResultAction> KnownFolder(string path)
    {
        var list = new List<ResultAction>(5) { OpenFolder("Open", path, () => Actions.OpenShellItem(path)) };
        if (!Path.IsPathFullyQualified(path)) return list;
        list.AddRange(FolderWith(path));
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) list.Add(ShellMenu(path, "Open shell here", mainShortcuts: true));
        list.Add(ShowInFolder(path));
        list.Add(CopyPath(path));
        return list;
    }

    /// <summary>
    /// A folder result's Enter. With <c>folders.openIn = tab</c> (<see cref="ExplorerFolders"/>) it switches to an Explorer
    /// tab showing the folder or opens a new tab, and Shift+Enter runs <paramref name="openWindow"/>; otherwise it is
    /// <paramref name="openWindow"/>, a new Explorer window, exactly as before (no Shift variant, so Shift+Enter does the same).
    /// </summary>
    public static ResultAction OpenFolder(string title, string path, Action openWindow) =>
        ExplorerFolders.Shared is { OpenInTab: true } folders
            ? new(title, FolderGlyph, () => folders.OpenAsync(path, openWindow), Id: "folder.open",
                Shifted: new("Open in new window", FolderGlyph, () => { openWindow(); return Task.CompletedTask; }, Id: "folder.newWindow"))
            : new(title, FolderGlyph, () => { openWindow(); return Task.CompletedTask; }, Id: "folder.open");

    private const string FolderGlyph = Glyphs.Folder;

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
        Task MoveTo(string workspace, bool follow) =>
            follow ? actions.MoveTab(host, workspace, selectTab) : actions.MoveWindow(host, workspace, follow: false);
        var list = new List<ResultAction>(5);
        if (ctx.TargetWorkspace is { } target)
        {
            // "@N": its window goes to workspace N and the tab is selected there; Shift stays here.
            var label = ctx.Wm.LabelFor(target);
            list.Add(new ResultAction($"{moveTitle} {label}", Glyphs.Move, () => MoveTo(target, true), Detail: detail,
                UsageWorkspace: target, Glance: $"Move to ws {label}", Id: "tab.moveToTarget",
                Shifted: new ResultAction($"{moveTitle} {label}{StayHere}", Glyphs.Move, () => MoveTo(target, false), UsageWorkspace: target,
                    Id: "tab.moveToTarget.stay")));
        }
        list.Add(new("Switch to tab", glyph, switchTo,
            Glance: bringHere is not null ? $"Switch to tab · ws {ctx.Wm.LabelFor(host.WorkspaceName)}" : null, Id: "tab.switch"));
        if (bringHere is not null)
            list.Add(new ResultAction("Bring window to this workspace", Glyphs.Bring, () => actions.MoveTab(host, bringHere, selectTab),
                Detail: detail, UsageWorkspace: bringHere, Id: "tab.bringHere"));
        // Ctrl+1‒9 move its window as on a window result (and select the tab there); Shift stays here.
        list.Add(new ResultAction(moveTitle, Glyphs.Move, null, Detail: detail, Hint: "Ctrl+1‒9", Id: "tab.moveTo",
            Children: () => WorkspaceSlots(ctx.Wm, moveTitle, host.WorkspaceName, MoveTo)) { MoveSource = host });
        if (url is not null)
            list.Add(new ResultAction(inferredUrl ? "Copy URL (guessed from History)" : "Copy URL", Glyphs.Copy,
                () => { Actions.CopyText(url); return Task.CompletedTask; }, Detail: url, Flags: ActionFlags.NoUsage, Id: "tab.copyUrl"));
        return list;
    }

    /// <summary>An Explorer tab also has shell and Copy path actions for its folder.</summary>
    public static IReadOnlyList<ResultAction> ExplorerTab(Actions actions, WmWindow host, ActionContext ctx, ExplorerTab tab,
        Func<Task> switchTo, Func<Task> selectTab)
    {
        var list = Tab(actions, host, ctx, "\uE8A7", switchTo, selectTab);
        // Another Explorer window on the same folder (the # list's Duplicate this folder), as folder results have.
        list.Add(new ResultAction("Open in new window", FolderGlyph, () => { Actions.OpenShellItem(tab.Path); return Task.CompletedTask; },
            Flags: ActionFlags.NoUsage, Id: "folder.newWindow"));
        if (!tab.IsShellOnly && !tab.IsNetwork && Path.IsPathFullyQualified(tab.Path))
        {
            list.AddRange(FolderWith(tab.Path));
            list.Add(ShellMenu(tab.Path, "Open shell here", mainShortcuts: true));
        }
        if (!tab.IsShellOnly) list.Add(CopyPath(tab.Path));
        return list;
    }

    /// <summary>Hides a folder from file search (its size still counts), or brings it back; GlazeIndex's <c>exclude</c>
    /// request, which any signed-in user may send. Excluding asks for a second Enter.</summary>
    private static ResultAction IndexExclusion(string path, bool excluded) => excluded
        ? new("Include in the index again", "\uE8FB", () => IndexClient.Shared.ExcludeAsync(path, false),
            Detail: "search finds its contents again", Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus, Id: "index.include")
        : new("Exclude from the index", "\uE8D8", () => IndexClient.Shared.ExcludeAsync(path, true),
            Detail: "search skips it; its size still counts",
            ConfirmTitle: ConfirmText.Again($"hide {Path.GetFileName(path.TrimEnd('\\'))} from file search"),
            Flags: ActionFlags.Confirm | ActionFlags.NoUsage | ActionFlags.RestoreFocus, Id: "index.exclude");

    /// <summary>Actions for a file from the file index: open (or the user's Enter app, see <see cref="OpenWith"/>), its
    /// folder in Explorer (Ctrl+Enter), Open with ›, run elevated (Ctrl+Shift+Enter, programs only), and a shell in its
    /// folder, normal and elevated.</summary>
    public static IReadOnlyList<ResultAction> File(string path)
    {
        var open = new ResultAction("Open", Glyphs.Open, () => { Actions.OpenPath(path); return Task.CompletedTask; }, Id: "file.open");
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
            list.Add(new("Run as administrator", AdminGlyph, () => Actions.RunFileAsAdmin(path), Shortcut: KeyChord.CtrlShiftEnter, Id: "file.runAsAdmin"));
        list.Add(ShellMenu(folder, "Open shell in its folder", mainShortcuts: false));
        list.Add(CopyPath(path));
        list.Add(CopyName(path));
        return list;
    }

    internal static ResultAction ShowInFolder(string path) =>
        new("Open file location", Glyphs.Location, () => { Actions.ShowInExplorer(path); return Task.CompletedTask; }, Detail: Path.GetDirectoryName(path),
            Id: "path.location");

    internal static ResultAction CopyPath(string path) =>
        new("Copy path", CopyGlyph, () => { Actions.CopyText(path); return Task.CompletedTask; }, Detail: path, Flags: ActionFlags.NoUsage,
            Id: "path.copy");

    /// <summary>Copy name: the file's name with its extension.</summary>
    internal static ResultAction CopyName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return new("Copy name", CopyGlyph, () => { Actions.CopyText(name); return Task.CompletedTask; }, Detail: name, Flags: ActionFlags.NoUsage,
            Id: "path.copyName");
    }

    /// <summary>A result with one thing to do.</summary>
    public static Func<ActionContext, IReadOnlyList<ResultAction>> Single(string title, string glyph, Func<Task> run) =>
        _ => [new ResultAction(title, glyph, run)];

    /// <summary>A result's own actions followed by its alias actions.</summary>
    public static Func<ActionContext, IReadOnlyList<ResultAction>> WithAliases(AliasBook book, string target, string title,
        Func<ActionContext, IReadOnlyList<ResultAction>> actions) =>
        ctx => [.. actions(ctx), .. Aliases(book, target, title)];

    private const string AliasGlyph = Glyphs.Alias;

    /// <summary>"Add alias…" (a text-entry level), and "Aliases ›" to remove one when the result has any.</summary>
    public static IReadOnlyList<ResultAction> Aliases(AliasBook book, string target, string title)
    {
        var list = new List<ResultAction>(2)
        {
            new("Add alias…", AliasGlyph, null, Flags: ActionFlags.NoUsage, Id: "alias.add",
                Input: text => AliasInput(book, target, title, text),
                InputPlaceholder: $"Alias for {title}, ↵ saves"),
        };
        var existing = book.AliasesFor(target);
        if (existing.Count > 0)
        {
            list.Add(new ResultAction("Aliases", AliasGlyph, null, Detail: string.Join(", ", existing), Id: "alias.menu",
                Children: () => book.AliasesFor(target).Select(alias => new ResultAction(
                    $"Remove alias “{alias}”", Glyphs.Remove, () => { book.Remove(alias); return Task.CompletedTask; },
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

    private static ResultAction Inert(string title) => new(title, Glyphs.Info, null, Flags: ActionFlags.Disabled);
}
