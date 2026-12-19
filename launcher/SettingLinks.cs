namespace GlazeLauncher;

/// <summary>A jump to an existing settings control. A search never creates the window or changes a preference.</summary>
internal sealed record SettingLink(string Control, string Label, string? Description = null)
{
    public string Title => $"Launcher settings › {Label}";
    public string Id => $"setting:{Control}";
}

/// <summary>Shared by All, Commands, Help and the Settings search box. Only named settings or clear configuration
/// requests qualify. Searching every word of the longer UI descriptions here would drown ordinary results.</summary>
internal static class SettingLinks
{
    private static readonly Dictionary<string, SettingLink> Names = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SettingLink> Providers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SettingLink?> Prefixes = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Switch(SettingLink Link, string[] Names, Func<LauncherSettings, bool>? Read);
    private static readonly List<Switch> Switches = [];

    static SettingLinks()
    {
        foreach (var setting in SettingsIndex.All)
        {
            var names = setting.Names.Split('|');
            var link = new SettingLink(setting.Control, names[0], setting.Description);
            foreach (var name in names) Names.Add(name, link);
            foreach (var key in setting.Keys)
                if (key.Contains('.')) Names.TryAdd(key, link);
        }
        foreach (var (key, title, detail) in SettingsIndex.ProviderRows)
        {
            var link = new SettingLink($"provider:{key}", $"{title} provider", detail);
            Providers.Add(title, link);
            Providers.TryAdd(key, link);
            Names.Add(title + " provider", link);
        }
        Providers.Add("tab", Providers[ProviderSwitches.TabsKey]);
        Providers.Add("browser tab", Providers[ProviderSwitches.TabsKey]);
        Providers.Add("file", Providers[ProviderSwitches.FilesKey]);
        Names.Add("tab search", Providers[ProviderSwitches.TabsKey]);
        Names.Add("browser tab search", Providers[ProviderSwitches.TabsKey]);
        Names.Add("file search", Providers[ProviderSwitches.FilesKey]);

        // F1 can browse switches even when there is no noun yet. Clipboard has two controls for the same switch.
        foreach (var setting in SettingsIndex.All.Where(s => s.IsOn is not null || s.Control == "PresentOn"))
        {
            var names = setting.Names.Split('|');
            Switches.Add(new Switch(Names[names[0]], [.. names, .. setting.ExactNames ?? []], setting.IsOn));
        }
        foreach (var (key, title, _) in SettingsIndex.ProviderRows)
        {
            if (key == ProviderSwitches.ClipboardKey) continue;
            var link = Providers[key];
            var names = Names.Where(p => p.Value == link).Select(p => p.Key);
            Switches.Add(new Switch(link, [title, .. names], s => s.Search.Providers.IsOn(key)));
        }

        // Complete a partially typed name only if all completions lead to the same control.
        foreach (var (name, target) in Names)
        {
            if (name.Contains('.') || name.EndsWith(" provider", StringComparison.OrdinalIgnoreCase)) continue;
            for (int n = 3; n < name.Length; n++)
            {
                if (name[n - 1] == ' ') continue;
                string prefix = name[..n];
                if (!Prefixes.TryAdd(prefix, target) && Prefixes[prefix] != target) Prefixes[prefix] = null;
            }
        }
    }

    private static readonly string[] Requests =
    [
        "turn off ", "turn on ", "switch off ", "switch on ", "disable ", "enable ", "toggle ", "manage ",
        "configure ", "change ", "adjust ", "set up ", "launcher settings ", "settings for ", "settings ",
    ];
    private static readonly string[] Endings = [" settings", " preferences", " options", " off", " on"];
    private static readonly string[] Questions = ["how do i ", "how can i ", "how to ", "where can i "];

    private static string Normalize(string query)
    {
        var text = query.Trim().TrimEnd('?').ToLowerInvariant();
        if (text.Contains("  ", StringComparison.Ordinal)) text = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        foreach (var question in Questions)
            if (text.StartsWith(question, StringComparison.Ordinal))
            {
                text = text[question.Length..];
                break;
            }
        return text;
    }

