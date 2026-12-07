using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>A built-in action (GlazeWM command, script, or launcher control).</summary>
internal sealed record LauncherCommand(string Title, string Subtitle, string Glyph, string? WmCommand, string? Internal = null)
{
    public string UsageKey => "cmd:" + Title;
}

/// <summary>What a provider returns; decides its section and which scopes show it.</summary>
internal enum ResultKind { App, Window, Tab, File, Command, Workspace, ExplorerTab, Favorite, Shortcut, Key, Clipboard, Setting, Calculation, Path, Env }

/// <summary>The chip under the search box: everything, or one kind of result.</summary>
internal enum SearchScope { All, Apps, Windows, Tabs, Files, Commands, Keys, Clipboard, Settings, Calculator, Env }

internal static class Scopes
{
    /// <summary>The chips in order, with the prefix that selects each (PowerToys Run's keywords where they fit:
    /// <c>.</c> programs, <c>&lt;</c> Window Walker, <c>?</c> file search, <c>$</c> Windows settings, <c>=</c> calculator; <c>&gt;</c> commands as
    /// in VS Code; <c>^</c> tabs, which PowerToys doesn't have; <c>!</c> the keyboard-shortcut cheat sheet; <c>"</c> clipboard
    /// history, "quoted" text; <c>%</c> environment variables, as Win+R writes them).</summary>
    public static readonly (SearchScope Scope, string Name, char? Prefix, string Placeholder)[] List =
    [
        (SearchScope.All, "All", null, "Apps, windows, files…   * any order   @3 → ws 3"),
        (SearchScope.Apps, "Apps", '.', "Search apps…"),
        (SearchScope.Windows, "Windows", '<', "Search open windows and tabs…"),
        (SearchScope.Tabs, "Tabs", '^', "Search browser and Explorer tabs…"),
        (SearchScope.Files, "Files", '?', "Search files and folders…"),
        (SearchScope.Env, "Env", '%', "Search environment variables and folders…"),
        (SearchScope.Commands, "Commands", '>', "Search commands…"),
        (SearchScope.Settings, "Settings", '$', "Search Windows settings and Control Panel…"),
        (SearchScope.Calculator, "Calculator", '=', "Calculate: 2^10, sqrt(2), 200 + 15%, 0xff in bin, 1.5GB in MB…"),
        (SearchScope.Keys, "Keys", '!', "Search GlazeWM and launcher keys…"),
        (SearchScope.Clipboard, "Clipboard", '"', "Search clipboard history…"),
    ];

    public static SearchScope? ForPrefix(char c) =>
        List.FirstOrDefault(s => s.Prefix == c) is { Prefix: not null } hit ? hit.Scope : null;

    public static string Placeholder(SearchScope scope) => List.First(s => s.Scope == scope).Placeholder;

    /// <summary>What the search box shows when empty: the scope's placeholder, with the loose prefix mentioned in the
    /// built-in scopes where it changes the matching (not Files: the index matches words in any order anyway). All's own
    /// placeholder mentions it already.</summary>
    public static string ShownPlaceholder(ScopeInfo info) =>
        info.Scope is SearchScope.Apps or SearchScope.Windows or SearchScope.Tabs or SearchScope.Commands or SearchScope.Keys
            or SearchScope.Clipboard or SearchScope.Settings ?  $"{info.Placeholder}   {Query.LoosePrefix} any order" : info.Placeholder;

    private static readonly Dictionary<SearchScope, string> LegendNames = new()
    {
        [SearchScope.Apps] = "apps",
        [SearchScope.Windows] = "windows and tabs",
        [SearchScope.Tabs] = "tabs",
        [SearchScope.Files] = "files",
        [SearchScope.Env] = "env",
        [SearchScope.Commands] = "commands",
        [SearchScope.Settings] = "settings",
        [SearchScope.Calculator] = "calculator",
        [SearchScope.Keys] = "keys",
        [SearchScope.Clipboard] = "clipboard",
    };

    /// <summary>The footer of an empty All scope: the prefixes of the scopes that are available (plugin scopes from
    /// <paramref name="extra"/>, by their chip name), and <c>#</c> for the window in front when that's on.</summary>
    public static string HomeFooter(IEnumerable<SearchScope> available, IEnumerable<ScopeInfo>? extra = null, bool frontWindow = false)
    {
        var parts = new List<string> { "Type to search" };
        foreach (var (scope, _, prefix, _) in List)
            if (prefix is { } p && available.Contains(scope)) parts.Add($"{p} {LegendNames[scope]}");
        foreach (var info in extra ?? [])
            if (info.Prefix is { } p && available.Contains(info.Scope)) parts.Add($"{p} {info.Name}");
        if (frontWindow) parts.Add($"{FrontWindowSource.Prefix} this window");
        parts.Add($"{Query.LoosePrefix} loose");
        parts.Add("Ctrl+Tab scope");
        parts.Add("Esc close");
        return string.Join("   ", parts);
    }

