using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlazeLauncher;

internal sealed class SearchSettings
{
    /// <summary>Within one match tier, open windows (other workspaces first) rank above apps and commands.
    /// Off: the tier, then the score (match, provider and frecency) decide alone.</summary>
    public bool OpenWindowsFirst { get; set; } = true;

    public const int DefaultFileMinLetters = 3, MaxFileMinLetters = 6;

    /// <summary>File search asks GlazeIndex from this many letters on (1–6); fewer letters find too much to be useful.</summary>
    public int FileMinLetters { get; set; } = DefaultFileMinLetters;

    /// <summary>"Learn from what I pick" (<see cref="UsageStore"/>): the text typed when a result was picked lifts it the
    /// next time, inside its match tier (a pick made 3 times for the same text puts it first for that text), and a pick the
    /// user had to move down to counts more. Off: the older frecency boost only. Pins work either way.</summary>
    public bool LearnFromPicks { get; set; } = true;
    public bool RankingDiagnostics { get; set; }

    /// <summary>File index results inside a dependency or build folder (<see cref="BuildFolders"/>) come after everything
    /// else that matches, so <c>node_modules\…\Cottage.js</c> never beats an app or window for <c>cot</c>
    /// (<see cref="BuildFolderRule"/>). Off: they rank like any other file.</summary>
    public bool DemoteBuildFolders { get; set; } = true;

    /// <summary>"How to…" in All (roadmap S3, <see cref="FeatureOffers"/>): a question or task phrase with no good ordinary
    /// answer ("send this window to the other screen") gets one row at the end that opens Help on the feature it means.
    /// Off by default (the offline benchmark's quality gate isn't met yet); Help (F1) works either way.</summary>
    public bool FeatureSuggestions { get; set; }

    /// <summary>Combine duplicates in All (roadmap W5, <see cref="Destinations"/>): an open tab and the favorite for the same
    /// page in the same browser profile, or an open editor tab and the file result for the same file, show as one row (the
    /// open one; Enter switches to it, Ctrl+K has the other's actions too). Only for exact matches, and never in a scope or
    /// for an alias. Off by default.</summary>
    public bool CombineDuplicates { get; set; }

    /// <summary>The folder names <see cref="DemoteBuildFolders"/> looks for in a file's path (any level, any case).</summary>
    public List<string> BuildFolders { get; set; } = [.. BuildFolderRule.Defaults];

    /// <summary>Results the user ranked lower or higher by whole match levels (Ctrl+K › Ranking, Settings › Search &amp;
    /// ranking › Ranking adjustments; <see cref="RankAdjustments"/>). Empty: the order is as without them.</summary>
    public List<RankAdjustment> RankAdjustments { get; set; } = [];

    public ProviderSwitches Providers { get; set; } = new();

    public SectionSizes SectionSizes { get; set; } = new();

    /// <summary>The order of the sections in All, by <see cref="SectionOrder"/> key; null (the default) is the built-in
    /// order with plugin searches after it. Top hit and the scope chips don't follow it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SectionOrder { get; set; }

    /// <summary>Web search (<c>??</c>, <see cref="WebSearchProvider"/>): the page Enter opens in the default browser, with
    /// <c>{query}</c> replaced by the typed words (URL-encoded). Must be an http or https address containing <c>{query}</c>;
    /// anything else uses <see cref="WebSearchProvider.DefaultUrl"/> (Bing).</summary>
    public string WebSearchUrl { get; set; } = WebSearchProvider.DefaultUrl;

    /// <summary>How many recent searches <see cref="SearchHistory"/> keeps (1–1000); older ones go.</summary>
    public int RecentSearchesKeep { get; set; } = SearchHistory.DefaultKeep;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>
/// The keys of the sections in All (<see cref="SearchSettings.SectionOrder"/>): a built-in section by name, a plugin search
/// as <c>plugin:&lt;plugin id&gt;:&lt;search id&gt;</c>. A built-in section missing from a saved order goes back to its
/// default place; a plugin search that isn't in it goes at the end; a saved plugin search that isn't connected keeps its place.
/// </summary>
internal static class SectionOrder
{
    public const string Windows = "windows", Apps = "apps", Shortcuts = "shortcuts", Tabs = "tabs", Favorites = "favorites",
        ExplorerTabs = "explorerTabs", Commands = "commands", Settings = "settings", Files = "files", Keys = "keys", Clipboard = "clipboard",
        Paths = "paths", Env = "env", RecentSearches = "recentSearches", Processes = "processes";
    /// <summary>The calculator's size key; its row is pinned on top of All, so it has no place in the order.</summary>
    public const string Calculator = "calculator";

    private const string PluginPrefix = "plugin:";

