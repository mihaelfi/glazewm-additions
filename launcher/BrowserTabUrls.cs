using Microsoft.Data.Sqlite;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher;

/// <summary>A background tab's URL guessed from History.</summary>
/// <param name="Url">The most recently visited page with the tab's exact title.</param>
/// <param name="Pages">How many different pages have that title (1–3); 2 or more, or several open tabs with the title,
/// make it <see cref="Ambiguous"/>.</param>
internal sealed record InferredUrl(string Url, int Pages, bool SharedTitle = false)
{
    public bool Ambiguous => Pages > 1 || SharedTitle;
}

/// <summary>
/// URLs of background tabs, which UI Automation doesn't give (only the active tab's address bar has one): each tab's
/// exact title is looked up in its profile's <c>History</c> (every profile of the browser when the window's profile is
/// unknown), and the most recently visited page with that title is taken. A title shared by 4 or more pages ("Inbox",
/// "Home") gives nothing; the browser's own pages (<c>edge://</c>, <c>chrome://</c>) never count; private windows are never
/// looked up (their pages aren't in History, so a match would be another session's page). History is read from the
/// private copies favorites use (<see cref="DatabaseCopies"/>, <c>cache\favorites\</c>: at most once a minute, only when
/// the browser wrote it), so a tab newer than the copy has no URL until the next copy. Blocking: call it on a pool thread.
/// </summary>
internal sealed class TabUrls(DatabaseCopies copies)
{
    /// <summary>A title with this many different pages or more is too common to guess from.</summary>
    public const int TooCommon = 4;
    private const int RowsPerTitle = 8;
    private static readonly string[] Databases = ["History"];

    private readonly object _gate = new();
    /// <summary>Per profile copy: the pages per title already looked up (cleared when the copy is refreshed).</summary>
    private readonly Dictionary<(string Browser, string Profile), Dictionary<string, List<(string Url, long Visit)>>> _byProfile = [];

    /// <summary>The guess for each background tab that has one, by <see cref="Key"/>.</summary>
    public Dictionary<string, InferredUrl> For(IReadOnlyList<BrowserTab> tabs, IReadOnlyList<BrowserProfile> browsers)
    {
        var result = new Dictionary<string, InferredUrl>(StringComparer.Ordinal);
        var wanted = tabs.Where(tab => !tab.IsActive || tab.Url is null).Where(tab => !tab.IsPrivate).ToList();
        if (wanted.Count == 0) return result;

        // Two open tabs with the same title in the same profile can't be told apart.
        var shared = wanted.GroupBy(tab => (tab.Host.ProcessName.ToLowerInvariant(), tab.Profile?.Directory, tab.Title))
            .Where(group => group.Count() > 1).SelectMany(group => group).ToHashSet();

        lock (_gate)
        lock (copies.ReadGate)
        {
            // Which profiles each tab is looked up in, then each profile's missing titles in one connection.
            var lookups = new List<(BrowserTab Tab, BrowserProfile Browser, IReadOnlyList<string> Profiles)>();
            var needed = new Dictionary<(BrowserProfile Browser, string Profile), HashSet<string>>();
            foreach (var tab in wanted)
            {
                if (BrowserProfile.For(tab.Host.ProcessName, browsers) is not { UserDataDirectory: { } userData } browser) continue;
                IReadOnlyList<string> profiles = tab.Profile?.Directory is { } known ? [known] : BrowserData.ProfileDirectories(userData);
                lookups.Add((tab, browser, profiles));
                foreach (var profile in profiles)
                {
                    if (!needed.TryGetValue((browser, profile), out var titles)) needed[(browser, profile)] = titles = new(StringComparer.Ordinal);
                    titles.Add(tab.Title);
                }
            }
            foreach (var ((browser, profile), titles) in needed) Load(browser, profile, titles);

            foreach (var (tab, browser, profiles) in lookups)
            {
                var rows = new List<(string Url, long Visit)>();
                foreach (var profile in profiles)
                    if (_byProfile.TryGetValue((browser.Name, profile), out var known) && known.TryGetValue(tab.Title, out var pages))
                        rows.AddRange(pages);
                if (Decide(rows) is { } guess) result[Key(tab)] = shared.Contains(tab) ? guess with { SharedTitle = true } : guess;
            }
        }
        return result;
    }

    /// <summary>The cache key of a tab: its window, runtime ID and title (a guess never outlives the title it was made for).</summary>
    public static string Key(BrowserTab tab) => $"{tab.Host.Id}:{tab.RuntimeId}:{tab.Title}";

    /// <summary>Forgets what was looked up (the setting turned off); the copies stay for favorites until they go too.</summary>
    public void Clear()
    {
        lock (_gate) _byProfile.Clear();
    }

    /// <summary>The guess from History's pages with the title (any order): the newest web page; null when there's none or
    /// <see cref="TooCommon"/> pages or more share the title.</summary>
    internal static InferredUrl? Decide(IEnumerable<(string Url, long Visit)> rows)
    {
        var pages = rows.Where(row => IsWebPage(row.Url)).OrderByDescending(row => row.Visit).ToList();
        if (pages.Count == 0) return null;
        int distinct = pages.Select(row => UrlMatch.Normalize(row.Url)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return distinct >= TooCommon ? null : new InferredUrl(pages[0].Url, distinct);
    }

    private static bool IsWebPage(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Looks up the titles not known yet for the profile's current History copy (all of them again after the copy
    /// was refreshed), in one connection.</summary>
    private void Load(BrowserProfile browser, string profile, IReadOnlyCollection<string> titles)
    {
        var key = (browser.Name, profile);
        if (copies.Refresh(browser, profile, Databases, out bool refreshed) is not { } folder
            || Path.Combine(folder, "History") is var history && !File.Exists(history))
        {
            _byProfile.Remove(key);
            return;
        }
        if (refreshed || !_byProfile.TryGetValue(key, out var known)) _byProfile[key] = known = new(StringComparer.Ordinal);
        var missing = titles.Where(title => !known.ContainsKey(title)).ToList();
        if (missing.Count == 0) return;
        try
        {
            foreach (var (title, pages) in Query(history, missing)) known[title] = pages;
        }
        catch (SqliteException e)
        {
            // A copy taken mid-write can be unreadable; the next copy (a minute later at most) is tried again.
            Log.Info($"tab urls: reading {browser.Name} {profile} history failed: {e.Message}");
            _byProfile.Remove(key);
        }
    }

    /// <summary>The pages with exactly each title in one History database, newest first.</summary>
    internal static Dictionary<string, List<(string Url, long Visit)>> Query(string historyPath, IEnumerable<string> titles)
    {
        // Our own copy, so read-write: a copied hot journal is rolled back instead of failing the open.
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = historyPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT url, last_visit_time FROM urls WHERE title = $title ORDER BY last_visit_time DESC LIMIT {RowsPerTitle}";
        var parameter = command.Parameters.Add("$title", SqliteType.Text);
        var result = new Dictionary<string, List<(string, long)>>(StringComparer.Ordinal);
        foreach (var title in titles.Distinct(StringComparer.Ordinal))
        {
            parameter.Value = title;
            var rows = result[title] = [];
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (!reader.IsDBNull(0)) rows.Add((reader.GetString(0), reader.IsDBNull(1) ? 0 : reader.GetInt64(1)));
        }
        return result;
    }
}
