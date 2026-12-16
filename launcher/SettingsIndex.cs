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
/// (none for GlazeIndex's own settings and actions such as Clear), other words that find it, and a title for controls
/// that have no name of their own (lists). Its page, section, title and description come from the window itself.</summary>
internal sealed record SettingDescriptor(string Control, string[] Keys, string Keywords = "", string? Title = null);

/// <summary>Every setting in the settings window, for its search (one row per control; tests check the XAML and
/// <c>settings.json</c> against it). Provider and plugin rows are built in code and searched from their own tables.</summary>
internal static class SettingsIndex
{
    public static readonly IReadOnlyList<SettingDescriptor> All =
    [
        // General
        new("HotkeyBox", ["hotkey"], "shortcut key alt+space open launcher change"),
        new("GlazeSignalBox", ["glazeSignalMode"], "glazewm binding mode signal keybinding open"),
        new("WorkspaceOrderLeftToRight", ["workspaceOrder"], "workspaces monitors order left to right primary 11 21 groups numbering"),
        // Home screen
        new("HomeRecentBox", ["home.recent"], "rows recent frecency most used empty"),
        new("HomeOpenedBox", ["home.recentlyOpened"], "rows recent files recently opened documents"),
        new("HomeWindowsBox", ["home.openWindows"], "rows window switcher alt+tab"),
        new("HomeFavorites", ["home.favorites"], "bookmarks favourites recent"),
        new("HomeKeysTip", ["home.keysTip"], "tip hint help f1 ctrl+k first run"),
        new("HomeHints", ["home.hints"], "hints tips teach shortcuts point of use footer learn"),
        new("HomeHintsReset", ["home.seenHints"], "hints tips again reset show seen retired", "Show the hints again"),
        new("HomePinsClear", ["home.pinned"], "pin pinned pins home screen top unpin", "Pinned to the home screen"),
        new("HiddenRecentReset", ["home.hiddenRecent"], "removed hidden recent recently opened files show again restore", "Removed from Recently opened"),
        // Appearance
        new("WidthBox", ["windowWidth"], "launcher size wide window width pixels"),
        new("DiscoveryButtons", ["home.discoveryButtons"], "buttons this window actions help mouse click discover"),
        new("FocusBorderOn", ["focusBorder.enabled"], "outline frame highlight active focused window border"),
        new("FocusBorderWidthBox", ["focusBorder.width"], "border thickness width pixels"),
        new("FocusBorderRadiusBox", ["focusBorder.cornerRadius"], "border rounded round corners radius"),
        new("FocusBorderColorBox", ["focusBorder.color"], "border colour color hex rgb transparent glazewm"),
        // Keys
        new("KeysHotkeyBox", ["cheatSheetHotkey"], "cheat sheet keyboard shortcuts keybindings list hotkey !"),
        new("SwitchToEnglish", ["switchToEnglish"], "language layout input hebrew keyboard"),
        new("EmacsKeys", ["navigation.emacsKeys"], "emacs vim fzf ctrl+j ctrl+n ctrl+p ctrl+u move selection navigation"),
        new("WordStartActionFilter", ["navigation.wordStartActionFilter"], "actions ctrl+k filter initials word start"),
        new("ConsistentActions", ["actions.consistent"],
            "consistent chords shortcuts ctrl+enter ctrl+shift+enter same meaning every result order ctrl+k actions"),
        // Search & ranking
        new("ProviderGrid", ["search.providers", "search.sectionSizes"], "providers sources switch on off rows in all size prefix scope", "What the launcher searches"),
        new("SectionOrderList", ["search.sectionOrder"], "section order sort arrange move up down", "Order of the sections in All"),
        new("OpenWindowsFirst", ["search.openWindowsFirst"], "ranking rank windows first order"),
        new("LearnFromPicks", ["search.learnFromPicks"], "learn learned picks ranking order adapt smart frecency latch typed text first"),
        new("DemoteBuildFolders", ["search.demoteBuildFolders"],
            "rank lower demote dependency build folders node_modules bin obj dist target packages noise files ranking"),
        new("CombineDuplicates", ["search.combineDuplicates"],
            "combine merge duplicates duplicate same page tab favorite file editor one row twice"),
        new("BuildFoldersBox", ["search.buildFolders"],
            "dependency build folder names node_modules bin obj dist target packages .git noise list", "Dependency and build folder names"),
        new("ResetRanking", [], "reset forget clear learned ordering ranking picks pins unpin", "Reset learned ordering"),
        new("FeatureSuggestions", ["search.featureSuggestions"],
            "help how to suggest suggestions questions everyday language task phrase offer", "Suggest Help for questions"),
        new("WebSearchUrlBox", ["search.webSearchUrl"], "web search engine bing google duckduckgo ?? address url"),
        // Windows & preview
        new("FrontWindowOn", ["frontWindow.enabled"], "# front window foreground current window actions move"),
        new("FrontWindowHomeRow", ["frontWindow.homeRow"], "this window row home screen"),
        new("ProjectsOn", ["projects.enabled"],
            "project projects save resume session workspace set folders pages open missing come back later"),
        new("WindowRecent", ["windowActions.recentWindows"],
            "recent windows return back previous last window history interruption used before go back"),
        new("WindowRecentItems", ["windowActions.recentItems"],
            "recent tab document editor exact return back previous last tab file history"),
        new("WindowRunAsAdmin", ["windowActions.runAsAdmin"], "administrator admin elevated uac restart"),
        new("RestartTimeoutBox", ["windowActions.restartTimeoutSeconds"], "restart timeout wait seconds administrator"),
        new("PreviewOn", ["preview.enabled"], "preview thumbnail live alt+tab"),
        new("PreviewClipboardOn", ["preview.clipboard"], "preview clipboard entry image text select copy part zoom"),
        new("PreviewWrap", ["preview.wrap"], "preview wrap long lines code clipboard"),
        new("PreviewTabCaptures", ["preview.tabCaptures"], "preview screenshot capture browser tab"),
        new("PreviewWidthBox", ["preview.width"], "preview size width pixels"),
        new("PreviewAuto", ["preview.position"], "preview position side left right below where", "Where the preview goes"),
        // Browser & tabs
        new("MatchTabUrls", ["browserTabs.matchUrls"], "tabs url address match chrome edge"),
        new("InferTabUrls", ["browserTabs.inferUrls"], "tabs url history background guess"),
        new("ReviewLinksBox", ["reviewLinks"],
            "review pull request pr code review checkout local folder repository repo link editor back to review", "Review links"),
        new("TabSiteIcons", ["browserTabs.siteIcons"], "favicon site icons tabs favorites"),
        new("FavoriteFolderList", ["favorites.folders"], "bookmarks favourites folders launcher favorites", "Favorites folders"),
        new("DetectOpenFavorites", ["favorites.detectOpen"], "bookmarks favourites open already tab badge"),
        // Files & folders
        new("OpenFoldersInTab", ["folders.openIn"], "explorer tab folder window open"),
        new("ShellAuto", ["shell.default"], "shell terminal powershell pwsh cmd command prompt console default open shell here", "Shell listed first"),
        new("FileMinLettersBox", ["search.fileMinLetters"], "file search letters characters minimum start glazeindex"),
        new("ShortcutFolderList", ["indexedFolders"], "shortcut folders links lnk network shares ?", "Shortcut folders"),
        new("ShortcutBadge", ["indexedFolders"], "shortcut folder badge label tag"),
        // Open with
        new("RuleList", ["openWith"], "open with apps program editor file types extensions rules", "Your apps for Open with"),
        new("RuleName", ["openWith"], "open with app name"),
        new("RuleExe", ["openWith"], "open with program exe path browse"),
        new("RuleArgs", ["openWith"], "open with arguments command line {path}"),
        new("RuleExts", ["openWith"], "open with file types extensions"),
        new("RuleEnter", ["openWith"], "open with enter default app"),
        new("SolutionIdes", ["openWithSolutionIdes"], "visual studio rider vs code vscode sln slnx solution ide"),
        // File index
        new("IndexAutoStart", ["fileIndex.autoStart"], "glazeindex file index start automatically"),
        new("DriveList", [], "glazeindex drives disks ntfs index", "Indexed drives"),
        new("ExcludedList", [], "glazeindex exclude excluded ignore folders", "Excluded folders"),
        new("Demoted", [], "glazeindex demote rank lower pushed down folder names"),
        new("DemotedAtRoot", [], "glazeindex demote rank lower drive root folder names"),
        new("SearchHidden", [], "glazeindex hidden system files"),
        // Clipboard
        new("ClipboardOn", ["search.providers.clipboard"], "clipboard history on off keep copy paste"),
        new("ClipboardKeep", ["clipboard.keepAfterRestart"], "clipboard keep restart reboot persist"),
        new("ClipboardImagesOn", ["clipboard.images"], "clipboard images pictures png screenshots"),
        new("ClipboardFilesOn", ["clipboard.files"], "clipboard files paths explorer copy"),
        new("ClipboardRichOn", ["clipboard.richText"], "clipboard formatting html rtf rich text word outlook"),
        new("ClipboardPlainFirst", ["clipboard.pastePlainByDefault"], "clipboard paste plain text formatting"),
        new("ClipboardSizeBox", ["clipboard.maxSizeMB"], "clipboard size space disk limit mb gb", "Clipboard history size"),
        new("ClipboardEntriesBox", ["clipboard.keepEntries"], "clipboard entries limit count"),
        new("ClipboardDaysBox", ["clipboard.keepDays"], "clipboard days age limit"),
        new("ClipboardAppList", ["clipboard.excludedApps"], "clipboard exclude programs apps password manager keepass private", "Programs never recorded"),
        new("ClipboardClearHour", [], "clipboard clear delete erase wipe history hour day everything", "Clear the clipboard history"),
        // Plugins
        new("PluginPanel", ["plugins"], "plugins extensions vs code vscode scripts stdio", "Plugins"),
        // Aliases
        new("AliasesEverywhere", ["aliasesEverywhere"], "aliases every kind of result"),
        new("AliasList", ["aliases"], "aliases nicknames names rename remove", "All aliases"),
        // Accessibility
        new("AnnounceResults", ["accessibility.announceResults"], "screen reader narrator nvda speak read aloud announce"),
        new("ReduceMotion", ["accessibility.reduceMotion"], "animation motion animations"),
        // Present mode
        new("PresentOn", [], "present mode demo presentation screencast keys overlay keystrokes on off"),
        new("PresentDisplays", ["presentMode.display", "presentMode.displayName"], "present display monitor screen", "Present mode display"),
        new("PresentPosition", ["presentMode.position"], "present position bottom top where", "Present mode position"),
        new("PresentSize", ["presentMode.size"], "present size small medium large", "Present mode size"),
        new("PresentIdleBox", ["presentMode.idleSeconds"], "present fade idle seconds"),
        new("PresentLinesBox", ["presentMode.maxLines"], "present lines limit"),
        new("PresentKeep", ["presentMode.keepUntilNextKey"], "present keep lines fade"),
        new("PresentWindows", ["presentMode.windowsShortcuts"], "present windows shortcuts ctrl+c alt+tab"),
        new("PresentOutcome", ["presentMode.outcome"], "present outcome result what the key did"),
        new("PresentRipple", ["presentMode.clickRipple"], "present mouse click ring ripple"),
    ];

