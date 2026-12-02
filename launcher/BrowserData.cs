using System.Text.Json;

namespace GlazeLauncher;

/// <summary>Reading a Chromium browser's "User Data" folder (from the older launcher): which profiles it has. Site icons
/// and favorites use it.</summary>
internal static class BrowserData
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Stamp, IReadOnlyList<BrowserProfileFolder> Profiles)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The profile folders ("Default", "Profile 1", …) listed in <c>Local State</c>, re-read only when that file
    /// changes; just "Default" when it can't be read.</summary>
    public static IReadOnlyList<string> ProfileDirectories(string userDataDirectory) =>
        Profiles(userDataDirectory).Select(profile => profile.Directory).ToList();

    /// <summary>The profiles in <c>Local State</c> with the names the browser shows ("Work"); the folder name when a
    /// profile has none. Just "Default" when it can't be read.</summary>
    public static IReadOnlyList<BrowserProfileFolder> Profiles(string userDataDirectory)
    {
        var localState = Path.Combine(userDataDirectory, "Local State");
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(localState); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return [BrowserProfileFolder.Default]; }

        lock (Gate)
        {
            if (Cache.TryGetValue(userDataDirectory, out var cached) && cached.Stamp == stamp) return cached.Profiles;
        }

        var profiles = new List<BrowserProfileFolder>();
        try
        {
            using var stream = new FileStream(localState, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("profile", out var profile)
                && profile.TryGetProperty("info_cache", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in info.EnumerateObject().Where(p => p.Name.Length > 0))
                {
                    var name = entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("name", out var n)
                        && n.ValueKind == JsonValueKind.String && n.GetString()?.Trim() is { Length: > 0 } shown
                            ? shown : entry.Name;
                    profiles.Add(new BrowserProfileFolder(entry.Name, name));
                }
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Info($"browser profiles: reading {localState} failed: {e.Message}");
        }

        IReadOnlyList<BrowserProfileFolder> result = profiles.Count > 0 ? profiles : [BrowserProfileFolder.Default];
        lock (Gate) Cache[userDataDirectory] = (stamp, result);
        return result;
    }
}

/// <param name="Directory">The profile's folder in "User Data" ("Default", "Profile 1").</param>
/// <param name="Name">The name the browser shows for it ("Work").</param>
internal sealed record BrowserProfileFolder(string Directory, string Name)
{
    public static readonly BrowserProfileFolder Default = new("Default", "Default");
}

/// <summary>
/// Private copies of a browser profile's databases (Favicons, History). The browser keeps them open and locked, so they're
/// copied into the launcher's data folder (<c>cache\icons\&lt;browser&gt;-&lt;profile&gt;\</c> for site icons,
/// <c>cache\favorites\…</c> for favorites), at most once a minute and only when the source changed. The copies hold
/// browsing history: <see cref="DeleteAll"/> removes them when the launcher exits.
/// </summary>
internal sealed class DatabaseCopies(string root)
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);

    /// <summary>The launcher's copies folder, <c>%LOCALAPPDATA%\GlazeLauncher\cache</c>.</summary>
    public static string DefaultRoot => Paths.File("cache");

    /// <summary>The site icons' copies, <c>cache\icons</c>: a sibling of the favorites' <c>cache\favorites</c>, so
    /// clearing one never deletes the other's copy in the middle of a read.</summary>
    public static string IconsRoot => Path.Combine(DefaultRoot, "icons");

    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTime CopiedAt, DateTime SourceStamp)> _copies = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Test seam: the current time.</summary>
    internal Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    public string Root => root;

    /// <summary>
    /// Makes sure there's a recent copy of the profile's <paramref name="databases"/> (each with its <c>-journal</c> and
    /// <c>-wal</c>) and returns its folder, or null when the first database doesn't exist or nothing could be copied yet.
    /// <paramref name="refreshed"/> says the copies were just replaced.
    /// </summary>
    public string? Refresh(BrowserProfile browser, string profile, IReadOnlyList<string> databases, out bool refreshed)
    {
        refreshed = false;
        if (browser.UserDataDirectory is null) return null;
        var source = Path.Combine(browser.UserDataDirectory, profile);
        if (!File.Exists(Path.Combine(source, databases[0]))) return null;

        var key = $"{browser.Name}|{profile}";
        var folder = Path.Combine(root, SafeName($"{browser.Name}-{profile}"));
        lock (_gate)
        {
            var stamp = databases.Select(name => Path.Combine(source, name)).Where(File.Exists).Max(File.GetLastWriteTimeUtc);
            // A copy deleted meanwhile (another reader of the cache folder cleared it) is made again at once.
            if (_copies.TryGetValue(key, out var copy) && (copy.SourceStamp == stamp || Clock() - copy.CopiedAt < RefreshInterval)
                && File.Exists(Path.Combine(folder, databases[0])))
                return folder;

            try
            {
                Directory.CreateDirectory(folder);
                foreach (var name in databases.SelectMany(db => new[] { db, db + "-journal", db + "-wal" }))
                {
                    var from = Path.Combine(source, name);
                    var to = Path.Combine(folder, name);
                    if (File.Exists(from)) File.Copy(from, to, overwrite: true);
                    else if (File.Exists(to)) File.Delete(to);
                }
                _copies[key] = (Clock(), stamp);
                refreshed = true;
                return folder;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Info($"browser data: copying {browser.Name} {profile} databases failed: {e.Message}");
                return _copies.ContainsKey(key) ? folder : null;
            }
        }
    }

    /// <summary>Removes every copy (they hold browsing history).</summary>
    public void DeleteAll()
    {
        lock (_gate)
        {
            _copies.Clear();
            Delete(root);
        }
    }

    /// <summary>Removes the copies folder; best effort (a file a reader still holds stays until the next start).</summary>
    public static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"browser data: deleting {folder} failed: {e.Message}");
        }
    }

    private static string SafeName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
