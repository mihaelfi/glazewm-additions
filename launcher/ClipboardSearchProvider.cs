using System.Text;
using System.Windows.Input;
using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>
/// Clipboard history as results, in its own scope (<c>"</c>, the "Clipboard" chip; a "Clipboard" section in All only when
/// <c>search.sectionSizes.clipboard</c> is above 0, never on the home screen). Text matches anywhere in the entry; loose
/// subsequence matches don't count, since long text matches almost anything. An image matches "image", its size, the
/// program and the date; copied files match their paths. An empty <c>"</c> lists pinned entries, then the newest.
/// The in-memory entries are matched at once; older ones come from the history's full-text index a moment later.
/// Enter pastes into the window that was in front, Shift+Enter only copies, Ctrl+Delete forgets the entry.
/// An entry can have aliases (<c>clip:&lt;id&gt;</c>): adding one pins it, deleting the entry removes them, and an alias
/// finds the entry in All too.
/// </summary>
internal sealed class ClipboardSearchProvider(ClipboardHistory history, ClipboardPaster paster, Func<IntPtr> previousWindow,
    Func<DateTime>? now = null) : ISearchProvider, IAliasTargets
{
    public const string Source = "Clipboard";
    public const string PinnedBadge = "Pinned";
    /// <summary>Text kept with its formatting (HTML or RTF).</summary>
    public const string RichBadge = "Rich";
    internal const string PasteGlyph = "\uE77F", CopyGlyph = "\uE8C8", DeleteGlyph = "\uE74D", ClearGlyph = "\uE894",
        PinGlyph = "\uE718", UnpinGlyph = "\uE77A", ImageGlyph = "\uEB9F", FilesGlyph = "\uE8B7";
    /// <summary>The one-line title shows at most this much of the text.</summary>
    private const int PreviewLength = 240;
    private const int SnippetLead = 30;
    private const int ThumbnailCacheSize = 400;

    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    private readonly Dictionary<long, ImageSource?> _thumbnails = [];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Clipboard;
    public string SettingKey => ProviderSwitches.ClipboardKey;

    /// <summary>For removing an entry's aliases when it's deleted (null in tests that don't need it).</summary>
    internal AliasBook? Aliases { get; init; }

    /// <summary>The text selected in an entry's preview (by entry ID), or null: Copy selection and Paste selection are
    /// offered only while there is some.</summary>
    internal Func<long, string?>? PreviewSelection { get; init; }

    /// <summary>Shows an image entry large (<see cref="ImageViewWindow"/>); null: no View large action.</summary>
    internal Action<ClipboardPreviewTarget>? ViewImage { get; init; }

    internal const string ViewGlyph = "\uE8A3";

    private static string AliasKeyOf(long id) => AliasKinds.Clip + id;

    private static long? IdOf(string key) =>
        key.StartsWith(AliasKinds.Clip, StringComparison.Ordinal) && long.TryParse(key.AsSpan(AliasKinds.Clip.Length), out var id) ? id : null;

    public string? DescribeAlias(string key) =>
        IdOf(key) is { } id && history.Entries.FirstOrDefault(e => e.Id == id) is { } entry ? DefaultTitle(entry) : null;

    /// <summary>The entries the query's aliases found (pinned ones are always in memory).</summary>
    public IEnumerable<ProviderResult> AliasResults(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        var now = _now();
        List<ClipboardEntry>? entries = null;
        foreach (var (target, hit) in context.AliasHits)
        {
            if (IdOf(target) is not { } id) continue;
            entries ??= [.. history.Entries];
            if (entries.FirstOrDefault(e => e.Id == id) is { } entry)
                yield return new ProviderResult(Item(entry, DefaultTitle(entry), now, hit.Alias), hit.Match);
        }
    }

    /// <summary>An alias pins its entry, so the limits never remove it.</summary>
    public void AliasAdded(string key)
    {
        if (IdOf(key) is { } id) history.SetPinned(id, true);
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null || context.IsHome && !context.ListAll) yield break;
        var entries = history.Entries;
        var now = _now();
        if (context.IsHome)
        {
            // Pinned first, then newest first (the engine orders a scope's listing by HomeRank).
            var ordered = entries.Where(e => e.Pinned).Concat(entries.Where(e => !e.Pinned)).ToList();
            for (int i = 0; i < ordered.Count; i++)
                yield return new ProviderResult(Item(ordered[i], DefaultTitle(ordered[i]), now), default,
                    HomeSection: Source, HomeRank: ordered.Count - i);
            yield break;
        }
        var shown = new HashSet<long>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (Match(context.Terms, entry) is not { } hit) continue;
            shown.Add(entry.Id);
            // Newer entries win a tie of the same kind of match.
            var match = hit.Match with { Score = hit.Match.Score + Math.Max(0, 40 - i) };
            match = context.WithAlias(AliasKeyOf(entry.Id), match, out var alias);
            yield return new ProviderResult(Item(entry, hit.Title, now, alias), match);
        }
        var (older, current) = history.Older(context.Terms);
        foreach (var hit in older)
        {
            if (!shown.Add(hit.Entry.Id)) continue;
            // Hits for an earlier query (the new ones are on their way) count only if they still match.
            if (current) yield return new ProviderResult(Item(hit.Entry, hit.Title, now), hit.Match);
            else if (Match(context.Terms, hit.Entry) is { } again) yield return new ProviderResult(Item(hit.Entry, again.Title, now), again.Match);
        }
    }

    /// <summary>How an entry matches, and its title: text as below; an image or a file list by its search text, with its
    /// own title.</summary>
    internal static (TextMatch Match, string Title)? Match(SearchTerms terms, ClipboardEntry entry)
    {
        if (entry.Kind == ClipboardKind.Text) return Match(terms, entry.Text);
        return Match(terms, entry.SearchText) is { } hit ? (hit.Match, DefaultTitle(entry)) : null;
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

    /// <summary>An entry's title without a query: the start of the text, "Image 1920×1080", or the first file's name.</summary>
    internal static string DefaultTitle(ClipboardEntry entry) => entry.Kind switch
    {
        ClipboardKind.Image => $"Image {entry.Width}×{entry.Height}",
        ClipboardKind.Files => entry.Files is { Count: > 0 } files
            ? Path.GetFileName(files[0].TrimEnd('\\')) is { Length: > 0 } name ? files.Count > 1 ? $"{name} + {files.Count - 1} more" : name : files[0]
            : "(no files)",
        _ => OneLine(entry.Text, 0),
    };

    /// <summary>"Clipboard · 12 lines · 3.4 KB · 5 min ago · Notepad" (lines and size only for long or multi-line text);
    /// "Clipboard · PNG · 412 KB · …" for an image; "Clipboard · 3 files · C:\Folder · …" for copied files.</summary>
    internal static string Describe(ClipboardEntry entry, DateTime now)
    {
        var parts = new List<string>(6) { Source };
        switch (entry.Kind)
        {
            case ClipboardKind.Image:
                parts.Add("PNG");
                parts.Add(WindowsActionSearchProvider.FormatSize(entry.Size));
                break;
            case ClipboardKind.Files:
                var files = entry.Files;
                parts.Add(files.Count == 1 ? "file" : $"{files.Count} files");
                if (files.Count > 0 && Path.GetDirectoryName(files[0]) is { Length: > 0 } folder) parts.Add(folder);
                break;
            default:
                int lines = entry.LineCount;
                if (lines > 1) parts.Add($"{lines} lines");
                if (lines > 1 || entry.FullLength > 100) parts.Add(WindowsActionSearchProvider.FormatSize(entry.Size));
                break;
        }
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

    /// <summary>"Pinned", "Rich", both ("Pinned · Rich"), or none.</summary>
    internal static string Badge(ClipboardEntry entry) => (entry.Pinned, entry.IsRich) switch
    {
        (true, true) => PinnedBadge + " · " + RichBadge,
        (true, false) => PinnedBadge,
        (false, true) => RichBadge,
        _ => "",
    };

    private ResultItem Item(ClipboardEntry entry, string title, DateTime now, string? alias = null) => new()
    {
        Id = "clip:" + entry.Id,
        Title = title.Length > 0 ? title : "(blank)",
        Subtitle = Describe(entry, now),
        Badge = Badge(entry),
        Glyph = entry.Kind switch { ClipboardKind.Image => ImageGlyph, ClipboardKind.Files => FilesGlyph, _ => PasteGlyph },
        PreferredIcon = entry.Thumbnail is null ? null : new ResultIcon(() => Thumbnail(entry), show =>
        {
            if (Thumbnail(entry) is { } image) show(image);
        }),
        // Never recorded (every action is NoUsage): usage.json never sees clipboard text or IDs.
        UsageKey = "clip:" + entry.Id,
        AliasKey = AliasKeyOf(entry.Id),
        AliasTitle = DefaultTitle(entry),
        MatchedAlias = alias,
        ContentPreview = PreviewOf(entry),
        Actions = _ => ActionsFor(entry),
    };

    /// <summary>The entry's preview: what the pane shows, and the whole image for the large view.</summary>
    internal ClipboardPreviewTarget PreviewOf(ClipboardEntry entry) =>
        new(entry, () => ClipboardPreview.Build(entry, history, _now()))
        {
            Full = entry.Kind == ClipboardKind.Image ? () => FullImage(entry) : null,
        };

    /// <summary>An image entry at its full size (up to <see cref="ClipboardPreview.MaxFullPixels"/> wide), or null.</summary>
    private System.Windows.Media.ImageSource? FullImage(ClipboardEntry entry) =>
        history.ImagePath(entry) is { } path ? ClipboardImages.LoadFile(path, entry.Width, ClipboardPreview.MaxFullPixels) : null;

    /// <summary>The row's thumbnail, decoded once (a few KB of PNG) and kept for the newest few hundred.</summary>
    private ImageSource? Thumbnail(ClipboardEntry entry)
    {
        lock (_thumbnails)
        {
            if (_thumbnails.TryGetValue(entry.Id, out var known)) return known;
            if (_thumbnails.Count >= ThumbnailCacheSize) _thumbnails.Clear();
            var image = entry.Thumbnail is { } png ? ClipboardImages.Load(png) : null;
            _thumbnails[entry.Id] = image;
            return image;
        }
    }

    /// <summary>Puts the entry on the clipboard: the whole text (read now if only its start is in memory) with its HTML and
    /// RTF unless <paramref name="plain"/>, the image file, or the file list. A missing image file forgets the entry.</summary>
    internal void SetClipboard(IClipboardWriter clipboard, ClipboardEntry entry, bool plain = false)
    {
        switch (entry.Kind)
        {
            case ClipboardKind.Image:
                var path = history.ImagePath(entry);
                if (path is null || !File.Exists(path))
                {
                    Log.Info("clipboard: the image file is gone; forgetting the entry");
                    history.Delete(entry.Id);
                    return;
                }
                clipboard.SetImage(File.ReadAllBytes(path));
                break;
            case ClipboardKind.Files:
                clipboard.SetFiles(entry.Files);
                break;
            default:
                var text = history.FullText(entry);
                if (!plain && history.Formats(entry) is { } formats) clipboard.SetRich(text, formats.Html, formats.Rtf);
                else clipboard.SetText(text);
                break;
        }
    }

    internal IReadOnlyList<ResultAction> ActionsFor(ClipboardEntry entry)
    {
        const ActionFlags Flags = ActionFlags.NoUsage | ActionFlags.RestoreFocus;
        ResultAction Copy(string title, bool plain, string? hint) => new(title, CopyGlyph,
            () => { paster.Copy(c => SetClipboard(c, entry, plain)); return Task.CompletedTask; }, Hint: hint, Flags: Flags,
            Id: plain ? "clipboard.copyPlain" : "clipboard.copy");
        ResultAction Paste(string title, bool plain, ResultAction copy, KeyChord? shortcut, string? glance) => new(title, PasteGlyph,
            () => paster.PasteAsync(c => SetClipboard(c, entry, plain), previousWindow()), Shortcut: shortcut, Shifted: copy,
            Flags: Flags, Glance: glance, Id: plain ? "clipboard.pastePlain" : "clipboard.paste");

        List<ResultAction> pastes;
        if (!entry.IsRich)
        {
            var copy = Copy("Copy only", plain: false, "Shift+↵");
            pastes = [Paste("Paste", plain: false, copy, null, "Paste") with { AlsoShortcut = Chords.PlainPaste }, copy];
        }
        else
        {
            // A rich entry: Enter pastes with the formatting and Ctrl+Shift+Enter as plain text, or the other way round
            // with clipboard.pastePlainByDefault. Copy (Shift) follows the paste it goes with.
            bool plainFirst = history.Options.PastePlainByDefault;
            var copyFirst = Copy(plainFirst ? "Copy as plain text" : "Copy only", plainFirst, "Shift+↵");
            var copyOther = Copy(plainFirst ? "Copy with formatting" : "Copy as plain text", !plainFirst, null);
            // Ctrl+Shift+V pastes as plain text whichever of the two that is.
            var first = Paste(plainFirst ? "Paste as plain text" : "Paste", plainFirst, copyFirst, null, plainFirst ? "Paste plain" : "Paste");
            var other = Paste(plainFirst ? "Paste with formatting" : "Paste as plain text", !plainFirst, copyOther, KeyChord.CtrlShiftEnter, null);
            pastes =
            [
                plainFirst ? first with { AlsoShortcut = Chords.PlainPaste } : first,
                copyFirst,
                plainFirst ? other : other with { AlsoShortcut = Chords.PlainPaste },
                copyOther,
            ];
        }
        List<ResultAction> extras = [];
        if (entry.Kind == ClipboardKind.Image && ViewImage is { } view)
        {
            var target = PreviewOf(entry);
            // Ctrl+↵ (Chords.Alternate, "its second action"): on an image, showing it large. Kept with actions.consistent.
            extras.Add(new ResultAction("View large", ViewGlyph, () => { view(target); return Task.CompletedTask; },
                Shortcut: Chords.Alternate, Hint: "Space", Detail: "zoom with the wheel, + and −; Esc closes",
                Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen, Id: "clipboard.viewImage"));
        }
        else if (entry.Kind != ClipboardKind.Image && PreviewSelection?.Invoke(entry.Id) is { Length: > 0 } part)
        {
            var detail = part.Length == 1 ? "1 character" : $"{part.Length:N0} characters";
            var copyPart = new ResultAction("Copy selection", CopyGlyph, () => { paster.Copy(part); return Task.CompletedTask; },
                Shortcut: Chords.Copy, Detail: detail + " selected in the preview", Flags: Flags, Id: "clipboard.copySelection");
            extras.Add(new ResultAction("Paste selection", PasteGlyph, () => paster.PasteAsync(part, previousWindow()),
                Shifted: copyPart, Detail: detail, Flags: Flags, Glance: "Paste part", Id: "clipboard.pasteSelection"));
            extras.Add(copyPart);
        }
        return
        [
            pastes[0],
            .. extras,
            .. pastes.Skip(1),
            entry.Pinned
                ? new ResultAction("Stop keeping", UnpinGlyph, () => { history.SetPinned(entry.Id, false); return Task.CompletedTask; },
                    Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen, Detail: "the limits may remove it again", Id: "clipboard.unkeep")
                : new ResultAction("Keep", PinGlyph,
                    () => { history.SetPinned(entry.Id, true); return Task.CompletedTask; }, Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen,
                    Detail: "never removed by the limits", Id: "clipboard.keep"),
            new ResultAction("Delete entry", DeleteGlyph, () =>
                {
                    history.Delete(entry.Id);
                    Aliases?.RemoveTarget(AliasKeyOf(entry.Id));
                    return Task.CompletedTask;
                },
                Shortcut: new KeyChord(Key.Delete, ModifierKeys.Control), Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen, Id: "clipboard.delete"),
            .. ClipboardCommandProvider.Commands.Select(c => ClipboardCommandProvider.ClearAction(history, c, recordUsage: false)),
        ];
    }
}

/// <summary>"Clear clipboard history" (all), "…: last hour" and "…: last day" as commands (<c>&gt;</c> and All's
/// Commands section), on the clipboard switch. A second Enter clears; pinned entries stay.</summary>
internal sealed class ClipboardCommandProvider(ClipboardHistory history) : ISearchProvider, IAliasTargets
{
    internal sealed record ClearCommand(string UsageKey, string Title, TimeSpan? Within, string Range);

    public const string UsageKey = "cmd:clipboard:clear";
    public const string Title = "Clear clipboard history";

    internal static readonly ClearCommand[] Commands =
    [
        new("cmd:clipboard:clear-hour", "Clear clipboard history: last hour", TimeSpan.FromHours(1), "from the last hour"),
        new("cmd:clipboard:clear-day", "Clear clipboard history: last day", TimeSpan.FromDays(1), "from the last day"),
        new(UsageKey, Title, null, ""),
    ];

    private static readonly string[] Keywords = ["clipboard", "forget clipboard", "delete clipboard history"];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.ClipboardKey;

    /// <summary>A command's title by its usage key (an alias's target), or null.</summary>
    public string? DescribeAlias(string key) => Commands.FirstOrDefault(c => c.UsageKey == key)?.Title;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        foreach (var command in Commands)
        {
            var match = context.WithAlias(command.UsageKey, context.Match(command.Title), out var alias);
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
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(command.UsageKey) : !match.Found) continue;
            if (!context.IsHome && context.Hides(match)) continue;

            long count = history.Clearable(command.Within);
            var source = ClipboardSearchProvider.Source;
            var key = command.UsageKey;
            var title = command.Title;
            yield return new ProviderResult(new ResultItem
            {
                Id = key,
                Title = title,
                Subtitle = keyword is not null ? $"{source} · {keyword}" : $"{source} · {Count(count, command)}",
                SubtitleMatchStart = keyword is not null ? source.Length + 3 : null,
                Glyph = ClipboardSearchProvider.ClearGlyph,
                UsageKey = key,
                MatchedAlias = alias,
                AliasKey = key,
                Actions = _ => [ClearAction(history, command, recordUsage: true)],
            }, match);
        }
    }

    private static string Count(long count, ClearCommand command)
    {
        var range = command.Range.Length > 0 ? " " + command.Range : "";
        if (count == 0) return command.Within is null ? "empty" : $"nothing{range}";
        var more = command.Within is not null && count >= ClipboardHistory.CacheSize ? "+" : "";
        return count == 1 ? $"1 entry{range}" : $"{count:N0}{more} entries{range}";
    }

    /// <summary>Clears after a second Enter; inert when there's nothing to clear. <paramref name="recordUsage"/>: false on
    /// an entry's Ctrl+K list, whose usage key must never reach usage.json.</summary>
    internal static ResultAction ClearAction(ClipboardHistory history, ClearCommand command, bool recordUsage) =>
        history.Clearable(command.Within) == 0
            ? new ResultAction(command.Within is null ? "The clipboard history is empty" : $"Nothing to clear {command.Range}",
                ClipboardSearchProvider.ClearGlyph, null, Flags: ActionFlags.Disabled)
            : new ResultAction(command.Title, ClipboardSearchProvider.ClearGlyph,
                () => { history.Clear(command.Within); return Task.CompletedTask; },
                Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.RestoreFocus | (recordUsage ? 0 : ActionFlags.NoUsage),
                ConfirmTitle: command.Within is null
                    ? ConfirmText.Again("clear the clipboard history (kept entries stay)")
                    : ConfirmText.Again($"clear the clipboard history {command.Range} (kept entries stay)"));
}
