using System.Text.Json;

namespace GlazeLauncher;

// Optional, versioned additions to protocol 1 (docs/plugins.md, "Capabilities"): what a plugin may tell the launcher about
// the exact item in front (a tab, an editor document), the item's identity, its project and how a focus request ended. A
// plugin that doesn't declare them, and a launcher that doesn't know them, keep the protocol as it was. No I/O here.

/// <summary>The capabilities the launcher knows, with the highest version of each it speaks.</summary>
internal static class PluginCapabilities
{
    /// <summary><c>item/activated</c>: the plugin says which of its items the user just brought to the front.</summary>
    public const string ActiveItem = "activeItem";
    /// <summary>An <c>invoke</c> reply says how a focus request ended: <c>focused</c>, <c>closed</c>, <c>refused</c> or <c>unknown</c>.</summary>
    public const string FocusAck = "focusAck";
    /// <summary>Items' <c>url</c> and <c>path</c> are exact, with a browser <c>profile</c> key and a <c>private</c> flag.</summary>
    public const string Identity = "identity";
    /// <summary>The folders the plugin's window has open (<c>project</c> in <c>initialize</c>, <c>project/set</c>).</summary>
    public const string Project = "project";

    public static readonly IReadOnlyDictionary<string, int> Supported = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [ActiveItem] = 1,
        [FocusAck] = 1,
        [Identity] = 1,
        [Project] = 1,
    };

    public const int MaxProjectFolders = 32, MaxProfile = 64, MaxWindowId = 64;

    /// <summary>The capabilities both sides speak, each at the lower of the two versions. A capability the launcher doesn't
    /// know is left out silently (a newer plugin); a value that isn't a positive integer is left out with a warning.</summary>
    public static IReadOnlyDictionary<string, int> Negotiate(JsonElement parameters, List<string> warnings)
    {
        var agreed = new Dictionary<string, int>(StringComparer.Ordinal);
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("capabilities", out var caps)) return agreed;
        if (caps.ValueKind != JsonValueKind.Object) { warnings.Add("capabilities: not an object; ignored"); return agreed; }
        foreach (var p in caps.EnumerateObject())
        {
            if (!Supported.TryGetValue(p.Name, out int ours)) continue;
            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out int theirs) || theirs < 1)
            {
                warnings.Add($"capabilities.{p.Name}: not a positive integer; ignored");
                continue;
            }
            agreed[p.Name] = Math.Min(ours, theirs);
        }
        return agreed;
    }

    /// <summary>A <c>project</c> object's folders: fully qualified local paths, at most <see cref="MaxProjectFolders"/>.</summary>
    public static IReadOnlyList<string> ProjectFolders(JsonElement project)
    {
        var folders = new List<string>();
        if (project.ValueKind != JsonValueKind.Object || !project.TryGetProperty("folders", out var list) || list.ValueKind != JsonValueKind.Array)
            return folders;
        foreach (var f in list.EnumerateArray())
            if (f.ValueKind == JsonValueKind.String && PluginParser.ValidLocalPath(f.GetString()) && folders.Count < MaxProjectFolders
                && !folders.Contains(f.GetString()!, StringComparer.OrdinalIgnoreCase))
                folders.Add(f.GetString()!);
        return folders;
    }
}

/// <summary>Why an item came to the front: the user picked it, the launcher asked for it, or something else did (a script,
/// a link). Only <see cref="User"/> and <see cref="Launcher"/> count as a deliberate visit.</summary>
internal enum ActivationCause { User, Launcher, Other }

/// <summary>An <c>item/activated</c> notification as it arrived, checked for shape only.</summary>
internal sealed record ActivationNotice(int Version, long Sequence, string Search, string Item, string? Window, string? Profile,
    bool Private, ActivationCause Cause);

/// <summary>An accepted activation: the item is in the instance's current list and nothing about it is stale.</summary>
internal sealed record PluginActivation(string PluginId, PluginInstance Instance, string SearchId, PluginItem Item, long Sequence,
    ActivationCause Cause, string? Window, DateTime At);

