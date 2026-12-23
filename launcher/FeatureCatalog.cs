namespace GlazeLauncher;

/// <summary>Where a feature lives, for grouping Help.</summary>
internal enum FeatureCategory { Windows, Workspaces, Search, Files, Browser, Clipboard, Settings, Bar, Keys, Plugins }

/// <summary>What using a feature can do, so Help only ever prepares it.</summary>
internal enum FeatureRisk { None, ChangesLayout, Elevated, Private }

/// <summary>Whether a feature can be used now, and if not, why (Help explains it instead of hiding it).</summary>
internal enum FeatureState { Available, NeedsContext, Disabled }

/// <summary>
/// Where Help takes you for a feature. Every route only prepares a view; the user's next ordinary action runs anything.
/// </summary>
internal abstract record FeatureRoute
{
    /// <summary>A scope with text typed in the box ("^", "*.zip").</summary>
    public sealed record Scope(SearchScope Target, string Text = "") : FeatureRoute;
    /// <summary>The <c>#</c> list of the window that was in front, at the action with this ID.</summary>
    public sealed record FrontActions(string? ActionId) : FeatureRoute;
    /// <summary>The selected result's Ctrl+K list, at the action with this ID (Help says to select a result first).</summary>
    public sealed record ResultActions(string ActionId) : FeatureRoute;
    /// <summary>The launcher's settings window, on this control (<see cref="SettingsIndex"/>); null for the window itself.</summary>
    public sealed record LauncherSetting(string? Control) : FeatureRoute;
    /// <summary>The Keys list (<c>!</c>) filtered by this text.</summary>
    public sealed record Keys(string Filter) : FeatureRoute;
    /// <summary>Steps to follow outside the launcher (the bar), shown as text.</summary>
    public sealed record Instructions(string[] Steps) : FeatureRoute;
}

/// <summary>What a feature depends on right now.</summary>
internal sealed record FeatureContext(IReadOnlySet<SearchScope> Scopes, bool FrontWindow, bool GlazeWm, bool WebSearch,
    bool RecentWindows = true, bool Projects = true)
{
    public static readonly FeatureContext Everything = new(GlazeLauncher.Scopes.List.Select(s => s.Scope).ToHashSet(), true, true, true);
}

/// <summary>
/// One user-facing feature: a stable lowercase dotted <paramref name="Id"/> (kept when the wording changes), a short verb-led
/// <paramref name="Title"/>, a one-line <paramref name="Summary"/>, the words people might use for it, examples of today's
/// syntax, the key it's on (an id in <see cref="LauncherKeys"/>), where Help takes you, and the action it's about.
/// </summary>
internal sealed record FeatureDefinition(string Id, string Title, string Summary, FeatureCategory Category, string[] Terms,
    string[] Examples, string? ShortcutId, FeatureRoute Route, string? ActionId = null, FeatureRisk Risk = FeatureRisk.None,
    Func<FeatureContext, (FeatureState State, string? Why)>? Availability = null)
{
    public (FeatureState State, string? Why) StateIn(FeatureContext context) => Availability?.Invoke(context) ?? (FeatureState.Available, null);

    /// <summary>The everyday words for it (roadmap S2, <see cref="FeatureMatcher"/>); null: its title's words.</summary>
    public FeatureIntent? Intent { get; init; }

    /// <summary>The key it's on, as keycaps ("Ctrl+K"), from the one key table; null when it has none.</summary>
    public string? Keys => ShortcutId is { } id && LauncherKeys.ById(id) is { } entry ? string.Join("   ", entry.Combos) : null;
}

/// <summary>
/// The features the launcher offers, in one table (roadmap D1): Help searches it and prepares its routes, and the coverage
/// test checks that every scope, typed syntax and key has an entry. Titles and examples come from the same keys, scopes and
/// action IDs the launcher runs, so they can't drift. Nothing here runs anything or touches the network, a disk or a plugin.
/// </summary>
internal static class FeatureCatalog
{
    private static (FeatureState, string?) Needs(bool ok, string why) => ok ? (FeatureState.Available, null) : (FeatureState.Disabled, why);
    private static Func<FeatureContext, (FeatureState, string?)> Scope(SearchScope scope, string name) =>
        c => Needs(c.Scopes.Contains(scope), $"{name} is turned off (Settings › Search & ranking)");
    private static readonly Func<FeatureContext, (FeatureState, string?)> Front =
        c => !c.FrontWindow ? (FeatureState.Disabled, "The # list is turned off (Settings › Windows & preview)")
            : !c.GlazeWm ? (FeatureState.Disabled, "Needs GlazeWM running") : (FeatureState.Available, null);
    private static readonly Func<FeatureContext, (FeatureState, string?)> Wm = c => Needs(c.GlazeWm, "Needs GlazeWM running");
    private static readonly Func<FeatureContext, (FeatureState, string?)> Selected =
        _ => (FeatureState.NeedsContext, "Select a result first, then Ctrl+K");

