using Microsoft.Data.Sqlite;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher.Tests;

/// <summary>Browser favorites (ported from the older launcher's FavoritesTests, plus the provider, actions, engine and
/// settings here). Bookmarks, profiles and History are generated in temp folders; every page is synthetic.</summary>
public sealed class FavoriteTests : IDisposable
{
    private const string Bookmarks = """
        {
          "version": 1,
          "roots": {
            "bookmark_bar": {
              "type": "folder", "name": "Favorites bar",
              "children": [
                { "type": "url", "name": "Loose bookmark", "url": "https://loose.example.com/" },
                { "type": "folder", "name": "Work", "children": [
                  { "type": "url", "name": "Team board", "url": "https://tracker.example.com/team" },
                  { "type": "url", "name": "Other tracker", "url": "https://tracker.example.org/team" }
                ] },
                { "type": "folder", "name": "Launcher Favorites", "children": [
                  { "type": "url", "name": "Artifacts", "url": "https://artifacts.example.com/ui" },
                  { "type": "url", "name": "Bookmarklet", "url": "javascript:alert(1)" },
                  { "type": "url", "name": "Artifacts again", "url": "https://artifacts.example.com/ui" },
                  { "type": "folder", "name": "nested", "children": [
                    { "type": "url", "name": "Deep link", "url": "https://deep.example.com/" },
                    { "type": "url", "name": "", "url": "https://nameless.example.com/page" }
                  ] }
                ] }
              ]
            },
            "other": { "type": "folder", "name": "Other favorites", "children": [] }
          }
        }
        """;

    private static readonly string WithoutLauncherFolder = Bookmarks.Replace("Launcher Favorites", "Elsewhere");

    private readonly TempDir _dir = new();
    private readonly string _userData;
    private readonly string _cache;
    private readonly BrowserProfile _edge;
    private readonly Actions _actions;
    private readonly WmWindow _edgeHere = TestData.Window("Microsoft Edge", "msedge", "11");
    private readonly WmWindow _edgeThere = TestData.Window("Microsoft Edge", "msedge", "13");
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public FavoriteTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _userData = Path.Combine(_dir.Path, "User Data");
        _cache = Path.Combine(_dir.Path, "cache");
        _edge = BrowserProfile.Edge with { UserDataDirectory = _userData };
        _actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    // ---- URL rule (ported) -----------------------------------------------------------------

    [Theory]
    [InlineData("https://tracker.example.com/team", "https://tracker.example.com/team", true)]
    [InlineData("https://tracker.example.com/team/_items/edit/5", "https://tracker.example.com/team", true)]
    [InlineData("HTTP://WWW.Example.com/a/#top", "https://example.com/a/", true)]
    [InlineData("example.com/a?x=1", "https://example.com/a", true)]
    [InlineData("https://tracker.example.com/team2", "https://tracker.example.com/team", false)]
    [InlineData("https://tracker.example.org/team", "https://tracker.example.com/team", false)]
    [InlineData(null, "https://example.com", false)]
    [InlineData("https://example.com", "", false)]
    public void A_page_is_the_favorite_or_under_it(string? open, string favorite, bool expected)
    {
        Assert.Equal(expected, UrlMatch.IsSameOrUnder(open, favorite));
    }

    // ---- bookmarks (ported) ----------------------------------------------------------------

    [Fact]
    public void Only_bookmarks_in_the_named_folders_are_read_with_their_subfolders()
    {
        var favorites = BrowserFavorites.Parse(Bookmarks, ["launcher favorites"], _edge, BrowserProfileFolder.Default);

        Assert.Equal(["Artifacts", "Deep link", "nameless.example.com/page"], favorites.Select(f => f.Name));
        Assert.Equal(["", "nested", "nested"], favorites.Select(f => f.Subfolder));
        Assert.All(favorites, f => Assert.Equal("Default", f.ProfileDirectory));
        Assert.Equal("fav:Edge|Default|https://artifacts.example.com/ui", favorites[0].Key);
    }

