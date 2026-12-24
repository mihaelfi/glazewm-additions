using System.Text.Json;

namespace GlazeLauncher;

/// <summary>
/// Workspace groups: each monitor owns ten workspaces named "&lt;group&gt;&lt;slot&gt;" (slots 1–9, then 0 on Alt+0). By default group 1 is the
/// Windows primary monitor and the other monitors follow left to right, then top to bottom; with the
/// <c>workspaceOrder</c> setting <c>leftToRight</c>, every monitor (the primary too) goes by position.
/// </summary>
internal static class WorkspaceGroups
{
    /// <summary>Groups declared in GlazeWM's config (11–19 … 61–69).</summary>
    public const int MaxGroups = 6;

    public const string PrimaryFirst = "primaryFirst";
    public const string LeftToRightOrder = "leftToRight";

    /// <summary>Set from the <c>workspaceOrder</c> setting at start and when it changes.</summary>
    public static bool LeftToRight { get; set; }

    /// <summary>Monitor indexes (positions in <see cref="WmSnapshot.Monitors"/>, which are GlazeWM's
    /// <c>bind_to_monitor</c> indexes) in group order: element 0 is group 1.</summary>
    public static List<int> Assign(IReadOnlyList<WmMonitor> monitors) => Enumerable.Range(0, monitors.Count)
        .OrderBy(i => !LeftToRight && monitors[i].IsPrimary ? 0 : 1)
        .ThenBy(i => monitors[i].X)
        .ThenBy(i => monitors[i].Y)
        .Take(MaxGroups)
        .ToList();

    public static int GroupOf(WmSnapshot snapshot, WmMonitor? monitor)
    {
        if (monitor is null) return 1;
        int index = IndexOf(snapshot, monitor);
        int position = index < 0 ? -1 : Assign(snapshot.Monitors).IndexOf(index);
        return position < 0 ? 1 : position + 1;
    }

    public static int IndexOf(WmSnapshot snapshot, WmMonitor monitor)
    {
        for (int i = 0; i < snapshot.Monitors.Count; i++)
            if (snapshot.Monitors[i] == monitor) return i;
        return -1;
    }

    /// <summary>"23" → group 2, slot 3; "20" → group 2, slot 0. Only names inside the declared groups count.</summary>
    public static bool TryParse(string name, out int group, out int slot)
    {
        group = slot = 0;
        if (name.Length != 2 || name[0] < '1' || name[0] > '0' + MaxGroups || name[1] < '0' || name[1] > '9') return false;
        group = name[0] - '0';
        slot = name[1] - '0';
        return true;
    }

    /// <summary>
    /// The monitor the user is working on: the one holding the foreground window, or the one under the
    /// cursor when the desktop or taskbar is in front. GlazeWM's own focused monitor doesn't change when
    /// you click an empty desktop, because its focus follows windows.
    /// </summary>
    public static WmMonitor? TargetMonitor(WmSnapshot snapshot, IntPtr foreground)
    {
        if (snapshot.Monitors.Count <= 1) return snapshot.FocusedMonitor;
        bool desktop = foreground == IntPtr.Zero
            || Native.ClassName(foreground) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
        var origin = Native.MonitorOrigin(desktop ? IntPtr.Zero : foreground);
        return snapshot.Monitors.FirstOrDefault(m => m.X == origin.X && m.Y == origin.Y)
            ?? snapshot.Monitors.FirstOrDefault(m => origin.X >= m.X && origin.X < m.X + m.Width && origin.Y >= m.Y && origin.Y < m.Y + m.Height)
            ?? snapshot.FocusedMonitor;
    }
}

