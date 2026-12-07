using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlazeLauncher;

/// <summary>
/// The user's launcher settings, <c>%LOCALAPPDATA%\GlazeLauncher\settings.json</c>. Treat an instance as
/// read-only: <see cref="SettingsStore.Update"/> works on a copy and swaps it in.
/// </summary>
internal sealed class LauncherSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>The launcher hotkey (<see cref="LauncherHotkey"/>: "Ctrl+Alt+K", "Win+Space"). Applied at start and when it changes.</summary>
    public string Hotkey { get; set; } = "Alt+Space";

    /// <summary>Opens the launcher straight in the Keys scope (<c>!</c>, the keyboard-shortcut cheat sheet). Same form as
    /// <see cref="Hotkey"/>; empty (the default) means none.</summary>
    public string CheatSheetHotkey { get; set; } = "";

    public const string DefaultGlazeSignalMode = "glazelauncher-open";

    /// <summary>The GlazeWM binding mode whose activation toggles the launcher, so a GlazeWM keybinding can open it
    /// without starting a process (see docs/launcher.md, "Opening it through GlazeWM"). Empty turns it off.</summary>
    public string GlazeSignalMode { get; set; } = DefaultGlazeSignalMode;

    /// <summary>Switch the keyboard to English while the launcher is open, and back when it closes
    /// (<see cref="KeyboardLayoutSwitcher"/>).</summary>
    public bool SwitchToEnglish { get; set; } = true;

    /// <summary>Extra name → a result's stable ID (its alias key, <see cref="AliasKinds"/>). See <see cref="AliasBook"/>.</summary>
    public Dictionary<string, string> Aliases { get; set; } = [];

    /// <summary>Aliases for every kind of result: files and folders, pages (browser tabs), windows, clipboard entries and
    /// keys too. Off: only apps, folders, favorites, shortcuts, commands, Settings pages and plugin items take aliases;
    /// saved aliases of the other kinds stay in the file but don't match.</summary>
    public bool AliasesEverywhere { get; set; } = true;

    /// <summary>Shortcut folders: everything in them becomes a result (<see cref="ShortcutFolderIndex"/>). Empty by default.</summary>
    public List<IndexedFolder> IndexedFolders { get; set; } = [];

    /// <summary>The user's own "Open with" apps for file results, in order. See <see cref="OpenWith"/>.</summary>
    public List<OpenWithRule> OpenWith { get; set; } = [];

    /// <summary>How monitors get their workspace groups (11–19, 21–29, …): <c>primaryFirst</c> (group 1 is the
    /// Windows primary monitor, the others follow left to right) or <c>leftToRight</c> (by position only, for a
    /// GlazeWM config that binds 11–19 to the leftmost monitor). See <see cref="WorkspaceGroups"/>.</summary>
    public string WorkspaceOrder { get; set; } = WorkspaceGroups.PrimaryFirst;

    public const int DefaultWindowWidth = 720, MinWindowWidth = 560, MaxWindowWidth = 1200;

    /// <summary>The launcher window's width in DIPs (the height follows the results).</summary>
    public int WindowWidth { get; set; } = DefaultWindowWidth;

    /// <summary>How many rows each part of the home screen (empty query, All scope) shows.</summary>
    public HomeSettings Home { get; set; } = new();

    /// <summary>Which providers search, how many rows each shows in the mixed results, and ranking.</summary>
    public SearchSettings Search { get; set; } = new();

    /// <summary>What Enter on a folder result does.</summary>
    public FolderSettings Folders { get; set; } = new();

    /// <summary>Browser tab results (Chrome and Edge).</summary>
    public BrowserTabSettings BrowserTabs { get; set; } = new();

    /// <summary>Browser favorites (bookmarks in named folders).</summary>
    public FavoriteSettings Favorites { get; set; } = new();

    /// <summary>Extra keys for moving the selection in the launcher.</summary>
    public NavigationSettings Navigation { get; set; } = new();

    /// <summary>Starting the GlazeIndex file index when it isn't running.</summary>
    public FileIndexSettings FileIndex { get; set; } = new();

    /// <summary>Clipboard history: how much is kept and whether it survives a restart.</summary>
    public ClipboardSettings Clipboard { get; set; } = new();

    /// <summary>The launcher's own focused-window border, for Windows 10 (<see cref="FocusBorder"/>).</summary>
    public FocusBorderSettings FocusBorder { get; set; } = new();

    /// <summary>How present mode's key overlay looks (<see cref="GlazeLauncher.PresentMode"/>). Turning it on and off isn't saved.</summary>
    public PresentModeSettings PresentMode { get; set; } = new();

    /// <summary>Actions on window results (<see cref="WindowElevation"/>).</summary>
    public WindowActionSettings WindowActions { get; set; } = new();

    /// <summary>Actions on the window that was in front when the launcher opened (<see cref="FrontWindowSource"/>).</summary>
    public FrontWindowSettings FrontWindow { get; set; } = new();

    /// <summary>The live preview of the selected window, tab or running app beside the launcher (<see cref="PreviewWindow"/>).</summary>
    public PreviewSettings Preview { get; set; } = new();

    /// <summary>Plugins by id (docs/plugins.md): on or off, and each search's rows in All and prefix. A plugin without an
    /// entry is on, with its own defaults.</summary>
    public Dictionary<string, PluginSettings> Plugins { get; set; } = [];

    /// <summary>Keys this build doesn't know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>One plugin's settings (<see cref="PluginHost"/>).</summary>
