using System.IO.Pipes;
using System.Windows;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>
/// Resident launcher process. The first instance owns the hotkey and the window; later
/// invocations (<c>GlazeLauncher.exe --toggle|--show|--hide|--reindex|--quit</c>) forward their
/// command over a named pipe and exit.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\GlazeLauncher.Instance";
    private const string PipeName = "GlazeLauncher";
    private const int HotkeyId = 0x4C31;

    // The launcher hotkey (settings.json "hotkey", Alt+Space by default) is registered by HotkeyService.
    // GlazeWM's keyboard hook swallows keys it binds, so GlazeWM may only bind it through the binding-mode signal
    // ("glazeSignalMode", see OnBindingModesChanged); the hotkey then still works whenever GlazeWM is paused or not
    // running. PowerToys Run must be off or rebound.
    private HotkeyService? _hotkey;
    // The optional cheat-sheet hotkey (settings.json "cheatSheetHotkey", none by default): opens the launcher in Keys (!).
    private const int KeysHotkeyId = 0x4C32;
    private HotkeyService? _keysHotkey;

    // Workspace keys, owned here instead of in GlazeWM's config: no process start per key press, and the
    // target monitor follows the foreground window or the cursor (see WorkspaceGroups.TargetMonitor).
    private const int FocusSlotHotkeyBase = 0x5100; // + slot: Alt+0…9
    private const int MoveSlotHotkeyBase = 0x5110;  // + slot: Alt+Shift+0…9
    private const int SyncHotkeyId = 0x5120;        // Ctrl+Alt+R
    private bool _workspaceHotkeys;

    private Mutex? _mutex;
    private MainWindow? _window;
    private WorkspaceManager? _workspaces;
    private FrontWindowSource? _front;
    private GlazeClient? _glaze;
    private UsageStore? _usage;
    private ClipboardHistory? _clipboard;
    private SearchHistory? _searches;
    private PluginHost? _plugins;
    private SettingsStore? _settings;
    private ShellIndex? _shellIndex;
    private AliasBook? _aliases;
    private SettingsWindow? _settingsWindow;
    private TrayIcon? _tray;
    private FocusBorder? _focusBorder;
    private PresentMode? _present;
    private readonly CancellationTokenSource _cts = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // The elevated helper of "Restart as administrator" (WindowElevation.cs): no window, no instance checks.
        if (e.Args.Length == 2 && e.Args[0] == RestartHelper.Switch)
        {
            Shutdown(RestartHelper.Run(e.Args[1], new Win32Elevation()));
            return;
        }
        // Started by Chrome or Edge through a host manifest from an older build, which named the launcher itself: move the
        // manifest to GlazeBrowserHost.exe (BrowserHost.cs) and exit; the extension reconnects to the new host.
        if (BrowserHostSetup.IsBrowserLaunch(e.Args))
        {
            Log.Info($"browser host: started as the old host; {BrowserHostSetup.Refresh(AppContext.BaseDirectory, Paths.DataDir, DateTime.Now)}");
            Shutdown(1);
            return;
        }
        var command = ParseCommand(e.Args);
        // A replacement for a crashed instance: wait for the old one to go instead of talking to it.
        bool restart = e.Args.Contains("--restart");
        // Started by GlazeSupervisor (repo folder supervisor/), which restarts this process after any crash or hang.
        Supervised = e.Args.Contains("--supervised");

        if (!restart && Mutex.TryOpenExisting(MutexName, out var existing))
        {
            existing.Dispose();
            ExitBecauseAlreadyRunning(command);
            return;
        }

        // Started by GlazeWM's shell-exec (or anything else that spawns with handle inheritance on),
        // we could hold copies of the parent's handles, e.g. its IPC socket, and keep them alive after
        // the parent exits; Zebar's collector hit exactly this. Relaunch once via ShellExecute,
        // which inherits nothing, and let that copy be the resident instance.
        if (!e.Args.Contains("--detached"))
        {
            var args = command is null ? "--detached" : $"--detached --{command}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true })?.Dispose();
            Shutdown();
            return;
        }

        bool owner;
        if (restart)
        {
            // The crashed process still holds the mutex for a moment; it is abandoned when the process ends.
            // If another instance keeps holding it (it was already restarted), leave quietly.
            _mutex = new Mutex(false, MutexName);
            try { owner = _mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { owner = true; }
            if (!owner)
            {
                Log.Info($"restart (pid {Environment.ProcessId}): another instance is running, exiting");
                Shutdown();
                return;
            }
        }
        else
        {
            _mutex = new Mutex(true, MutexName, out owner);
            if (!owner)
            {
                ExitBecauseAlreadyRunning(command);
                return;
            }
        }

        Log.Init();
        _isResident = true;
        Log.Info($"starting (pid {Environment.ProcessId}{(restart ? ", after a crash" : "")}{(Supervised ? ", supervised" : "")})");
        Log.Info($"quality of service: {ProcessQos.FullSpeed()}");

        // A small list window doesn't need the GPU. Software rendering keeps the GPU driver
        // (tens of MB on NVIDIA) out of the process; drawing stays well under a frame.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        InstallCrashHandling();
        // Copies of browser databases a previous run left behind (it was killed or crashed); they hold browsing history.
        DeleteBrowserCopies();

        Compose();

        if (RestartNotice(e.Args) is var (noticeTitle, noticeText))
        {
            Log.Info("restarted by the supervisor; telling the user");
            _tray?.Notify(noticeTitle, noticeText, warning: false);
        }

        if (command is "show" or "toggle" or "ensure") _window.ShowLauncher();
        else if (command is "keys") _window.ShowLauncher(SearchScope.Keys);
        else if (command is "settings") OpenSettings(null);
        else if (command is "present") _present?.SetOn(true);
    }

    /// <summary>
    /// GlazeWM's side of the launcher key: a keybinding turns the <c>glazeSignalMode</c> binding mode on and straight
    /// off again (and also runs <c>GlazeLauncher.exe --ensure</c> in case the launcher isn't running). The mode turning
    /// on toggles the launcher, like its own hotkey, without a process start, but GlazeWM signals every key-down
    /// (auto-repeat too), so only a new press toggles (<see cref="SignalGate"/>). Read per event, so a settings change
    /// applies at once.
    /// </summary>
    private void OnBindingModesChanged(IReadOnlyList<string> modes)
    {
        if (!GlazeClient.IsSignal(modes, _settings?.Current.GlazeSignalMode)) return;
        var arrived = DateTime.UtcNow;
        var mode = _settings!.Current.GlazeSignalMode;
        Dispatcher.BeginInvoke(() => _window?.OnGlazeSignal(arrived, mode));
    }

    /// <summary>
    /// What a second start sends to the running instance: its command, or "toggle" without one. <c>--ensure</c> (from
    /// the GlazeWM keybinding, see <see cref="OnBindingModesChanged"/>) sends nothing: the running launcher already
    /// toggled on the binding-mode signal, and a second toggle would close it again.
    /// </summary>
    internal static string? ForwardedCommand(string? command) => command switch
    {
        "ensure" => null,
        null => "toggle",
        _ => command,
    };

    /// <summary>Exit code of a supervised start that finds another launcher running (one started outside the supervisor,
    /// e.g. by GlazeWM's <c>--ensure</c> while the supervisor waited to restart a crashed one). GlazeSupervisor then
    /// replaces that launcher with a supervised one instead of taking the exit for a Quit (code 0) and ending.</summary>
    internal const int ExitAnotherInstance = 3;

    /// <summary>The one-time tray notification for a launcher GlazeSupervisor started again after it stopped unexpectedly:
    /// <c>--restarted</c> after a crash, <c>--restarted=hung</c> after it stopped responding (supervisors from 2026-12-16 on;
    /// older ones pass neither, and an older launcher ignores both). Null for any other start, including the launcher's own
    /// <c>--restart</c> replacement.</summary>
    internal static (string Title, string Text)? RestartNotice(string[] args)
    {
        bool hung = args.Contains("--restarted=hung", StringComparer.OrdinalIgnoreCase);
        if (!hung && !args.Contains("--restarted", StringComparer.OrdinalIgnoreCase)) return null;
        var why = hung ? "stopped responding" : "stopped unexpectedly";
        return ("GlazeLauncher restarted",
            $"GlazeLauncher {why} and was started again. Details: launcher.log and supervisor.log in %LOCALAPPDATA%\\GlazeLauncher.");
    }

    /// <summary>What a start that finds the launcher already running does: forward its command (none when supervised:
    /// that start is the supervisor's own and must not toggle the running one) and exit with this code.</summary>
    internal static (string? Forward, int ExitCode) AlreadyRunning(string? command, bool supervised) =>
        supervised ? (null, ExitAnotherInstance) : (ForwardedCommand(command), 0);

    private void ExitBecauseAlreadyRunning(string? command)
    {
        var (forward, code) = AlreadyRunning(command, Supervised);
        if (forward is not null) SendToRunningInstance(forward);
        Shutdown(code);
    }

    /// <summary>
    /// Keeps the launcher up. Errors on the UI thread are logged and skipped. If they repeat quickly,
    /// the UI is probably stuck in a failing state, so the launcher replaces itself with a fresh copy.
    /// An error on another thread ends the process; the launcher starts a fresh copy first.
    /// Both only happen if this instance ran for at least a minute, so a launcher that fails at
    /// startup doesn't restart in a loop. A normal Quit is not a crash and is not restarted.
    /// Windows' own restart is registered as well, for crashes in native code, but it only works where
    /// Windows Error Reporting is on (it is off on the development PC).
    /// </summary>
    private void InstallCrashHandling()
    {
        var recentUiErrors = new Queue<DateTime>();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("unhandled (UI thread)", args.Exception);
            args.Handled = true;
            var now = DateTime.UtcNow;
            recentUiErrors.Enqueue(now);
            while (recentUiErrors.Count > 0 && now - recentUiErrors.Peek() > UiErrorWindow) recentUiErrors.Dequeue();
            if (recentUiErrors.Count < UiErrorLimit) return;

            Log.Error($"{UiErrorLimit} UI errors within {UiErrorWindow.TotalSeconds:0} s, replacing this instance");
            _usage?.Save();
            _clipboard?.Flush(TimeSpan.FromSeconds(2));
            DeleteBrowserCopies();
            StartReplacement();
            Environment.Exit(1);
        };

        // Exceptions on other threads end the process; record why and start a replacement before it goes.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error($"unhandled (background, terminating={args.IsTerminating})", args.ExceptionObject as Exception);
            if (args.IsTerminating)
            {
                DeleteBrowserCopies();
                StartReplacement();
            }
        };

        // A fire-and-forget task that failed; it doesn't end the process, but shouldn't go unnoticed.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // Under the supervisor, a second restarter would race it (and the supervisor would lose track of
        // the process), so Windows' restart is only registered when running on our own.
        if (Supervised) return;
        // "--detached": the restarted copy is started by Windows, not GlazeWM, so it has no handles to drop.
        // No restart after a reboot or an update: GlazeWM starts the launcher at login.
        // "--restart": if our own replacement got there first, this copy exits quietly instead of toggling it.
        int hr = Native.RegisterApplicationRestart("--detached --restart", Native.RESTART_NO_REBOOT | Native.RESTART_NO_PATCH);
        if (hr != 0) Log.Info($"RegisterApplicationRestart failed: 0x{hr:X8}");
    }

    /// <summary>Started by GlazeSupervisor, which restarts the launcher; it must not start replacements itself.</summary>
    private static bool Supervised { get; set; }

    private const int UiErrorLimit = 5;
    private static readonly TimeSpan UiErrorWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinUptimeForRestart = TimeSpan.FromSeconds(60);
    /// <summary>Starts a fresh copy that takes over once this process has ended.
    /// ShellExecute, so the copy inherits none of our handles.</summary>
    private static void StartReplacement()
    {
        if (Supervised)
        {
            Log.Info("supervised: the supervisor restarts the launcher");
            return;
        }
        TimeSpan uptime;
        using (var self = System.Diagnostics.Process.GetCurrentProcess()) uptime = DateTime.Now - self.StartTime;
        if (uptime < MinUptimeForRestart)
        {
            Log.Error($"not restarting: the launcher failed {uptime.TotalSeconds:0} s after starting");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--detached --restart")
            {
                UseShellExecute = true,
            })?.Dispose();
            Log.Info("started a replacement instance");
        }
        catch (Exception e) { Log.Error("could not start a replacement instance", e); }
    }


    private void SetWorkspaceHotkeys(IntPtr hwnd, bool on)
    {
        if (on == _workspaceHotkeys) return;
        _workspaceHotkeys = on;
        var failed = new List<string>();
        for (int slot = 0; slot <= 9; slot++)
        {
            uint vk = (uint)('0' + slot);
            if (on)
            {
                if (!Native.RegisterHotKey(hwnd, FocusSlotHotkeyBase + slot, Native.MOD_ALT | Native.MOD_NOREPEAT, vk)) failed.Add($"Alt+{slot}");
                if (!Native.RegisterHotKey(hwnd, MoveSlotHotkeyBase + slot, Native.MOD_ALT | Native.MOD_SHIFT | Native.MOD_NOREPEAT, vk)) failed.Add($"Alt+Shift+{slot}");
            }
            else
            {
                Native.UnregisterHotKey(hwnd, FocusSlotHotkeyBase + slot);
                Native.UnregisterHotKey(hwnd, MoveSlotHotkeyBase + slot);
            }
        }
        if (on && !Native.RegisterHotKey(hwnd, SyncHotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x52)) failed.Add("Ctrl+Alt+R");
        if (!on) Native.UnregisterHotKey(hwnd, SyncHotkeyId);

        if (failed.Count > 0) Log.Error($"workspace hotkeys held by another program: {string.Join(", ", failed)}");
        else Log.Info(on ? "workspace hotkeys registered" : "workspace hotkeys released (GlazeWM disconnected)");
    }

    internal static string? ParseCommand(string[] args)
    {
        foreach (var a in args)
        {
            var s = a.TrimStart('-', '/').ToLowerInvariant();
            if (s is "toggle" or "show" or "hide" or "quit" or "reindex" or "sync" or "settings" or "ensure" or "keys" or "present") return s;
        }
        return null;
    }

    /// <summary>Alt+Shift+N (and <c>ws:move:N</c>). While the launcher is open the foreground window is the launcher, so
    /// it moves the window that was in front when it opened (<c>frontWindow.enabled</c>), as the key does with it closed.</summary>
    private void MoveSlot(int slot)
    {
        if (_window is { IsVisible: true } window && _front is { Enabled: true })
        {
            var target = window.PreviousForeground;
            window.HideLauncher(restoreFocus: false, $"Alt+Shift+{slot}");
            _ = _workspaces?.MoveToSlot(slot, target);
            return;
        }
        _ = _workspaces?.MoveToSlot(slot);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        int id = wParam.ToInt32();
        if (id == PresentMode.PauseHotkeyId && _present is { } presenter) presenter.Pause(!presenter.Paused);
        else if (id == HotkeyId) _window?.Toggle();
        else if (id == KeysHotkeyId) _window?.ToggleKeys();
        else if (id is >= FocusSlotHotkeyBase and <= FocusSlotHotkeyBase + 9) _ = _workspaces?.FocusSlot(id - FocusSlotHotkeyBase);
        else if (id is >= MoveSlotHotkeyBase and <= MoveSlotHotkeyBase + 9) MoveSlot(id - MoveSlotHotkeyBase);
        else if (id == SyncHotkeyId) _ = _workspaces?.SyncNow();
        else return IntPtr.Zero;
        handled = true;
        return IntPtr.Zero;
    }

    private void Execute(string command)
    {
        // Scripts send query: and key: by the hundred (Smoke-Check, measurements): a log line each was a file write per
        // keystroke on the UI thread.
        if (!command.StartsWith("query:", StringComparison.Ordinal) && !command.StartsWith("key:", StringComparison.Ordinal)
            && !command.StartsWith("present:", StringComparison.Ordinal))
            Log.Info($"command: {command}");
        switch (command)
        {
            case "toggle": _window?.Toggle(); break;
            case "show": _window?.ShowLauncher(); break;
            // The cheat sheet: opens in Keys (!), switches an open launcher to it, or closes it (like the Keys hotkey).
            case "keys": _window?.ToggleKeys(); break;
            case "hide": _window?.HideLauncher(restoreFocus: true, "hide command"); break;
            case "reindex": _ = ReindexAsync(); break;
            case "sync": _ = _workspaces?.SyncNow(); break;
            // Every plugin's state, written to launcher.log.
            case "plugins": _plugins?.LogStatus(); break;
            case "settings": OpenSettings(null); break;
            case "aliases": OpenSettings("aliases"); break;
            // Help's route to one setting (FeatureRoute.LauncherSetting).
            case var sc when sc.StartsWith("setting:", StringComparison.Ordinal):
                OpenSettings(null);
                _settingsWindow?.ShowSetting(sc[8..]);
                break;
            // Help (F1) on the launcher, also from the "help" command (Commands).
            case "help": _window?.ShowHelp(); break;
            // Return to recent windows (Commands): Open windows with its Recent windows section.
            case "recentWindows": _window?.ShowScope(SearchScope.Windows); break;
            // The search result requests the displayed end state. The tray and CLI can also toggle.
            case "present": _present?.Toggle(); break;
            case "present:pause": _present?.Pause(true); break;
            case "present:resume": _present?.Pause(false); break;
            case "present:clear": _present?.Clear(); break;
            case "present:replay": _present?.Replay(fromLauncher: true); break;
            case "present:preview": _present?.Preview(); break;
            case "present:on" or "present:off": _present?.SetOn(command.EndsWith("on")); break;
            case var pk when pk.StartsWith("present:key:", StringComparison.Ordinal): _present?.DebugPress(pk[12..]); break;
            case var pc when pc.StartsWith("present:click:", StringComparison.Ordinal) && pc[14..].Split(',') is [var px, var py]
                && int.TryParse(px, out int cx) && int.TryParse(py, out int cy):
                _present?.DebugClick(cx, cy); break;
            // Debug helpers (pipe only): open a settings page ("settings:index") and render the settings window.
            case var sp when sp.StartsWith("settings:", StringComparison.Ordinal): OpenSettings(sp[9..]); break;
            case "snapshot:settings": _settingsWindow?.SaveSnapshot(Paths.File("settings-snapshot.png")); break;
            // Debug helpers (pipe only): the Alt+N and Alt+Shift+N actions, without the keyboard.
            case var f when f.StartsWith("ws:focus:", StringComparison.Ordinal) && int.TryParse(f[9..], out int fs) && fs is >= 0 and <= 9:
                _ = _workspaces?.FocusSlot(fs); break;
            case var m when m.StartsWith("ws:move:", StringComparison.Ordinal) && int.TryParse(m[8..], out int ms) && ms is >= 0 and <= 9:
                MoveSlot(ms); break;
            case "quit": Quit(); break;
            // Debug helpers (pipe only): type a query / render the window to snapshot.png.
            case "snapshot": _window?.SaveSnapshot(Paths.File("snapshot.png")); break;
            case "snapshot:preview": _window?.SaveSideSnapshot(image: false, Paths.File("preview-snapshot.png")); break;
            case "snapshot:image": _window?.SaveSideSnapshot(image: true, Paths.File("image-snapshot.png")); break;
            case var q when q.StartsWith("query:", StringComparison.Ordinal): _window?.SetQuery(q[6..]); break;
            case "enter" or "enter:ctrl" or "enter:shift": _window?.DebugEnter(command.EndsWith("ctrl"), command.EndsWith("shift")); break;
            // Debug helpers (pipe only): open the selected result's action list (Ctrl+K) and go back a level.
            case "actions": _window?.DebugActions(); break;
            case "back": _window?.DebugBack(); break;
            case var k when k.StartsWith("key:", StringComparison.Ordinal): _window?.DebugKey(k[4..]); break;
            // Crash-handling tests (pipe only): an error on the UI thread, which is logged and skipped,
            // and one on a background thread, which ends the process like a real crash.
            case "debug:throw":
                Dispatcher.BeginInvoke(new Action(() => throw new InvalidOperationException("debug:throw test")));
                break;
            case "debug:crash":
                new Thread(() => throw new InvalidOperationException("debug:crash test")) { IsBackground = true }.Start();
                break;
            // Runs the rescue of windows a dead GlazeWM left cloaked on the given hex handles (comma-separated).
            case var r when r.StartsWith("debug:rescue:", StringComparison.Ordinal):
                WindowRescue.Rescue([.. r[13..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(h => long.TryParse(h.Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out long v) ? v : 0)
                    .Where(v => v != 0)], "debug command");
                break;
            // Blocks the UI thread for 30 s, so the supervisor's hang detection can be tested.
            case "debug:hang":
                Dispatcher.BeginInvoke(new Action(() => Thread.Sleep(TimeSpan.FromSeconds(30))));
                break;
            // Holds the UI thread for N ms (at most 10 s), as a slow open does: with debug:signal, the signal gate's test.
            case var b when b.StartsWith("debug:busy:", StringComparison.Ordinal) && int.TryParse(b[11..], out int busyMs):
                Dispatcher.BeginInvoke(new Action(() => Thread.Sleep(Math.Clamp(busyMs, 0, 10_000))));
                break;
            // The latest open's and close's step times (logged by themselves only when slow).
            case "debug:showtiming":
                foreach (var report in ShowTiming.Latest.Values) Log.Info($"last {report}");
                break;
            // The pick log in numbers (top-1 rate, mean rank, MRR, keystrokes to first) → ranking-report.txt.
            case "debug:ranking-report":
                if (_usage is { } usage) Background.Run("ranking report", () => WriteRankingReport(usage));
                break;
        }
    }

    private static void WriteRankingReport(UsageStore usage)
    {
        var report = RankingReport.Build(usage.ReadPicks(), DateTime.UtcNow);
        var path = Paths.File("ranking-report.txt");
        File.WriteAllText(path, report);
        Log.Info($"ranking report written to {path}");
    }

    /// <summary>Shows the settings window (one at a time), on <paramref name="page"/> when given.</summary>
    private void OpenSettings(string? page)
    {
        if (_settings is null || _aliases is null || _hotkey is null || _keysHotkey is null) return;
        if (_window?.IsVisible == true) _window.HideLauncher(restoreFocus: false, "settings opened");
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _aliases, _hotkey, _keysHotkey, _plugins, _clipboard, _present, _usage, _searches);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (page is not null) _settingsWindow.ShowPage(page);
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
        // Our process may not own the foreground (the launcher has just hidden), so push it like the launcher does.
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Handle);
    }

    private Task ReindexAsync() => _shellIndex?.Refresh() ?? Task.CompletedTask;

    private void Quit()
    {
        Log.Info("quitting");
        _cts.Cancel();
        _glaze?.Stop();
        _plugins?.Dispose();
        _usage?.Save();
        _clipboard?.Shutdown();
        _searches?.Dispose();
        _hotkey?.Release();
        _keysHotkey?.Release();
        _tray?.Dispose();
        _tray = null;
        _present?.Dispose();
        _focusBorder?.Dispose();
        _focusBorder = null;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _usage?.Save();
        _clipboard?.Shutdown();
        _searches?.Dispose();
        _settings?.Dispose();
        _tray?.Dispose();
        _present?.Dispose();
        _focusBorder?.Dispose();
        DeleteBrowserCopies();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>This process is the running launcher (it owns the mutex), not a start that forwarded its command and quit.</summary>
    private static bool _isResident;

    /// <summary>Removes the site icons' copies of browser databases (<see cref="DatabaseCopies"/>): they hold browsing
    /// history, so they never outlive the launcher. Only the running launcher does this, never a forwarding start.</summary>
    private static void DeleteBrowserCopies()
    {
        if (_isResident) DatabaseCopies.Delete(DatabaseCopies.DefaultRoot);
    }

    // ---- single-instance pipe --------------------------------------------------

    /// <summary>How long a connected client may take to send its line before the pipe serves the next one.</summary>
    private static readonly TimeSpan PipeReadTimeout = TimeSpan.FromSeconds(2);

    private async Task PipeServer(CancellationToken ct)
    {
        var retry = TimeSpan.FromMilliseconds(500);
        bool failing = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Only this user's processes may connect (the supervisor, GlazeWM's shell-exec, a second start).
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct);
                if (failing) { Log.Info("pipe: serving again"); failing = false; }
                retry = TimeSpan.FromMilliseconds(500);
                // A client that connects and never writes must not block every later command (the supervisor's quit).
                using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                read.CancelAfter(PipeReadTimeout);
                using var reader = new StreamReader(server);
                string? line;
                try { line = (await reader.ReadLineAsync(read.Token))?.Trim().ToLowerInvariant(); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Log.Info("pipe: a client connected but sent nothing; dropped");
                    continue;
                }
                if (line == "debug:signal")
                {
                    // A GlazeWM binding-mode signal, stamped as it arrives (off the UI thread), like OnBindingModesChanged.
                    var arrived = DateTime.UtcNow;
                    _ = Dispatcher.BeginInvoke(() => _window?.OnGlazeSignal(arrived, "debug:signal"));
                    continue;
                }
                if (!string.IsNullOrEmpty(line)) await Dispatcher.InvokeAsync(() => Execute(line));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                // E.g. the name is taken (another session's launcher): log once, then retry less and less often.
                if (!failing) Log.Error("pipe", e);
                failing = true;
                await Task.Delay(retry, CancellationToken.None);
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromSeconds(30).Ticks));
            }
        }
    }

    private static void SendToRunningInstance(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(command);
        }
        catch (Exception e) { Log.Error($"send '{command}' to running instance", e); }
    }
}
