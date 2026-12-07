using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace GlazeLauncher;

/// <summary>One row of the keyboard-shortcut cheat sheet (the <c>!</c> scope).</summary>
/// <param name="Combos">Each key combination as its keys ("Alt", "Shift", "3").</param>
/// <param name="Group">The comment above the binding in GlazeWM's config, or the launcher's own group.</param>
/// <param name="Source">"GlazeWM", "resize mode" (a binding mode) or "Launcher".</param>
/// <param name="Commands">The GlazeWM commands exactly as the config has them; empty for the launcher's own keys.</param>
internal sealed record KeyEntry(
    IReadOnlyList<IReadOnlyList<string>> Combos,
    string Title,
    string Group,
    string Source,
    IReadOnlyList<string> Commands)
{
    public const string LauncherSource = "Launcher";

    /// <summary>"Alt+H Alt+←": searchable, and what Copy keys copies (with commas).</summary>
    public string KeysText => string.Join(" ", Combos.Select(c => string.Join("+", c)));

    /// <summary>The combinations as keycaps for <see cref="KeyHints.KeysOnly"/>: one part per combination.</summary>
    public string KeycapText => string.Join("   ", Combos.Select(c => string.Join("+", c)));

    public string CommandsText => string.Join("; ", Commands);

    public bool IsLauncher => Source == LauncherSource;
}