    /// <summary>The Windows scope (<c>&lt;</c>) covers everything already open: windows, browser tabs and Explorer tabs. The
    /// Tabs scope (<c>^</c>) covers both kinds of tab and browser favorites; Files (<c>?</c>) files, folders and the
    /// shortcut folders' contents.</summary>
    public static bool Includes(SearchScope scope, ResultKind kind) => scope switch
    {
        SearchScope.All => true,
        SearchScope.Apps => kind == ResultKind.App,
        SearchScope.Windows => kind is ResultKind.Window or ResultKind.Tab or ResultKind.ExplorerTab,
        SearchScope.Tabs => kind is ResultKind.Tab or ResultKind.ExplorerTab or ResultKind.Favorite,
        SearchScope.Files => kind is ResultKind.File or ResultKind.Shortcut or ResultKind.Path,
        SearchScope.Env => kind == ResultKind.Env,
        SearchScope.Commands => kind == ResultKind.Command,
        SearchScope.Keys => kind == ResultKind.Key,
        SearchScope.Clipboard => kind == ResultKind.Clipboard,
        SearchScope.Settings => kind == ResultKind.Setting,
        SearchScope.Calculator => kind == ResultKind.Calculation,
        // A plugin search's scope shows exactly that search (PluginKinds gives both the same number).
        _ => PluginKinds.IsPlugin(scope) && (int)kind == (int)scope,
    };
}

/// <summary>A scope chip: its name, prefix and the search box's placeholder.</summary>
internal sealed record ScopeInfo(SearchScope Scope, string Name, char? Prefix, string Placeholder);

/// <summary>A provider with a scope chip and a section of its own, known only at run time (a plugin search).</summary>
internal interface IScopedProvider : ISearchProvider
{
    ScopeInfo ScopeInfo { get; }
    /// <summary>"plugin id:search id": where its section goes in All (<see cref="SectionOrder.ForPlugin"/>).</summary>
    string Key { get; }
    /// <summary>The section header in All.</summary>
    string SectionTitle { get; }
    /// <summary>Rows in All; 0 keeps it out of All.</summary>
    int SectionSize { get; }
    /// <summary>The latest query had more results than were asked for ("Show more").</summary>
    bool HasMore { get; }
}

/// <summary>
/// Scopes and kinds for plugin searches. <see cref="SearchScope"/> and <see cref="ResultKind"/> are enums for the built-in
/// ones; a plugin search gets one number above <see cref="Base"/>, used as both its scope and its kind, stable for the
/// process's life (by "plugin id:search id").
/// </summary>
internal static class PluginKinds
{
    public const int Base = 1000;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Numbers = new(StringComparer.Ordinal);
    private static int _next = Base;

    public static int For(string key) => Numbers.GetOrAdd(key, _ => Interlocked.Increment(ref _next));
    public static bool IsPlugin(SearchScope scope) => (int)scope > Base;
    public static bool IsPlugin(ResultKind kind) => (int)kind > Base;
}

/// <summary>A result's own icon source (<see cref="ResultItem.PreferredIcon"/>).</summary>
/// <param name="Cached">The icon if it's already known (called on the UI thread; must not block).</param>
/// <param name="Request">Looks it up in the background; calls back on any thread, only when one is found.</param>
internal sealed record ResultIcon(Func<ImageSource?> Cached, Action<Action<ImageSource>> Request);

