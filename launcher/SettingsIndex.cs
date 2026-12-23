namespace GlazeLauncher;

/// <summary>A page of the settings window: its key (deep links, <c>settings:&lt;key&gt;</c>), its title and glyph in the
/// page list, the XAML panel that holds it and that panel's status line, and other names that open it.</summary>
internal sealed record SettingsPageInfo(string Key, string Title, string Glyph, string Panel, string Status, params string[] Aliases);

/// <summary>The settings window's pages, in the order the page list shows them.</summary>
internal static class SettingsPageList
{
    public static readonly IReadOnlyList<SettingsPageInfo> All =
    [
        new("general", "General", "\uE713", "GeneralPage", "GeneralStatus", "hotkey"),
        new("home", "Home screen", "\uE80F", "HomePage", "HomeStatus", "recent"),
        new("appearance", "Appearance", "\uE790", "AppearancePage", "AppearanceStatus", "look", "width", "focusborder", "border"),
        new("keys", "Keys", "\uE765", "KeysPage", "KeysStatus", "keyboard", "navigation"),
        new("search", "Search & ranking", "\uE721", "SearchPage", "SearchStatus", "providers", "ranking", "websearch", "order"),
        new("statistics", "Ranking statistics", "\uE9D2", "StatisticsPage", "StatisticsStatus", "rankingstats", "rankingreport", "searchstats"),
        new("windows", "Windows & preview", "\uE7C4", "WindowsPage", "WindowsStatus", "window", "preview", "frontwindow"),
        new("browser", "Browser & tabs", "\uE774", "BrowserPage", "BrowserStatus", "tabs", "favorites", "bookmarks"),
        new("files", "Files & folders", "\uE8B7", "FilesPage", "FilesStatus", "folders", "shortcuts", "shortcutfolders"),
        new("openwith", "Open with", OpenWith.Glyph, "OpenWithPage", "RuleStatus", "apps"),
        new("index", "File index", "\uEDA2", "IndexPage", "IndexMessage", "glazeindex", "drives"),
        new("clipboard", "Clipboard", ClipboardSearchProvider.PasteGlyph, "ClipboardPage", "ClipboardStatus", "clipboardhistory"),
        new("plugins", "Plugins", PluginParser.DefaultItemGlyph, "PluginsPage", "PluginStatusText", "plugin"),
        new("aliases", "Aliases", "\uE8EC", "AliasPage", "AliasStatus", "alias"),
        new("accessibility", "Accessibility", "\uE776", "AccessibilityPage", "AccessibilityStatus", "screenreader", "motion"),
        new("present", "Present mode", "\uE7F4", "PresentPage", "PresentStatus", "presentation", "demo"),
    ];

    /// <summary>A page by its key, its title or another name, ignoring case, spaces and punctuation ("File index",
    /// "fileindex", "index"); null when none fits. Every key the window ever had still opens a page.</summary>
    public static SettingsPageInfo? Resolve(string? name)
    {
        var wanted = Normalize(name);
        if (wanted.Length == 0) return null;
        return All.FirstOrDefault(p => Normalize(p.Key) == wanted)
            ?? All.FirstOrDefault(p => Normalize(p.Title) == wanted)
            ?? All.FirstOrDefault(p => p.Aliases.Contains(wanted));
    }

    public static int IndexOf(string key)
    {
        for (int i = 0; i < All.Count; i++)
            if (All[i].Key == key) return i;
        return -1;
    }

