using System.Text;
using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>
/// Clipboard history as results, in its own scope (<c>"</c>, the "Clipboard" chip; a "Clipboard" section in All only when
/// <c>search.sectionSizes.clipboard</c> is above 0, never on the home screen). Text matches anywhere in the entry; loose
/// subsequence matches don't count, since long text matches almost anything. An empty <c>"</c> lists everything, newest first.
/// Enter pastes into the window that was in front, Shift+Enter only copies, Ctrl+Delete forgets the entry.
/// </summary>
internal sealed class ClipboardSearchProvider(ClipboardHistory history, ClipboardPaster paster, Func<IntPtr> previousWindow,
    Func<DateTime>? now = null) : ISearchProvider
{
    public const string Source = "Clipboard";
    internal const string PasteGlyph = "\uE77F", CopyGlyph = "\uE8C8", DeleteGlyph = "\uE74D", ClearGlyph = "\uE894";
    /// <summary>The one-line title shows at most this much of the text.</summary>
    private const int PreviewLength = 240;
    private const int SnippetLead = 30;

    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Clipboard;
    public string SettingKey => ProviderSwitches.ClipboardKey;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null || context.IsHome && !context.ListAll) yield break;
        var entries = history.Entries;
        var now = _now();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (context.IsHome)
            {
                // Newest first (the engine orders a scope's listing by HomeRank for results with a HomeSection).
                yield return new ProviderResult(Item(entry, OneLine(entry.Text, 0), now), default,
                    HomeSection: Source, HomeRank: entries.Count - i);
                continue;
            }
            if (Match(context.Terms, entry.Text) is not { } hit) continue;
            // Newer entries win a tie of the same kind of match.
            var match = hit.Match with { Score = hit.Match.Score + Math.Max(0, 40 - i) };
            yield return new ProviderResult(Item(entry, hit.Title, now), match);
        }
    }

    /// <summary>How <paramref name="query"/> (lower case) matches an entry, and the title to show: the start of the text,
    /// or, when the match is further in, the text from a little before it ("…" first).</summary>
    internal static (TextMatch Match, string Title)? Match(string query, string text) => Match(new SearchTerms(query), text);

    /// <summary>As above for a split query: the phrase anywhere, else (several words) each word anywhere after the one
    /// before it, or with a loose query (<c>*</c>) in any order. Never letter by letter: long text matches almost anything.</summary>
    internal static (TextMatch Match, string Title)? Match(SearchTerms terms, string text)
    {
        var title = OneLine(text, 0);
        var match = Fuzzy.Match(terms, title);
        if (match.Found && match.Quality != MatchQuality.Subsequence) return (match, title);
        int index = text.IndexOf(terms.Phrase, StringComparison.OrdinalIgnoreCase);
        if (index >= 0) return (new TextMatch(MatchQuality.Substring, 600 - Math.Min(index, 100)), Snippet(text, index));
        if (!terms.MultiWord) return null;

        int cursor = 0, first = -1;
        bool inOrder = true;
        foreach (var word in terms.Words)
        {
            int at = text.IndexOf(word, cursor, StringComparison.OrdinalIgnoreCase);
            if (at < 0) { inOrder = false; break; }
            if (first < 0) first = at;
            cursor = at + word.Length;
        }
        if (inOrder) return (new TextMatch(MatchQuality.Substring, 500 - Math.Min(first, 100)), Snippet(text, first));
        if (!terms.Loose) return null;
        first = int.MaxValue;
        foreach (var word in terms.Words)
        {
            int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            first = Math.Min(first, at);
        }
        return (new TextMatch(MatchQuality.AnyOrder, 500 - Math.Min(first, 100)), Snippet(text, first));
    }

    private static string Snippet(string text, int index) => OneLine(text, Math.Max(0, index - SnippetLead));

    /// <summary>The text from <paramref name="start"/> on one line: line breaks as ⏎, tabs and runs of spaces as one space,
    /// at most <see cref="PreviewLength"/> characters.</summary>
    internal static string OneLine(string text, int start)
    {
        var builder = new StringBuilder(PreviewLength + 2);
        if (start > 0) builder.Append('…');
        bool space = false;
        int end = text.AsSpan().TrimEnd().Length;
        for (int i = start; i < end && builder.Length < PreviewLength; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < end && text[i + 1] == '\n') i++;
                if (builder.Length > 0 && builder[^1] == ' ') builder.Length--;
                builder.Append(builder.Length == 0 ? "⏎ " : " ⏎ ");
                space = true;
                continue;
            }
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (!space && builder.Length > 0) builder.Append(' ');
                space = true;
                continue;
            }
            builder.Append(c);
            space = false;
        }
        return builder.ToString().Trim();
    }

    /// <summary>"Clipboard · 12 lines · 3.4 KB · 5 min ago · Notepad": lines and size only for long or multi-line text.</summary>
    internal static string Describe(ClipboardEntry entry, DateTime now)
    {
        var parts = new List<string>(5) { Source };
        int lines = entry.Text.AsSpan().TrimEnd("\r\n").Count('\n') + 1;
        if (lines > 1) parts.Add($"{lines} lines");
        if (lines > 1 || entry.Text.Length > 100)
            parts.Add(WindowsActionSearchProvider.FormatSize(Encoding.UTF8.GetByteCount(entry.Text)));
        parts.Add(Age(now - entry.Copied));
        if (entry.Source is { Length: > 0 } source) parts.Add(source);
        return string.Join(" · ", parts);
    }

    internal static string Age(TimeSpan age)
    {
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} h ago";
        int days = (int)age.TotalDays;
        return days == 1 ? "yesterday" : $"{days} days ago";
    }

    private ResultItem Item(ClipboardEntry entry, string title, DateTime now) => new()
    {
        Id = "clip:" + entry.Id,
        Title = title.Length > 0 ? title : "(blank)",
        Subtitle = Describe(entry, now),
        Glyph = PasteGlyph,
        // Never recorded (every action is NoUsage): usage.json never sees clipboard text or IDs.
        UsageKey = "clip:" + entry.Id,
        Actions = _ => ActionsFor(entry),
    };

    internal IReadOnlyList<ResultAction> ActionsFor(ClipboardEntry entry)
    {
        var copy = new ResultAction("Copy only", CopyGlyph, () => { paster.Copy(entry.Text); return Task.CompletedTask; },
            Hint: "Shift+↵", Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus);
        return
        [
            new ResultAction("Paste", PasteGlyph, () => paster.PasteAsync(entry.Text, previousWindow()),
                Shifted: copy, Flags: ActionFlags.NoUsage | ActionFlags.RestoreFocus, Glance: "Paste"),
            copy,
            new ResultAction("Delete entry", DeleteGlyph, () => { history.Delete(entry.Id); return Task.CompletedTask; },
                Shortcut: new KeyChord(Key.Delete, ModifierKeys.Control), Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen),
            ClipboardCommandProvider.ClearAction(history, recordUsage: false),
        ];
    }
}