    /// <summary>The built-in sections in their default order (<see cref="Sections.Ordered"/>).</summary>
    public static readonly IReadOnlyList<string> Default = [.. Sections.Ordered.Select(s => s.Key)];

    /// <summary>A plugin search's key, from its "plugin id:search id".</summary>
    public static string ForPlugin(string pluginSearchKey) => PluginPrefix + pluginSearchKey;

    public static bool IsPlugin(string key) => key.StartsWith(PluginPrefix, StringComparison.Ordinal) && key.Length > PluginPrefix.Length;

    /// <summary>"plugin id:search id" from a plugin search's key; null for a built-in one.</summary>
    public static string? PluginSearchKey(string key) => IsPlugin(key) ? key[PluginPrefix.Length..] : null;

    /// <summary>A saved order made usable: trimmed, built-in names in their own spelling, unknown names and repeats left out.
    /// Null when nothing is left or it's the default order.</summary>
    public static List<string>? Clean(IEnumerable<string?>? saved)
    {
        if (saved is null) return null;
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in saved)
        {
            var key = raw?.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            if (Default.FirstOrDefault(d => string.Equals(d, key, StringComparison.OrdinalIgnoreCase)) is { } builtIn) key = builtIn;
            else if (!IsPlugin(key)) continue;
            if (seen.Add(key)) list.Add(key);
        }
        return list.Count == 0 || list.SequenceEqual(Default) ? null : list;
    }

    /// <summary>Every section in order: the saved order, each built-in section it misses after the one it follows by
    /// default, then the plugin searches in <paramref name="plugins"/> (keys from <see cref="ForPlugin"/>) it misses.</summary>
    public static List<string> Resolve(IEnumerable<string?>? saved, IEnumerable<string> plugins)
    {
        var order = Clean(saved) ?? [.. Default];
        for (int i = 0; i < Default.Count; i++)
        {
            if (order.Contains(Default[i])) continue;
            int at = 0;
            for (int j = i - 1; j >= 0 && at == 0; j--) at = order.IndexOf(Default[j]) + 1;
            order.Insert(at, Default[i]);
        }
        foreach (var key in plugins) if (!order.Contains(key)) order.Add(key);
        return order;
    }
}

/// <summary>Providers on or off. Off: they search nowhere, and a scope chip with no provider left is hidden.</summary>
internal sealed class ProviderSwitches
{
    public const string AppsKey = "apps", WindowsKey = "windows", TabsKey = "tabs", FoldersKey = "folders",
        FilesKey = "files", CommandsKey = "commands", ExplorerTabsKey = "explorerTabs", FavoritesKey = "favorites",
        ShortcutsKey = "shortcuts", KeysKey = "keys", WindowsActionsKey = "windowsActions", ClipboardKey = "clipboard",
        SettingsPagesKey = "settingsPages", CalculatorKey = "calculator", PathsKey = "paths", EnvKey = "env", WebSearchKey = "webSearch",
        RecentSearchesKey = "recentSearches", ProcessesKey = "processes";

