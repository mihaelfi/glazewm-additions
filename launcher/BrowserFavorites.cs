using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlazeLauncher;

/// <summary>A bookmark from one of the folders named in <c>favorites.folders</c>.</summary>
/// <param name="Subfolder">Where it is below the matched folder ("Docs › API"); empty when directly in it.</param>
/// <param name="ProfileDirectory">The browser profile's folder ("Default", "Profile 1"), for <c>--profile-directory</c>.</param>
/// <param name="ProfileName">The name the browser shows for that profile ("Work").</param>
internal sealed record Favorite(string Name, string Url, string Subfolder, BrowserProfile Browser, string ProfileDirectory, string ProfileName)
{
    /// <summary>The result's stable ID, for frecency and aliases.</summary>
    public string Key => $"fav:{Browser.Name}|{ProfileDirectory}|{Url}";
}

/// <summary>
/// Browser favorites (from the older launcher's <c>ChromiumFavorites</c>): the bookmarks inside folders with one of the
/// configured names, at any depth and including their subfolders, from the <c>Bookmarks</c> file of every profile of
/// every browser in the table. A file is parsed again only when it or the folder list changes. Blocking: the provider
/// calls it on a pool thread.
/// </summary>
internal sealed class BrowserFavorites
{
    private sealed record Cached(DateTime Stamp, string Folders, string ProfileName, IReadOnlyList<Favorite> Items);

