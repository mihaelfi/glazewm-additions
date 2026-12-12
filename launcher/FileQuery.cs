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

    public const string ByScore = "score", BySize = "size", ByModified = "modified";

    /// <summary>
    /// How GlazeIndex sorts the results for <paramref name="text"/>: <see cref="ByScore"/> (relevance), <see cref="BySize"/>
    /// or <see cref="ByModified"/>. A newer GlazeIndex says so in its reply (<c>effectiveSort</c>, see
    /// <see cref="IndexReply.EffectiveSort"/>); this is the same rule for an older one: <c>sort:size</c>,
    /// <c>sort:modified</c> / <c>sort:date</c> (the last one wins), and the biggest first when there are filters but no words.
    /// A pasted relative path (<c>docs\notes</c>) is a name search.
    /// </summary>
    public static string EffectiveSort(string text)
    {
        var trimmed = text.Trim();
        var unquoted = trimmed.Length > 1 && trimmed[0] == '"' && trimmed[^1] == '"' ? trimmed[1..^1] : trimmed;
        if (unquoted.IndexOfAny(['\\', '/']) >= 0 && unquoted.IndexOfAny([':', '"', '<', '>', '|', '?', '*']) < 0) return ByScore;
        string sort = ByScore;
        bool words = false;
        foreach (var token in Tokens(text))
        {
            var lower = token.ToLowerInvariant();
            if (lower.StartsWith("sort:", StringComparison.Ordinal))
                sort = lower[5..] switch { "size" => BySize, "modified" or "date" => ByModified, _ => ByScore };
            else if (!IsFilter(token) && lower.TrimStart('*').Length > 0) words = true;
        }
        return !words && sort == ByScore ? BySize : sort;
    }
}
