using System.Text;
using System.Text.RegularExpressions;

namespace GlazeLauncher;

/// <summary>A typed path worked out. <paramref name="Full"/>: the path itself, without a trailing backslash (a drive root
/// keeps it). <paramref name="Parent"/>: the folder whose items complete it (the path itself when it ended in a
/// backslash; null when nothing can be listed: a server or share name). <paramref name="Leaf"/>: the typed part of the
/// last name, which those items are filtered by ("" lists them all).</summary>
internal readonly record struct TypedPathResult(string Full, string? Parent, string Leaf)
{
    /// <summary>The text ended in a backslash: show the folder's items.</summary>
    public bool ListsFolder => Parent is not null && Leaf.Length == 0;
}

/// <summary>
/// Paths typed in the search box, as Win+R takes them: <c>C:\Win</c>, <c>\\server\share</c>, <c>~\Docs</c>, <c>.\</c> and
/// <c>..\</c> (from the Explorer folder in front, or the profile), and <c>%VAR%\sub</c>. Text only: nothing here touches
/// the disk.
/// </summary>
internal static class TypedPath
{
    private static readonly char[] Invalid = ['<', '>', '|', '"', '?', '*'];
    private static readonly Regex Scoped = new(@"^(%[^%\s\\/]+%|~)\s+(\S.*)$", RegexOptions.Compiled);

    /// <summary>Starts like a path (cheap, for every keystroke). Pasted forms count: in quotes, with doubled backslashes or
    /// forward slashes (<see cref="Clean"/>).</summary>
    public static bool LooksLikePath(string text)
    {
        text = Clean(text);
        if (text.Length == 0) return false;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text.Length == 2 || text[2] == '\\')) return true;
        if (text.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        if (text == "~" || text.StartsWith(@"~\", StringComparison.Ordinal)) return true;
        if (StartsRelative(text)) return true;
        return text[0] == '%' && text.IndexOf('%', 1) is > 1 and var end && text.AsSpan(1, end - 1).IndexOfAny(" \\/") < 0;
    }

    /// <summary>A path as pasted made plain: surrounding quotes (<c>"…"</c>, <c>'…'</c>) dropped, <c>/</c> made <c>\</c>, and
    /// runs of backslashes (a JSON or C# string: <c>C:\\src\\x</c>) made one, except the two of a UNC path's start
    /// (<c>\\\\server</c> → <c>\\server</c>).</summary>
    internal static string Clean(string text)
    {
        var s = text.Trim();
        if (s.Length >= 1 && s[0] is '"' or '\'') s = s[1..];
        if (s.Length >= 1 && s[^1] is '"' or '\'') s = s[..^1];
        s = s.Trim().Replace('/', '\\');
        if (!s.Contains(@"\\", StringComparison.Ordinal)) return s;
        int lead = 0;
        while (lead < s.Length && s[lead] == '\\') lead++;
        var sb = new StringBuilder(s.Length);
        sb.Append('\\', Math.Min(lead, 2));
        for (int i = lead; i < s.Length; i++)
            if (s[i] != '\\' || s[i - 1] != '\\') sb.Append(s[i]);
        return sb.ToString();
    }

    /// <summary><c>.\</c>, <c>..\</c> (either slash), or just <c>.</c> or <c>..</c>.</summary>
    public static bool StartsRelative(string text) =>
        text is "." or ".." || text.StartsWith(@".\", StringComparison.Ordinal) || text.StartsWith("./", StringComparison.Ordinal)
        || text.StartsWith(@"..\", StringComparison.Ordinal) || text.StartsWith("../", StringComparison.Ordinal);

    /// <summary>A folder token and words: <c>%appdata% code</c> or <c>~ notes</c> (file search inside that folder).</summary>
    public static bool SplitScoped(string text, out string folder, out string words)
    {
        var m = Scoped.Match(text.Trim());
        folder = m.Success ? m.Groups[1].Value : "";
        words = m.Success ? m.Groups[2].Value.Trim() : "";
        return m.Success;
    }

    /// <summary>The path <paramref name="text"/> means, or null when it isn't one (or uses a variable that's unknown or a
    /// secret: <paramref name="variable"/> returns null for those).</summary>
    public static TypedPathResult? Resolve(string text, Func<string, string?> variable, string home, string? relativeBase = null)
    {
        text = Clean(text);
        if (!LooksLikePath(text)) return null;
        var s = text;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        if (s == "~") s = home.TrimEnd('\\') + "\\";
        else if (s.StartsWith(@"~\", StringComparison.Ordinal)) s = home.TrimEnd('\\') + s[1..];
        if (Expand(s, variable) is not { } expanded) return null;
        s = expanded;
        if (StartsRelative(s)) s = Path.Combine(relativeBase ?? home, s);
        if (s.Length == 2 && s[1] == ':') s += "\\";
        if (s.Length > 2 && s[1] == ':' && s[2] != '\\') return null; // C:foo is relative to the drive's current folder
        if (!Path.IsPathFullyQualified(s) || s.IndexOfAny(Invalid) >= 0 || s.Any(char.IsControl)) return null;
        if (s.IndexOf(':', 2) >= 0) return null;

        string full;
        try { full = Path.GetFullPath(s); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        bool trailing = s.EndsWith('\\');

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = full[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            // A server or a share's name can't be listed here (that would ask the server): the path's own row only.
            if (parts.Length == 1 || parts.Length == 2 && !trailing)
                return new TypedPathResult(@"\\" + string.Join('\\', parts), null, "");
        }

        var root = Path.GetPathRoot(full);
        bool isRoot = root is not null && full.Length <= root.Length;
        var self = isRoot ? full : full.TrimEnd('\\');
        if (trailing || isRoot) return new TypedPathResult(self, isRoot ? full : self + "\\", "");
        return new TypedPathResult(self, Path.GetDirectoryName(self) is { } parent ? EnsureTrailing(parent) : null, Path.GetFileName(self));
    }

    private static string EnsureTrailing(string folder) => folder.EndsWith('\\') ? folder : folder + "\\";

    /// <summary>Replaces each <c>%NAME%</c>; null when a name is unknown. A lone <c>%</c> stays (a valid file name character).</summary>
    internal static string? Expand(string text, Func<string, string?> variable)
    {
        if (!text.Contains('%')) return text;
        var sb = new StringBuilder(text.Length + 32);
        int i = 0;
        while (i < text.Length)
        {
            int start = text.IndexOf('%', i);
            int end = start < 0 ? -1 : text.IndexOf('%', start + 1);
            if (end < 0) { sb.Append(text, i, text.Length - i); break; }
            sb.Append(text, i, start - i);
            var name = text[(start + 1)..end];
            if (name.Length == 0 || name.IndexOfAny(['\\', ' ']) >= 0)
            {
                // Not a variable: keep the first % and look again from the second.
                sb.Append('%');
                i = start + 1;
                continue;
            }
            if (variable(name) is not { } value) return null;
            sb.Append(value);
            i = end + 1;
        }
        return sb.ToString();
    }
}
