using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace GlazeLauncher;

/// <summary>
/// Site icons (favicons) of Chromium browsers, from each profile's own <c>Favicons</c> database (from the older launcher's
/// <c>ChromiumIcons</c>). A page is found by URL (the active tab's address bar, with or without its scheme), or, for tabs
/// that only expose a title, through the title in <c>History</c>; failing that, any icon of the same site. The databases
/// are read from <see cref="DatabaseCopies"/>. Lookups run on one background thread of their own, never the UI thread or
/// the shell worker; results are cached, misses for a minute.
/// </summary>
internal sealed class SiteIcons
{
    private const int PreferredSize = 32;
    private const int MaxCached = 2000;
    private static readonly string[] Databases = ["Favicons", "History"];

    private readonly DatabaseCopies _copies;
    private readonly object _lookupGate = new();
    private readonly Dictionary<string, ImageSource?> _lookups = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly Dictionary<string, (ImageSource? Icon, DateTime At)> _resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action<ImageSource>>> _waiting = new(StringComparer.Ordinal);
    private readonly BlockingCollection<Action> _queue = [];
    private Thread? _worker;

    public SiteIcons(DatabaseCopies? copies = null) => _copies = copies ?? new DatabaseCopies(DatabaseCopies.DefaultRoot);

    /// <summary>The icon already found for this page, or null (not looked up yet, or no icon).</summary>
    public ImageSource? Cached(BrowserProfile browser, string? url, string? title)
    {
        lock (_gate) return _resolved.TryGetValue(Key(browser, url, title), out var entry) ? entry.Icon : null;
    }

