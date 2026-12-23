using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace GlazeLauncher;

/// <summary>
/// The everyday words for a feature (roadmap S2): what people want done (<paramref name="Verbs"/>), to what
/// (<paramref name="Objects"/>), which way or what kind (<paramref name="Qualifiers"/>: here or another one, plain, by
/// size…) and phrases said whole (<paramref name="Phrases"/>: "always on top", "open with"). Plain words: the matcher
/// normalizes them as it normalizes typed text. <c>#num</c> stands for any number ("3", "three", "third").
/// </summary>
internal sealed record FeatureIntent(string[] Verbs, string[] Objects, string[] Qualifiers, string[] Phrases);

/// <summary>Where a word the matcher used is in the typed text.</summary>
internal readonly record struct WordSpan(int Start, int Length);

/// <summary>
/// How a feature matched a question, part by part, so the result can say why (roadmap S2): a literal shortcut or the exact
/// title (100), else a verb (30), an object (25), a qualifier (20), a whole phrase (15) and up to 10 for how many of the
/// typed words it knows, plus up to 5 when it fits what's selected, less 40 for the opposite direction.
/// </summary>
internal sealed record FeatureMatch(FeatureDefinition Feature, int Score, int Verb, int Object, int Qualifier, int Phrase,
    int Coverage, int Context, int Penalty, bool Literal, IReadOnlyList<WordSpan> Spans)
{
    /// <summary>Independent signals: a literal or exact title, a verb, an object, a qualifier, a phrase.</summary>
    public int Signals => (Literal ? 1 : 0) + (Verb > 0 ? 1 : 0) + (Object > 0 ? 1 : 0) + (Qualifier > 0 ? 1 : 0) + (Phrase > 0 ? 1 : 0);

    /// <summary>The typed words it matched, in typed order ("send · window · other screen"); a word inside a matched
    /// phrase is said once, with the phrase.</summary>
    public string Because(string text)
    {
        var spans = Spans.Where(s => s.Start + s.Length <= text.Length).Distinct().ToList();
        return string.Join(" · ", spans
            .Where(s => !spans.Any(o => o != s && o.Start <= s.Start && o.Start + o.Length >= s.Start + s.Length))
            .OrderBy(s => s.Start).Select(s => text.Substring(s.Start, s.Length)).Distinct(StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>A question's matches, best first. <see cref="Negated"/>: it says "don't", "not"… ; <see cref="Conflicting"/>:
/// it asks for both directions ("here" and "another"); <see cref="Fuzzy"/>: a misspelt word was read as a known one.</summary>
internal sealed record FeatureMatches(string Text, IReadOnlyList<FeatureMatch> Ranked, bool Negated, bool Conflicting, bool Fuzzy)
{
    public static readonly FeatureMatches None = new("", [], false, false, false);

    public FeatureMatch? Top => Ranked.Count > 0 ? Ranked[0] : null;

    /// <summary>The top score's lead over the next (all of it when there's one match).</summary>
    public int Margin => Ranked.Count == 0 ? 0 : Ranked[0].Score - (Ranked.Count > 1 ? Ranked[1].Score : 0);
}

/// <summary>
/// The matcher's reading of text: Unicode-normalized, lower case, split at punctuation, at most
/// <see cref="MaxChars"/> characters and <see cref="MaxWords"/> words, a few two-word compounds joined ("full screen"),
/// each word reduced to a stem and mapped to a shared meaning (send, transfer, put → move; program → app; screen, display →
/// monitor), numbers to <c>#num</c>. Question filler ("how do I", "the") is marked, not dropped, so phrases still see it.
/// </summary>
internal static class FeatureWords
{
    public const int MaxChars = 256, MaxWords = 24;
    public const string Number = "#num";

    /// <summary>One word: its typed form, its meaning, where it was typed, and whether it's filler.</summary>
    internal readonly record struct Word(string Key, int Start, int Length, bool Filler, bool Negation, bool Fuzzy = false);

    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    {
        "how", "do", "does", "did", "i", "i'm", "im", "can", "could", "would", "will", "should", "to", "the", "a", "an", "my",
        "me", "is", "are", "was", "were", "what", "what's", "whats", "which", "when", "why", "where", "please", "want", "need",
        "let", "it", "its", "it's", "this", "that", "these", "those", "on", "in", "into", "of", "for", "with", "by", "at", "from",
        "up", "all", "just", "some", "something", "already", "so", "and", "or", "be", "there", "out", "way", "make", "you",
        "your", "we", "us", "our", "now", "have", "has", "am",
    };

    private static readonly HashSet<string> Negations = new(StringComparer.Ordinal)
    {
        "not", "don't", "dont", "never", "doesn't", "doesnt", "can't", "cant", "cannot", "won't", "wont", "isn't", "isnt",
        "shouldn't", "didn't", "didnt",
    };

    /// <summary>Two typed words that mean one thing.</summary>
    private static readonly Dictionary<(string, string), string> Compounds = new()
    {
        [("full", "screen")] = "fullscreen",
        [("command", "prompt")] = "cmd",
        [("control", "panel")] = "controlpanel",
        [("cheat", "sheet")] = "cheatsheet",
        [("start", "menu")] = "startmenu",
        [("keyboard", "shortcut")] = "shortcut",
        [("keyboard", "shortcuts")] = "shortcut",
    };

    private static readonly Dictionary<string, string> Irregular = new(StringComparer.Ordinal)
    {
        ["setting"] = "setting", ["settings"] = "setting", ["set"] = "set", ["used"] = "use", ["uses"] = "use",
        ["using"] = "use", ["second"] = "other", ["first"] = "first", ["data"] = "data", ["news"] = "news", ["here"] = Here,
    };

    private static readonly HashSet<string> Numbers = new(StringComparer.Ordinal)
    {
        "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "third", "fourth", "fifth", "sixth",
        "seventh", "eighth", "ninth", "tenth",
    };

    /// <summary>Shared meanings: the first word names it, the rest mean the same.</summary>
    private static readonly string[] Groups =
    [
        "move send transfer relocate put shift",
        "bring fetch pull",
        "app apps application program software editor",
        "exe executable",
        "monitor screen display",
        "folder directory dir",
        "file document doc",
        "shell terminal cmd powershell console pwsh",
        "site website webpage page",
        "web internet online google bing",
        "favorite favourite bookmark",
        "find search locate seek",
        "show see view reveal",
        "open launch start run",
        "close kill quit exit end",
        "setting option preference config configuration configure",
        "key keyboard hotkey shortcut keybinding binding chord",
        "alias nickname abbreviation",
        "size big bigger biggest large larger largest small smaller smallest",
        "date newest latest recent recently modified",
        "memory ram",
        "timer countdown alarm",
        "calc calculate calculator math compute arithmetic",
        "environment env",
        "variable var",
        "other another different next elsewhere",
        "choose pick select",
        "remove delete strip",
        "format style",
        "bar zebar",
        "launcher glazelauncher",
        "browser chrome edge firefox",
        "install installation installer",
        "widget graph card",
        "present presentation",
    ];

    private static readonly Dictionary<string, string> Synonyms = BuildSynonyms();

    /// <summary>Every plain word the shared meanings name (for reading typos).</summary>
    public static IEnumerable<string> PlainWords => Groups.SelectMany(g => g.Split(' '));

    private static Dictionary<string, string> BuildSynonyms()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in Groups)
        {
            var words = group.Split(' ');
            foreach (var word in words) map[Irregular.GetValueOrDefault(word) ?? Stem(word)] = words[0];
        }
        return map;
    }

    /// <summary>Verbs that make "desktop" mean a workspace (a desktop folder otherwise).</summary>
    private static readonly HashSet<string> WorkspaceEvidence =
        [.. new[] { "move", "go", "switch", "open", "change", "focus", "jump", "bring", "other" }.Select(Canonical), Number];

    private static readonly string WorkspaceKey = Canonical("workspace"), DesktopKey = Canonical("desktop");

    /// <summary>"Toward here" ("here", "to me", "onto this"), as the matcher reads it.</summary>
    public const string Here = "here";

    /// <summary>The meaning of one lower-case word.</summary>
    public static string Canonical(string lower)
    {
        if (lower.Length == 0) return lower;
        if (lower.All(char.IsAsciiDigit) || Numbers.Contains(lower)) return Number;
        if (Irregular.TryGetValue(lower, out var irregular)) return Synonyms.GetValueOrDefault(irregular, irregular);
        var stem = Stem(lower);
        return Synonyms.GetValueOrDefault(stem, stem);
    }

    /// <summary>A light English stem: plural, then -ing / -ed / -ly, then a final e ("moves", "moving", "moved" → "mov").
    /// The same on both sides is all that matters.</summary>
    internal static string Stem(string word)
    {
        if (word.Length <= 3 || !word.All(char.IsLetter)) return word;
        var s = word;
        if (s.EndsWith("ies", StringComparison.Ordinal) && s.Length > 4) s = s[..^3] + "y";
        else if (s.EndsWith("es", StringComparison.Ordinal) && s.Length >= 5 && (s[^3] is 's' or 'x' or 'z' || s.EndsWith("ches", StringComparison.Ordinal) || s.EndsWith("shes", StringComparison.Ordinal))) s = s[..^2];
        else if (s[^1] == 's' && s.Length >= 4 && !s.EndsWith("ss", StringComparison.Ordinal) && !s.EndsWith("us", StringComparison.Ordinal) && !s.EndsWith("is", StringComparison.Ordinal)) s = s[..^1];

        if (s.EndsWith("ied", StringComparison.Ordinal) && s.Length > 4) s = s[..^3] + "y";
        else if (s.EndsWith("ing", StringComparison.Ordinal) && s.Length >= 6) s = Undouble(s[..^3]);
        else if (s.EndsWith("ed", StringComparison.Ordinal) && s.Length >= 5) s = Undouble(s[..^2]);
        else if (s.EndsWith("ly", StringComparison.Ordinal) && s.Length >= 6) s = s[..^2];

        if (s.Length >= 4 && s[^1] == 'e') s = s[..^1];
        return s;

        static string Undouble(string t) =>
            t.Length >= 3 && t[^1] == t[^2] && t[^1] is not ('l' or 's' or 'z') && !"aeiou".Contains(t[^1]) ? t[..^1] : t;
    }

    private static bool IsWordChar(string s, int i) =>
        char.IsLetterOrDigit(s[i]) || s[i] == '\'' && i > 0 && i + 1 < s.Length && char.IsLetter(s[i - 1]) && char.IsLetter(s[i + 1]);

    /// <summary>The words of <paramref name="text"/> with their meanings.</summary>
    public static List<Word> Read(string text)
    {
        var s = Clean(text);
        var raw = new List<(string Lower, int Start, int Length)>();
        int i = 0;
        while (i < s.Length && raw.Count < MaxWords)
        {
            if (!IsWordChar(s, i)) { i++; continue; }
            int start = i;
            while (i < s.Length && IsWordChar(s, i)) i++;
            raw.Add((s[start..i].ToLowerInvariant(), start, i - start));
        }

        var words = new List<Word>(raw.Count);
        for (int k = 0; k < raw.Count; k++)
        {
            var (lower, start, length) = raw[k];
            if (k + 1 < raw.Count && Compounds.TryGetValue((lower, raw[k + 1].Lower), out var joined))
            {
                var next = raw[k + 1];
                words.Add(new Word(Canonical(joined), start, next.Start + next.Length - start, false, false));
                k++;
                continue;
            }
            string? previous = k > 0 ? raw[k - 1].Lower : null;
            if (lower == "where" && k + 2 < raw.Count && raw[k + 1].Lower == "i" && raw[k + 2].Lower == "am")
            {
                var end = raw[k + 2];
                words.Add(new Word(Here, start, end.Start + end.Length - start, false, false));
                k += 2;
                continue;
            }
            // "to me", "onto this": toward here.
            if ((lower == "me" && previous == "to") || (lower == "this" && previous == "onto"))
            {
                words.Add(new Word(Here, start, length, false, false));
                continue;
            }
            bool negation = Negations.Contains(lower);
            words.Add(new Word(negation ? lower : Canonical(lower), start, length, Fillers.Contains(lower), negation));
        }
        // "desktop" is a workspace only when the question is about moving or going somewhere.
        if (words.Any(w => w.Key == DesktopKey) && words.Any(w => WorkspaceEvidence.Contains(w.Key)))
            for (int k = 0; k < words.Count; k++)
                if (words[k].Key == DesktopKey) words[k] = words[k] with { Key = WorkspaceKey };
        return words;
    }

    /// <summary>The text as the matcher reads it: capped, Unicode-normalized, typographic quotes made plain.</summary>
    public static string Clean(string text)
    {
        var s = text.Length > MaxChars ? text[..MaxChars] : text;
        s = s.Normalize(NormalizationForm.FormKC);
        return s.Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u02BC', '\'').Replace('\u201C', '"').Replace('\u201D', '"');
    }

    /// <summary>Damerau distance at most one (one insertion, deletion, substitution or adjacent swap).</summary>
    public static bool OneEdit(string a, string b)
    {
        if (a == b) return true;
        int la = a.Length, lb = b.Length;
        if (Math.Abs(la - lb) > 1) return false;
        int i = 0;
        while (i < la && i < lb && a[i] == b[i]) i++;
        if (la == lb)
        {
            if (a.AsSpan(i + 1).SequenceEqual(b.AsSpan(i + 1))) return true;
            return i + 1 < la && a[i] == b[i + 1] && a[i + 1] == b[i] && a.AsSpan(i + 2).SequenceEqual(b.AsSpan(i + 2));
        }
        return la > lb ? a.AsSpan(i + 1).SequenceEqual(b.AsSpan(i)) : a.AsSpan(i).SequenceEqual(b.AsSpan(i + 1));
    }
}

/// <summary>
/// Matches everyday questions to catalog features (roadmap S2), offline and pure: it returns features in order with the
/// parts of their score and the words that matched, and never runs or prepares anything. Built once per catalog (the
/// per-feature parts are kept per feature, so a plugin connecting adds only its own).
/// </summary>
internal sealed class FeatureMatcher
{
    public const int Exact = 100, LiteralPart = 90, VerbPoints = 30, ObjectPoints = 25, QualifierPoints = 20, PhrasePoints = 15,
        CoveragePoints = 10, ContextPoints = 5, Contradiction = 40;

    /// <summary>Typos are read for words of at least this many letters.</summary>
    public const int TypoMinLetters = 5;

    private static readonly ConditionalWeakTable<IReadOnlyList<FeatureDefinition>, FeatureMatcher> ByCatalog = new();
    private static readonly ConditionalWeakTable<FeatureDefinition, Compiled> ByFeature = new();
    private static readonly Regex Digits = new(@"\d+", RegexOptions.Compiled);
    private static readonly Regex Extension = new(@"\*\.[a-z0-9]+", RegexOptions.Compiled);

    /// <summary>Where a window goes: a workspace or a monitor, two different things. A question naming one costs a feature
    /// that only knows the other as much as the opposite direction does.</summary>
    private static readonly string[] Places = [FeatureWords.Canonical("workspace"), FeatureWords.Canonical("monitor")];

    private sealed class Compiled
    {
        public required HashSet<string> Verbs, Objects, Qualifiers, Vocabulary, TitleWords, Destinations;
        public required List<string[]> Phrases;
        public required string TitleKey;
        public required HashSet<string> Literals, LiteralParts;
    }

    private readonly IReadOnlyList<FeatureDefinition> _features;
    private readonly Compiled[] _compiled;
    private readonly HashSet<string> _known;
    private readonly string[] _typoWords;
    private readonly Dictionary<string, string?> _typoCache = new(StringComparer.Ordinal);

    private FeatureMatcher(IReadOnlyList<FeatureDefinition> features)
    {
        _features = features;
        _compiled = [.. features.Select(f => ByFeature.GetValue(f, Compile))];
        _known = _compiled.SelectMany(c => c.Vocabulary).ToHashSet(StringComparer.Ordinal);
        // The words a typo is read against: every plain word the catalog and the shared meanings use, whose meaning is known.
        _typoWords = [.. FeatureWords.PlainWords.Concat(features.SelectMany(f => (f.Intent is { } i ? i.Verbs.Concat(i.Objects)
                .Concat(i.Qualifiers).Concat(i.Phrases.SelectMany(p => p.Split(' '))) : []).Concat(f.Terms).Concat(f.Title.Split(' '))))
            .Select(w => w.ToLowerInvariant()).Where(w => w.Length >= TypoMinLetters - 1 && w.All(char.IsLetter)
                && _known.Contains(FeatureWords.Canonical(w)))
            .Distinct(StringComparer.Ordinal).OrderBy(w => w, StringComparer.Ordinal)];
    }

    /// <summary>The matcher for this catalog (made once per catalog list).</summary>
    public static FeatureMatcher For(IReadOnlyList<FeatureDefinition> features) => ByCatalog.GetValue(features, f => new FeatureMatcher(f));

    private static string LiteralKey(string text) => Extension.Replace(Digits.Replace(text.Trim().ToLowerInvariant(), "3"), "*.x");

    private static Compiled Compile(FeatureDefinition feature)
    {
        static HashSet<string> Keys(IEnumerable<string> words) =>
            words.Where(w => w.Length > 0).Select(w => w.StartsWith('#') ? w : FeatureWords.Canonical(w.ToLowerInvariant())).ToHashSet(StringComparer.Ordinal);
        static IEnumerable<string> Meaningful(string text) => FeatureWords.Read(text).Where(w => !w.Filler && !w.Negation).Select(w => w.Key);

        var intent = feature.Intent ?? new FeatureIntent(["find", "open"], [.. Meaningful(feature.Title)], [], []);
        var verbs = Keys(intent.Verbs);
        var objects = Keys(intent.Objects);
        var qualifiers = Keys(intent.Qualifiers);
        var phrases = intent.Phrases.Select(p => FeatureWords.Read(p).Select(w => w.Key).ToArray()).Where(p => p.Length > 0).ToList();
        var titleWords = Meaningful(feature.Title).ToHashSet(StringComparer.Ordinal);
        var vocabulary = new HashSet<string>(verbs, StringComparer.Ordinal);
        vocabulary.UnionWith(objects);
        vocabulary.UnionWith(qualifiers);
        vocabulary.UnionWith(phrases.SelectMany(p => p));
        vocabulary.UnionWith(titleWords);
        vocabulary.UnionWith(Meaningful(feature.Summary));
        foreach (var term in feature.Terms) vocabulary.UnionWith(Meaningful(term));

        // Literal syntax: each example, its part before " then " or " › ", and the key it's on.
        var literals = new HashSet<string>(StringComparer.Ordinal);
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var example in feature.Examples)
        {
            if (!example.Any(c => !char.IsLetter(c) && c != ' ')) continue;
            literals.Add(LiteralKey(example));
            // "?*.zip" is also "*.zip" (the scope prefix is typed or chosen as a chip).
            if (example.Length > 2 && Scopes.ForPrefix(example[0]) is not null) parts.Add(LiteralKey(example[1..]));
            foreach (var separator in new[] { " then ", " › ", " on " })
                if (example.IndexOf(separator, StringComparison.Ordinal) is > 0 and var at) parts.Add(LiteralKey(example[..at]));
        }
        if (feature.Keys is { } keys)
            foreach (var combo in keys.Split("   ", StringSplitOptions.RemoveEmptyEntries)) literals.Add(LiteralKey(combo));
        parts.ExceptWith(literals);

        return new Compiled
        {
            Verbs = verbs, Objects = objects, Qualifiers = qualifiers, Vocabulary = vocabulary, TitleWords = titleWords,
            Destinations = [.. Places.Where(p => objects.Contains(p) || qualifiers.Contains(p))],
            Phrases = phrases, TitleKey = string.Join(' ', Meaningful(feature.Title)), Literals = literals, LiteralParts = parts,
        };
    }

    /// <summary>The features <paramref name="text"/> may mean, best first, with the parts of each score. <paramref
    /// name="selected"/>: what's selected (a small lift for its features). <paramref name="typos"/>: read a misspelt word
    /// of five or more letters as the one known word it's one edit away from (at half the points).</summary>
    public FeatureMatches Match(string text, ResultKind? selected = null, bool typos = false)
    {
        var display = FeatureWords.Clean(text);
        if (display.Trim().Length == 0) return FeatureMatches.None with { Text = text };
        var words = FeatureWords.Read(display);
        bool fuzzy = false;
        if (typos)
            for (int i = 0; i < words.Count; i++)
            {
                var w = words[i];
                if (w.Filler || w.Negation || w.Key == FeatureWords.Number || w.Length < TypoMinLetters || _known.Contains(w.Key)) continue;
                if (Correct(display.Substring(w.Start, w.Length).ToLowerInvariant()) is { } known)
                {
                    words[i] = w with { Key = known, Fuzzy = true };
                    fuzzy = true;
                }
            }
        var keys = words.Select(w => w.Key).ToArray();
        bool negated = words.Any(w => w.Negation);
        bool here = keys.Contains(FeatureWords.Here), other = keys.Contains("other");
        // The one place the question names (a workspace or a monitor), or null for none or both.
        var named = Places.Where(keys.Contains).ToList();
        string? place = named.Count == 1 ? named[0] : null;
        var meaningful = words.Where(w => !w.Filler && !w.Negation).ToList();
        int distinct = meaningful.Select(w => w.Key).Distinct(StringComparer.Ordinal).Count();
        var literal = LiteralKey(display);
        var title = string.Join(' ', meaningful.Select(w => w.Key));

        var found = new List<(FeatureMatch Match, int TitleHits, int Order)>();
        for (int f = 0; f < _features.Count; f++)
        {
            var c = _compiled[f];
            var feature = _features[f];
            if (c.Literals.Contains(literal) || c.LiteralParts.Contains(literal))
            {
                int score = c.LiteralParts.Contains(literal) && !c.Literals.Contains(literal) ? LiteralPart : Exact;
                found.Add((new FeatureMatch(feature, score, 0, 0, 0, 0, 0, 0, 0, true, [new WordSpan(0, display.Length)]), int.MaxValue, f));
                continue;
            }
            int verb = 0, obj = 0, qualifier = 0;
            var spans = new List<WordSpan>();
            foreach (var w in meaningful)
            {
                int weight(int points) => w.Fuzzy ? points / 2 : points;
                if (verb == 0 && c.Verbs.Contains(w.Key)) verb = weight(VerbPoints);
                else if (obj == 0 && (c.Objects.Contains(w.Key) || w.Key == "browser" && c.Objects.Contains("app"))) obj = weight(ObjectPoints);
                else if (qualifier == 0 && c.Qualifiers.Contains(w.Key)) qualifier = weight(QualifierPoints);
                else if (!c.Vocabulary.Contains(w.Key)) continue;
                spans.Add(new WordSpan(w.Start, w.Length));
            }
            int phrase = 0;
            foreach (var p in c.Phrases)
                if (IndexOf(keys, p) is >= 0 and var at)
                {
                    phrase = PhrasePoints;
                    spans.Add(new WordSpan(words[at].Start, words[at + p.Length - 1].Start + words[at + p.Length - 1].Length - words[at].Start));
                    break;
                }
            int known = meaningful.Select(w => w.Key).Distinct(StringComparer.Ordinal).Count(c.Vocabulary.Contains);
            int coverage = distinct == 0 ? 0 : (int)Math.Round(CoveragePoints * (double)known / distinct, MidpointRounding.AwayFromZero);
            int penalty = (c.Qualifiers.Contains("here") && other && !here) || (c.Qualifiers.Contains("other") && here && !other)
                || (place is not null && c.Destinations.Count > 0 && !c.Destinations.Contains(place)) ? Contradiction : 0;
            int total = verb + obj + qualifier + phrase + coverage - penalty;
            // The exact title (its words, any filler aside) scores full, keeping its parts for the explanation.
            bool exactTitle = title.Length > 0 && title == c.TitleKey;
            if (exactTitle) total = Exact;
            if (total <= 0 || (known == 0 && phrase == 0)) continue;
            int context = exactTitle ? 0 : Fits(feature, selected) ? ContextPoints : 0;
            int titleHits = exactTitle ? int.MaxValue - 1 : meaningful.Select(w => w.Key).Distinct(StringComparer.Ordinal).Count(c.TitleWords.Contains);
            found.Add((new FeatureMatch(feature, total + context, verb, obj, qualifier, phrase, coverage, context, penalty, false, spans), titleHits, f));
        }
        var ranked = found.OrderByDescending(h => h.Match.Score).ThenByDescending(h => h.TitleHits).ThenBy(h => h.Order)
            .Select(h => h.Match).ToList();
        return new FeatureMatches(display, ranked, negated, here && other, fuzzy);
    }

    /// <summary>The meaning of the one known word one edit away from the typed <paramref name="word"/>, or null (none, or
    /// words of different meanings).</summary>
    private string? Correct(string word)
    {
        if (!word.All(char.IsLetter)) return null;
        lock (_typoCache)
        {
            if (_typoCache.TryGetValue(word, out var cached)) return cached;
            string? found = null;
            bool clash = false;
            foreach (var candidate in _typoWords)
            {
                if (!FeatureWords.OneEdit(word, candidate)) continue;
                var meaning = FeatureWords.Canonical(candidate);
                if (found is not null && found != meaning) { clash = true; break; }
                found = meaning;
            }
            if (clash) found = null;
            if (_typoCache.Count > 512) _typoCache.Clear();
            _typoCache[word] = found;
            return found;
        }
    }

    private static int IndexOf(string[] keys, string[] phrase)
    {
        for (int i = 0; i + phrase.Length <= keys.Length; i++)
        {
            int j = 0;
            while (j < phrase.Length && keys[i + j] == phrase[j]) j++;
            if (j == phrase.Length) return i;
        }
        return -1;
    }

    /// <summary>Whether a feature is about what's selected (a window's, an app's, a file's…).</summary>
    private static bool Fits(FeatureDefinition feature, ResultKind? selected) => selected switch
    {
        ResultKind.Window => feature.Category == FeatureCategory.Windows,
        ResultKind.App => feature.Id.StartsWith("app.", StringComparison.Ordinal) || feature.Id == "file.location",
        ResultKind.File or ResultKind.Path or ResultKind.Shortcut => feature.Category == FeatureCategory.Files,
        ResultKind.Tab or ResultKind.ExplorerTab or ResultKind.Favorite => feature.Category == FeatureCategory.Browser,
        ResultKind.Clipboard => feature.Category == FeatureCategory.Clipboard,
        ResultKind.RecentSearch => feature.Id == "search.recent",
        _ => false,
    };
}
