namespace GlazeLauncher;

/// <summary>A scope chip: its name, prefix and the search box's placeholder (built-in or a plugin search's).</summary>
internal sealed record ScopeInfo(SearchScope Scope, string Name, char? Prefix, string Placeholder);

/// <summary>A built-in scope chip and what it covers.</summary>
/// <param name="Legend">Its word in the home screen's footer (<c>? files</c>).</param>
/// <param name="Kinds">The kinds of result it shows (All shows every kind).</param>
/// <param name="LooseHint">The placeholder mentions <c>*</c> (any order): where it changes the matching. Not Files, where
/// GlazeIndex matches words in any order anyway; All's own placeholder mentions it already.</param>
/// <param name="Empty">The footer's line when the scope has nothing to list yet (empty box): why, and how to fill it.</param>
internal sealed record ScopeChip(SearchScope Scope, string Name, char? Prefix, string Placeholder, string Legend, ResultKind[] Kinds,
    bool LooseHint = false, string? Empty = null)
{
    public ScopeInfo Info => new(Scope, Name, Prefix, Placeholder);
}

internal static class Scopes
{
    /// <summary>The chips in order, with the prefix that selects each (PowerToys Run's keywords where they fit:
    /// <c>.</c> programs, <c>&lt;</c> Window Walker, <c>?</c> file search, <c>$</c> Windows settings, <c>=</c> calculator; <c>&gt;</c> commands as
    /// in VS Code; <c>^</c> tabs, which PowerToys doesn't have; <c>!</c> the keyboard-shortcut cheat sheet; <c>"</c> clipboard
    /// history, "quoted" text; <c>%</c> environment variables, as Win+R writes them; <c>&amp;</c> running processes, as a shell's
    /// background job). The Windows scope (<c>&lt;</c>) covers
    /// everything already open: windows, browser tabs and Explorer tabs; Tabs (<c>^</c>) both kinds of tab and browser
    /// favorites; Files (<c>?</c>) files, folders, the shortcut folders' contents and typed paths.</summary>
    public static readonly IReadOnlyList<ScopeChip> List =
    [
        new(SearchScope.All, "All", null, "Apps, windows, files…   * any order   @ workspaces", "", []),
        new(SearchScope.Apps, "Apps", '.', "Search apps…", "apps", [ResultKind.App], LooseHint: true),
        new(SearchScope.Windows, "Open windows", '<', "Search open windows and tabs…", "windows and tabs",
            [ResultKind.Window, ResultKind.Tab, ResultKind.ExplorerTab], LooseHint: true, Empty: "No windows open (GlazeWM lists them)"),
        new(SearchScope.Tabs, "Tabs", '^', "Search browser and Explorer tabs…", "tabs",
            [ResultKind.Tab, ResultKind.ExplorerTab, ResultKind.Favorite], LooseHint: true,
            Empty: "No tabs: open Chrome, Edge or Explorer tabs, or add a favorites folder in Settings › Browser & tabs"),
        new(SearchScope.Files, "Files", '?', "Search files and folders…", "files", [ResultKind.File, ResultKind.Shortcut, ResultKind.Path],
            Empty: "Type a few letters to search files, *.zip for a type"),
        new(SearchScope.Env, "Env", '%', "Search environment variables and folders…", "env", [ResultKind.Env]),
        new(SearchScope.Commands, "Commands", '>', "Search commands…", "commands", [ResultKind.Command], LooseHint: true),
        new(SearchScope.Settings, "Windows settings", '$', "Search Windows settings and Control Panel…", "Windows settings", [ResultKind.Setting], LooseHint: true),
        new(SearchScope.Calculator, "Calculator", '=', "Calculate: 2^10, sqrt(2), 200 + 15%, 0xff in bin, 1.5GB in MB…", "calculator",
            [ResultKind.Calculation], Empty: "Type a sum: 2^10, 15% of 80, 1.5GB in MB"),
        new(SearchScope.Keys, "Keys", '!', "Search GlazeWM and launcher keys…", "keys", [ResultKind.Key], LooseHint: true),
        new(SearchScope.Clipboard, "Clipboard", '"', "Search clipboard history…", "clipboard", [ResultKind.Clipboard], LooseHint: true,
            Empty: "Nothing copied yet: text, images and files you copy show here"),
        new(SearchScope.RecentSearches, "Recent searches", ';', "Search your recent searches…", "recent", [ResultKind.RecentSearch],
            LooseHint: true, Empty: "No recent searches yet: what you type before opening a result shows here"),
        new(SearchScope.Processes, "Processes", '&', "Search running processes by name, window title or PID…", "processes",
            [ResultKind.Process], Empty: "Reading the running processes…"),
    ];