    private static FeatureDefinition F(string id, string title, string summary, FeatureCategory category, string terms, string example,
        string? key, FeatureRoute route, string? action = null, FeatureRisk risk = FeatureRisk.None,
        Func<FeatureContext, (FeatureState, string?)>? availability = null) =>
        new(id, title, summary, category, terms.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            example.Split(" | ", StringSplitOptions.RemoveEmptyEntries), key, route, action, risk, availability);

    /// <summary>A feature's everyday words: verbs, objects, qualifiers (space-separated) and phrases ("|"-separated).</summary>
    private static FeatureIntent I(string verbs, string objects, string qualifiers = "", string phrases = "") =>
        new(verbs.Split(' ', StringSplitOptions.RemoveEmptyEntries), objects.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            qualifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries), phrases.Split('|', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The built-in features, in Help's order.</summary>
    public static readonly IReadOnlyList<FeatureDefinition> BuiltIn =
    [
        // ---- windows ----
        F("window.move", "Move this window", "Send the window behind the launcher to another workspace", FeatureCategory.Windows,
            "send move transfer put window workspace desktop current this", "#@3 | #3 | #@ | # then choose a workspace", "syntax.front",
            new FeatureRoute.FrontActions("window.moveTo"), "window.moveTo", FeatureRisk.ChangesLayout, Front) with
        {
            Intent = I("move switch", "window app", "workspace other #num", "move window|other workspace|switch the workspace|to workspace"),
        },
        F("window.bring", "Bring an open window here", "Move a window from another workspace to this one", FeatureCategory.Windows,
            "bring here fetch pull get over window app other workspace", "Ctrl+Enter on a window that's elsewhere", "chord.alternate",
            new FeatureRoute.Scope(SearchScope.Windows), "window.bringHere", FeatureRisk.ChangesLayout, Wm) with
        {
            Intent = I("bring get move pull fetch", "window app browser", "here", "bring here|to me|onto this|where i am|pull here"),
        },
        F("window.switch", "Switch to an open window", "Find any open window, tab or Explorer tab by its name", FeatureCategory.Windows,
            "switch go focus find open window alt tab running", "< then a name", "scope.<", new FeatureRoute.Scope(SearchScope.Windows),
            "window.focus", availability: Scope(SearchScope.Windows, "Open windows")) with
        {
            Intent = I("switch find focus show list go", "window app", "open", "switch window|open window|running window"),
        },
        F("window.monitor", "Move a window to another monitor", "Send the window in front to the workspace shown on another screen",
            FeatureCategory.Windows, "monitor screen display other second", "#monitor", "syntax.front",
            new FeatureRoute.FrontActions("window.monitor"), "window.monitor", FeatureRisk.ChangesLayout, Front) with
        {
            Intent = I("move", "monitor window app browser", "other #num", "other monitor|between monitor|monitor #num"),
        },
        F("window.top", "Keep a window on top", "Keep the window in front above the others (it floats)", FeatureCategory.Windows,
            "top pin always above float", "#top", "syntax.front", new FeatureRoute.FrontActions("window.onTop"), "window.onTop",
            FeatureRisk.ChangesLayout, Front) with
        {
            Intent = I("keep pin stop", "window app", "top above visible sticky cover", "always on top|on top|above other|keep visible|stay on top"),
        },
        F("window.float", "Float a window", "Take the window in front out of the tiling, or put it back", FeatureCategory.Windows,
            "float floating tile tiling free", "#float", "syntax.front", new FeatureRoute.FrontActions("window.float"), "window.float",
            FeatureRisk.ChangesLayout, Front) with
        {
            Intent = I("float toggle remove untile", "window app", "float tile free", "from tile|toggle float"),
        },
        F("window.fullscreen", "Make a window fullscreen", "Toggle fullscreen for the window in front", FeatureCategory.Windows,
            "fullscreen maximize big whole screen", "#full", "syntax.front", new FeatureRoute.FrontActions("window.fullscreen"),
            "window.fullscreen", FeatureRisk.ChangesLayout, Front) with
        {
            Intent = I("toggle fill maximize go", "fullscreen window app", "full whole entire", "entire screen|whole screen"),
        },
        F("window.close", "Close a window", "Close the selected window (Ctrl+W), or end its task", FeatureCategory.Windows,
            "close quit kill end task exit", "Ctrl+W on a window", "chord.close", new FeatureRoute.Scope(SearchScope.Windows),
            "window.close", FeatureRisk.ChangesLayout) with
        {
            Intent = I("close", "window app task", "", "end task|close window"),
        },
        F("process.end", "End a process, like Task Manager", "Running programs with their CPU and memory; End process takes a second Enter",
            FeatureCategory.Windows, "task manager process processes kill end terminate hung frozen responding pid",
            "&chrome | Ctrl+Delete on a process, then Enter", "scope.&", new FeatureRoute.Scope(SearchScope.Processes), "process.end",
            FeatureRisk.None, Scope(SearchScope.Processes, "Processes")) with
        {
            Intent = I("end kill terminate", "process task", "hung frozen responding",
                "task manager|end process|kill process|force quit|not responding"),
        },
        F("window.recent", "Return to recent windows", "The windows (and tabs or documents) you used before this one, first in Open windows",
            FeatureCategory.Windows, "recent return back previous last earlier before interrupted interruption history window tab document",
            "< with nothing typed", "scope.<", new FeatureRoute.Scope(SearchScope.Windows), "window.focus",
            availability: c => !c.Scopes.Contains(SearchScope.Windows) ? (FeatureState.Disabled, "Open windows is turned off (Settings › Search & ranking)")
                : !c.RecentWindows ? (FeatureState.Disabled, "Turn on Recent windows in Settings › Windows & preview")
                : (FeatureState.Available, null)) with
        {
            Intent = I("return go get", "window app", "recent previous last earlier before back",
                "go back to|was using|was working|before the call|previous window|last window|recent window|where i was|take me back|was doing"),
        },

        F("project.save", "Save a project to come back to", "Keep the folders, VS Code folders and pages open now under a name",
            FeatureCategory.Windows, "project save keep session set folders pages tabs later come back resume restore",
            "Save project… | # › Save project…", "project.checklist", new FeatureRoute.Scope(SearchScope.Commands, "save project"),
            availability: c => Needs(c.Projects, "Turn on Projects in Settings › Windows & preview")) with
        {
            Intent = I("save keep remember store", "project session folder page tab set", "later all together",
                "save project|save session|save my work|come back later|save what's open|keep together"),
        },
        F("project.resume", "Resume a saved project", "See which of a project's folders and pages are open and open the missing ones",
            FeatureCategory.Windows, "project resume restore reopen open missing come back saved session continue",
            "Project: name › Open missing", null, new FeatureRoute.Scope(SearchScope.Commands, "project"), "project.openMissing",
            availability: c => Needs(c.Projects, "Turn on Projects in Settings › Windows & preview")) with
        {
            Intent = I("resume restore reopen continue open", "project session folder page tab", "saved missing again back",
                "resume project|restore session|reopen project|open missing|pick up where|continue project|project windows|project back"),
        },
        // ---- workspaces ----
        F("window.free", "Move this window to a free workspace", "Move the whole window. Shift+Enter stays here.",
            FeatureCategory.Workspaces, "move send current front window tab browser empty free unused monitor desktop",
            "#@free | <chrome @free | ^github @free", "syntax.front", new FeatureRoute.FrontActions("window.moveTo"),
            risk: FeatureRisk.ChangesLayout, availability: Front),
        F("results.number", "Pick a result by number", "Hold Ctrl to see numbers. Ctrl+0 picks the tenth result.",
            FeatureCategory.Search, "numbered keyboard ctrl digit quick pick select activate row shortcut",
            "Ctrl+2 | Ctrl+0", "results.number", new FeatureRoute.LauncherSetting("NumberedResults")),
        F("workspace.go", "Go to a workspace", "Type @ to choose or add a number", FeatureCategory.Workspaces,
            "go switch workspace desktop number picker choose", "@3 | @ | chrome @ | #@", "syntax.workspace", new FeatureRoute.Scope(SearchScope.All, "@"),
            availability: Wm) with
        {
            Intent = I("go switch jump change focus", "workspace", "other #num", "go to workspace|switch workspace|change workspace"),
        },
        F("workspace.launch", "Open something on another workspace", "Open an app, file, folder or page on workspace N (Shift: stay here)",
            FeatureCategory.Workspaces, "open launch start on workspace other screen desktop there", "notepad @3 | report.xlsx @21",
            "syntax.workspace", new FeatureRoute.Scope(SearchScope.All), "open.onTarget", availability: Wm) with
        {
            Intent = I("open", "app browser file", "workspace other #num", "open on workspace|on other workspace|app on workspace"),
        },
        F("workspace.free", "Open an app on a free workspace", "Launch on this monitor. Shift+Enter stays here.",
            FeatureCategory.Workspaces, "free empty unused workspace desktop open launch application new window",
            "chrome @free | @free notepad | Ctrl+K then free", "syntax.free",
            new FeatureRoute.Scope(SearchScope.Apps, "@free "), "app.free",
            availability: c => c.GlazeWm ? Scope(SearchScope.Apps, "Apps")(c) : Wm(c)) with
        {
            Intent = I("open launch start", "app window browser", "workspace free empty unused",
                "free workspace|empty workspace|unused workspace|new window on a free workspace"),
        },
        F("workspace.sync", "Sync workspaces to monitors", "Give each monitor its ten workspaces again", FeatureCategory.Workspaces,
            "sync monitors workspaces reset fix arrange", "Ctrl+Alt+R | > sync", null, new FeatureRoute.Scope(SearchScope.Commands, "sync"),
            availability: Wm) with
        {
            Intent = I("sync resync fix repair reconnect reset arrange", "workspace monitor layout group", "dock undock", "after dock|after undock"),
        },

        // ---- search and results ----
        F("app.find", "Find an app", "Start menu apps and programs, and their open windows", FeatureCategory.Search,
            "app application program start launch run open", ". then a name", "scope..", new FeatureRoute.Scope(SearchScope.Apps),
            "app.open", availability: Scope(SearchScope.Apps, "Apps")) with
        {
            Intent = I("find open", "app", "startmenu", "find app"),
        },
        F("app.new", "Open another window of an app", "Start a new instance even when it's running", FeatureCategory.Search,
            "new another second instance window copy", "Ctrl+Enter on a running app", "chord.alternate",
            new FeatureRoute.Scope(SearchScope.Apps), "app.newWindow") with
        {
            Intent = I("open", "window instance app browser copy", "other new fresh again", "other window|new window|new instance|other copy"),
        },
        F("app.admin", "Run as administrator", "Start an app or program elevated", FeatureCategory.Search,
            "admin administrator elevated uac sudo", "Ctrl+Shift+Enter", "chord.admin", new FeatureRoute.Scope(SearchScope.Apps),
            "app.runAsAdmin", FeatureRisk.Elevated) with
        {
            Intent = I("open", "app", "admin administrator elevated", "as admin|as administrator"),
        },
        F("search.actions", "See what a result can do", "Every action of the selected result, numbered", FeatureCategory.Search,
            "actions menu more options what can do right click context", "Ctrl+K | →", "actions",
            new FeatureRoute.ResultActions(""), availability: Selected) with
        {
            Intent = I("show", "action menu option result file app window folder", "more alternative other selected", "more action|result menu|what can i do|can i do with"),
        },
        F("search.loose", "Search words in any order", "Match the words anywhere, letter by letter too", FeatureCategory.Search,
            "loose any order fuzzy words anywhere", "*base tfs", "syntax.loose", new FeatureRoute.Scope(SearchScope.All, "*")) with
        {
            Intent = I("find match", "word order", "loose fuzzy any reverse", "any order|out of order|word order|loose find"),
        },
        F("search.alias", "Give a result a nickname", "An alias finds it by a word of your own", FeatureCategory.Search,
            "alias nickname shorter name rename call", "Ctrl+K › Add alias…", "actions", new FeatureRoute.ResultActions("alias.add"),
            "alias.add", availability: Selected) with
        {
            Intent = I("add give create", "alias name result app folder key", "short", "short name|find key|give name"),
        },
        F("search.pin", "Keep a result on the home screen", "Pin it on top of what an empty search shows", FeatureCategory.Search,
            "pin home favorite keep top always", "Ctrl+K › Pin to Home", "actions", new FeatureRoute.ResultActions("home.pin"),
            "home.pin", availability: Selected) with
        {
            Intent = I("pin keep", "home result", "always", "pin to home|home screen"),
        },
        F("search.forget", "Remove something from Recent", "Take a home screen row off until you use it again", FeatureCategory.Search,
            "remove forget recent history hide delete", "Ctrl+Delete on a home row", "chord.remove",
            new FeatureRoute.ResultActions("recent.remove"), "recent.remove", availability: Selected) with
        {
            Intent = I("remove forget hide", "recent history home row", "", "from recent"),
        },
        F("search.ranking", "Change what comes first", "Why a result is where it is, pin it first for a text or forget it",
            FeatureCategory.Search, "order ranking first top why learned", "Ctrl+K › Ranking", "actions",
            new FeatureRoute.ResultActions("ranking.menu"), "ranking.menu", availability: Selected) with
        {
            Intent = I("change", "order ranking result", "first why", "come first|why first"),
        },
        F("search.adjust", "Rank a result lower or higher", "Push a result down (or up) in every search instead of hiding it; Always last puts it after every other match",
            FeatureCategory.Search, "rank lower higher last demote penalty penalize boost exclude hide offset push down", "Ctrl+K › Ranking › Rank lower",
            "actions", new FeatureRoute.ResultActions("ranking.menu"), "ranking.menu", availability: Selected) with
        {
            Intent = I("exclude hide demote penalize penalise lower boost push rank", "result app ranking", "down last bottom lower higher",
                "rank lower|rank higher|push down|always last|show last|less often|stop showing first|exclude from search|hide result"),
        },
        F("search.commands", "Run a launcher or GlazeWM command", "Reload GlazeWM, pause it, re-index apps…", FeatureCategory.Search,
            "command palette run reload pause redraw quit", "> reload", "scope.>", new FeatureRoute.Scope(SearchScope.Commands),
            availability: Scope(SearchScope.Commands, "Commands")) with
        {
            Intent = I("open", "command palette", "reload pause redraw", "command palette"),
        },
        F("calc.convert", "Calculate or convert units", "Sums, percentages, hex and binary, sizes and units", FeatureCategory.Search,
            "calculate calculator math sum convert units percent hex", "=1.5GB in MB | 200 + 15%", "scope.=",
            new FeatureRoute.Scope(SearchScope.Calculator), availability: Scope(SearchScope.Calculator, "The calculator")) with
        {
            Intent = I("convert calc", "calc unit percentage number gigabyte megabyte hex binary", "", "do math|calc percentage"),
        },
        F("env.find", "Find environment variables", "Their values, and the folders they name", FeatureCategory.Search,
            "environment variable path appdata temp %", "%appdata", "scope.%", new FeatureRoute.Scope(SearchScope.Env),
            availability: Scope(SearchScope.Env, "Environment variables")) with
        {
            Intent = I("find open expand", "variable environment appdata temp", "system", "environment variable|temp folder"),
        },
        F("search.recent", "Search again", "Find a recent search and run it again, or open what it found",
            FeatureCategory.Search, "recent searches history previous earlier typed query again repeat last", "; then a word | ; then Ctrl+Enter",
            "scope.;", new FeatureRoute.Scope(SearchScope.RecentSearches), "recentSearch.again", FeatureRisk.Private,
            Scope(SearchScope.RecentSearches, "Recent searches")) with
        {
            Intent = I("repeat find show list run", "search query", "recent previous earlier last again before",
                "recent searches|previous search|search again|what i searched|last search|searched before"),
        },

        // ---- files ----
        F("file.find", "Find a file or folder", "Search every file on the internal drives", FeatureCategory.Files,
            "file folder document find search where", "?report", "scope.?", new FeatureRoute.Scope(SearchScope.Files),
            availability: Scope(SearchScope.Files, "File search")) with
        {
            Intent = I("find", "file folder", "", "find file"),
        },
        F("file.extension", "Find files of one type", "Filter by extension", FeatureCategory.Files,
            "type extension zip pdf only kind filter", "?*.zip", "scope.?", new FeatureRoute.Scope(SearchScope.Files, "*.zip"),
            availability: Scope(SearchScope.Files, "File search")) with
        {
            Intent = I("find filter show list", "file extension", "zip pdf archive type kind only extension", "file type|by extension|only show"),
        },
        F("file.sort", "Sort files by size or date", "Biggest or newest first", FeatureCategory.Files,
            "sort size date newest biggest largest modified", "?*.zip sort:modified", "scope.?",
            new FeatureRoute.Scope(SearchScope.Files, "sort:modified"), availability: Scope(SearchScope.Files, "File search")) with
        {
            Intent = I("sort order show", "file", "size date first", "by size|by date|first"),
        },
        F("file.path", "Go to a path", "Type a path, a share or %VARIABLE%", FeatureCategory.Files,
            "path folder drive share unc network type location", @"C:\Users | \\server\share | .\", "syntax.path",
            new FeatureRoute.Scope(SearchScope.All, @"C:\")) with
        {
            Intent = I("go type open", "path drive share folder", "unc network", "type path|go to path"),
        },
        F("file.partial", "Find a file by part of its path", "A folder name and part of the file name, in that order",
            FeatureCategory.Files, "partial part path folder fragment parent name remember", @"?src\tools | ?docs/read", "scope.?",
            new FeatureRoute.Scope(SearchScope.Files), availability: Scope(SearchScope.Files, "File search")) with
        {
            Intent = I("find remember", "path file name folder", "partial part fragment parent", "partial path|part of name|parent folder|folder fragment|by path"),
        },
        F("file.browse", "Browse inside a folder", "Look through a folder without opening Explorer", FeatureCategory.Files,
            "browse inside folder contents list explore", "→ on a folder", "right",
            new FeatureRoute.Instructions(["Select a folder", "Press → to look inside; ← goes up, Ctrl+S sorts, Ctrl+F searches all files instead"])) with
        {
            Intent = I("browse navigate list go explore show", "folder content", "inside", "inside folder|folder content|go into"),
        },
        F("file.inside", "Search inside this Explorer folder", "Find files in and below the folder open in Explorer",
            FeatureCategory.Files, "search find inside within subfolders below files explorer",
            "# then Search inside this folder", "syntax.front", new FeatureRoute.FrontActions("explorer.searchIn"), "explorer.searchIn",
            availability: Front) with
        {
            Intent = I("search find locate", "file", "inside within below subfolder only",
                "search inside this folder|search this folder|find in this folder|search in the current folder|files in this folder|search explorer folder|folder i have open|current directory|folder open"),
        },
        F("file.location", "Open a file's or app's location", "Show the file, or the app's program, selected in Explorer", FeatureCategory.Files,
            "location folder explorer show where containing reveal installed program exe executable", "Ctrl+Shift+E", "chord.location",
            new FeatureRoute.ResultActions("path.location"), "path.location", availability: Selected) with
        {
            Intent = I("show find open", "location folder exe app file", "install", "file location|app location|install folder|in explorer"),
        },
        F("file.shell", "Open a terminal there", "A shell in the folder, or in the file's folder", FeatureCategory.Files,
            "terminal shell powershell cmd console prompt here", "Ctrl+Shift+C", "chord.shell",
            new FeatureRoute.ResultActions("shell.menu"), "shell.menu", availability: Selected) with
        {
            Intent = I("open", "shell folder path", "here", "shell here|shell in folder|open shell"),
        },
        F("file.copy", "Copy a path", "Copy the path, address or value of a result", FeatureCategory.Files,
            "copy path address url value clipboard", "Ctrl+C", "chord.copy", new FeatureRoute.ResultActions("path.copy"), "path.copy",
            availability: Selected) with
        {
            Intent = I("copy move", "path folder name location address clipboard", "full selected", "copy path|on clipboard|copy name|copy location"),
        },
        F("file.handler", "Open a file with another app", "Choose the app, or make it the one Enter uses", FeatureCategory.Files,
            "open with app program editor default handler", "Ctrl+K › Open with", "actions",
            new FeatureRoute.ResultActions("file.openWith"), "file.openWith", availability: Selected) with
        {
            Intent = I("open choose use change", "app file handler", "other", "open with|other app|choose app"),
        },

        // ---- browser ----
        F("tab.find", "Find an open tab", "Browser and Explorer tabs, by title or address", FeatureCategory.Browser,
            "tab browser chrome edge page website explorer", "^ then a name", "scope.^", new FeatureRoute.Scope(SearchScope.Tabs),
            "tab.switch", availability: Scope(SearchScope.Tabs, "Tabs")) with
        {
            Intent = I("find switch show", "tab site explorer", "open lost browser", "browser tab|open site|explorer tab|find tab|browser page|page go"),
        },
        F("tab.favorite", "Find a browser favorite", "Bookmarks in the folders you choose", FeatureCategory.Browser,
            "favorite bookmark link saved", "^ then a name", "scope.^", new FeatureRoute.LauncherSetting("FavoriteFolderList")) with
        {
            Intent = I("find add", "favorite browser folder", "", "favorite folder|browser favorite|add favorite"),
        },
        F("tab.review", "Link a review page to its local checkout", "From a review in the browser to its checkout in your editor, and back",
            FeatureCategory.Browser, "review pull request pr code checkout local repository repo folder editor back link",
            "# over a review page › Focus local checkout", "syntax.front", new FeatureRoute.LauncherSetting("ReviewLinksBox")) with
        {
            Intent = I("go link open switch focus", "review checkout repository repo editor code", "local back pull request",
                "pull request|code review|local checkout|back to review|review page|open the repo"),
        },
        F("web.search", "Search the web", "Open a web search for the text", FeatureCategory.Browser,
            "web internet google bing search online", "??how to", "syntax.web", new FeatureRoute.Scope(SearchScope.All, "??"),
            availability: c => Needs(c.WebSearch, "Web search is turned off (Settings › Search & ranking)")) with
        {
            Intent = I("find look web", "web word", "", "web find|look up|find online"),
        },

        // ---- clipboard ----
        F("clipboard.find", "Find something copied earlier", "Text, images and files you copied", FeatureCategory.Clipboard,
            "clipboard copied paste history earlier", "\" then a word", "scope.\"", new FeatureRoute.Scope(SearchScope.Clipboard),
            risk: FeatureRisk.Private, availability: Scope(SearchScope.Clipboard, "Clipboard history")) with
        {
            Intent = I("find recover", "clipboard copy history image text", "earlier previous before ago", "clipboard history|copy earlier|copy text|text i copied|copied a minute"),
        },
        F("clipboard.plain", "Paste without formatting", "Paste a clipboard entry as plain text", FeatureCategory.Clipboard,
            "paste plain text formatting unformatted", "Ctrl+Shift+V", "chord.plainPaste", new FeatureRoute.Scope(SearchScope.Clipboard),
            risk: FeatureRisk.Private, availability: Scope(SearchScope.Clipboard, "Clipboard history")) with
        {
            Intent = I("paste remove", "text format", "plain without unformatted rich", "plain text|without format|rich text|paste plain"),
        },
        F("clipboard.part", "Copy part of a clipboard entry", "Select text in the clipboard preview with the mouse, then Ctrl+C",
            FeatureCategory.Clipboard, "copy part piece some portion select selection highlight preview clipboard text word line mouse",
            "\" then a word, select in the preview, Ctrl+C", "chord.copySelection", new FeatureRoute.Scope(SearchScope.Clipboard),
            risk: FeatureRisk.Private, availability: Scope(SearchScope.Clipboard, "Clipboard history")) with
        {
            Intent = I("copy paste select take", "part piece portion selection text word line preview", "some only partial",
                "copy part|part of|select text|copy selection|paste selection|piece of text|some of the text"),
        },
        F("clipboard.image", "See a copied image bigger", "Show a clipboard image large on the screen and zoom in",
            FeatureCategory.Clipboard, "image picture screenshot bigger large larger zoom enlarge full screen view clipboard",
            "\" then Space on an image, or Ctrl+Enter", "clipboard.viewImage", new FeatureRoute.Scope(SearchScope.Clipboard),
            risk: FeatureRisk.Private, availability: Scope(SearchScope.Clipboard, "Clipboard history")) with
        {
            Intent = I("view see show zoom enlarge open", "image picture screenshot", "bigger large larger full actual size",
                "bigger image|image bigger|zoom image|full screen|actual size|larger picture|see screenshot"),
        },

        // ---- settings ----
        F("settings.launcher", "Change launcher settings", "The launcher's own settings window", FeatureCategory.Settings,
            "settings options preferences configure launcher", "Ctrl+,", "settings", new FeatureRoute.LauncherSetting(null)) with
        {
            Intent = I("change open", "launcher setting key", "", "launcher setting|launcher key|setting for launcher"),
        },
        F("settings.learning", "Control what search remembers", "Turn learning and diagnostics on or off, reset learned order or erase ranking history",
            FeatureCategory.Settings, "privacy remember picks history delete forget reset personalization learning diagnostics", "Ctrl+, › Search & ranking", "settings",
            new FeatureRoute.LauncherSetting("LearnFromPicks")) with
        {
            Intent = I("stop disable erase clear reset", "learning ranking history diagnostics", "private remember",
                "search history|stop remembering|learn from picks|erase ranking|what i type"),
        },
        F("settings.statistics", "View ranking statistics", "See how often your picks were in the top three and where results went as you typed",
            FeatureCategory.Settings, "search stats report accuracy learning diagnostics disappearing results extra typing",
            "Ctrl+, › Ranking statistics", "settings", new FeatureRoute.LauncherSetting("RefreshStatistics")),
        F("settings.width", "Change the launcher's width", "How wide the launcher is", FeatureCategory.Settings,
            "width size wide narrow bigger smaller launcher", "Ctrl+, › Appearance", "settings",
            new FeatureRoute.LauncherSetting("WidthBox")) with
        {
            Intent = I("change resize", "width launcher size", "wide narrow wider narrower", "launcher width|search box"),
        },
        F("settings.consistent", "Make shortcuts mean the same everywhere", "One meaning per key on every result",
            FeatureCategory.Settings, "consistent shortcuts keys ctrl+enter same", "Ctrl+, › Keys", "settings",
            new FeatureRoute.LauncherSetting("ConsistentActions")) with
        {
            Intent = I("keep", "key shortcut action", "consistent same everywhere", "same everywhere|consistent key"),
        },
        F("settings.windows", "Find Windows settings", "Windows Settings pages and Control Panel tools", FeatureCategory.Settings,
            "windows settings control panel system display sound", "$display", "scope.$", new FeatureRoute.Scope(SearchScope.Settings),
            availability: Scope(SearchScope.Settings, "Windows settings")) with
        {
            Intent = I("open change find", "setting controlpanel system", "window monitor", "window setting|system setting|monitor setting|controlpanel"),
        },
        F("settings.present", "Show your keys during a demo", "Present mode shows the keys you press on screen", FeatureCategory.Settings,
            "present demo presentation screencast keys show overlay", ">present to toggle · Ctrl+K to configure | >show keys", null,
            new FeatureRoute.LauncherSetting("PresentOn")) with
        {
            Intent = I("show", "present demo mouse click", "key press", "press key|present mode|mouse click|during present"),
        },
        F("settings.suggest", "Suggest Help for questions in All", "A How to… row when what you type reads like a task",
            FeatureCategory.Settings, "suggest help questions how to everyday words", "Ctrl+, › Search & ranking", "settings",
            new FeatureRoute.LauncherSetting("FeatureSuggestions")) with
        {
            Intent = I("suggest", "help question", "", "suggest help|how to row"),
        },
        F("settings.combine", "Show an open tab and its favorite as one row", "Combine duplicates in All: a page or file that's open shows once",
            FeatureCategory.Settings, "combine merge duplicates duplicate twice same page tab favorite file editor one row",
            "Ctrl+, › Search & ranking", "settings", new FeatureRoute.LauncherSetting("CombineDuplicates")) with
        {
            Intent = I("combine merge hide stop", "duplicate tab favorite file row", "twice same double",
                "shows twice|same page twice|duplicate rows|tab and favorite|one row"),
        },

        // ---- the bar ----
        F("bar.settings", "Customize the bar", "Graphs or compact cards, per screen setup", FeatureCategory.Bar,
            "bar zebar layout widgets cards graphs customize", "a metric on the bar › gear", null,
            new FeatureRoute.Instructions(["Click a metric on the bar (CPU, RAM, GPU…)", "Click the gear in its popup"])) with
        {
            Intent = I("change hide customize", "bar layout widget setting", "compact top", "bar setting|top bar|bar layout"),
        },
        F("bar.timer", "Set a timer", "A countdown on the bar's clock", FeatureCategory.Bar,
            "timer countdown alarm clock minutes", "the clock › Timer", null,
            new FeatureRoute.Instructions(["Click the clock on the bar", "Open the Timer tab and set the minutes"])) with
        {
            Intent = I("set start", "timer clock", "bar", "set timer|start timer"),
        },
        F("bar.memory", "See what uses memory", "The processes using the most RAM", FeatureCategory.Bar,
            "memory ram processes usage what uses", "RAM › Processes", null,
            new FeatureRoute.Instructions(["Click RAM on the bar", "The popup lists the processes using the most"])) with
        {
            Intent = I("eat use show", "memory process app usage", "most top hog", "memory usage|top process|eat memory"),
        },
        F("bar.workspace", "List a workspace's windows from the bar", "See and pick the windows on a workspace without switching to it",
            FeatureCategory.Bar, "workspace windows list picker right click bar which what open", "right-click a workspace on the bar", null,
            new FeatureRoute.Instructions(["Right-click a workspace number on the bar (or Tab to it and press the Menu key or Shift+F10)",
                "The list shows its windows without switching; type to filter, Enter focuses one, Esc closes it"])) with
        {
            Intent = I("list see show pick", "workspace window bar", "which what open other",
                "which windows|windows are open|windows on a workspace|workspace windows|what is open on|windows on workspace #num|right click workspace"),
        },
        F("bar.process", "Find the windows of a busy process", "From a process row in the bar's popups, its windows",
            FeatureCategory.Bar, "process busy cpu ram gpu windows find which belongs show hog", "a process row › Show windows", null,
            new FeatureRoute.Instructions(["Click CPU, RAM, GPU, Storage or Network on the bar",
                "Hover a process row (or Tab to it) and click Show windows: its windows (or its app's) are listed; Enter focuses one"])) with
        {
            Intent = I("find show see focus", "process window app cpu", "busy heavy slow which belong using",
                "windows of a process|busy process|which window is using|process window|find the window of|window using|using cpu"),
        },

        // ---- keys ----
        F("keys.find", "Find keyboard shortcuts", "GlazeWM's keys and the launcher's, searchable", FeatureCategory.Keys,
            "keys keyboard shortcuts hotkeys bindings cheat sheet", "! then a word", "scope.!", new FeatureRoute.Keys(""),
            availability: Scope(SearchScope.Keys, "Keys")) with
        {
            Intent = I("list show find", "key control cheatsheet", "", "keyboard control|cheatsheet"),
        },
    ];

    /// <summary>Keys and action families with no feature of their own, and why (roadmap D4: everything user-facing has a
    /// feature or a reason). The coverage test fails on anything in neither.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotTopics = new Dictionary<string, string>
    {
        ["run"] = "Enter: every feature's example uses it",
        ["chord.stay"] = "Shift: shown with each action it changes (\"+ ⇧ stay\")",
        ["chord.workspace"] = "Ctrl+1–9: part of window.move and workspace.launch",
        ["actions.row"] = "Ctrl+1–0 in the action list: its footer shows it",
        ["selection.move"] = "moving the selection is basic navigation",
        ["selection.emacsDown"] = "moving the selection is basic navigation",
        ["selection.emacsUp"] = "moving the selection is basic navigation",
        ["selection.page"] = "moving the selection is basic navigation",
        ["selection.tab"] = "moving the selection is basic navigation",
        ["right"] = "→: file.browse and search.actions teach it",
        ["scope.cycle"] = "Ctrl+Tab: the scope chips and every footer show it",
        ["scope.all"] = "Backspace back to All: the footer of an empty scope shows it",
        ["actions.back"] = "← back: the action list's footer shows it",
        ["browse.up"] = "part of file.browse (its steps say ← goes up)",
        ["browse.sort"] = "part of file.browse (its steps say Ctrl+S sorts)",
        ["browse.widen"] = "part of file.browse and file.inside (the steps and the footer say Ctrl+F searches all files)",
        ["help"] = "F1 is Help itself",
        ["escape"] = "Esc: every footer shows it",
        // Action families (the part of an action id before the dot).
        ["workspace"] = "the workspace rows inside Move to / Open on workspace ›",
        ["explorer"] = "the # list's Explorer rows: part of window.move's list",
        ["index"] = "Exclude from the index: a GlazeIndex setting, on File index too",
        ["calc"] = "the calculator's own rows: part of calc.convert",
        ["command"] = "running a command: part of search.commands",
        ["clipboard"] = "the clipboard's own rows: part of clipboard.find",
        ["favorite"] = "a favorite's own rows: part of tab.favorite",
        ["files"] = "Start file search: shown only when file search is down",
        ["folder"] = "opening a folder (here or in a new window): part of file.find",
    };

    /// <summary>The features now: the built-in ones, then one per plugin scope (from its chip, prefix and placeholder).</summary>
    public static IReadOnlyList<FeatureDefinition> For(IEnumerable<ScopeInfo> pluginScopes) =>
    [
        .. BuiltIn,
        .. pluginScopes.Select(info => F($"plugin.{(int)info.Scope}", $"Search {info.Name}", info.Placeholder.TrimEnd('…', '.'),
            FeatureCategory.Plugins, info.Name.ToLowerInvariant(), info.Prefix is { } p ? $"{p} then a word" : info.Name, null,
            new FeatureRoute.Scope(info.Scope))),
    ];
}
