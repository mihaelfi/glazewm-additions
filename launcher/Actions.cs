using System.Diagnostics;

namespace GlazeLauncher;

/// <summary>The things result actions do: launch, focus, move, close, or run a command.</summary>
internal sealed partial class Actions
{
    private static readonly TimeSpan PendingTimeout = TimeSpan.FromSeconds(15);

    private readonly GlazeClient _glaze;
    private readonly UsageStore _usage;
    private readonly WindowIdentity _identity;
    private readonly List<PendingLaunch> _pending = [];

    /// <summary>A launch whose next new window goes to <paramref name="Workspace"/>: the first one <paramref name="Matches"/>.</summary>
    private sealed record PendingLaunch(Func<WmWindow, bool> Matches, string What, string Workspace, bool Follow, DateTime Deadline);

    public Actions(GlazeClient glaze, UsageStore usage, WindowIdentity identity)
    {
        _glaze = glaze;
        _usage = usage;
        _identity = identity;
        _glaze.WindowManaged += OnWindowManaged;
    }

    public event Action<string>? InternalCommand;

    /// <summary>Open another / Restart as administrator on window results; null (tests) leaves those rows out.</summary>
    public WindowElevation? Elevation { get; set; }

    /// <summary>Windows their app hid (tray apps); null (tests) shows none.</summary>
    public HiddenWindows? Hidden { get; set; }

    private static readonly TimeSpan ShowTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Shows a window its app hid, as the app's tray icon would. GlazeWM manages it again (on the focused workspace);
    /// once it has, it gets the usual focus. A window GlazeWM doesn't take within a second is brought to the front as is.
    /// </summary>
    public async Task ShowHiddenWindow(WmWindow w)
    {
        var states = Hidden?.States ?? Win32WindowStates.Instance;
        Hidden?.Forget(w.Handle);
        if (!states.Exists(w.Handle)) { Log.Info($"show window: {w.ProcessName} 0x{w.Handle:X} is gone"); ActionOutcome.Fail(); return; }

        var managed = new TaskCompletionSource<WmWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnManaged(WmWindow window) { if (window.Handle == w.Handle) managed.TrySetResult(window); }
        _glaze.WindowManaged += OnManaged;
        try
        {
            states.Show(w.Handle);
            Log.Info($"showed hidden window {w.ProcessName} 0x{w.Handle:X}");
            if (_glaze.IsConnected)
            {
                try
                {
                    await FocusWindow(await managed.Task.WaitAsync(ShowTimeout));
                    return;
                }
                catch (TimeoutException) { Log.Info($"show window: GlazeWM didn't manage 0x{w.Handle:X}; bringing it to the front"); }
            }
        }
        finally { _glaze.WindowManaged -= OnManaged; }
        Native.ForceForeground(new IntPtr(w.Handle));
    }

    /// <summary>Runs one of a result's actions, then records the pick (<paramref name="where"/>: the query, scope and rank it
    /// was picked at, for the learned order and the pick log) only when it worked: an action that throws, or that was
    /// declined or found its target gone (<see cref="ActionOutcome"/>), teaches nothing.</summary>
    public async Task<RunOutcome> Run(ResultItem item, ResultAction action, WmSnapshot wm, PickContext? where = null)
    {
        if (action.Run is null) return RunOutcome.Cancelled;
        Log.Info($"action {item.Kind}");
        var result = await Attempt(item, action);
        if (result == RunOutcome.Succeeded) Commit(item, action, wm, where);
        return result;
    }

    internal enum RunOutcome { Succeeded, Cancelled, Failed }

    private static async Task<RunOutcome> Attempt(ResultItem item, ResultAction action)
    {
        var outcome = ActionOutcome.Begin();
        try
        {
            await action.Run!();
        }
        catch (OperationCanceledException)
        {
            Log.Info($"action {item.Kind}: cancelled");
            return RunOutcome.Cancelled;
        }
        catch (Exception e)
        {
            Log.Info($"action {item.Kind} failed ({e.GetType().Name})");
            return RunOutcome.Failed;
        }
        if (outcome.Declined) { Log.Info($"action {item.Kind}: declined, not counted"); return RunOutcome.Cancelled; }
        if (outcome.Failed) { Log.Info($"action {item.Kind}: didn't work, not counted"); return RunOutcome.Failed; }
        return RunOutcome.Succeeded;
    }