    [Fact]
    public void Several_folders_can_be_named_at_any_depth()
    {
        var favorites = BrowserFavorites.Parse(Bookmarks, [" work ", "Launcher favorites"], _edge, BrowserProfileFolder.Default);

        Assert.Equal(5, favorites.Count);
        Assert.Contains(favorites, f => f.Name == "Team board" && f.Url == "https://tracker.example.com/team" && f.Subfolder == "");
        Assert.Empty(BrowserFavorites.Parse(Bookmarks, ["Nothing like it"], _edge, BrowserProfileFolder.Default));
        Assert.Empty(BrowserFavorites.Parse("""{ "roots": [] }""", ["Work"], _edge, BrowserProfileFolder.Default));
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("edge://settings", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("--renderer-cmd-prefix=x", false)]
    [InlineData("relative/page", false)]
    [InlineData("https://example.com/a b", false)]
    public void Only_urls_the_browser_can_open_from_its_command_line_are_kept(string url, bool expected)
    {
        Assert.Equal(expected, BrowserFavorites.IsOpenable(url));
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("HTTP://example.com", true)]
    [InlineData("file:///C:/Users/someone/Downloads/tool.exe", false)]
    [InlineData("C:\\Windows\\notepad.exe", false)]
    [InlineData("\\\\server\\share\\x.exe", false)]
    [InlineData("ms-settings:display", false)]
    [InlineData("edge://settings", false)]
    public void Without_the_browser_only_web_pages_go_to_the_default_browser(string url, bool expected)
    {
        Assert.Equal(expected, FavoriteLocator.IsWebPage(url));
    }

    [Fact]
    public void Every_profile_in_Local_State_is_read_with_its_name_and_re_read_when_changed()
    {
        WriteUserData(("Default", "Personal"), ("Profile 2", "Work"));
        var reader = new BrowserFavorites();

        var favorites = reader.Load([_edge], ["Work"]);

        Assert.Equal(4, favorites.Count);
        Assert.Equal(["Default", "Profile 2"], favorites.Select(f => f.ProfileDirectory).Distinct().Order());
        Assert.Equal(["Personal", "Work"], favorites.Select(f => f.ProfileName).Distinct().Order());
        Assert.Same(reader.Load([_edge], ["Work"])[0], reader.Load([_edge], ["Work"])[0]);

        var file = Path.Combine(_userData, "Default", "Bookmarks");
        File.WriteAllText(file, Bookmarks.Replace("Team board", "Team board v2"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Contains(reader.Load([_edge], ["Work"]), f => f.Name == "Team board v2");
        Assert.Equal(5, reader.Load([_edge], ["Work", "Launcher favorites"]).Count(f => f.ProfileDirectory == "Default"));
        Assert.Empty(reader.Load([_edge], []));
        Assert.Empty(reader.Load([BrowserProfile.Edge with { UserDataDirectory = Path.Combine(_dir.Path, "missing") }], ["Work"]));
    }

    // ---- History titles (ported) -----------------------------------------------------------

    [Fact]
    public void History_gives_titles_for_a_favorite_and_the_pages_under_it_from_a_copy()
    {
        WriteUserData(("Default", "Personal"));
        WriteHistory("Default", """
            ('https://tracker.example.com/team', 'Boards - Home', 3),
            ('https://tracker.example.com/team/_items', 'Items - Boards', 2),
            ('https://tracker.example.com/team2', 'Other collection', 4),
            ('https://tracker.example.org/team', 'Boards - Home (other server)', 5),
            ('https://tracker.example.com/team', '', 6)
            """);
        var history = new FavoriteHistory(new DatabaseCopies(_cache));
        var team = Favorite("Team board", "https://tracker.example.com/team");

        var titles = history.TitlesFor([team, Favorite("Nowhere", "https://nowhere.example.net/")]);

        Assert.Equal(["Boards - Home", "Items - Boards"], titles[team.Key].Order());
        Assert.Empty(titles["fav:Edge|Default|https://nowhere.example.net/"]);
        Assert.True(File.Exists(Path.Combine(_cache, "Edge-Default", "History")));

        SqliteConnection.ClearAllPools();
        history.Clear();
        Assert.False(Directory.Exists(_cache));
    }

    [Fact]
    public void Without_History_there_are_no_titles()
    {
        WriteUserData(("Default", "Personal"));

        Assert.Empty(new FavoriteHistory(new DatabaseCopies(_cache)).TitlesFor([Favorite("A", "https://example.com/")]));
    }

    [Fact]
    public void History_is_queried_again_only_after_a_new_copy_or_other_favorites()
    {
        WriteUserData(("Default", "Personal"));
        WriteHistory("Default", "('https://tracker.example.com/team', 'Boards - Home', 3)");
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var history = new FavoriteHistory(new DatabaseCopies(_cache) { Clock = () => now });
        var team = Favorite("Team board", "https://tracker.example.com/team");

        var first = history.TitlesFor([team]);
        Assert.Same(first, history.TitlesFor([team])); // nothing changed: no query, the same answer

        var docs = Favorite("Docs", "https://docs.example.com/");
        Assert.NotSame(first, history.TitlesFor([team, docs])); // other favorites

        var source = Path.Combine(_userData, "Default", "History");
        using (var db = new SqliteConnection($"Data Source={source};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO urls (url, title, last_visit_time) VALUES ('https://tracker.example.com/team/x', 'Items - Boards', 4)";
            command.ExecuteNonQuery();
        }
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(5));
        now += DatabaseCopies.RefreshInterval + TimeSpan.FromSeconds(1);

        var later = history.TitlesFor([team, docs]);
        Assert.Equal(["Boards - Home", "Items - Boards"], later[team.Key].Order());
        SqliteConnection.ClearAllPools();
        history.Clear();
    }

    [Fact]
    public void The_site_icons_copies_are_a_sibling_of_the_favorites_copies()
    {
        var favorites = Directory.CreateDirectory(FavoriteHistory.DefaultRoot).FullName;
        File.WriteAllText(Path.Combine(favorites, "History"), "copy");
        try
        {
            new DatabaseCopies(DatabaseCopies.IconsRoot).DeleteAll(); // what SiteIcons.Clear does

            Assert.True(File.Exists(Path.Combine(favorites, "History")));
            Assert.Equal(DatabaseCopies.DefaultRoot, Path.GetDirectoryName(DatabaseCopies.IconsRoot));
        }
        finally { TestData.DeleteQuietly(DatabaseCopies.DefaultRoot); }
    }

    // ---- open status (ported) --------------------------------------------------------------

    private readonly Favorite _team = new("Team board", "https://tracker.example.com/team", "", BrowserProfile.Edge, "Default", "Default");

    private static HashSet<string> Titles(params string[] titles) => new(titles, StringComparer.OrdinalIgnoreCase);

    private BrowserTab Tab(WmWindow window, string runtimeId, string title, bool active = false, string? url = null) =>
        new(window, 1, runtimeId, title, active, url);

    [Fact]
    public void Open_for_certain_when_an_active_tab_shows_the_page_or_one_under_it()
    {
        var status = FavoriteStatus.Evaluate(_team, Titles("Team board", "Boards - Home"), Titles(),
            [Tab(_edgeThere, "1", "Anything", active: true, url: "tracker.example.com/team/_items/5")]);

        Assert.Same(_edgeThere, status.Window);
        Assert.True(status.Certain);
        Assert.True(status.Active);
    }

    [Fact]
    public void A_title_match_knows_whether_it_is_the_tab_in_front()
    {
        var front = FavoriteStatus.Evaluate(_team, Titles("Team board"), Titles(), [Tab(_edgeHere, "1", "Team board", active: true)]);
        var behind = FavoriteStatus.Evaluate(_team, Titles("Team board"), Titles(), [Tab(_edgeHere, "1", "Team board")]);

        Assert.True(front.IsOpen && front.Active);
        Assert.True(behind.IsOpen && !behind.Active);
    }

    [Fact]
    public void An_active_tab_showing_another_url_is_not_a_title_match()
    {
        var status = FavoriteStatus.Evaluate(_team, Titles("Team board", "Boards - Home"), Titles(),
            [Tab(_edgeHere, "1", "Boards - Home", active: true, url: "https://tracker.example.org/team")]);

        Assert.False(status.IsOpen);
    }

    [Fact]
    public void A_background_tab_title_is_uncertain_when_another_favorite_expects_it_too()
    {
        BrowserTab[] tabs = [Tab(_edgeHere, "1", "Other", active: true, url: "https://other.example.com"), Tab(_edgeHere, "2", "Boards - Home")];

        var unique = FavoriteStatus.Evaluate(_team, Titles("Team board", "Boards - Home"), Titles(), tabs);
        var shared = FavoriteStatus.Evaluate(_team, Titles("Team board", "Boards - Home"), Titles("Boards - Home"), tabs);

        Assert.True(unique.IsOpen && unique.Certain);
        Assert.True(shared.IsOpen && !shared.Certain);
    }

    [Fact]
    public void Closed_when_nothing_matches_or_only_another_browser_has_it()
    {
        var chrome = TestData.Window("Google Chrome", "chrome");

        Assert.False(FavoriteStatus.Evaluate(_team, Titles("Team board"), Titles(),
            [Tab(_edgeHere, "1", "Mail", active: true, url: "https://mail.example.com")]).IsOpen);
        Assert.False(FavoriteStatus.Evaluate(_team, Titles("Team board"), Titles(),
            [Tab(chrome, "1", "Team board"), Tab(chrome, "2", "x", active: true, url: "https://tracker.example.com/team")]).IsOpen);
    }

    [Fact]
    public void A_new_tab_goes_to_a_browser_window_on_the_focused_workspace_then_a_shown_one_then_any()
    {
        var hidden = TestData.Window("Edge A", "msedge", "22");
        var shown = TestData.Window("Edge B", "msedge", "21");
        var here = TestData.Window("Edge C", "msedge", "11");
        var notepad = TestData.Window("Notepad", "notepad", "11");

        Assert.Same(here, FavoriteLocator.BrowserWindows(BrowserProfile.Edge, TestData.TwoMonitors(hidden, shown, here, notepad)).First());
        Assert.Same(shown, FavoriteLocator.BrowserWindows(BrowserProfile.Edge, TestData.TwoMonitors(hidden, shown, notepad)).First());
        Assert.Same(hidden, FavoriteLocator.BrowserWindows(BrowserProfile.Edge, TestData.TwoMonitors(hidden, notepad)).First());
        Assert.Empty(FavoriteLocator.BrowserWindows(BrowserProfile.Edge, TestData.TwoMonitors(notepad)));
    }

    private static readonly WindowProfile PersonalWindow = new("Default", "Personal", false, true);
    private static readonly WindowProfile WorkWindow = new("Profile 1", "Work", false, true);
    private static readonly WindowProfile PrivateWindow = new(null, null, true, true);

    [Fact]
    public void A_new_tab_goes_to_the_nearest_window_of_the_favorites_own_profile()
    {
        var work = _team with { ProfileDirectory = "Profile 1" };
        var near = TestData.Window("Edge near", "msedge");
        var far = TestData.Window("Edge far", "msedge", "13");
        var unknown = TestData.Window("Edge unknown", "msedge", "14");
        var profiles = new Dictionary<WmWindow, WindowProfile> { [near] = PersonalWindow, [far] = WorkWindow, [unknown] = WindowProfile.Unknown };

        Assert.Equal((far, false), FavoriteLocator.NewTabTarget(work, [near, far, unknown], w => profiles[w]));
        // No window of that profile: one whose profile couldn't be told, as before.
        Assert.Equal((unknown, false), FavoriteLocator.NewTabTarget(work, [near, unknown], w => profiles[w]));
        // Only other profiles' and private windows: a new window of the favorite's profile.
        profiles[unknown] = PrivateWindow;
        Assert.Equal(((WmWindow?)null, true), FavoriteLocator.NewTabTarget(work, [near, unknown], w => profiles[w]));
    }

    [Fact]
    public void A_tab_in_another_profiles_window_is_not_the_favorite()
    {
        var work = _team with { ProfileDirectory = "Profile 1" };
        IReadOnlyList<BrowserTab> personal = [Tab(_edgeHere, "1", "x", active: true, url: "https://tracker.example.com/team") with { Profile = PersonalWindow }];
        Assert.False(FavoriteStatus.Evaluate(work, Titles("Team board"), Titles(), personal).IsOpen);
        Assert.True(FavoriteStatus.Evaluate(work, Titles("Team board"), Titles(), [personal[0] with { Profile = WorkWindow }]).IsOpen);
        Assert.True(FavoriteStatus.Evaluate(work, Titles("Team board"), Titles(), [personal[0] with { Profile = null }]).IsOpen);
        Assert.False(FavoriteStatus.Evaluate(work, Titles("Team board"), Titles(),
            [Tab(_edgeHere, "2", "Team board") with { Profile = PersonalWindow }]).IsOpen);
    }

    [Fact]
    public void Live_windows_of_another_profile_are_not_searched()
    {
        var control = new FakeControl();
        control.Address[_edgeHere.Handle] = "tracker.example.com/team";
        control.Profiles[_edgeHere.Handle] = PersonalWindow;

        Assert.Null(FavoriteLocator.Find(_team with { ProfileDirectory = "Profile 1" }, [_edgeHere], Titles("Team board"), control));
        Assert.Same(_edgeHere, FavoriteLocator.Find(_team, [_edgeHere], Titles("Team board"), control));
    }

    // ---- the live check at Enter -----------------------------------------------------------

    private sealed class FakeControl : IBrowserTabControl
    {
        public readonly Dictionary<long, string?> Address = [];
        public readonly Dictionary<long, List<BrowserTab>> Windows = [];
        public readonly Dictionary<string, string> PageOf = [];
        public readonly List<string> Selected = [];
        public readonly Dictionary<long, WindowProfile> Profiles = [];
        public bool AddressFollows = true;

        public WindowProfile ProfileOf(WmWindow window) => Profiles.GetValueOrDefault(window.Handle) ?? WindowProfile.Unknown;

        public string? ReadAddress(WmWindow window) => Address.GetValueOrDefault(window.Handle);
        public IReadOnlyList<BrowserTab> TabsOf(WmWindow window) => Windows.GetValueOrDefault(window.Handle) ?? [];

        public bool Select(BrowserTab tab)
        {
            Selected.Add(tab.RuntimeId);
            if (AddressFollows) Address[tab.Host.Handle] = PageOf.GetValueOrDefault(tab.RuntimeId);
            return true;
        }
    }

    [Fact]
    public void Live_an_address_bar_showing_the_page_wins_without_switching_tabs()
    {
        var control = new FakeControl();
        control.Address[_edgeHere.Handle] = "https://mail.example.com";
        control.Address[_edgeThere.Handle] = "tracker.example.com/team";

        Assert.Same(_edgeThere, FavoriteLocator.Find(_team, [_edgeHere, _edgeThere], Titles("Team board"), control));
        Assert.Empty(control.Selected);
    }

    [Fact]
    public void Live_background_tabs_with_the_title_are_tried_until_the_address_bar_confirms_one()
    {
        var control = new FakeControl();
        control.Address[_edgeHere.Handle] = "https://mail.example.com";
        control.Windows[_edgeHere.Handle] =
        [
            Tab(_edgeHere, "1", "Mail", active: true),
            Tab(_edgeHere, "2", "Boards - Home"),
            Tab(_edgeHere, "3", "Boards - Home"),
        ];
        control.PageOf["2"] = "https://tracker.example.org/team";
        control.PageOf["3"] = "https://tracker.example.com/team";

        Assert.Same(_edgeHere, FavoriteLocator.Find(_team, [_edgeHere], Titles("Boards - Home"), control));
        Assert.Equal(["2", "3"], control.Selected);
    }

    [Fact]
    public void Live_the_original_tab_comes_back_when_no_candidate_is_the_page()
    {
        var control = new FakeControl();
        control.Address[_edgeHere.Handle] = "https://mail.example.com";
        control.Windows[_edgeHere.Handle] = [Tab(_edgeHere, "1", "Mail", active: true), Tab(_edgeHere, "2", "Boards - Home")];
        control.PageOf["1"] = "https://mail.example.com";
        control.PageOf["2"] = "https://tracker.example.org/team";

        Assert.Null(FavoriteLocator.Find(_team, [_edgeHere], Titles("Boards - Home"), control));
        Assert.Equal(["2", "1"], control.Selected);

        // An address bar that never follows the switch gives up after the timeout, and also restores the tab.
        var stuck = new FakeControl { AddressFollows = false };
        stuck.Address[_edgeHere.Handle] = "https://mail.example.com";
        stuck.Windows[_edgeHere.Handle] = control.Windows[_edgeHere.Handle];
        Assert.Null(FavoriteLocator.Find(_team, [_edgeHere], Titles("Boards - Home"), stuck, TimeSpan.FromMilliseconds(50)));
        Assert.Equal(["2", "1"], stuck.Selected);
    }

    [Fact]
    public void The_browser_gets_the_profile_and_the_page_as_separate_arguments()
    {
        var work = _team with { ProfileDirectory = "Profile 1" };

        Assert.Equal("--profile-directory=Default https://tracker.example.com/team", FavoriteLocator.Arguments(_team, newWindow: false));
        Assert.Equal("\"--profile-directory=Profile 1\" --new-window https://tracker.example.com/team", FavoriteLocator.Arguments(work, newWindow: true));
        Assert.Equal("\"a \\\"b\\\" c\\\\\"", FavoriteLocator.Quote("a \"b\" c\\"));
        Assert.Equal("\"\"", FavoriteLocator.Quote(""));
    }

    // ---- the provider ----------------------------------------------------------------------

    private FavoriteSearchProvider Provider(string settingsJson = "{}", IReadOnlyList<BrowserTab>? tabs = null, SiteIcons? icons = null,
        BrowserTabReader? reader = null, params Favorite[] favorites)
    {
        var settings = TestData.Settings(_dir, settingsJson);
        reader ??= new BrowserTabReader([_edge]) { Tabs = tabs ?? [] };
        return new FavoriteSearchProvider(new GlazeClient(), _actions, settings, reader, icons,
            new FavoriteHistory(new DatabaseCopies(_cache)), browsers: [_edge])
        {
            Favorites = favorites.Length > 0 ? favorites :
            [
                Favorite("Team board", "https://tracker.example.com/team"),
                Favorite("Artifacts", "https://artifacts.example.com/ui", "Builds"),
            ],
        };
    }

    private Favorite Favorite(string name, string url, string subfolder = "", string profile = "Default", string? profileName = null) =>
        new(name, url, subfolder, _edge, profile, profileName ?? profile);

    private SearchContext Context(string query, SearchScope scope = SearchScope.All, AliasBook? aliases = null)
    {
        var parsed = Query.Parse(query).ToLower();
        return new(parsed, TestData.Snapshot(_edgeHere, _edgeThere), NoRecents,
            aliases is null || parsed.Text.Length == 0 ? AliasBook.NoHits : aliases.Match(parsed.Text), scope);
    }

    [Fact]
    public void A_favorite_row_names_the_browser_its_subfolder_and_address()
    {
        var provider = Provider();

        var team = Assert.Single(provider.Search(Context("team"))).Item;
        Assert.Equal("Team board", team.Title);
        Assert.Equal("Edge favorite · tracker.example.com/team", team.Subtitle);
        Assert.Equal("★ favorite", team.Badge);
        Assert.Equal("\uE734", team.Glyph);
        Assert.Equal(team.UsageKey, team.Id);
        Assert.Null(team.PreferredIcon);

        var artifacts = Assert.Single(provider.Search(Context("artif"))).Item;
        Assert.Equal("Edge favorite · Builds · artifacts.example.com/ui", artifacts.Subtitle);
    }

    [Fact]
    public void The_profile_is_named_only_when_a_browser_has_favorites_in_several()
    {
        var provider = Provider(favorites:
        [
            Favorite("Team board", "https://tracker.example.com/team", profile: "Default", profileName: "Personal"),
            Favorite("Payroll", "https://pay.example.com/", profile: "Profile 1", profileName: "Work"),
        ]);

        Assert.Equal("Edge favorite (Work) · pay.example.com", Assert.Single(provider.Search(Context("payroll"))).Item.Subtitle);
    }

    [Fact]
    public void Favorites_match_by_name_then_address_then_subfolder()
    {
        var provider = Provider();

        var byUrl = Assert.Single(provider.Search(Context("https://tracker.example"))).Item;
        Assert.Equal("Team board", byUrl.Title);
        Assert.Equal("Edge favorite · ".Length, byUrl.SubtitleMatchStart);

        var byFolder = Assert.Single(provider.Search(Context("builds"))).Item;
        Assert.Equal("Artifacts", byFolder.Title);
        Assert.Equal("Edge favorite · ".Length, byFolder.SubtitleMatchStart);

        // A loose letter-by-letter match only in a scope.
        Assert.Empty(provider.Search(Context("tmbrd")));
        Assert.Single(provider.Search(Context("tmbrd", SearchScope.Tabs)));
    }

    [Fact]
    public void Favorites_stay_off_the_home_screen_and_workspace_queries_but_list_in_the_tabs_scope()
    {
        var provider = Provider();

        Assert.Empty(provider.Search(Context("")));
        Assert.Empty(provider.Search(Context("team @3")));
        Assert.Equal(2, provider.Search(Context("", SearchScope.Tabs)).Count());
    }

    [Fact]
    public void With_home_favorites_on_a_used_favorite_shows_in_recent()
    {
        var usage = new UsageStore(_dir.File("recent-usage.json"));
        var team = Favorite("Team board", "https://tracker.example.com/team");
        var artifacts = Favorite("Artifacts", "https://artifacts.example.com/ui");
        usage.Record(team.Key, "11");
        usage.Record("app:notepad", "11");
        var notepad = new FakeProvider(ResultKind.App, ctx => ctx.IsHome && ctx.Recents.ContainsKey("app:notepad")
            ? new[] { new ProviderResult(TestData.Item("Notepad", "app:notepad"), default) }
            : [], settingKey: ProviderSwitches.AppsKey);
        SearchEngine Home(string json, out FavoriteSearchProvider favorites)
        {
            var settings = TestData.Settings(_dir, json);
            favorites = new FavoriteSearchProvider(new GlazeClient(), _actions, settings, new BrowserTabReader([_edge]), null,
                new FavoriteHistory(new DatabaseCopies(_cache)), browsers: [_edge]) { Favorites = [team, artifacts] };
            return new SearchEngine([notepad, favorites], usage, TestData.Aliases(settings), settings);
        }

        var on = Home("""{ "home": { "favorites": true } }""", out var provider);
        var rows = Rows(on.Search(Query.Parse(""), TestData.Snapshot(_edgeHere)));
        Assert.Equal("Recent", rows[0]);
        Assert.Equal(["Notepad", "Team board"], rows[1..].Order());
        Assert.Equal("★ favorite", on.Search(Query.Parse(""), TestData.Snapshot(_edgeHere)).Single(r => r.Title == "Team board").Badge);
        Assert.Empty(provider.Search(Context("team @3")));

        // Off (the default): the home screen as before.
        var off = Rows(Home("{}", out _).Search(Query.Parse(""), TestData.Snapshot(_edgeHere)));
        Assert.Equal(["Recent", "Notepad"], off);
        Assert.False(TestData.Settings(_dir).Current.Home.Favorites);
    }

    [Fact]
    public void The_badge_says_where_a_favorite_is_open()
    {
        var provider = Provider(tabs:
        [
            Tab(_edgeThere, "1", "Release notes", active: true, url: "tracker.example.com/team/_items/1"),
            Tab(_edgeHere, "2", "Artifacts"),
        ]);

        var team = Assert.Single(provider.Search(Context("team"))).Item;
        Assert.Equal("★ open · ws 13", team.Badge);
        Assert.False(team.BadgeHere);
        var glance = team.Actions(new ActionContext(TestData.Snapshot(_edgeHere, _edgeThere), null))[0].Glance;
        Assert.Equal("Switch to tab · ws 13", glance);

        var artifacts = Assert.Single(provider.Search(Context("artifacts"))).Item;
        Assert.Equal("★ open · ws 11", artifacts.Badge);
        Assert.True(artifacts.BadgeHere);
    }

    [Fact]
    public void History_titles_find_background_tabs_and_shared_titles_get_a_question_mark()
    {
        var provider = Provider(tabs: [Tab(_edgeHere, "1", "Boards - Home")]);
        var team = provider.Favorites[0];
        var artifacts = provider.Favorites[1];
        Assert.Equal("★ favorite", Assert.Single(provider.Search(Context("team"))).Item.Badge);

        provider.HistoryTitles = new Dictionary<string, HashSet<string>> { [team.Key] = Titles("Boards - Home") };
        Assert.Equal("★ open · ws 11", Assert.Single(provider.Search(Context("team"))).Item.Badge);

        provider.HistoryTitles = new Dictionary<string, HashSet<string>>
        {
            [team.Key] = Titles("Boards - Home"),
            [artifacts.Key] = Titles("Boards - Home"),
        };
        var shared = Assert.Single(provider.Search(Context("team"))).Item;
        Assert.Equal("★ open? · ws 11", shared.Badge);
        Assert.Null(shared.Actions(new ActionContext(TestData.Snapshot(_edgeHere), null))[0].Glance);
    }

    [Fact]
    public void Without_open_detection_the_badge_only_says_favorite()
    {
        var provider = Provider("""{ "favorites": { "detectOpen": false } }""",
            tabs: [Tab(_edgeThere, "1", "x", active: true, url: "https://tracker.example.com/team")]);

        Assert.Equal("★ favorite", Assert.Single(provider.Search(Context("team"))).Item.Badge);
    }

    [Fact]
    public void A_favorite_asks_for_its_site_icon_only_with_site_icons_on()
    {
        var icons = new SiteIcons(new DatabaseCopies(_cache));

        Assert.NotNull(Assert.Single(Provider(icons: icons).Search(Context("team"))).Item.PreferredIcon);
        Assert.Null(Assert.Single(Provider("""{ "browserTabs": { "siteIcons": false } }""", icons: icons).Search(Context("team"))).Item.PreferredIcon);
    }

    [Fact]
    public void Enter_opens_the_favorite_and_Ctrl_K_offers_a_new_tab_a_new_window_the_url_and_aliases()
    {
        var item = Assert.Single(Provider().Search(Context("team"))).Item;

        var actions = item.Actions(new ActionContext(TestData.Snapshot(_edgeHere), null));

        Assert.Equal(["Open", "Open in new tab", "Open in new window", "Copy URL"], actions.Select(a => a.Title));
        Assert.Equal(item.UsageKey, item.AliasKey);
        Assert.Equal("Open in new window", actions[0].Shifted?.Title);
        Assert.Equal(KeyChord.CtrlEnter, actions[1].Shortcut);
        Assert.Equal("https://tracker.example.com/team", actions[3].Detail);
        Assert.True(actions[3].Flags.HasFlag(ActionFlags.NoUsage));
        Assert.Null(actions[0].Glance);
        Assert.Equal("Shift+↵ Open in new window", ActionKits.ShiftHint(actions[0].Shifted!));
    }

    [Fact]
    public void An_alias_finds_a_favorite()
    {
        var team = Favorite("Team board", "https://tracker.example.com/team");
        var settings = TestData.Settings(_dir, $$"""{ "aliases": { "tb": "{{team.Key}}" } }""");
        var aliases = TestData.Aliases(settings);
        var provider = new FavoriteSearchProvider(new GlazeClient(), _actions, settings, new BrowserTabReader([_edge]),
            history: new FavoriteHistory(new DatabaseCopies(_cache)), browsers: [_edge]) { Favorites = [team] };

        var item = Assert.Single(provider.Search(Context("tb", aliases: aliases))).Item;

        Assert.Equal("tb", item.MatchedAlias);
        Assert.Equal("Team board", provider.DescribeAlias(team.Key));
        Assert.Null(provider.DescribeAlias("fav:Edge|Default|https://gone.example.com/"));
    }

    [Fact]
    public async Task Refresh_reads_bookmarks_joins_the_tab_read_with_addresses_and_loads_History_titles()
    {
        WriteUserData(("Default", "Personal"));
        WriteHistory("Default", "('https://tracker.example.com/team/x', 'Boards - Home', 1)");
        var reads = new List<bool>();
        var reader = new BrowserTabReader([_edge])
        {
            ReadOverride = (_, address) => { lock (reads) reads.Add(address); return [Tab(_edgeHere, "1", "Boards - Home")]; },
        };
        var provider = Provider("""{ "favorites": { "folders": ["Work"] } }""", reader: reader);
        var changed = new TaskCompletionSource();
        provider.Changed += () => changed.TrySetResult();
        provider.Favorites = [];

        var snapshot = TestData.Snapshot(_edgeHere);
        await provider.RefreshAsync(snapshot);
        await provider.TitlesLoaded;
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(provider.Offers);
        Assert.Equal(["Team board", "Other tracker"], provider.Favorites.Select(f => f.Name));
        Assert.Equal([true], reads);
        Assert.Equal("★ open · ws 11", Assert.Single(provider.Search(Context("team board"))).Item.Badge);

        // The tab results' own request for the same open joins the read too.
        await reader.RefreshAsync(snapshot, readAddress: true);
        Assert.Equal([true], reads);
    }

    [Fact]
    public async Task Without_bookmark_folders_of_those_names_nothing_is_read_and_nothing_shows()
    {
        WriteUserData(WithoutLauncherFolder, ("Default", "Personal"));
        int reads = 0;
        var reader = new BrowserTabReader([_edge]) { ReadOverride = (_, _) => { Interlocked.Increment(ref reads); return []; } };
        var provider = Provider(reader: reader);
        provider.Favorites = [];

        await provider.RefreshAsync(TestData.Snapshot(_edgeHere));

        Assert.False(provider.Offers);
        Assert.Empty(provider.Search(Context("team")));
        Assert.Empty(provider.Search(Context("", SearchScope.Tabs)));
        Assert.Equal(0, reads);
        Assert.False(Directory.Exists(_cache));
    }

    // ---- in the engine ---------------------------------------------------------------------

    private SearchEngine Engine(SettingsStore settings, params ISearchProvider[] providers) =>
        new(providers, new UsageStore(_dir.File("usage.json")), TestData.Aliases(settings), settings);

    private static ProviderResult[] Many(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => TestData.Hit($"{prefix}{i}", score: 500 - i)).ToArray();

    private static string[] Rows(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToArray();

    [Fact]
    public void Favorites_have_their_own_section_after_browser_tabs_and_show_in_the_tabs_scope_only()
    {
        var settings = TestData.Settings(_dir);
        var engine = Engine(settings,
            new FakeProvider(ResultKind.Favorite, _ => Many("f", 4), settingKey: ProviderSwitches.FavoritesKey),
            new FakeProvider(ResultKind.ExplorerTab, _ => Many("e", 1), settingKey: ProviderSwitches.ExplorerTabsKey),
            new FakeProvider(ResultKind.Tab, _ => Many("t", 1), settingKey: ProviderSwitches.TabsKey),
            new FakeProvider(ResultKind.Window, TestData.Hit("w0", MatchQuality.Exact, 1000)));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot());

        Assert.Equal(["Top hit", "w0", "Browser tabs", "t0", "Favorites", "f0", "f1", "f2", "Show all 4 favorites", "Explorer tabs", "e0"], Rows(rows));
        Assert.Equal("^ for all", rows.Single(r => r.Title == "Favorites").Subtitle);
        Assert.Equal(SearchScope.Tabs, rows.Single(r => r.Title == "Show all 4 favorites").ScopeLink);
        Assert.Equal(6, engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Tabs).Count);
        Assert.DoesNotContain("f0", Rows(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Windows)));
    }

    [Fact]
    public async Task The_settings_switch_favorites_off_or_size_their_section()
    {
        var favorites = new FakeRefreshingProvider(ResultKind.Favorite, ProviderSwitches.FavoritesKey);
        var off = TestData.Settings(_dir, """{ "search": { "providers": { "favorites": false } } }""");
        await Engine(off, favorites).RefreshAsync(TestData.Snapshot());
        Assert.Equal(0, favorites.Refreshes);

        var fake = new FakeProvider(ResultKind.Favorite, _ => Many("f", 4), settingKey: ProviderSwitches.FavoritesKey);
        var two = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "favorites": 2 } } }""");
        Assert.Equal(["Top hit", "f0", "Favorites", "f1", "f2", "Show all 4 favorites"], Rows(Engine(two, fake).Search(Query.Parse("x"), TestData.Snapshot())));
        var zero = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "favorites": 0 } } }""");
        Assert.Empty(Engine(zero, fake).Search(Query.Parse("x"), TestData.Snapshot()));
        Assert.Equal(4, Engine(zero, fake).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Tabs).Count);
    }

    [Fact]
    public async Task With_no_bookmark_folders_the_results_and_scope_chips_are_as_before()
    {
        WriteUserData(WithoutLauncherFolder, ("Default", "Personal"));
        var settings = TestData.Settings(_dir, """{ "search": { "providers": { "tabs": false, "explorerTabs": false } } }""");
        ISearchProvider[] today =
        [
            new FakeProvider(ResultKind.Window, _ => Many("w", 2), settingKey: ProviderSwitches.WindowsKey),
            new FakeProvider(ResultKind.App, _ => Many("a", 3), settingKey: ProviderSwitches.AppsKey),
            new FakeProvider(ResultKind.Tab, _ => Many("t", 2), settingKey: ProviderSwitches.TabsKey),
        ];
        var favorites = Provider(reader: new BrowserTabReader([_edge]) { ReadOverride = (_, _) => [] });
        var withFavorites = Engine(settings, [.. today, favorites]);
        await withFavorites.RefreshAsync(TestData.Snapshot(_edgeHere));
        var before = Engine(settings, today);

        foreach (var scope in new[] { SearchScope.All, SearchScope.Tabs, SearchScope.Windows })
            foreach (var query in new[] { "", "x", "team" })
                Assert.Equal(Rows(before.Search(Query.Parse(query), TestData.Snapshot(_edgeHere), scope)),
                    Rows(withFavorites.Search(Query.Parse(query), TestData.Snapshot(_edgeHere), scope)));
        Assert.Equal(before.AvailableScopes(), withFavorites.AvailableScopes());
        Assert.DoesNotContain(SearchScope.Tabs, withFavorites.AvailableScopes());

        // With favorites, the Tabs chip comes back for them.
        favorites.Favorites = [Favorite("Team board", "https://tracker.example.com/team")];
        Assert.Contains(SearchScope.Tabs, withFavorites.AvailableScopes());
    }

    // ---- settings --------------------------------------------------------------------------

    [Fact]
    public void Favorite_settings_default_on_clean_up_and_keep_unknown_keys()
    {
        var defaults = TestData.Settings(_dir).Current;
        Assert.Equal(["Launcher favorites"], defaults.Favorites.Folders);
        Assert.True(defaults.Favorites.DetectOpen);
        Assert.True(defaults.Search.Providers.Favorites);
        Assert.True(defaults.Search.Providers.IsOn(ProviderSwitches.FavoritesKey));
        Assert.Equal(3, defaults.Search.SectionSizes.Favorites);
        Assert.Equal(3, defaults.Search.SectionSizes.For(ResultKind.Favorite));

        Assert.Equal(["Launcher favorites"], TestData.Settings(_dir, """{ "favorites": null }""").Current.Favorites.Folders);
        Assert.Equal(["Launcher favorites"], TestData.Settings(_dir, """{ "favorites": { "folders": null } }""").Current.Favorites.Folders);
        Assert.Empty(TestData.Settings(_dir, """{ "favorites": { "folders": [] } }""").Current.Favorites.Folders);

        var settings = TestData.Settings(_dir, """
            { "favorites": { "folders": [" Work ", "", "work", "Docs", null], "detectOpen": false, "future": 7 },
              "search": { "sectionSizes": { "favorites": 99 } } }
            """);
        Assert.Equal(["Work", "Docs"], settings.Current.Favorites.Folders);
        Assert.False(settings.Current.Favorites.DetectOpen);
        Assert.Equal(SectionSizes.Max, settings.Current.Search.SectionSizes.Favorites);
        Assert.True(settings.Update(s => s.Search.Providers.Set(ProviderSwitches.FavoritesKey, false)));
        var saved = File.ReadAllText(settings.FilePath);
        Assert.Contains("\"future\": 7", saved);
        Assert.Contains("\"favorites\": false", saved);
    }

    // ---- helpers ---------------------------------------------------------------------------

    private void WriteUserData(params (string Directory, string Name)[] profiles) => WriteUserData(Bookmarks, profiles);

    private void WriteUserData(string bookmarks, params (string Directory, string Name)[] profiles)
    {
        Directory.CreateDirectory(_userData);
        var cache = string.Join(",", profiles.Select(p => $"\"{p.Directory}\": {{ \"name\": \"{p.Name}\" }}"));
        File.WriteAllText(Path.Combine(_userData, "Local State"), $"{{ \"profile\": {{ \"info_cache\": {{ {cache} }} }} }}");
        foreach (var (directory, _) in profiles)
        {
            Directory.CreateDirectory(Path.Combine(_userData, directory));
            File.WriteAllText(Path.Combine(_userData, directory, "Bookmarks"), bookmarks);
        }
    }

    private void WriteHistory(string profile, string rows)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(_userData, profile, "History")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT, last_visit_time INTEGER);
            INSERT INTO urls (url, title, last_visit_time) VALUES {rows};
            """;
        command.ExecuteNonQuery();
    }
}
