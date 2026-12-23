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

    /// <summary>Open with › on <c>.sln</c> and <c>.slnx</c> files also lists the installed Visual Studio, Rider and VS Code
    /// (<see cref="GlazeLauncher.OpenWith.SolutionIdes"/>), after the user's own apps. Off: only your apps and Windows' list.</summary>
    public bool OpenWithSolutionIdes { get; set; } = true;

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

    /// <summary>Screen reader announcements and reduced motion.</summary>
    public AccessibilitySettings Accessibility { get; set; } = new();

    /// <summary>What the chords on results mean (<see cref="ActionContract"/>).</summary>
    public ActionSettings Actions { get; set; } = new();

    /// <summary>Which shell Open shell › lists first (Ctrl+↵ on a folder, Ctrl+Shift+C everywhere).</summary>
    public ShellSettings Shell { get; set; } = new();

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

    /// <summary>The Processes list (<c>&amp;</c>, <see cref="ProcessSearchProvider"/>).</summary>
    public ProcessSettings Processes { get; set; } = new();

    /// <summary>Actions on the window that was in front when the launcher opened (<see cref="FrontWindowSource"/>).</summary>
    public FrontWindowSettings FrontWindow { get; set; } = new();

    /// <summary>The live preview of the selected window, tab or running app beside the launcher (<see cref="PreviewWindow"/>).</summary>
    public PreviewSettings Preview { get; set; } = new();

    /// <summary>Plugins by id (docs/plugins.md): on or off, and each search's rows in All and prefix. A plugin without an
    /// entry is on, with its own defaults.</summary>
    public Dictionary<string, PluginSettings> Plugins { get; set; } = [];

    /// <summary>Review links (roadmap W6): a review page's address prefix and the local checkout it belongs to. The <c>#</c>
    /// list over the review offers Focus local checkout, and over that checkout's editor Back to review. Empty by default.</summary>
    public List<ReviewLink> ReviewLinks { get; set; } = [];

    /// <summary>Saved projects (roadmap W7, <see cref="ProjectService"/>). Off by default.</summary>
    public ProjectSettings Projects { get; set; } = new();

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
    /// <summary>Keys of the older text-only history (memory or <c>clipboard.dat</c>), and <c>maxSizeBytes</c>, which was
    /// written to the file by mistake until 2026-12-07: dropped on the next save.</summary>
    internal static readonly string[] RetiredKeys = ["persist", "maxEntries", "maxAgeDays", "maxSizeBytes"];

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

    [JsonIgnore] public long MaxSizeBytes => (long)MaxSizeMB * 1024 * 1024;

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
    public string Alignment { get; set; } = "center";
    public bool Teaching { get; set; }
    public bool PrivateView { get; set; }
    public bool StrictDisplay { get; set; }
    public bool BarActions { get; set; }
    public string PauseKey { get; set; } = "";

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
    [JsonIgnore] public double Scale => Size switch { Small => 0.85, Large => 1.25, _ => 1.0 };

    /// <summary>Known values only, numbers in range (a hand edit may leave anything).</summary>
    public void Clean()
    {
        Alignment = Alignment is "left" or "right" ? Alignment : "center";
        PauseKey = PauseKey is "Ctrl+Shift+F9" or "Ctrl+Shift+F10" or "Ctrl+Shift+F11" ? PauseKey : "";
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

    /// <summary>Recent windows (roadmap W2): remember the last windows you worked in (in memory only, never written) and list
    /// them first in Open windows (<c>&lt;</c> with nothing typed). Off by default; off forgets them.</summary>
    public bool RecentWindows { get; set; }

    /// <summary>Recent windows also remember which tab or document was in front (roadmap W4), from plugins that say so
    /// (the browser extension and the VS Code extension, 0.2.0): a tab switch in one window is a visit too, and Enter
    /// brings back that exact tab. In memory only; off by default and only with <see cref="RecentWindows"/>.</summary>
    public bool RecentItems { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>The Processes list (<c>&amp;</c>).</summary>
internal sealed class ProcessSettings
{
    public const int MaxRefreshSeconds = 30;

    /// <summary>List every process on the PC, other users' and the system's too (those can't be ended without
    /// administrator rights). Off by default: only this user's processes in this session.</summary>
    public bool ShowAllUsers { get; set; }

    /// <summary>One row per program (msedge.exe ×23, its CPU and memory summed); typing a PID still lists that one
    /// process. Off: one row per process.</summary>
    public bool GroupByExe { get; set; } = true;

    /// <summary>Seconds between refreshes while the list is shown (1–30); 0 reads them once each time the launcher opens.</summary>
    public int RefreshSeconds { get; set; } = 2;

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

    /// <summary>Wrap long lines in the clipboard preview (code too). On by default; off keeps each line on one row and the
    /// preview scrolls sideways (Shift+wheel).</summary>
    public bool Wrap { get; set; } = true;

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
    /// <summary>Ctrl+J and Ctrl+N move down, Ctrl+P and Ctrl+U up (wrapping like ↑ ↓), as in Emacs, fzf and the older
    /// launcher (Ctrl+U as in vim). Off: those chords do nothing, as before.</summary>
    public bool EmacsKeys { get; set; } = true;

    public bool NumberedResults { get; set; } = true;

    /// <summary>The Ctrl+K list's filter keeps only matches at the start of an action's words (and initials), falling back
    /// to looser matches when there are none (<see cref="ActionFilter"/>). Off: any match counts, as before
    /// ("end" also lists Close window).</summary>
    public bool WordStartActionFilter { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Open shell › on folders and files.</summary>
internal sealed class ShellSettings
{
    public const string Auto = "", Terminal = "terminal", PowerShell = "powershell", Cmd = "cmd";
    public static readonly string[] All = [Auto, Terminal, PowerShell, Cmd];

    /// <summary>The shell listed first, which Ctrl+↵ (folders) and Ctrl+Shift+C open: <c>terminal</c> (Windows Terminal; when
    /// it isn't installed, PowerShell), <c>powershell</c> (7 when on PATH), <c>cmd</c>. Empty (the default): Terminal when
    /// installed, else PowerShell, as before.</summary>
    public string Default { get; set; } = Auto;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>The chords on results and the Ctrl+K order.</summary>
internal sealed class ActionSettings
{
    /// <summary>One meaning per chord on every kind of result and one Ctrl+K order (<see cref="ActionContract"/>): Ctrl+↵
    /// opens another one, Ctrl+Shift+↵ is only "as administrator", the file location and a shell are Ctrl+Shift+E and
    /// Ctrl+Shift+C. Off (the default): each kind keeps its own chords and order, as before.</summary>
    public bool Consistent { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>Screen readers and motion.</summary>
internal sealed class AccessibilitySettings
{
    /// <summary>Read the selected row and the number of results to a screen reader (Narrator, NVDA) as they change.
    /// Costs nothing while no screen reader runs.</summary>
    public bool AnnounceResults { get; set; } = true;

    /// <summary>Turn off the launcher's own animations (the open slide, the selection spring, present mode's sliding,
    /// pulsing and click rings) even while Windows' "Show animations" is on. Off: they follow Windows (<see cref="Motion"/>).</summary>
    public bool ReduceMotion { get; set; }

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
    /// <summary>"Recent searches": the newest searches that opened a result (<see cref="RecentSearchProvider"/>). 0 by
    /// default: they show only after <c>;</c>.</summary>
    public int RecentSearches { get; set; }
    /// <summary>Browser favorites you use compete for the "Recent" rows like apps and commands. Off by default: the home
    /// screen stays as it was.</summary>
    public bool Favorites { get; set; }

    /// <summary>The first-run tip on top of the home screen ("F1 lists every key, Ctrl+K acts on a result",
    /// <see cref="KeysTipSearchProvider"/>). Turned off once either key is used or the tip is hidden; Settings › Home screen
    /// turns it back on.</summary>
    public bool KeysTip { get; set; } = true;

    public const int MaxHidden = 500, MaxPinned = 20;

    /// <summary>The This window, Actions and Help buttons (roadmap D2): a mouse can reach the window in front's actions, the
    /// selected result's and Help. Off: the scope chips and the footer's drawn hints only, as before.</summary>
    public bool DiscoveryButtons { get; set; } = true;

    /// <summary>One-line hints at the point of use (<see cref="GlazeLauncher.Hints"/>); independent of the first-run tip.</summary>
    public bool? Hints { get; set; }

    /// <summary>The hints already retired (their feature was used); Settings › Home screen clears it.</summary>
    public List<string> SeenHints { get; set; } = [];
    public Dictionary<string, int> HintDays { get; set; } = [];

    /// <summary>Results pinned to the top of the home screen (Ctrl+K › Pin to Home), in order: each by its usage key, with
    /// its title for when it isn't found. Empty by default.</summary>
    public List<HomePin> Pinned { get; set; } = [];

    /// <summary>Paths taken off the home screen with Remove from Recent: "Recently opened" (Windows' Recent items) leaves
    /// them out. Windows' own list isn't touched. Settings › Home screen shows them again.</summary>
    public List<string> HiddenRecent { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>One result pinned to the home screen.</summary>
internal sealed class HomePin
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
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

    /// <summary>The "extension" of folders: a rule with it is offered in Open folder with › on every folder.</summary>
    public const string FolderExtension = "<folder>";

    /// <summary>".md", "md", "*.md" → ".md"; "*" stays; "folder" or "&lt;folder&gt;" → <see cref="FolderExtension"/>;
    /// anything else → null.</summary>
    public static string? NormalizeExtension(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t is "*" or "*.*") return "*";
        if (t is "folder" or "folders" or FolderExtension) return FolderExtension;
        if (t.StartsWith("*.", StringComparison.Ordinal)) t = t[1..];
        if (!t.StartsWith('.')) t = "." + t;
        return t.Length > 1 && t.IndexOfAny([.. Path.GetInvalidFileNameChars(), ' ', '*', '.'], 1) < 0 ? t : null;
    }
}