    /// <summary>Looks the page's icon up in the background; <paramref name="onLoaded"/> runs on the lookup thread, only when
    /// an icon is found. A page without an icon is asked again after a minute at the earliest.</summary>
    public void Request(BrowserProfile browser, string? url, string? title, Action<ImageSource>? onLoaded = null)
    {
        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(title) || browser.UserDataDirectory is null) return;
        var key = Key(browser, url, title);
        ImageSource? hit = null;
        lock (_gate)
        {
            if (_resolved.TryGetValue(key, out var entry)
                && (entry.Icon is not null || _copies.Clock() - entry.At < DatabaseCopies.RefreshInterval))
            {
                hit = entry.Icon;
            }
            else
            {
                if (!_waiting.TryGetValue(key, out var callbacks))
                {
                    _waiting[key] = callbacks = [];
                    Post(() => Resolve(key, browser, url, title));
                }
                if (onLoaded is not null) callbacks.Add(onLoaded);
                return;
            }
        }
        if (hit is not null) onLoaded?.Invoke(hit);
    }

    /// <summary>Forgets every icon and deletes the database copies, after the lookups already queued (setting turned off).</summary>
    public void Clear() => Post(() =>
    {
        lock (_lookupGate)
        {
            _lookups.Clear();
            lock (_gate) _resolved.Clear();
            _copies.DeleteAll();
        }
    });

    private void Resolve(string key, BrowserProfile browser, string? url, string? title)
    {
        ImageSource? icon = null;
        try { icon = ForPage(browser, url, title); }
        catch (Exception e) { Log.Error($"site icon for {browser.Name} tab", e); }

        List<Action<ImageSource>>? callbacks;
        lock (_gate)
        {
            if (_resolved.Count >= MaxCached) _resolved.Clear();
            _resolved[key] = (icon, _copies.Clock());
            _waiting.Remove(key, out callbacks);
        }
        if (icon is not null && callbacks is not null)
            foreach (var callback in callbacks) callback(icon);
    }

    /// <summary>The site icon for a page, by URL (preferred) or title; null if unknown. Blocking (the lookup thread, tests).</summary>
    /// <param name="profileDirectory">The browser profile to look in; null for every profile in <c>Local State</c>.</param>
    public ImageSource? ForPage(BrowserProfile browser, string? url, string? title, string? profileDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(title) || browser.UserDataDirectory is null) return null;

        IReadOnlyList<string> profiles = profileDirectory is not null ? [profileDirectory] : BrowserData.ProfileDirectories(browser.UserDataDirectory);
        lock (_lookupGate)
        {
            foreach (var profile in profiles)
            {
                if (_copies.Refresh(browser, profile, Databases, out bool refreshed) is not { } folder) continue;
                if (refreshed) ForgetMisses();

                var key = $"{browser.Name}|{profile}|{url}|{title}";
                if (!_lookups.TryGetValue(key, out var icon))
                {
                    try { icon = Decode(Lookup(folder, url, title)); }
                    catch (SqliteException e)
                    {
                        // A copy taken mid-write can be unreadable; the next copy (a minute later) is tried again.
                        Log.Info($"site icons: reading {browser.Name} {profile} failed: {e.Message}");
                        continue;
                    }
                    if (_lookups.Count >= MaxCached) _lookups.Clear();
                    _lookups[key] = icon;
                }
                if (icon is not null) return icon;
            }
        }
        return null;
    }

    /// <summary>The best icon's image data in one profile's copied databases: the exact page (any of
    /// <see cref="UrlCandidates"/>), else the most recently visited page with this title (History), else any page of the
    /// same site; the bitmap closest to 32 px.</summary>
    internal static byte[]? Lookup(string folder, string? url, string? title)
    {
        // Our own copy, so read-write: a copied hot journal is rolled back instead of failing the open.
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "Favicons"),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        db.Open();

        var history = Path.Combine(folder, "History");
        bool hasHistory = File.Exists(history);
        if (hasHistory)
        {
            using var attach = db.CreateCommand();
            attach.CommandText = "ATTACH DATABASE $path AS h";
            attach.Parameters.AddWithValue("$path", history);
            attach.ExecuteNonQuery();
        }

        var candidates = UrlCandidates(url);
        foreach (var candidate in candidates)
            if (Bitmap(db, "m.page_url = $url", ("$url", candidate)) is { } exact) return exact;

        if (!string.IsNullOrWhiteSpace(title) && hasHistory)
        {
            const string byTitle = """
                SELECT b.image_data FROM h.urls u
                JOIN icon_mapping m ON m.page_url = u.url
                JOIN favicon_bitmaps b ON b.icon_id = m.icon_id
                WHERE u.title = $title AND b.image_data IS NOT NULL
                ORDER BY u.last_visit_time DESC, abs(b.width - $size) LIMIT 1
                """;
            if (Scalar(db, byTitle, ("$title", title), ("$size", PreferredSize)) is byte[] titled) return titled;

            if (candidates.Count == 0
                && Scalar(db, "SELECT url FROM h.urls WHERE title = $title ORDER BY last_visit_time DESC LIMIT 1", ("$title", title)) is string visited)
                candidates = [visited];
        }

        // Any page on the same site (a page whose own icon was never stored).
        foreach (var site in candidates.Select(SitePrefix).OfType<string>().Distinct(StringComparer.Ordinal))
            if (Bitmap(db, "m.page_url >= $from AND m.page_url < $to", ("$from", site), ("$to", site[..^1] + "0")) is { } any) return any;

        return null;
    }

    /// <summary>The page URLs an address-bar text may be stored as. Chrome leaves out <c>https://</c> (and may hide
    /// <c>www.</c>) and the root's trailing slash, so a scheme-less text is tried with both schemes, with and without
    /// <c>www.</c> and the slash.</summary>
    internal static IReadOnlyList<string> UrlCandidates(string? url)
    {
        var text = url?.Trim() ?? "";
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return [];

        var bases = new List<string>();
        if (text.Contains("://", StringComparison.Ordinal)) bases.Add(text);
        else
        {
            var hosts = text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? new[] { text } : new[] { text, "www." + text };
            foreach (var scheme in new[] { "https://", "http://" })
                foreach (var host in hosts) bases.Add(scheme + host);
        }

        var result = new List<string>();
        foreach (var candidate in bases)
        {
            result.Add(candidate);
            result.Add(candidate.EndsWith('/') ? candidate.TrimEnd('/') : candidate + "/");
        }
        return result;
    }

    private static string? SitePrefix(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? $"{uri.Scheme}://{uri.Authority}/"
            : null;

    /// <summary>Image data → a frozen image (usable from any thread); null for anything that isn't a readable image.</summary>
    internal static ImageSource? Decode(byte[]? data)
    {
        if (data is null || data.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(data);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or FileFormatException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private void ForgetMisses()
    {
        foreach (var key in _lookups.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) _lookups.Remove(key);
        lock (_gate)
            foreach (var key in _resolved.Where(kv => kv.Value.Icon is null).Select(kv => kv.Key).ToList()) _resolved.Remove(key);
    }

    private void Post(Action work)
    {
        lock (_queue)
        {
            if (_worker is null)
            {
                _worker = new Thread(() =>
                {
                    foreach (var item in _queue.GetConsumingEnumerable())
                    {
                        try { item(); }
                        catch (Exception e) { Log.Error("site icons", e); }
                    }
                })
                { IsBackground = true, Name = "site icons", Priority = ThreadPriority.BelowNormal };
                _worker.Start();
            }
        }
        _queue.Add(work);
    }

    private static string Key(BrowserProfile browser, string? url, string? title) => $"{browser.Name}|{url}|{title}";

    private static byte[]? Bitmap(SqliteConnection db, string where, params (string Name, object Value)[] parameters) =>
        Scalar(db, $"""
            SELECT b.image_data FROM icon_mapping m
            JOIN favicon_bitmaps b ON b.icon_id = m.icon_id
            WHERE {where} AND b.image_data IS NOT NULL
            ORDER BY abs(b.width - {PreferredSize}) LIMIT 1
            """, parameters) as byte[];

    private static object? Scalar(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = command.ExecuteScalar();
        return result is DBNull ? null : result;
    }
}