    /// <summary>Runs an action the launcher waits for (<see cref="ActionFlags.WaitForReply"/>). Returns the message to show
    /// when it failed, else null; the window records the pick (<see cref="Commit"/>) once its follow-up worked too.</summary>
    public async Task<string?> RunWaiting(ResultItem item, ResultAction action, WmSnapshot wm, PickContext? where = null)
    {
        if (action.Run is null) return null;
        Log.Info($"action {item.Kind}");
        var outcome = ActionOutcome.Begin();
        try { await action.Run(); }
        catch (ActionFailedException e) { return e.Message; }
        catch (Exception e)
        {
            Log.Info($"action {item.Kind} failed ({e.GetType().Name})");
            return "That didn't work (see launcher.log)";
        }
        return outcome.Failed ? "That didn't work (see launcher.log)" : null;
    }

    /// <summary>Records a pick of an action that worked (not for <see cref="ActionFlags.NoUsage"/>); an action from a row
    /// combined into this one counts for that row (<see cref="ResultAction.CreditTo"/>).</summary>
    public void Commit(ResultItem item, ResultAction action, WmSnapshot wm, PickContext? where)
    {
        if (item.NoHistory || action.CreditTo?.NoHistory == true) return;
        if (action.Run is null || action.Flags.HasFlag(ActionFlags.NoUsage)) return;
        var credited = action.CreditTo ?? item;
        Record(credited, action, wm, where);
        try { Committed?.Invoke(credited, where); }
        catch (Exception e) { Log.Error("after a pick", e); }
    }

    /// <summary>A pick was recorded (<see cref="Commit"/>): the result and where it was picked (recent searches).</summary>
    public event Action<ResultItem, PickContext?>? Committed;

    private void Record(ResultItem item, ResultAction action, WmSnapshot wm, PickContext? where) =>
        _usage.Record(new Pick(item.ItemKey, item.GroupKey, item.Kind ?? Ranking.KindOf(item.UsageKey),
            action.UsageWorkspace ?? wm.FocusedWorkspace?.Name), where);

    /// <summary>Focuses an app's open window; repeated use cycles through its windows (<see cref="NextAppWindow"/>).</summary>
    public Task FocusOrCycle(IReadOnlyList<WmWindow> runningWindows, WmSnapshot wm) =>
        FocusWindow(NextAppWindow(runningWindows, wm));

    /// <summary>
    /// The app's window Enter focuses: its windows form a fixed ring (workspace number, then workspace name, then GlazeWM's
    /// window id and handle), so whatever order GlazeWM lists them in and wherever the focus moved, repeated use visits each
    /// once per round. With one of them focused, the next in the ring (wrapping); with none, the first one on the current
    /// workspace, else the first in the ring. Pure: previewing it doesn't move the cycle on.
    /// </summary>
    internal static WmWindow NextAppWindow(IReadOnlyList<WmWindow> runningWindows, WmSnapshot wm)
    {
        if (runningWindows.Count == 1) return runningWindows[0];
        var ring = runningWindows
            .OrderBy(w => WorkspaceNumber(w.WorkspaceName))
            .ThenBy(w => w.WorkspaceName ?? "\uFFFF", StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.Id, StringComparer.Ordinal)
            .ThenBy(w => w.Handle)
            .ToList();
        int focused = ring.FindIndex(w => w.HasFocus);
        if (focused >= 0) return ring[(focused + 1) % ring.Count];
        var here = wm.FocusedWorkspace?.Name;
        return ring.FirstOrDefault(w => here is not null && w.WorkspaceName == here) ?? ring[0];
    }

    /// <summary>A workspace's number for ordering; names that aren't numbers come after every number.</summary>
    private static long WorkspaceNumber(string? name) => long.TryParse(name, out long n) ? n : long.MaxValue;