/// <summary>How a focus request ended (<see cref="PluginCapabilities.FocusAck"/>); <see cref="None"/> when the reply didn't say.</summary>
internal enum PluginOutcome { None, Focused, Closed, Refused, Unknown }

internal static class PluginContext
{
    /// <summary>Reads <c>item/activated</c>'s params; null with a reason when they're malformed or too long.</summary>
    public static ActivationNotice? ParseActivation(JsonElement p, out string? problem)
    {
        problem = null;
        if (p.ValueKind != JsonValueKind.Object) { problem = "params: not an object"; return null; }
        int version = p.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 1;
        if (!p.TryGetProperty("sequence", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out long sequence) || sequence < 0)
        { problem = "sequence: missing or not a non-negative integer"; return null; }
        var search = PluginParser.Str(p, "search");
        if (string.IsNullOrEmpty(search) || search.Length > 64) { problem = "search: missing"; return null; }
        var item = PluginParser.Str(p, "item");
        if (string.IsNullOrEmpty(item) || item.Length > 256) { problem = "item: missing or longer than 256"; return null; }
        var window = PluginParser.Str(p, "window");
        if (window is { Length: > PluginCapabilities.MaxWindowId }) { problem = "window: too long"; return null; }
        var profile = PluginParser.Str(p, "profile");
        if (profile is { Length: > PluginCapabilities.MaxProfile }) { problem = "profile: too long"; return null; }
        // An item whose privacy isn't said is treated as private: it's never remembered.
        bool isPrivate = !p.TryGetProperty("private", out var pr) || pr.ValueKind != JsonValueKind.False;
        var cause = PluginParser.Str(p, "cause") switch
        {
            "user" => ActivationCause.User,
            "launcher" => ActivationCause.Launcher,
            _ => ActivationCause.Other,
        };
        return new ActivationNotice(version, sequence, search, item, window, string.IsNullOrEmpty(profile) ? null : profile, isPrivate, cause);
    }

    /// <summary>An <c>invoke</c> reply's <c>outcome</c>.</summary>
    public static PluginOutcome ParseOutcome(JsonElement reply) => PluginParser.Str(reply, "outcome") switch
    {
        "focused" => PluginOutcome.Focused,
        "closed" => PluginOutcome.Closed,
        "refused" => PluginOutcome.Refused,
        "unknown" => PluginOutcome.Unknown,
        _ => PluginOutcome.None,
    };

    /// <summary>The exact destination an item names, for telling duplicates apart: <c>url:&lt;url&gt;|&lt;profile&gt;</c> for an
    /// http(s) page, <c>path:&lt;path&gt;</c> for a local file. Null without the identity capability, for a private item,
    /// or for anything else. The text is never logged or stored.</summary>
    public static string? IdentityKey(PluginItem item, PluginDeclaration declaration)
    {
        if (item.Private || declaration.Capabilities?.ContainsKey(PluginCapabilities.Identity) != true) return null;
        if (item.Url is { } url && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            return UrlKey(url, item.Profile);
        if (item.Path is { } path && item.IsFolder != true && !path.StartsWith(@"\\", StringComparison.Ordinal)) return PathKey(path);
        return null;
    }

    /// <summary>A page's key: the URL as given (fragment, query order, port and path kept), its scheme and host lower case.</summary>
    public static string UrlKey(string url, string? profile)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            int start = url.IndexOf("://", StringComparison.Ordinal) + 3;
            int end = url.IndexOfAny(['/', '?', '#'], start);
            var authority = end < 0 ? url[start..] : url[start..end];
            var rest = end < 0 ? "/" : url[end..];
            url = uri.Scheme.ToLowerInvariant() + "://" + authority.ToLowerInvariant() + rest;
        }
        return "url:" + url + "|" + profile;
    }

    /// <summary>A file's key: its full path, upper case (Windows compares paths ignoring case).</summary>
    public static string PathKey(string path) => "path:" + path.TrimEnd('\\').ToUpperInvariant();
}
