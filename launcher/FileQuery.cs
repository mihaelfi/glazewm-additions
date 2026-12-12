namespace GlazeLauncher;

/// <summary>
/// The parts of GlazeIndex's query grammar the launcher needs to know about (indexer/src/search.rs <c>parse</c>): the
/// filters written into the text (<c>*.zip</c>, <c>ext:zip,rar</c>, <c>file:</c>, <c>folder:</c>, <c>kind:file</c>,
/// <c>in:"D:\My Mods"</c>, <c>sort:size</c>). Tokens split on whitespace outside double quotes, as GlazeIndex does.
/// </summary>
internal static class FileQuery
{
    /// <summary>The words of <paramref name="text"/>, whitespace outside double quotes splitting them.</summary>
    public static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"') { quoted = !quoted; current.Append(c); }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
            }
            else current.Append(c);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>A token GlazeIndex reads as a filter, not a word of the name.</summary>
    public static bool IsFilter(string token)
    {
        var lower = token.ToLowerInvariant();
        return lower.StartsWith("ext:", StringComparison.Ordinal)
            || lower.StartsWith("*.", StringComparison.Ordinal)
            || lower is "file:" or "folder:" or "kind:file" or "kind:folder"
            || lower.StartsWith("in:", StringComparison.Ordinal) && lower.Length > 3
            || lower.StartsWith("sort:", StringComparison.Ordinal);
    }

    /// <summary>The text has at least one filter.</summary>
    public static bool HasFilter(string text) => Tokens(text).Exists(IsFilter);
}