internal sealed class PluginSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Per search id: the user's choices over the plugin's own.</summary>
    public Dictionary<string, PluginSearchSettings> Searches { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

internal sealed class PluginSearchSettings
{
    /// <summary>Rows in All (0–20; 0 keeps it out of All); null uses the plugin's suggestion.</summary>
    public int? SectionSize { get; set; }

    /// <summary>One character; "" for none; null uses the plugin's own.</summary>
    public string? Prefix { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Clipboard history (<see cref="ClipboardHistory"/>). Its on/off switch and section size stay in
/// <see cref="SearchSettings"/>.</summary>
internal sealed class ClipboardSettings
{
    public const int DefaultSizeMB = 1024, MinSizeMB = 10, MaxSizeLimitMB = 1024 * 1024;
    public const int KeepEntriesLimit = 10_000_000, KeepDaysLimit = 36_500;
    /// <summary>Password managers: their copies are usually marked private already; these make sure.</summary>
    public static readonly string[] DefaultExcludedApps = ["KeePass", "KeePassXC", "1Password", "Bitwarden"];
    /// <summary>Keys of the older text-only history (memory or <c>clipboard.dat</c>), dropped on the next save.</summary>
    internal static readonly string[] RetiredKeys = ["persist", "maxEntries", "maxAgeDays"];

    /// <summary>Keep the history (<c>clipboard.db</c> and <c>clipboard-images\</c> in the launcher's data folder) after the
    /// launcher or the PC restarts. Off: it is on disk only while the launcher runs, and deleted at start and quit.</summary>
    public bool KeepAfterRestart { get; set; } = true;

    /// <summary>The most the history may take on disk (database plus images), in MB (10 MB – 1 TB). Past it, the oldest
    /// unpinned entries go first.</summary>
    public int MaxSizeMB { get; set; } = DefaultSizeMB;

    /// <summary>At most this many entries (pinned ones don't count and are never removed); 0 = no limit.</summary>
    public int KeepEntries { get; set; }

    /// <summary>Entries older than this many days are removed (not pinned ones); 0 = no limit.</summary>
    public int KeepDays { get; set; }

    /// <summary>Keep copied images (as PNG files).</summary>
    public bool Images { get; set; } = true;

    /// <summary>Keep copied files (Explorer's Ctrl+C): their paths, not their contents.</summary>
    public bool Files { get; set; } = true;

    /// <summary>Keep a text copy's formatting (its <c>HTML Format</c> and <c>Rich Text Format</c>, up to
    /// <see cref="GlazeLauncher.RichText.MaxFormatBytes"/> each), so Paste keeps it in Word or Outlook. Off: text only.</summary>
    public bool RichText { get; set; } = true;

    /// <summary>For an entry kept with its formatting: Enter (and Shift+Enter's copy) uses the plain text, and
    /// Ctrl+Shift+Enter pastes with the formatting. Off (the default): the other way round.</summary>
    public bool PastePlainByDefault { get; set; }

    /// <summary>Programs whose copies are never kept, by process name without .exe (case doesn't matter).</summary>
    public List<string> ExcludedApps { get; set; } = [.. DefaultExcludedApps];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    public long MaxSizeBytes => (long)MaxSizeMB * 1024 * 1024;

    public bool IsExcluded(string? app) => app is { Length: > 0 }
        && ExcludedApps.Any(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));

    /// <summary>Trimmed, without ".exe", no blanks or repeats.</summary>
    public static List<string> CleanApps(IEnumerable<string?>? apps) => (apps ?? [])
        .Select(a => a?.Trim() ?? "")
        .Select(a => a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a[..^4].TrimEnd() : a)
        .Where(a => a.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}

/// <summary>
/// The focused-window border the launcher draws (<see cref="GlazeLauncher.FocusBorder"/>), the same on Windows 10 and 11.
/// GlazeWM's own border uses a Windows 11 API, so it can't be the one border for both; its config turns it off
/// (<c>window_effects</c>, see docs/glazewm.md).
/// </summary>
internal sealed class FocusBorderSettings
{
    public const int DefaultWidth = 3, MinWidth = 1, MaxWidth = 12;
    /// <summary>Windows 11 rounds window corners by 8 px at 100 %; the border follows that by default.</summary>
    public const int DefaultRadius = 8, MaxRadius = 24;
    /// <summary>GlazeWM's default focused border colour, #8dbcff, opaque (<c>0xAARRGGBB</c>).</summary>
    public const uint DefaultColor = 0xFF8DBCFF;

    /// <summary>Draw the border (on by default, on Windows 10 and 11 alike).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary><c>#rrggbb</c>, or <c>#rrggbbaa</c> to make it see-through; empty (the default) takes GlazeWM's
    /// <c>window_effects.focused_window.border.color</c>, then #8dbcff.</summary>
    public string Color { get; set; } = "";

    /// <summary>The border's width in pixels at 100 % scaling (1–12). Keep it under half of GlazeWM's <c>inner_gap</c>,
    /// or it reaches over the next window.</summary>
    public int Width { get; set; } = DefaultWidth;

    /// <summary>How round the corners are, in pixels at 100 % scaling (0–24): the inner edge's radius (the window's own
    /// corner); the outer edge adds the width. 0 is square. 8 (the default) matches Windows 11's windows.</summary>
    public int CornerRadius { get; set; } = DefaultRadius;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary><c>#rrggbb</c> or <c>#rrggbbaa</c> (the <c>#</c> optional) as <c>0xAARRGGBB</c> (opaque without alpha);
    /// null if it isn't one.</summary>
    public static uint? ParseColor(string? text)
    {
        var hex = text?.Trim().TrimStart('#');
        if (hex is null || (hex.Length != 6 && hex.Length != 8)
            || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint value)) return null;
        return hex.Length == 6 ? 0xFF000000 | value : (value >> 8) | (value << 24);
    }

    /// <summary><c>0xAARRGGBB</c> as <c>#rrggbb</c>, with <c>aa</c> only when it isn't opaque.</summary>
    public static string FormatColor(uint argb) =>
        (argb >> 24) == 0xFF ? $"#{argb & 0xFFFFFF:x6}" : $"#{argb & 0xFFFFFF:x6}{argb >> 24:x2}";

    /// <summary>The colour to draw (<c>0xAARRGGBB</c>): this setting's, else GlazeWM's, else the default.</summary>
    public uint Argb(string? glazeColor) => ParseColor(Color) ?? ParseColor(glazeColor) ?? DefaultColor;
}

/// <summary>
/// Present mode's key overlay (<see cref="GlazeLauncher.PresentMode"/>): how it looks and what it shows. There's no
/// on/off here on purpose: present mode always starts off, and the tray menu or the settings window turns it on for
/// this run only, so the keyboard hook never comes back by itself after a restart.
/// </summary>
internal sealed class PresentModeSettings
{
    public const string Bottom = "bottom", Top = "top";
    public const string Small = "small", Medium = "medium", Large = "large";
    public const int DefaultIdleSeconds = 3, MinIdleSeconds = 1, MaxIdleSeconds = 60;
    public const int DefaultMaxLines = 4, MinLines = 1, MaxLinesLimit = 8;

    /// <summary><c>bottom</c> (centred above the screen's bottom edge) or <c>top</c> (centred below the bar).</summary>
    public string Position { get; set; } = Bottom;

    /// <summary><c>small</c>, <c>medium</c> or <c>large</c>.</summary>
    public string Size { get; set; } = Medium;

    /// <summary>Which display the overlay, the badge and the click ripples use: <c>focus</c> (the screen you're working
    /// on, the default), <c>primary</c>, or one display's device path (<see cref="DisplayInfo.Id"/>). A display that isn't
    /// connected falls back to <c>focus</c> until it's back.</summary>
    public string Display { get; set; } = Displays.Focus;

    /// <summary>The chosen display's label when it was chosen, so the settings page can name it while it's missing.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>Seconds without a recognised key before the lines fade away (1–60).</summary>
    public int IdleSeconds { get; set; } = DefaultIdleSeconds;

    /// <summary>Never fade the lines: they stay until newer keys roll them out (<see cref="IdleSeconds"/> then only fades
    /// a "Present mode on" notice that no key followed).</summary>
    public bool KeepUntilNextKey { get; set; }

    /// <summary>How many lines show at once (1–8); older ones roll up and out.</summary>
    public int MaxLines { get; set; } = DefaultMaxLines;

    /// <summary>Also show common Windows shortcuts (Ctrl+C, Win+E, Alt+Tab…) from a built-in list.</summary>
    public bool WindowsShortcuts { get; set; } = true;

    /// <summary>A short ring where the mouse is clicked.</summary>
    public bool ClickRipple { get; set; } = true;

    /// <summary>Add what a key did when it can be known ("→ workspace 13").</summary>
    public bool Outcome { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>How long after the last line the lines fade: null to keep them (<see cref="KeepUntilNextKey"/>), unless
    /// every line is a notice.</summary>
    public TimeSpan? IdleDelay(bool onlyNotices) => KeepUntilNextKey && !onlyNotices ? null : TimeSpan.FromSeconds(IdleSeconds);

    /// <summary>The overlay's scale for <see cref="Size"/>.</summary>
    public double Scale => Size switch { Small => 0.85, Large => 1.25, _ => 1.0 };

    /// <summary>Known values only, numbers in range (a hand edit may leave anything).</summary>
    public void Clean()
    {
        var position = Position?.Trim();
        Position = string.Equals(position, Top, StringComparison.OrdinalIgnoreCase) ? Top : Bottom;
        var size = Size?.Trim().ToLowerInvariant();
        Size = size is Small or Large ? size : Medium;
        var display = Display?.Trim() ?? "";
        Display = display.Length == 0 || display.Equals(Displays.Focus, StringComparison.OrdinalIgnoreCase) ? Displays.Focus
            : display.Equals(Displays.Primary, StringComparison.OrdinalIgnoreCase) ? Displays.Primary : display;
        DisplayName = DisplayName?.Trim() ?? "";
        IdleSeconds = Math.Clamp(IdleSeconds, MinIdleSeconds, MaxIdleSeconds);
        MaxLines = Math.Clamp(MaxLines, MinLines, MaxLinesLimit);
    }
}

/// <summary>GlazeIndex (no admin), started by the launcher. See <see cref="IndexStarter"/>.</summary>
internal sealed class FileIndexSettings
{
    /// <summary>When GlazeIndex can't be reached, start <c>GlazeIndex.exe --user</c> (at most once a minute).</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>GlazeIndex.exe to start. Empty: next to the launcher, then <c>%LOCALAPPDATA%\Programs\GlazeIndex</c>.</summary>
    public string? ExePath { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Actions on window results.</summary>
internal sealed class WindowActionSettings
{
    public const int MinTimeoutSeconds = 5, MaxTimeoutSeconds = 600;

    /// <summary>Ctrl+K on a window offers "Open another as administrator" and "Restart as administrator".</summary>
    public bool RunAsAdmin { get; set; } = true;

    /// <summary>How long Restart as administrator waits for the app to close (it may ask to save) before giving up
    /// without relaunching it.</summary>
    public int RestartTimeoutSeconds { get; set; } = 60;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>The window that was in front when the launcher opened.</summary>
internal sealed class FrontWindowSettings
{
    /// <summary><c>#</c> opens its actions, Alt+Shift+N inside the launcher moves it, and <c>@N</c> offers to move it.
    /// Off: <c>#</c> is searched as text, and Alt+Shift+N inside the launcher only switches workspace, as before.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>A "This window" row at the top of the home screen (Enter opens its actions). Off by default, so the home
    /// screen and Enter on an empty box stay as they were.</summary>
    public bool HomeRow { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>The window preview beside the launcher (<see cref="PreviewFit"/>).</summary>
internal sealed class PreviewSettings
{
    public const int DefaultWidth = 360, MinWidth = 220, MaxWidth = 720;
    public const string Auto = "auto", Right = "right", Left = "left", Below = "below";
    public static readonly string[] Positions = [Auto, Right, Left, Below];

    /// <summary>Show a live preview of the selected window, tab or running app (like Alt+Tab). On by default.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The most the preview's width may be, in DIPs; it gets narrower when there's less room.</summary>
    public int Width { get; set; } = DefaultWidth;

    /// <summary><c>auto</c> (right of the launcher, else left, else below), or always <c>right</c>, <c>left</c> or
    /// <c>below</c> (no preview when there's no room there).</summary>
    public string Position { get; set; } = Auto;

    /// <summary>Also preview the selected clipboard entry (its text, image or files) in the same place. On by default;
    /// <see cref="Enabled"/> off turns this off too.</summary>
    public bool Clipboard { get; set; } = true;

    /// <summary>Keep small screenshots of browser tabs while they're in front (when the launcher opens and when focus
    /// leaves a browser window), in memory only and never of private windows, so a background tab previews as itself.
    /// On by default; off clears them.</summary>
    public bool TabCaptures { get; set; } = true;

    public void Clean()
    {
        Width = Math.Clamp(Width, MinWidth, MaxWidth);
        var position = Position?.Trim().ToLowerInvariant();
        Position = Positions.Contains(position) ? position! : Auto;
    }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Moving the selection in the results and the action list.</summary>
internal sealed class NavigationSettings
{
    /// <summary>Ctrl+J and Ctrl+N move down, Ctrl+P up (wrapping like ↑ ↓), as in Emacs, fzf and the older launcher.
    /// Off: those chords do nothing, as before.</summary>
    public bool EmacsKeys { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

internal sealed class HomeSettings
{
    public const int MaxRows = 20, MaxOpenWindows = 200;

    /// <summary>"Recent": the launcher's own most used items for this workspace.</summary>
    public int Recent { get; set; } = 6;
    /// <summary>"Recently opened": Windows' Recent items (files and folders opened anywhere).</summary>
    public int RecentlyOpened { get; set; } = 4;
    /// <summary>"Open windows": the window switcher at the bottom.</summary>
    public int OpenWindows { get; set; } = 40;
    /// <summary>Browser favorites you use compete for the "Recent" rows like apps and commands. Off by default: the home
    /// screen stays as it was.</summary>
    public bool Favorites { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

internal sealed class SearchSettings
{
    /// <summary>Within one match tier, open windows (other workspaces first) rank above apps and commands.
    /// Off: the tier, then the score (match, provider and frecency) decide alone.</summary>
    public bool OpenWindowsFirst { get; set; } = true;

    public ProviderSwitches Providers { get; set; } = new();

    public SectionSizes SectionSizes { get; set; } = new();

    /// <summary>The order of the sections in All, by <see cref="SectionOrder"/> key; null (the default) is the built-in
    /// order with plugin searches after it. Top hit and the scope chips don't follow it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SectionOrder { get; set; }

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
        Paths = "paths", Env = "env";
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
        SettingsPagesKey = "settingsPages", CalculatorKey = "calculator", PathsKey = "paths", EnvKey = "env";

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
    /// shut down, restart, sign out, hibernate, screen off, empty the Recycle Bin.</summary>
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
        };

    /// <summary>Rows in that kind's section; unlimited for kinds without a section (the go-to-workspace row).</summary>
    public int For(ResultKind kind) => ByKind.TryGetValue(kind, out var row) ? row.Get(this) : int.MaxValue;
}

/// <summary>Folder results (known folders, the index, recents, browsing).</summary>
internal sealed class FolderSettings
{
    public const string Window = "window", Tab = "tab";

    /// <summary><c>window</c> (the default, as before): Enter opens a new Explorer window. <c>tab</c> (the older launcher's
    /// way): Enter switches to an Explorer tab already showing the folder, or opens a new tab in an Explorer window, and
    /// Shift+Enter opens a new window. See <see cref="ExplorerFolders"/>.</summary>
    public string OpenIn { get; set; } = Window;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Browser tab results (<see cref="BrowserTabSearchProvider"/>). The provider's on/off switch and section size
/// stay in <see cref="SearchSettings"/>.</summary>
internal sealed class BrowserTabSettings
{
    /// <summary>Read each browser window's address bar: its active tab also matches by URL (scheme-insensitive), and its
    /// subtitle shows the URL. Off: tab rows are as before (titles only).</summary>
    public bool MatchUrls { get; set; } = true;

    /// <summary>Show each tab's site icon (favicon) from the browser's own Favicons database, in place of the tab glyph
    /// once found. The databases are copied to the launcher's <c>cache</c> folder and deleted when it exits.</summary>
    public bool SiteIcons { get; set; } = true;

    /// <summary>Guess background tabs' URLs from the browser's History (the newest page with the tab's exact title), shown
    /// as "≈ example.com/page" and matched like the active tab's (with <see cref="MatchUrls"/>), and used by page aliases
    /// and Copy URL. History is read from the private copies favorites use, deleted when the launcher exits.</summary>
    public bool InferUrls { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Browser favorites (<see cref="FavoriteSearchProvider"/>). The provider's on/off switch and section size stay in
/// <see cref="SearchSettings"/>.</summary>
internal sealed class FavoriteSettings
{
    public const string DefaultFolder = "Launcher favorites";

    /// <summary>Bookmark folder names (any case, at any depth; their subfolders count too) whose bookmarks become results,
    /// in every profile of Edge and Chrome. Empty: no favorites.</summary>
    public List<string> Folders { get; set; } = [DefaultFolder];

    /// <summary>Tell whether a favorite is already open: the active tabs' URLs, page titles from the browser's History
    /// (private copies, deleted when the launcher exits), and at Enter a live check of matching tabs. Off: no History
    /// is read, the badge says only "favorite", and Enter always opens a new tab.</summary>
    public bool DetectOpen { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Trimmed, without blanks or repeats (any case); null means the default.</summary>
    public static List<string> CleanFolders(IEnumerable<string?>? folders) => folders is null
        ? [DefaultFolder]
        : folders.Select(f => f?.Trim() ?? "").Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

internal sealed class IndexedFolder
{
    /// <summary>A local folder (<c>C:\launcher shortcuts</c>); a network folder is never read.</summary>
    public string Path { get; set; } = "";
    /// <summary>The badge on its results; null or blank means <see cref="Shortcut.DefaultBadge"/>.</summary>
    public string? Badge { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Paths trimmed, blanks and repeats (any case, trailing backslash ignored) dropped, blank badges null.</summary>
    public static List<IndexedFolder> Clean(IEnumerable<IndexedFolder?>? folders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<IndexedFolder>();
        foreach (var folder in folders ?? [])
        {
            if (folder is null || string.IsNullOrWhiteSpace(folder.Path)) continue;
            folder.Path = folder.Path.Trim();
            if (!seen.Add(PathMatch.Normalize(folder.Path))) continue;
            folder.Badge = string.IsNullOrWhiteSpace(folder.Badge) ? null : folder.Badge.Trim();
            list.Add(folder);
        }
        return list;
    }
}

/// <summary>
/// One of the user's "Open with" apps: offered in Ctrl+K › Open with › for files with one of <see cref="Extensions"/>
/// (".txt", or "*" for every file), first. With <see cref="Enter"/> it is also what Enter does on those files.
/// </summary>
internal sealed class OpenWithRule
{
    public const string DefaultArguments = "\"{path}\"";

    public string Name { get; set; } = "";
    /// <summary>Full path of the program.</summary>
    public string Exe { get; set; } = "";
    /// <summary>Command line after the program: <c>{path}</c>, <c>{folder}</c> and <c>{name}</c> are replaced.</summary>
    public string Arguments { get; set; } = DefaultArguments;
    /// <summary>Lower case with the dot (".md"), or "*".</summary>
    public List<string> Extensions { get; set; } = [];
    /// <summary>Enter opens these files with this app (Ctrl+K keeps "Open with default app").</summary>
    public bool Enter { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>".md", "md", "*.md" → ".md"; "*" stays; anything else → null.</summary>
    public static string? NormalizeExtension(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t is "*" or "*.*") return "*";
        if (t.StartsWith("*.", StringComparison.Ordinal)) t = t[1..];
        if (!t.StartsWith('.')) t = "." + t;
        return t.Length > 1 && t.IndexOfAny([.. Path.GetInvalidFileNameChars(), ' ', '*', '.'], 1) < 0 ? t : null;
    }
}

/// <summary>
/// Loads and saves <see cref="LauncherSettings"/>. A missing file is written with defaults, a broken one is
/// logged and left alone (the last good settings stay in use), saves are atomic, and hand edits are picked
/// up through a file watcher (no polling).
/// </summary>
internal sealed class SettingsStore : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        // Readable for hand editing ("Alt+Space", not "Alt+Space"); the file is never embedded in HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private string? _lastText;
    private bool _fileBroken;

    public SettingsStore(string? path = null) => _path = path ?? Paths.File("settings.json");

    public string FilePath => _path;

    /// <summary>What the settings window says when <see cref="Update"/> refused to save.</summary>
    public const string NotSavedText = "Not saved: settings.json has a JSON error or can't be written just now. Fix it first (Edit settings.json ›).";

    public LauncherSettings Current { get; private set; } = new();

    /// <summary>True while the file on disk has a JSON error; <see cref="Update"/> refuses to save then.</summary>
    public bool IsBroken { get { lock (_gate) return _fileBroken; } }

    /// <summary>Raised after the settings changed (a reload or <see cref="Update"/>), always with <see cref="Current"/>,
    /// one at a time and in order: an event for settings that were replaced meanwhile is skipped. On the thread that made
    /// the change (a timer thread for hand edits); handlers that touch the UI marshal to it themselves, without waiting
    /// (<c>BeginInvoke</c>): they run under a lock, so a handler blocking on the UI thread while it saves would deadlock.</summary>
    public event Action<LauncherSettings>? Changed;

    private readonly object _raiseGate = new();
    private long _version, _raisedVersion;

    /// <summary>Test seam: replaces the temp file over settings.json (File.Move by default).</summary>
    internal Action<string, string> MoveFile { get; init; } = (from, to) => File.Move(from, to, overwrite: true);

    private void RaiseChanged()
    {
        lock (_raiseGate)
        {
            LauncherSettings current;
            long version;
            lock (_gate) (current, version) = (Current, _version);
            if (version <= _raisedVersion) return;
            _raisedVersion = version;
            foreach (var handler in Changed?.GetInvocationList().Cast<Action<LauncherSettings>>() ?? [])
            {
                // A handler changed the settings again (raised re-entrantly, to everyone): the rest already have newer ones.
                lock (_gate) if (_version != version) return;
                handler(current);
            }
        }
    }

    public void Load()
    {
        if (!File.Exists(_path))
        {
            Log.Info($"settings: {_path} not found, writing defaults");
            Save(Current);
            return;
        }
        Reload(raise: false);
    }

    /// <summary>Starts watching the file for hand edits (once; a second call does nothing).</summary>
    public void Watch()
    {
        if (_watcher is not null) return;
        var dir = Path.GetDirectoryName(_path)!;
        _debounce = new Timer(_ => Reload(raise: true), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(_path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        FileSystemEventHandler changed = (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Renamed += (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Changes a copy of the settings, saves it and makes it current. Refused (false) while the file
    /// on disk is broken, so a hand edit in progress is never overwritten, and when the file can't be written (then
    /// nothing changes, in memory either).</summary>
    public bool Update(Action<LauncherSettings> change)
    {
        LauncherSettings next;
        lock (_gate)
        {
            if (_fileBroken)
            {
                Log.Info("settings: not saving, because settings.json has a JSON error; fix it first");
                return false;
            }
            next = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(Current, Json), Json) ?? new();
            change(next);
        }
        if (!Save(next)) return false;
        RaiseChanged();
        return true;
    }

    private void Reload(bool raise)
    {
        string text;
        try { text = File.ReadAllText(_path); }
        catch (FileNotFoundException) { return; }
        catch (Exception e)
        {
            Log.Info($"settings: read failed: {e.Message}");
            return;
        }

        LauncherSettings loaded;
        lock (_gate)
        {
            if (text == _lastText) return; // our own write, or an edit that changed nothing
            try
            {
                loaded = Normalize(JsonSerializer.Deserialize<LauncherSettings>(text, Json) ?? new());
            }
            catch (JsonException e)
            {
                // Keep the last good settings and leave the file for the user to fix.
                Log.Info($"settings: {_path} is not valid JSON ({e.Message}); keeping the previous settings");
                _fileBroken = true;
                return;
            }
            _fileBroken = false;
            _lastText = text;
            Current = loaded;
            _version++;
        }

        if (loaded.Version > LauncherSettings.CurrentVersion)
            Log.Info($"settings: version {loaded.Version} is newer than this build ({LauncherSettings.CurrentVersion}); unknown keys are kept");
        Log.Info($"settings: loaded ({loaded.Aliases.Count} aliases, {loaded.IndexedFolders.Count} indexed folders, {loaded.OpenWith.Count} open-with apps, hotkey {loaded.Hotkey})");
        if (raise) RaiseChanged();
    }

    private const int SaveAttempts = 3;

    /// <summary>Writes the settings and makes them current; false (logged) when the file can't be replaced, e.g. while
    /// another program (an antivirus scan, a sync client) briefly holds it. Tried three times, 50 ms apart.</summary>
    private bool Save(LauncherSettings settings)
    {
        var text = JsonSerializer.Serialize(settings, Json);
        lock (_gate)
        {
            var tmp = _path + ".tmp";
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(tmp, text);
                    MoveFile(tmp, _path);
                    _lastText = text;
                    Current = settings;
                    _version++;
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt < SaveAttempts) { Thread.Sleep(50); continue; }
                    Log.Error("settings save", e);
                    try { File.Delete(tmp); } catch (Exception) { /* best effort */ }
                    return false;
                }
            }
        }
    }

    /// <summary>Fills nulls a hand edit may leave (e.g. <c>"aliases": null</c>) and makes alias lookups case-insensitive.</summary>
    private static LauncherSettings Normalize(LauncherSettings s)
    {
        s.Hotkey ??= "Alt+Space";
        s.CheatSheetHotkey = s.CheatSheetHotkey?.Trim() ?? "";
        s.GlazeSignalMode = s.GlazeSignalMode?.Trim() ?? LauncherSettings.DefaultGlazeSignalMode;
        s.WorkspaceOrder = string.Equals(s.WorkspaceOrder?.Trim(), WorkspaceGroups.LeftToRightOrder, StringComparison.OrdinalIgnoreCase)
            ? WorkspaceGroups.LeftToRightOrder : WorkspaceGroups.PrimaryFirst;
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (alias, target) in s.Aliases ?? [])
        {
            if (!string.IsNullOrWhiteSpace(alias) && !string.IsNullOrWhiteSpace(target)) aliases[alias.Trim()] = target;
        }
        s.Aliases = aliases;
        s.IndexedFolders = IndexedFolder.Clean(s.IndexedFolders);
        s.OpenWith = (s.OpenWith ?? []).Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Exe)).ToList();
        foreach (var rule in s.OpenWith)
        {
            rule.Exe = rule.Exe.Trim();
            if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = Path.GetFileNameWithoutExtension(rule.Exe);
            rule.Arguments ??= OpenWithRule.DefaultArguments;
            rule.Extensions = (rule.Extensions ?? []).Select(OpenWithRule.NormalizeExtension).OfType<string>().Distinct().ToList();
        }
        s.WindowWidth = Math.Clamp(s.WindowWidth, LauncherSettings.MinWindowWidth, LauncherSettings.MaxWindowWidth);
        var home = s.Home ??= new();
        home.Recent = Math.Clamp(home.Recent, 0, HomeSettings.MaxRows);
        home.RecentlyOpened = Math.Clamp(home.RecentlyOpened, 0, HomeSettings.MaxRows);
        home.OpenWindows = Math.Clamp(home.OpenWindows, 0, HomeSettings.MaxOpenWindows);
        var search = s.Search ??= new();
        search.Providers ??= new();
        var sizes = search.SectionSizes ??= new();
        foreach (var (get, set) in SectionSizes.ByKind.Values) set(sizes, Math.Clamp(get(sizes), 0, SectionSizes.Max));
        search.SectionOrder = SectionOrder.Clean(search.SectionOrder);
        var folders = s.Folders ??= new();
        folders.OpenIn = string.Equals(folders.OpenIn?.Trim(), FolderSettings.Tab, StringComparison.OrdinalIgnoreCase)
            ? FolderSettings.Tab : FolderSettings.Window;
        s.BrowserTabs ??= new();
        var favorites = s.Favorites ??= new();
        favorites.Folders = FavoriteSettings.CleanFolders(favorites.Folders);
        s.Navigation ??= new();
        var windowActions = s.WindowActions ??= new();
        windowActions.RestartTimeoutSeconds = Math.Clamp(windowActions.RestartTimeoutSeconds,
            WindowActionSettings.MinTimeoutSeconds, WindowActionSettings.MaxTimeoutSeconds);
        s.FrontWindow ??= new();
        (s.Preview ??= new()).Clean();
        var border = s.FocusBorder ??= new();
        border.Color = border.Color?.Trim() ?? "";
        border.Width = Math.Clamp(border.Width, FocusBorderSettings.MinWidth, FocusBorderSettings.MaxWidth);
        border.CornerRadius = Math.Clamp(border.CornerRadius, 0, FocusBorderSettings.MaxRadius);
        (s.PresentMode ??= new()).Clean();
        var clipboard = s.Clipboard ??= new();
        clipboard.MaxSizeMB = Math.Clamp(clipboard.MaxSizeMB, ClipboardSettings.MinSizeMB, ClipboardSettings.MaxSizeLimitMB);
        clipboard.KeepEntries = Math.Clamp(clipboard.KeepEntries, 0, ClipboardSettings.KeepEntriesLimit);
        clipboard.KeepDays = Math.Clamp(clipboard.KeepDays, 0, ClipboardSettings.KeepDaysLimit);
        clipboard.ExcludedApps = ClipboardSettings.CleanApps(clipboard.ExcludedApps);
        // The text-only history's keys (100 entries, 7 days, memory only) don't carry over: the new defaults apply.
        foreach (var key in ClipboardSettings.RetiredKeys) clipboard.Unknown?.Remove(key);
        var fileIndex = s.FileIndex ??= new();
        fileIndex.ExePath = string.IsNullOrWhiteSpace(fileIndex.ExePath) ? null : fileIndex.ExePath.Trim().Trim('"');
        var plugins = new Dictionary<string, PluginSettings>(StringComparer.Ordinal);
        foreach (var (id, plugin) in s.Plugins ?? [])
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            var p = plugin ?? new();
            var searches = new Dictionary<string, PluginSearchSettings>(StringComparer.Ordinal);
            foreach (var (searchId, searchSettings) in p.Searches ?? [])
            {
                if (searchSettings is null || string.IsNullOrWhiteSpace(searchId)) continue;
                if (searchSettings.SectionSize is { } size) searchSettings.SectionSize = Math.Clamp(size, 0, SectionSizes.Max);
                if (searchSettings.Prefix is { } prefix) searchSettings.Prefix = prefix.Trim() is { Length: <= 1 } one ? one : prefix.Trim()[..1];
                searches[searchId.Trim()] = searchSettings;
            }
            p.Searches = searches;
            plugins[id.Trim()] = p;
        }
        s.Plugins = plugins;
        return s;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
