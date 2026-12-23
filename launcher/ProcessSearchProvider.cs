using System.Globalization;

namespace GlazeLauncher;

/// <summary>
/// Processes the launcher never ends: its own stack (the launcher, its supervisor, GlazeWM, Zebar and its collector,
/// GlazeIndex, the browser host) and the ones Windows needs. They're listed, with a muted row saying why.
/// </summary>
internal static class ProcessProtection
{
    private static readonly HashSet<string> Desktop = new(StringComparer.OrdinalIgnoreCase)
    {
        "GlazeLauncher.exe", "GlazeSupervisor.exe", "glazewm.exe", "glazewm-watcher.exe", "zebar.exe", "zebar-cpu-collector.exe",
        "GlazeIndex.exe", "GlazeBrowserHost.exe",
    };

    private static readonly HashSet<string> Windows = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Registry", "Secure System", "Memory Compression", "smss.exe", "csrss.exe", "wininit.exe",
        "winlogon.exe", "services.exe", "lsass.exe", "LsaIso.exe", "svchost.exe", "dwm.exe", "fontdrvhost.exe", "sihost.exe",
        "ctfmon.exe", "MsMpEng.exe",
    };

    /// <summary>Why the process can't be ended from the launcher; null when it can.</summary>
    public static string? Reason(string name, int pid, int ownPid) =>
        pid == ownPid || Desktop.Contains(name) ? "part of this desktop (GlazeWM, Zebar or the launcher)"
        : pid is 0 or 4 || Windows.Contains(name) ? "Windows needs it"
        : null;

    /// <summary>Windows Explorer: restarted rather than ended (it's the taskbar and desktop).</summary>
    public static bool IsShell(string name) => string.Equals(name, "explorer.exe", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Running processes, like Task Manager (<c>&amp;</c>, <see cref="SearchScope.Processes"/>; <c>search.providers.processes</c>,
/// rows in All 0 by default). One row per program (msedge.exe ×23) or per process (<c>processes.groupByExe</c>), with its
/// CPU, memory, window title and exe. A typed PID lists that one process. Enter switches to its window, or opens its
/// actions when it has none; ending it always takes a second Enter (Ctrl+Delete arms it on the result list). Only this
/// user's processes unless <c>processes.showAllUsers</c>. The list comes from <see cref="ProcessTable"/>, sampled only
/// while it's shown; <see cref="Search"/> never waits for it.
/// </summary>
internal sealed class ProcessSearchProvider(ProcessTable table, Actions actions, Func<LauncherSettings> settings,
    Func<WmWindow, int>? pidOf = null) : IRefreshableSearchProvider
{
    private readonly Dictionary<long, int> _pids = [];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Process;
    public string SettingKey => ProviderSwitches.ProcessesKey;

    public Task RefreshAsync(WmSnapshot snapshot) => table.Prime();

    /// <summary>One row: a process, or a program's processes.</summary>
    private sealed record Row(string Name, IReadOnlyList<ProcessInfo> Processes, IReadOnlyList<WmWindow> Windows, bool Group)
    {
        public double Cpu => Processes.Sum(p => p.Cpu);
        public long Memory => Processes.Sum(p => p.PrivateBytes);
        public string? ExePath => Processes.Select(p => p.Details.ExePath).FirstOrDefault(p => p is not null);
        public ProcessInfo First => Processes[0];
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null || context.Query.FreeWorkspace) return [];
        bool inScope = context.Scope == SearchScope.Processes;
        // Never on All's home screen.
        if (!inScope && context.IsHome) return [];
        var options = settings().Processes;
        table.Want(inScope ? TimeSpan.FromSeconds(options.RefreshSeconds) : TimeSpan.Zero);
        if (table.Current is not { } sample) return [];
        return Rows(context, sample, options);
    }

    private List<ProviderResult> Rows(SearchContext context, ProcessSample sample, ProcessSettings options)
    {
        var system = table.System;
        var shown = sample.Processes.Where(p => p.Pid != 0
            && (options.ShowAllUsers || (p.SessionId == system.OwnSession && p.Details.Owner == ProcessOwner.Me))).ToList();
        var windows = WindowsByPid(context.Wm);
        var rows = options.GroupByExe
            ? shown.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => Make(g.Key, [.. g], windows))
            : shown.Select(p => Make(p.Name, [p], windows));
        var results = new List<ProviderResult>();
        var text = context.Query.Text.Trim();
        int typedPid = -1;
        // A PID typed: that one process, first.
        if (text.Length > 0 && text.All(char.IsAsciiDigit) && int.TryParse(text, out int pid)
            && shown.FirstOrDefault(p => p.Pid == pid) is { } hit)
        {
            typedPid = pid;
            results.Add(new ProviderResult(Item(Make(hit.Name, [hit], windows) with { Group = false }, sample, context, idMatch: true),
                new TextMatch(MatchQuality.Exact, 1000)));
        }
        foreach (var row in rows)
        {
            if (!row.Group && row.First.Pid == typedPid) continue;
            if (context.IsHome)
            {
                // Busiest first, then the most memory (the score orders a scope's list with nothing typed).
                double rank = Math.Round(row.Cpu, 1) * 1e7 + row.Memory / (1024.0 * 1024);
                results.Add(new ProviderResult(Item(row, sample, context), default, HomeSection: "Processes", HomeRank: rank));
                continue;
            }
            var item = Item(row, sample, context);
            var match = context.Match(row.Name);
            if (WindowTitle(row) is { Length: > 0 } title && item.Subtitle.IndexOf(title, StringComparison.Ordinal) is >= 0 and var at)
            {
                var byTitle = context.BetterSubtitle(row.Name, title, match);
                if (byTitle.Found)
                {
                    match = byTitle;
                    item = Item(row, sample, context, subtitleMatchAt: at);
                }
            }
            if (!match.Found || context.Hides(match)) continue;
            // Among equal matches, the busier first.
            results.Add(new ProviderResult(item, match with { Score = match.Score + Math.Min(row.Cpu, 50) / 10 }));
        }
        return results;
    }

    private Row Make(string name, List<ProcessInfo> processes, Dictionary<int, List<WmWindow>> windows)
    {
        var own = processes.SelectMany(p => windows.GetValueOrDefault(p.Pid) ?? []).ToList();
        return new Row(name, processes, own, processes.Count > 1);
    }

    /// <summary>GlazeWM's windows by process ID (looked up once per window handle).</summary>
    private Dictionary<int, List<WmWindow>> WindowsByPid(WmSnapshot wm)
    {
        var byPid = new Dictionary<int, List<WmWindow>>();
        lock (_pids)
        {
            if (_pids.Count > 500) _pids.Clear();
            foreach (var window in wm.Windows)
            {
                if (!_pids.TryGetValue(window.Handle, out int pid))
                    _pids[window.Handle] = pid = pidOf?.Invoke(window) ?? DefaultPid(window);
                if (pid == 0) continue;
                if (!byPid.TryGetValue(pid, out var list)) byPid[pid] = list = [];
                list.Add(window);
            }
        }
        return byPid;
    }

    private static int DefaultPid(WmWindow window) =>
        Native.GetWindowThreadProcessId((IntPtr)window.Handle, out uint pid) == 0 ? 0 : (int)pid;

    /// <summary>The window Enter switches to: one on the current workspace, else the first.</summary>
    private static WmWindow? MainWindow(Row row, WmSnapshot wm) =>
        row.Windows.FirstOrDefault(w => w.WorkspaceName == wm.FocusedWorkspace?.Name) ?? row.Windows.FirstOrDefault();

    private static string? WindowTitle(Row row) => row.Windows.FirstOrDefault(w => w.Title.Length > 0)?.Title;

    private ResultItem Item(Row row, ProcessSample sample, SearchContext context, int? subtitleMatchAt = null, bool idMatch = false)
    {
        var first = row.First;
        var parts = new List<string> { row.Group ? $"{row.Processes.Count} processes" : $"PID {first.Pid}" };
        if (Marker(row) is { } marker) parts.Add(marker);
        if (ProcessProtection.Reason(row.Name, first.Pid, table.System.OwnPid) is not null) parts.Add("protected");
        var title = WindowTitle(row);
        if (title is { Length: > 0 }) parts.Add(title);
        if (row.ExePath is { } path) parts.Add(path);
        var subtitle = string.Join(" · ", parts);
        var window = MainWindow(row, context.Wm);
        return new ResultItem
        {
            Id = row.Group ? "procs:" + row.Name.ToLowerInvariant() : $"proc:{first.Pid}:{first.Stamp.StartTime}",
            Title = row.Name,
            Subtitle = subtitle,
            SubtitleMatchStart = subtitleMatchAt,
            Badge = $"{Cpu(row.Cpu, sample.HasCpu)} · {Memory(row.Memory)}",
            Glyph = Glyphs.Process,
            IconPath = row.ExePath,
            UsageKey = "proc:" + row.Name.ToLowerInvariant(),
            NoHistory = true,
            FixedTitleMatches = idMatch ? [] : null,
            OpensActions = window is null,
            Actions = ctx => ActionsFor(row, ctx),
        };
    }

    /// <summary>"administrator", "another user" or "no access": what limits ending it, if anything.</summary>
    private static string? Marker(Row row)
    {
        var details = row.First.Details;
        if (details.Owner == ProcessOwner.Other) return "another user";
        if (details.Elevation == ElevationState.Yes) return "administrator";
        if (details.Owner == ProcessOwner.Unknown) return "no access";
        return null;
    }

    internal static string Cpu(double percent, bool known) =>
        !known ? "–%" : percent < 0.05 ? "0%" : percent < 10 ? percent.ToString("0.0", CultureInfo.InvariantCulture) + "%"
        : percent.ToString("0", CultureInfo.InvariantCulture) + "%";

    internal static string Memory(long bytes) =>
        bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
        : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
        : Math.Max(0, bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

    // ---- actions ---------------------------------------------------------------

    private IReadOnlyList<ResultAction> ActionsFor(Row row, ActionContext ctx)
    {
        var list = new List<ResultAction>();
        var window = MainWindow(row, ctx.Wm);
        var exe = row.ExePath;
        IReadOnlyList<ResultAction> kit = window is null ? [] : ActionKits.Window(actions, window, exe, ctx);
        list.AddRange(kit.Where(a => a.Id is "window.focus" or "window.moveToTarget" or "window.bringHere" or "window.moveTo"));
        if (row.Windows.Count > 1)
            list.Add(new ResultAction("Show its windows", Glyphs.Windows, null, Detail: $"{row.Windows.Count} windows", Id: "process.windows",
                Flags: ActionFlags.NoShortcuts,
                Children: () => [.. row.Windows.Select(w => new ResultAction(w.Title.Length > 0 ? w.Title : w.ProcessName, Glyphs.Switch,
                    () => actions.FocusWindow(w), Detail: w.WorkspaceName is { } ws ? "ws " + ctx.Wm.LabelFor(ws) : null, Id: "window.focus"))]));

        if (exe is not null && Actions.CanShowInExplorer(exe))
            list.Add(new ResultAction("Open file location", Glyphs.Location, () => { Actions.ShowInExplorer(exe); return Task.CompletedTask; },
                Detail: exe, Flags: ActionFlags.NoUsage, Id: "process.location"));
        if (exe is not null)
            list.Add(new ResultAction("Copy exe path", Glyphs.Copy, () => { Actions.CopyText(exe); return Task.CompletedTask; },
                Detail: exe, Flags: ActionFlags.NoUsage, Id: "process.copyPath"));
        var pids = string.Join(", ", row.Processes.Select(p => p.Pid.ToString(CultureInfo.InvariantCulture)));
        list.Add(new ResultAction(row.Group ? "Copy PIDs" : "Copy PID", Glyphs.Copy, () => { Actions.CopyText(pids); return Task.CompletedTask; },
            Detail: pids.Length > 60 ? pids[..60] + "…" : pids, Flags: ActionFlags.NoUsage, Id: "process.copyPid"));
        list.AddRange(kit.Where(a => a.Id is "window.runAsAdmin" or "window.restartAsAdmin"));
        if (row.Group)
            list.Add(new ResultAction("Instances", Glyphs.Process, null, Detail: $"{row.Processes.Count} processes", Id: "process.instances",
                Flags: ActionFlags.NoShortcuts, Children: () => [.. row.Processes.OrderByDescending(p => p.Cpu).ThenByDescending(p => p.PrivateBytes)
                    .Select(p => EndRow(row.Name, [p], $"End PID {p.Pid}", $"end {row.Name} (PID {p.Pid}; unsaved work is lost)",
                        null, "process.endInstance", $"{Cpu(p.Cpu, true)} · {Memory(p.PrivateBytes)}", ctx))]));
        list.AddRange(EndRows(row, ctx));
        return list;
    }

    /// <summary>End process / End all N instances (Ctrl+Delete), End process tree; or why not; Explorer restarts instead.</summary>
    private IEnumerable<ResultAction> EndRows(Row row, ActionContext ctx)
    {
        var system = table.System;
        if (ProcessProtection.Reason(row.Name, row.First.Pid, system.OwnPid) is { } reason)
        {
            yield return new ResultAction("Can't end it here", Glyphs.Info, null, Detail: reason, Flags: ActionFlags.Disabled,
                Id: "process.protected");
            yield break;
        }
        if (row.First.Details.Owner == ProcessOwner.Other)
        {
            yield return new ResultAction("Can't end it", Glyphs.Info, null, Detail: "another user's or the system's process",
                Flags: ActionFlags.Disabled, Id: "process.protected");
            yield break;
        }
        if (ProcessProtection.IsShell(row.Name))
        {
            yield return new ResultAction("Restart Windows Explorer", Glyphs.EndTask, () => RestartExplorer(row.Processes),
                Shortcut: Chords.Remove, Detail: "the taskbar and desktop come back; its folder windows close",
                ConfirmTitle: ConfirmText.Again("restart Windows Explorer (its folder windows close)"),
                Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage | ActionFlags.WaitForReply | ActionFlags.KeepOpen,
                ThenQuery: ctx.Query ?? "", Id: "process.restartShell");
            yield break;
        }
        var detail = row.First.Details.Elevation == ElevationState.Yes ? "runs as administrator: may be refused" : null;
        if (row.Group)
            yield return EndRow(row.Name, row.Processes, $"End all {row.Processes.Count} instances",
                $"end all {row.Processes.Count} {row.Name} processes (unsaved work is lost)", Chords.Remove, "process.endAll", detail, ctx);
        else
        {
            yield return EndRow(row.Name, row.Processes, "End process", $"end {row.Name} (unsaved work is lost)", Chords.Remove,
                "process.end", detail, ctx);
            var sample = table.Current;
            var children = sample?.Descendants(row.First) ?? [];
            if (children.Count > 0)
                yield return EndRow(row.Name, [.. children.Reverse(), row.First], "End process tree",
                    $"end {row.Name} and its {children.Count} child {(children.Count == 1 ? "process" : "processes")} (unsaved work is lost)",
                    null, "process.endTree", $"and {children.Count} child {(children.Count == 1 ? "process" : "processes")}", ctx);
        }
    }

    private ResultAction EndRow(string name, IReadOnlyList<ProcessInfo> targets, string title, string confirm, KeyChord? shortcut,
        string id, string? detail, ActionContext ctx) =>
        new(title, Glyphs.EndTask, () => End(name, targets), Shortcut: shortcut, Detail: detail, ConfirmTitle: ConfirmText.Again(confirm),
            Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage | ActionFlags.WaitForReply | ActionFlags.KeepOpen,
            ThenQuery: ctx.Query ?? "", Id: id);

    /// <summary>Ends the processes (children first when it's a tree), skipping protected ones. Throws
    /// <see cref="ActionFailedException"/> (shown on the row) when one couldn't be ended.</summary>
    internal Task End(string name, IReadOnlyList<ProcessInfo> targets) => Task.Run(() =>
    {
        var system = table.System;
        var done = new List<ProcessStamp>();
        int denied = 0, failed = 0, skipped = 0;
        foreach (var target in targets)
        {
            if (ProcessProtection.Reason(target.Name, target.Pid, system.OwnPid) is not null) { skipped++; continue; }
            switch (system.Kill(target.Stamp))
            {
                case KillResult.Ended or KillResult.Gone: done.Add(target.Stamp); break;
                case KillResult.AccessDenied: denied++; break;
                default: failed++; break;
            }
        }
        Log.Info($"end process: {name}: {done.Count} ended, {denied} refused, {failed} failed, {skipped} protected");
        table.Forget(done);
        if (denied + failed == 0) return;
        var why = denied > 0 ? "access denied (it runs as administrator or as another user)" : "see launcher.log";
        throw new ActionFailedException(done.Count == 0 ? $"Couldn't end {name}: {why}" : $"Ended {done.Count}; {denied + failed} not ended: {why}");
    });

    /// <summary>Ends Explorer and starts it again if Windows hasn't within 3 seconds.</summary>
    internal Task RestartExplorer(IReadOnlyList<ProcessInfo> targets) => Task.Run(async () =>
    {
        var system = table.System;
        var ended = targets.Where(t => system.Kill(t.Stamp) is KillResult.Ended or KillResult.Gone).Select(t => t.Stamp).ToList();
        Log.Info($"restart explorer: {ended.Count} of {targets.Count} ended");
        if (ended.Count == 0) throw new ActionFailedException("Couldn't end Windows Explorer: access denied");
        table.Forget(ended);
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(500);
            if (system.Read()?.Any(r => ProcessProtection.IsShell(r.Name) && r.SessionId == system.OwnSession
                && !ended.Contains(new ProcessStamp(r.Pid, r.CreateTime))) == true) return;
        }
        system.StartExplorer();
    });
}
