namespace GlazeLauncher;

[Flags]
internal enum KeyMods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>A key combination as present mode matches it: the modifiers held (either side) and the virtual-key code of
/// the key pressed (never a modifier).</summary>
internal readonly record struct Chord(KeyMods Mods, int Vk)
{
    /// <summary>The keys as keycaps, modifiers first ("Ctrl", "Alt", "Shift", "Win", then the key).</summary>
    public IReadOnlyList<string> Keys
    {
        get
        {
            var keys = new List<string>(5);
            if (Mods.HasFlag(KeyMods.Ctrl)) keys.Add("Ctrl");
            if (Mods.HasFlag(KeyMods.Alt)) keys.Add("Alt");
            if (Mods.HasFlag(KeyMods.Shift)) keys.Add("Shift");
            if (Mods.HasFlag(KeyMods.Win)) keys.Add("Win");
            keys.Add(PresentKeys.Label(Vk));
            return keys;
        }
    }

    public override string ToString() => string.Join("+", Keys);
}

/// <summary>Where a line comes from: its tag on the overlay.</summary>
internal enum PresentSource { GlazeWM, Launcher, Windows, Zebar }

/// <summary>What a key is expected to change, so its outcome can be read from GlazeWM's next snapshot.</summary>
internal enum PresentOutcome { None, Workspace, FocusWindow, MoveWindow }

/// <summary>One catalog row as present mode shows it: every combination that does it (for "also"), its description,
/// where it comes from, and the binding mode it belongs to (null for the normal keys).</summary>
internal sealed record PresentEntry(
    IReadOnlyList<Chord> Chords,
    string Title,
    PresentSource Source,
    string? Mode,
    PresentOutcome Outcome);

/// <summary>A recognised key press: the entry, the chord actually pressed, the entry's other chords, and the title with
/// a digit range filled in ("Go to workspace 3 on this monitor").</summary>
internal sealed record PresentHit(PresentEntry Entry, Chord Pressed, IReadOnlyList<Chord> Also, string Title, string? Hint = null)
{
    /// <summary>The same entry and the same keys: a repeat (×2, ×3…).</summary>
    public bool SameAs(PresentHit other) => Entry == other.Entry && Pressed == other.Pressed && Hint == other.Hint;
}

/// <summary>What present mode's matching depends on at the moment of a key press.</summary>
/// <param name="Mode">GlazeWM's first active binding mode (its keys replace the normal ones), or null.</param>
/// <param name="LauncherOpen">The launcher window is showing. It will report its own actions.</param>
/// <param name="GlazeConnected">GlazeWM runs: its keys and the launcher's workspace keys count.</param>
/// <param name="WindowsShortcuts">The built-in Windows list counts.</param>
internal readonly record struct PresentState(string? Mode, bool LauncherOpen, bool GlazeConnected, bool WindowsShortcuts);