    /// <summary>Starts the app and sends its next new window to a workspace.</summary>
    public async Task LaunchOn(AppEntry app, string workspace, bool follow, bool requireFree = false)
    {
        var before = _glaze.Snapshot;
        var existing = requireFree ? before.Windows.Select(w => w.Handle).ToHashSet() : null;
        bool IsApp(WmWindow w) =>
            (existing is null || !existing.Contains(w.Handle)) &&
            (app.MatchIds.Overlaps(_identity.For(w)) || (TerminalShells.For(w)?.Ids is { } shell && app.MatchIds.Overlaps(shell)));
        var pending = new PendingLaunch(IsApp, app.Name, workspace, follow, DateTime.UtcNow + PendingTimeout);
        lock (_pending)
        {
            if (requireFree && (!_glaze.IsConnected || !FreeWorkspaces.Available(before, workspace) || Reserved(workspace)))
                throw new ActionFailedException("The workspace is no longer free");
            _pending.RemoveAll(p => p.Deadline < DateTime.UtcNow);
            _pending.Add(pending);
        }
        try
        {
            // Following: switch first. The pending move also handles slow starts and focus changes.
            if (follow && _glaze.IsConnected)
            {
                bool focused = await TryCommand($"focus --workspace {workspace}");
                if (requireFree && !focused) throw new ActionFailedException("Could not switch to the free workspace");
            }
            if (requireFree && !_glaze.IsConnected) throw new ActionFailedException("GlazeWM disconnected");
            Launch(app);
        }
        catch
        {
            lock (_pending) _pending.Remove(pending);
            throw;
        }
    }

    /// <summary>
    /// Opens anything else on a workspace (a file, a folder, a favorite): following, switches there first so its window
    /// opens in place; staying, opens it here and sends its new window there. The new window is the next one from
    /// <paramref name="process"/> (the program that opens it; null: the next new window, so only when staying).
    /// </summary>
    public async Task OpenOn(string workspace, bool follow, Func<Task> open, string? process)
    {
        if (!follow || process is not null)
        {
            bool Matches(WmWindow w) => process is null || string.Equals(w.ProcessName, process, StringComparison.OrdinalIgnoreCase);
            lock (_pending) _pending.Add(new PendingLaunch(Matches, process ?? "the next window", workspace, follow, DateTime.UtcNow + PendingTimeout));
        }
        if (follow && _glaze.IsConnected) await TryCommand($"focus --workspace {workspace}");
        await open();
    }

    internal Action<string> OpenApplication { get; init; } = OpenShellItem;

    public void Launch(AppEntry app)
    {
        Log.Info("launch app");
        OpenApplication(app.IconPath);
    }

    internal const int ErrorCancelled = 1223; // ERROR_CANCELLED: the UAC prompt was declined

    /// <summary>
    /// Starts the app elevated, like the Start menu's "Run as administrator": ShellExecute's "runas" on the AppsFolder
    /// item, which runs the Start menu shortcut with its arguments and works for desktop-bridge packaged apps too. A Win32
    /// app whose item refuses the verb falls back to its target. Off the UI thread, because ShellExecute only returns once
    /// the UAC prompt is answered, and the supervisor ends a launcher whose UI doesn't respond for about 11 s.
    /// A declined prompt is not an error.
    /// </summary>
    public Task RunAsAdmin(AppEntry app) => Task.Run(() =>
    {
        Log.Info("run app as administrator");
        int error = TryRunAs(app.IconPath);
        if (error != 0 && error != ErrorCancelled && !app.IsPackaged && app.TargetPath is { } target && Path.IsPathFullyQualified(target))
        {
            Log.Info($"run as administrator: AppsFolder item refused (error {error}); trying fallback");
            error = TryRunAs(target);
        }
        if (error == ErrorCancelled) { Log.Info("run app as administrator: UAC prompt cancelled"); ActionOutcome.Decline(); }
        else if (error != 0) throw new System.ComponentModel.Win32Exception(error);
    });