    public bool Apps { get; set; } = true;
    public bool Windows { get; set; } = true;
    public bool Tabs { get; set; } = true;
    /// <summary>Open File Explorer tabs (<see cref="ExplorerTabSearchProvider"/>).</summary>
    public bool ExplorerTabs { get; set; } = true;
    /// <summary>Browser favorites (<see cref="FavoriteSearchProvider"/>); with no bookmark folder of the configured names
    /// there is nothing to show.</summary>
    public bool Favorites { get; set; } = true;
    /// <summary>The contents of the shortcut folders (<c>indexedFolders</c>, <see cref="ShortcutSearchProvider"/>); with no
    /// folder there is nothing to show.</summary>
    public bool Shortcuts { get; set; } = true;
    /// <summary>Known folders (Downloads, Documents, …).</summary>
    public bool Folders { get; set; } = true;
    /// <summary>Files and folders from GlazeIndex, and Windows' recently opened items.</summary>
    public bool Files { get; set; } = true;
    public bool Commands { get; set; } = true;
    /// <summary>The keyboard-shortcut cheat sheet (<see cref="KeySearchProvider"/>): GlazeWM's keybindings and the
    /// launcher's own keys, in the Keys scope (<c>!</c>).</summary>
    public bool Keys { get; set; } = true;
    /// <summary>Windows' power and session actions as commands (<see cref="WindowsActionSearchProvider"/>): lock, sleep,
    /// shut down, restart, sign out, hibernate, screen off (also with locking), open and empty the Recycle Bin, and a restart
    /// into the UEFI firmware settings.</summary>
    public bool WindowsActions { get; set; } = true;
    /// <summary>Clipboard history (<see cref="ClipboardSearchProvider"/>): text, images and files copied while the launcher
    /// runs, in the Clipboard scope (<c>"</c>). Off: the launcher stops listening and deletes the history.</summary>
    public bool Clipboard { get; set; } = true;
    /// <summary>Windows Settings pages and classic tools (<see cref="SettingsPageSearchProvider"/>): Display, Wi-Fi, Device
    /// Manager, environment variables…, in the Settings scope (<c>$</c>).</summary>
    public bool SettingsPages { get; set; } = true;
    /// <summary>The calculator (<see cref="CalculatorSearchProvider"/>): the Calculator scope (<c>=</c>), and a result row on
    /// top of All for math typed there (<see cref="SectionSizes.Calculator"/>).</summary>
    public bool Calculator { get; set; } = true;
    /// <summary>Typed paths (<see cref="PathSearchProvider"/>): <c>C:\Win</c>, <c>\\server\share</c>, <c>~\Docs</c>, <c>.\</c>
    /// in All and Files (<c>?</c>), completed from the folder's items.</summary>
    public bool Paths { get; set; } = true;
    /// <summary>Environment variables and well-known folders (<see cref="EnvSearchProvider"/>), in the Env scope (<c>%</c>).</summary>
    public bool Env { get; set; } = true;
    /// <summary>Web search (<see cref="WebSearchProvider"/>): <c>??</c> then words offers to search the web for them in the
    /// default browser. Only <c>??</c> shows it, and nothing leaves the PC until Enter.</summary>
    public bool WebSearch { get; set; } = true;
    /// <summary>Recent searches (<see cref="RecentSearchProvider"/>): what you typed before opening a result, in the Recent
    /// searches scope (<c>;</c>). Off: nothing new is recorded and the chip goes; the history stays until cleared.</summary>
    public bool RecentSearches { get; set; } = true;
    /// <summary>Running processes (<see cref="ProcessSearchProvider"/>), in the Processes scope (<c>&amp;</c>): name, PID, CPU,
    /// memory and window title, with End process. Sampled only while the list is shown.</summary>
    public bool Processes { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Every switch by its key: the one table <see cref="IsOn"/> and <see cref="Set"/> read (a new provider adds
    /// its property, its key and one row here; a test checks they agree).</summary>
    internal static readonly IReadOnlyDictionary<string, (Func<ProviderSwitches, bool> Get, Action<ProviderSwitches, bool> Set)> ByKey =
        new Dictionary<string, (Func<ProviderSwitches, bool>, Action<ProviderSwitches, bool>)>
        {
            [AppsKey] = (s => s.Apps, (s, on) => s.Apps = on),
            [WindowsKey] = (s => s.Windows, (s, on) => s.Windows = on),
            [TabsKey] = (s => s.Tabs, (s, on) => s.Tabs = on),
            [ExplorerTabsKey] = (s => s.ExplorerTabs, (s, on) => s.ExplorerTabs = on),
            [FavoritesKey] = (s => s.Favorites, (s, on) => s.Favorites = on),
            [ShortcutsKey] = (s => s.Shortcuts, (s, on) => s.Shortcuts = on),
            [FoldersKey] = (s => s.Folders, (s, on) => s.Folders = on),
            [FilesKey] = (s => s.Files, (s, on) => s.Files = on),
            [CommandsKey] = (s => s.Commands, (s, on) => s.Commands = on),
            [KeysKey] = (s => s.Keys, (s, on) => s.Keys = on),
            [WindowsActionsKey] = (s => s.WindowsActions, (s, on) => s.WindowsActions = on),
            [ClipboardKey] = (s => s.Clipboard, (s, on) => s.Clipboard = on),
            [SettingsPagesKey] = (s => s.SettingsPages, (s, on) => s.SettingsPages = on),
            [CalculatorKey] = (s => s.Calculator, (s, on) => s.Calculator = on),
            [PathsKey] = (s => s.Paths, (s, on) => s.Paths = on),
            [EnvKey] = (s => s.Env, (s, on) => s.Env = on),
            [WebSearchKey] = (s => s.WebSearch, (s, on) => s.WebSearch = on),
            [RecentSearchesKey] = (s => s.RecentSearches, (s, on) => s.RecentSearches = on),
            [ProcessesKey] = (s => s.Processes, (s, on) => s.Processes = on),
        };

    /// <summary>A provider's switch by its <see cref="ISearchProvider.SettingKey"/>; providers without one are always on.</summary>
    public bool IsOn(string? key) => key is null || !ByKey.TryGetValue(key, out var row) || row.Get(this);

    public void Set(string key, bool on)
    {
        if (ByKey.TryGetValue(key, out var row)) row.Set(this, on);
    }
}

/// <summary>Rows per section in the mixed results (All scope). 0 keeps that kind out of All entirely: it shows only
/// through its prefix or chip.</summary>
internal sealed class SectionSizes
{
    public const int Max = 20;

    public int Windows { get; set; } = 5;
    public int Apps { get; set; } = 4;
    /// <summary>The "Shortcuts" section (shortcut folders), after "Apps".</summary>
    public int Shortcuts { get; set; } = 4;
    public int Tabs { get; set; } = 3;
    /// <summary>The "Explorer tabs" section, after "Favorites".</summary>
    public int ExplorerTabs { get; set; } = 3;
    /// <summary>The "Favorites" section, after "Browser tabs".</summary>
    public int Favorites { get; set; } = 3;
    public int Commands { get; set; } = 3;
    /// <summary>The "Settings" section (Windows Settings pages and classic tools), after "Commands".</summary>
    public int Settings { get; set; } = 3;
    /// <summary>Files and folders (GlazeIndex and the known folders share the section).</summary>
    public int Files { get; set; } = 5;
    /// <summary>The "Keys" section (the cheat sheet), last. 0 by default: the keys show only after <c>!</c>, so
    /// ordinary searches don't get dozens of keybinding rows.</summary>
    public int Keys { get; set; } = 0;
    /// <summary>The "Clipboard" section (clipboard history), after "Keys". 0 by default: entries show only after
    /// <c>"</c>, so copied text never turns up in ordinary searches.</summary>
    public int Clipboard { get; set; } = 0;
    /// <summary>The calculator's row on top of All for math typed there (<c>12*7</c>); it has one row, so any size above 0
    /// shows it. 0: only after <c>=</c>.</summary>
    public int Calculator { get; set; } = 1;
    /// <summary>The "Paths" section (typed paths: the path and the items completing it), first.</summary>
    public int Paths { get; set; } = 6;
    /// <summary>The "Environment variables" section, after "Files and folders". 0 by default: they show only after
    /// <c>%</c>, so ordinary searches don't get variable rows.</summary>
    public int Env { get; set; } = 0;
    /// <summary>The "Recent searches" section, after "Clipboard". 0 by default: they show only after <c>;</c>.</summary>
    public int RecentSearches { get; set; } = 0;
    /// <summary>The "Processes" section, after "Recent searches". 0 by default: processes show only after <c>&amp;</c>, so
    /// ordinary searches don't get process rows.</summary>
    public int Processes { get; set; } = 0;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Every section's size by its kind: the one table <see cref="For"/> and the clamping in
    /// <see cref="SettingsStore"/> read (a test checks every kind of result but the workspace row has one).</summary>
    internal static readonly IReadOnlyDictionary<ResultKind, (Func<SectionSizes, int> Get, Action<SectionSizes, int> Set)> ByKind =
        new Dictionary<ResultKind, (Func<SectionSizes, int>, Action<SectionSizes, int>)>
        {
            [ResultKind.Window] = (s => s.Windows, (s, n) => s.Windows = n),
            [ResultKind.App] = (s => s.Apps, (s, n) => s.Apps = n),
            [ResultKind.Tab] = (s => s.Tabs, (s, n) => s.Tabs = n),
            [ResultKind.ExplorerTab] = (s => s.ExplorerTabs, (s, n) => s.ExplorerTabs = n),
            [ResultKind.Favorite] = (s => s.Favorites, (s, n) => s.Favorites = n),
            [ResultKind.Shortcut] = (s => s.Shortcuts, (s, n) => s.Shortcuts = n),
            [ResultKind.Command] = (s => s.Commands, (s, n) => s.Commands = n),
            [ResultKind.Setting] = (s => s.Settings, (s, n) => s.Settings = n),
            [ResultKind.File] = (s => s.Files, (s, n) => s.Files = n),
            [ResultKind.Key] = (s => s.Keys, (s, n) => s.Keys = n),
            [ResultKind.Clipboard] = (s => s.Clipboard, (s, n) => s.Clipboard = n),
            [ResultKind.Calculation] = (s => s.Calculator, (s, n) => s.Calculator = n),
            [ResultKind.Path] = (s => s.Paths, (s, n) => s.Paths = n),
            [ResultKind.Env] = (s => s.Env, (s, n) => s.Env = n),
            [ResultKind.RecentSearch] = (s => s.RecentSearches, (s, n) => s.RecentSearches = n),
            [ResultKind.Process] = (s => s.Processes, (s, n) => s.Processes = n),
        };

    /// <summary>Rows in that kind's section; unlimited for kinds without a section (the go-to-workspace row).</summary>
    public int For(ResultKind kind) => ByKind.TryGetValue(kind, out var row) ? row.Get(this) : int.MaxValue;
}