    public static ScopeChip Chip(SearchScope scope) => List.First(s => s.Scope == scope);

    public static SearchScope? ForPrefix(char c) =>
        List.FirstOrDefault(s => s.Prefix == c) is { Prefix: not null } hit ? hit.Scope : null;

    public static string Placeholder(SearchScope scope) => Chip(scope).Placeholder;

    /// <summary>The footer of a scope with nothing to list on an empty box (<see cref="ScopeChip.Empty"/>, else "Type to search").</summary>
    public static string EmptyFooter(SearchScope scope) =>
        $"{List.FirstOrDefault(s => s.Scope == scope)?.Empty ?? "Type to search"}   {LauncherKeys.AllHint}   {LauncherKeys.ScopeHint}   {LauncherKeys.CloseHint}";

    /// <summary>The footer's Ctrl+K part: how many of the result's other actions have no key of their own in the footer
    /// ("Ctrl+K +4 actions"), so a shortcut-less one (Move to monitor, Pin to Home) isn't missed.</summary>
    public static string ActionsHint(IReadOnlyList<ResultAction> actions)
    {
        int more = MoreActions(actions);
        return more > 0 ? $"Ctrl+K +{more} actions" : LauncherKeys.ActionsHint;
    }

    /// <summary>How many of the result's other actions have no key of their own in the footer.</summary>
    public static int MoreActions(IReadOnlyList<ResultAction> actions) =>
        actions.Skip(1).Count(a => !a.IsInert && a.Shortcut is null && !(a.IsSubmenu && a.Hint is not null));

    /// <summary>The Actions button's text: its count, and its key ("Actions +4 Ctrl+K"); in the action list, back.</summary>
    public static string ActionsButtonText(IReadOnlyList<ResultAction>? actions, bool inActions) =>
        inActions ? "Esc Back" : actions is { Count: > 0 } && MoreActions(actions) is > 0 and var more ? $"Actions +{more} Ctrl+K" : "Actions Ctrl+K";

    /// <summary>What the search box shows when empty: the scope's placeholder, with the loose prefix mentioned where it
    /// changes the matching (<see cref="ScopeChip.LooseHint"/>).</summary>
    public static string ShownPlaceholder(ScopeInfo info) =>
        List.Any(s => s.Scope == info.Scope && s.LooseHint) ? $"{info.Placeholder}   {Query.LoosePrefix} any order" : info.Placeholder;

    /// <summary>The footer of an empty All scope: the prefixes of the scopes that are available (plugin scopes from
    /// <paramref name="extra"/>, by their chip name), <c>??</c> for web search and <c>#</c> for the window in front when
    /// those are on.</summary>
    public static string HomeFooter(IEnumerable<SearchScope> available, IEnumerable<ScopeInfo>? extra = null, bool frontWindow = false,
        bool webSearch = false)
    {
        var parts = new List<string> { "Type to search" };
        foreach (var chip in List)
        {
            if (chip.Prefix is { } p && available.Contains(chip.Scope)) parts.Add($"{p} {chip.Legend}");
            if (chip.Scope == SearchScope.Files && webSearch) parts.Add($"{WebSearchProvider.Prefix} web");
        }
        foreach (var info in extra ?? [])
            if (info.Prefix is { } p && available.Contains(info.Scope)) parts.Add($"{p} {info.Name}");
        if (frontWindow) parts.Add($"{FrontWindowSource.Prefix} this window");
        parts.Add($"{Query.LoosePrefix} loose");
        parts.Add(LauncherKeys.ScopeHint);
        parts.Add(LauncherKeys.CloseHint);
        return string.Join("   ", parts);
    }

    public static bool Includes(SearchScope scope, ResultKind kind) =>
        scope == SearchScope.All
        // A plugin search's scope shows exactly that search (PluginKinds gives both the same number).
        || (PluginKinds.IsPlugin(scope) ? (int)kind == (int)scope : List.Any(s => s.Scope == scope && s.Kinds.Contains(kind)));
}