    private static string Normalize(string? text) =>
        new((text ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}

/// <summary>One setting of the settings window: the XAML control that edits it, the <c>settings.json</c> keys it writes
/// (none for GlazeIndex's own settings and actions such as Clear), a launcher label and alternative names separated by |,
/// keywords, and a title for controls that have no name of their own (lists). IsOn reads the same state as the checkbox
/// when Help lists switches. The page, section, title and description come from the window itself.</summary>
internal sealed record SettingDescriptor(string Control, string[] Keys, string Names, string Keywords = "", string? Title = null,
    string[]? ExactNames = null, Func<LauncherSettings, bool>? IsOn = null, string? Description = null);

/// <summary>Every setting in the settings window, for its search (one row per control; tests check the XAML and
/// <c>settings.json</c> against it). Provider and plugin rows are built in code and searched from their own tables.</summary>
internal static class SettingsIndex
{
    public static readonly IReadOnlyList<SettingDescriptor> All =
    [
        // General
        new("HotkeyBox", ["hotkey"], "Launcher hotkey|launcher shortcut|launcher key|hotkey", "shortcut key alt+space open launcher change"),
        new("GlazeSignalBox", ["glazeSignalMode"], "GlazeWM signal", "glazewm binding mode signal keybinding open"),
        new("WorkspaceOrderLeftToRight", ["workspaceOrder"], "Left to right workspace numbering|workspace numbering|workspace order", "workspaces monitors order left to right primary 11 21 groups numbering",
            IsOn: s => s.WorkspaceOrder == WorkspaceGroups.LeftToRightOrder, Description: "Number workspaces from the leftmost monitor"),
        // Home screen
        new("HomeRecentBox", ["home.recent"], "Recent rows", "rows recent frecency most used empty"),
        new("HomeOpenedBox", ["home.recentlyOpened"], "Recently opened rows", "rows recent files recently opened documents"),
        new("HomeWindowsBox", ["home.openWindows"], "Home window rows", "rows window switcher alt+tab"),
        new("HomeSearchesBox", ["home.recentSearches"], "Home recent searches rows|recent searches on home", "rows recent searches history typed queries ;"),
        new("HomeFavorites", ["home.favorites"], "Home favorites", "bookmarks favourites recent",
            IsOn: s => s.Home.Favorites, Description: "Show favorites on the home screen"),
        new("HomeKeysTip", ["home.keysTip"], "First run tip|keys tip", "tip hint help f1 ctrl+k first run",
            IsOn: s => s.Home.KeysTip, Description: "Show the first-run tip about Help and keyboard shortcuts"),
        new("HomeHints", ["home.hints"], "Home hints|hints", "hints tips teach shortcuts point of use footer learn",
            IsOn: s => Hints.On(s.Home), Description: "Show shortcut hints until you use them"),
        new("HomeHintsReset", ["home.seenHints", "home.hintDays"], "Show hints again|restore hints|reset hints|show the hints again", "hints tips again reset show seen retired", "Show the hints again"),
        new("HomePinsClear", ["home.pinned"], "Home pins|unpin all", "pin pinned pins home screen top unpin", "Pinned to the home screen"),
        new("HiddenRecentReset", ["home.hiddenRecent"], "Restore hidden recent items|restore hidden files", "removed hidden recent recently opened files show again restore", "Removed from Recently opened"),
        // Appearance
        new("WidthBox", ["windowWidth"], "Launcher width|window width", "launcher size wide window width pixels"),
        new("DiscoveryButtons", ["home.discoveryButtons"], "Discovery buttons", "buttons this window actions help mouse click discover",
            IsOn: s => s.Home.DiscoveryButtons, Description: "Show buttons for This window, Actions and Help"),
        new("FocusBorderOn", ["focusBorder.enabled"], "Focus border|window border", "outline frame highlight active focused window border",
            IsOn: s => s.FocusBorder.Enabled, Description: "Draw a border around the focused window"),
        new("FocusBorderWidthBox", ["focusBorder.width"], "Focus border width|border thickness", "border thickness width pixels"),
        new("FocusBorderRadiusBox", ["focusBorder.cornerRadius"], "Focus border radius", "border rounded round corners radius"),
        new("FocusBorderColorBox", ["focusBorder.color"], "Focus border color|focus border colour|border color|border colour", "border colour color hex rgb transparent glazewm"),
        // Keys
        new("KeysHotkeyBox", ["cheatSheetHotkey"], "Keyboard shortcuts hotkey|cheat sheet hotkey", "cheat sheet keyboard shortcuts keybindings list hotkey !"),
        new("SwitchToEnglish", ["switchToEnglish"], "Switch to English|English input", "language layout input hebrew keyboard",
            IsOn: s => s.SwitchToEnglish, Description: "Switch the input language when the launcher opens"),
        new("EmacsKeys", ["navigation.emacsKeys"], "Emacs keys|navigation keys", "emacs vim fzf ctrl+j ctrl+n ctrl+p ctrl+u move selection navigation",
            IsOn: s => s.Navigation.EmacsKeys, Description: "Move through results with Ctrl+J, Ctrl+N, Ctrl+P and Ctrl+U"),
        new("NumberedResults", ["navigation.numberedResults"], "Numbered results|result numbers|number shortcuts", "ctrl digit ctrl+1 quick select pick row workspace shortcuts",
            IsOn: s => s.Navigation.NumberedResults, Description: "Use Ctrl+digits to activate search results"),
        new("WordStartActionFilter", ["navigation.wordStartActionFilter"], "Action filter", "actions ctrl+k filter initials word start",
            IsOn: s => s.Navigation.WordStartActionFilter, Description: "Match word starts and initials in the Ctrl+K menu"),
        new("ConsistentActions", ["actions.consistent"], "Consistent shortcuts|consistent actions",
            "consistent chords shortcuts ctrl+enter ctrl+shift+enter same meaning every result order ctrl+k actions",
            IsOn: s => s.Actions.Consistent, Description: "Use the same shortcuts and action order across result types"),
        // Search & ranking
        new("ProviderGrid", ["search.providers", "search.sectionSizes"], "Search providers|providers|search sources", "providers sources switch on off rows in all size prefix scope", "What the launcher searches"),
        new("SectionOrderList", ["search.sectionOrder"], "Section order|search order", "section order sort arrange move up down", "Order of the sections in All"),
        new("RecentSearchesKeepBox", ["search.recentSearchesKeep"], "Recent searches kept|search history size", "recent searches history keep how many limit typed queries ;"),
        new("RecentSearchesClear", [], "Clear recent searches|clear search history|forget searches", "recent searches history clear delete forget privacy typed queries ;", "Clear recent searches"),
        new("OpenWindowsFirst", ["search.openWindowsFirst"], "Open windows first", "ranking rank windows first order",
            IsOn: s => s.Search.OpenWindowsFirst, Description: "Give open windows priority in search results"),
        new("RefreshStatistics", [], "Ranking statistics|ranking stats|ranking report|search statistics|search stats|search accuracy",
            "ranking diagnostics learning accuracy top three disappearing results picks typing report", "Ranking statistics",
            Description: "See where your picks appeared and compare both search orders"),
        new("RankingDiagnostics", ["search.rankingDiagnostics"], "Ranking diagnostics", "history pick log local diagnostics ranking privacy",
            IsOn: s => s.Search.RankingDiagnostics, Description: "Keep a local log of search picks for troubleshooting"),
        new("LearnFromPicks", ["search.learnFromPicks"], "Learn from picks|learning|stop learning|ranking learning", "learn learned picks ranking order adapt smart frecency latch typed text first",
            IsOn: s => s.Search.LearnFromPicks, Description: "Use past selections to rank future results"),
        new("DemoteBuildFolders", ["search.demoteBuildFolders"], "Demote build folders",
            "rank lower demote dependency build folders node_modules bin obj dist target packages noise files ranking",
            IsOn: s => s.Search.DemoteBuildFolders, Description: "Rank files from build and dependency folders lower"),
        new("CombineDuplicates", ["search.combineDuplicates"], "Combine duplicates|merge duplicates",
            "combine merge duplicates duplicate same page tab favorite file editor one row twice",
            IsOn: s => s.Search.CombineDuplicates, Description: "Group results that open the same page or file"),
        new("BuildFoldersBox", ["search.buildFolders"], "Build folder names",
            "dependency build folder names node_modules bin obj dist target packages .git noise list", "Dependency and build folder names"),
        new("RankAdjustList", ["search.rankAdjustments"], "Ranking adjustments|rank lower|rank higher|always last",
            "rank lower higher last first demote penalty penalize penalise boost exclude hide offset push down result app ranking adjustments",
            "Results you ranked lower or higher"),
        new("OldPins", [], "Review older pins", "older truncated ambiguous ranking pins", "Review older pins"),
        new("EraseRanking", [], "Erase ranking history|clear ranking history", "erase history recent pins unpin diagnostics privacy", "Erase ranking history"),
        new("ResetRanking", [], "Reset learned ordering|reset ranking", "reset forget clear learned ordering ranking picks", "Reset learned ordering"),
        new("FeatureSuggestions", ["search.featureSuggestions"], "Help suggestions|feature suggestions",
            "help how to suggest suggestions questions everyday language task phrase offer", "Suggest Help for questions",
            IsOn: s => s.Search.FeatureSuggestions, Description: "Suggest Help for questions in All"),
        new("WebSearchUrlBox", ["search.webSearchUrl"], "Web search engine|search engine", "web search engine bing google duckduckgo ?? address url"),
        // Windows & preview
        new("FrontWindowOn", ["frontWindow.enabled"], "Front window actions|current window actions", "# front window foreground current window actions move",
            IsOn: s => s.FrontWindow.Enabled, Description: "Use # to act on the window you were just in"),
        new("FrontWindowHomeRow", ["frontWindow.homeRow"], "This window home row", "this window row home screen",
            IsOn: s => s.FrontWindow.HomeRow, Description: "Show This window on the home screen"),
        new("ProjectsOn", ["projects.enabled"], "Projects|project support",
            "project projects save resume session workspace set folders pages open missing come back later",
            IsOn: s => s.Projects.Enabled, Description: "Save and resume groups of windows, pages and folders"),
        new("WindowRecent", ["windowActions.recentWindows"], "Recent windows",
            "recent windows return back previous last window history interruption used before go back",
            IsOn: s => s.WindowActions.RecentWindows, Description: "Return to previously focused windows"),
        new("WindowRecentItems", ["windowActions.recentItems"], "Recent window items",
            "recent tab document editor exact return back previous last tab file history",
            IsOn: s => s.WindowActions.RecentItems, Description: "Return to a specific tab or document in a recent window"),
        new("WindowRunAsAdmin", ["windowActions.runAsAdmin"], "Administrator actions for windows|run as administrator", "administrator admin elevated uac restart",
            IsOn: s => s.WindowActions.RunAsAdmin, Description: "Offer Open and Restart as administrator in Ctrl+K"),
        new("RestartTimeoutBox", ["windowActions.restartTimeoutSeconds"], "Restart timeout", "restart timeout wait seconds administrator"),
        new("ProcessesShowAll", ["processes.showAllUsers"], "Show all processes|other users' processes",
            "processes task manager all users services other session &",
            IsOn: s => s.Processes.ShowAllUsers, Description: "List other users' and system processes in Processes"),
        new("ProcessesGroup", ["processes.groupByExe"], "Group processes by program|one row per program",
            "processes group instances msedge chrome program exe &",
            IsOn: s => s.Processes.GroupByExe, Description: "Show one row per program in Processes"),
        new("ProcessesRefreshBox", ["processes.refreshSeconds"], "Processes refresh|process refresh rate",
            "processes refresh update interval seconds live cpu &"),
        new("PreviewOn", ["preview.enabled"], "Window preview|preview|previews|window previews|live preview", "preview thumbnail live alt+tab",
            IsOn: s => s.Preview.Enabled, Description: "See the selected window beside the launcher"),
        new("PreviewClipboardOn", ["preview.clipboard"], "Clipboard preview|clipboard previews", "preview clipboard entry image text select copy part zoom",
            IsOn: s => s.Preview.Clipboard, Description: "Preview copied text, images and files"),
        new("PreviewWrap", ["preview.wrap"], "Preview wrapping|wrap preview", "preview wrap long lines code clipboard",
            IsOn: s => s.Preview.Wrap, Description: "Wrap long lines in the clipboard preview"),
        new("PreviewTabCaptures", ["preview.tabCaptures"], "Tab captures|tab previews", "preview screenshot capture browser tab",
            IsOn: s => s.Preview.TabCaptures, Description: "Show captured previews of browser tabs"),
        new("PreviewWidthBox", ["preview.width"], "Preview width|preview size", "preview size width pixels"),
        new("PreviewAuto", ["preview.position"], "Preview position", "preview position side left right below where", "Where the preview goes"),
        // Browser & tabs
        new("MatchTabUrls", ["browserTabs.matchUrls"], "Match tab URLs|search tab urls|tab urls", "tabs url address match chrome edge",
            IsOn: s => s.BrowserTabs.MatchUrls, Description: "Find tabs by web address as well as title"),
        new("InferTabUrls", ["browserTabs.inferUrls"], "Infer tab URLs", "tabs url history background guess",
            IsOn: s => s.BrowserTabs.InferUrls, Description: "Use browser history to infer tab addresses"),
        new("ReviewLinksBox", ["reviewLinks"], "Review links",
            "review pull request pr code review checkout local folder repository repo link editor back to review", "Review links"),
        new("TabSiteIcons", ["browserTabs.siteIcons"], "Tab site icons|site icons|favicons", "favicon site icons tabs favorites",
            IsOn: s => s.BrowserTabs.SiteIcons, Description: "Show website icons for tabs and favorites"),
        new("FavoriteFolderList", ["favorites.folders"], "Favorite folders|favorites folders|bookmark folders", "bookmarks favourites folders launcher favorites", "Favorites folders"),
        new("DetectOpenFavorites", ["favorites.detectOpen"], "Detect open favorites", "bookmarks favourites open already tab badge",
            IsOn: s => s.Favorites.DetectOpen, Description: "Mark favorites that are already open"),
        // Files & folders
        new("OpenFoldersInTab", ["folders.openIn"], "Open folders in tabs|open folders in a new tab|open folders in new tabs|folder behavior", "explorer tab folder window open",
            IsOn: s => s.Folders.OpenIn == FolderSettings.Tab, Description: "Open folders in Explorer tabs"),
        new("ShellAuto", ["shell.default"], "Default shell|preferred shell", "shell terminal powershell pwsh cmd command prompt console default open shell here", "Shell listed first"),
        new("FileMinLettersBox", ["search.fileMinLetters"], "Minimum file search letters|file search minimum", "file search letters characters minimum start glazeindex"),
        new("ShortcutFolderList", ["indexedFolders"], "Shortcut folders", "shortcut folders links lnk network shares ?", "Shortcut folders"),
        new("ShortcutBadge", ["indexedFolders"], "Shortcut badge", "shortcut folder badge label tag"),
        // Open with
        new("RuleList", ["openWith"], "Open with rules", "open with apps program editor file types extensions rules", "Your apps for Open with"),
        new("RuleName", ["openWith"], "Open with rule name", "open with app name"),
        new("RuleExe", ["openWith"], "Open with executable", "open with program exe path browse"),
        new("RuleArgs", ["openWith"], "Open with arguments", "open with arguments command line {path}"),
        new("RuleExts", ["openWith"], "Open with extensions", "open with file types extensions"),
        new("RuleEnter", ["openWith"], "Open with default", "open with enter default app"),
        new("SolutionIdes", ["openWithSolutionIdes"], "Solution editors", "visual studio rider vs code vscode sln slnx solution ide",
            IsOn: s => s.OpenWithSolutionIdes, Description: "Suggest installed editors for Visual Studio solutions"),
        // File index
        new("IndexAutoStart", ["fileIndex.autoStart"], "File index auto start", "glazeindex file index start automatically",
            IsOn: s => s.FileIndex.AutoStart, Description: "Start the file index automatically"),
        new("DriveList", [], "Indexed drives", "glazeindex drives disks ntfs index", "Indexed drives"),
        new("ExcludedList", [], "Excluded folders|index exclusions", "glazeindex exclude excluded ignore folders", "Excluded folders"),
        new("Demoted", [], "Demoted folders", "glazeindex demote rank lower pushed down folder names"),
        new("DemotedAtRoot", [], "Root folder demotion", "glazeindex demote rank lower drive root folder names"),
        new("SearchHidden", [], "Search hidden files|hidden files", "glazeindex hidden system files"),
        // Clipboard
        new("ClipboardOn", ["search.providers.clipboard"], "Clipboard history|clipboard", "clipboard history on off keep copy paste",
            IsOn: s => s.Search.Providers.Clipboard, Description: "Remember copied items. Turning this off deletes the history."),
        new("ClipboardKeep", ["clipboard.keepAfterRestart"], "Keep clipboard after restart|keep clipboard history after restart|clipboard retention|persist clipboard|keep clipboard after reboot|save clipboard history", "clipboard keep restart reboot persist",
            IsOn: s => s.Clipboard.KeepAfterRestart, Description: "Retain copied items between launcher sessions"),
        new("ClipboardImagesOn", ["clipboard.images"], "Clipboard images", "clipboard images pictures png screenshots",
            IsOn: s => s.Clipboard.Images, Description: "Include images in clipboard history"),
        new("ClipboardFilesOn", ["clipboard.files"], "Clipboard files", "clipboard files paths explorer copy",
            IsOn: s => s.Clipboard.Files, Description: "Include copied files in clipboard history"),
        new("ClipboardRichOn", ["clipboard.richText"], "Clipboard formatting|rich text clipboard", "clipboard formatting html rtf rich text word outlook",
            IsOn: s => s.Clipboard.RichText, Description: "Keep formatting when copying rich text"),
        new("ClipboardPlainFirst", ["clipboard.pastePlainByDefault"], "Paste plain by default", "clipboard paste plain text formatting",
            IsOn: s => s.Clipboard.PastePlainByDefault, Description: "Paste clipboard entries without formatting by default"),
        new("ClipboardSizeBox", ["clipboard.maxSizeMB"], "Clipboard size limit", "clipboard size space disk limit mb gb", "Clipboard history size"),
        new("ClipboardEntriesBox", ["clipboard.keepEntries"], "Clipboard entry limit", "clipboard entries limit count"),
        new("ClipboardDaysBox", ["clipboard.keepDays"], "Clipboard age limit", "clipboard days age limit"),
        new("ClipboardAppList", ["clipboard.excludedApps"], "Clipboard exclusions|excluded clipboard apps", "clipboard exclude programs apps password manager keepass private", "Programs never recorded"),
        new("ClipboardClearHour", [], "Clear clipboard history|delete clipboard history|erase clipboard history|clear the clipboard history", "clipboard clear delete erase wipe history hour day everything", "Clear the clipboard history"),
        // Plugins
        new("PluginPanel", ["plugins"], "Plugins|plugin|extensions", "plugins extensions vs code vscode scripts stdio", "Plugins"),
        // Aliases
        new("AliasesEverywhere", ["aliasesEverywhere"], "Aliases everywhere", "aliases every kind of result",
            IsOn: s => s.AliasesEverywhere, Description: "Allow nicknames for every kind of result"),
        new("AliasList", ["aliases"], "All aliases", "aliases nicknames names rename remove", "All aliases"),
        // Accessibility
        new("AnnounceResults", ["accessibility.announceResults"], "Announce results|screen reader", "screen reader narrator nvda speak read aloud announce",
            IsOn: s => s.Accessibility.AnnounceResults, Description: "Announce search results to screen readers"),
        new("ReduceMotion", ["accessibility.reduceMotion"], "Reduce motion|reduced motion|animations", "animation motion animations",
            IsOn: s => s.Accessibility.ReduceMotion, Description: "Skip launcher and Present mode animations"),
        // Present mode
        new("PresentOn", [], "Present mode|presentation|presenting", "present mode demo presentation presenting screencast show keys overlay keystrokes on off",
            "Present mode", CommandSearchProvider.PresentCommand.Words,
            Description: "Use >present to toggle shortcuts on screen or Ctrl+K to configure"),
        new("PresentDisplays", ["presentMode.display", "presentMode.displayName"], "Present mode display|choose presentation screen|presentation screen|presentation display", "present display monitor screen", "Present mode display"),
        new("PresentPause", [], "Pause presenting|resume presenting|pause present mode|resume present mode|pause presentation|resume presentation", "pause resume presenting", "Pause or resume presenting"),
        new("PresentClear", [], "Clear presentation cards|clear keys", "clear presentation history", "Clear cards"),
        new("PresentReplay", [], "Replay last shortcut|repeat last key", "replay shortcut", "Replay last shortcut"),
        new("PresentPreview", [], "Preview Present mode|preview keys", "preview presentation demo", "Preview Present mode"),
        new("PresentPauseKey", ["presentMode.pauseKey"], "Presentation pause shortcut", "pause key hotkey", "Presentation pause shortcut"),
        new("PresentAlignment", ["presentMode.alignment"], "Presentation alignment", "left center right alignment", "Presentation alignment"),
        new("PresentCompact", [], "Compact presentation preset", "compact preset", "Compact presentation preset"),
        new("PresentLesson", [], "Teaching preset", "teaching preset", "Teaching preset"),
        new("PresentTeaching", ["presentMode.teaching"], "Teach shortcuts by clicking", "present teaching mouse", IsOn: s => s.PresentMode.Teaching),
        new("PresentStrict", ["presentMode.strictDisplay"], "Require presentation display", "present strict disconnect monitor", IsOn: s => s.PresentMode.StrictDisplay),
        new("PresentPrivate", ["presentMode.privateView"], "Private launcher view", "present hide recent files private audience", IsOn: s => s.PresentMode.PrivateView),
        new("PresentBar", ["presentMode.barActions"], "Presentation bar captions|show Zebar actions", "present zebar workspace timer", IsOn: s => s.PresentMode.BarActions),
        new("PresentPosition", ["presentMode.position"], "Present mode position", "present position bottom top where", "Present mode position"),
        new("PresentSize", ["presentMode.size"], "Present mode size|bigger keys|larger keys|larger shortcuts", "present size small medium large", "Present mode size"),
        new("PresentIdleBox", ["presentMode.idleSeconds"], "Present mode timeout", "present fade idle seconds"),
        new("PresentLinesBox", ["presentMode.maxLines"], "Present mode lines", "present lines limit"),
        new("PresentKeep", ["presentMode.keepUntilNextKey"], "Keep until next key", "present keep lines fade",
            IsOn: s => s.PresentMode.KeepUntilNextKey, Description: "Keep displayed keys visible until the next keypress"),
        new("PresentWindows", ["presentMode.windowsShortcuts"], "Present mode Windows shortcuts", "present windows shortcuts ctrl+c alt+tab",
            IsOn: s => s.PresentMode.WindowsShortcuts, Description: "Include common Windows shortcuts in Present mode"),
        new("PresentOutcome", ["presentMode.outcome"], "Present mode outcomes", "present outcome result what the key did",
            IsOn: s => s.PresentMode.Outcome, Description: "Show what a shortcut did in Present mode"),
        new("PresentRipple", ["presentMode.clickRipple"], "Click ripple|mouse ripple|show mouse clicks|show clicks|highlight clicks|hide mouse clicks", "present mouse click ring ripple",
            IsOn: s => s.PresentMode.ClickRipple, Description: "Highlight mouse clicks during a presentation"),
    ];

    /// <summary>One row per provider switch: name and what it finds. Its rows in All (or the section it shares) and its prefix
    /// come from <see cref="Sections"/>.</summary>
    internal static readonly (string Key, string Title, string Detail)[] ProviderRows =
    [
        (ProviderSwitches.AppsKey, "Apps", "Start menu and Store apps"),
        (ProviderSwitches.WindowsKey, "Open windows", "Windows GlazeWM manages, by title or program"),
        (ProviderSwitches.TabsKey, "Browser tabs", "Open Chrome and Edge tabs"),
        (ProviderSwitches.FavoritesKey, "Browser favorites", "Bookmarks in the folders named on the Browser & tabs page, from Edge and Chrome"),
        (ProviderSwitches.ExplorerTabsKey, "Explorer tabs", "Open File Explorer tabs, by folder name or path"),
        (ProviderSwitches.FoldersKey, "Known folders", "Home, Desktop, Downloads, Documents, Pictures, Music, Videos"),
        (ProviderSwitches.FilesKey, "Files and folders", "From the file index (GlazeIndex), and Windows' recently opened items"),
        (ProviderSwitches.ShortcutsKey, "Shortcut folders", "Everything in the folders listed on the Files & folders page: shortcuts, links and files"),
        (ProviderSwitches.PathsKey, "Typed paths", "C:\\Win, \\\\server\\share, ~\\Docs, .\\ (from the Explorer folder in front): the path and the items that complete it; ~ notes searches inside a folder"),
        (ProviderSwitches.EnvKey, "Environment variables", "%user, %appd, %temp: user, system and session variables and folders such as Startup and SendTo; a path value opens, others copy. Secret-looking names are hidden. 0 rows = only after %"),
        (ProviderSwitches.CommandsKey, "Commands", "GlazeWM and launcher commands"),
        (ProviderSwitches.WindowsActionsKey, "Windows actions", "Lock, sleep, shut down, restart, sign out, screen off, the Recycle Bin, UEFI firmware settings"),
        (ProviderSwitches.SettingsPagesKey, "Windows Settings", "Settings pages and Control Panel tools for this Windows version (Display, Wi-Fi, Device Manager, environment variables…)"),
        (ProviderSwitches.CalculatorKey, "Calculator", "Math: 2^10, sqrt(2), 200 + 15%, 0xff in bin, 1.5GB in MB; Enter copies the result. Rows in All: 1 = a result on top when you type math, 0 = only after ="),
        (ProviderSwitches.KeysKey, "Keyboard shortcuts", "GlazeWM's keybindings (from its config.yaml) and the launcher's keys; Enter runs a GlazeWM binding. 0 rows = only after !"),
        (ProviderSwitches.WebSearchKey, "Web search", "?? then words: Enter searches the web in your default browser, with the address below. Nothing is sent until Enter"),
        (ProviderSwitches.ClipboardKey, "Clipboard history", "Text, images and files you copy (more on the Clipboard page); Enter pastes into the window you were in. Off deletes the history. 0 rows = only after \""),
        (ProviderSwitches.RecentSearchesKey, "Recent searches", "What you typed before opening a result; Enter searches it again, Ctrl+Enter opens what it found. Off stops recording (Clear below deletes them). 0 rows = only after ;"),
        (ProviderSwitches.ProcessesKey, "Processes", "Running programs like Task Manager: CPU, memory, window title; Enter switches to its window, End process takes a second Enter. Read only while the list is shown (more on the Windows & preview page). 0 rows = only after &"),
    ];

    /// <summary>Named controls on the pages that aren't a setting of their own: parts of one (the other preview
    /// positions, the size unit, the other Clear buttons, a list's add box or buttons) or a list's own tools.</summary>
    public static readonly IReadOnlySet<string> NotSettings = new HashSet<string>(StringComparer.Ordinal)
    {
        "HotkeyChange", "PreviewRight", "PreviewLeft", "PreviewBelow", "FavoriteFolderName", "ClipboardSizeUnit",
        "ClipboardAppName", "ClipboardClearDay", "ClipboardClearAll", "RemoveRule", "RuleUp", "RuleDown",
        "AliasFilter", "AliasName", "RemoveMissingAliases", "RemoveAlias", "ShellTerminal", "ShellPowerShell", "ShellCmd",
        "AdjustRemoveAll",
    };

    /// <summary><c>settings.json</c> keys with no control in the window (hand edits only).</summary>
    public static readonly IReadOnlySet<string> KeysWithoutControl = new HashSet<string>(StringComparer.Ordinal)
    {
        "version", "fileIndex.exePath",
    };

    /// <summary>A section label as written in the XAML ("THE WINDOW IN FRONT") in sentence case.</summary>
    public static string SectionName(string label)
    {
        var words = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            var w = words[i];
            words[i] = w switch
            {
                "GLAZEWM" => "GlazeWM",
                "ALL" when i > 0 => "All",
                _ when i == 0 => w[..1] + w[1..].ToLowerInvariant(),
                _ => w.ToLowerInvariant(),
            };
        }
        return string.Join(' ', words);
    }
}

/// <summary>A setting as the search sees it: where it is (page key, section), its title and description, and the
/// extra words that find it. <see cref="Id"/> is what the window jumps to.</summary>
internal sealed record SettingEntry(string Id, string Page, string Section, string Title, string Detail, string Keywords = "",
    string[]? ExactNames = null);

/// <summary>A found setting: how well it matched, which letters of the title to highlight, and the text under it
/// (section, then a snippet of the description or the word that matched) with its highlights.</summary>
internal sealed record SettingHit(SettingEntry Entry, int Tier, double Score, int[] TitleMatch, string Subtitle, int[] SubtitleMatch);

/// <summary>The settings window's search: every word of the query must be in a setting's title, section, page,
/// keywords or description (at a word start, or anywhere in a word of 3 letters or more). Hits in the title rank first,
/// then in its section and keywords, then in the description only; pages follow their best hit.</summary>
internal static class SettingsSearch
{
    /// <summary>Tiers: all words in the title, all in title, section, page and keywords, some only in the description.</summary>
    public const int InTitle = 3, InNames = 2, InDetail = 1;