/// <summary>Virtual-key codes and their keycap labels (the same labels as <see cref="KeyCatalog.KeyLabel"/>).</summary>
internal static class PresentKeys
{
    public const int VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12,
        VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_END = 0x23, VK_HOME = 0x24,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_SNAPSHOT = 0x2C, VK_INSERT = 0x2D, VK_DELETE = 0x2E,
        VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_F1 = 0x70, VK_F24 = 0x87,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;

    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["←"] = VK_LEFT, ["→"] = VK_RIGHT, ["↑"] = VK_UP, ["↓"] = VK_DOWN,
        ["Left"] = VK_LEFT, ["Right"] = VK_RIGHT, ["Up"] = VK_UP, ["Down"] = VK_DOWN,
        ["Enter"] = VK_RETURN, ["Return"] = VK_RETURN, ["Space"] = VK_SPACE, ["Esc"] = VK_ESCAPE, ["Escape"] = VK_ESCAPE,
        ["Tab"] = VK_TAB, ["Bksp"] = VK_BACK, ["Backspace"] = VK_BACK, ["Back"] = VK_BACK,
        ["Del"] = VK_DELETE, ["Delete"] = VK_DELETE, ["Ins"] = VK_INSERT, ["Insert"] = VK_INSERT,
        ["Home"] = VK_HOME, ["End"] = VK_END, ["PgUp"] = VK_PRIOR, ["PageUp"] = VK_PRIOR, ["Prior"] = VK_PRIOR,
        ["PgDn"] = VK_NEXT, ["PageDown"] = VK_NEXT, ["Next"] = VK_NEXT, ["PrtScn"] = VK_SNAPSHOT, ["PrintScreen"] = VK_SNAPSHOT,
        ["Snapshot"] = VK_SNAPSHOT,
        ["/"] = 0xBF, [","] = 0xBC, ["."] = 0xBE, ["-"] = 0xBD, ["="] = 0xBB, [";"] = 0xBA, ["'"] = 0xDE, ["`"] = 0xC0,
        ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC,
    };

    private static readonly Dictionary<int, string> Labels = new()
    {
        [VK_LEFT] = "←", [VK_RIGHT] = "→", [VK_UP] = "↑", [VK_DOWN] = "↓", [VK_RETURN] = "Enter", [VK_SPACE] = "Space",
        [VK_ESCAPE] = "Esc", [VK_TAB] = "Tab", [VK_BACK] = "Bksp", [VK_DELETE] = "Del", [VK_INSERT] = "Ins", [VK_HOME] = "Home",
        [VK_END] = "End", [VK_PRIOR] = "PgUp", [VK_NEXT] = "PgDn", [VK_SNAPSHOT] = "PrtScn",
        [0xBF] = "/", [0xBC] = ",", [0xBE] = ".", [0xBD] = "-", [0xBB] = "=", [0xBA] = ";", [0xDE] = "'", [0xC0] = "`",
        [0xDB] = "[", [0xDD] = "]", [0xDC] = "\\",
    };

    /// <summary>The virtual-key code for a keycap label ("H", "3", "F5", "←", "PgUp", "/"), or 0.</summary>
    public static int Vk(string label)
    {
        var key = label.Trim();
        if (key.Length == 1 && char.IsAsciiLetter(key[0])) return char.ToUpperInvariant(key[0]);
        if (key.Length == 1 && char.IsAsciiDigit(key[0])) return key[0];
        if (Named.TryGetValue(key, out int vk)) return vk;
        if (key.Length is 2 or 3 && key[0] is 'F' or 'f' && int.TryParse(key[1..], out int f) && f is >= 1 and <= 24) return VK_F1 + f - 1;
        // A hotkey's key name ("OemQuestion") as KeyCatalog labels it.
        var mapped = KeyCatalog.KeyLabel(key);
        return mapped != key && Named.TryGetValue(mapped, out vk) ? vk : 0;
    }

    /// <summary>The keycap label for a virtual-key code.</summary>
    public static string Label(int vk)
    {
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9') return ((char)vk).ToString();
        if (vk is >= VK_F1 and <= VK_F24) return $"F{vk - VK_F1 + 1}";
        if (vk is >= 0x60 and <= 0x69) return $"Num{vk - 0x60}";
        return Labels.TryGetValue(vk, out var label) ? label : $"0x{vk:X2}";
    }

    public static bool IsModifier(int vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN
        or VK_LSHIFT or VK_RSHIFT or VK_LCONTROL or VK_RCONTROL or VK_LMENU or VK_RMENU;

    /// <summary>The modifier a virtual-key code is (either side), or <see cref="KeyMods.None"/>.</summary>
    public static KeyMods ModifierOf(int vk) => vk switch
    {
        VK_SHIFT or VK_LSHIFT or VK_RSHIFT => KeyMods.Shift,
        VK_CONTROL or VK_LCONTROL or VK_RCONTROL => KeyMods.Ctrl,
        VK_MENU or VK_LMENU or VK_RMENU => KeyMods.Alt,
        VK_LWIN or VK_RWIN => KeyMods.Win,
        _ => KeyMods.None,
    };

    /// <summary>A key that types something: letters, digits, Space, punctuation and the number pad. Without Ctrl, Alt or
    /// Win (Shift alone still types), such a press is text, and present mode never shows it, except as a binding mode's
    /// key while that mode is on.</summary>
    public static bool IsTyping(Chord chord) =>
        (chord.Mods & (KeyMods.Ctrl | KeyMods.Alt | KeyMods.Win)) == 0 && IsPrintable(chord.Vk);

    private static bool IsPrintable(int vk) => vk is >= 'A' and <= 'Z' or >= '0' and <= '9' or VK_SPACE
        or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDF or 0xE2;

    /// <summary>A keycap combination ("Alt", "Shift", "3") as chords; a "0–9" key gives one chord per digit (with the
    /// digit). Empty when a key isn't known.</summary>
    public static List<(Chord Chord, char? Digit)> Parse(IReadOnlyList<string> combo)
    {
        var mods = KeyMods.None;
        string? key = null;
        foreach (var part in combo)
        {
            var m = part.Trim().ToLowerInvariant() switch
            {
                "ctrl" or "lctrl" or "rctrl" or "control" => KeyMods.Ctrl,
                "alt" or "lalt" or "ralt" => KeyMods.Alt,
                "shift" or "lshift" or "rshift" => KeyMods.Shift,
                "win" or "lwin" or "rwin" => KeyMods.Win,
                _ => KeyMods.None,
            };
            if (m != KeyMods.None) { mods |= m; continue; }
            if (key is not null) return [];
            key = part;
        }
        if (key is null) return [];
        if (key.Replace('-', '–') == "0–9")
            return Enumerable.Range(0, 10).Select(d => (new Chord(mods, '0' + d), (char?)(char)('0' + d))).ToList();
        int vk = Vk(key);
        return vk == 0 ? [] : [(new Chord(mods, vk), null)];
    }
}

