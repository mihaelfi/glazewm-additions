namespace GlazeLauncher;

/// <summary>
/// The keyboard-shortcut cheat sheet as results (the Keys scope, <c>!</c>; ported from the older launcher's
/// <c>ShortcutProvider</c>): the launcher's global keys, GlazeWM's keybindings and binding modes in config order, then
/// the keys inside the launcher. Enter on a GlazeWM row runs its commands, so the list doubles as a command palette.
/// Keyword-only by default (<c>search.sectionSizes.keys</c> = 0): it shows nothing in All unless that size is raised.
/// </summary>
internal sealed class KeySearchProvider(
    SettingsStore? settings,
    Func<string, Task> runCommand,
    Func<string?>? launcherHotkey = null,
    KeyCatalogCache? cache = null,
    Func<IReadOnlyList<(string Title, string Keys)>>? pluginKeys = null) : IRefreshableSearchProvider, IAliasTargets
{
    public const string Glyph = "\uE765"; // keyboard
    private const string CopyGlyph = "\uE8C8";
    private const string WarningGlyph = "\uE7BA";
    private static readonly LauncherSettings Defaults = new();

    private readonly KeyCatalogCache _cache = cache ?? new KeyCatalogCache();

    private LauncherSettings Options => settings?.Current ?? Defaults;

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Key;
    public string SettingKey => ProviderSwitches.KeysKey;

    /// <summary>Checks the config's time and size on each open; parses it in the background only when it changed.</summary>
    public Task RefreshAsync(WmSnapshot snapshot)
    {
        var mode = Options.GlazeSignalMode;
        return Task.Run(() => _cache.Refresh(mode));
    }

    /// <summary>Every row in list order: the launcher's global keys, GlazeWM's, then the keys inside the launcher.</summary>
    internal IReadOnlyList<KeyEntry> Entries()
    {
        var launcher = KeyCatalog.LauncherKeys(Options, launcherHotkey?.Invoke(), pluginKeys?.Invoke());
        return
        [
            .. launcher.Where(e => e.Group != KeyCatalog.InsideGroup),
            .. _cache.Glaze,
            .. launcher.Where(e => e.Group == KeyCatalog.InsideGroup),
        ];
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Query.WorkspaceToken is not null) yield break;
        // Never on the All home screen; an empty "!" lists everything.
        if (context.IsHome && !context.ListAll) yield break;

        if (context.Scope == SearchScope.Keys && _cache.Error is { } error)
        {
            var path = _cache.Path;
            yield return new ProviderResult(new ResultItem
            {
                Id = "keys:error",
                Title = error,
                Subtitle = "The launcher's own keys are listed below",
                Glyph = WarningGlyph,
                UsageKey = "",
                Actions = _ =>
                [
                    new ResultAction("Fix the config, then open this list again", WarningGlyph, null, Flags: ActionFlags.Disabled),
                    new ResultAction("Copy path", CopyGlyph, () => Copy(path), Detail: path, Flags: ActionFlags.NoUsage),
                ],
            }, default, Pinned: true);
        }

        var entries = Entries();
        var terms = context.Terms;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var source = entry.Source;
            var plain = entry.Group.Length > 0 ? $"{source} · {entry.Group}" : source;
            var subtitle = plain;
            int? subtitleStart = null;
            int[]? fixedTitle = null;
            var match = default(TextMatch);
            var usageKey = $"key:{source}|{entry.KeysText}|{entry.CommandsText}";
            string? alias = null;
            if (!context.IsHome)
            {
                match = Fuzzy.Match(terms, entry.Title);
                var group = entry.Group.Length > 0 ? Lower(Fuzzy.Match(terms, entry.Group), 80) : default;
                var keys = Lower(Best(Fuzzy.Match(terms, entry.KeysText), Fuzzy.Match(terms, entry.KeysText.Replace('+', ' '))), 40);
                var command = entry.Commands.Count > 0 ? Lower(Fuzzy.Match(terms, entry.CommandsText), 60) : default;
                var from = Lower(Fuzzy.Match(terms, source), 100);
                if (keys.CompareTo(match) > 0) { match = keys; fixedTitle = []; }
                if (group.CompareTo(match) > 0) { match = group; fixedTitle = null; subtitleStart = source.Length + 3; }
                if (command.CompareTo(match) > 0)
                {
                    match = command;
                    fixedTitle = null;
                    subtitle = $"{source} · {entry.CommandsText}";
                    subtitleStart = source.Length + 3;
                }
                if (from.CompareTo(match) > 0) { match = from; fixedTitle = null; subtitle = plain; subtitleStart = 0; }
                match = context.WithAlias(usageKey, match, out alias);
                if (alias is not null) { fixedTitle = null; subtitle = plain; subtitleStart = null; }
                if (!match.Found) continue;
                // Loose matches only inside "!" (or with *), as for the other providers in All.
                if (context.Hides(match, subtitleStart is not null)) continue;
            }

            yield return new ProviderResult(new ResultItem
            {
                Id = $"key:{i}:{usageKey}",
                Title = entry.Title,
                Subtitle = subtitle,
                SubtitleMatchStart = subtitleStart,
                FixedTitleMatches = fixedTitle,
                Glyph = Glyph,
                Keys = entry.KeycapText,
                UsageKey = usageKey,
                MatchedAlias = alias,
                AliasKey = usageKey,
                Actions = _ => ActionsFor(entry),
            }, match,
            // The list order (a rank) when "!" is empty, instead of recency and A–Z.
            HomeSection: context.IsHome ? "Keys" : null, HomeRank: entries.Count - i);
        }
    }

    // ---- aliases (key:<source>|<keys>|<commands>: editing the binding in config.yaml leaves the alias without a target) ----

    public string? DescribeAlias(string key)
    {
        if (!key.StartsWith(AliasKinds.Key, StringComparison.Ordinal)) return null;
        foreach (var entry in Entries())
            if (key == $"key:{entry.Source}|{entry.KeysText}|{entry.CommandsText}") return $"{entry.Title} ({entry.KeysText})";
        return null;
    }

    /// <summary>The rows the query's aliases found, also in All where the cheat sheet is kept out by default.</summary>
    public IEnumerable<ProviderResult> AliasResults(SearchContext context)
    {
        if (!context.AliasHits.Keys.Any(k => k.StartsWith(AliasKinds.Key, StringComparison.Ordinal))) return [];
        return Search(context with { Scope = SearchScope.Keys }).Where(r => r.Item.MatchedAlias is not null).ToList();
    }

    private static TextMatch Lower(TextMatch match, double by) => match with { Score = match.Score - by };

    private static TextMatch Best(TextMatch a, TextMatch b) => a.CompareTo(b) >= 0 ? a : b;

    /// <summary>A GlazeWM row: Run (↵), Copy keys, Copy command. A launcher row: nothing to run, Copy keys.</summary>
    internal IReadOnlyList<ResultAction> ActionsFor(KeyEntry entry)
    {
        var keys = string.Join(", ", entry.Combos.Select(c => string.Join("+", c)));
        var copyKeys = new ResultAction("Copy keys", CopyGlyph, () => Copy(keys), Detail: keys, Flags: ActionFlags.NoUsage);
        if (entry.Commands.Count == 0)
            return [new ResultAction("Press the keys to use it", Glyph, null, Detail: "a launcher key", Flags: ActionFlags.Disabled), copyKeys];

        var commands = entry.CommandsText;
        return
        [
            // Back to the window that was in front first: GlazeWM's commands act on its focused window.
            new ResultAction("Run", Glyph, () => RunAsync(entry.Commands), Detail: commands, Flags: ActionFlags.RestoreFocus,
                Glance: "Run in GlazeWM"),
            copyKeys,
            new ResultAction("Copy command", CopyGlyph, () => Copy(commands), Detail: commands, Flags: ActionFlags.NoUsage),
        ];
    }

    /// <summary>Sends each command as the config has it (never adding quotes, which GlazeWM would keep), in order,
    /// stopping at the first one GlazeWM refuses.</summary>
    internal async Task RunAsync(IReadOnlyList<string> commands)
    {
        foreach (var command in commands)
        {
            Log.Info($"keys: running GlazeWM command '{command}'");
            try { await runCommand(command); }
            catch (Exception e)
            {
                Log.Info($"keys: command '{command}' failed: {e.Message}");
                return;
            }
        }
    }

    private static Task Copy(string text)
    {
        Actions.CopyText(text);
        return Task.CompletedTask;
    }
}
