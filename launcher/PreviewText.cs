using System.Globalization;

namespace GlazeLauncher;

/// <summary>A range of a text: <see cref="Start"/> and <see cref="Length"/> in UTF-16 characters.</summary>
internal readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>One line of a previewed text: where its characters are in the source, and how long its line break is
/// (0 on the last line, 1 for <c>\n</c>, 2 for <c>\r\n</c>).</summary>
internal readonly record struct PreviewLine(int Start, int Length, int Break)
{
    public int End => Start + Length;
}

/// <summary>A piece of one line: highlighted (a search word) or not.</summary>
internal readonly record struct PreviewRun(int Start, int Length, bool Highlighted);

/// <summary>
/// The clipboard preview's text as the view lays it out: a paragraph per line, each line split into highlighted and plain
/// runs. A point in the view is a (line, offset in the line) pair, which maps back to an offset in the source, so a
/// selection copies exactly the entry's characters (its own line endings, tabs and spaces). Words and lines for
/// double- and triple-click are found in the source too. No WPF here; <see cref="PreviewWindow"/> renders it.
/// </summary>
internal static class PreviewText
{
    /// <summary>The source's lines; a text without line breaks is one line, an empty text one empty line.</summary>
    public static IReadOnlyList<PreviewLine> Lines(string text)
    {
        var lines = new List<PreviewLine>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is not ('\n' or '\r')) continue;
            int brk = c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            lines.Add(new PreviewLine(start, i - start, brk));
            i += brk - 1;
            start = i + 1;
        }
        lines.Add(new PreviewLine(start, text.Length - start, 0));
        return lines;
    }

    /// <summary><paramref name="line"/> split at <paramref name="highlights"/> (sorted, not overlapping; a highlight may
    /// cross lines). Empty lines have no runs.</summary>
    public static IReadOnlyList<PreviewRun> Runs(PreviewLine line, IReadOnlyList<TextSpan> highlights)
    {
        var runs = new List<PreviewRun>();
        int at = line.Start;
        foreach (var h in highlights)
        {
            if (h.End <= line.Start) continue;
            if (h.Start >= line.End) break;
            int from = Math.Max(h.Start, line.Start), to = Math.Min(h.End, line.End);
            if (from > at) runs.Add(new PreviewRun(at, from - at, false));
            if (to > from) runs.Add(new PreviewRun(from, to - from, true));
            at = Math.Max(at, to);
        }
        if (at < line.End) runs.Add(new PreviewRun(at, line.End - at, false));
        return runs;
    }

    /// <summary>The source offset of a point <paramref name="offset"/> characters into line <paramref name="line"/>
    /// (clamped to the line).</summary>
    public static int SourceOffset(IReadOnlyList<PreviewLine> lines, int line, int offset)
    {
        if (lines.Count == 0) return 0;
        var l = lines[Math.Clamp(line, 0, lines.Count - 1)];
        return l.Start + Math.Clamp(offset, 0, l.Length);
    }

    /// <summary>The text between two source offsets, in either order (exactly the source's characters).</summary>
    public static string Selected(string text, int anchor, int active)
    {
        int from = Math.Clamp(Math.Min(anchor, active), 0, text.Length), to = Math.Clamp(Math.Max(anchor, active), 0, text.Length);
        return text[from..to];
    }

    /// <summary>The word at <paramref name="index"/> for a double-click: letters, digits and <c>_</c> together; a run of
    /// spaces or of other symbols otherwise. Never crosses a line break; an empty span at a line's end.</summary>
    public static TextSpan WordAt(string text, int index)
    {
        if (text.Length == 0) return new TextSpan(0, 0);
        index = Math.Clamp(index, 0, text.Length);
        // At a line's end (or the text's), the character before is the one clicked.
        if (index == text.Length || text[index] is '\r' or '\n')
        {
            if (index == 0 || text[index - 1] is '\r' or '\n') return new TextSpan(index, 0);
            index--;
        }
        int kind = Kind(text[index]);
        int start = index, end = index + 1;
        while (start > 0 && text[start - 1] is not ('\r' or '\n') && Kind(text[start - 1]) == kind) start--;
        while (end < text.Length && text[end] is not ('\r' or '\n') && Kind(text[end]) == kind) end++;
        return new TextSpan(start, end - start);
    }

    /// <summary>0: part of a word (surrogate pairs and combining marks too, so they stay with their letter); 1: space;
    /// 2: anything else.</summary>
    private static int Kind(char c) =>
        char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark ? 0
        : char.IsWhiteSpace(c) ? 1 : 2;

    /// <summary>The line at <paramref name="index"/> for a triple-click, without its line break.</summary>
    public static TextSpan LineAt(string text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        foreach (var line in Lines(text))
            if (index <= line.End + (line.Break > 0 ? line.Break - 1 : 0)) return new TextSpan(line.Start, line.Length);
        return new TextSpan(text.Length, 0);
    }
}

/// <summary>
/// Where the search words are in a clipboard preview, by the clipboard search's own rules
/// (<see cref="ClipboardSearchProvider.Match(SearchTerms, string)"/>): every place the whole typed text is, ignoring case;
/// when it isn't anywhere and several words were typed, every place each word is. Never letter by letter.
/// </summary>
internal static class PreviewHighlights
{
    /// <summary>At most this many (a short word in a long text would otherwise make thousands of runs).</summary>
    public const int MaxRanges = 400;

    public static IReadOnlyList<TextSpan> Find(string text, SearchTerms terms)
    {
        if (text.Length == 0 || terms.Phrase.Trim().Length == 0) return [];
        var phrase = terms.Phrase.Trim();
        var found = All(text, phrase);
        if (found.Count > 0 || !terms.MultiWord) return found;
        var spans = new List<TextSpan>();
        foreach (var word in terms.Words) spans.AddRange(All(text, word));
        return Merge(spans);
    }

    private static List<TextSpan> All(string text, string word)
    {
        var spans = new List<TextSpan>();
        if (word.Length == 0) return spans;
        for (int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0 && spans.Count < MaxRanges;
             at = at + word.Length >= text.Length ? -1 : text.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase))
            spans.Add(new TextSpan(at, word.Length));
        return spans;
    }

    /// <summary>Sorted and joined where they overlap or touch ("ab" and "bc" in "abc").</summary>
    internal static IReadOnlyList<TextSpan> Merge(List<TextSpan> spans)
    {
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<TextSpan>();
        foreach (var span in spans)
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = new TextSpan(last.Start, Math.Max(last.End, span.End) - last.Start);
            }
            else merged.Add(span);
            if (merged.Count >= MaxRanges) break;
        }
        return merged;
    }
}
