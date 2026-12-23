namespace GlazeLauncher;

/// <summary>
/// The numbers behind the learned result order (<see cref="UsageStore"/>, <see cref="SearchEngine"/>): how fast each kind
/// of result is forgotten, which kinds are learned at all, the boost's shape and limits, and the salted key hash.
/// </summary>
internal static class Ranking
{
    /// <summary>The longest stored query: what you type first is what you'll type again.</summary>
    public const int MaxQueryLength = 12;
    /// <summary>Half-life of a query → choice pair.</summary>
    public const double QueryHalfLifeDays = 21;
    /// <summary>Half-life of a group row (an app's windows, a site's tabs): steadier than the items in it.</summary>
    public const double GroupHalfLifeDays = 14;
    /// <summary>The whole learned boost never exceeds this: inside one match tier it can pass ~30 points of match and
    /// provider priority, never a better tier (the comparator puts the tier first).</summary>
    public const double MaxBoost = 30;
    public const double ItemWeight = 12, WorkspaceWeight = 6, QueryWeight = 25, QueryScale = 3;
    /// <summary>A pick shown first counts 1; one the user had to move down to counts more, so the top row doesn't win
    /// just because it was on top.</summary>
    public const double TopCredit = 1.0, LowerCredit = 1.5;
    /// <summary>Picks of the same item for exactly the same text that put it first for that text.</summary>
    public const int LatchPicks = 3;
    /// <summary>A latch also needs its pair still this strong (3 picks fade below it after about a month).</summary>
    public const double LatchMinScore = 1.0;
    /// <summary>A challenger must lead the previous top by more than this to replace it while typing.</summary>
    public const double StableLead = 3;
    /// <summary>Below this a score ranks nothing: not kept.</summary>
    public const double ForgetBelow = 0.01;
    /// <summary>Kp: the median of this many best scores of a kind.</summary>
    public const int TypicalOf = 20;
    /// <summary>The pick log keeps this many days and rows.</summary>
    public const int LogDays = 90, LogRows = 50_000;
    /// <summary>At most this many query → choice pairs are kept: past it, the weakest (by decayed score; pins never) are
    /// dropped when the store loads or saves.</summary>
    public const int MaxPairs = 5_000;

    /// <summary>x/(1+x): 0 at 0, ½ at 1, never 1.</summary>
    public static double Saturate(double x) => x <= 0 ? 0 : x / (1 + x);

    /// <summary>A score <paramref name="score"/> set at <paramref name="lastTicks"/>, halved every
    /// <paramref name="halfLifeDays"/> days until <paramref name="now"/>.</summary>
    public static double Decayed(double score, long lastTicks, DateTime now, double halfLifeDays)
    {
        double days = (now.Ticks - lastTicks) / (double)TimeSpan.TicksPerDay;
        return days <= 0 ? score : score * Math.Pow(0.5, days / halfLifeDays);
    }

    /// <summary>How much a stored query q' counts while <paramref name="typed"/> is typed: 1 for the same text,
    /// √(|t|/|q'|) for a longer one it starts, ½ for a shorter one that starts it, else 0.</summary>
    public static double QueryWeightFor(string typed, string stored)
    {
        if (typed.Length == 0 || stored.Length == 0) return 0;
        if (stored.Length == typed.Length) return stored == typed ? 1 : 0;
        if (stored.Length > typed.Length)
            return stored.StartsWith(typed, StringComparison.Ordinal) ? Math.Sqrt(typed.Length / (double)stored.Length) : 0;
        return typed.StartsWith(stored, StringComparison.Ordinal) ? 0.5 : 0;
    }

    /// <summary>The readable prefix only (never use it alone as a pin or latch identity): lower case, trimmed, its first <see cref="MaxQueryLength"/> characters.</summary>
    public static string QueryKey(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant();
        return t.Length > MaxQueryLength ? t[..MaxQueryLength].TrimEnd() : t;
    }