    /// <summary>For a switch request in Help, keep already-set choices visible after the ones the user can change.
    /// The ordinary launcher still offers at most one link and needs a named destination.</summary>
    public static IEnumerable<(SettingLink Link, bool? On)> BrowseSwitches(string query, SettingLink? direct,
        LauncherSettings? settings, bool? presenting)
    {
        if (query.Length is < 3 or > 160) return [];
        if (CommandSearchProvider.PresentCommand.Words!.Contains(Normalize(query)))
            return [(Names["Present mode"], presenting)];
        string text = Normalize(query);
        foreach (var verb in Requests)
        {
            bool? desired = verb switch
            {
                "turn off " or "switch off " or "disable " => false,
                "turn on " or "switch on " or "enable " => true,
                _ => null,
            };
            if (desired is null || !(text == verb.TrimEnd() || text.StartsWith(verb, StringComparison.Ordinal))) continue;
            string rest = text.Length < verb.Length ? "" : text[verb.Length..];
            if (rest.StartsWith("the ", StringComparison.Ordinal)) rest = rest[4..];
            var terms = new SearchTerms(rest);
            return Switches.Where(s => rest.Length == 0 || s.Link == direct ||
                    s.Names.Any(n => Fuzzy.Match(terms, n, subsequence: false).Quality >= MatchQuality.Words))
                .Select(s => (s.Link, On: s.Read is null ? presenting : settings is null ? null : (bool?)s.Read(settings)))
                .OrderByDescending(s => s.Link == direct)
                .ThenBy(s => s.On == desired)
                .ThenBy(s => s.Link.Control switch
                {
                    "PreviewOn" => 0, "FocusBorderOn" => 1, "PresentOn" => 2, "ProjectsOn" => 3, "HomeHints" => 4, _ => 5,
                })
                .ThenBy(s => s.Link.Label, StringComparer.OrdinalIgnoreCase);
        }
        return [];
    }

    public static SettingLink? Find(string query, Func<IReadOnlyList<PluginStatus>>? plugins = null)
    {
        if (query.Length is < 4 or > 160) return null;
        var text = Normalize(query);
        if (text is "windows settings" or "windows options" or "windows preferences"
            or "turn off" or "turn on" or "switch off" or "switch on" or "enable" or "disable") return null;
        bool request = false;
        foreach (var start in Requests)
            if (text.StartsWith(start, StringComparison.Ordinal))
            {
                text = text[start.Length..].TrimStart();
                request = true;
                break;
            }
        foreach (var end in Endings)
            if (text.EndsWith(end, StringComparison.Ordinal))
            {
                text = text[..^end.Length].TrimEnd();
                if (end is " off" or " on")
                {
                    if (text.StartsWith("turn ", StringComparison.Ordinal)) text = text[5..];
                    else if (text.StartsWith("switch ", StringComparison.Ordinal)) text = text[7..];
                }
                request = true;
                break;
            }
        if (text.StartsWith("the ", StringComparison.Ordinal)) text = text[4..];

        var link = Names.GetValueOrDefault(text);
        if (link is null && Providers.TryGetValue(text, out var provider)) return request ? provider : null;
        if (link is null && (request || text.Contains(' '))) link = Prefixes.GetValueOrDefault(text);
        if (link is not null)
        {
            // Keep existing commands and workflows primary. "Recent windows settings" still finds its switch.
            if (!request && (link.Control is "PresentOn" or "WindowRecent" or "ClipboardOn" or "WindowRunAsAdmin"
                or "FrontWindowOn" || text is "extensions" or "hotkey" or "learning" or "animations"
                or "tab search" or "file search" or "browser tab search")) return null;
            return link;
        }
        if (request && text.EndsWith(" search", StringComparison.Ordinal) && Providers.TryGetValue(text[..^7], out var search))
            return search;
        if (plugins is not null && (text.EndsWith(" plugin", StringComparison.Ordinal) || text.StartsWith("plugin ", StringComparison.Ordinal)))
        {
            var name = text.StartsWith("plugin ", StringComparison.Ordinal) ? text[7..] : text[..^7];
            var matches = plugins().Where(p => p.Id.Equals(name, StringComparison.OrdinalIgnoreCase)
                || p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (matches.Count == 1) return new SettingLink("plugin:" + matches[0].Id, matches[0].Name + " plugin");
        }
        return null;
    }
}
