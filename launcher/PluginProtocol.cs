using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace GlazeLauncher;

// The plugin protocol's data (docs/plugins.md): what a plugin declares and the items it sends, parsed and checked here
// with no I/O, so the host and the tests share one set of rules.

internal enum PluginBase { None, Path, Url, Window, Text }

internal enum PluginSearchMode { Push, Query }

internal sealed record PluginIcon(string? Path, string? Glyph);

/// <summary>A window an item lives in (or is): a handle, or a process and/or a piece of the title, all of which must match.
/// <paramref name="TitleSegment"/>: the title split on <paramref name="TitleSeparator"/> must have a segment equal to it
/// (trimmed, any case), so "app" doesn't match "my-app - Visual Studio Code".</summary>
internal sealed record WindowRef(long? Hwnd, int? Pid, string? Process, string? TitleContains, string? TitleSegment = null,
    string? TitleSeparator = null)
{
    public const string DefaultSeparator = " - ";
}

/// <param name="Detail">Muted text after the title in Ctrl+K (protocol 1, optional).</param>
/// <param name="Shifted">Another action of the same type that Shift+Enter (and Shift with its shortcut) runs instead.</param>
internal sealed record PluginAction(string Id, string Title, string Glyph, KeyChord? Shortcut, bool Confirm, string? ConfirmTitle,
    bool Destructive, bool ClosesLauncher, bool FocusWindow, bool RestoreFocus, bool CountsAsUse, string? Glance,
    string? Detail = null, string? Shifted = null);

/// <param name="Builtins">The base's actions to offer, in order; null means all of them.</param>
/// <param name="WindowActions">A <c>url</c> item that names its window also gets Bring window to this workspace and Move
/// window to workspace › (whatever <paramref name="Builtins"/> lists); <c>"windowActions": false</c> leaves them out.</param>
internal sealed record PluginType(string Id, PluginBase Extends, IReadOnlyList<PluginAction> Actions, IReadOnlyList<string>? Builtins,
    string? Default, bool WindowActions = true);

/// <param name="Scope">A built-in scope the search joins (<see cref="PluginParser.JoinableScopes"/>): its rows show in that
/// scope and its section in All, and it has no chip of its own. Null: its own chip and section.</param>
internal sealed record PluginSearch(string Id, string Title, string Chip, char? Prefix, string Placeholder, PluginSearchMode Mode,
    IReadOnlyList<string>? Types, int SectionSize, int MinQueryLength, bool RefreshOnOpen, bool Shared, string? Scope = null);

/// <param name="Supersedes">Built-in providers this plugin replaces for its own process (<see cref="PluginParser.Supersedable"/>),
/// when it also gave <c>plugin.pid</c>: the browser extension replaces the built-in tab rows of its browser.</param>
/// <param name="Capabilities">The optional capabilities both sides speak (<see cref="PluginCapabilities"/>), each at the agreed
/// version; null or empty for a plugin that declared none.</param>
/// <param name="ProjectFolders">The folders the plugin's window has open (<c>project</c>, with that capability).</param>
internal sealed record PluginDeclaration(int ProtocolVersion, string Id, string Name, string? Version, PluginIcon? Icon, string? Instance,
    int? Pid, IReadOnlyList<PluginSearch> Searches, IReadOnlyList<PluginType> Types, IReadOnlyList<string> UrlSchemes,
    IReadOnlyList<string>? Supersedes = null, IReadOnlyDictionary<string, int>? Capabilities = null,
    IReadOnlyList<string>? ProjectFolders = null)
{
    public bool Has(string capability) => Capabilities?.ContainsKey(capability) == true;

    /// <summary>A local type by id, or a base type used directly ("path").</summary>
    public PluginType? TypeFor(string id) =>
        Types.FirstOrDefault(t => t.Id == id) ?? (PluginParser.BaseByName(id) is { } b and not PluginBase.None ? new PluginType(id, b, [], null, null) : null);
}