    private readonly object _gate = new();
    private readonly Dictionary<string, Cached> _cache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Favorite> Load(IReadOnlyList<BrowserProfile> browsers, IReadOnlyList<string> folders)
    {
        if (folders.Count == 0) return [];
        var folderKey = string.Join('\n', folders);
        var result = new List<Favorite>();
        foreach (var browser in browsers)
        {
            if (browser.UserDataDirectory is not { } userData || !Directory.Exists(userData)) continue;
            foreach (var profile in BrowserData.Profiles(userData))
            {
                var path = Path.Combine(userData, profile.Directory, "Bookmarks");
                DateTime stamp;
                try
                {
                    if (!File.Exists(path)) continue;
                    stamp = File.GetLastWriteTimeUtc(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

                var key = $"{browser.Name}|{path}";
                lock (_gate)
                {
                    if (_cache.TryGetValue(key, out var cached) && cached.Stamp == stamp && cached.Folders == folderKey
                        && cached.ProfileName == profile.Name)
                    {
                        result.AddRange(cached.Items);
                        continue;
                    }
                }

                try
                {
                    string json;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                        json = reader.ReadToEnd();
                    var items = Parse(json, folders, browser, profile);
                    lock (_gate) _cache[key] = new Cached(stamp, folderKey, profile.Name, items);
                    result.AddRange(items);
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                {
                    Log.Info($"favorites: reading {browser.Name} {profile.Directory} bookmarks failed: {e.Message}");
                }
            }
        }
        return result;
    }

    /// <summary>The bookmarks inside the named folders (trimmed, any case), in the file's order. A page bookmarked twice
    /// counts once; bookmarklets (<c>javascript:</c>) and anything that isn't an absolute URL are skipped.</summary>
    internal static List<Favorite> Parse(string bookmarksJson, IReadOnlyCollection<string> folders, BrowserProfile browser,
        BrowserProfileFolder profile)
    {
        var favorites = new List<Favorite>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(bookmarksJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object)
            return favorites;

        foreach (var root in roots.EnumerateObject())
            if (root.Value.ValueKind == JsonValueKind.Object) Walk(root.Value, selectedPath: null);
        return favorites;

        // selectedPath: null outside a selected folder, else the path below the selected folder ("" directly in it).
        void Walk(JsonElement node, string? selectedPath)
        {
            var name = Text(node, "name").Trim();
            switch (Text(node, "type"))
            {
                case "url":
                    if (selectedPath is not null && Text(node, "url").Trim() is { Length: > 0 } url && IsOpenable(url) && seen.Add(url))
                        favorites.Add(new Favorite(name.Length > 0 ? name : UrlMatch.WithoutScheme(url), url, selectedPath, browser,
                            profile.Directory, profile.Name));
                    return;
                case "folder":
                    string? path = selectedPath is not null
                        ? (selectedPath.Length == 0 ? name : $"{selectedPath} › {name}")
                        : folders.Any(folder => string.Equals(folder.Trim(), name, StringComparison.OrdinalIgnoreCase)) ? "" : null;
                    if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                        foreach (var child in children.EnumerateArray())
                            if (child.ValueKind == JsonValueKind.Object) Walk(child, path);
                    return;
            }
        }
    }

    /// <summary>An absolute URL the browser can open from its command line (never one that reads as a switch).</summary>
    internal static bool IsOpenable(string url) =>
        !url.StartsWith('-') && !url.Any(char.IsWhiteSpace) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && !uri.Scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase);

    private static string Text(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}

/// <summary>
/// The page titles a browser recorded for favorites and the pages under them, from its <c>History</c> (from the older
/// launcher's <c>ChromiumHistory</c>). A background tab exposes only its title, so this is how a favorite named "Team
/// board" is recognised as the open tab titled "Boards - Home". History is read from private copies
/// (<see cref="DatabaseCopies"/> in <c>cache\favorites\</c>), deleted with the rest of <c>cache\</c> when the launcher exits.
/// Blocking: call it on a pool thread.
/// </summary>
internal sealed class FavoriteHistory(DatabaseCopies? copies = null)
{
    private const int TitlesPerFavorite = 25;
    private static readonly string[] Databases = ["History"];

    /// <summary>The favorites' copies folder, <c>%LOCALAPPDATA%\GlazeLauncher\cache\favorites</c>.</summary>
    public static string DefaultRoot => Path.Combine(DatabaseCopies.DefaultRoot, "favorites");

    private readonly object _gate = new();
    private readonly DatabaseCopies _copies = copies ?? new DatabaseCopies(DefaultRoot);
    /// <summary>Per profile: the URLs asked for and their titles, from the current copy of its History.</summary>
    private readonly Dictionary<(string Browser, string Profile), (string Urls, Dictionary<string, HashSet<string>> Titles)> _byProfile = [];
    private Dictionary<string, HashSet<string>>? _last;
    private string? _lastFavorites;

    /// <summary>
    /// Titles per favorite (<see cref="Favorite.Key"/>); a favorite whose profile has no History is missing. History is
    /// only queried again when its copy was refreshed (at most once a minute, and only when the browser wrote it) or the
    /// favorites changed; otherwise the previous answer is returned, the same instance.
    /// </summary>
    public Dictionary<string, HashSet<string>> TitlesFor(IEnumerable<Favorite> favorites)
    {
        var list = favorites.ToList();
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        lock (_gate)
        lock (_copies.ReadGate)
        {
            bool reused = true;
            foreach (var group in list.GroupBy(f => (f.Browser.Name, f.ProfileDirectory)))
            {
                var first = group.First();
                var key = (first.Browser.Name, first.ProfileDirectory);
                if (_copies.Refresh(first.Browser, first.ProfileDirectory, Databases, out bool refreshed) is not { } folder
                    || Path.Combine(folder, "History") is var history && !File.Exists(history))
                {
                    reused &= !_byProfile.Remove(key);
                    continue;
                }
                var urls = string.Join("\n", group.Select(f => f.Url).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
                if (refreshed || !_byProfile.TryGetValue(key, out var cached) || cached.Urls != urls)
                {
                    reused = false;
                    try { cached = _byProfile[key] = (urls, Titles(history, group.Select(f => f.Url))); }
                    catch (SqliteException e)
                    {
                        // A copy taken mid-write can be unreadable; without titles only tabs named like the favorite are found.
                        Log.Info($"favorites: reading {first.Browser.Name} {first.ProfileDirectory} history failed: {e.Message}");
                        _byProfile.Remove(key);
                        continue;
                    }
                }
                foreach (var favorite in group)
                    if (cached.Titles.TryGetValue(favorite.Url, out var seen)) result[favorite.Key] = seen;
            }

            var favoritesKey = string.Join("\n", list.Select(f => f.Key));
            if (reused && _last is not null && _lastFavorites == favoritesKey) return _last;
            (_last, _lastFavorites) = (result, favoritesKey);
        }
        return result;
    }

    /// <summary>Forgets the titles (open detection turned off) and, unless another reader still uses them
    /// (<paramref name="deleteCopies"/> false: tab URLs), deletes the copies; after a read in progress.</summary>
    public void Clear(bool deleteCopies = true)
    {
        lock (_gate)
        lock (_copies.ReadGate)
        {
            _byProfile.Clear();
            (_last, _lastFavorites) = (null, null);
            if (deleteCopies) _copies.DeleteAll();
        }
    }

    /// <summary>The copies this reads (shared with <see cref="TabUrls"/>).</summary>
    public DatabaseCopies Copies => _copies;

    /// <summary>Titles per URL in one History database: pages that are the URL or under it (<see cref="UrlMatch.IsSameOrUnder"/>),
    /// with a title, newest first, at most 25 each.</summary>
    internal static Dictionary<string, HashSet<string>> Titles(string historyPath, IEnumerable<string> urls)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        // Our own copy, so read-write: a copied hot journal is rolled back instead of failing the open.
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = historyPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT url, title FROM urls WHERE url LIKE $pattern ESCAPE '\\' AND title <> '' ORDER BY last_visit_time DESC LIMIT 200";
        var pattern = command.Parameters.Add("$pattern", SqliteType.Text);

        foreach (var url in urls.Distinct(StringComparer.Ordinal))
        {
            var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Leading % so http/https and "www." variants match too; IsSameOrUnder then decides precisely.
            pattern.Value = "%" + EscapeLike(UrlMatch.Normalize(url)) + "%";
            using var reader = command.ExecuteReader();
            while (reader.Read() && titles.Count < TitlesPerFavorite)
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                if (UrlMatch.IsSameOrUnder(reader.GetString(0), url) && reader.GetString(1).Trim() is { Length: > 0 } title)
                    titles.Add(title);
            }
            result[url] = titles;
        }
        return result;
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
