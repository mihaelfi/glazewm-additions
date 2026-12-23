namespace GlazeLauncher;

/// <summary>
/// One-line hints at the point of use (roadmap D4) for what the footer's own keys don't show: at most one, at the end of
/// the footer where there's room (the first part left out when there isn't), never with a confirmation or an error. Each
/// retires independently on use. A reminder is eligible one day every 45 days of inactivity.
/// </summary>
internal static class Hints
{
    public const string Free = "freeWorkspace", MoveFree = "moveFree", Picker = "workspacePicker", Numbers = "numberedResults";
    public const string Remove = "remove", OnWorkspace = "onWorkspace", Copy = "copy", WebSearch = "webSearch", Help = "help";
    public const string RankLower = "rankLower", OpenAgain = "openAgain";

    /// <summary>Every hint: its text (keys first, drawn as keycaps) and the feature it teaches.</summary>
    public static readonly IReadOnlyDictionary<string, (string Text, string Feature)> All = new Dictionary<string, (string, string)>
    {
        [Free] = ("@free opens on an empty workspace", "workspace.free"),
        [MoveFree] = ("@free moves the whole window", "window.free"),
        [Picker] = ("@ choose workspace", "workspace.go"),
        [Numbers] = ("Hold Ctrl to number results", "results.number"),
        [Remove] = ("Ctrl+Del takes it off Recent", "search.forget"),
        [OnWorkspace] = ("@3 after the text opens it on workspace 3", "workspace.launch"),
        [Copy] = ("Ctrl+C copies its path or address", "file.copy"),
        [WebSearch] = ("?? first searches the web", "web.search"),
        [Help] = ("F1 Help finds a feature by what you want to do", "keys.find"),
        [RankLower] = ("Ctrl+K › Ranking ranks a result lower or higher", "search.adjust"),
        [OpenAgain] = ("Ctrl+↵ opens what this search found last time", "search.recent"),
    };

    public static bool On(HomeSettings home) => home.Hints ?? true;
    internal static int Today => DateOnly.FromDateTime(DateTime.Today).DayNumber;
    internal static bool Due(HomeSettings home, string id, int day) =>
        !home.SeenHints.Contains(id) || home.HintDays.TryGetValue(id, out int last) && day > last && (day - last) % 45 == 0;

    /// <summary>The one hint for what's on screen, or null: a home screen row (Remove from Recent), something that opens
    /// on a workspace, something with a path to copy, a result the user moved down to past the top one (Rank lower or
    /// higher), nothing found (web search), else Help.</summary>
    public static string? For(HomeSettings home, string text, ResultItem? selected, IReadOnlyList<ResultAction>? actions, bool webSearch, bool numbers = false, bool moving = false,
        bool belowTop = false)
    {
        if (!On(home) || selected?.WorkspaceChoice == true) return null;
        var candidates = new List<string>(3);
        if (selected?.Kind == ResultKind.App && actions?.Any(a => a.Id == "app.free" && !a.IsInert) == true && !text.Contains('@'))
            candidates.Add(Free);
        if (moving && actions is not null && WorkspacePicker.MoveMenu(actions) is not null && !text.Contains('@'))
            candidates.Add(MoveFree);
        if (numbers && selected is not null) candidates.Add(Numbers);
        if (selected?.HomeList is "Recent") candidates.Add(Remove);
        if (selected?.Kind == ResultKind.RecentSearch && actions?.Any(a => a.Id == "recentSearch.open") == true) candidates.Add(OpenAgain);
        if (belowTop && text.Length > 0 && selected is not null && actions?.Any(a => a.Id == "ranking.menu") == true) candidates.Add(RankLower);
        if (selected is { LaunchTarget: not null } || selected?.Kind == ResultKind.App) candidates.Add(OnWorkspace);
        if (actions?.Any(a => a.AlsoShortcut == Chords.Copy && a.Id is "path.copy" or "tab.copyUrl" or "url.copy") == true) candidates.Add(Copy);
        if (selected is null && text.Length > 0 && webSearch) candidates.Add(WebSearch);
        candidates.Add(Help);
        return candidates.FirstOrDefault(id => Due(home, id, Today)) is { } hint ? All[hint].Text : null;
    }

    /// <summary>Which hint a used action retires (its feature was used).</summary>
    public static string? RetiredBy(ResultAction action, bool viaShortcut) => action.Id switch
    {
        "app.free" or "app.free.stay" => Free,
        "window.free" or "window.free.stay" => MoveFree,
        "workspace.slot" or "workspace.slot.stay" or "workspace.free" => Picker,
        "recent.remove" => Remove,
        "recentSearch.open" => OpenAgain,
        "ranking.lower" or "ranking.higher" or "ranking.last" => RankLower,
        "open.onTarget" or "open.onTarget.stay" or "app.openOnTarget" or "window.moveToTarget" or "tab.moveToTarget" => OnWorkspace,
        _ when viaShortcut && action.AlsoShortcut == Chords.Copy => Copy,
        _ => null,
    };
}