    /// <summary>Kinds whose picks are never learned for a query nor logged: what was copied, computed or stored in a
    /// variable (and what was typed to find it) stays out of the files.</summary>
    public static bool IsPrivate(ResultKind kind) =>
        kind is ResultKind.Clipboard or ResultKind.Calculation or ResultKind.Env or ResultKind.RecentSearch or ResultKind.Process;

    public static bool IsPrivate(SearchScope scope) =>
        scope is SearchScope.Clipboard or SearchScope.Calculator or SearchScope.Env or SearchScope.RecentSearches or SearchScope.Processes;

    /// <summary>Half-life of an item's score by its kind: steady things (apps, commands) are remembered for weeks, files
    /// for two, windows and tabs (their titles keep changing) for two days, with their group behind them.</summary>
    public static double HalfLifeDays(ResultKind kind) => kind switch
    {
        ResultKind.Window or ResultKind.Tab => 2,
        ResultKind.File or ResultKind.Path or ResultKind.ExplorerTab => 14,
        _ => 30,
    };

    /// <summary>The kind a usage key belongs to, from its prefix (for rows from <c>usage.json</c> and items the engine
    /// didn't rank); <see cref="ResultKind.App"/> when unknown.</summary>
    public static ResultKind KindOf(string key)
    {
        int colon = key.IndexOf(':');
        var prefix = colon < 0 ? key : key[..colon];
        return prefix switch
        {
            "app" => ResultKind.App,
            "cmd" => ResultKind.Command,
            "set" => ResultKind.Setting,
            "win" => ResultKind.Window,
            "tab" or "site" or "browser-tabs" => ResultKind.Tab,
            "explorer-tab" or "explorer-tabs" => ResultKind.ExplorerTab,
            "path" => ResultKind.File,
            "fav" => ResultKind.Favorite,
            "shortcut" => ResultKind.Shortcut,
            "clip" => ResultKind.Clipboard,
            "calc" => ResultKind.Calculation,
            "env" => ResultKind.Env,
            "key" => ResultKind.Key,
            _ => ResultKind.App,
        };
    }

    /// <summary>A key that stands for a group of items (all of an app's windows, a browser's or site's tabs, all
    /// Explorer tabs) rather than one item: what windows and tabs used before they had items of their own.</summary>
    public static bool IsGroupKey(string key) =>
        key.StartsWith("site:", StringComparison.Ordinal)
        || key.StartsWith("browser-tabs:", StringComparison.Ordinal)
        || key == ExplorerTabSearchProvider.UsageKey
        || key.StartsWith("win:", StringComparison.Ordinal) && !key.Contains('|');

    /// <summary>Half-life for a stored key: <see cref="GroupHalfLifeDays"/> for a group, else by kind.</summary>
    public static double HalfLifeFor(string key, ResultKind kind) => IsGroupKey(key) ? GroupHalfLifeDays : HalfLifeDays(kind);

    // The profile identifier may be case-sensitive. Keep route fragments and treat
    // addresses read without a scheme like the browser's https address.
    public static (string? Item, string? Group) ProfileTabKeys(string browser, string profile, string? url, string title)
    {
        string owner = browser.ToLowerInvariant() + "|" + profile.Length + ":" + profile + "|";
        string? address = string.IsNullOrWhiteSpace(url) ? null : url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url;
        string page = address is null ? "title:" + title : "url:" + address;
        string site = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : "";
        return ("tab:" + Opaque(owner + page), "site:" + Opaque(owner + site));
    }

    internal static string Opaque(string value) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    /// <summary>FNV-1a 64 over the salt then the key's UTF-16 units: item keys in the query memory and the pick log are
    /// stored as this, not as text. It hides paths and titles from a casual look at the file; it isn't a security
    /// boundary (the salt is in the same file).</summary>
    public static long Hash(long salt, string key)
    {
        const ulong prime = 1099511628211;
        ulong h = 14695981039346656037;
        for (int i = 0; i < 8; i++)
        {
            h ^= (byte)(salt >> (8 * i));
            h *= prime;
        }
        foreach (char c in key)
        {
            h ^= (byte)c;
            h *= prime;
            h ^= (byte)(c >> 8);
            h *= prime;
        }
        return (long)h;
    }
}