/// <param name="Preview">The plugin can send a picture of the item (<c>preview</c> request).</param>
/// <param name="Profile">With the identity capability: the opaque key of the browser profile the page is open in.</param>
/// <param name="Private">With the identity capability: a private (InPrivate, incognito) item, never remembered or paired.</param>
internal sealed record PluginItem(string Id, string Type, string Title, string Subtitle, IReadOnlyList<string> Keywords, PluginIcon? Icon,
    string Badge, int[]? Highlight, WindowRef? Window, IReadOnlyList<string>? Actions, JsonElement? Data,
    string? Path, bool? IsFolder, string? Url, string? Text, PluginPreview? Preview = null, string? Profile = null, bool Private = false);

/// <summary>An item's <c>preview</c> hint.</summary>
/// <param name="CapturedAt">When the plugin's picture was taken (Unix ms); null when it has none yet but may take one on request.
/// A new value means a new picture.</param>
/// <param name="Front">The item is what its window shows now (the tab in front), so the live window preview is exact.</param>
internal sealed record PluginPreview(long? CapturedAt, bool Front);


/// <summary>A stdio plugin's manifest (<c>plugins\*.json</c> or <c>plugins\*\plugin.json</c>).</summary>
internal sealed record PluginManifest(string File, PluginDeclaration Declaration, string Command, IReadOnlyList<string> Args,
    string WorkingDirectory, IReadOnlyDictionary<string, string> Environment, bool Resident, int IdleSeconds);

/// <summary>Problems that make a declaration unusable, and warnings about parts that were dropped or ignored.</summary>
internal sealed class PluginProblems
{
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];
}

internal static class PluginParser
{
    public const int ProtocolVersion = 1;
    public const int MaxSearches = 8, MaxTypes = 32, MaxActions = 16, MaxKeywords = 8;
    public const int MaxItems = 5000, MaxMessageBytes = 8 * 1024 * 1024, MaxDataBytes = 4096, MaxText = 1_000_000;

    /// <summary>The launcher's own prefixes, the ones it reserves for later built-ins, and characters with another meaning.</summary>
    public const string TakenPrefixes = ".<^?>!\"$=;" + "_" + "@\\:%~/" + "*" + "#" + "&";

    private static readonly Regex IdPattern = new("^[a-z][a-z0-9.\\-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex ActionIdPattern = new("^[A-Za-z][A-Za-z0-9._\\-]{0,63}$", RegexOptions.Compiled);

    /// <summary>The base types' built-in actions, in the launcher's order. The first is the default.</summary>
    public static readonly IReadOnlyDictionary<PluginBase, string[]> Builtins = new Dictionary<PluginBase, string[]>
    {
        [PluginBase.Path] = ["path.open", "path.openLocation", "path.openWith", "path.runAsAdmin", "path.terminal", "path.copyPath"],
        [PluginBase.Url] = ["url.open", "url.copy"],
        [PluginBase.Window] = ["window.focus", "window.bringHere", "window.moveTo", "window.openLocation", "window.runAsAdmin",
            "window.restartAsAdmin", "window.close", "window.endTask"],
        [PluginBase.Text] = ["text.paste", "text.copy"],
        [PluginBase.None] = [],
    };

    public static PluginBase? BaseByName(string? name) => name switch
    {
        null => PluginBase.None,
        "path" => PluginBase.Path,
        "url" => PluginBase.Url,
        "window" => PluginBase.Window,
        "text" => PluginBase.Text,
        _ => null,
    };

    public static bool IsId(string? id) => id is not null && IdPattern.IsMatch(id);

    /// <summary>A prefix character a plugin may use: printable, not a letter, digit or space, and not taken.</summary>
    public static bool IsAllowedPrefix(char c) =>
        !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c) && !char.IsControl(c) && !char.IsSurrogate(c) && !TakenPrefixes.Contains(c);

    // ---- declarations ----

