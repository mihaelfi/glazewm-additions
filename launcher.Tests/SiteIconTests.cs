using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;

namespace GlazeLauncher.Tests;

/// <summary>Site icons for browser tabs (ported from the older launcher's ChromiumIcons tests), on small generated
/// Favicons and History databases in the temp data folder. All pages are synthetic (example.com and friends).</summary>
public sealed class SiteIconTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _userData;
    private readonly string _profile;
    private readonly string _cache;
    private readonly BrowserProfile _edge;
    private DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly DatabaseCopies _copies;
    private readonly SiteIcons _icons;

    public SiteIconTests()
    {
        _userData = Directory.CreateDirectory(Path.Combine(_dir.Path, "User Data")).FullName;
        _cache = Path.Combine(_dir.Path, "cache");
        _profile = Directory.CreateDirectory(Path.Combine(_userData, "Default")).FullName;
        File.WriteAllText(Path.Combine(_userData, "Local State"), """{ "profile": { "info_cache": { "Default": { "name": "Work" } } } }""");

        Execute(Path.Combine(_profile, "History"), """
            CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT, last_visit_time INTEGER);
            INSERT INTO urls (url, title, last_visit_time) VALUES
              ('https://mail.example.com/inbox/id/1', 'Mail - Example', 5),
              ('https://old.example.com/mail', 'Mail - Example', 1),
              ('https://wiki.example.org/wiki/Oath', 'Oath - Example Wiki', 3),
              ('https://noicon.example.net/', 'No icon page', 4);
            """);
        Execute(Path.Combine(_profile, "Favicons"), """
            CREATE TABLE icon_mapping (id INTEGER PRIMARY KEY, page_url LONGVARCHAR NOT NULL, icon_id INTEGER, page_url_type INTEGER DEFAULT 0);
            CREATE TABLE favicon_bitmaps (id INTEGER PRIMARY KEY, icon_id INTEGER NOT NULL, last_updated INTEGER DEFAULT 0, image_data BLOB, width INTEGER DEFAULT 0, height INTEGER DEFAULT 0, last_requested INTEGER DEFAULT 0);
            INSERT INTO icon_mapping (page_url, icon_id) VALUES
              ('https://mail.example.com/inbox/id/1', 1),
              ('https://old.example.com/mail', 2),
              ('https://wiki.example.org/wiki/Oath', 3);
            INSERT INTO favicon_bitmaps (icon_id, image_data, width, height) VALUES
              (1, $blue16, 16, 16), (1, $blue32, 32, 32), (2, $red, 32, 32), (3, $green, 32, 32);
            """,
            ("$blue16", Png(16, Colors.Blue)), ("$blue32", Png(32, Colors.Blue)), ("$red", Png(32, Colors.Red)), ("$green", Png(32, Colors.Green)));

        _edge = BrowserProfile.Edge with { UserDataDirectory = _userData };
        _copies = new DatabaseCopies(_cache) { Clock = () => _now };
        _icons = new SiteIcons(_copies);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    // ---- lookups (ported) --------------------------------------------------------------------

    [Fact]
    public void A_tab_title_finds_the_most_recently_visited_pages_icon_at_32px()
    {
        var icon = Assert.IsAssignableFrom<BitmapSource>(_icons.ForPage(_edge, null, "Mail - Example"));

        Assert.Equal(32, icon.PixelWidth);
        Assert.Equal(Colors.Blue, CenterColor(icon));
    }

    [Fact]
    public void The_exact_url_wins_over_the_title()
    {
        Assert.Equal(Colors.Red, CenterColor(_icons.ForPage(_edge, "https://old.example.com/mail", "Mail - Example")));
    }

    [Fact]
    public void An_unvisited_page_falls_back_to_any_icon_of_the_same_site()
    {
        Assert.Equal(Colors.Green, CenterColor(_icons.ForPage(_edge, "https://wiki.example.org/", null, "Default")));
    }

    [Fact]
    public void An_address_bar_url_without_its_scheme_is_found_too()
    {
        Assert.Equal(Colors.Red, CenterColor(_icons.ForPage(_edge, "old.example.com/mail", "Some other title")));
        Assert.Equal(Colors.Green, CenterColor(_icons.ForPage(_edge, "wiki.example.org/wiki/Other", null)));
    }

    [Fact]
    public void Unknown_pages_have_no_icon()
    {
        Assert.Null(_icons.ForPage(_edge, null, "Never visited"));
        Assert.Null(_icons.ForPage(_edge, "https://other.example.com/x", null));
        Assert.Null(_icons.ForPage(_edge, null, "No icon page"));
        Assert.Null(_icons.ForPage(_edge, null, null));
        Assert.Null(_icons.ForPage(_edge, "not a url at all", null));
    }

    [Fact]
    public void A_missing_profile_or_browser_folder_gives_no_icon()
    {
        Assert.Null(_icons.ForPage(_edge, "https://wiki.example.org/", null, "Profile 9"));
        var missing = BrowserProfile.Edge with { UserDataDirectory = Path.Combine(_dir.Path, "missing") };
        Assert.Null(_icons.ForPage(missing, null, "Mail - Example"));
        Assert.Null(_icons.ForPage(BrowserProfile.Edge with { UserDataDirectory = null }, null, "Mail - Example"));
    }

    [Fact]
    public void Every_profile_in_local_state_is_searched()
    {
        File.WriteAllText(Path.Combine(_userData, "Local State"),
            """{ "profile": { "info_cache": { "Default": {}, "Profile 2": {} } } }""");
        var second = Directory.CreateDirectory(Path.Combine(_userData, "Profile 2")).FullName;
        Execute(Path.Combine(second, "Favicons"), """
            CREATE TABLE icon_mapping (id INTEGER PRIMARY KEY, page_url LONGVARCHAR NOT NULL, icon_id INTEGER);
            CREATE TABLE favicon_bitmaps (id INTEGER PRIMARY KEY, icon_id INTEGER NOT NULL, image_data BLOB, width INTEGER DEFAULT 0);
            INSERT INTO icon_mapping (page_url, icon_id) VALUES ('https://second.example.com/', 1);
            INSERT INTO favicon_bitmaps (icon_id, image_data, width) VALUES (1, $orange, 32);
            """, ("$orange", Png(32, Colors.Orange)));

        Assert.Equal(["Default", "Profile 2"], BrowserData.ProfileDirectories(_userData));
        Assert.Equal(Colors.Orange, CenterColor(_icons.ForPage(_edge, "second.example.com", null)));
    }

    [Fact]
    public void An_unreadable_local_state_means_the_default_profile()
    {
        File.WriteAllText(Path.Combine(_userData, "Local State"), "{ not json");
        Assert.Equal(["Default"], BrowserData.ProfileDirectories(_userData));
        Assert.Equal(["Default"], BrowserData.ProfileDirectories(Path.Combine(_dir.Path, "nowhere")));
    }

    [Fact]
    public void Corrupt_image_data_is_ignored()
    {
        Assert.Null(SiteIcons.Decode([1, 2, 3, 4]));
        Assert.Null(SiteIcons.Decode(null));
    }

    [Fact]
    public void Address_bar_text_becomes_the_urls_it_may_be_stored_as()
    {
        Assert.Equal(["https://example.com/a", "https://example.com/a/"], SiteIcons.UrlCandidates(" https://example.com/a "));
        Assert.Equal([
            "https://example.com", "https://example.com/", "https://www.example.com", "https://www.example.com/",
            "http://example.com", "http://example.com/", "http://www.example.com", "http://www.example.com/",
        ], SiteIcons.UrlCandidates("example.com"));
        Assert.Equal(4, SiteIcons.UrlCandidates("www.example.com/").Count);
        Assert.Empty(SiteIcons.UrlCandidates("two words"));
        Assert.Empty(SiteIcons.UrlCandidates(null));
    }

    // ---- the copies ------------------------------------------------------------------------

    [Fact]
    public void Lookups_read_copies_in_the_cache_folder_so_the_browser_can_keep_its_files_locked()
    {
        using (var locked = new FileStream(Path.Combine(_profile, "Favicons"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.NotNull(_icons.ForPage(_edge, null, "Mail - Example"));

        Assert.True(File.Exists(Path.Combine(_cache, "Edge-Default", "Favicons")));
        Assert.True(File.Exists(Path.Combine(_cache, "Edge-Default", "History")));
    }

    [Fact]
    public void Copies_are_refreshed_at_most_once_a_minute_and_new_icons_then_found()
    {
        Assert.Null(_icons.ForPage(_edge, "https://new.example.net/", null));
        Execute(Path.Combine(_profile, "Favicons"), """
            INSERT INTO icon_mapping (page_url, icon_id) VALUES ('https://new.example.net/', 9);
            INSERT INTO favicon_bitmaps (icon_id, image_data, width, height) VALUES (9, $purple, 32, 32);
            """, ("$purple", Png(32, Colors.Purple)));
        File.SetLastWriteTimeUtc(Path.Combine(_profile, "Favicons"), DateTime.UtcNow.AddMinutes(5));

        _now += TimeSpan.FromSeconds(30);
        Assert.Null(_icons.ForPage(_edge, "https://new.example.net/", null));

        _now += TimeSpan.FromSeconds(31);
        Assert.Equal(Colors.Purple, CenterColor(_icons.ForPage(_edge, "https://new.example.net/", null)));
    }

    [Fact]
    public void Deleting_the_copies_removes_the_cache_folder()
    {
        Assert.NotNull(_icons.ForPage(_edge, null, "Mail - Example"));
        SqliteConnection.ClearAllPools();

        _copies.DeleteAll();
        Assert.False(Directory.Exists(_cache));

        // A lookup afterwards copies again.
        Assert.NotNull(_icons.ForPage(_edge, "https://old.example.com/mail", null));
        DatabaseCopies.Delete(_cache);
        Assert.False(Directory.Exists(_cache));
    }

    [Fact]
    public void The_launchers_copies_live_in_its_data_folder()
    {
        Assert.Equal(Path.Combine(TestSetup.DataDir, "cache"), DatabaseCopies.DefaultRoot);
    }

    // ---- background requests ---------------------------------------------------------------

    [Fact]
    public void A_request_calls_back_with_the_icon_and_caches_it()
    {
        Assert.Null(_icons.Cached(_edge, null, "Oath - Example Wiki"));
        using var loaded = new ManualResetEventSlim();
        ImageSource? shown = null;

        _icons.Request(_edge, null, "Oath - Example Wiki", image =>
        {
            shown = image;
            loaded.Set();
        });

        Assert.True(loaded.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(Colors.Green, CenterColor(shown));
        Assert.Same(shown, _icons.Cached(_edge, null, "Oath - Example Wiki"));
    }

    [Fact]
    public void A_page_without_an_icon_never_calls_back()
    {
        int calls = 0;
        using var done = new ManualResetEventSlim();
        _icons.Request(_edge, null, "Never visited", _ => Interlocked.Increment(ref calls));
        // The worker runs requests in order: once this one is answered, the first was too.
        _icons.Request(_edge, null, "Mail - Example", _ => done.Set());

        Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, calls);
        Assert.Null(_icons.Cached(_edge, null, "Never visited"));
    }

    [Fact]
    public void Clear_forgets_the_icons_and_deletes_the_copies()
    {
        using var loaded = new ManualResetEventSlim();
        _icons.Request(_edge, null, "Mail - Example", _ => loaded.Set());
        Assert.True(loaded.Wait(TimeSpan.FromSeconds(10)));
        SqliteConnection.ClearAllPools();

        _icons.Clear();

        Assert.True(SpinWait.SpinUntil(() => !Directory.Exists(_cache), TimeSpan.FromSeconds(10)));
        Assert.Null(_icons.Cached(_edge, null, "Mail - Example"));
    }

    // ---- the provider and the setting ------------------------------------------------------

    [Fact]
    public void Tab_rows_ask_for_site_icons_only_with_the_setting_on()
    {
        var edgeWindow = TestData.Window("Microsoft Edge", "msedge", "11");
        var actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
        var context = new SearchContext(Query.Parse("mail").ToLower(), TestData.Snapshot(edgeWindow),
            new Dictionary<string, double>(), AliasBook.NoHits);
        BrowserTabSearchProvider Provider(string json, SiteIcons? icons) =>
            new(new GlazeClient(), new WindowIdentity(), actions, TestData.Settings(_dir, json), icons, [_edge])
            {
                Tabs = [new(edgeWindow, 1, "1.1", "Mail - Example", IsActive: true, Url: "https://old.example.com/mail")],
            };

        var on = Assert.Single(Provider("{}", _icons).Search(context)).Item;
        Assert.NotNull(on.PreferredIcon);
        Assert.Equal("\uE774", on.Glyph);
        using var loaded = new ManualResetEventSlim();
        ImageSource? shown = null;
        on.PreferredIcon!.Request(image => { shown = image; loaded.Set(); });
        Assert.True(loaded.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(Colors.Red, CenterColor(shown));
        Assert.Same(shown, on.PreferredIcon.Cached());

        Assert.Null(Assert.Single(Provider("""{ "browserTabs": { "siteIcons": false } }""", _icons).Search(context)).Item.PreferredIcon);
        Assert.Null(Assert.Single(Provider("{}", null).Search(context)).Item.PreferredIcon);

        // Icons without URL matching: the row looks as before apart from the icon.
        var titlesOnly = Assert.Single(Provider("""{ "browserTabs": { "matchUrls": false } }""", _icons).Search(context)).Item;
        Assert.Equal("Edge tab", titlesOnly.Subtitle);
        Assert.NotNull(titlesOnly.PreferredIcon);
    }

    [Fact]
    public void Site_icons_default_on_and_save()
    {
        Assert.True(TestData.Settings(_dir).Current.BrowserTabs.SiteIcons);
        var settings = TestData.Settings(_dir, """{ "browserTabs": { "siteIcons": false } }""");
        Assert.False(settings.Current.BrowserTabs.SiteIcons);
        Assert.True(settings.Current.BrowserTabs.MatchUrls);
        Assert.True(settings.Update(s => s.BrowserTabs.SiteIcons = true));
        Assert.Contains("\"siteIcons\": true", File.ReadAllText(settings.FilePath));
    }

    // ---- helpers ---------------------------------------------------------------------------

    private static byte[] Png(int size, Color color)
    {
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static Color CenterColor(ImageSource? image)
    {
        var bitmap = Assert.IsAssignableFrom<BitmapSource>(image);
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        converted.CopyPixels(new System.Windows.Int32Rect(bitmap.PixelWidth / 2, bitmap.PixelHeight / 2, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void Execute(string database, string sql, params (string Name, byte[] Value)[] parameters)
    {
        using var db = new SqliteConnection($"Data Source={database};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }
}