/// <summary>
/// The keyboard-shortcut cheat sheet, ported from the older launcher's <c>ShortcutCatalog</c>: GlazeWM's keybindings and
/// binding modes from its <c>config.yaml</c> (the comment above a binding is its group, each command gets a readable
/// title), and the launcher's own keys, generated from its settings. The config is only read, never written.
/// </summary>
internal static class KeyCatalog
{
    /// <summary>GlazeWM's config: <c>GLAZEWM_CONFIG_PATH</c> when set (GlazeWM's own override), else
    /// <c>%USERPROFILE%\.glzr\glazewm\config.yaml</c>.</summary>
    public static string ConfigPath =>
        Environment.GetEnvironmentVariable("GLAZEWM_CONFIG_PATH") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".glzr", "glazewm", "config.yaml");

    /// <summary>GlazeWM's keybindings and binding modes from a config file, in file order (the bindings, then each mode's).
    /// Bindings and modes that drive the launcher itself are left out (its own keys list them). Throws if the file
    /// can't be read or isn't valid YAML.</summary>
    public static List<KeyEntry> LoadGlazeConfig(string path, string? signalMode = null)
    {
        var text = File.ReadAllText(path);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var yaml = new YamlStream();
        // An unclosed [ ] or { } list makes YamlDotNet 18 fail with a bare InvalidOperationException.
        try { yaml.Load(new StringReader(text)); }
        catch (InvalidOperationException e) { throw new FormatException("a [ ] or { } list isn't closed, or the file ends early", e); }

        var entries = new List<KeyEntry>();
        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root) return entries;

        if (Child(root, "keybindings") is YamlSequenceNode keybindings)
            AddBindings(entries, keybindings, lines, "GlazeWM", defaultGroup: "", signalMode);

        if (Child(root, "binding_modes") is YamlSequenceNode modes)
        {
            foreach (var mode in modes.Children.OfType<YamlMappingNode>())
            {
                var name = Scalar(Child(mode, "name")) ?? "mode";
                if (DrivesLauncher(name, signalMode) || IsSignalMode(name, signalMode)) continue;
                if (Child(mode, "keybindings") is not YamlSequenceNode modeBindings) continue;
                var modeComment = CommentAbove(lines, (int)mode.Start.Line);
                AddBindings(entries, modeBindings, lines, $"{name} mode", modeComment ?? $"Keys while {name} mode is on", signalMode);
            }
        }
        return entries;
    }

    private static void AddBindings(List<KeyEntry> entries, YamlSequenceNode sequence, string[] lines, string source,
        string defaultGroup, string? signalMode)
    {
        var group = defaultGroup;
        foreach (var item in sequence.Children.OfType<YamlMappingNode>())
        {
            // A comment directly above an item starts a new group; items that follow without a blank line between
            // belong to the same group.
            int line = (int)item.Start.Line;
            if (CommentAbove(lines, line) is { } comment) group = comment;
            else if (line >= 2 && string.IsNullOrWhiteSpace(lines[line - 2])) group = defaultGroup;

            var commands = Strings(Child(item, "commands"));
            var bindings = Strings(Child(item, "bindings"));
            if (commands.Count == 0 || bindings.Count == 0) continue;
            // The bindings that open the launcher are listed under its own keys.
            if (commands.Any(c => DrivesLauncher(c, signalMode))) continue;

            var combos = bindings.Select(b => (IReadOnlyList<string>)b.Split('+').Select(KeyLabel).ToList()).ToList();
            entries.Add(new KeyEntry(combos, Describe(commands), group, source, commands));
        }
    }

    /// <summary>A GlazeWM command, mode name or binding that drives the launcher: it names the launcher (its exe), or
    /// turns its signal binding mode (<c>glazeSignalMode</c>) on or off.</summary>
    internal static bool DrivesLauncher(string text, string? signalMode)
    {
        if (text.Contains("glazelauncher", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(signalMode)) return false;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 && parts[0] is "wm-enable-binding-mode" or "wm-disable-binding-mode"
            && parts[1] == "--name" && string.Equals(parts[2], signalMode.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSignalMode(string name, string? signalMode) =>
        !string.IsNullOrWhiteSpace(signalMode) && string.Equals(name, signalMode.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>GlazeWM commands as a readable title, e.g. "Move window to workspace 3 and follow".</summary>
    internal static string Describe(IReadOnlyList<string> commands)
    {
        if (commands.Count == 2 && commands[0].StartsWith("move ", StringComparison.Ordinal) &&
            commands[1].StartsWith("focus ", StringComparison.Ordinal) &&
            commands[0]["move ".Length..] == commands[1]["focus ".Length..])
        {
            return DescribeOne(commands[0]) + " and follow";
        }
        return string.Join(", then ", commands.Select(DescribeOne));
    }

    private static string DescribeOne(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return command;

        var verb = parts[0];
        var flag = parts.Length > 1 ? parts[1] : "";
        var arg = parts.Length > 2 ? string.Join(' ', parts[2..]) : "";

        return (verb, flag) switch
        {
            ("focus", "--direction") => $"Focus window {arg}",
            ("focus", "--workspace") => $"Go to workspace {arg}",
            ("focus", "--workspace-in-direction") => $"Focus screen {arg}",
            ("focus", "--monitor") => $"Focus screen {arg}",
            ("focus", "--next-active-workspace") => "Next active workspace",
            ("focus", "--prev-active-workspace") => "Previous active workspace",
            ("focus", "--next-active-workspace-on-monitor") => "Next workspace on this screen",
            ("focus", "--prev-active-workspace-on-monitor") => "Previous workspace on this screen",
            ("focus", "--next-workspace") => "Next workspace",
            ("focus", "--prev-workspace") => "Previous workspace",
            ("focus", "--recent-workspace") => "Back to the last workspace",
            ("move", "--direction") => $"Move window {arg}",
            ("move", "--workspace") => $"Move window to workspace {arg}",
            ("move", "--workspace-in-direction") => $"Move window to the screen {arg}",
            ("move-workspace", "--direction") => $"Move workspace to the screen {arg}",
            ("resize", "--width") => $"Resize width {arg}",
            ("resize", "--height") => $"Resize height {arg}",
            ("toggle-floating", _) => "Toggle floating" + (flag == "--centered" ? " (centered)" : ""),
            ("toggle-fullscreen", _) => "Toggle fullscreen",
            ("toggle-tiling", _) => "Make window tiling",
            ("toggle-minimized", _) => "Minimize window",
            ("toggle-tiling-direction", _) => "Toggle tiling direction",
            ("close", _) => "Close window",
            ("wm-exit", _) => "Exit GlazeWM",
            ("wm-reload-config", _) => "Reload GlazeWM config",
            ("wm-redraw", _) => "Redraw all windows",
            ("wm-toggle-pause", _) => "Pause / resume GlazeWM",
            ("wm-cycle-focus", _) => "Cycle focus: tiling → floating → fullscreen",
            ("wm-enable-binding-mode", "--name") => $"Enter {arg} mode",
            ("wm-disable-binding-mode", "--name") => $"Leave {arg} mode",
            ("shell-exec", _) => $"Run {string.Join(' ', parts[1..])}",
            _ => char.ToUpperInvariant(command[0]) + command[1..].Replace('-', ' '),
        };
    }

    /// <summary>A key name from GlazeWM's config (or a launcher key) as shown on a keycap.</summary>
    internal static string KeyLabel(string key) => key.Trim().ToLowerInvariant() switch
    {
        "alt" or "menu" => "Alt",
        "lalt" or "lmenu" => "LAlt",
        "ralt" or "rmenu" => "RAlt",
        "ctrl" or "control" => "Ctrl",
        "lctrl" => "LCtrl",
        "rctrl" => "RCtrl",
        "shift" => "Shift",
        "lshift" => "LShift",
        "rshift" => "RShift",
        "win" or "lwin" or "rwin" => "Win",
        "left" => "←",
        "right" => "→",
        "up" => "↑",
        "down" => "↓",
        "enter" or "return" => "Enter",
        "space" => "Space",
        "escape" or "esc" => "Esc",
        "tab" => "Tab",
        "back" or "backspace" => "Bksp",
        "delete" => "Del",
        "page_up" or "pageup" or "pgup" or "prior" => "PgUp",
        "page_down" or "pagedown" or "pgdn" or "next" => "PgDn",
        "oem_question" or "oemquestion" => "/",
        "oem_comma" or "oemcomma" => ",",
        "oem_period" or "oemperiod" => ".",
        "oem_minus" or "oemminus" => "-",
        "oem_plus" or "oemplus" => "=",
        "oem_semicolon" or "oemsemicolon" => ";",
        "oem_quotes" or "oemquotes" => "'",
        "oem_tilde" or "oemtilde" => "`",
        "oem_open_brackets" or "oemopenbrackets" => "[",
        "oem_close_brackets" or "oemclosebrackets" => "]",
        "oem_pipe" or "oempipe" => "\\",
        var k when k.Length == 1 => k.ToUpperInvariant(),
        var k when k.Length == 0 => k,
        var k => char.ToUpperInvariant(k[0]) + k[1..],
    };

    /// <summary>The group of the keys that work inside the launcher (listed after GlazeWM's).</summary>
    public const string InsideGroup = "Inside the launcher";

    /// <summary>A launcher hotkey's text ("Alt+Shift+OemQuestion") as keycaps.</summary>
    private static IReadOnlyList<string> Combo(string text) => text.Split('+').Select(KeyLabel).ToList();

    /// <summary>The launcher's own keys, from its settings: what opens it, the workspace keys it registers, and the keys
    /// inside it. <paramref name="launcherHotkey"/> is the key that actually opens it (the settings' one unless Windows
    /// refused it).</summary>
    public static List<KeyEntry> LauncherKeys(LauncherSettings settings, string? launcherHotkey = null)
    {
        var entries = new List<KeyEntry>();
        void Add(string group, string title, params string[] combos) =>
            entries.Add(new KeyEntry(combos.Select(Combo).ToList(), title, group, KeyEntry.LauncherSource, []));

        const string open = "GlazeLauncher";
        var hotkey = launcherHotkey
            ?? (LauncherHotkey.TryParse(settings.Hotkey, out var parsed, out _) ? parsed : LauncherHotkey.Default).ToString();
        Add(open, "Open or close the launcher", hotkey);
        if (LauncherHotkey.TryParse(settings.CheatSheetHotkey, out var keys, out _))
            Add(open, "Open the launcher in Keys (this list)", keys.ToString());

        // The keys WorkspaceManager registers (App.SetWorkspaceHotkeys) while GlazeWM runs.
        const string workspaces = "Workspaces on the monitor you're on (GlazeLauncher)";
        Add(workspaces, "Go to workspace N (1–9, 0) on this monitor", "Alt+0–9");
        Add(workspaces, "Move the window to workspace N on this monitor and follow", "Alt+Shift+0–9");
        Add(workspaces, "Sync workspaces to monitors", "Ctrl+Alt+R");

        const string inside = InsideGroup;
        foreach (var (title, combos) in InLauncher(settings.Navigation.EmacsKeys)) Add(inside, title, combos);
        return entries;
    }

    /// <summary>The keys <c>MainWindow.HandleKey</c> handles, in words. Keep this in step with it.</summary>
    internal static IEnumerable<(string Title, string[] Combos)> InLauncher(bool emacsKeys)
    {
        yield return ("Run the selected result's default action", ["Enter"]);
        yield return ("Its second action (new window, bring here, shell here, …)", ["Ctrl+Enter"]);
        yield return ("Stay on this workspace, or open in a new window", ["Shift+Enter"]);
        yield return ("Run as administrator", ["Ctrl+Shift+Enter"]);
        yield return ("Actions for the selected result", ["Ctrl+K", "→"]);
        yield return ("Send to workspace N (Shift: stay here); in the actions, run row N", ["Ctrl+0–9"]);
        yield return ("Close the selected window", ["Ctrl+W"]);
        yield return ("Forget the selected clipboard entry", ["Ctrl+Del"]);
        yield return ("Move the selection", ["↑", "↓", "Tab", "Shift+Tab"]);
        if (emacsKeys)
        {
            yield return ("Move the selection down", ["Ctrl+J", "Ctrl+N"]);
            yield return ("Move the selection up", ["Ctrl+P"]);
        }
        yield return ("Move the selection by a page", ["PgUp", "PgDn"]);
        yield return ("Next / previous scope", ["Ctrl+Tab", "Ctrl+Shift+Tab"]);
        foreach (var (prefix, placeholder) in Scopes.List.Select(s => (s.Prefix, s.Placeholder)))
            if (prefix is { } p) yield return ($"{placeholder.TrimEnd('…', '.')} (type {p} first)", [p.ToString()]);
        yield return ("Loose search: any word order, looser matching (type * first, also after a scope's prefix)", [Query.LoosePrefix.ToString()]);
        yield return ("Actions for the window that was in front (type # first; #3 ↵ moves it to workspace 3)", [FrontWindowSource.Prefix.ToString()]);
        yield return ("Back to All (in an empty search box)", ["Bksp"]);
        yield return ("Browse a folder inside the launcher", ["→"]);
        yield return ("Up a folder while browsing", ["←", "Bksp"]);
        yield return ("Sort / reverse the sort while browsing", ["Ctrl+S", "Ctrl+Shift+S"]);
        yield return ("Launcher settings", ["Ctrl+,"]);
        yield return ("Keys: this list (again: back to All)", ["F1"]);
        yield return ("Back a level, or close", ["Esc"]);
    }

    /// <summary>Text above <paramref name="oneBasedLine"/>: the comment lines right above it, first sentence only.</summary>
    private static string? CommentAbove(string[] lines, int oneBasedLine)
    {
        var parts = new List<string>();
        for (int i = oneBasedLine - 2; i >= 0 && i < lines.Length; i--)
        {
            var trimmed = lines[i].Trim();
            if (!trimmed.StartsWith('#')) break;
            parts.Insert(0, trimmed.TrimStart('#').Trim());
        }
        if (parts.Count == 0) return null;

        var comment = string.Join(" ", parts);
        var end = comment.IndexOf(". ", StringComparison.Ordinal);
        return (end > 0 ? comment[..end] : comment).TrimEnd('.');
    }

    private static YamlNode? Child(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static string? Scalar(YamlNode? node) => (node as YamlScalarNode)?.Value;

    private static List<string> Strings(YamlNode? node) => node switch
    {
        YamlSequenceNode seq => seq.Children.OfType<YamlScalarNode>().Select(s => s.Value ?? "").Where(s => s.Length > 0).ToList(),
        YamlScalarNode scalar when !string.IsNullOrEmpty(scalar.Value) => [scalar.Value],
        _ => [],
    };

    /// <summary>Why a config couldn't be read, in one line.</summary>
    internal static string ReadError(Exception e, string path) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => $"GlazeWM's config wasn't found: {path}",
        YamlException y => $"GlazeWM's config isn't valid YAML (line {y.Start.Line}): {y.Message}",
        FormatException f => $"GlazeWM's config isn't valid YAML: {f.Message}",
        _ => $"Couldn't read GlazeWM's config ({path}): {e.Message}",
    };
}

/// <summary>
/// GlazeWM's keys, re-read only when the config (or the signal mode that filters it) changed: each launcher open checks
/// the file's time and size (one stat) and parses again in the background when they differ. Thread-safe.
/// </summary>
internal sealed class KeyCatalogCache(Func<string>? configPath = null)
{
    private readonly object _gate = new();
    private (string Path, DateTime Written, long Length, string? Mode)? _stamp;

    public IReadOnlyList<KeyEntry> Glaze { get; private set; } = [];

    /// <summary>Why the config couldn't be read, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>The config path last read.</summary>
    public string Path { get; private set; } = "";

    public bool Loaded { get; private set; }

    /// <summary>Re-parses when the file changed; true when <see cref="Glaze"/> or <see cref="Error"/> changed.</summary>
    public bool Refresh(string? signalMode)
    {
        var path = configPath?.Invoke() ?? KeyCatalog.ConfigPath;
        var info = new FileInfo(path);
        var stamp = info.Exists ? (path, info.LastWriteTimeUtc, info.Length, signalMode) : (path, DateTime.MinValue, -1L, signalMode);
        lock (_gate)
        {
            if (Loaded && _stamp == stamp) return false;
        }

        IReadOnlyList<KeyEntry> entries = [];
        string? error = null;
        try { entries = KeyCatalog.LoadGlazeConfig(path, signalMode); }
        catch (Exception e) when (e is UnauthorizedAccessException || e is IOException and not FileNotFoundException and not DirectoryNotFoundException)
        {
            // Being written right now (an editor, GlazeWM): keep what was read before and read it again on the next open,
            // instead of showing an error until the file changes once more.
            Log.Info($"keys: {path} can't be read just now ({e.Message}); trying again on the next open");
            return false;
        }
        catch (Exception e)
        {
            error = KeyCatalog.ReadError(e, path);
            Log.Info($"keys: {error}");
        }
        lock (_gate)
        {
            _stamp = stamp;
            Glaze = entries;
            Error = error;
            Path = path;
            Loaded = true;
        }
        if (error is null) Log.Info($"keys: {entries.Count} GlazeWM keybindings read from {path}");
        return true;
    }
}
