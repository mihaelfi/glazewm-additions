using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>A result's own icon source (<see cref="ResultItem.PreferredIcon"/>).</summary>
/// <param name="Cached">The icon if it's already known (called on the UI thread; must not block).</param>
/// <param name="Request">Looks it up in the background; calls back on any thread, only when one is found.</param>
internal sealed record ResultIcon(Func<ImageSource?> Cached, Action<Action<ImageSource>> Request);

internal sealed record BrowserProfileBadge(string Name, ImageSource? Avatar, string? Marker = null)
{
    public string Text => Avatar is not null ? "" : Marker ?? string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Take(2).Select(word => StringInfo.GetNextTextElement(word).ToUpperInvariant()));
}

internal sealed class ResultItem : INotifyPropertyChanged
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public string Badge { get; set; } = "";
    /// <summary>The badge names the current workspace (a window here): drawn as the highlighted chip.</summary>
    public bool BadgeHere { get; init; }
    public string Glyph { get; init; } = "";
    public required string UsageKey { get; init; }
    /// <summary>Visible and actionable, but never associated with persistent preferences or diagnostics.</summary>
    public bool NoHistory { get; init; }
    public bool ExplicitSort { get; set; }
    /// <summary>The key the learned order counts this exact item under, when it isn't <see cref="UsageKey"/> (a window by
    /// its title, a tab by its address: their usage keys stand for the whole app or browser).</summary>
    public string? RankKey { get; init; }
    /// <summary>The group a short-lived item belongs to (an app's windows, a site's tabs): its score helps every item of
    /// the group (<see cref="UsageStore.Boost"/>). Null for items that last.</summary>
    public string? GroupKey { get; init; }
    /// <summary>The item's key for the learned order: <see cref="RankKey"/>, else <see cref="UsageKey"/>.</summary>
    public string ItemKey => RankKey ?? UsageKey;
    /// <summary>The kind of the provider that found it (set by the engine); null for rows built elsewhere.</summary>
    public ResultKind? Kind { get; set; }
    // Kind is assigned by Search before binding. Rows outside Search and shared sections can be more specific.
    public ResultTarget Target
    {
        get => Kind == ResultKind.Path && field is ResultTarget.File or ResultTarget.Folder ? ResultTarget.Path
            : field != ResultTarget.Other ? field
            : WorkspaceChoice ? ResultTarget.Workspace
            : HelpFeature is not null || IsHint ? ResultTarget.Help
            : ResultMark.ForKind(Kind);
        init;
    }
    public ResultMark? Mark => ResultMark.For(Target);
    /// <summary>Why it's where it is ("Picked 9× for 'ch' · last 2 h ago"): the row's tooltip, worked out when shown.</summary>
    public Func<string?>? Explain { get; set; }
    public string? Why => Explain?.Invoke();
    /// <summary>What this result can do, built on demand. The first action is the default (Enter).</summary>
    public required Func<ActionContext, IReadOnlyList<ResultAction>> Actions { get; init; }
    public string? IconPath { get; init; }
    public Guid? IconFolderId { get; init; }
    /// <summary>The app this result lives in (the browser of a tab), drawn as a small badge on the icon's bottom-right
    /// corner. Any result kind can set it; null for no badge.</summary>
    public string? SourceIconPath { get; init; }
    public BrowserProfileBadge? ProfileBadge { get; init; }
    /// <summary>An icon the provider looks up itself (a browser tab's site icon). It replaces the glyph (or
    /// <see cref="IconPath"/>'s icon) once found; until then the row shows those as before.</summary>
    public ResultIcon? PreferredIcon { get; init; }
    public int? SubtitleMatchStart { get; init; }
    /// <summary>Where a file index result's folder path starts in <see cref="Subtitle"/>: the query's words GlazeIndex found
    /// in a folder above it, not in its name, are marked there (<see cref="FileSearchProvider.FolderMatches"/>). Unlike
    /// <see cref="SubtitleMatchStart"/> it doesn't change the ranking.</summary>
    public int? FolderStart { get; init; }
    /// <summary>The user's alias that found this result; shown as a tag after the title, which isn't highlighted then.</summary>
    public string? MatchedAlias { get; init; }
    /// <summary>The dependency or build folder (<c>node_modules</c>) this file index result is in, which ranks it after
    /// everything else that matches (<see cref="BuildFolderRule"/>); null for every other result.</summary>
    public string? RankedLowerIn { get; init; }
    /// <summary><paramref name="why"/> (the learned part of <see cref="Why"/>) with the build-folder note added.</summary>
    public string? WithRankNote(string? why)
    {
        if (ExplicitSort) return "Sorted by your search. Usage and pins do not change this order.";
        if (RankedLowerIn is { } folder) why = (why is null ? "" : why + " · ") + $"In a {folder} folder: ranked lower";
        if (RankAdjustments.Note(RankSteps) is { } note) why = why is null or "" ? note : note + " · " + why;
        return why;
    }
    /// <summary>The user's ranking adjustment that applied to it in this search (<see cref="RankAdjustments"/>; set by the
    /// engine): −8…+8, 0 for none.</summary>
    public int RankSteps { get; set; }
    /// <summary>What a ranking adjustment of this row is saved under, when not the default (<see cref="RankAdjustments.KeyFor"/>):
    /// a tab's site in its browser profile.</summary>
    public string? AdjustKey { get; init; }
    /// <summary>The name that adjustment shows in Settings ("example.com tabs · Edge"); null: the row's title.</summary>
    public string? AdjustLabel { get; init; }
    /// <summary>The key the result's aliases are saved under (<see cref="AliasKinds"/>); null when it can't have aliases.
    /// <see cref="SearchEngine.ActionsFor"/> adds "Add alias…" and "Aliases ›" for it.</summary>
    public string? AliasKey { get; init; }
    /// <summary>The name "Add alias…" uses for the target, when it isn't <see cref="Title"/> (a window's app).</summary>
    public string? AliasTitle { get; init; }
    /// <summary>Title positions the provider already knows (GlazeIndex matches words anywhere in a path, which the
    /// local matcher can't reproduce); used instead of matching the query again.</summary>
    public int[]? FixedTitleMatches { get; init; }
    /// <summary>The home screen's list it was shown in ("Recent", "Recently opened"; set by the engine), for Remove from
    /// Recent; null elsewhere.</summary>
    public string? HomeList { get; set; }
    /// <summary>The path or address this result opens (a file, a folder, a favorite's browser): with "@N" in the query,
    /// <see cref="SearchEngine.ActionsFor"/> offers to open it on workspace N, and its new window is told from the others
    /// by the program that opens it (<see cref="Associations"/>). Null for results that don't open a window this way.</summary>
    public string? LaunchTarget { get; init; }
    /// <summary>A folder → can open inside the launcher (folder browsing).</summary>
    public string? BrowsePath { get; init; }
    /// <summary>→ puts this text in the search box (a typed network folder: <c>\\server\share\docs\</c> lists what's in it,
    /// where browsing, which needs GlazeIndex, can't).</summary>
    public string? CompletePath { get; init; }
    /// <summary>A section header in the mixed results: not selectable, no actions.</summary>
    public bool IsHeader { get; init; }
    public bool WorkspaceChoice { get; init; }
    public string? WorkspaceOwnerId { get; init; }
    /// <summary>A "Show all …" row: Enter switches to this scope.</summary>
    public SearchScope? ScopeLink { get; init; }
    /// <summary>The "Try *… for a looser search" row: Enter or a click makes the query loose (<see cref="Query.WithLoose"/>).</summary>
    public bool LooseSuggestion { get; init; }
    /// <summary>A "How to…" row (roadmap S3, <see cref="FeatureOffers"/>): the catalog feature it points at. Enter or a click
    /// opens Help on it with the typed text; it runs and prepares nothing.</summary>
    public string? FeatureOffer { get; init; }

    /// <summary>The route behind a Help row, including settings found only for this query.</summary>
    public FeatureDefinition? HelpFeature { get; init; }
    /// <summary>An automatic hint row ("Try *…" or "How to…"): never counted as a result, and a real result arriving late
    /// takes the selection from it (<see cref="SelectionHold"/>).</summary>
    public bool IsHint => LooseSuggestion || FeatureOffer is not null;
    /// <summary>Enter opens the action list instead of running the first action (the front window's "This window" row).</summary>
    public bool OpensActions { get; init; }

    /// <summary>An app with an open (or hidden) window, for choosing the other strong match under Top matches.</summary>
    public bool Running { get; init; }

    /// <summary>The exact place this result opens or shows (<see cref="Destinations"/>: a page in a browser profile, a local
    /// file), when it's known exactly; null otherwise. With <c>search.combineDuplicates</c>, All shows an open row and
    /// one other row with the same destination as one row.</summary>
    public string? Destination { get; init; }
    /// <summary>This row is the destination already open (a tab, an editor tab): Enter switches to it.</summary>
    public bool IsOpenDestination { get; init; }
    /// <summary>What the row is, for its actions when they join another row ("favorite", "file").</summary>
    public string? DestinationSource { get; init; }
    /// <summary>The row combined into this one (its actions follow this row's in Ctrl+K); set by the engine.</summary>
    public ResultItem? CombinedWith { get; set; }
    /// <summary>Ids of rows combined into this one, so a selection or a held top result on either stays on it.</summary>
    public IReadOnlyList<string>? AlsoIds { get; set; }

    /// <summary>This row, or a row combined into it, has <paramref name="id"/>.</summary>
    public bool Is(string? id) => id is not null && (Id == id || AlsoIds?.Contains(id) == true);
    /// <summary>Never the first selection (the home screen's tip): the list selects the next row, so Enter runs what it
    /// did before the row was there.</summary>
    public bool NotDefault { get; init; }

    /// <summary>The row a new list selects: the first that isn't a header or <see cref="NotDefault"/> (else the first
    /// that isn't a header), or -1.</summary>
    public static int FirstSelectable(IReadOnlyList<ResultItem> items)
    {
        int fallback = -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].IsHeader) continue;
            if (!items[i].NotDefault) return i;
            if (fallback < 0) fallback = i;
        }
        return fallback;
    }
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
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }
    }

    /// <summary>What a screen reader reads for this row (<see cref="Spoken.Result"/>).</summary>
    public string AccessibleName => Spoken.Result(this);

    public bool IsArmed => _armedTitle is not null;
    public HighlightedText SubtitleText => new(Subtitle.Length == 0 ? Mark?.Label ?? "" : Subtitle, _subtitleMatches,
        SubtitleMatchStart ?? FolderStart ?? 0);
    public HighlightedText AliasText => new(MatchedAlias ?? "", _aliasMatches);

    public void Highlight(string query) => Highlight(new SearchTerms(query));

    /// <summary>Marks the matched characters: in the alias tag, the subtitle (from <see cref="SubtitleMatchStart"/>) or the
    /// title. A loose match spread over the title and the subtitle marks each word in both. A file index result also marks
    /// the words found in its folder (<see cref="FolderStart"/>).</summary>
    public void Highlight(SearchTerms terms)
    {
        if (FolderStart is { } folder && SubtitleMatchStart is null)
            _subtitleMatches = MatchedAlias is null ? FileSearchProvider.FolderMatches(terms.Phrase, Title, Subtitle, folder) : null;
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

    public Visibility SubtitleVisibility => Subtitle.Length > 0 || Target != ResultTarget.Other ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AliasVisibility => MatchedAlias is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GlyphVisibility => Icon is null && Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string _numberLabel = "";
    public string NumberLabel
    {
        get => _numberLabel;
        set
        {
            if (_numberLabel == value) return;
            _numberLabel = value;
            PropertyChanged?.Invoke(this, new(nameof(NumberLabel)));
        }
    }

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