    private const int SnippetRadius = 48;

    public static IReadOnlyList<SettingHit> Find(IEnumerable<SettingEntry> entries, string query,
        Func<IReadOnlyList<PluginStatus>>? plugins = null)
    {
        var terms = new SearchTerms(query.Trim().ToLowerInvariant(), loose: true);
        if (terms.Words.Length == 0) return [];
        var hits = new List<SettingHit>();
        var preferred = SettingLinks.Find(query, plugins);
        foreach (var entry in entries)
        {
            var hit = Match(entry, terms);
            if (preferred?.Control == entry.Id)
                hits.Add(new SettingHit(entry, InTitle, (int)MatchQuality.Exact * 1000 + 1000, hit?.TitleMatch ?? [],
                    hit?.Subtitle ?? Join(entry.Section, preferred.Label), hit?.SubtitleMatch ?? []));
            else if (hit is not null) hits.Add(hit);
        }

        var best = new Dictionary<string, (int Tier, double Score)>();
        foreach (var hit in hits)
            if (!best.TryGetValue(hit.Entry.Page, out var b) || Better(hit.Tier, hit.Score, b.Tier, b.Score))
                best[hit.Entry.Page] = (hit.Tier, hit.Score);
        return hits
            .OrderByDescending(h => best[h.Entry.Page].Tier)
            .ThenByDescending(h => best[h.Entry.Page].Score)
            .ThenBy(h => SettingsPageList.IndexOf(h.Entry.Page))
            .ThenByDescending(h => h.Tier)
            .ThenByDescending(h => h.Score)
            .ToList();
    }