/// <summary>
/// Keeps GlazeWM's workspaces in step with the monitors, and runs the Alt+N keys.
/// <list type="bullet">
/// <item>Writes each group's monitor index into config.yaml (the <c>&amp;groupN_monitor</c> anchors, or each workspace's own
/// <c>bind_to_monitor</c> in a config without them; see <see cref="WorkspaceBindings"/>) and reloads it.</item>
/// <item>Workspaces whose monitor is gone merge into the same slot of group 1 (22 → 12): renamed when that slot
/// is free (keeps the layout), otherwise their windows move. Merged windows are remembered and go back when
/// their monitor returns, unless the user has moved them since.</item>
/// <item>A monitor GlazeWM left without a workspace gets one (nothing can move to it before that).</item>
/// <item>Workspaces on the wrong monitor move to their own monitor as a whole.</item>
/// </list>
/// Runs at connect, after monitor changes (debounced, and only once Windows and GlazeWM agree on the monitor
/// count), after config reloads, and on demand (Ctrl+Alt+R).
/// </summary>
internal sealed class WorkspaceManager
{
    private static readonly TimeSpan MonitorSettleDelay = TimeSpan.FromMilliseconds(1200);
    private const int SettleAttempts = 10;
    /// <summary>Ctrl+Alt+R waits less for Windows and GlazeWM to agree on the monitors, then syncs anyway.</summary>
    private const int ManualSettleAttempts = 3;

    private readonly GlazeClient _glaze;
    private readonly Func<string> _configPath;
    /// <summary>A reload GlazeWM didn't answer in time: the next sync reloads again even if the file is already right.</summary>
    private bool _reloadPending;
    /// <summary>The config problem last logged, so it's logged once rather than on every sync.</summary>
    private string? _configProblem;
    private bool _entriesNoted;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly Timer _syncTimer;
    private readonly string _memoryPath;
    private Dictionary<string, MergedWindow> _merged = [];
    private string? _lastLayout;
    private bool _forceNext;
    /// <summary>Window states from just before a burst of monitor events (the client's snapshot is
    /// refreshed only after the event), so the sync can tell what the display change did to them.</summary>
    private Dictionary<string, string>? _statesBeforeChange;

    /// <summary>A window moved off a workspace whose monitor went away.</summary>
    private sealed record MergedWindow(string Origin, string Target);

    /// <summary>Test seams: the number of monitors Windows reports, and the wait between checks while it differs.</summary>
    internal Func<int> WindowsMonitorCount { get; init; } = () => Native.GetSystemMetrics(Native.SM_CMONITORS);
    internal TimeSpan SettleRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <param name="configPath">GlazeWM's config.yaml (<see cref="KeyCatalog.ConfigPath"/>, which honours
    /// <c>GLAZEWM_CONFIG_PATH</c>, by default).</param>
    /// <param name="memoryPath">Where merged windows are remembered (tests use their own).</param>
    public WorkspaceManager(GlazeClient glaze, Func<string>? configPath = null, string? memoryPath = null)
    {
        _glaze = glaze;
        _configPath = configPath ?? (() => KeyCatalog.ConfigPath);
        _memoryPath = memoryPath ?? Paths.File("workspace-merges.json");
        _syncTimer = new Timer(_ => _ = SyncSafe(), null, Timeout.Infinite, Timeout.Infinite);
        LoadMemory();
        glaze.ConnectionChanged += connected =>
        {
            if (connected) Schedule(TimeSpan.FromMilliseconds(300), force: true);
        };
        glaze.EventReceived += type =>
        {
            if (type.StartsWith("monitor_", StringComparison.Ordinal))
            {
                _statesBeforeChange ??= glaze.Snapshot.Windows.ToDictionary(w => w.Id, w => w.State);
                Schedule(MonitorSettleDelay, force: false);
            }
            else if (type == "user_config_changed") Schedule(TimeSpan.FromMilliseconds(300), force: true);
        };
    }

    // ---- keys ------------------------------------------------------------------

    /// <summary>Alt+N: workspace N in the group of the monitor the user is on.</summary>
    public async Task FocusSlot(int slot)
    {
        var snapshot = _glaze.Snapshot;
        var monitor = WorkspaceGroups.TargetMonitor(snapshot, Native.GetForegroundWindow());
        await TryCommand($"focus --workspace {WorkspaceGroups.GroupOf(snapshot, monitor)}{slot}");
    }

