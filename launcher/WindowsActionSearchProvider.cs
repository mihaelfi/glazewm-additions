namespace GlazeLauncher;

/// <summary>One Windows action: its name, the other words that find it, and whether Enter must be pressed twice.</summary>
/// <param name="ConfirmTitle">What the result reads after the first Enter; null runs on the first Enter.</param>
/// <param name="EndsSession">Shut down, restart and sign out: the launcher saves its frecency first.</param>
internal sealed record WindowsAction(SessionAction Action, string Id, string Title, string Glyph, string[] Keywords,
    string? ConfirmTitle = null, bool EndsSession = false)
{
    public string UsageKey => "cmd:win:" + Id;
}

/// <summary>
/// Windows' power and session actions as commands (<c>&gt;</c> and the Commands section of All), subtitled "Windows":
/// lock, sleep, hibernate, shut down, restart, sign out, turn off the screen (also with locking), open and empty the
/// Recycle Bin, and restart into the UEFI firmware settings (only on a PC that started from UEFI). Its own switch
/// (<see cref="ProviderSwitches.WindowsActions"/>). Shut down, restart, sign out, sleep, hibernate, the firmware restart
/// and emptying the bin need a second Enter (<see cref="ActionFlags.Confirm"/>, see <see cref="ResultConfirmation"/>). In All only real word
/// matches count, so a loose subsequence never makes one of them the top hit.
/// </summary>
internal sealed class WindowsActionSearchProvider(IWindowsSession session, Action? beforeSessionEnd = null)
    : IRefreshableSearchProvider, IAliasTargets
{
    private const string Source = "Windows";

    public static readonly WindowsAction[] All =
    [
        new(SessionAction.Lock, "lock", "Lock", "\uE72E", ["lock screen", "lock computer"]),
        new(SessionAction.Sleep, "sleep", "Sleep", "\uE708", ["suspend", "standby"], "Press ↵ again to sleep"),
        new(SessionAction.Hibernate, "hibernate", "Hibernate", "\uE823", ["suspend to disk"], "Press ↵ again to hibernate"),
        new(SessionAction.ShutDown, "shutdown", "Shut down", "\uE7E8", ["shutdown", "power off", "poweroff", "turn off"],
            "Press ↵ again to shut down", EndsSession: true),
        new(SessionAction.Restart, "restart", "Restart", "\uE777", ["reboot"], "Press ↵ again to restart", EndsSession: true),
        new(SessionAction.SignOut, "signout", "Sign out", "\uF3B1", ["log off", "logoff", "log out", "sign off"],
            "Press ↵ again to sign out", EndsSession: true),
        new(SessionAction.ScreenOff, "screenoff", "Turn off screen", "\uE7F4", ["screen off", "monitor off", "display off"]),
        new(SessionAction.LockAndScreenOff, "lockscreenoff", "Lock and turn off screen", "\uE72E",
            ["lock screen off", "lock monitor off", "away"]),
        new(SessionAction.OpenRecycleBin, "openbin", "Open Recycle Bin", "\uE74D", ["trash", "recycle bin", "deleted files"]),
        new(SessionAction.EmptyRecycleBin, "emptybin", "Empty Recycle Bin", "\uE74D", ["empty trash", "empty bin"],
            "Press ↵ again to empty the Recycle Bin"),
        new(SessionAction.RestartToFirmware, "firmware", "UEFI firmware settings", "\uE950",
            ["bios", "uefi", "firmware", "restart to bios", "boot menu"], "Press ↵ again to restart into the firmware settings",
            EndsSession: true),
    ];

    private volatile bool _canSleep = session.CanSleep;
    private volatile bool _canHibernate = session.CanHibernate;
    private readonly bool _hasUefi = session.HasUefi;
    private volatile RecycleBinInfo? _bin;

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.WindowsActionsKey;

    /// <summary>A Windows action's title by its usage key (an alias's target), or null.</summary>
    public string? DescribeAlias(string key) => All.FirstOrDefault(a => a.UsageKey == key)?.Title;

    /// <summary>On each open, in the background: whether sleep and hibernate are on, and what's in the Recycle Bin.</summary>
    public Task RefreshAsync(WmSnapshot snapshot) => Task.Run(() =>
    {
        _canSleep = session.CanSleep;
        _canHibernate = session.CanHibernate;
        _bin = session.RecycleBin();
    });

    /// <summary>The actions this PC offers now.</summary>
    internal IEnumerable<WindowsAction> Offered() => All.Where(a => a.Action switch
    {
        SessionAction.Sleep => _canSleep,
        SessionAction.Hibernate => _canHibernate,
        SessionAction.RestartToFirmware => _hasUefi,
        _ => true,
    });

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;

        foreach (var action in Offered())
        {
            var match = context.WithAlias(action.UsageKey, context.Match(action.Title), out var alias);
            string? keyword = null;
            if (!context.IsHome && alias is null)
            {
                // Another word for it ("power off", "reboot"): shown and highlighted in the subtitle.
                foreach (var word in action.Keywords)
                {
                    var hit = context.Match(word);
                    hit = hit with { Score = hit.Score - 30 };
                    if (hit.CompareTo(match) > 0) { match = hit; keyword = word; }
                }
            }
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(action.UsageKey) : !match.Found) continue;
            if (!context.IsHome && context.Hides(match)) continue;

            var detail = Detail(action);
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.WindowsAction,
                Id = action.UsageKey,
                Title = action.Title,
                Subtitle = keyword is not null ? $"{Source} · {keyword}" : detail is null ? Source : $"{Source} · {detail}",
                SubtitleMatchStart = keyword is not null ? Source.Length + 3 : null,
                Glyph = action.Glyph,
                UsageKey = action.UsageKey,
                MatchedAlias = alias,
                AliasKey = action.UsageKey,
                Actions = _ => [ActionFor(action)],
            }, match);
        }
    }

    /// <summary>The Recycle Bin's contents, what the firmware restart asks for; null for the other actions.</summary>
    private string? Detail(WindowsAction action) => action.Action switch
    {
        SessionAction.EmptyRecycleBin or SessionAction.OpenRecycleBin when _bin is { } bin =>
            bin.Items == 0 ? "already empty" : $"{bin.Items} {(bin.Items == 1 ? "item" : "items")}, {FormatSize(bin.Bytes)}",
        SessionAction.RestartToFirmware => "restarts; asks for administrator rights",
        _ => null,
    };

    /// <summary>Enter's action. Back to the window that was in front for the ones you come back from (lock, sleep, the
    /// screen); an empty bin has nothing to do.</summary>
    internal ResultAction ActionFor(WindowsAction action)
    {
        if (action.Action == SessionAction.EmptyRecycleBin && _bin is { Items: 0 })
            return new ResultAction("The Recycle Bin is empty", action.Glyph, null, Flags: ActionFlags.Disabled);

        var flags = action.Action is SessionAction.Lock or SessionAction.Sleep or SessionAction.Hibernate or SessionAction.ScreenOff
            or SessionAction.LockAndScreenOff
            ? ActionFlags.RestoreFocus : ActionFlags.None;
        if (action.ConfirmTitle is not null) flags |= ActionFlags.Confirm;
        if (action.EndsSession || action.Action == SessionAction.EmptyRecycleBin) flags |= ActionFlags.Destructive;
        return new ResultAction(action.Title, action.Glyph, () => RunAsync(action), Flags: flags, ConfirmTitle: action.ConfirmTitle);
    }

    internal async Task RunAsync(WindowsAction action)
    {
        if (action.EndsSession) beforeSessionEnd?.Invoke();
        await session.Run(action.Action);
        if (action.Action == SessionAction.EmptyRecycleBin) _bin = new RecycleBinInfo(0, 0);
    }

    internal static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return unit == 0 ? $"{bytes} bytes" : $"{size:0.#} {units[unit]}";
    }
}
