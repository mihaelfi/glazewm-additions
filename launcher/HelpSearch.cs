namespace GlazeLauncher;

/// <summary>
/// Help's rows (roadmap D3): the feature catalog searched by plain words, punctuation kept literal, never sent to the
/// search providers. An empty box lists Keyboard shortcuts, a few features for what's selected, then every feature by
/// area. Pure: the window renders the rows and prepares a row's route on Enter.
/// </summary>
internal static class HelpSearch
{
    public const string KeysRowId = "help:keys", RowPrefix = "help:";

    private static readonly Dictionary<FeatureCategory, (string Name, string Glyph)> Areas = new()
    {
        [FeatureCategory.Windows] = ("Windows", "\uE737"),
        [FeatureCategory.Workspaces] = ("Workspaces", Glyphs.Move),
        [FeatureCategory.Search] = ("Search and results", "\uE721"),
        [FeatureCategory.Files] = ("Files and folders", Glyphs.Folder),
        [FeatureCategory.Browser] = ("Browser", Glyphs.Web),
        [FeatureCategory.Clipboard] = ("Clipboard", "\uE77F"),
        [FeatureCategory.Settings] = ("Settings", "\uE713"),
        [FeatureCategory.Bar] = ("The bar", "\uE9D9"),
        [FeatureCategory.Keys] = ("Keys", "\uE765"),
        [FeatureCategory.Plugins] = ("Plugins", "\uEA86"),
    };

    /// <summary>The features that fit what was selected when Help opened (a window: its actions; a file: the file ones).</summary>
    private static IEnumerable<string> SuggestedFor(ResultKind? kind) => kind switch
    {
        ResultKind.Window => ["window.bring", "window.move", "window.close", "search.actions"],
        ResultKind.App => ["app.new", "workspace.launch", "app.admin", "search.alias"],
        ResultKind.File or ResultKind.Path or ResultKind.Shortcut => ["file.location", "file.copy", "file.handler", "workspace.launch"],
        ResultKind.Tab or ResultKind.ExplorerTab or ResultKind.Favorite => ["tab.find", "workspace.launch", "search.alias"],
        ResultKind.Clipboard => ["clipboard.plain", "search.forget"],
        _ => ["window.move", "workspace.launch", "file.extension", "search.alias"],
    };

    public static List<ResultItem> Rows(IReadOnlyList<FeatureDefinition> features, FeatureContext context, string text, ResultKind? selected)
    {
        var rows = new List<ResultItem>();
        var typed = text.Trim();
        if (typed.Length == 0)
        {
            rows.Add(KeysRow());
            var byId = features.ToDictionary(f => f.Id);
            var suggested = SuggestedFor(selected).Select(id => byId.GetValueOrDefault(id)).OfType<FeatureDefinition>()
                .Where(f => f.StateIn(context).State != FeatureState.Disabled).Take(4).ToList();
            if (suggested.Count > 0) rows.AddRange([ResultItem.Header("Suggested"), .. suggested.Select(f => Row(f, context))]);
            foreach (var group in features.GroupBy(f => f.Category))
                rows.AddRange([ResultItem.Header(Areas[group.Key].Name), .. group.Select(f => Row(f, context))]);
            return rows;
        }

        // Everyday words first (roadmap S2: verbs, objects, phrases), then what the plain-word search finds besides.
        var (found, keys) = WordSearch(features, typed);
        if (keys) rows.Add(KeysRow());
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in FeatureMatcher.For(features).Match(typed, selected, typos: true).Ranked)
            if (listed.Add(match.Feature.Id)) rows.Add(Row(match.Feature, context));
        foreach (var feature in found)
            if (listed.Add(feature.Id)) rows.Add(Row(feature, context));
        return rows;
    }

    /// <summary>
    /// The plain-word search (roadmap D3): the typed words in any order against the title, the summary, the words people
    /// use and the examples ("#", "??" and "*" are just characters here), best first; <c>Keys</c>: the Keyboard shortcuts
    /// row matches too. Also the baseline the feature-search benchmark compares with.
    /// </summary>
    public static (List<FeatureDefinition> Features, bool Keys) WordSearch(IReadOnlyList<FeatureDefinition> features, string typed)
    {
        var terms = new SearchTerms(typed.Trim().ToLowerInvariant(), loose: true);
        var hits = new List<(FeatureDefinition Feature, TextMatch Match, int Order)>();
        for (int i = 0; i < features.Count; i++)
        {
            var f = features[i];
            var best = Fuzzy.Match(terms, f.Title);
            foreach (var (field, penalty) in new[] { (f.Summary, 20), (string.Join(" ", f.Terms), 30), (string.Join(" ", f.Examples), 40) })
            {
                var m = Fuzzy.Match(terms, field, subsequence: false);
                m = m with { Score = m.Score - penalty };
                if (m.CompareTo(best) > 0) best = m;
            }
            if (best.Quality > MatchQuality.Subsequence) hits.Add((f, best, i));
        }
        var keys = Fuzzy.Match(terms, "keyboard shortcuts keys hotkeys cheat sheet", subsequence: false);
        return ([.. hits.OrderByDescending(h => h.Match.Quality).ThenByDescending(h => h.Match.Score).ThenBy(h => h.Order)
            .Select(h => h.Feature)], keys.Quality > MatchQuality.Subsequence);
    }

    /// <summary>The first row: the full key list (<c>!</c>).</summary>
    public static ResultItem KeysRow() => new()
    {
        Id = KeysRowId,
        Title = "Keyboard shortcuts",
        Subtitle = "Every key of GlazeWM and the launcher, searchable · also ! in the search box",
        Glyph = "\uE765",
        UsageKey = "",
        Keys = "!",
        Actions = _ => [],
    };

    private static ResultItem Row(FeatureDefinition feature, FeatureContext context)
    {
        var (state, why) = feature.StateIn(context);
        var example = feature.Examples[0];
        var subtitle = state == FeatureState.Disabled ? why ?? "Not available now"
            : feature.Route is FeatureRoute.Instructions { Steps: var steps } ? string.Join(" › ", steps)
            : state == FeatureState.NeedsContext ? $"{feature.Summary} · {why}" : $"{feature.Summary} · {example}";
        return new ResultItem
        {
            Id = RowPrefix + feature.Id,
            Title = feature.Title,
            Subtitle = subtitle,
            Glyph = Areas[feature.Category].Glyph,
            UsageKey = "",
            Keys = feature.Keys ?? "",
            Actions = _ => [],
        };
    }

    /// <summary>What Enter on a row does, for the footer and the row's hint.</summary>
    public static string Verb(FeatureDefinition feature, FeatureState state) => state == FeatureState.Disabled
        ? feature.Route is FeatureRoute.LauncherSetting ? "Open the setting" : "Not available now"
        : feature.Route switch
        {
            FeatureRoute.Scope => "Go there",
            FeatureRoute.FrontActions => "Show this window's actions",
            FeatureRoute.ResultActions => "Show the actions",
            FeatureRoute.LauncherSetting => "Open the setting",
            FeatureRoute.Keys => "Show the keys",
            _ => "Follow the steps",
        };
}
