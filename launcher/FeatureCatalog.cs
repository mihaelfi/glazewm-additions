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
internal sealed record FeatureContext(IReadOnlySet<SearchScope> Scopes, bool FrontWindow, bool GlazeWm, bool WebSearch)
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

    /// <summary>The built-in features, in Help's order.</summary>
    public static readonly IReadOnlyList<FeatureDefinition> BuiltIn =
    [
        // ---- windows ----
        F("window.move", "Move this window", "Send the window behind the launcher to another workspace", FeatureCategory.Windows,
            "send move transfer put window workspace desktop current this", "#3 | # then Ctrl+3", "syntax.front",
            new FeatureRoute.FrontActions("window.moveTo"), "window.moveTo", FeatureRisk.ChangesLayout, Front),
        F("window.bring", "Bring an open window here", "Move a window from another workspace to this one", FeatureCategory.Windows,
            "bring here fetch pull get over window app other workspace", "Ctrl+Enter on a window that's elsewhere", "chord.alternate",
            new FeatureRoute.Scope(SearchScope.Windows), "window.bringHere", FeatureRisk.ChangesLayout, Wm),
        F("window.switch", "Switch to an open window", "Find any open window, tab or Explorer tab by its name", FeatureCategory.Windows,
            "switch go focus find open window alt tab running", "< then a name", "scope.<", new FeatureRoute.Scope(SearchScope.Windows),
            "window.focus", availability: Scope(SearchScope.Windows, "Open windows")),
        F("window.monitor", "Move a window to another monitor", "Send the window in front to the workspace shown on another screen",
            FeatureCategory.Windows, "monitor screen display other second", "#monitor", "syntax.front",
            new FeatureRoute.FrontActions("window.monitor"), "window.monitor", FeatureRisk.ChangesLayout, Front),
        F("window.top", "Keep a window on top", "Keep the window in front above the others (it floats)", FeatureCategory.Windows,
            "top pin always above float", "#top", "syntax.front", new FeatureRoute.FrontActions("window.onTop"), "window.onTop",
            FeatureRisk.ChangesLayout, Front),
        F("window.float", "Float a window", "Take the window in front out of the tiling, or put it back", FeatureCategory.Windows,
            "float floating tile tiling free", "#float", "syntax.front", new FeatureRoute.FrontActions("window.float"), "window.float",
            FeatureRisk.ChangesLayout, Front),
        F("window.fullscreen", "Make a window fullscreen", "Toggle fullscreen for the window in front", FeatureCategory.Windows,
            "fullscreen maximize big whole screen", "#full", "syntax.front", new FeatureRoute.FrontActions("window.fullscreen"),
            "window.fullscreen", FeatureRisk.ChangesLayout, Front),
        F("window.close", "Close a window", "Close the selected window (Ctrl+W), or end its task", FeatureCategory.Windows,
            "close quit kill end task exit", "Ctrl+W on a window", "chord.close", new FeatureRoute.Scope(SearchScope.Windows),
            "window.close", FeatureRisk.ChangesLayout),

        // ---- workspaces ----
        F("workspace.go", "Go to a workspace", "Type @ and its number", FeatureCategory.Workspaces,
            "go switch workspace desktop number", "@3", "syntax.workspace", new FeatureRoute.Scope(SearchScope.All, "@"),
            availability: Wm),
        F("workspace.launch", "Open something on another workspace", "Open an app, file, folder or page on workspace N (Shift: stay here)",
            FeatureCategory.Workspaces, "open launch start on workspace other screen desktop there", "notepad @3 | report.xlsx @21",
            "syntax.workspace", new FeatureRoute.Scope(SearchScope.All), "open.onTarget", availability: Wm),
        F("workspace.sync", "Sync workspaces to monitors", "Give each monitor its ten workspaces again", FeatureCategory.Workspaces,
            "sync monitors workspaces reset fix arrange", "Ctrl+Alt+R | > sync", null, new FeatureRoute.Scope(SearchScope.Commands, "sync"),
            availability: Wm),

        // ---- search and results ----
        F("app.find", "Find an app", "Start menu apps and programs, and their open windows", FeatureCategory.Search,
            "app application program start launch run open", ". then a name", "scope..", new FeatureRoute.Scope(SearchScope.Apps),
            "app.open", availability: Scope(SearchScope.Apps, "Apps")),
        F("app.new", "Open another window of an app", "Start a new instance even when it's running", FeatureCategory.Search,
            "new another second instance window copy", "Ctrl+Enter on a running app", "chord.alternate",
            new FeatureRoute.Scope(SearchScope.Apps), "app.newWindow"),
        F("app.admin", "Run as administrator", "Start an app or program elevated", FeatureCategory.Search,
            "admin administrator elevated uac sudo", "Ctrl+Shift+Enter", "chord.admin", new FeatureRoute.Scope(SearchScope.Apps),
            "app.runAsAdmin", FeatureRisk.Elevated),
        F("search.actions", "See what a result can do", "Every action of the selected result, numbered", FeatureCategory.Search,
            "actions menu more options what can do right click context", "Ctrl+K | →", "actions",
            new FeatureRoute.ResultActions(""), availability: Selected),
        F("search.loose", "Search words in any order", "Match the words anywhere, letter by letter too", FeatureCategory.Search,
            "loose any order fuzzy words anywhere", "*base tfs", "syntax.loose", new FeatureRoute.Scope(SearchScope.All, "*")),
        F("search.alias", "Give a result a nickname", "An alias finds it by a word of your own", FeatureCategory.Search,
            "alias nickname shorter name rename call", "Ctrl+K › Add alias…", "actions", new FeatureRoute.ResultActions("alias.add"),
            "alias.add", availability: Selected),
        F("search.pin", "Keep a result on the home screen", "Pin it on top of what an empty search shows", FeatureCategory.Search,
            "pin home favorite keep top always", "Ctrl+K › Pin to Home", "actions", new FeatureRoute.ResultActions("home.pin"),
            "home.pin", availability: Selected),
        F("search.forget", "Remove something from Recent", "Take a home screen row off until you use it again", FeatureCategory.Search,
            "remove forget recent history hide delete", "Ctrl+Delete on a home row", "chord.remove",
            new FeatureRoute.ResultActions("recent.remove"), "recent.remove", availability: Selected),
        F("search.ranking", "Change what comes first", "Why a result is where it is, pin it first for a text or forget it",
            FeatureCategory.Search, "order ranking first top why learned", "Ctrl+K › Ranking", "actions",
            new FeatureRoute.ResultActions("ranking.menu"), "ranking.menu", availability: Selected),
        F("search.commands", "Run a launcher or GlazeWM command", "Reload GlazeWM, pause it, re-index apps…", FeatureCategory.Search,
            "command palette run reload pause redraw quit", "> reload", "scope.>", new FeatureRoute.Scope(SearchScope.Commands),
            availability: Scope(SearchScope.Commands, "Commands")),
        F("calc.convert", "Calculate or convert units", "Sums, percentages, hex and binary, sizes and units", FeatureCategory.Search,
            "calculate calculator math sum convert units percent hex", "=1.5GB in MB | 200 + 15%", "scope.=",
            new FeatureRoute.Scope(SearchScope.Calculator), availability: Scope(SearchScope.Calculator, "The calculator")),
        F("env.find", "Find environment variables", "Their values, and the folders they name", FeatureCategory.Search,
            "environment variable path appdata temp %", "%appdata", "scope.%", new FeatureRoute.Scope(SearchScope.Env),
            availability: Scope(SearchScope.Env, "Environment variables")),

        // ---- files ----
        F("file.find", "Find a file or folder", "Search every file on the internal drives", FeatureCategory.Files,
            "file folder document find search where", "?report", "scope.?", new FeatureRoute.Scope(SearchScope.Files),
            availability: Scope(SearchScope.Files, "File search")),
        F("file.extension", "Find files of one type", "Filter by extension", FeatureCategory.Files,
            "type extension zip pdf only kind filter", "?*.zip", "scope.?", new FeatureRoute.Scope(SearchScope.Files, "*.zip"),
            availability: Scope(SearchScope.Files, "File search")),
        F("file.sort", "Sort files by size or date", "Biggest or newest first", FeatureCategory.Files,
            "sort size date newest biggest largest modified", "?*.zip sort:modified", "scope.?",
            new FeatureRoute.Scope(SearchScope.Files, "sort:modified"), availability: Scope(SearchScope.Files, "File search")),
        F("file.path", "Go to a path", "Type a path, a share or %VARIABLE%", FeatureCategory.Files,
            "path folder drive share unc network type location", @"C:\Users | \\server\share | .\", "syntax.path",
            new FeatureRoute.Scope(SearchScope.All, @"C:\")),
        F("file.partial", "Find a file by part of its path", "A folder name and part of the file name, in that order",
            FeatureCategory.Files, "partial part path folder fragment parent name remember", @"?src\tools | ?docs/read", "scope.?",
            new FeatureRoute.Scope(SearchScope.Files), availability: Scope(SearchScope.Files, "File search")),
        F("file.browse", "Browse inside a folder", "Look through a folder without opening Explorer", FeatureCategory.Files,
            "browse inside folder contents list explore", "→ on a folder", "right",
            new FeatureRoute.Instructions(["Select a folder", "Press → to look inside; ← goes up, Ctrl+S sorts"])),
        F("file.location", "Open a file's or app's location", "Show the file, or the app's program, selected in Explorer", FeatureCategory.Files,
            "location folder explorer show where containing reveal installed program exe executable", "Ctrl+Shift+E", "chord.location",
            new FeatureRoute.ResultActions("path.location"), "path.location", availability: Selected),
        F("file.shell", "Open a terminal there", "A shell in the folder, or in the file's folder", FeatureCategory.Files,
            "terminal shell powershell cmd console prompt here", "Ctrl+Shift+C", "chord.shell",
            new FeatureRoute.ResultActions("shell.menu"), "shell.menu", availability: Selected),
        F("file.copy", "Copy a path", "Copy the path, address or value of a result", FeatureCategory.Files,
            "copy path address url value clipboard", "Ctrl+C", "chord.copy", new FeatureRoute.ResultActions("path.copy"), "path.copy",
            availability: Selected),
        F("file.handler", "Open a file with another app", "Choose the app, or make it the one Enter uses", FeatureCategory.Files,
            "open with app program editor default handler", "Ctrl+K › Open with", "actions",
            new FeatureRoute.ResultActions("file.openWith"), "file.openWith", availability: Selected),

        // ---- browser ----
        F("tab.find", "Find an open tab", "Browser and Explorer tabs, by title or address", FeatureCategory.Browser,
            "tab browser chrome edge page website explorer", "^ then a name", "scope.^", new FeatureRoute.Scope(SearchScope.Tabs),
            "tab.switch", availability: Scope(SearchScope.Tabs, "Tabs")),
        F("tab.favorite", "Find a browser favorite", "Bookmarks in the folders you choose", FeatureCategory.Browser,
            "favorite bookmark link saved", "^ then a name", "scope.^", new FeatureRoute.LauncherSetting("FavoriteFolderList")),
        F("web.search", "Search the web", "Open a web search for the text", FeatureCategory.Browser,
            "web internet google bing search online", "??how to", "syntax.web", new FeatureRoute.Scope(SearchScope.All, "??"),
            availability: c => Needs(c.WebSearch, "Web search is turned off (Settings › Search & ranking)")),

        // ---- clipboard ----
        F("clipboard.find", "Find something copied earlier", "Text, images and files you copied", FeatureCategory.Clipboard,
            "clipboard copied paste history earlier", "\" then a word", "scope.\"", new FeatureRoute.Scope(SearchScope.Clipboard),
            risk: FeatureRisk.Private, availability: Scope(SearchScope.Clipboard, "Clipboard history")),
        F("clipboard.plain", "Paste without formatting", "Paste a clipboard entry as plain text", FeatureCategory.Clipboard,
            "paste plain text formatting unformatted", "Ctrl+Shift+V", "chord.plainPaste", new FeatureRoute.Scope(SearchScope.Clipboard),
            risk: FeatureRisk.Private, availability: Scope(SearchScope.Clipboard, "Clipboard history")),

        // ---- settings ----
        F("settings.launcher", "Change launcher settings", "The launcher's own settings window", FeatureCategory.Settings,
            "settings options preferences configure launcher", "Ctrl+,", "settings", new FeatureRoute.LauncherSetting(null)),
        F("settings.width", "Change the launcher's width", "How wide the launcher is", FeatureCategory.Settings,
            "width size wide narrow bigger smaller launcher", "Ctrl+, › Appearance", "settings",
            new FeatureRoute.LauncherSetting("WidthBox")),
        F("settings.consistent", "Make shortcuts mean the same everywhere", "One meaning per key on every result",
            FeatureCategory.Settings, "consistent shortcuts keys ctrl+enter same", "Ctrl+, › Keys", "settings",
            new FeatureRoute.LauncherSetting("ConsistentActions")),
        F("settings.windows", "Find Windows settings", "Windows Settings pages and Control Panel tools", FeatureCategory.Settings,
            "windows settings control panel system display sound", "$display", "scope.$", new FeatureRoute.Scope(SearchScope.Settings),
            availability: Scope(SearchScope.Settings, "Windows settings")),
        F("settings.present", "Show your keys during a demo", "Present mode shows the keys you press on screen", FeatureCategory.Settings,
            "present demo presentation screencast keys show overlay", "tray menu › Present mode", null,
            new FeatureRoute.LauncherSetting("PresentOn")),

        // ---- the bar ----
        F("bar.settings", "Customize the bar", "Graphs or compact cards, per screen setup", FeatureCategory.Bar,
            "bar zebar layout widgets cards graphs customize", "a metric on the bar › gear", null,
            new FeatureRoute.Instructions(["Click a metric on the bar (CPU, RAM, GPU…)", "Click the gear in its popup"])),
        F("bar.timer", "Set a timer", "A countdown on the bar's clock", FeatureCategory.Bar,
            "timer countdown alarm clock minutes", "the clock › Timer", null,
            new FeatureRoute.Instructions(["Click the clock on the bar", "Open the Timer tab and set the minutes"])),
        F("bar.memory", "See what uses memory", "The processes using the most RAM", FeatureCategory.Bar,
            "memory ram processes usage what uses", "RAM › Processes", null,
            new FeatureRoute.Instructions(["Click RAM on the bar", "The popup lists the processes using the most"])),

        // ---- keys ----
        F("keys.find", "Find keyboard shortcuts", "GlazeWM's keys and the launcher's, searchable", FeatureCategory.Keys,
            "keys keyboard shortcuts hotkeys bindings cheat sheet", "! then a word", "scope.!", new FeatureRoute.Keys(""),
            availability: Scope(SearchScope.Keys, "Keys")),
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