    private static bool Better(int tier, double score, int otherTier, double otherScore) =>
        tier > otherTier || tier == otherTier && score > otherScore;

    internal static SettingHit? Match(SettingEntry entry, SearchTerms terms)
    {
        // An exact command name such as "show keys" should beat incidental words in another setting's label.
        if (entry.ExactNames?.Contains(terms.Phrase) == true && !entry.Title.Equals(terms.Phrase, StringComparison.OrdinalIgnoreCase))
            return new SettingHit(entry, InTitle, (int)MatchQuality.Exact * 1000 + 1000, [],
                Join(entry.Section, $"matches “{terms.Phrase}”"), []);
        var page = SettingsPageList.All.FirstOrDefault(p => p.Key == entry.Page)?.Title ?? "";
        var names = $"{entry.Section} {page} {entry.Keywords}";
        bool allInTitle = true, allInNames = true;
        string? keyword = null, detailWord = null;
        foreach (var word in terms.Words)
        {
            if (Finds(entry.Title, word)) continue;
            allInTitle = false;
            if (Finds(names, word))
            {
                if (!Finds(entry.Section, word) && !Finds(page, word)) keyword ??= KeywordWith(entry.Keywords, word);
                continue;
            }
            allInNames = false;
            if (!Finds(entry.Detail, word)) return null;
            detailWord ??= word;
        }

        int tier = allInTitle ? InTitle : allInNames ? InNames : InDetail;
        var title = Fuzzy.Match(terms, entry.Title, subsequence: false);
        double score = (title.Found ? (int)title.Quality * 1000 + title.Score : 0) - entry.Title.Length / 10.0;
        var titleMatch = Fuzzy.WordPositions(terms, entry.Title) ?? [];

        var subtitle = entry.Section;
        if (detailWord is not null && Snippet(entry.Detail, detailWord) is { } snippet) subtitle = Join(subtitle, snippet);
        else if (keyword is not null) subtitle = Join(subtitle, $"matches “{keyword}”");
        var subtitleMatch = tier == InTitle ? [] : Fuzzy.WordPositions(terms, subtitle) ?? [];
        return new SettingHit(entry, tier, score, titleMatch, subtitle, subtitleMatch);
    }

    private static string Join(string section, string more) => section.Length == 0 ? more : $"{section} · {more}";

    /// <summary>The word starts a word of the text; or, from 3 letters on, is anywhere in it ("board" in keyboard).</summary>
    internal static bool Finds(string text, string word)
    {
        if (text.Length == 0) return false;
        for (int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = at + 1 < text.Length ? text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            if (word.Length >= 3 || at == 0 || !char.IsLetterOrDigit(text[at - 1])) return true;
        }
        return false;
    }

    private static string? KeywordWith(string keywords, string word) =>
        keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(k => Finds(k, word));

    /// <summary>Some words of the description around the first place the word is, with "…" where it was cut.</summary>
    internal static string? Snippet(string detail, string word)
    {
        int at = detail.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        int start = Math.Max(0, at - SnippetRadius), end = Math.Min(detail.Length, at + word.Length + SnippetRadius);
        if (start > 0 && detail.IndexOf(' ', start) is var space and >= 0 && space < at) start = space + 1;
        if (end < detail.Length && detail.LastIndexOf(' ', end) is var last and >= 0 && last > at + word.Length) end = last;
        return (start > 0 ? "…" : "") + detail[start..end].Trim() + (end < detail.Length ? "…" : "");
    }
}
