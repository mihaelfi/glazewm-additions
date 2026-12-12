namespace GlazeLauncher;

/// <summary>
/// One-line hints at the point of use (roadmap D4) for what the footer's own keys don't show: at most one, at the end of
/// the footer where there's room (the first part left out when there isn't), never with a confirmation or an error. Each
/// is retired for good once its feature is used (<c>home.seenHints</c>); Settings › Home screen shows them again. Off with
/// <c>home.hints</c>; unset, it follows <c>home.keysTip</c>, so an install that already dismissed the tip gets none.
/// </summary>
internal static class Hints
{
    public const string Remove = "remove", OnWorkspace = "onWorkspace", Copy = "copy", WebSearch = "webSearch", Help = "help";

    /// <summary>Every hint: its text (keys first, drawn as keycaps) and the feature it teaches.</summary>
    public static readonly IReadOnlyDictionary<string, (string Text, string Feature)> All = new Dictionary<string, (string, string)>
    {
        [Remove] = ("Ctrl+Del takes it off Recent", "search.forget"),
        [OnWorkspace] = ("@3 after the text opens it on workspace 3", "workspace.launch"),
        [Copy] = ("Ctrl+C copies its path or address", "file.copy"),
        [WebSearch] = ("?? first searches the web", "web.search"),
        [Help] = ("F1 Help finds a feature by what you want to do", "keys.find"),
    };

    public static bool On(HomeSettings home) => home.Hints ?? home.KeysTip;

    /// <summary>The one hint for what's on screen, or null: a home screen row (Remove from Recent), something that opens
    /// on a workspace, something with a path to copy, nothing found (web search), else Help.</summary>
    public static string? For(HomeSettings home, string text, ResultItem? selected, IReadOnlyList<ResultAction>? actions, bool webSearch)
    {
        if (!On(home)) return null;
        var candidates = new List<string>(3);
        if (selected?.HomeList is "Recent") candidates.Add(Remove);
        if (selected is { LaunchTarget: not null } || selected?.Kind == ResultKind.App) candidates.Add(OnWorkspace);
        if (actions?.Any(a => a.AlsoShortcut == Chords.Copy && a.Id is "path.copy" or "tab.copyUrl" or "url.copy") == true) candidates.Add(Copy);
        if (selected is null && text.Length > 0 && webSearch) candidates.Add(WebSearch);
        candidates.Add(Help);
        return candidates.FirstOrDefault(id => !home.SeenHints.Contains(id)) is { } hint ? All[hint].Text : null;
    }

    /// <summary>Which hint a used action retires (its feature was used).</summary>
    public static string? RetiredBy(ResultAction action, bool viaShortcut) => action.Id switch
    {
        "recent.remove" => Remove,
        "open.onTarget" or "open.onTarget.stay" or "app.openOnTarget" or "window.moveToTarget" or "tab.moveToTarget" => OnWorkspace,
        _ when viaShortcut && action.AlsoShortcut == Chords.Copy => Copy,
        _ => null,
    };
}