    /// <summary>Alt+Shift+N: move the foreground window to workspace N of its monitor's group and follow it.
    /// With the desktop in front there's no window to move, so it only switches. <paramref name="window"/>: the window to
    /// move instead of the foreground one (the window in front when the launcher opened, while it's open).</summary>
    public async Task MoveToSlot(int slot, IntPtr? window = null)
    {
        var foreground = window ?? Native.GetForegroundWindow();
        var snapshot = _glaze.Snapshot;
        var managed = snapshot.Windows.FirstOrDefault(w => w.Handle == foreground.ToInt64());
        if (managed is null && foreground != IntPtr.Zero && _glaze.IsConnected)
        {
            // A window opened in the last few milliseconds may not be in the snapshot yet.
            try { snapshot = await _glaze.RefreshAsync(); } catch (Exception e) { Log.Info($"snapshot refresh: {e.Message}"); }
            managed = snapshot.Windows.FirstOrDefault(w => w.Handle == foreground.ToInt64());
        }

        var monitor = WorkspaceGroups.TargetMonitor(snapshot, foreground);
        var workspace = $"{WorkspaceGroups.GroupOf(snapshot, monitor)}{slot}";
        if (managed is not null && managed.WorkspaceName != workspace)
            await TryCommand($"move --workspace {workspace}", managed.Id);
        await TryCommand($"focus --workspace {workspace}");
        if (managed is not null) await TryCommand($"focus --container-id {managed.Id}");
    }

    /// <summary>Ctrl+Alt+R (and the settings): sync now, even when Windows and GlazeWM still disagree on the monitors.</summary>
    public Task SyncNow() => SyncSafe(force: true, manual: true);

    // ---- sync ------------------------------------------------------------------

