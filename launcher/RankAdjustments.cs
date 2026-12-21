using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlazeLauncher;

/// <summary>One result the user ranked lower or higher (<c>search.rankAdjustments</c>, <see cref="RankAdjustments"/>).</summary>
internal sealed class RankAdjustment
{
    /// <summary>What it applies to (<see cref="RankAdjustments.KeyFor"/>): an item key, an app's windows, a site's tabs.</summary>
    public string Key { get; set; } = "";
    /// <summary>The name the settings page shows ("Outlook", "msedge windows", "example.com tabs · Edge").</summary>
    public string Title { get; set; } = "";
    /// <summary>The kind of result it was set on ("App", "Tab"…), for the settings page.</summary>
    public string Kind { get; set; } = "";
    /// <summary>−8…+8 without 0: ±1…±7 match levels down or up, −8 always last, +8 always first.</summary>
    public int Steps { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>
/// Ranking adjustments: the user moves a result down or up by whole match levels instead of excluding it. Ranking compares
/// the match level (exact, whole word, word start …) before any score, so points alone couldn't put an exact "Outlook" app
/// below "Mail - … - Outlook": a step can. A result with <see cref="Steps"/> −1 ranks below everything that matches one level
/// worse than it (+1 above everything one level better); −8 puts it after every other match, +8 before every other (only a
/// pin for the typed text beats it). Applied to typed searches in All and the scopes, not the home screen, an empty scope or
/// an explicit <c>sort:</c>. A window counts as its app's windows and a tab as its site's tabs in that browser profile,
/// since their titles and addresses keep changing. Kept in settings.json, so resetting the learned order leaves them.
/// </summary>
internal static class RankAdjustments
{
    public const int Max = 8, MaxEntries = 500;

    public static bool IsLast(int steps) => steps <= -Max;
    public static bool IsFirst(int steps) => steps >= Max;

    /// <summary>What an adjustment of <paramref name="item"/> is saved under; null when it can't have one (private, a
    /// header, a hint, a row without history).</summary>
    public static string? KeyFor(ResultItem item)
    {
        if (item.NoHistory || item.IsHeader || item.IsHint || item.ScopeLink is not null || item.UsageKey.Length == 0) return null;
        var kind = item.Kind ?? Ranking.KindOf(item.UsageKey);
        if (Ranking.IsPrivate(kind)) return null;
        if (item.AdjustKey is { Length: > 0 } own) return own;
        return kind == ResultKind.Window ? item.GroupKey ?? item.UsageKey : item.ItemKey;
    }

    /// <summary>The name the settings list shows for <paramref name="item"/>'s adjustment.</summary>
    public static string LabelFor(ResultItem item) =>
        item.AdjustLabel is { Length: > 0 } own ? own
        : item.Kind == ResultKind.Window && item.UsageKey.StartsWith("win:", StringComparison.Ordinal) ? item.UsageKey[4..] + " windows"
        : item.AliasTitle ?? item.Title;

    /// <summary>Does it apply to more than the row itself ("every msedge window")? Said in the action's detail.</summary>
    public static string? Scope(ResultItem item) =>
        item.AdjustLabel is { Length: > 0 } own ? own
        : item.Kind == ResultKind.Window && item.UsageKey.StartsWith("win:", StringComparison.Ordinal) ? "all " + item.UsageKey[4..] + " windows"
        : null;

    /// <summary>A tab's adjustment key and label: the site in that browser profile when the page is known, else the
    /// tab's own key (<paramref name="fallback"/>).</summary>
    public static (string? Key, string? Label) ForTab(string browser, string profile, string? page, string title, string browserName,
        string? fallback)
    {
        var (_, site) = Ranking.ProfileTabKeys(browser, profile, page, title);
        var address = string.IsNullOrWhiteSpace(page) ? null : page.Contains("://", StringComparison.Ordinal) ? page : "https://" + page;
        var host = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : "";
        return host.Length > 0 ? (site, $"{host} tabs · {browserName}") : (fallback, null);
    }

    public static int Clamp(int steps) => Math.Clamp(steps, -Max, Max);

    /// <summary>"2 levels lower", "Always last"…; null for 0.</summary>
    public static string? Describe(int steps) => steps switch
    {
        0 => null,
        <= -Max => "Always last",
        >= Max => "Always first",
        -1 => "1 level lower",
        1 => "1 level higher",
        < 0 => $"{-steps} levels lower",
        _ => $"{steps} levels higher",
    };

    /// <summary>The note the row's tooltip and Ctrl+K › Ranking add.</summary>
    public static string? Note(int steps) => Describe(steps) is { } text ? $"{text} (your ranking setting)" : null;

    /// <summary>Drops empty keys, zero and repeated entries and clamps the steps (a hand edit).</summary>
    public static List<RankAdjustment> Clean(List<RankAdjustment>? list) =>
        (list ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Key) && a.Steps != 0)
            .Select(a =>
            {
                a.Key = a.Key.Trim();
                a.Title ??= "";
                a.Kind ??= "";
                a.Steps = Clamp(a.Steps);
                return a;
            })
            .DistinctBy(a => a.Key, StringComparer.Ordinal).Take(MaxEntries).ToList();

    /// <summary>Sets <paramref name="key"/>'s steps (0 removes it), keeping its place in the list.</summary>
    public static void Set(List<RankAdjustment> list, string key, int steps, string title, string kind)
    {
        steps = Clamp(steps);
        int at = list.FindIndex(a => a.Key == key);
        if (steps == 0)
        {
            if (at >= 0) list.RemoveAt(at);
            return;
        }
        if (at >= 0)
        {
            list[at].Steps = steps;
            if (title.Length > 0) list[at].Title = title;
            return;
        }
        if (list.Count >= MaxEntries) list.RemoveAt(0);
        list.Add(new RankAdjustment { Key = key, Title = title, Kind = kind, Steps = steps });
    }

    /// <summary>The kind name saved with an adjustment.</summary>
    public static string KindName(ResultItem item) => item.Kind is { } kind
        ? PluginKinds.IsPlugin(kind) ? item.Target == ResultTarget.Tab ? nameof(ResultKind.Tab) : "Plugin" : kind.ToString()
        : "";
}

/// <summary>The adjustments by key, built once per settings object (settings are replaced, never changed, on save).</summary>
internal sealed class RankAdjustmentIndex
{
    private sealed record Built(List<RankAdjustment>? Source, Dictionary<string, int> Steps);
    private Built? _built;

    public Dictionary<string, int> For(List<RankAdjustment>? list)
    {
        var built = Volatile.Read(ref _built);
        if (built is not null && ReferenceEquals(built.Source, list)) return built.Steps;
        var steps = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var a in list ?? []) if (a.Steps != 0 && a.Key.Length > 0) steps[a.Key] = RankAdjustments.Clamp(a.Steps);
        Volatile.Write(ref _built, new Built(list, steps));
        return steps;
    }
}
