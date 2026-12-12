namespace GlazeLauncher;

/// <summary>
/// Windows Settings pages and classic tools (the <c>$</c> scope, and All's "Settings" section) from
/// <see cref="SettingsPages.All"/>, narrowed to this PC by <see cref="SettingsCatalog"/>: the build, the pages the Settings
/// app knows, the tools present, and the policies that hide pages (re-read on each open). They match by title, by the
/// page's other names, and by other words for it ("wifi", "resolution", "uninstall"); a word that matched shows in the
/// subtitle. In All only real word matches count, and the tools the Start menu already has (Services, Event Viewer…)
/// stay out of it. Enter opens the page and the launcher closes; tools that need an administrator ask for it.
/// </summary>
internal sealed class SettingsPageSearchProvider : IRefreshableSearchProvider, IAliasTargets
{
    private const string SettingsSource = "Settings";
    private const string AdminNote = "needs administrator";

    private readonly ISettingsSystem _system;
    private readonly ISettingsOpener _opener;
    private readonly IReadOnlyList<SettingsPage> _table;
    private readonly Lazy<SettingsEnvironment> _environment;
    private volatile Entry[]? _entries;

    /// <summary>A page with what doesn't change between keystrokes: its subtitle and the other names that find it.</summary>
    private sealed record Entry(AvailableSettingsPage Shown, string Subtitle, string[] OtherNames, string Glyph);

    public SettingsPageSearchProvider(ISettingsSystem system, ISettingsOpener opener,
        IReadOnlyList<SettingsPage>? table = null, bool loadNow = false)
    {
        _system = system;
        _opener = opener;
        _table = table ?? SettingsPages.All;
        _environment = new(system.ReadEnvironment, LazyThreadSafetyMode.ExecutionAndPublication);
        // The Settings app's pages are read once, in the background, so the first $ already has them.
        if (loadNow) Reload();
        else Background.Run("settings pages", Reload);
    }

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Setting;
    public string SettingKey => ProviderSwitches.SettingsPagesKey;
    /// <summary>Until the first read is done, assume there are pages (the chip shouldn't flicker); none when a policy hides
    /// them all.</summary>
    public bool Offers => _entries is not { Length: 0 };

    public Task RefreshAsync(WmSnapshot snapshot) => Task.Run(Reload);

    /// <summary>The pages that show now, for tests and the log.</summary>
    internal IReadOnlyList<AvailableSettingsPage> Shown => (_entries ?? []).Select(e => e.Shown).ToList();

    private void Reload()
    {
        var env = _environment.Value;
        var shown = SettingsCatalog.Available(_table, env, _system.ReadPolicy());
        _entries = shown.Select(page => Describe(page, env.Build)).ToArray();
    }

    private static Entry Describe(AvailableSettingsPage shown, int build)
    {
        var page = shown.Page;
        var area = SettingsPages.AreaName(shown.Area, build);
        var subtitle = page.IsSettingsPage ? $"{SettingsSource} › {area}" : area;
        if (page.Admin) subtitle += " · " + AdminNote;
        var others = page.AllTitles.Where(t => !t.Equals(shown.Title, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.ToLowerInvariant()).Concat(page.Keywords).Distinct().ToArray();
        return new Entry(shown, subtitle, others, SettingsPages.Glyph(shown.Area));
    }

    /// <summary>A page's title by its usage key (an alias's target), or null.</summary>
    public string? DescribeAlias(string key) =>
        (_entries ?? []).FirstOrDefault(e => e.Shown.Page.UsageKey == key)?.Shown.Title
        ?? _table.FirstOrDefault(p => p.UsageKey == key)?.Title;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null && context.IsHome) yield break;
        bool all = context.Scope == SearchScope.All;

        foreach (var entry in _entries ?? [])
        {
            var page = entry.Shown.Page;
            // Unless the user's alias asks for it.
            if (all && page.InStartMenu && !context.AliasHits.ContainsKey(page.UsageKey)) continue;
            var match = context.WithAlias(page.UsageKey, context.Match(entry.Shown.Title), out var alias);
            string? word = null;
            if (!context.IsHome && alias is null)
            {
                // Another name or word for it ("wifi", "resolution"): shown, and highlighted, in the subtitle.
                foreach (var other in entry.OtherNames)
                {
                    var hit = context.Match(other);
                    // Never above a title that starts with the query ("bluetooth": Bluetooth & devices before Devices).
                    hit = new TextMatch(hit.Quality == MatchQuality.Exact ? MatchQuality.Strong : hit.Quality, hit.Score - 30);
                    if (hit.CompareTo(match) > 0) { match = hit; word = other; }
                }
            }
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(page.UsageKey) : !match.Found) continue;
            if (!context.IsHome && context.Hides(match)) continue;
            // Privacy and accessibility pages share names with the main ones (Camera, Speech, Mouse): those come first.
            if (entry.Shown.Area is SettingsArea.Privacy or SettingsArea.Accessibility) match = match with { Score = match.Score - 5 };

            yield return new ProviderResult(new ResultItem
            {
                Id = page.UsageKey,
                Title = entry.Shown.Title,
                Subtitle = word is null ? entry.Subtitle : $"{entry.Subtitle} · {word}",
                SubtitleMatchStart = word is null ? null : entry.Subtitle.Length + 3,
                Glyph = entry.Glyph,
                UsageKey = page.UsageKey,
                MatchedAlias = alias,
                AliasKey = page.UsageKey,
                Actions = _ => ActionsFor(page),
                // "@N": open it there (its window is the next new one, whichever program shows it).
                LaunchTarget = page.UsageKey,
            }, match);
        }
    }

    private const string OpenGlyph = "\uE8A7";  // OpenInNewWindow
    private const string AdminGlyph = Glyphs.Admin;
    private const string CopyGlyph = "\uE8C8";  // Copy

    /// <summary>Enter opens it (elevated when it needs an administrator); Ctrl+Shift+Enter runs a classic tool as
    /// administrator; then copy its link or command.</summary>
    internal IReadOnlyList<ResultAction> ActionsFor(SettingsPage page)
    {
        var list = new List<ResultAction>(3)
        {
            page.Admin
                ? new ResultAction("Open as administrator", AdminGlyph, () => _opener.Open(page, elevated: true), Glance: "Open")
                : new ResultAction("Open", OpenGlyph, () => _opener.Open(page, elevated: false)),
        };
        if (!page.IsSettingsPage && !page.Admin)
            list.Add(new ResultAction("Run as administrator", AdminGlyph, () => _opener.Open(page, elevated: true),
                Shortcut: KeyChord.CtrlShiftEnter));
        var command = page.CommandLine;
        list.Add(new ResultAction(page.IsSettingsPage ? "Copy link" : "Copy command", CopyGlyph,
            () => { Actions.CopyText(command); return Task.CompletedTask; }, Detail: command, Flags: ActionFlags.NoUsage));
        return list;
    }
}