    private void Schedule(TimeSpan delay, bool force)
    {
        if (force) _forceNext = true;
        _syncTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private async Task SyncSafe(bool force = false, bool manual = false)
    {
        force |= _forceNext;
        _forceNext = false;
        if (!_glaze.IsConnected) return;
        await _syncLock.WaitAsync();
        try { await Sync(force, manual); }
        catch (TimeoutException)
        {
            // GlazeWM can stop answering for a few seconds while Windows rearranges the displays.
            Log.Info("workspace sync: GlazeWM didn't answer, retrying in 2 s");
            Schedule(TimeSpan.FromSeconds(2), force: true);
        }
        catch (Exception e) { Log.Error("workspace sync", e); }
        finally { _syncLock.Release(); }
    }

    /// <summary>Seconds after a display change at which window positions are checked (then the watch stops).</summary>
    private static readonly int[] SettleChecks = [1, 2, 3, 5, 8, 13, 20, 30];
    private int _settleWatch;

    /// <summary>
    /// After a display change, Windows and some apps (Jellyfin, a Qt app) move windows back to where they were
    /// on that monitor setup, sometimes many seconds after GlazeWM has laid them out. GlazeWM keeps the right
    /// layout but doesn't put the windows back. For half a minute, compare real positions with GlazeWM's and
    /// redraw when they differ. A few GetWindowRect calls per check; nothing runs once the screens have settled.
    /// </summary>
    private void WatchDisplaySettle()
    {
        int watch = Interlocked.Increment(ref _settleWatch);
        Background.Run("display settle watch", async () =>
        {
            int elapsed = 0;
            foreach (int at in SettleChecks)
            {
                await Task.Delay(TimeSpan.FromSeconds(at - elapsed));
                elapsed = at;
                if (watch != _settleWatch || !_glaze.IsConnected) return; // a newer change started its own watch
                try
                {
                    var stray = StrayWindows(await _glaze.RefreshAsync());
                    if (stray.Count == 0) continue;
                    Log.Info($"display settle (+{at} s): {string.Join(", ", stray)} out of place, redrawing");
                    await TryCommand("wm-redraw");
                }
                catch (Exception e) { Log.Info($"display settle check: {e.Message}"); }
            }
        });
    }

    /// <summary>Tiled windows of displayed workspaces that aren't where GlazeWM put them, and windows of hidden
    /// workspaces that are visible.</summary>
    private static List<string> StrayWindows(WmSnapshot snapshot)
    {
        const int Tolerance = 16; // GetWindowRect includes the invisible resize borders (about 7 px)
        var stray = new List<string>();
        foreach (var window in snapshot.Windows)
        {
            var hwnd = new IntPtr(window.Handle);
            if (window.Shown)
            {
                if (window.State != "tiling" || !Native.GetWindowRect(hwnd, out var rect) || Native.IsIconic(hwnd)) continue;
                if (Math.Abs(rect.Left - window.X) > Tolerance || Math.Abs(rect.Top - window.Y) > Tolerance)
                    stray.Add($"{window.ProcessName} at {rect.Left},{rect.Top} (should be {window.X},{window.Y})");
            }
            else if (window.State != "minimized" && Native.IsWindowVisible(hwnd) && !Native.IsIconic(hwnd) && !Native.IsCloaked(hwnd))
            {
                stray.Add($"{window.ProcessName} visible on hidden workspace {window.WorkspaceName}");
            }
        }
        return stray;
    }

    private async Task Sync(bool force, bool manual = false)
    {
        // Docking changes arrive as a burst; wait until Windows and GlazeWM report the same monitors. Some setups never
        // agree (virtual or mirrored displays): an automatic sync then skips, Ctrl+Alt+R goes ahead with GlazeWM's.
        WmSnapshot snapshot = await _glaze.RefreshAsync();
        for (int attempt = 1; snapshot.Monitors.Count != WindowsMonitorCount(); attempt++)
        {
            if (attempt >= (manual ? ManualSettleAttempts : SettleAttempts))
            {
                if (!manual)
                {
                    Log.Info($"workspace sync skipped: Windows reports {WindowsMonitorCount()} monitors, GlazeWM {snapshot.Monitors.Count}");
                    return;
                }
                Log.Info($"workspace sync: Windows reports {WindowsMonitorCount()} monitors, GlazeWM {snapshot.Monitors.Count}; going ahead with GlazeWM's");
                break;
            }
            await Task.Delay(SettleRetryDelay);
            snapshot = await _glaze.RefreshAsync();
        }

        var statesBefore = _statesBeforeChange;
        _statesBeforeChange = null;

        var layout = string.Join(";", snapshot.Monitors.Select(m => $"{m.X},{m.Y},{m.Width},{m.Height}"));
        if (!force && layout == _lastLayout) return; // monitor_updated also fires for changes that don't matter here
        Log.Info($"workspace sync: monitors {layout}");

        var groups = WorkspaceGroups.Assign(snapshot.Monitors);
        int primary = groups[0];
        var focusedBefore = snapshot.FocusedWorkspace?.Name;

        if (await WriteBindings(groups)) snapshot = await _glaze.RefreshAsync();
        var (merged, emptied) = await MergeOrphans(snapshot, groups, primary);
        if (merged) snapshot = await _glaze.RefreshAsync();
        if (await RestoreReturned(snapshot, groups)) snapshot = await _glaze.RefreshAsync();
        var (opened, current) = await OpenOnEmptyMonitors(snapshot, groups);
        await MoveMisplaced(current, groups);
        if (opened.Count > 0) await LeaveOpened(opened, snapshot, focusedBefore);
        if (statesBefore is not null) await RetileMaximized(await _glaze.RefreshAsync(), statesBefore);
        if (emptied.Count > 0) await RemoveEmptied(emptied, focusedBefore);
        await TryCommand("wm-redraw");
        if (force || statesBefore is not null || layout != _lastLayout) WatchDisplaySettle();

        PruneMemory(await _glaze.RefreshAsync());
        _lastLayout = layout;
    }

    /// <summary>
    /// A display change makes some apps maximize themselves (Chrome does), and GlazeWM takes a maximize as
    /// fullscreen, so the window covers its workspace and new windows tile underneath it. Windows that were
    /// tiling just before the change and are fullscreen now go back to tiling.
    /// </summary>
    private async Task RetileMaximized(WmSnapshot snapshot, Dictionary<string, string> statesBefore)
    {
        foreach (var window in snapshot.Windows)
        {
            if (window.State != "fullscreen" || statesBefore.GetValueOrDefault(window.Id) != "tiling") continue;
            if (await TryCommand("set-tiling", window.Id))
                Log.Info($"re-tiled {window.ProcessName}: it went fullscreen during the display change");
        }
    }

    /// <summary>A merged workspace left empty would stay on the bar: drop them, ending where the user was.</summary>
    private async Task RemoveEmptied(List<string> emptied, string? focusedBefore)
    {
        var snapshot = await _glaze.RefreshAsync();
        var still = emptied.Where(name =>
            snapshot.Workspaces.Any(ws => ws.Name == name) && snapshot.Windows.All(w => w.WorkspaceName != name)).ToList();
        if (still.Count == 0) return;

        var back = focusedBefore ?? snapshot.FocusedWorkspace?.Name;
        if (back is null) return;
        if (still.Contains(back) && WorkspaceGroups.TryParse(back, out _, out int slot)) back = $"1{slot}";
        snapshot = await DropEmpty(snapshot, back, now => !now.Workspaces.Any(ws => still.Contains(ws.Name)));
        var left = still.Where(name => snapshot.Workspaces.Any(ws => ws.Name == name)).ToList();
        Log.Info($"removed emptied workspaces {string.Join(", ", still.Except(left))}"
            + (left.Count > 0 ? $"; still there: {string.Join(", ", left)}" : ""));
    }

    /// <summary>
    /// Focuses <paramref name="workspace"/> until <paramref name="done"/>, or until no empty hidden workspace is left.
    /// GlazeWM removes one of those on each workspace focus: the first it finds, not the one that was left. So visiting
    /// them by name opens ones it has already removed.
    /// </summary>
    private async Task<WmSnapshot> DropEmpty(WmSnapshot snapshot, string workspace, Func<WmSnapshot, bool> done)
    {
        for (int i = 0; i <= WorkspaceGroups.MaxGroups * 10; i++)
        {
            bool focused = snapshot.FocusedWorkspace?.Name == workspace;
            bool droppable = snapshot.Workspaces.Any(ws => !ws.IsDisplayed && IsEmpty(snapshot, ws.Name));
            if (focused && (done(snapshot) || !droppable)) break;
            if (!await TryCommand($"focus --workspace {workspace}")) break;
            snapshot = await _glaze.RefreshAsync();
        }
        return snapshot;
    }

    private static bool IsEmpty(WmSnapshot snapshot, string workspace) => snapshot.Windows.All(w => w.WorkspaceName != workspace);

    /// <summary>Sets each group's monitor index in config.yaml (<see cref="WorkspaceBindings"/>: the <c>&amp;groupN_monitor</c>
    /// anchors, or in a config without them each group workspace's own <c>bind_to_monitor</c>); groups without a
    /// monitor get an unused index. Reloads GlazeWM's config if anything changed. Only a reload GlazeWM refuses puts
    /// the previous file back; one it doesn't answer in time (it can be busy for seconds while the displays change)
    /// keeps the new file and throws <see cref="TimeoutException"/>, so the sync is tried again and reloads then.</summary>
    internal async Task<bool> WriteBindings(List<int> groups)
    {
        var configPath = _configPath();
        string text;
        try { text = await File.ReadAllTextAsync(configPath); }
        catch (Exception e) { Log.Error("read GlazeWM config", e); return false; }

        var result = WorkspaceBindings.Apply(text, groups);
        if (result.Problem is not null)
        {
            // Every sync would hit it again: say it once, until the config changes.
            if (result.Problem != _configProblem) Log.Error(result.Problem);
            _configProblem = result.Problem;
            return false;
        }
        _configProblem = null;
        var updated = result.Text!;
        if (result.Form == WorkspaceBindings.Form.Entries && !_entriesNoted)
        {
            _entriesNoted = true;
            Log.Info("GlazeWM config has no &groupN_monitor anchors; the launcher sets each workspace's bind_to_monitor number instead");
        }
        if (updated == text && !_reloadPending) return false;

        var temp = configPath + ".launcher-tmp";
        if (updated != text)
        {
            if (result.Form == WorkspaceBindings.Form.Entries) BackUpOnce(configPath);
            await File.WriteAllTextAsync(temp, updated, new System.Text.UTF8Encoding(false));
            ReplaceFile(temp, configPath);
        }
        try
        {
            await _glaze.RunCommand("wm-reload-config");
            _reloadPending = false;
            Log.Info($"workspace bindings: {string.Join(" ", groups.Select((m, i) => $"{i + 1}x→monitor {m}"))}");
            return true;
        }
        catch (TimeoutException)
        {
            // No answer is not a refusal: GlazeWM may well have loaded the file. Keep it and reload on the retry.
            _reloadPending = true;
            Log.Info("workspace bindings: GlazeWM didn't answer the config reload; keeping the new config.yaml");
            throw;
        }
        catch (Exception e)
        {
            Log.Info($"command 'wm-reload-config' failed: {e.Message}");
        }

        // GlazeWM rejected the file: put the previous one back.
        _reloadPending = false;
        if (updated == text) return false;
        await File.WriteAllTextAsync(temp, text, new System.Text.UTF8Encoding(false));
        ReplaceFile(temp, configPath);
        await TryCommand("wm-reload-config");
        return false;
    }

    private const string BackupInfix = ".before-workspace-bindings-";

    /// <summary>The first time the launcher edits a config without anchors (a hand-made one, not the generated config), it
    /// keeps a copy next to it, once per file: <c>config.yaml.before-workspace-bindings-&lt;yyyyMMdd-HHmmss&gt;</c>.</summary>
    private static void BackUpOnce(string configPath)
    {
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
            var name = Path.GetFileName(configPath);
            if (Directory.EnumerateFiles(folder, name + BackupInfix + "*").Any()) return;
            var backup = Path.Combine(folder, $"{name}{BackupInfix}{DateTime.Now:yyyyMMdd-HHmmss}");
            File.Copy(configPath, backup);
            Log.Info($"workspace bindings: saved the GlazeWM config as {Path.GetFileName(backup)} before setting its monitor numbers");
        }
        catch (Exception e) { Log.Error("back up GlazeWM config", e); }
    }