    /// <summary>ShellExecute "runas"; returns the Win32 error, 0 on success (<see cref="ErrorCancelled"/>: the prompt was
    /// declined). .NET runs it on an STA thread of its own; it returns once the UAC prompt is answered.</summary>
    internal static int TryRunAs(string path, string arguments = "", string? workingDirectory = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            })?.Dispose();
            return 0;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return e.NativeErrorCode;
        }
    }

    public static void OpenShellItem(string path)
    {
        Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        })?.Dispose();
    }

    // ---- files and folders (GlazeIndex results) ------------------------------------

    internal enum ShellKind { Terminal, PowerShell, Cmd }

    private static readonly Lazy<string?> WindowsTerminalPath = new(() =>
    {
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
        return File.Exists(alias) ? alias : null;
    });

    private static readonly Lazy<string> PowerShellPath = new(() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir.Trim(), "pwsh.exe")).FirstOrDefault(File.Exists) ?? "powershell.exe");

    public static bool HasWindowsTerminal => WindowsTerminalPath.Value is not null;

    public static string PowerShellName =>
        PowerShellPath.Value.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase) ? "PowerShell 7" : "Windows PowerShell";

    /// <summary>Opens a file or folder with its default program (a folder in Explorer).</summary>
    public static void OpenPath(string path)
    {
        Log.Info("open shell item");
        Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            WorkingDirectory = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? "",
        })?.Dispose();
    }

    /// <summary>Starts an executable or script file elevated, in its own folder. A declined prompt is not an error.</summary>
    public static Task RunFileAsAdmin(string path) => Task.Run(() =>
    {
        Log.Info("run item as administrator");
        int error = TryRunAs(path, "", Path.GetDirectoryName(path));
        if (error == ErrorCancelled) { Log.Info("run item as administrator: UAC prompt cancelled"); ActionOutcome.Decline(); }
        else if (error != 0) throw new System.ComponentModel.Win32Exception(error);
    });

    /// <summary>
    /// A terminal, PowerShell or Command Prompt in a folder. Normally the folder is the working directory (no quoting
    /// to get wrong); elevated processes ignore that, so then the folder goes on the command line.
    /// </summary>
    public static Task OpenShell(string folder, ShellKind kind, bool admin)
    {
        var (exe, arguments) = kind switch
        {
            ShellKind.Terminal => (WindowsTerminalPath.Value ?? "wt.exe", admin ? "-d " + QuoteArgument(folder) : "-d ."),
            ShellKind.PowerShell => (PowerShellPath.Value,
                admin ? $"-NoExit -Command \"Set-Location -LiteralPath '{folder.Replace("'", "''")}'\"" : "-NoExit"),
            _ => ("cmd.exe", admin ? $"/k cd /d \"{folder}\"" : ""),
        };
        Log.Info($"open {kind}{(admin ? " as administrator" : "")}");
        if (!admin)
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, WorkingDirectory = folder })?.Dispose();
            return Task.CompletedTask;
        }
        return Task.Run(() =>
        {
            int error = TryRunAs(exe, arguments, folder);
            if (error == ErrorCancelled) { Log.Info($"open {kind} as administrator: UAC prompt cancelled"); ActionOutcome.Decline(); }
            else if (error != 0) throw new System.ComponentModel.Win32Exception(error);
        });
    }

    /// <summary>Quotes one argument for the usual (CommandLineToArgvW) rules: backslashes before the closing quote are doubled.</summary>
    private static string QuoteArgument(string value)
    {
        int trailing = value.Length - value.TrimEnd('\\').Length;
        return "\"" + value + new string('\\', trailing) + "\"";
    }

    public static void CopyText(string text) => ClipboardRetry.Set(() => System.Windows.Clipboard.SetText(text));

    /// <summary>Copies text marked private, as password managers do: clipboard history (the launcher's and Windows') and
    /// cloud clipboard leave it out (<c>ExcludeClipboardContentFromMonitorProcessing</c>, <c>CanIncludeInClipboardHistory</c>
    /// and <c>CanUploadToCloudClipboard</c> = 0).</summary>
    public static void CopyPrivateText(string text)
    {
        var data = new System.Windows.DataObject();
        data.SetText(text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
        ClipboardRetry.Set(() => System.Windows.Clipboard.SetDataObject(data, copy: true));
    }

    /// <summary>Moves a window to a workspace; following switches there and focuses it.
    /// Returns true if the move succeeds or the window is already there.</summary>
    public async Task<bool> MoveWindow(WmWindow w, string workspace, bool follow)
    {
        bool moved = false;
        if (workspace != w.WorkspaceName) moved = await TryCommand($"move --workspace {workspace}", w.Id);
        if (follow) await FocusWindow(w, moved ? workspace : null);
        return moved || workspace == w.WorkspaceName;
    }

    /// <summary>Moves the tab's original managed window, follows it, then selects the tab inside it.</summary>
    public async Task MoveTab(WmWindow host, string workspace, Func<Task> selectTab)
    {
        var current = _glaze.Snapshot.Windows.FirstOrDefault(w => w.Id == host.Id && w.Handle == host.Handle);
        if (!_glaze.IsConnected || current is null)
        {
            Log.Info($"move tab: window {host.Id} is no longer managed");
            return;
        }
        if (!await MoveWindow(current, workspace, follow: false)) return;
        await FocusWindow(current, workspace);
        await selectTab();
    }

    /// <summary>Asks the window to close, as its close button would (the app may ask to save).</summary>
    public async Task CloseWindow(WmWindow w)
    {
        if (w.Id.Length > 0 && _glaze.IsConnected && await TryCommand("close", w.Id)) return;
        var hwnd = new IntPtr(w.Handle);
        if (Native.IsWindow(hwnd)) Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    // ---- the window in front (GlazeWM commands on it by ID, without focusing it) ---------------

    public bool IsConnected => _glaze.IsConnected;

    /// <summary>Tiling ↔ floating (centred when it starts floating).</summary>
    public Task ToggleFloating(WmWindow w) => TryCommand("toggle-floating --centered", w.Id);

    public Task ToggleFullscreen(WmWindow w) => TryCommand("toggle-fullscreen", w.Id);

    public Task Minimize(WmWindow w) => TryCommand("set-minimized", w.Id);

    /// <summary>Keeps the window above the others; GlazeWM does that for floating windows, so it floats. Off leaves it
    /// floating. (The value needs the <c>=</c>: GlazeWM's flag takes it only that way.)</summary>
    public Task SetShownOnTop(WmWindow w, bool on) => TryCommand($"set-floating --shown-on-top={(on ? "true" : "false")}", w.Id);

    /// <summary>VS Code's <c>Code.exe</c>, or null when it isn't installed (tests replace it).</summary>
    internal static Func<string?> FindVsCode = InstalledVsCode;

    private static string? InstalledVsCode() => VsCodePath.Value;

    private static readonly Lazy<string?> VsCodePath = new(() =>
    {
        string[] installs =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft VS Code\Code.exe"),
        ];
        if (installs.FirstOrDefault(File.Exists) is { } installed) return installed;
        // A portable or custom install puts its bin folder (code.cmd) on PATH, next to Code.exe's folder.
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (!File.Exists(Path.Combine(dir.Trim(), "code.cmd"))) continue;
                var exe = Path.GetFullPath(Path.Combine(dir.Trim(), "..", "Code.exe"));
                if (File.Exists(exe)) return exe;
            }
            catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { }
        }
        return null;
    });

    /// <summary>Opens folders or files in VS Code (a folder as its workspace). ShellExecute, so no handles are inherited.</summary>
    public static void OpenInVsCode(IReadOnlyList<string> paths)
    {
        if (FindVsCode() is not { } code || paths.Count == 0) return;
        Log.Info($"open in VS Code: {paths.Count} path(s)");
        Process.Start(new ProcessStartInfo(code, string.Join(" ", paths.Select(QuoteArgument)))
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        })?.Dispose();
    }

    /// <summary>Ends the window's process, like Task Manager's End task.</summary>
    public void EndTask(WmWindow w)
    {
        var hwnd = new IntPtr(w.Handle);
        if (!Native.IsWindow(hwnd)) { Log.Info($"end task: window {w.Id} is gone"); return; }
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) { Log.Info($"end task: refused for pid {pid}"); return; }
        try
        {
            using var process = Process.GetProcessById((int)pid);
            Log.Info($"end task: {process.ProcessName} (pid {pid})");
            process.Kill();
        }
        catch (Exception e)
        {
            // Elevated processes can't be opened from here; that's expected.
            Log.Info($"end task: pid {pid} failed: {e.Message}");
        }
    }

    /// <summary>A full file path outside WindowsApps: Explorer can't select items in packaged apps' folders.
    /// No disk access, because the footer builds actions on every selection change.</summary>
    public static bool CanShowInExplorer(string path) =>
        Path.IsPathFullyQualified(path) && !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens Explorer with the file selected. ShellExecute, so no handles are inherited.</summary>
    public static void ShowInExplorer(string path)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
    }

    public async Task FocusWindow(WmWindow w, string? destination = null)
    {
        var hwnd = new IntPtr(w.Handle);
        if (_glaze.IsConnected)
        {
            var snapshot = _glaze.Snapshot;
            var workspace = destination
                ?? snapshot.Windows.FirstOrDefault(window => window.Id == w.Id)?.WorkspaceName
                ?? w.WorkspaceName;

            // Focus by ID changes GlazeWM's focus order but doesn't redraw hidden workspaces.
            if (workspace is not null && !snapshot.Workspaces.Any(ws => ws.Name == workspace && ws.IsDisplayed))
                await TryCommand($"focus --workspace {workspace}");

            // Focus by ID leaves a minimized window minimized, so the workspace looks empty.
            // Restore it after the switch, so it reappears on a displayed workspace, and wait until
            // GlazeWM has seen the restore: focusing a window it still thinks is minimized leaves
            // GlazeWM's focus on the previous window.
            if (RestoreIfMinimized(hwnd)) await WaitUntilNotMinimized(w.Id);

            if (await TryCommand($"focus --container-id {w.Id}")) return;
        }
        RestoreIfMinimized(hwnd);
        Native.ForceForeground(hwnd);
    }

    /// <summary>Restores a minimized window. GlazeWM sees the restore and returns the window to
    /// its state before it was minimized (tiling or floating).</summary>
    private static bool RestoreIfMinimized(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsIconic(hwnd)) return false;
        Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Log.Info($"restored minimized window 0x{hwnd:X}");
        return true;
    }

    /// <summary>Waits briefly (only after a restore) for GlazeWM to process it.</summary>
    private async Task WaitUntilNotMinimized(string windowId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(600);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await _glaze.WindowStateAsync(windowId) != "minimized") return;
            }
            catch (Exception e)
            {
                Log.Info($"window state query failed: {e.Message}");
                return;
            }
            await Task.Delay(30);
        }
        Log.Info($"GlazeWM still reports window {windowId} as minimized; focusing anyway");
    }

    /// <summary>Switches to a workspace without touching any window.</summary>
    public Task GoToWorkspace(string workspace) => TryCommand($"focus --workspace {workspace}");

    public async Task RunCommand(LauncherCommand c)
    {
        if (c.Internal is not null) { InternalCommand?.Invoke(c.Internal); return; }
        if (c.WmCommand is not null) await TryCommand(c.WmCommand);
    }

    private async Task<bool> TryCommand(string command, string? subject = null)
    {
        try
        {
            await _glaze.RunCommand(command, subject);
            return true;
        }
        catch (Exception e)
        {
            Log.Info($"command '{command}' failed: {e.Message}");
            return false;
        }
    }

    /// <summary>Routes a new window from a pending "@N" launch to its workspace.</summary>
    private void OnWindowManaged(WmWindow w)
    {
        PendingLaunch? match = null;
        lock (_pending)
        {
            var now = DateTime.UtcNow;
            _pending.RemoveAll(p => p.Deadline < now);
            if (_pending.Count == 0) return;
            match = _pending.FirstOrDefault(p => p.Matches(w));
            if (match is not null) _pending.Remove(match);
        }
        if (match is null) return;

        Log.Info($"routing new {w.ProcessName} window ({match.What}) to workspace {match.Workspace}");
        Background.Run("move window to workspace", async () =>
        {
            bool moved = await TryCommand($"move --workspace {match.Workspace}", w.Id);
            if (match.Follow) await FocusWindow(w, moved ? match.Workspace : null);
        });
    }
}