/// <summary>
/// Present mode's key catalog: GlazeWM's keybindings and binding modes (from its real config, through
/// <see cref="KeyCatalog"/>), the launcher's global keys and a short list of common Windows shortcuts, indexed by chord.
/// <see cref="Match"/> decides what a press shows; anything it doesn't know shows nothing. Immutable; built again when
/// the config or the settings change.
/// </summary>
internal sealed class PresentCatalog
{
    private readonly Dictionary<Chord, (PresentEntry Entry, char? Digit)> _launcherGlobal = [];
    private readonly Dictionary<Chord, (PresentEntry Entry, char? Digit)> _launcherWorkspace = [];
    private readonly Dictionary<Chord, (PresentEntry Entry, char? Digit)> _glaze = [];
    private readonly Dictionary<string, Dictionary<Chord, (PresentEntry Entry, char? Digit)>> _modes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Chord, (PresentEntry Entry, char? Digit)> _windows = [];

    public static readonly PresentCatalog Empty = new([], [], []);

    /// <param name="glaze">GlazeWM's rows (<see cref="KeyCatalogCache.Glaze"/>): the keybindings, then each mode's.</param>
    /// <param name="launcher">The launcher's rows (<see cref="KeyCatalog.LauncherKeys"/>).</param>
    /// <param name="windows">Windows shortcuts (<see cref="WindowsShortcuts"/>), or none.</param>
    public PresentCatalog(IReadOnlyList<KeyEntry> glaze, IReadOnlyList<KeyEntry> launcher, IReadOnlyList<(string Keys, string Title)> windows)
    {
        foreach (var entry in glaze)
        {
            var mode = ModeOf(entry.Source);
            var target = mode is null ? _glaze : ModeIndex(mode);
            Add(target, entry with { Title = AudienceCommand(entry.Commands) }, PresentSource.GlazeWM, mode is "resize" ? mode : null, OutcomeOf(entry.Commands));
        }
        foreach (var entry in launcher)
        {
            if (entry.Group == KeyCatalog.InsideGroup) continue; // Reported by the actual handler.
            if (entry.Group.StartsWith("Workspaces", StringComparison.Ordinal))
                Add(_launcherWorkspace, entry, PresentSource.Launcher, null,
                    entry.Title.StartsWith("Move", StringComparison.Ordinal) ? PresentOutcome.MoveWindow : PresentOutcome.Workspace);
            else Add(_launcherGlobal, entry, PresentSource.Launcher, null, PresentOutcome.None);
        }
        foreach (var (keys, title) in windows)
        {
            var combos = keys.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => (IReadOnlyList<string>)c.Split('+')).ToList();
            Add(_windows, new KeyEntry(combos, title, "", "Windows", []), PresentSource.Windows, null, PresentOutcome.None);
        }
    }

    // Describe only commands with a known grammar. The private Keys list can contain arbitrary arguments.
    internal static string AudienceCommand(IReadOnlyList<string> commands)
    {
        if (commands.Any(c => c.TrimStart().StartsWith("shell-exec", StringComparison.OrdinalIgnoreCase)))
            return "Run external command";
        const string safe = @"\A(?:(?:focus|move|move-workspace) --(?:direction|workspace-in-direction) (?:left|right|up|down)|(?:focus|move) --(?:workspace|monitor) [0-9]{1,4}|focus --(?:(?:next|prev)-(?:active-)?workspace(?:-on-monitor)?|recent-workspace)|resize --(?:width|height) [+-]?[0-9]{1,4}%?|toggle-(?:floating(?: --centered)?|fullscreen|tiling|minimized|tiling-direction)|close|wm-(?:exit|reload-config|redraw|toggle-pause|cycle-focus|(?:enable|disable)-binding-mode --name resize))\z";
        return commands.Count is > 0 and <= 3 && commands.All(c => System.Text.RegularExpressions.Regex.IsMatch(c, safe))
            ? KeyCatalog.Describe(commands) : "Run window manager command";
    }

    private Dictionary<Chord, (PresentEntry, char?)> ModeIndex(string mode)
    {
        if (!_modes.TryGetValue(mode, out var index)) _modes[mode] = index = [];
        return index;
    }

    /// <summary>"resize mode" (a binding mode's rows) → "resize"; null for GlazeWM's normal keys.</summary>
    private static string? ModeOf(string source) =>
        source.EndsWith(" mode", StringComparison.Ordinal) ? source[..^" mode".Length] : null;

    private static void Add(Dictionary<Chord, (PresentEntry, char?)> index, KeyEntry entry, PresentSource source, string? mode,
        PresentOutcome outcome)
    {
        var parsed = entry.Combos.Select(PresentKeys.Parse).ToList();
        // "also" lists the other combinations; a digit range counts as one (its own digit is the one pressed).
        var chords = parsed.Where(p => p.Count == 1).Select(p => p[0].Chord).ToList();
        var presentEntry = new PresentEntry(chords, entry.Title, source, mode, outcome);
        foreach (var combo in parsed)
            foreach (var (chord, digit) in combo)
                index.TryAdd(chord, (presentEntry, digit)); // the first binding of a chord wins, as in GlazeWM
    }

    /// <summary>What a GlazeWM binding's commands are expected to change (the first command that says).</summary>
    internal static PresentOutcome OutcomeOf(IReadOnlyList<string> commands)
    {
        foreach (var command in commands)
        {
            var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var outcome = (parts[0], parts.Length > 1 ? parts[1] : "") switch
            {
                ("move", "--workspace" or "--workspace-in-direction") => PresentOutcome.MoveWindow,
                ("focus", "--direction") or ("wm-cycle-focus", _) => PresentOutcome.FocusWindow,
                ("focus", var flag) when flag.Contains("workspace") || flag == "--monitor" => PresentOutcome.Workspace,
                _ => PresentOutcome.None,
            };
            if (outcome != PresentOutcome.None) return outcome;
        }
        return PresentOutcome.None;
    }

    /// <summary>
    /// What a key press shows, or null: GlazeWM's active binding mode (its keys replace GlazeWM's normal ones, as in
    /// GlazeWM), the launcher's global keys, its workspace keys and GlazeWM's keys (both only while GlazeWM runs), the
    /// Windows list outside the launcher. Typing never shows (only a mode's own keys may be
    /// plain letters), and nor do the text-editing keys inside the launcher.
    /// </summary>
    public PresentHit? Match(Chord chord, PresentState state)
    {
        if (state.Mode is { } mode && state.GlazeConnected && _modes.TryGetValue(mode, out var modeKeys)
            && modeKeys.TryGetValue(chord, out var inMode))
            return Hit(inMode, chord);
        if (PresentKeys.IsTyping(chord)) return null;

        if (_launcherGlobal.TryGetValue(chord, out var found)) return Hit(found, chord);
        if (state.GlazeConnected)
        {
            if (_launcherWorkspace.TryGetValue(chord, out found)) return Hit(found, chord);
            if (state.Mode is null && _glaze.TryGetValue(chord, out found)) return Hit(found, chord);
        }
        if (state.LauncherOpen) return null;
        if (state.WindowsShortcuts && _windows.TryGetValue(chord, out found)) return Hit(found, chord);
        return null;
    }

    /// <summary>The binding modes the catalog knows (their keys show while the mode is on).</summary>
    public IEnumerable<string> Modes => _modes.Keys;

    private static PresentHit Hit((PresentEntry Entry, char? Digit) found, Chord pressed)
    {
        var (entry, digit) = found;
        var also = entry.Chords.Where(c => c != pressed).ToList();
        return new PresentHit(entry, pressed, also, digit is { } d ? FillDigit(entry.Title, d) : entry.Title);
    }

    /// <summary>"Go to workspace N (1–9, 0) on this monitor" with 3 → "Go to workspace 3 on this monitor". A launcher
    /// row that does two things ("…; in the actions, run row N") keeps the first.</summary>
    internal static string FillDigit(string title, char digit)
    {
        var text = title;
        int semicolon = text.IndexOf("; ", StringComparison.Ordinal);
        if (semicolon > 0) text = text[..semicolon];
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*\([^)]*\d–\d[^)]*\)", "");
        return System.Text.RegularExpressions.Regex.Replace(text, @"\bN\b", digit.ToString());
    }

    /// <summary>Common Windows shortcuts (<c>presentMode.windowsShortcuts</c>). A space separates a row's combinations.</summary>
    public static readonly IReadOnlyList<(string Keys, string Title)> WindowsShortcuts =
    [
        ("Ctrl+C", "Copy"), ("Ctrl+X", "Cut"), ("Ctrl+V", "Paste"), ("Ctrl+Z", "Undo"), ("Ctrl+Y Ctrl+Shift+Z", "Redo"),
        ("Ctrl+A", "Select all"), ("Ctrl+S", "Save"), ("Ctrl+F", "Find"), ("Ctrl+P", "Print"), ("Ctrl+N", "New window"),
        ("Ctrl+T", "New tab"), ("Ctrl+W", "Close tab"), ("Ctrl+Shift+T", "Reopen the closed tab"),
        ("Ctrl+Tab", "Next tab"), ("Ctrl+Shift+Tab", "Previous tab"), ("Ctrl+=", "Zoom in"), ("Ctrl+-", "Zoom out"),
        ("Ctrl+0", "Reset zoom"), ("F2", "Rename"), ("F5", "Refresh"), ("F11", "Full screen"),
        ("Alt+Tab", "Switch windows"), ("Alt+Shift+Tab", "Switch windows (back)"), ("Alt+F4", "Close the window"),
        ("Ctrl+Shift+Esc", "Task Manager"), ("PrtScn", "Screenshot"),
        ("Win+E", "File Explorer"), ("Win+D", "Show the desktop"), ("Win+L", "Lock the PC"), ("Win+R", "Run"),
        ("Win+I", "Windows Settings"), ("Win+V", "Clipboard history"), ("Win+.", "Emoji"), ("Win+Shift+S", "Snip a screenshot"),
        ("Win+Tab", "Task view"), ("Win+A", "Quick settings"), ("Win+N", "Notifications"), ("Win+X", "Quick link menu"),
        ("Win+P", "Project to a screen"), ("Win+M", "Minimize all"), ("Win+←", "Snap the window left"),
        ("Win+→", "Snap the window right"), ("Win+↑", "Maximize the window"), ("Win+↓", "Restore or minimize the window"),
    ];
}