/// <summary>"Clear clipboard history" as a command (<c>&gt;</c> and All's Commands section), on the clipboard switch.
/// A second Enter clears it, in memory and on disk.</summary>
internal sealed class ClipboardCommandProvider(ClipboardHistory history, AliasBook aliases) : ISearchProvider
{
    public const string UsageKey = "cmd:clipboard:clear";
    public const string Title = "Clear clipboard history";
    private const string ConfirmTitle = "Press Enter again to clear the clipboard history";
    private static readonly string[] Keywords = ["clipboard", "forget clipboard", "delete clipboard history"];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.ClipboardKey;

    /// <summary>The command's title by its usage key (an alias's target), or null.</summary>
    public static string? Describe(string usageKey) => usageKey == UsageKey ? Title : null;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        var match = context.WithAlias(UsageKey, context.Match(Title), out var alias);
        string? keyword = null;
        if (!context.IsHome && alias is null)
        {
            foreach (var word in Keywords)
            {
                var hit = context.Match(word);
                hit = hit with { Score = hit.Score - 30 };
                if (hit.CompareTo(match) > 0) { match = hit; keyword = word; }
            }
        }
        if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(UsageKey) : !match.Found) yield break;
        if (!context.IsHome && context.Hides(match)) yield break;

        int count = history.Entries.Count;
        var source = ClipboardSearchProvider.Source;
        yield return new ProviderResult(new ResultItem
        {
            Id = UsageKey,
            Title = Title,
            Subtitle = keyword is not null ? $"{source} · {keyword}"
                : $"{source} · {(count == 0 ? "empty" : count == 1 ? "1 entry" : $"{count} entries")}",
            SubtitleMatchStart = keyword is not null ? source.Length + 3 : null,
            Glyph = ClipboardSearchProvider.ClearGlyph,
            UsageKey = UsageKey,
            MatchedAlias = alias,
            Actions = ActionKits.WithAliases(aliases, UsageKey, Title, _ => [ClearAction(history, recordUsage: true)]),
        }, match);
    }

    /// <summary>Clears the history after a second Enter; inert when it's already empty. <paramref name="recordUsage"/>:
    /// false on an entry's Ctrl+K list, whose usage key must never reach usage.json.</summary>
    internal static ResultAction ClearAction(ClipboardHistory history, bool recordUsage) => history.Entries.Count == 0
        ? new ResultAction("The clipboard history is empty", ClipboardSearchProvider.ClearGlyph, null, Flags: ActionFlags.Disabled)
        : new ResultAction(Title, ClipboardSearchProvider.ClearGlyph, () => { history.Clear(); return Task.CompletedTask; },
            Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.RestoreFocus | (recordUsage ? 0 : ActionFlags.NoUsage),
            ConfirmTitle: ConfirmTitle);
}
