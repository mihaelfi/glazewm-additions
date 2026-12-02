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
/// lock, sleep, hibernate, shut down, restart, sign out, turn off the screen and empty the Recycle Bin. Its own switch
/// (<see cref="ProviderSwitches.WindowsActions"/>). Shut down, restart, sign out, sleep, hibernate and emptying the bin
/// need a second Enter (<see cref="ActionFlags.Confirm"/>, see <see cref="ResultConfirmation"/>). In All only real word
/// matches count, so a loose subsequence never makes one of them the top hit.
/// </summary>
internal sealed class WindowsActionSearchProvider(IWindowsSession session, AliasBook aliases, Action? beforeSessionEnd = null)
    : IRefreshableSearchProvider
{
    private const string Source = "Windows";

    public static readonly WindowsAction[] All =
    [
        new(SessionAction.Lock, "lock", "Lock", "\uE72E", ["lock screen", "lock computer"]),
        new(SessionAction.Sleep, "sleep", "Sleep", "\uE708", ["suspend", "standby"], "Press Enter again to sleep"),
        new(SessionAction.Hibernate, "hibernate", "Hibernate", "\uE823", ["suspend to disk"], "Press Enter again to hibernate"),
        new(SessionAction.ShutDown, "shutdown", "Shut down", "\uE7E8", ["shutdown", "power off", "poweroff", "turn off"],
            "Press Enter again to shut down", EndsSession: true),
        new(SessionAction.Restart, "restart", "Restart", "\uE777", ["reboot"], "Press Enter again to restart", EndsSession: true),
        new(SessionAction.SignOut, "signout", "Sign out", "\uF3B1", ["log off", "logoff", "log out", "sign off"],
            "Press Enter again to sign out", EndsSession: true),
        new(SessionAction.ScreenOff, "screenoff", "Turn off screen", "\uE7F4", ["screen off", "monitor off", "display off"]),
        new(SessionAction.EmptyRecycleBin, "emptybin", "Empty Recycle Bin", "\uE74D", ["trash", "empty bin", "recycle bin"],
            "Press Enter again to empty the Recycle Bin"),
    ];

    private volatile bool _canSleep = session.CanSleep;
    private volatile bool _canHibernate = session.CanHibernate;
    private volatile RecycleBinInfo? _bin;

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.WindowsActionsKey;

    /// <summary>A Windows action's title by its usage key (an alias's target), or null.</summary>
    public static string? Describe(string usageKey) => All.FirstOrDefault(a => a.UsageKey == usageKey)?.Title;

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
        _ => true,
    });

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;

        foreach (var action in Offered())
        {
            var match = context.WithAlias(action.UsageKey, Fuzzy.Match(context.Query.Text, action.Title), out var alias);
            string? keyword = null;
            if (!context.IsHome && alias is null)
            {
                // Another word for it ("power off", "reboot"): shown and highlighted in the subtitle.
                foreach (var word in action.Keywords)
                {
                    var hit = Fuzzy.Match(context.Query.Text, word);
                    hit = hit with { Score = hit.Score - 30 };
                    if (hit.CompareTo(match) > 0) { match = hit; keyword = word; }
                }
            }
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(action.UsageKey) : !match.Found) continue;
            if (!context.IsHome && context.Scope == SearchScope.All && match.Quality == MatchQuality.Subsequence) continue;

            var detail = Detail(action);
            yield return new ProviderResult(new ResultItem
            {
                Id = action.UsageKey,
                Title = action.Title,
                Subtitle = keyword is not null ? $"{Source} · {keyword}" : detail is null ? Source : $"{Source} · {detail}",
                SubtitleMatchStart = keyword is not null ? Source.Length + 3 : null,
                Glyph = action.Glyph,
                UsageKey = action.UsageKey,
                MatchedAlias = alias,
                Actions = ActionKits.WithAliases(aliases, action.UsageKey, action.Title, _ => [ActionFor(action)]),
            }, match);
        }
    }

    /// <summary>The Recycle Bin's contents; null for the other actions.</summary>
    private string? Detail(WindowsAction action) => action.Action == SessionAction.EmptyRecycleBin && _bin is { } bin
        ? bin.Items == 0 ? "already empty" : $"{bin.Items} {(bin.Items == 1 ? "item" : "items")}, {FormatSize(bin.Bytes)}"
        : null;

    /// <summary>Enter's action. Back to the window that was in front for the ones you come back from (lock, sleep, the
    /// screen); an empty bin has nothing to do.</summary>
    internal ResultAction ActionFor(WindowsAction action)
    {
        if (action.Action == SessionAction.EmptyRecycleBin && _bin is { Items: 0 })
            return new ResultAction("The Recycle Bin is empty", action.Glyph, null, Flags: ActionFlags.Disabled);

        var flags = action.Action is SessionAction.Lock or SessionAction.Sleep or SessionAction.Hibernate or SessionAction.ScreenOff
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