    /// <summary>Parses <c>initialize</c>'s params (or a manifest's declaration). <paramref name="requireSearches"/> is false for
    /// a stdio plugin, which may leave them to its manifest. Null when <paramref name="problems"/> has errors.</summary>
    public static PluginDeclaration? ParseDeclaration(JsonElement root, PluginProblems problems, bool requireSearches = true)
    {
        if (root.ValueKind != JsonValueKind.Object) { problems.Errors.Add("params: not an object"); return null; }
        int version = root.TryGetProperty("protocolVersion", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
        if (version < 1) problems.Errors.Add("protocolVersion: missing or not a positive integer");

        if (!root.TryGetProperty("plugin", out var plugin) || plugin.ValueKind != JsonValueKind.Object)
        {
            problems.Errors.Add("plugin: missing");
            return null;
        }
        var id = Str(plugin, "id");
        if (!IsId(id)) problems.Errors.Add($"plugin.id: '{id}' must be 2–64 characters a-z 0-9 . - starting with a letter");
        var name = Cut(Str(plugin, "name"), 40);
        if (string.IsNullOrWhiteSpace(name)) problems.Errors.Add("plugin.name: missing");
        var icon = ParseIcon(plugin, "icon");
        var instance = Cut(Str(plugin, "instance"), 80);
        int? pid = plugin.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pv) && pv > 0 ? pv : null;

        var schemes = new List<string>();
        if (root.TryGetProperty("urlSchemes", out var us) && us.ValueKind == JsonValueKind.Array)
            foreach (var s in us.EnumerateArray())
                if (s.ValueKind == JsonValueKind.String && Regex.IsMatch(s.GetString()!, "^[A-Za-z][A-Za-z0-9+.\\-]{0,31}$")
                    && !s.GetString()!.Equals("file", StringComparison.OrdinalIgnoreCase)
                    && !s.GetString()!.Equals("javascript", StringComparison.OrdinalIgnoreCase))
                    schemes.Add(s.GetString()!.ToLowerInvariant());
                else problems.Warnings.Add($"urlSchemes: '{s}' ignored");

        var types = ParseTypes(root, problems);
        var searches = ParseSearches(root, types, problems);
        if (requireSearches && searches.Count == 0 && !root.TryGetProperty("searches", out _)) problems.Errors.Add("searches: missing");
        else if (requireSearches && searches.Count == 0) problems.Errors.Add("searches: none is valid");

        var supersedes = new List<string>();
        if (root.TryGetProperty("supersedes", out var sup) && sup.ValueKind == JsonValueKind.Array)
            foreach (var s in sup.EnumerateArray())
            {
                var name2 = s.ValueKind == JsonValueKind.String ? s.GetString()! : s.ToString();
                if (!Supersedable.Contains(name2)) problems.Warnings.Add($"supersedes: '{name2}' isn't a built-in that can be replaced; ignored");
                else if (pid is null) problems.Warnings.Add($"supersedes: '{name2}' needs plugin.pid; ignored");
                else if (!supersedes.Contains(name2)) supersedes.Add(name2);
            }

        var capabilities = PluginCapabilities.Negotiate(root, problems.Warnings);
        IReadOnlyList<string>? project = capabilities.ContainsKey(PluginCapabilities.Project) && root.TryGetProperty("project", out var pj)
            ? PluginCapabilities.ProjectFolders(pj) : null;

        if (problems.Errors.Count > 0) return null;
        return new PluginDeclaration(version, id!, name!.Trim(), Cut(Str(plugin, "version"), 40), icon, instance, pid, searches, types, schemes,
            supersedes.Count > 0 ? supersedes : null, capabilities.Count > 0 ? capabilities : null, project);
    }

    /// <summary>Built-in providers a plugin may replace for its own process (<c>supersedes</c>).</summary>
    public static readonly IReadOnlyList<string> Supersedable = [BrowserTabsBuiltin];
    public const string BrowserTabsBuiltin = "browserTabs";

    /// <summary>The built-in scopes a push search may join (<c>scope</c>), with the kind its rows take there: the same as the
    /// built-in rows of that scope, so they share its section in All, its switch and its ranking.</summary>
    public static readonly IReadOnlyDictionary<string, ResultKind> JoinableScopes = new Dictionary<string, ResultKind>(StringComparer.Ordinal)
    {
        ["tabs"] = ResultKind.Tab,
    };

    /// <summary>The largest picture a <c>preview</c> reply may carry (decoded bytes) and its largest side in pixels.</summary>
    public const int MaxPreviewBytes = 1024 * 1024, MaxPreviewSide = PreviewPicture.MaxSide;

