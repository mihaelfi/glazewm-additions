using System.Text.RegularExpressions;

namespace GlazeLauncher;

/// <summary>Parsed query: free text plus an optional "@N" workspace target. <paramref name="Loose"/>: the text started
/// with <c>*</c> (not <c>*.</c>, the file extension filter): words in any order, anywhere, letter by letter in All too.
/// The <c>*</c> isn't part of <paramref name="Text"/>.</summary>
internal readonly record struct Query(string Text, string? WorkspaceToken, bool Loose = false)
{
    // A separate flag keeps the literal word "free" out of GlazeWM workspace names and commands.
    public bool FreeWorkspace { get; init; }

    private static readonly Regex Target = new(@"(?:^|\s)@(\d{1,2})(?=\s|$)", RegexOptions.Compiled);
    private static readonly Regex FreeTarget = new(@"(?:^|\s)@free(?=\s|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public const char LoosePrefix = '*';

    private static readonly Regex LeadingTarget = new(@"^\s*@(?:\d{1,2}|free)\s+", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The search box's text made loose: <c>*</c> before the words (after a leading "@N "). Unchanged when it
    /// already is. The scope prefix is never in the box (it became the chip), so it stays.</summary>
    public static string WithLoose(string raw)
    {
        if (Parse(raw).Loose) return raw;
        var target = LeadingTarget.Match(raw);
        return target.Success ? target.Value + LoosePrefix + raw[target.Length..].TrimStart() : LoosePrefix + raw.TrimStart();
    }

    public static Query Parse(string raw) => Parse(raw, allowFree: true);

    public static Query Parse(string raw, bool allowFree)
    {
        var m = Target.Match(raw);
        bool free = false;
        if (allowFree && !m.Success && raw.Contains('@'))
        {
            m = FreeTarget.Match(raw);
            free = m.Success;
        }
        var text = m.Success ? (raw[..m.Index] + " " + raw[(m.Index + m.Length)..]).Trim() : raw.Trim();
        bool loose = text.Length > 0 && text[0] == LoosePrefix && !text.StartsWith("*.", StringComparison.Ordinal);
        if (loose) text = text[1..].TrimStart();
        return new Query(text, !free && m.Success ? m.Groups[1].Value : null, loose) { FreeWorkspace = free };
    }
}

/// <summary>How well a query matched, best last. <see cref="Words"/>: every query word starts a word of the text, in the
/// typed order ("tfs base" → "TFS Contoso.Base"). <see cref="AnyOrder"/> (loose queries only): every word is somewhere in
/// the text, in any order.</summary>
internal enum MatchQuality { None, Subsequence, AnyOrder, Substring, Initials, Words, WordStart, Strong, Exact }

/// <summary>A lower-case query split into words once per keystroke, so matching each candidate allocates nothing.</summary>
internal sealed class SearchTerms
{
    public static readonly SearchTerms Empty = new("");

    public SearchTerms(string phrase, bool loose = false)
    {
        Phrase = phrase;
        Words = phrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Loose = loose;
        foreach (var word in Words) Letters += word.Length;
    }

    /// <summary>The whole text, spaces included.</summary>
    public string Phrase { get; }
    public string[] Words { get; }
    public bool Loose { get; }
    public int Letters { get; }
    public bool MultiWord => Words.Length > 1;

    /// <summary>The same words for another phrase (a URL query without its scheme); this one when it's the same text.</summary>
    public SearchTerms With(string phrase) => phrase == Phrase ? this : new SearchTerms(phrase, Loose);

    /// <summary>Room for any match's positions.</summary>
    internal int PositionCapacity => Math.Max(Phrase.Length, Letters);
}

internal readonly record struct TextMatch(MatchQuality Quality, double Score) : IComparable<TextMatch>
{
    public bool Found => Quality != MatchQuality.None;

    public int CompareTo(TextMatch other) => Quality == other.Quality
        ? Score.CompareTo(other.Score)
        : Quality.CompareTo(other.Quality);
}

internal static class Fuzzy
{
    /// <summary>Matches text against a nonempty, lower-case query (split into words here; the search splits it once per
    /// keystroke with <see cref="SearchTerms"/>).</summary>
    public static TextMatch Match(string query, string text, Span<int> positions = default) =>
        Match(new SearchTerms(query), text, positions, out _);

    /// <param name="subsequence">False leaves out the letter-by-letter tier (where it would be hidden anyway: it's the
    /// slowest on long text such as URLs).</param>
    public static TextMatch Match(SearchTerms terms, string text, bool subsequence = true) =>
        Match(terms, text, default, out _, subsequence);

    /// <summary>
    /// The tiers, best first: the whole query at the start (Exact, Strong), at a word start (Strong for a whole word,
    /// WordStart), then each word at a word start in the typed order (Words), the initials, the query inside a word
    /// (Substring), for a loose query each word anywhere in any order (AnyOrder), and last the letters in order
    /// (Subsequence; for a loose query word by word). Case-insensitive without copying the text. <paramref name="written"/>
    /// is how many <paramref name="positions"/> were filled (they may be out of order for the loose tiers).
    /// </summary>
    public static TextMatch Match(SearchTerms terms, string text, Span<int> positions, out int written, bool subsequence = true)
    {
        written = 0;
        var query = terms.Phrase;
        if (terms.Words.Length == 0) return default;
        var t = text.AsSpan();

        int idx = query.Length <= t.Length ? t.IndexOf(query, StringComparison.OrdinalIgnoreCase) : -1;
        if (idx == 0)
        {
            written = Record(positions, 0, 0, query.Length);
            return new(query.Length == t.Length ? MatchQuality.Exact : MatchQuality.Strong,
                1000 - Math.Min(t.Length - query.Length, 100));
        }
        for (int at = idx; at > 0; at = NextIndex(t, query, at))
        {
            if (!IsWordStart(t, at)) continue;
            int end = at + query.Length;
            bool wordEnd = end == t.Length || !char.IsLetterOrDigit(t[end]);
            written = Record(positions, 0, at, query.Length);
            return new(wordEnd ? MatchQuality.Strong : MatchQuality.WordStart, (wordEnd ? 950 : 850) - Math.Min(at, 50));
        }

        if (terms.MultiWord && WordsInOrder(terms, t, positions, ref written, out double inOrder))
            return new(MatchQuality.Words, inOrder);
        written = 0;
        if (!terms.MultiWord && MatchesInitials(query, t, positions))
        {
            written = query.Length;
            return new(MatchQuality.Initials, 780);
        }
        if (idx > 0)
        {
            written = Record(positions, 0, idx, query.Length);
            return new(MatchQuality.Substring, 600 - Math.Min(idx, 100));
        }
        if (terms.Loose && terms.MultiWord && WordsAnyOrder(terms, t, positions, ref written, out double anyOrder))
            return new(MatchQuality.AnyOrder, anyOrder);
        written = 0;

        if (!subsequence) return default;
        if (Subsequence(query, t, positions, 0, out double score))
        {
            written = query.Length;
            return new(MatchQuality.Subsequence, score);
        }
        if (!terms.Loose || !terms.MultiWord) return default;
        // Loose: each word letter by letter on its own, in any order.
        double total = 0;
        foreach (var word in terms.Words)
        {
            if (!Subsequence(word, t, positions, written, out double one)) { written = 0; return default; }
            written += word.Length;
            total += one;
        }
        return new(MatchQuality.Subsequence, Math.Max(total / terms.Words.Length - 20, 1));
    }

    /// <summary>A loose query's words split between a result's title and its subtitle ("contoso _git": the name and the
    /// URL): each word in one of them, at least one in each. An <see cref="MatchQuality.AnyOrder"/> match, scored below
    /// one in the title alone. Nothing for other queries.</summary>
    public static TextMatch MatchAcross(SearchTerms terms, string title, string subtitle)
    {
        if (!terms.Loose || !terms.MultiWord || subtitle.Length == 0) return default;
        int inTitle = 0, starts = 0;
        foreach (var word in terms.Words)
        {
            int at = FindWordStart(title, word, 0);
            if (at >= 0) { inTitle++; starts++; continue; }
            if (title.Contains(word, StringComparison.OrdinalIgnoreCase)) { inTitle++; continue; }
            if (FindWordStart(subtitle, word, 0) >= 0) starts++;
            else if (!subtitle.Contains(word, StringComparison.OrdinalIgnoreCase)) return default;
        }
        if (inTitle == 0 || inTitle == terms.Words.Length) return default;
        return new(MatchQuality.AnyOrder, 420 + 10 * starts + 10 * inTitle - Math.Min(title.Length / 4, 30));
    }

    public static int[]? FindPositions(string query, string text) => FindPositions(new SearchTerms(query), text);

    /// <summary>The matched characters, ascending; null without a match.</summary>
    public static int[]? FindPositions(SearchTerms terms, string text)
    {
        int capacity = terms.PositionCapacity;
        if (capacity == 0) return null;
        Span<int> positions = capacity <= 128 ? stackalloc int[capacity] : new int[capacity];
        if (!Match(terms, text, positions, out int written).Found || written == 0) return null;
        return Sorted(positions[..written]);
    }

    /// <summary>Where each word of the query is in <paramref name="text"/> (a word start if it has one), ascending; null when
    /// none is. For a loose match spread over a title and a subtitle, which highlights each part.</summary>
    public static int[]? WordPositions(SearchTerms terms, string text)
    {
        int capacity = terms.Letters;
        if (capacity == 0) return null;
        Span<int> positions = capacity <= 128 ? stackalloc int[capacity] : new int[capacity];
        int written = 0;
        foreach (var word in terms.Words)
        {
            int at = FindWordStart(text, word, 0);
            if (at < 0) at = text.AsSpan().IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at >= 0) written = Record(positions, written, at, word.Length);
        }
        return written == 0 ? null : Sorted(positions[..written]);
    }

    private static int[] Sorted(Span<int> positions)
    {
        positions.Sort();
        int unique = 0;
        for (int i = 0; i < positions.Length; i++)
            if (unique == 0 || positions[i] != positions[unique - 1]) positions[unique++] = positions[i];
        return positions[..unique].ToArray();
    }

    /// <summary>A word starts at <paramref name="i"/>: the text's start, after a separator, a camelCase capital, or the
    /// capital that starts a word after an acronym (<c>TFS|Base</c>, <c>XML|Parser</c>).</summary>
    internal static bool IsWordStart(ReadOnlySpan<char> t, int i) =>
        i == 0 || !char.IsLetterOrDigit(t[i - 1])
        || (char.IsUpper(t[i]) && (char.IsLower(t[i - 1]) || (char.IsUpper(t[i - 1]) && i + 1 < t.Length && char.IsLower(t[i + 1]))));

    private static int NextIndex(ReadOnlySpan<char> t, string query, int after)
    {
        int from = after + 1;
        if (from > t.Length - query.Length) return -1;
        int at = t[from..].IndexOf(query, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? -1 : from + at;
    }

    /// <summary>The first place at or after <paramref name="from"/> where <paramref name="word"/> starts a word, or -1.</summary>
    private static int FindWordStart(ReadOnlySpan<char> t, string word, int from)
    {
        while (from <= t.Length - word.Length)
        {
            int at = t[from..].IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return -1;
            at += from;
            if (IsWordStart(t, at)) return at;
            from = at + 1;
        }
        return -1;
    }

    /// <summary>Each word at a word start, in order, not overlapping (the earliest place for each, which finds an order
    /// whenever there is one). Whole words, words right next to each other and an early first word score higher.</summary>
    private static bool WordsInOrder(SearchTerms terms, ReadOnlySpan<char> t, Span<int> positions, ref int written, out double score)
    {
        score = 0;
        written = 0;
        int cursor = 0, first = -1, gaps = 0, whole = 0;
        bool adjacent = true;
        foreach (var word in terms.Words)
        {
            int at = FindWordStart(t, word, cursor);
            if (at < 0) return false;
            if (first < 0) first = at;
            else
            {
                gaps += at - cursor;
                for (int i = cursor; i < at && adjacent; i++) if (char.IsLetterOrDigit(t[i])) adjacent = false;
            }
            int end = at + word.Length;
            if (end == t.Length || !char.IsLetterOrDigit(t[end]) || IsWordStart(t, end)) whole++;
            written = Record(positions, written, at, word.Length);
            cursor = end;
        }
        score = 700 + 10 * whole + (adjacent ? 20 : 0) - Math.Min(first, 30) - Math.Min(gaps, 40)
            - Math.Min(t.Length - terms.Letters, 60) / 2.0;
        return true;
    }

    /// <summary>Each word anywhere, in any order (a word start preferred). Word starts and the typed order score higher.</summary>
    private static bool WordsAnyOrder(SearchTerms terms, ReadOnlySpan<char> t, Span<int> positions, ref int written, out double score)
    {
        score = 0;
        written = 0;
        int starts = 0, previous = -1, first = int.MaxValue;
        bool ordered = true;
        foreach (var word in terms.Words)
        {
            int at = FindWordStart(t, word, 0);
            if (at >= 0) starts++;
            else if ((at = t.IndexOf(word, StringComparison.OrdinalIgnoreCase)) < 0) return false;
            if (at < previous) ordered = false;
            previous = at;
            first = Math.Min(first, at);
            written = Record(positions, written, at, word.Length);
        }
        score = 500 + 15 * starts + (ordered ? 20 : 0) - Math.Min(first, 30) - Math.Min(t.Length - terms.Letters, 60) / 2.0;
        return true;
    }

    /// <summary>Every character of <paramref name="query"/> in order; consecutive runs and word starts score higher.
    /// Positions go from <paramref name="offset"/>.</summary>
    private static bool Subsequence(string query, ReadOnlySpan<char> t, Span<int> positions, int offset, out double score)
    {
        score = 300;
        int ti = 0, run = 0;
        for (int i = 0; i < query.Length; i++)
        {
            char lower = query[i], upper = char.ToUpperInvariant(lower);
            int found = ti >= t.Length ? -1 : t[ti..].IndexOfAny(lower, upper);
            if (found < 0) return false;
            found += ti;
            if (offset + i < positions.Length) positions[offset + i] = found;
            if (found == ti && ti > 0) { run++; score += 8 * run; } else { run = 0; score -= Math.Min(found - ti, 20); }
            if (found == 0 || !char.IsLetterOrDigit(t[found - 1])) score += 15;
            ti = found + 1;
        }
        score = Math.Max(score, 1);
        return true;
    }

    /// <summary>Records <paramref name="start"/>…+<paramref name="length"/> from <paramref name="written"/> on (when there's
    /// room); returns the new count.</summary>
    private static int Record(Span<int> positions, int written, int start, int length)
    {
        for (int i = 0; i < length && written + i < positions.Length; i++) positions[written + i] = start + i;
        return written + length;
    }

    private static bool MatchesInitials(string query, ReadOnlySpan<char> text, Span<int> positions)
    {
        if (query.Length > 64) return false;

        int matched = 0;
        bool previousSeparator = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool separator = !char.IsLetterOrDigit(c);
            bool camel = i > 0 && char.IsUpper(c) && char.IsLower(text[i - 1]);
            if (!separator && (previousSeparator || camel))
            {
                if (char.ToLowerInvariant(c) != query[matched]) return false;
                if (matched < positions.Length) positions[matched] = i;
                if (++matched == query.Length) return true;
            }
            previousSeparator = separator;
        }
        return false;
    }
}