    /// <summary>Named controls on the pages that aren't a setting of their own: parts of one (the other preview
    /// positions, the size unit, the other Clear buttons, a list's add box or buttons) or a list's own tools.</summary>
    public static readonly IReadOnlySet<string> NotSettings = new HashSet<string>(StringComparer.Ordinal)
    {
        "HotkeyChange", "PreviewRight", "PreviewLeft", "PreviewBelow", "FavoriteFolderName", "ClipboardSizeUnit",
        "ClipboardAppName", "ClipboardClearDay", "ClipboardClearAll", "RemoveRule", "RuleUp", "RuleDown",
        "AliasFilter", "AliasName", "RemoveMissingAliases", "RemoveAlias", "ShellTerminal", "ShellPowerShell", "ShellCmd",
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
internal sealed record SettingEntry(string Id, string Page, string Section, string Title, string Detail, string Keywords = "");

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

    public static IReadOnlyList<SettingHit> Find(IEnumerable<SettingEntry> entries, string query)
    {
        var terms = new SearchTerms(query.Trim().ToLowerInvariant(), loose: true);
        if (terms.Words.Length == 0) return [];
        var hits = new List<SettingHit>();
        foreach (var entry in entries)
            if (Match(entry, terms) is { } hit) hits.Add(hit);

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