internal sealed class ResultItem : INotifyPropertyChanged
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public string Badge { get; init; } = "";
    /// <summary>The badge names the current workspace (a window here): drawn as the highlighted chip.</summary>
    public bool BadgeHere { get; init; }
    public string Glyph { get; init; } = "";
    public required string UsageKey { get; init; }
    /// <summary>What this result can do, built on demand. The first action is the default (Enter).</summary>
    public required Func<ActionContext, IReadOnlyList<ResultAction>> Actions { get; init; }
    public string? IconPath { get; init; }
    public Guid? IconFolderId { get; init; }
    /// <summary>The app this result lives in (the browser of a tab), drawn as a small badge on the icon's bottom-right
    /// corner. Any result kind can set it; null for no badge.</summary>
    public string? SourceIconPath { get; init; }
    /// <summary>An icon the provider looks up itself (a browser tab's site icon). It replaces the glyph (or
    /// <see cref="IconPath"/>'s icon) once found; until then the row shows those as before.</summary>
    public ResultIcon? PreferredIcon { get; init; }
    public int? SubtitleMatchStart { get; init; }
    /// <summary>The user's alias that found this result; shown as a tag after the title, which isn't highlighted then.</summary>
    public string? MatchedAlias { get; init; }
    /// <summary>The key the result's aliases are saved under (<see cref="AliasKinds"/>); null when it can't have aliases.
    /// <see cref="SearchEngine.ActionsFor"/> adds "Add alias…" and "Aliases ›" for it.</summary>
    public string? AliasKey { get; init; }
    /// <summary>The name "Add alias…" uses for the target, when it isn't <see cref="Title"/> (a window's app).</summary>
    public string? AliasTitle { get; init; }
    /// <summary>Title positions the provider already knows (GlazeIndex matches words anywhere in a path, which the
    /// local matcher can't reproduce); used instead of matching the query again.</summary>
    public int[]? FixedTitleMatches { get; init; }
    /// <summary>A folder → can open inside the launcher (folder browsing).</summary>
    public string? BrowsePath { get; init; }
    /// <summary>→ puts this text in the search box (a typed network folder: <c>\\server\share\docs\</c> lists what's in it,
    /// where browsing, which needs GlazeIndex, can't).</summary>
    public string? CompletePath { get; init; }
    /// <summary>A section header in the mixed results: not selectable, no actions.</summary>
    public bool IsHeader { get; init; }
    /// <summary>A "Show all …" row: Enter switches to this scope.</summary>
    public SearchScope? ScopeLink { get; init; }
    /// <summary>The "Try *… for a looser search" row: Enter or a click makes the query loose (<see cref="Query.WithLoose"/>).</summary>
    public bool LooseSuggestion { get; init; }
    /// <summary>Enter opens the action list instead of running the first action (the front window's "This window" row).</summary>
    public bool OpensActions { get; init; }
    /// <summary>The window shown in the preview beside the launcher while this row is selected (<see cref="PreviewTargets"/>);
    /// null for none.</summary>
    public PreviewTarget? Preview { get; init; }
    /// <summary>Content shown in the same preview while this row is selected (a clipboard entry: its text, image or files),
    /// when it has no <see cref="Preview"/> window.</summary>
    public ClipboardPreviewTarget? ContentPreview { get; init; }
    /// <summary>Keycaps at the right of the row (a cheat-sheet row's key combinations, <see cref="KeyEntry.KeycapText"/>),
    /// in place of the badge.</summary>
    public string Keys { get; init; } = "";

    public Visibility RowVisibility => IsHeader ? Visibility.Collapsed : Visibility.Visible;
    public Visibility HeaderVisibility => IsHeader ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeysVisibility => Keys.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static ResultItem Header(string title, string hint = "") => new()
    {
        Id = "header:" + title,
        Title = title,
        Subtitle = hint,
        UsageKey = "",
        IsHeader = true,
        Actions = _ => [],
    };

    private int[]? _titleMatches;
    private int[]? _subtitleMatches;
    private int[]? _aliasMatches;

    public HighlightedText TitleText => _armedTitle is { } armed ? new(armed, null) : new(Title, _titleMatches);

    private string? _armedTitle;
    /// <summary>Set after the first Enter on an action that needs a second (<see cref="ResultConfirmation"/>): the row
    /// reads this instead of its title, in the danger colour. Null when not armed.</summary>
    public string? ArmedTitle
    {
        get => _armedTitle;
        set
        {
            if (_armedTitle == value) return;
            _armedTitle = value;
            PropertyChanged?.Invoke(this, new(nameof(ArmedTitle)));
            PropertyChanged?.Invoke(this, new(nameof(IsArmed)));
            PropertyChanged?.Invoke(this, new(nameof(TitleText)));
        }
    }

    public bool IsArmed => _armedTitle is not null;
    public HighlightedText SubtitleText => new(Subtitle, _subtitleMatches, SubtitleMatchStart ?? 0);
    public HighlightedText AliasText => new(MatchedAlias ?? "", _aliasMatches);

    public void Highlight(string query) => Highlight(new SearchTerms(query));

    /// <summary>Marks the matched characters: in the alias tag, the subtitle (from <see cref="SubtitleMatchStart"/>) or the
    /// title. A loose match spread over the title and the subtitle marks each word in both.</summary>
    public void Highlight(SearchTerms terms)
    {
        if (FixedTitleMatches is { } fixedMatches)
            _titleMatches = fixedMatches;
        else if (MatchedAlias is { } alias)
            _aliasMatches = Fuzzy.FindPositions(terms, alias);
        else if (SubtitleMatchStart is { } start)
        {
            var subtitle = Subtitle[start..];
            _subtitleMatches = Fuzzy.FindPositions(terms, subtitle) ?? (terms.Loose ? Fuzzy.WordPositions(terms, subtitle) : null);
            if (terms.Loose && terms.MultiWord) _titleMatches = Fuzzy.WordPositions(terms, Title);
        }
        else
            _titleMatches = Fuzzy.FindPositions(terms, Title);
    }

    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
            PropertyChanged?.Invoke(this, new(nameof(GlyphVisibility)));
        }
    }

    private ImageSource? _sourceIcon;
    /// <summary>The loaded <see cref="SourceIconPath"/> icon.</summary>
    public ImageSource? SourceIcon
    {
        get => _sourceIcon;
        set
        {
            _sourceIcon = value;
            PropertyChanged?.Invoke(this, new(nameof(SourceIcon)));
            PropertyChanged?.Invoke(this, new(nameof(SourceIconVisibility)));
        }
    }

    public Visibility SourceIconVisibility => SourceIcon is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility SubtitleVisibility => Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AliasVisibility => MatchedAlias is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GlyphVisibility => Icon is null && Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string _enterHint = "";
    /// <summary>What Enter does ("↵ Switch to ws 31"), set by the window on the selected row only, so unselected rows
    /// never build their actions.</summary>
    public string EnterHint
    {
        get => _enterHint;
        set
        {
            if (_enterHint == value) return;
            _enterHint = value;
            PropertyChanged?.Invoke(this, new(nameof(EnterHint)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Parsed query: free text plus an optional "@N" workspace target. <paramref name="Loose"/>: the text started
/// with <c>*</c> (not <c>*.</c>, the file extension filter): words in any order, anywhere, letter by letter in All too.
/// The <c>*</c> isn't part of <paramref name="Text"/>.</summary>
internal readonly record struct Query(string Text, string? WorkspaceToken, bool Loose = false)
{
    private static readonly Regex Target = new(@"(?:^|\s)@(\d{1,2})(?=\s|$)", RegexOptions.Compiled);

    public const char LoosePrefix = '*';

    private static readonly Regex LeadingTarget = new(@"^\s*@\d{1,2}\s+", RegexOptions.Compiled);

    /// <summary>The search box's text made loose: <c>*</c> before the words (after a leading "@N "). Unchanged when it
    /// already is. The scope prefix is never in the box (it became the chip), so it stays.</summary>
    public static string WithLoose(string raw)
    {
        if (Parse(raw).Loose) return raw;
        var target = LeadingTarget.Match(raw);
        return target.Success ? target.Value + LoosePrefix + raw[target.Length..].TrimStart() : LoosePrefix + raw.TrimStart();
    }

    public static Query Parse(string raw)
    {
        var m = Target.Match(raw);
        var text = m.Success ? (raw[..m.Index] + " " + raw[(m.Index + m.Length)..]).Trim() : raw.Trim();
        bool loose = text.Length > 0 && text[0] == LoosePrefix && !text.StartsWith("*.", StringComparison.Ordinal);
        if (loose) text = text[1..].TrimStart();
        return new Query(text, m.Success ? m.Groups[1].Value : null, loose);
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
    private static bool IsWordStart(ReadOnlySpan<char> t, int i) =>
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

/// <summary>Merges provider results with one ranking policy. <paramref name="settings"/> (optional) supplies the
/// provider switches, section sizes, home-screen limits and ranking option; without it, the defaults apply.</summary>
internal sealed class SearchEngine(IReadOnlyList<ISearchProvider> providers, UsageStore usage, AliasBook aliases,
    SettingsStore? settings = null, Func<IReadOnlyList<ISearchProvider>>? dynamicProviders = null)
{
    private static readonly LauncherSettings Defaults = new();

    private LauncherSettings Options => settings?.Current ?? Defaults;

    // An alias added to a result tells its provider (a clipboard entry pins itself).
    private readonly bool _subscribed = Subscribe(aliases, providers, dynamicProviders);

    private static bool Subscribe(AliasBook aliases, IReadOnlyList<ISearchProvider> providers, Func<IReadOnlyList<ISearchProvider>>? dynamicProviders)
    {
        aliases.Added += key =>
        {
            foreach (var provider in providers.Concat(dynamicProviders?.Invoke() ?? []).OfType<IAliasTargets>())
            {
                try { provider.AliasAdded(key); }
                catch (Exception e) { Log.Error($"alias added ({provider.GetType().Name})", e); }
            }
        };
        return true;
    }

    /// <summary>The title of an alias target, from the provider that has it; null when none does (gone, or its provider
    /// isn't there).</summary>
    public string? DescribeAlias(string key)
    {
        foreach (var provider in Providers.OfType<IAliasTargets>())
        {
            try
            {
                if (provider.DescribeAlias(key) is { } title) return title;
            }
            catch (Exception e) { Log.Error($"alias target ({provider.GetType().Name})", e); }
        }
        return null;
    }

    /// <summary>A result's actions: its own, then "Add alias…" and "Aliases ›" when it can have aliases
    /// (<see cref="ResultItem.AliasKey"/>, and its kind allowed by <see cref="AliasBook.Allows"/>).</summary>
    public IReadOnlyList<ResultAction> ActionsFor(ResultItem item, ActionContext context)
    {
        var own = item.Actions(context);
        if (item.AliasKey is not { Length: > 0 } key || !aliases.Allows(key)) return own;
        return [.. own, .. ActionKits.Aliases(aliases, key, item.AliasTitle ?? item.Title)];
    }

    /// <summary>The rows a provider gives for the query's alias hits (<see cref="IAliasTargets.AliasResults"/>).</summary>
    private static IEnumerable<ProviderResult> AliasRows(ISearchProvider provider, SearchContext context, bool aliasHits) =>
        aliasHits && provider is IAliasTargets targets ? targets.AliasResults(context) : [];
    /// <summary>The compiled-in providers, then the ones that come and go (plugin searches, <paramref name="dynamicProviders"/>).</summary>
    private IReadOnlyList<ISearchProvider> Providers =>
        dynamicProviders?.Invoke() is { Count: > 0 } extra ? [.. providers, .. extra] : providers;

    private IEnumerable<IScopedProvider> Scoped => dynamicProviders?.Invoke().OfType<IScopedProvider>() ?? [];

    /// <summary>Refreshes the caches of the providers that are on (a provider switched off costs nothing), each on its
    /// own: <paramref name="refreshed"/> is called (on any thread) as soon as one of them is done, so a slow provider
    /// (a busy browser's accessibility tree) never holds back the others' results. A provider that fails is logged and
    /// skipped; the returned task never faults.</summary>
    public Task RefreshAsync(WmSnapshot snapshot, Action? refreshed = null)
    {
        var switches = Options.Search.Providers;
        return Task.WhenAll(Providers.OfType<IRefreshableSearchProvider>()
            .Where(provider => switches.IsOn(provider.SettingKey))
            .Select(provider => RefreshOne(provider, snapshot, refreshed)));
    }

    private static async Task RefreshOne(IRefreshableSearchProvider provider, WmSnapshot snapshot, Action? refreshed)
    {
        try { await provider.RefreshAsync(snapshot); }
        catch (Exception e)
        {
            Log.Error($"search provider refresh ({provider.GetType().Name})", e);
            return;
        }
        refreshed?.Invoke();
    }

    /// <summary>The scope chips to offer: All, each scope with at least one provider switched on, then the plugin scopes.</summary>
    public IReadOnlyList<SearchScope> AvailableScopes()
    {
        var switches = Options.Search.Providers;
        var all = Providers;
        return Scopes.List.Select(s => s.Scope)
            .Where(scope => scope == SearchScope.All || all.Any(provider => provider.Kind != ResultKind.Workspace
                && Scopes.Includes(scope, provider.Kind) && switches.IsOn(provider.SettingKey) && provider.Offers))
            .Concat(Scoped.Where(p => p.Offers).Select(p => p.ScopeInfo.Scope))
            .ToList();
    }

    /// <summary>Every scope chip there is (built-in, then plugin), whether or not it's available now.</summary>
    public IReadOnlyList<ScopeInfo> ScopeList() =>
        [.. Scopes.List.Select(s => new ScopeInfo(s.Scope, s.Name, s.Prefix, s.Placeholder)), .. Scoped.Select(p => p.ScopeInfo)];

    /// <summary>A scope's chip, or All's when it's gone (a plugin that disconnected).</summary>
    public ScopeInfo Info(SearchScope scope) => ScopeList().FirstOrDefault(s => s.Scope == scope) ?? ScopeList()[0];

    /// <summary>The scope a prefix typed first selects, built-in or plugin.</summary>
    public SearchScope? ForPrefix(char c) =>
        Scopes.ForPrefix(c) ?? Scoped.FirstOrDefault(p => p.ScopeInfo.Prefix == c)?.ScopeInfo.Scope;

    /// <summary>The plugin scopes' chips (for the home footer).</summary>
    public IReadOnlyList<ScopeInfo> PluginScopes() => Scoped.Select(p => p.ScopeInfo).ToList();

    /// <summary>Rows a provider gets in All: its own size for a plugin search, the settings' for the rest.</summary>
    private static int SectionSize(ISearchProvider provider, SectionSizes sizes) =>
        provider is IScopedProvider scoped ? scoped.SectionSize : sizes.For(provider.Kind);

    private const int MaxListed = 400;

    /// <summary>Sections of the mixed results in their default order (<see cref="SectionOrder"/> keys; the user can reorder
    /// them, <see cref="SearchSettings.SectionOrder"/>); how many rows each shows before "Show all" is a setting
    /// (<see cref="SectionSizes"/>).</summary>
    internal static readonly (ResultKind Kind, string Name, SearchScope Scope, string Key)[] Sections =
    [
        (ResultKind.Path, "Paths", SearchScope.Files, SectionOrder.Paths),
        (ResultKind.Window, "Windows", SearchScope.Windows, SectionOrder.Windows),
        (ResultKind.App, "Apps", SearchScope.Apps, SectionOrder.Apps),
        (ResultKind.Shortcut, "Shortcuts", SearchScope.Files, SectionOrder.Shortcuts),
        (ResultKind.Tab, "Browser tabs", SearchScope.Tabs, SectionOrder.Tabs),
        (ResultKind.Favorite, "Favorites", SearchScope.Tabs, SectionOrder.Favorites),
        (ResultKind.ExplorerTab, "Explorer tabs", SearchScope.Tabs, SectionOrder.ExplorerTabs),
        (ResultKind.Command, "Commands", SearchScope.Commands, SectionOrder.Commands),
        (ResultKind.Setting, "Settings", SearchScope.Settings, SectionOrder.Settings),
        (ResultKind.File, "Files and folders", SearchScope.Files, SectionOrder.Files),
        (ResultKind.Env, "Environment variables", SearchScope.Env, SectionOrder.Env),
        (ResultKind.Key, "Keys", SearchScope.Keys, SectionOrder.Keys),
        (ResultKind.Clipboard, "Clipboard", SearchScope.Clipboard, SectionOrder.Clipboard),
    ];

    /// <summary>
    /// The rows for a query. In the All scope with text, the best match comes first as the top hit, then a section per
    /// kind of result with a few rows each and a "Show all" row that opens that scope. In one scope, everything matching
    /// is ranked in one list, and an empty query lists all of it. Header rows (<see cref="ResultItem.IsHeader"/>) are
    /// part of the list.
    /// </summary>
    public List<ResultItem> Search(Query query, WmSnapshot wm, SearchScope scope = SearchScope.All)
    {
        var typed = query.Text;
        query = query with { Text = query.Text.ToLowerInvariant() };
        var terms = new SearchTerms(query.Text, query.Loose);
        var options = Options;
        var sizes = options.Search.SectionSizes;
        var switches = options.Search.Providers;
        bool openFirst = options.Search.OpenWindowsFirst;
        var currentWs = wm.FocusedWorkspace?.Name;
        bool home = query.Text.Length == 0;
        var recents = home
            ? usage.Top(currentWs, int.MaxValue).ToDictionary(entry => entry.Key, entry => entry.Score)
            : [];
        var context = new SearchContext(query, wm, recents, home ? AliasBook.NoHits : aliases.Match(query.Text), scope)
        {
            Terms = terms,
            TypedText = typed,
        };

        var results = new List<(ProviderResult Result, double Score, ResultKind Kind)>(64);
        var pinned = new List<ResultItem>();
        var all = Providers;
        bool searched = false;
        bool aliasHits = context.AliasHits.Count > 0;
        // Kinds kept out of All (section size 0) that an alias still finds, and how many rows it found.
        Dictionary<ResultKind, int>? aliasOnly = null;
        foreach (var provider in all)
        {
            if (!Scopes.Includes(scope, provider.Kind) || !switches.IsOn(provider.SettingKey)) continue;
            // Section size 0: that kind shows only through its own scope, never in All (not even the home screen); only
            // the user's alias for one of its results finds it there.
            bool hidden = scope == SearchScope.All && SectionSize(provider, sizes) == 0;
            if (hidden && !(aliasHits && provider is IAliasTargets)) continue;
            if (!hidden) searched = true;
            IEnumerable<ProviderResult> found, extra;
            // A plugin's provider must never break the search (its data comes from another program).
            if (provider is IScopedProvider)
            {
                try
                {
                    found = hidden ? [] : provider.Search(context).ToList();
                    extra = AliasRows(provider, context, aliasHits).ToList();
                }
                catch (Exception e)
                {
                    Log.Error($"search provider {provider.GetType().Name} ({provider.Kind})", e);
                    continue;
                }
            }
            else
            {
                found = hidden ? [] : provider.Search(context);
                extra = AliasRows(provider, context, aliasHits);
            }
            HashSet<string>? ids = aliasHits && provider is IAliasTargets ? new(StringComparer.OrdinalIgnoreCase) : null;
            foreach (var result in found)
            {
                ids?.Add(result.Item.Id);
                Add(provider, result, hidden);
            }
            // An alias row for a result Search already returned (the alias matched there too) is left out.
            foreach (var result in extra)
                if (ids is null || ids.Add(result.Item.Id)) Add(provider, result, hidden);
        }

        void Add(ISearchProvider provider, ProviderResult result, bool hidden)
        {
            if (result.Pinned) pinned.Add(result.Item);
            else if (home || result.Match.Found)
            {
                double score = home
                    ? (result.HomeSection is null ? recents.GetValueOrDefault(result.Item.UsageKey) : result.HomeRank)
                    : result.Match.Score + provider.Priority + UsageBoost(result.Item.UsageKey, currentWs);
                results.Add((result, score, provider.Kind));
                if (hidden)
                {
                    aliasOnly ??= [];
                    aliasOnly[provider.Kind] = aliasOnly.GetValueOrDefault(provider.Kind) + 1;
                }
            }
        }

        if (home && scope == SearchScope.All)
        {
            var recentItems = results.Where(entry => entry.Result.TargetWindow is null && entry.Result.HomeSection is null && entry.Score > 0)
                .OrderByDescending(entry => entry.Score)
                .Take(options.Home.Recent).Select(entry => entry.Result.Item).ToList();
            // Provider sections such as "Recently opened" (Windows' Recent items), without what Recent already shows.
            var shownIds = recentItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var homeSections = results.Where(entry => entry.Result.HomeSection is not null && !shownIds.Contains(entry.Result.Item.Id))
                .GroupBy(entry => entry.Result.HomeSection!)
                .Select(group => (Name: group.Key, Items: group.OrderByDescending(entry => entry.Score)
                    .Take(options.Home.RecentlyOpened).Select(entry => entry.Result.Item).ToList()))
                .ToList();
            var openItems = results.Where(entry => entry.Result.TargetWindow is not null)
                .OrderByDescending(entry => OpenPriority(entry.Result.TargetWindow, currentWs))
                .ThenBy(entry => entry.Result.TargetWindow?.WorkspaceName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(options.Home.OpenWindows).Select(entry => entry.Result.Item).ToList();
            var rows = pinned;
            if (recentItems.Count > 0) rows.AddRange([ResultItem.Header("Recent"), .. recentItems]);
            foreach (var (name, items) in homeSections)
                if (items.Count > 0) rows.AddRange([ResultItem.Header(name, "? for all"), .. items]);
            if (openItems.Count > 0) rows.AddRange([ResultItem.Header("Open windows"), .. openItems]);
            return rows;
        }

        if (home)
        {
            // One scope, nothing typed: list all of it (open things in workspace order, the rest recent first, then A–Z).
            var listed = pinned;
            listed.AddRange(results
                .OrderByDescending(entry => OpenPriority(entry.Result.TargetWindow, currentWs))
                .ThenByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Result.TargetWindow?.WorkspaceName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Result.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Take(MaxListed)
                .Select(entry => entry.Result.Item));
            return listed;
        }

        // Within a tier, a title match comes before a subtitle match (a URL, a path), then a title that starts with the
        // query ("app-notes" → app-notes.txt before my-app-notes.txt), then open windows (other workspaces first), then
        // the score. The keys are worked out once per result.
        var keyed = new List<Ranked>(results.Count);
        foreach (var (result, score, kind) in results)
            keyed.Add(new Ranked(result, score, kind, result.Item.Title.StartsWith(query.Text, StringComparison.OrdinalIgnoreCase),
                openFirst ? OpenPriority(result.TargetWindow, currentWs) : 0));

        bool answered = pinned.Count > 0;
        var ranked = pinned;
        if (scope != SearchScope.All)
        {
            keyed.Sort(Ranked.Compare);
            ranked.AddRange(keyed.Take(MaxListed).Select(entry => entry.Result.Item));
        }
        else if (keyed.Count > 0)
        {
            // Only a few rows of each section show, so each kind keeps just its best (one more than its rows, in case the
            // top hit is among them) and its count, instead of sorting thousands of loose matches for a short query.
            var caps = new Dictionary<ResultKind, int>();
            foreach (var (kind, _, _, _) in Sections) caps[kind] = Rows(sizes.For(kind), query.Loose);
            foreach (var provider in all.OfType<IScopedProvider>()) caps[provider.Kind] = Rows(provider.SectionSize, query.Loose);
            // A kind kept out of All still shows the rows its aliases found.
            if (aliasOnly is not null)
                foreach (var (kind, count) in aliasOnly) caps[kind] = Math.Max(caps.GetValueOrDefault(kind), count);
            var best = new Dictionary<ResultKind, (List<Ranked> Top, int Count)>();
            foreach (var entry in keyed)
            {
                int keep = caps.GetValueOrDefault(entry.Kind) + 1;
                if (!best.TryGetValue(entry.Kind, out var group)) group = ([], 0);
                Ranked.KeepBest(group.Top, entry, keep);
                best[entry.Kind] = (group.Top, group.Count + 1);
            }

            // The top hit, then the sections without it.
            var top = best.Values.Select(group => group.Top[0]).Aggregate((a, b) => Ranked.Compare(a, b) <= 0 ? a : b);
            ranked.Add(ResultItem.Header("Top hit"));
            ranked.Add(top.Result.Item);
            List<Ranked> InSection(ResultKind kind, out int count)
            {
                if (!best.TryGetValue(kind, out var group)) { count = 0; return []; }
                count = group.Count - (kind == top.Kind ? 1 : 0);
                return group.Top.Where(entry => !ReferenceEquals(entry.Result.Item, top.Result.Item)).ToList();
            }
            // The sections in the user's order (SectionOrder): the built-in ones, and a section per plugin search.
            var plugins = new Dictionary<string, IScopedProvider>(StringComparer.Ordinal);
            var pluginKeys = new List<string>();
            foreach (var provider in all.OfType<IScopedProvider>())
                if (plugins.TryAdd(SectionOrder.ForPlugin(provider.Key), provider)) pluginKeys.Add(SectionOrder.ForPlugin(provider.Key));
            foreach (var key in SectionOrder.Resolve(options.Search.SectionOrder, pluginKeys))
            {
                if (plugins.TryGetValue(key, out var provider)) { AddPluginSection(provider); continue; }
                int index = Array.FindIndex(Sections, s => s.Key == key);
                if (index < 0) continue; // a plugin search that isn't connected
                var (kind, name, sectionScope, _) = Sections[index];
                int cap = caps[kind];
                var inSection = InSection(kind, out int count);
                if (count == 0) continue;
                var prefix = Scopes.List.First(s => s.Scope == sectionScope).Prefix;
                ranked.Add(ResultItem.Header(name, prefix is { } p ? $"{p} for all" : "Ctrl+Tab for all"));
                ranked.AddRange(inSection.Take(cap).Select(entry => entry.Result.Item));
                // Files come 12 at a time from the service, so their total isn't known here.
                int total = count + (kind == top.Kind ? 1 : 0);
                if (count > cap || kind == ResultKind.File && count >= cap)
                    ranked.Add(ShowAll(kind == ResultKind.File ? "Show more files and folders" : $"Show all {total} {name.ToLowerInvariant()}", sectionScope));
            }
            void AddPluginSection(IScopedProvider provider)
            {
                var kind = provider.Kind;
                int cap = caps[kind];
                var inSection = InSection(kind, out int count);
                if (count == 0 || cap == 0) return;
                var info = provider.ScopeInfo;
                ranked.Add(ResultItem.Header(provider.SectionTitle, info.Prefix is { } p ? $"{p} for all" : "Ctrl+Tab for all"));
                ranked.AddRange(inSection.Take(cap).Select(entry => entry.Result.Item));
                int total = count + (kind == top.Kind ? 1 : 0);
                if (provider.HasMore) ranked.Add(ShowAll($"Show more in {provider.SectionTitle}", info.Scope));
                else if (count > cap) ranked.Add(ShowAll($"Show all {total} in {provider.SectionTitle}", info.Scope));
            }
        }
        // A pinned row (a calculator result) already answers the query.
        if (searched && !answered && SuggestsLoose(query, terms, keyed)) ranked.Add(LooseSuggestionRow(query.Text));
        foreach (var item in ranked) if (!item.IsHeader) item.Highlight(terms);
        return ranked;
    }

    /// <summary>A result with its ranking keys worked out once.</summary>
    private readonly record struct Ranked(ProviderResult Result, double Score, ResultKind Kind, bool StartsWithQuery, int Open)
    {
        /// <summary>Best first: tier, title before subtitle, title starting with the query, open windows, score, title, id.</summary>
        public static int Compare(Ranked a, Ranked b)
        {
            int c = b.Result.Match.Quality.CompareTo(a.Result.Match.Quality);
            if (c != 0) return c;
            c = (a.Result.Item.SubtitleMatchStart is not null).CompareTo(b.Result.Item.SubtitleMatchStart is not null);
            if (c != 0) return c;
            c = b.StartsWithQuery.CompareTo(a.StartsWithQuery);
            if (c != 0) return c;
            c = b.Open.CompareTo(a.Open);
            if (c != 0) return c;
            c = b.Score.CompareTo(a.Score);
            if (c != 0) return c;
            c = StringComparer.OrdinalIgnoreCase.Compare(a.Result.Item.Title, b.Result.Item.Title);
            return c != 0 ? c : StringComparer.Ordinal.Compare(a.Result.Item.Id, b.Result.Item.Id);
        }

        /// <summary>Keeps the <paramref name="limit"/> best in <paramref name="top"/>, best first.</summary>
        public static void KeepBest(List<Ranked> top, Ranked entry, int limit)
        {
            if (top.Count == limit && Compare(entry, top[^1]) >= 0) return;
            int at = top.Count;
            while (at > 0 && Compare(entry, top[at - 1]) < 0) at--;
            top.Insert(at, entry);
            if (top.Count > limit) top.RemoveAt(limit);
        }
    }

    /// <summary>At most this many weak results still offer the loose search (<see cref="SuggestsLoose"/>).</summary>
    public const int LooseSuggestionMaxResults = 2;

    /// <summary>Offer "Try *…" (when some provider was searched at all) for a query of two or more words that isn't loose already and found nothing, or at most
    /// <see cref="LooseSuggestionMaxResults"/> results that are all weak: below <see cref="MatchQuality.Words"/> (no word of
    /// the query at a word start in the typed order).</summary>
    private static bool SuggestsLoose(Query query, SearchTerms terms, List<Ranked> found)
    {
        if (query.Loose || !terms.MultiWord || found.Count > LooseSuggestionMaxResults) return false;
        foreach (var entry in found)
            if (entry.Result.Match.Quality >= MatchQuality.Words) return false;
        return true;
    }

    private static ResultItem LooseSuggestionRow(string text)
    {
        const string lead = "Try ";
        return new ResultItem
        {
            Id = "suggest:loose",
            Title = $"{lead}{Query.LoosePrefix}{text} for a looser search",
            Subtitle = "Any word order, looser matching",
            Glyph = "", // search
            UsageKey = "",
            LooseSuggestion = true,
            FixedTitleMatches = [lead.Length],
            Actions = _ => [],
        };
    }

    /// <summary>Rows a section shows in All: a loose query (<c>*</c>) shows <see cref="LooseExtraRows"/> more; a section of
    /// size 0 stays out.</summary>
    public static int Rows(int size, bool loose) => size > 0 && loose ? size + LooseExtraRows : size;

    public const int LooseExtraRows = 2;

    private static ResultItem ShowAll(string title, SearchScope scope) => new()
    {
        Id = "showall:" + scope,
        Title = title,
        Glyph = "", // chevron right
        UsageKey = "",
        ScopeLink = scope,
        Actions = _ => [],
    };

    private static int OpenPriority(WmWindow? window, string? currentWorkspace)
    {
        if (window is null) return 0;
        return currentWorkspace is not null && window.WorkspaceName is not null && window.WorkspaceName != currentWorkspace
            ? 2 : 1;
    }

    private double UsageBoost(string key, string? workspace) =>
        Math.Min(usage.Global(key) * 4, 12) + Math.Min(usage.ForWorkspace(workspace, key) * 8, 24);
}

/// <summary>
/// Lower-case identifiers for a window (process name, packaged AUMID, window AUMID), cached
/// per HWND. Used to tell which app a window belongs to.
/// </summary>
internal sealed class WindowIdentity
{
    private readonly Dictionary<long, (HashSet<string> Ids, string? ExePath)> _cache = new();

    public HashSet<string> For(WmWindow w) => Get(w).Ids;

    public string? ExePath(WmWindow w) => Get(w).ExePath;

    /// <summary>Tests: what a window's process is, for windows whose handle no real window has.</summary>
    internal void Remember(WmWindow w, string? exePath, params string[] moreIds)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { w.ProcessName.ToLowerInvariant() };
        ids.UnionWith(moreIds);
        lock (_cache) _cache[w.Handle] = (ids, exePath);
    }

    private (HashSet<string> Ids, string? ExePath) Get(WmWindow w)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(w.Handle, out var hit)) return hit;
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (w.ProcessName.Length > 0) ids.Add(w.ProcessName.ToLowerInvariant());
        var hwnd = new IntPtr(w.Handle);
        var (exe, packaged) = Native.GetProcessIdentity(hwnd);
        if (packaged is not null) ids.Add(packaged.ToLowerInvariant());
        if (Native.GetWindowAumid(hwnd) is { } aumid) ids.Add(aumid.ToLowerInvariant());

        var entry = (ids, exe);
        lock (_cache)
        {
            if (_cache.Count > 500) _cache.Clear();
            _cache[w.Handle] = entry;
        }
        return entry;
    }
}