    /// <summary>Puts <paramref name="temp"/> in place of <paramref name="target"/>. A file just written or being read (an
    /// antivirus scan, GlazeWM, an editor) can refuse to be replaced for a moment: tried a few times, then moved over it.</summary>
    private static void ReplaceFile(string temp, string target)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                File.Replace(temp, target, null);
                return;
            }
            catch (IOException) when (attempt < 3) { Thread.Sleep(100); }
            catch (IOException) { break; }
        }
        File.Move(temp, target, overwrite: true);
    }

    /// <summary>Workspaces of groups that have no monitor go to the same slot of group 1. Returns whether
    /// anything changed, and the workspaces left empty by moving their windows out.</summary>
    private async Task<(bool Changed, List<string> Emptied)> MergeOrphans(WmSnapshot snapshot, List<int> groups, int primary)
    {
        bool changed = false;
        var emptied = new List<string>();
        foreach (var workspace in snapshot.Workspaces)
        {
            if (!WorkspaceGroups.TryParse(workspace.Name, out int group, out int slot) || group <= groups.Count) continue;

            var target = $"1{slot}";
            var windows = snapshot.Windows.Where(w => w.WorkspaceName == workspace.Name).ToList();
            bool targetActive = snapshot.Workspaces.Any(ws => ws.Name == target);
            if (!targetActive)
            {
                // Renaming keeps the tiling layout.
                if (!await TryCommand($"update-workspace-config --workspace {workspace.Name} --name {target} --bind-to-monitor {primary}"))
                    continue;
            }
            else
            {
                foreach (var window in windows) await TryCommand($"move --workspace {target}", window.Id);
                emptied.Add(workspace.Name);
            }

            foreach (var window in windows) _merged[window.Id] = new MergedWindow(workspace.Name, target);
            Log.Info($"merged workspace {workspace.Name} into {target} ({windows.Count} windows, {(targetActive ? "moved" : "renamed")})");
            changed = true;
        }
        if (changed) SaveMemory();
        return (changed, emptied);
    }

    /// <summary>Merged windows whose monitor is back return to their original workspace, unless the user
    /// moved them since. A merged workspace that holds only its own windows is renamed back (keeps the layout).</summary>
    private async Task<bool> RestoreReturned(WmSnapshot snapshot, List<int> groups)
    {
        var returning = _merged
            .Where(entry => WorkspaceGroups.TryParse(entry.Value.Origin, out int group, out _) && group <= groups.Count)
            .ToList();
        if (returning.Count == 0) return false;

        foreach (var (key, value) in returning)
        {
            var window = snapshot.Windows.FirstOrDefault(w => w.Id == key);
            if (window is null || window.WorkspaceName != value.Target) _merged.Remove(key);
        }

        bool changed = false;
        foreach (var batch in returning.Where(entry => _merged.ContainsKey(entry.Key)).GroupBy(entry => entry.Value))
        {
            var (origin, target) = batch.Key;
            WorkspaceGroups.TryParse(origin, out int group, out _);
            var ids = batch.Select(entry => entry.Key).ToHashSet();
            var onTarget = snapshot.Windows.Where(w => w.WorkspaceName == target).ToList();
            bool onlyOurs = onTarget.Count > 0 && onTarget.All(w => ids.Contains(w.Id));
            bool originActive = snapshot.Workspaces.Any(ws => ws.Name == origin);

            if (onlyOurs && !originActive
                && await TryCommand($"update-workspace-config --workspace {target} --name {origin} --bind-to-monitor {groups[group - 1]}"))
            {
                Log.Info($"restored workspace {origin} from {target} (renamed back)");
            }
            else
            {
                foreach (var id in ids) await TryCommand($"move --workspace {origin}", id);
                Log.Info($"restored {ids.Count} windows from {target} to {origin}");
            }
            foreach (var id in ids) _merged.Remove(id);
            changed = true;
        }
        SaveMemory();
        return changed;
    }

    /// <summary>
    /// GlazeWM can leave a monitor without any workspace (an error while a monitor connects), and then refuses to move one
    /// there ("No displayed workspace"). Opens a free workspace of its group on each such monitor. Returns the names
    /// opened, and the snapshot after it.
    /// </summary>
    private async Task<(List<string> Opened, WmSnapshot Snapshot)> OpenOnEmptyMonitors(WmSnapshot snapshot, List<int> groups)
    {
        var opened = new List<string>();
        for (int group = 1; group <= groups.Count; group++)
        {
            int monitor = groups[group - 1];
            if (snapshot.Workspaces.Any(ws => ws.MonitorIndex == monitor)) continue;

            string? Free(WmSnapshot now) => "1234567890".Select(slot => $"{group}{slot}")
                .FirstOrDefault(name => now.Workspaces.All(ws => ws.Name != name));
            if (Free(snapshot) is null && snapshot.FocusedWorkspace is { } focused)
                snapshot = await DropEmpty(snapshot, focused.Name, now => Free(now) is not null);
            if (Free(snapshot) is not { } free)
            {
                Log.Info($"monitor {monitor} has no workspace, and all of group {group} is in use elsewhere");
                continue;
            }
            if (!await TryCommand($"focus --workspace {free}")) continue;
            snapshot = await _glaze.RefreshAsync();
            opened.Add(free);
            Log.Info($"monitor {monitor} had no workspace: opened {free}");
        }
        return (opened, snapshot);
    }

    /// <summary>After <see cref="OpenOnEmptyMonitors"/> and the moves: shows a workspace with windows instead of the empty
    /// one opened (the one that was on screen before, if it moved there), then returns to where the user was.</summary>
    private async Task LeaveOpened(List<string> opened, WmSnapshot before, string? focusedBefore)
    {
        var snapshot = await _glaze.RefreshAsync();
        foreach (var name in opened)
        {
            if (snapshot.Workspaces.FirstOrDefault(ws => ws.Name == name) is not { IsDisplayed: true } empty || !IsEmpty(snapshot, name)) continue;
            var arrived = snapshot.Workspaces
                .Where(ws => ws.MonitorIndex == empty.MonitorIndex && !IsEmpty(snapshot, ws.Name))
                .OrderByDescending(ws => before.Workspaces.Any(old => old.Name == ws.Name && old.IsDisplayed))
                .FirstOrDefault();
            if (arrived is not null) await TryCommand($"focus --workspace {arrived.Name}");
        }
        if (focusedBefore is not null) await TryCommand($"focus --workspace {focusedBefore}");
    }

    /// <summary>Moves workspaces that sit on another group's monitor to their own, as a whole (windows and layout).</summary>
    private async Task MoveMisplaced(WmSnapshot snapshot, List<int> groups)
    {
        // A move only reaches the neighbouring monitor, so allow a few passes.
        for (int pass = 0; pass < WorkspaceGroups.MaxGroups * 2; pass++)
        {
            var misplaced = snapshot.Workspaces.FirstOrDefault(ws =>
                WorkspaceGroups.TryParse(ws.Name, out int group, out _) && group <= groups.Count && ws.MonitorIndex != groups[group - 1]);
            if (misplaced is null) return;

            WorkspaceGroups.TryParse(misplaced.Name, out int g, out _);
            var from = snapshot.Monitors[misplaced.MonitorIndex];
            var to = snapshot.Monitors[groups[g - 1]];
            var direction = Direction(from, to);
            if (!await TryCommand($"move-workspace --direction {direction}", misplaced.Id))
            {
                Log.Info($"could not move workspace {misplaced.Name} {direction}");
                return;
            }
            snapshot = await _glaze.RefreshAsync();
        }
    }

    /// <summary>Direction from one monitor towards another: along the axis where they sit side by side,
    /// otherwise along the larger distance.</summary>
    private static string Direction(WmMonitor from, WmMonitor to)
    {
        bool rowsOverlap = from.Y < to.Y + to.Height && to.Y < from.Y + from.Height;
        bool columnsOverlap = from.X < to.X + to.Width && to.X < from.X + from.Width;
        int dx = (to.X + to.Width / 2) - (from.X + from.Width / 2);
        int dy = (to.Y + to.Height / 2) - (from.Y + from.Height / 2);
        bool horizontal = rowsOverlap || (!columnsOverlap && Math.Abs(dx) >= Math.Abs(dy));
        return horizontal ? (dx < 0 ? "left" : "right") : (dy < 0 ? "up" : "down");
    }

    // ---- merge memory ----------------------------------------------------------

    private void PruneMemory(WmSnapshot snapshot)
    {
        int before = _merged.Count;
        foreach (var key in _merged.Keys.ToList())
        {
            var window = snapshot.Windows.FirstOrDefault(w => w.Id == key);
            if (window is null || window.WorkspaceName != _merged[key].Target) _merged.Remove(key);
        }
        if (_merged.Count != before) SaveMemory();
    }

    private void LoadMemory()
    {
        try
        {
            if (File.Exists(_memoryPath))
                _merged = JsonSerializer.Deserialize<Dictionary<string, MergedWindow>>(File.ReadAllText(_memoryPath)) ?? [];
        }
        catch (Exception e) { Log.Error("load workspace merges", e); }
    }

    private void SaveMemory()
    {
        try
        {
            // Through a temp file, so a crash mid-write never leaves half a file (and the merges forgotten).
            var tmp = _memoryPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_merged));
            File.Move(tmp, _memoryPath, overwrite: true);
        }
        catch (Exception e) { Log.Error("save workspace merges", e); }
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
}