/// <summary>A built-in section of the mixed results (All).</summary>
/// <param name="Key">Its name in the settings, never to be renamed: <c>search.sectionSizes.&lt;key&gt;</c>, an entry of
/// <c>search.sectionOrder</c>, and the Settings window's <c>size.&lt;key&gt;</c> field.</param>
/// <param name="Title">Its header in All.</param>
/// <param name="Scope">The scope its "Show all" row opens (and whose prefix its header shows).</param>
/// <param name="Switches">The provider switches (<see cref="ProviderSwitches"/> keys) whose results fill it, the one owning
/// its size first; the section is off when they all are.</param>
/// <param name="MaxRows">The most rows the Settings window offers.</param>
/// <param name="Ordered">It takes part in <see cref="SearchSettings.SectionOrder"/>; the calculator's one row is pinned on top.</param>
internal sealed record SectionInfo(string Key, ResultKind Kind, string Title, SearchScope Scope, string[] Switches,
    int MaxRows = SectionSizes.Max, bool Ordered = true);

/// <summary>
/// The built-in sections of All, in their default order: the one table <see cref="SectionOrder.Default"/>, the search
/// engine's sections, and the Settings window's Search & ranking page (sizes, prefixes, order) read. A new provider with a section of
/// its own adds a <see cref="ResultKind"/>, a row here, a <see cref="SectionSizes"/> property with its
/// <see cref="SectionSizes.ByKind"/> row, and a <see cref="ProviderSwitches"/> property with its key and row (tests check
/// they agree).
/// </summary>
internal static class Sections
{
    public static readonly IReadOnlyList<SectionInfo> All =
    [
        // Typed paths come first: a path typed is what's wanted.
        new(SectionOrder.Paths, ResultKind.Path, "Paths", SearchScope.Files, [ProviderSwitches.PathsKey]),
        new(SectionOrder.Windows, ResultKind.Window, "Open windows", SearchScope.Windows, [ProviderSwitches.WindowsKey]),
        new(SectionOrder.Apps, ResultKind.App, "Apps", SearchScope.Apps, [ProviderSwitches.AppsKey]),
        new(SectionOrder.Shortcuts, ResultKind.Shortcut, "Shortcuts", SearchScope.Files, [ProviderSwitches.ShortcutsKey]),
        new(SectionOrder.Tabs, ResultKind.Tab, "Browser tabs", SearchScope.Tabs, [ProviderSwitches.TabsKey]),
        new(SectionOrder.Favorites, ResultKind.Favorite, "Favorites", SearchScope.Tabs, [ProviderSwitches.FavoritesKey]),
        new(SectionOrder.ExplorerTabs, ResultKind.ExplorerTab, "Explorer tabs", SearchScope.Tabs, [ProviderSwitches.ExplorerTabsKey]),
        new(SectionOrder.Commands, ResultKind.Command, "Commands", SearchScope.Commands,
            [ProviderSwitches.CommandsKey, ProviderSwitches.WindowsActionsKey]),
        new(SectionOrder.Settings, ResultKind.Setting, "Windows settings", SearchScope.Settings, [ProviderSwitches.SettingsPagesKey]),
        new(SectionOrder.Files, ResultKind.File, "Files and folders", SearchScope.Files,
            [ProviderSwitches.FilesKey, ProviderSwitches.FoldersKey, ProviderSwitches.WebSearchKey]),
        new(SectionOrder.Env, ResultKind.Env, "Environment variables", SearchScope.Env, [ProviderSwitches.EnvKey]),
        new(SectionOrder.Keys, ResultKind.Key, "Keys", SearchScope.Keys, [ProviderSwitches.KeysKey]),
        new(SectionOrder.Clipboard, ResultKind.Clipboard, "Clipboard", SearchScope.Clipboard, [ProviderSwitches.ClipboardKey]),
        new(SectionOrder.RecentSearches, ResultKind.RecentSearch, "Recent searches", SearchScope.RecentSearches,
            [ProviderSwitches.RecentSearchesKey]),
        new(SectionOrder.Processes, ResultKind.Process, "Processes", SearchScope.Processes, [ProviderSwitches.ProcessesKey]),
        new(SectionOrder.Calculator, ResultKind.Calculation, "Calculator", SearchScope.Calculator, [ProviderSwitches.CalculatorKey],
            MaxRows: 1, Ordered: false),
    ];

    /// <summary>The sections <see cref="SearchSettings.SectionOrder"/> arranges, in their default order.</summary>
    public static readonly IReadOnlyList<SectionInfo> Ordered = [.. All.Where(s => s.Ordered)];

    public static SectionInfo? ForKey(string key) => All.FirstOrDefault(s => s.Key == key);

    /// <summary>The section a provider switch's results go to.</summary>
    public static SectionInfo ForSwitch(string switchKey) => All.First(s => s.Switches.Contains(switchKey));

    /// <summary>The Settings window's field for a section's rows in All.</summary>
    public static string SizeField(SectionInfo section) => "size." + section.Key;
}