    /// <summary>Reads a <c>preview</c> reply: <c>{"image": "data:image/jpeg;base64,…", "capturedAt": ms}</c>. Null when there is
    /// no picture, or it isn't a PNG or JPEG data URL within <see cref="MaxPreviewBytes"/>.</summary>
    public static PreviewImage? ParsePreviewReply(JsonElement reply, out string? problem)
    {
        problem = null;
        if (reply.ValueKind != JsonValueKind.Object || Str(reply, "image") is not { } image) return null;
        const string Base64 = ";base64,";
        int comma = image.IndexOf(Base64, StringComparison.Ordinal);
        var mime = comma > 5 && image.StartsWith("data:", StringComparison.Ordinal) ? image[5..comma].ToLowerInvariant() : null;
        if (mime is not ("image/png" or "image/jpeg")) { problem = "image: not a PNG or JPEG data URL"; return null; }
        var data = image.AsSpan(comma + Base64.Length);
        if (data.Length > (MaxPreviewBytes + 2) / 3 * 4) { problem = $"image: larger than {MaxPreviewBytes / 1024} KB"; return null; }
        var bytes = new byte[data.Length * 3 / 4 + 3];
        if (!Convert.TryFromBase64Chars(data, bytes, out int length)) { problem = "image: not valid base64"; return null; }
        bytes = bytes[..length];
        bool png = length > 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G';
        bool jpeg = length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        if (!png && !jpeg) { problem = "image: the data isn't a PNG or JPEG"; return null; }
        long at = reply.TryGetProperty("capturedAt", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt64(out long v) && v > 0 ? v : 0;
        return new PreviewImage(bytes, at);
    }

    private static List<PluginType> ParseTypes(JsonElement root, PluginProblems problems)
    {
        var list = new List<PluginType>();
        if (!root.TryGetProperty("types", out var types) || types.ValueKind != JsonValueKind.Array) return list;
        int index = -1;
        foreach (var t in types.EnumerateArray())
        {
            index++;
            var where = $"types[{index}]";
            if (list.Count >= MaxTypes) { problems.Warnings.Add($"{where}: more than {MaxTypes} types; the rest are ignored"); break; }
            if (t.ValueKind != JsonValueKind.Object) { problems.Warnings.Add($"{where}: not an object"); continue; }
            var id = Str(t, "id");
            if (!IsId(id) || BaseByName(id) is not null and not PluginBase.None)
            {
                problems.Warnings.Add($"{where}.id: '{id}' isn't a valid type id; type dropped");
                continue;
            }
            if (list.Any(x => x.Id == id)) { problems.Warnings.Add($"{where}.id: '{id}' is declared twice; dropped"); continue; }
            var extendsName = Str(t, "extends");
            var b = BaseByName(extendsName);
            if (b is null)
            {
                problems.Warnings.Add($"{where}.extends: unknown base '{extendsName}'; it extends nothing");
                b = PluginBase.None;
            }

            var actions = new List<PluginAction>();
            if (t.TryGetProperty("actions", out var acts) && acts.ValueKind == JsonValueKind.Array)
            {
                int ai = -1;
                foreach (var a in acts.EnumerateArray())
                {
                    ai++;
                    if (actions.Count >= MaxActions) { problems.Warnings.Add($"{where}.actions: more than {MaxActions}; the rest are ignored"); break; }
                    if (ParseAction(a, $"{where}.actions[{ai}]", problems) is not { } action) continue;
                    if (actions.Any(x => x.Id == action.Id) || action.Id.Contains('.') && Builtins[b.Value].Contains(action.Id))
                    {
                        problems.Warnings.Add($"{where}.actions[{ai}].id: '{action.Id}' is used twice; dropped");
                        continue;
                    }
                    actions.Add(action);
                }
            }

            List<string>? builtins = null;
            if (t.TryGetProperty("builtins", out var bi) && bi.ValueKind == JsonValueKind.Array)
            {
                builtins = [];
                foreach (var e in bi.EnumerateArray())
                {
                    var name = e.ValueKind == JsonValueKind.String ? e.GetString()! : e.ToString();
                    if (Builtins[b.Value].Contains(name)) { if (!builtins.Contains(name)) builtins.Add(name); }
                    else problems.Warnings.Add($"{where}.builtins: '{name}' isn't a built-in action of '{extendsName ?? "(none)"}'; ignored");
                }
            }

            var def = Str(t, "default");
            if (def is not null && !actions.Any(a => a.Id == def) && !(builtins ?? (IEnumerable<string>)Builtins[b.Value]).Contains(def))
            {
                problems.Warnings.Add($"{where}.default: '{def}' isn't one of its actions; ignored");
                def = null;
            }
            for (int i = 0; i < actions.Count; i++)
            {
                if (actions[i].Shifted is not { } shifted || (shifted != actions[i].Id && actions.Any(a => a.Id == shifted))) continue;
                problems.Warnings.Add($"{where}.actions[{i}].shifted: '{shifted}' isn't another of its actions; ignored");
                actions[i] = actions[i] with { Shifted = null };
            }
            list.Add(new PluginType(id!, b.Value, actions, builtins, def, Bool(t, "windowActions", true)));
        }
        return list;
    }

    private static PluginAction? ParseAction(JsonElement a, string where, PluginProblems problems)
    {
        if (a.ValueKind != JsonValueKind.Object) { problems.Warnings.Add($"{where}: not an object"); return null; }
        var id = Str(a, "id");
        if (id is null || !ActionIdPattern.IsMatch(id)) { problems.Warnings.Add($"{where}.id: '{id}' isn't valid; action dropped"); return null; }
        var title = Cut(Str(a, "title"), 60);
        if (string.IsNullOrWhiteSpace(title)) { problems.Warnings.Add($"{where}.title: missing; action dropped"); return null; }
        KeyChord? shortcut = null;
        if (Str(a, "shortcut") is { } text)
        {
            shortcut = ParseShortcut(text);
            if (shortcut is null) problems.Warnings.Add($"{where}.shortcut: '{text}' isn't allowed; ignored");
        }
        var glyph = Str(a, "glyph");
        return new PluginAction(id, title.Trim(), glyph is { Length: > 0 and <= 2 } ? glyph : DefaultActionGlyph, shortcut,
            Bool(a, "confirm", false), Cut(Str(a, "confirmTitle"), 120), Bool(a, "destructive", false), Bool(a, "closesLauncher", true),
            Bool(a, "focusWindow", false), Bool(a, "restoreFocus", false), Bool(a, "countsAsUse", true), Cut(Str(a, "glance"), 40),
            Cut(Str(a, "detail"), 80), Str(a, "shifted"));
    }

    public const string DefaultActionGlyph = "\uE768"; // Play
    public const string DefaultItemGlyph = "\uEA86";   // Puzzle

    /// <summary>The shortcuts a plugin action may have (docs/plugins.md, Actions); anything else is null.</summary>
    public static KeyChord? ParseShortcut(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 3) return null;
        var mods = ModifierKeys.None;
        foreach (var m in parts[..^1])
        {
            if (m.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) mods |= ModifierKeys.Control;
            else if (m.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= ModifierKeys.Shift;
            else return null;
        }
        var key = parts[^1];
        if (key.Equals("Enter", StringComparison.OrdinalIgnoreCase))
            return mods == ModifierKeys.None ? null : new KeyChord(Key.Enter, mods);
        if (mods != ModifierKeys.Control) return null;
        if (key.Equals("Delete", StringComparison.OrdinalIgnoreCase)) return new KeyChord(Key.Delete, mods);
        if (key.Equals("Backspace", StringComparison.OrdinalIgnoreCase)) return new KeyChord(Key.Back, mods);
        if (key.Length == 1 && char.IsAsciiLetter(key[0]))
        {
            char c = char.ToUpperInvariant(key[0]);
            if (c is 'K' or 'J' or 'N' or 'P' or 'U') return null;
            return new KeyChord(Key.A + (c - 'A'), mods);
        }
        return null;
    }

    private static List<PluginSearch> ParseSearches(JsonElement root, List<PluginType> types, PluginProblems problems)
    {
        var list = new List<PluginSearch>();
        if (!root.TryGetProperty("searches", out var searches) || searches.ValueKind != JsonValueKind.Array) return list;
        int index = -1;
        foreach (var s in searches.EnumerateArray())
        {
            index++;
            var where = $"searches[{index}]";
            if (list.Count >= MaxSearches) { problems.Warnings.Add($"{where}: more than {MaxSearches} searches; the rest are ignored"); break; }
            if (s.ValueKind != JsonValueKind.Object) { problems.Warnings.Add($"{where}: not an object"); continue; }
            var id = Str(s, "id");
            if (!IsId(id) || list.Any(x => x.Id == id)) { problems.Warnings.Add($"{where}.id: '{id}' isn't valid or is used twice; search dropped"); continue; }
            var title = Cut(Str(s, "title"), 40)?.Trim();
            if (string.IsNullOrEmpty(title)) { problems.Warnings.Add($"{where}.title: missing; search dropped"); continue; }
            var mode = Str(s, "mode") switch { "push" => PluginSearchMode.Push, "query" => (PluginSearchMode?)PluginSearchMode.Query, _ => null };
            if (mode is null) { problems.Warnings.Add($"{where}.mode: must be push or query; search dropped"); continue; }
            char? prefix = null;
            if (Str(s, "prefix") is { } pt)
            {
                if (pt.Length == 1 && IsAllowedPrefix(pt[0])) prefix = pt[0];
                else problems.Warnings.Add($"{where}.prefix: '{pt}' can't be a prefix (one character, not a letter, digit or space, and not {TakenPrefixes}); it has none");
            }
            List<string>? searchTypes = null;
            if (s.TryGetProperty("types", out var st) && st.ValueKind == JsonValueKind.Array)
                searchTypes = st.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
                    .Where(t =>
                    {
                        bool known = types.Any(x => x.Id == t) || BaseByName(t) is not null and not PluginBase.None;
                        if (!known) problems.Warnings.Add($"{where}.types: unknown type '{t}' ignored");
                        return known;
                    }).ToList();
            // Joining a built-in scope: the search's rows go into that scope and its section in All, with no chip of its own.
            string? joined = null;
            if (Str(s, "scope") is { } scopeName)
            {
                if (!JoinableScopes.ContainsKey(scopeName))
                    problems.Warnings.Add($"{where}.scope: '{scopeName}' isn't a built-in scope a search can join ({string.Join(", ", JoinableScopes.Keys)}); it keeps its own chip");
                else if (mode != PluginSearchMode.Push)
                    problems.Warnings.Add($"{where}.scope: only a push search can join a built-in scope; it keeps its own chip");
                else
                {
                    joined = scopeName;
                    if (prefix is not null) problems.Warnings.Add($"{where}.prefix: ignored, the search joins '{scopeName}' and uses its prefix");
                    prefix = null;
                }
            }
            list.Add(new PluginSearch(id!, title, Cut(Str(s, "chip"), 16)?.Trim() is { Length: > 0 } chip ? chip : Cut(title, 16)!,
                prefix, Cut(Str(s, "placeholder"), 80) ?? $"Search {title}…", mode.Value, searchTypes,
                Math.Clamp(Int(s, "sectionSize") ?? 3, 0, SectionSizes.Max), Math.Clamp(Int(s, "minQueryLength") ?? 2, 0, 100),
                Bool(s, "refreshOnOpen", false), Bool(s, "shared", false), joined));
        }
        return list;
    }

    public static PluginIcon? ParseIcon(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var icon)) return null;
        // A bare string is taken as a path, for convenience.
        if (icon.ValueKind == JsonValueKind.String) return ValidLocalPath(icon.GetString()) ? new PluginIcon(icon.GetString(), null) : null;
        if (icon.ValueKind != JsonValueKind.Object) return null;
        var path = Str(icon, "path");
        var glyph = Str(icon, "glyph");
        if (ValidLocalPath(path)) return new PluginIcon(path, null);
        if (glyph is { Length: > 0 and <= 2 }) return new PluginIcon(null, glyph);
        return null;
    }

    public static WindowRef? ParseWindow(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return null;
        long? hwnd = w.TryGetProperty("hwnd", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt64(out long hv) && hv != 0 ? hv : null;
        int? pid = w.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pv) && pv > 0 ? pv : null;
        var process = Cut(Str(w, "process"), 260)?.Trim();
        if (process is not null && process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process[..^4];
        var title = Cut(Str(w, "titleContains"), 260);
        var segment = Cut(Str(w, "titleSegment"), 260)?.Trim();
        if (string.IsNullOrEmpty(segment)) segment = null;
        var separator = Str(w, "titleSeparator");
        if (segment is null || string.IsNullOrEmpty(separator) || separator.Length > 16) separator = segment is null ? null : WindowRef.DefaultSeparator;
        if (hwnd is null && pid is null && string.IsNullOrEmpty(process) && string.IsNullOrEmpty(title) && segment is null) return null;
        return new WindowRef(hwnd, pid, string.IsNullOrEmpty(process) ? null : process, string.IsNullOrEmpty(title) ? null : title,
            segment, separator);
    }

    /// <summary>A fully qualified local or UNC path, not a device path (<c>\\?\</c>, <c>\\.\</c>).</summary>
    public static bool ValidLocalPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length < 32_000 && Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal)
        && path.IndexOfAny(['\0', '\n', '\r']) < 0;

    /// <summary>An absolute URL whose scheme is http, https, mailto or one the plugin declared.</summary>
    public static bool AllowedUrl(string? url, IReadOnlyList<string> schemes) =>
        url is { Length: > 0 and < 8192 } && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme is "http" or "https" or "mailto" || schemes.Contains(uri.Scheme.ToLowerInvariant()));

    // ---- items ----

    /// <summary>Parses a list of items for one search. Invalid items are dropped; <paramref name="dropped"/> gets the count and
    /// the first few reasons.</summary>
    public static List<PluginItem> ParseItems(JsonElement items, PluginDeclaration declaration, PluginSearch search, int limit,
        out int dropped, List<string> reasons)
    {
        var list = new List<PluginItem>();
        dropped = 0;
        if (items.ValueKind != JsonValueKind.Array) { dropped = 1; reasons.Add("items: not an array"); return list; }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int index = -1;
        foreach (var e in items.EnumerateArray())
        {
            index++;
            if (list.Count >= limit) { dropped++; if (reasons.Count < 5) reasons.Add($"more than {limit} items; the rest are cut off"); break; }
            var item = ParseItem(e, declaration, search, out var reason);
            if (item is null || !ids.Add(item.Id))
            {
                dropped++;
                if (reasons.Count < 5) reasons.Add($"items[{index}]: {reason ?? $"id '{item?.Id}' is used twice"}");
                continue;
            }
            list.Add(item);
        }
        dropped = items.GetArrayLength() - list.Count;
        return list;
    }

    public static PluginItem? ParseItem(JsonElement e, PluginDeclaration declaration, PluginSearch search, out string? reason)
    {
        reason = null;
        if (e.ValueKind != JsonValueKind.Object) { reason = "not an object"; return null; }
        var id = Str(e, "id");
        if (string.IsNullOrEmpty(id) || id.Length > 256) { reason = "id missing or longer than 256"; return null; }
        var title = Str(e, "title");
        if (string.IsNullOrWhiteSpace(title)) { reason = "title missing"; return null; }
        var typeId = Str(e, "type");
        var type = typeId is null ? null : declaration.TypeFor(typeId);
        if (type is null) { reason = $"unknown type '{typeId}'"; return null; }
        if (search.Types is { } allowed && !allowed.Contains(type.Id)) { reason = $"type '{typeId}' isn't one of the search's types"; return null; }

        var keywords = new List<string>();
        if (e.TryGetProperty("keywords", out var kw) && kw.ValueKind == JsonValueKind.Array)
            foreach (var k in kw.EnumerateArray())
                if (k.ValueKind == JsonValueKind.String && keywords.Count < MaxKeywords && Cut(OneLine(k.GetString()!), 300) is { Length: > 0 } t) keywords.Add(t);

        int[]? highlight = null;
        if (e.TryGetProperty("highlight", out var hl) && hl.ValueKind == JsonValueKind.Array)
        {
            var positions = new List<int>();
            foreach (var r in hl.EnumerateArray())
                if (r.ValueKind == JsonValueKind.Array && r.GetArrayLength() == 2 && r[0].ValueKind == JsonValueKind.Number
                    && r[1].ValueKind == JsonValueKind.Number && r[0].TryGetInt32(out int s) && r[1].TryGetInt32(out int l)
                    && s >= 0 && l > 0 && s + l <= Math.Min(title.Length, 300))
                    for (int i = s; i < s + l; i++) positions.Add(i);
            if (positions.Count > 0) highlight = [.. positions.Distinct().Order()];
        }

        List<string>? actions = null;
        if (e.TryGetProperty("actions", out var ia) && ia.ValueKind == JsonValueKind.Array)
            actions = ia.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();

        JsonElement? data = null;
        if (e.TryGetProperty("data", out var d) && d.ValueKind != JsonValueKind.Null)
            data = d.GetRawText().Length <= MaxDataBytes ? d.Clone() : null;

        var path = Str(e, "path");
        if (!ValidLocalPath(path)) path = null;
        bool? isFolder = e.TryGetProperty("isFolder", out var f) && f.ValueKind is JsonValueKind.True or JsonValueKind.False ? f.GetBoolean() : null;
        var url = Str(e, "url");
        if (!AllowedUrl(url, declaration.UrlSchemes)) url = null;
        var text = Cut(Str(e, "text"), MaxText);

        PluginPreview? preview = null;
        if (e.TryGetProperty("preview", out var pv) && pv.ValueKind == JsonValueKind.Object)
            preview = new PluginPreview(
                pv.TryGetProperty("capturedAt", out var ca) && ca.ValueKind == JsonValueKind.Number && ca.TryGetInt64(out long at) && at > 0 ? at : null,
                Bool(pv, "front", false));

        // Identity details only from a plugin that agreed to send them; a profile key is opaque and short.
        string? profile = null;
        bool isPrivate = false;
        if (declaration.Has(PluginCapabilities.Identity))
        {
            profile = Str(e, "profile") is { Length: > 0 and <= PluginCapabilities.MaxProfile } pk ? pk : null;
            isPrivate = Bool(e, "private", false);
        }

        return new PluginItem(Cut(id, 256)!, type.Id, Cut(OneLine(title), 300)!.Trim(), Cut(OneLine(Str(e, "subtitle") ?? ""), 300)!.Trim(),
            keywords, ParseIcon(e, "icon"), Cut(OneLine(Str(e, "badge") ?? ""), 12)!, highlight, ParseWindow(e, "window"), actions, data,
            path, isFolder, url, text, preview, profile, isPrivate);
    }

    // ---- manifests ----

    /// <summary>Parses a manifest file's text. <paramref name="folder"/> is the manifest's folder (relative paths start there).</summary>
    public static PluginManifest? ParseManifest(string file, string json, PluginProblems problems)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e) { problems.Errors.Add($"not valid JSON: {e.Message}"); return null; }
        using (doc)
        {
            var root = doc.RootElement;
            var declaration = ParseDeclaration(root, problems);
            if (!root.TryGetProperty("run", out var run) || run.ValueKind != JsonValueKind.Object) { problems.Errors.Add("run: missing"); return null; }
            var command = Str(run, "command");
            if (string.IsNullOrWhiteSpace(command)) problems.Errors.Add("run.command: missing");
            if (declaration is null || problems.Errors.Count > 0) return null;

            var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
            var args = run.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetRawText()).ToList()
                : [];
            var cwd = Str(run, "cwd") is { Length: > 0 } c ? Path.GetFullPath(Path.Combine(folder, c)) : folder;
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (run.TryGetProperty("env", out var en) && en.ValueKind == JsonValueKind.Object)
                foreach (var p in en.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String) env[p.Name] = p.Value.GetString()!;
            // A command with a folder part is relative to the manifest; a bare name is looked up on PATH.
            if (command!.IndexOfAny(['\\', '/']) >= 0 && !Path.IsPathFullyQualified(command)) command = Path.GetFullPath(Path.Combine(folder, command));
            bool resident = Str(run, "lifetime") == "resident";
            int idle = Math.Max(30, Int(run, "idleSeconds") ?? 300);
            return new PluginManifest(file, declaration, command, args, cwd, env, resident, idle);
        }
    }

    // ---- helpers ----

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : null;

    private static bool Bool(JsonElement e, string name, bool fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    internal static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    private static string OneLine(string s) => s.IndexOfAny(['\r', '\n', '\t']) < 0 ? s : s.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
}
