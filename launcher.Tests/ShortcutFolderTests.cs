using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary>Shortcut folders (<c>indexedFolders</c>): reading them (ported from the older launcher's <c>PlacesTests</c>, on
/// synthetic temp folders), never touching the network, watching them, the provider's rows and actions, the engine and the
/// settings.</summary>
public sealed class ShortcutFolderTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _root;
    private readonly string _targets;

    public ShortcutFolderTests()
    {
        _root = Directory.CreateDirectory(_dir.File("launcher shortcuts")).FullName;
        _targets = Directory.CreateDirectory(_dir.File("targets")).FullName;
    }

    public void Dispose()
    {
        ExplorerFolders.Shared = null;
        _dir.Dispose();
    }

    /// <summary>Answers like the real file system, records every path it was asked about, and treats the given drive
    /// letters as mapped network drives.</summary>
    private sealed class RecordingProbe(params char[] remoteDrives) : IPathProbe
    {
        public List<string> Checked { get; } = [];

        public bool DirectoryExists(string path)
        {
            lock (Checked) Checked.Add(path);
            return Directory.Exists(path);
        }

        public bool IsRemoteDrive(char letter) => remoteDrives.Contains(char.ToUpperInvariant(letter));

        /// <summary>No UNC path and no path on a "network" drive was ever checked.</summary>
        public void AssertNoNetworkPath()
        {
            lock (Checked)
                Assert.DoesNotContain(Checked, p => p.StartsWith(@"\\", StringComparison.Ordinal)
                    || p.Length >= 2 && p[1] == ':' && remoteDrives.Contains(char.ToUpperInvariant(p[0])));
        }
    }

    /// <summary>A drive letter nothing is mapped to here, used as a pretend network drive.</summary>
    private static char UnusedDrive() =>
        "ZYXWVUTSRQ".First(c => !DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == c));

    private static IndexedFolder[] Roots(params string[] paths) => paths.Select(p => new IndexedFolder { Path = p }).ToArray();

    private string Url(string name, string url, string? iconFile = null, string? folder = null)
    {
        var path = Path.Combine(folder ?? _root, name + ".url");
        File.WriteAllText(path, $"[InternetShortcut]\r\nURL={url}\r\n" + (iconFile is null ? "" : $"IconFile={iconFile}\r\n"));
        return path;
    }

    private string Link(string name, string target, string? folder = null, bool unresolved = false)
    {
        var path = Path.Combine(folder ?? _root, name + ".lnk");
        if (unresolved) WriteUnresolvedLink(path, target);
        else ShellLink.Create(path, target);
        return path;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SHSimpleIDListFromPath(string path);

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern uint ILGetSize(IntPtr pidl);

    /// <summary>
    /// A <c>.lnk</c> written byte by byte (MS-SHLLINK: header + a simple ID list, no attributes), like one saved while its
    /// share was unreachable. Making it through <c>IShellLink</c> would look the server up (seconds per link); this never
    /// touches the network, so the tests don't either.
    /// </summary>
    private static void WriteUnresolvedLink(string path, string target)
    {
        var pidl = SHSimpleIDListFromPath(target);
        Assert.NotEqual(IntPtr.Zero, pidl);
        try
        {
            var idList = new byte[ILGetSize(pidl)];
            System.Runtime.InteropServices.Marshal.Copy(pidl, idList, 0, idList.Length);
            using var stream = File.Create(path);
            using var w = new BinaryWriter(stream);
            w.Write(0x4C);                                                        // header size
            w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray()); // CLSID_ShellLink
            w.Write(0x01 | 0x80);                                                 // HasLinkTargetIDList | IsUnicode
            w.Write(0);                                                           // file attributes: unknown
            w.Write(new byte[24]);                                                // creation, access, write times
            w.Write(0);                                                           // file size
            w.Write(0);                                                           // icon index
            w.Write(1);                                                           // SW_SHOWNORMAL
            w.Write((short)0);                                                    // hotkey
            w.Write(new byte[10]);                                                // reserved
            w.Write((ushort)idList.Length);
            w.Write(idList);                                                      // ends with its 0x0000 terminator
            w.Write(0);                                                           // no extra data blocks
        }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pidl); }
    }

    // ---- reading (ported) --------------------------------------------------------------------

    [Fact]
    public void Scan_indexes_shortcuts_links_and_files_with_subfolders_as_groups()
    {
        var projects = Directory.CreateDirectory(Path.Combine(_targets, "Projects")).FullName;
        var notes = Path.Combine(_targets, "notes.txt");
        File.WriteAllText(notes, "x");
        Link("My projects", projects);
        Url("Wiki", "https://wiki.example.com/home");
        File.WriteAllText(Path.Combine(_root, "readme.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "desktop.ini"), "[.ShellClassInfo]");
        var hidden = Path.Combine(_root, "hidden.txt");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var network = Directory.CreateDirectory(Path.Combine(_root, "Network")).FullName;
        Link("Notes", notes, network);

        var items = new ShortcutFolders().Scan(Roots(_root)).ToDictionary(p => p.Name);

        Assert.Equal(["My projects", "Notes", "Wiki", "readme.txt"], items.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(ShortcutKind.Folder, items["My projects"].Kind);
        Assert.Equal(projects, items["My projects"].Target);
        Assert.Equal("launcher shortcuts", items["My projects"].Group);
        Assert.Equal(ShortcutKind.WebLink, items["Wiki"].Kind);
        Assert.Equal("https://wiki.example.com/home", items["Wiki"].Target);
        Assert.Equal(ShortcutKind.LinkedFile, items["Notes"].Kind);
        Assert.Equal(notes, items["Notes"].Target);
        Assert.Equal("launcher shortcuts › Network", items["Notes"].Group);
        Assert.EndsWith("Notes.lnk", items["Notes"].File);
        Assert.Equal(ShortcutKind.File, items["readme.txt"].Kind);
        Assert.All(items.Values, i => Assert.Equal(Shortcut.DefaultBadge, i.Badge));
        Assert.All(items.Values, i => Assert.False(i.IsNetwork));
    }

    [Fact]
    public void Missing_network_and_blank_roots_are_skipped_without_touching_them()
    {
        var drive = UnusedDrive();
        var probe = new RecordingProbe(drive);

        var items = new ShortcutFolders(probe).Scan(Roots(Path.Combine(_root, "missing"), @"\\server\share", $@"{drive}:\shortcuts", "  "));

        Assert.Empty(items);
        probe.AssertNoNetworkPath();
    }

    [Fact]
    public void Each_folder_has_its_badge_and_a_repeated_folder_is_read_once()
    {
        Url("Wiki", "https://wiki.example.com/home");

        var items = new ShortcutFolders().Scan([new IndexedFolder { Path = _root, Badge = " Work " }, new IndexedFolder { Path = _root + "\\" }]);

        Assert.Equal("Work", Assert.Single(items).Badge);
    }

    [Theory]
    [InlineData(@"\\server\share\public", null, true, true)]
    [InlineData(@"\\server\share\public\", null, true, true)]
    [InlineData(@"\\server\share\report.xlsx", null, true, false)]
    [InlineData(@"\\server\share\v1.2", true, true, true)]
    [InlineData(@"C:\definitely\missing\tool.exe", null, false, false)]
    [InlineData(@"C:\definitely\missing\folder", false, false, false)]
    public void Folder_targets_are_recognised_without_touching_network_ones(string target, bool? saved, bool network, bool expected)
    {
        var probe = new RecordingProbe();

        Assert.Equal(expected, ShortcutFolders.IsFolderTarget(target, saved, network, probe));
        probe.AssertNoNetworkPath();
    }

    [Theory]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\?\UNC\server\share\x", true)]
    [InlineData("//server/share", true)]
    [InlineData(@"\\?\C:\work", false)]
    [InlineData(@"C:\work", false)]
    [InlineData(@"N:\projects", true)]
    [InlineData(@"n:\projects", true)]
    [InlineData("relative", false)]
    public void Network_paths_are_unc_paths_and_mapped_network_drives(string path, bool expected)
    {
        Assert.Equal(expected, ShortcutFolders.IsNetwork(path, new RecordingProbe('N')));
    }

    [Fact]
    public void A_shortcut_to_a_network_share_is_a_network_folder_and_the_share_is_never_probed()
    {
        var file = Link("Public share", @"\\server\share\public", unresolved: true);
        var probe = new RecordingProbe();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var item = ShortcutFolders.Read(file, "launcher shortcuts", probe);

        // Looking the server up takes seconds (about 5 s here); reading the stored target takes milliseconds.
        Assert.InRange(clock.ElapsedMilliseconds, 0, 2000);

        Assert.NotNull(item);
        Assert.Equal(ShortcutKind.Folder, item.Kind);
        Assert.True(item.IsNetwork);
        Assert.Equal(@"\\server\share\public", item.Target);
        Assert.Null(item.IconPath);
        probe.AssertNoNetworkPath();
    }

    [Fact]
    public void A_shortcut_on_a_mapped_network_drive_is_network_too()
    {
        var drive = UnusedDrive();
        var file = Link("Mapped projects", $@"{drive}:\Projects", unresolved: true);
        Link("Mapped report", $@"{drive}:\reports\q3.xlsx", unresolved: true);
        var probe = new RecordingProbe(drive);

        var items = new ShortcutFolders(probe).Scan(Roots(_root)).ToDictionary(i => i.Name);

        Assert.True(items["Mapped projects"].IsNetwork);
        Assert.Equal(ShortcutKind.Folder, items["Mapped projects"].Kind);
        Assert.Equal(file, items["Mapped projects"].File);
        Assert.True(items["Mapped report"].IsNetwork);
        Assert.Equal(ShortcutKind.LinkedFile, items["Mapped report"].Kind);
        Assert.All(items.Values, i => Assert.Null(i.IconPath));
        probe.AssertNoNetworkPath();
    }

    [Fact]
    public void A_web_link_with_a_network_icon_gets_no_shell_icon()
    {
        var plain = Url("Wiki", "https://wiki.example.com");
        var networkIcon = Url("Intranet", "https://intranet.example.com", iconFile: @"\\server\share\icons\intranet.ico");

        Assert.Equal(plain, ShortcutFolders.Read(plain, "g")!.IconPath);
        Assert.Null(ShortcutFolders.Read(networkIcon, "g")!.IconPath);
        Assert.Null(ShortcutFolders.Read(Url("Empty", ""), "g"));
    }

    [Fact]
    public void Scan_picks_up_changed_shortcuts()
    {
        var folders = new ShortcutFolders();
        var url = Url("Link", "https://one.example.com");
        Assert.Equal("https://one.example.com", folders.Scan(Roots(_root)).Single().Target);

        Url("Link", "https://two.example.com");
        File.SetLastWriteTimeUtc(url, DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("https://two.example.com", folders.Scan(Roots(_root)).Single().Target);
    }

    // ---- watching ------------------------------------------------------------------------------

    private static async Task Within(Task task, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) != task) Assert.Fail($"timed out waiting for {what}");
        await task;
    }

    [Fact]
    public async Task A_new_shortcut_shows_up_through_the_watcher()
    {
        var store = TestData.Settings(_dir, $$"""{ "indexedFolders": [ { "path": {{System.Text.Json.JsonSerializer.Serialize(_root)}} } ] }""");
        using var index = new ShortcutFolderIndex(store, null, debounceMs: 50);
        await index.StartAsync();
        Assert.Empty(index.Items);
        var changed = new TaskCompletionSource();
        index.Changed += () => changed.TrySetResult();

        Url("Wiki", "https://wiki.example.com");

        await Within(changed.Task, "the watcher");
        Assert.Equal("Wiki", Assert.Single(index.Items).Name);
    }

    [Fact]
    public async Task Changing_the_setting_rescans_and_a_folder_made_later_is_found_on_open()
    {
        var later = Path.Combine(_dir.Path, "made later");
        var store = TestData.Settings(_dir);
        using var index = new ShortcutFolderIndex(store, null, debounceMs: 50);
        await index.StartAsync();
        Assert.Empty(index.Roots);

        store.Update(s => s.IndexedFolders = [new IndexedFolder { Path = later, Badge = "Later" }]);
        await Within(index.LastScan, "the rescan");
        Assert.Single(index.Roots);
        Assert.Empty(index.Items);

        Directory.CreateDirectory(later);
        Url("Docs", "https://docs.example.com", folder: later);
        await Within(index.CheckRootsAsync(), "the open check");
        await Within(index.LastScan, "the scan");

        var item = Assert.Single(index.Items);
        Assert.Equal(("Docs", "Later"), (item.Name, item.Badge));
    }

    // ---- the provider ----------------------------------------------------------------------------

    private Shortcut Item(string name, ShortcutKind kind, string target, string group = "launcher shortcuts", bool network = false,
        string badge = Shortcut.DefaultBadge)
    {
        var file = Path.Combine(_root, name + (kind == ShortcutKind.WebLink ? ".url" : kind == ShortcutKind.File ? "" : ".lnk"));
        return new Shortcut(name, file, kind, kind == ShortcutKind.File ? file : target, network,
            network ? null : kind == ShortcutKind.Folder ? target : file, group, badge);
    }

    private (ShortcutSearchProvider Provider, ShortcutFolderIndex Index, SettingsStore Settings) Provider(params Shortcut[] items)
    {
        var settings = TestData.Settings(_dir);
        var index = new ShortcutFolderIndex(settings, null) { Items = items };
        return (new ShortcutSearchProvider(index, TestData.Aliases(settings)), index, settings);
    }

    private static SearchContext Context(string text, SearchScope scope = SearchScope.All, IReadOnlyDictionary<string, double>? recents = null) =>
        new(Query.Parse(text) with { Text = Query.Parse(text).Text.ToLowerInvariant() }, TestData.Snapshot(),
            recents ?? new Dictionary<string, double>(), AliasBook.NoHits, scope);

    private static string[] Titles(IEnumerable<ProviderResult> results) => results.Select(r => r.Item.Title).ToArray();

    [Fact]
    public void A_row_has_the_kind_group_and_target_and_the_folders_badge()
    {
        var projects = Directory.CreateDirectory(Path.Combine(_targets, "Projects")).FullName;
        var (provider, _, _) = Provider(Item("My projects", ShortcutKind.Folder, projects, badge: "Work"));

        var row = Assert.Single(provider.Search(Context("my proj"))).Item;

        Assert.Equal("My projects", row.Title);
        Assert.Equal($"Folder · launcher shortcuts · {projects}", row.Subtitle);
        Assert.Equal("Work", row.Badge);
        Assert.Equal(projects, row.IconPath);
        Assert.Equal(projects, row.BrowsePath);
        Assert.StartsWith(Shortcut.KeyPrefix, row.UsageKey);
        Assert.DoesNotContain("path:", row.UsageKey);
        Assert.Equal(row.UsageKey, row.Id);
    }

    [Fact]
    public void Network_and_web_rows_say_so_and_never_browse_or_look_up_a_shell_icon()
    {
        var (provider, _, _) = Provider(
            Item("Public share", ShortcutKind.Folder, @"\\server\share\public", network: true),
            Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com/home"),
            Item("Control panel", ShortcutKind.ShellItem, ""));

        var rows = provider.Search(Context("", SearchScope.Files)).ToDictionary(r => r.Item.Title, r => r.Item);

        Assert.Equal(@"Network folder · launcher shortcuts · \\server\share\public", rows["Public share"].Subtitle);
        Assert.Null(rows["Public share"].IconPath);
        Assert.Null(rows["Public share"].BrowsePath);
        Assert.Equal("Link · launcher shortcuts · https://wiki.example.com/home", rows["Wiki"].Subtitle);
        Assert.Equal("Shortcut · launcher shortcuts", rows["Control panel"].Subtitle);
        Assert.All(rows.Values, r => Assert.Equal(Shortcut.DefaultBadge, r.Badge));
    }

    [Fact]
    public void Rows_match_by_name_then_target_then_group_with_the_subtitle_highlighted()
    {
        var (provider, _, _) = Provider(
            Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com/home"),
            Item("Notes", ShortcutKind.LinkedFile, @"C:\docs\notes.txt", group: "launcher shortcuts › Team"));

        var byTarget = Assert.Single(provider.Search(Context("example.com"))).Item;
        Assert.Equal("Wiki", byTarget.Title);
        Assert.StartsWith("https://wiki.example.com", byTarget.Subtitle[byTarget.SubtitleMatchStart!.Value..]);

        var byGroup = Assert.Single(provider.Search(Context("team"))).Item;
        Assert.Equal("Notes", byGroup.Title);
        Assert.StartsWith("launcher shortcuts › Team", byGroup.Subtitle[byGroup.SubtitleMatchStart!.Value..]);

        var byName = Assert.Single(provider.Search(Context("notes"))).Item;
        Assert.Null(byName.SubtitleMatchStart);
    }

    [Fact]
    public void Home_shows_only_recents_with_at_N_nothing_and_the_files_scope_lists_all()
    {
        var wiki = Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com");
        var (provider, _, _) = Provider(wiki, Item("Notes", ShortcutKind.LinkedFile, @"C:\docs\notes.txt"));

        Assert.Empty(provider.Search(Context("")));
        Assert.Equal(["Wiki"], Titles(provider.Search(Context("", recents: new Dictionary<string, double> { [wiki.Key] = 1 }))));
        Assert.Equal(["Wiki", "Notes"], Titles(provider.Search(Context("", SearchScope.Files))));
        Assert.Empty(provider.Search(Context("wiki @3")));
    }

    [Fact]
    public void Loose_letter_matches_show_only_in_the_files_scope()
    {
        var (provider, _, _) = Provider(Item("Wiki", ShortcutKind.WebLink, "https://w.example.com"));

        Assert.Empty(provider.Search(Context("wk")));
        Assert.Single(provider.Search(Context("wk", SearchScope.Files)));
    }

    [Fact]
    public void Offers_only_with_items()
    {
        var (provider, index, _) = Provider();
        Assert.False(provider.Offers);
        index.Items = [Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com")];
        Assert.True(provider.Offers);
        Assert.Equal("Wiki", provider.Describe(index.Items[0].Key));
    }

    // ---- actions ---------------------------------------------------------------------------------

    private static string[] ActionTitles(IReadOnlyList<ResultAction> actions) => actions.Select(a => a.Title).ToArray();

    private static IReadOnlyList<ResultAction> ActionsOf(ShortcutSearchProvider provider, string query) =>
        provider.Search(Context(query, SearchScope.Files)).Single().Item.Actions(new ActionContext(TestData.Snapshot(), null));

    [Fact]
    public void A_local_folder_opens_like_any_folder_and_has_the_folder_actions()
    {
        var projects = Directory.CreateDirectory(Path.Combine(_targets, "Projects")).FullName;
        var (provider, _, _) = Provider(Item("My projects", ShortcutKind.Folder, projects));

        var actions = ActionsOf(provider, "my projects");

        Assert.Equal(["Open", "Open shell here", "Open file location", "Copy path", "Open shortcut location", "Add alias…"], ActionTitles(actions));
        Assert.Null(actions[0].Shifted);
        Assert.Equal(projects, actions.Single(a => a.Title == "Copy path").Detail);
        Assert.NotNull(ResultAction.Find(actions, KeyChord.CtrlEnter, allowConfirm: false));
    }

    [Fact]
    public void With_folders_in_tabs_shift_enter_opens_a_new_window()
    {
        ExplorerFolders.Shared = new ExplorerFolders(TestData.Settings(_dir, """{ "folders": { "openIn": "tab" } }"""),
            new ExplorerTabs(new StaWorker("test")), new GlazeClient(), new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity()));
        var (provider, _, _) = Provider(Item("Public share", ShortcutKind.Folder, @"\\server\share\public", network: true));

        var actions = ActionsOf(provider, "public");

        Assert.Equal("Open in new window", actions[0].Shifted?.Title);
    }

    [Fact]
    public void A_network_folder_has_no_shell_and_nothing_that_reads_it()
    {
        var (provider, _, _) = Provider(Item("Public share", ShortcutKind.Folder, @"\\server\share\public", network: true));

        Assert.Equal(["Open", "Open file location", "Copy path", "Open shortcut location", "Add alias…"], ActionTitles(ActionsOf(provider, "public")));
    }

    [Fact]
    public void A_shortcut_to_a_program_opens_the_shortcut_and_offers_the_programs_file_actions()
    {
        var (provider, _, _) = Provider(
            Item("Tool", ShortcutKind.LinkedFile, @"C:\tools\tool.exe"),
            Item("Report", ShortcutKind.LinkedFile, @"\\server\share\report.xlsx", network: true));

        var tool = ActionsOf(provider, "tool");
        Assert.Equal("Open", tool[0].Title);
        Assert.Equal("Open file location", ResultAction.Find(tool, KeyChord.CtrlEnter, false)?.Title);
        Assert.Equal(@"C:\tools", tool.Single(a => a.Title == "Open file location").Detail);
        Assert.Equal("Run as administrator", ResultAction.Find(tool, KeyChord.CtrlShiftEnter, false)?.Title);
        Assert.Contains("Open shell in its folder", ActionTitles(tool));
        Assert.Contains("Open shortcut location", ActionTitles(tool));
        Assert.Equal(_root, tool.Single(a => a.Title == "Open shortcut location").Detail);

        Assert.Equal(["Open", "Open file location", "Copy path", "Open shortcut location", "Add alias…"], ActionTitles(ActionsOf(provider, "report")));
    }

    [Fact]
    public void Web_links_files_and_shell_items_have_their_own_actions()
    {
        var (provider, _, _) = Provider(
            Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com"),
            Item("readme.txt", ShortcutKind.File, ""),
            Item("Control panel", ShortcutKind.ShellItem, ""));

        Assert.Equal(["Open", "Copy URL", "Open file location", "Add alias…"], ActionTitles(ActionsOf(provider, "wiki")));
        var file = ActionsOf(provider, "readme");
        Assert.Equal("Open", file[0].Title);
        Assert.Equal(Path.Combine(_root, "readme.txt"), file.Single(a => a.Title == "Copy path").Detail);
        Assert.Equal(["Open", "Open file location", "Copy path", "Add alias…"], ActionTitles(ActionsOf(provider, "control")));
    }

    // ---- in the engine ---------------------------------------------------------------------------

    private SearchEngine Engine(SettingsStore settings, params ISearchProvider[] providers) =>
        new(providers, new UsageStore(_dir.File("usage.json")), TestData.Aliases(settings), settings);

    private static ProviderResult[] Many(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => TestData.Hit($"{prefix}{i}", score: 500 - i)).ToArray();

    private static string[] Rows(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToArray();

    [Fact]
    public void Shortcuts_have_their_own_section_after_apps_and_show_in_the_files_scope_only()
    {
        var settings = TestData.Settings(_dir);
        var engine = Engine(settings,
            new FakeProvider(ResultKind.Shortcut, _ => Many("s", 5), settingKey: ProviderSwitches.ShortcutsKey),
            new FakeProvider(ResultKind.File, _ => Many("f", 1), settingKey: ProviderSwitches.FilesKey),
            new FakeProvider(ResultKind.App, _ => Many("a", 1), settingKey: ProviderSwitches.AppsKey),
            new FakeProvider(ResultKind.Window, TestData.Hit("w0", MatchQuality.Exact, 1000)));

        var rows = engine.Search(Query.Parse("x"), TestData.Snapshot());

        Assert.Equal(["Top hit", "w0", "Apps", "a0", "Shortcuts", "s0", "s1", "s2", "s3", "Show all 5 shortcuts", "Files and folders", "f0"], Rows(rows));
        Assert.Equal("? for all", rows.Single(r => r.Title == "Shortcuts").Subtitle);
        Assert.Equal(SearchScope.Files, rows.Single(r => r.Title == "Show all 5 shortcuts").ScopeLink);
        Assert.Equal(6, engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Files).Count);
        Assert.DoesNotContain("s0", Rows(engine.Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Apps)));
    }

    [Fact]
    public async Task The_settings_switch_shortcuts_off_or_size_their_section()
    {
        var shortcuts = new FakeRefreshingProvider(ResultKind.Shortcut, ProviderSwitches.ShortcutsKey);
        var off = TestData.Settings(_dir, """{ "search": { "providers": { "shortcuts": false } } }""");
        await Engine(off, shortcuts).RefreshAsync(TestData.Snapshot());
        Assert.Equal(0, shortcuts.Refreshes);

        var fake = new FakeProvider(ResultKind.Shortcut, _ => Many("s", 4), settingKey: ProviderSwitches.ShortcutsKey);
        Assert.Empty(Engine(off, fake).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Files));
        var zero = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "shortcuts": 0 } } }""");
        Assert.Empty(Engine(zero, fake).Search(Query.Parse("x"), TestData.Snapshot()));
        Assert.Equal(4, Engine(zero, fake).Search(Query.Parse("x"), TestData.Snapshot(), SearchScope.Files).Count);
    }

    [Fact]
    public async Task With_no_indexed_folders_the_results_and_scope_chips_are_as_before()
    {
        var settings = TestData.Settings(_dir);
        ISearchProvider[] today =
        [
            new FakeProvider(ResultKind.Window, _ => Many("w", 2), settingKey: ProviderSwitches.WindowsKey),
            new FakeProvider(ResultKind.App, _ => Many("a", 3), settingKey: ProviderSwitches.AppsKey),
            new FakeProvider(ResultKind.Command, _ => Many("c", 2), settingKey: ProviderSwitches.CommandsKey),
        ];
        using var index = new ShortcutFolderIndex(settings, null);
        await index.StartAsync();
        var shortcuts = new ShortcutSearchProvider(index, TestData.Aliases(settings));
        var withShortcuts = Engine(settings, [.. today, shortcuts]);
        await withShortcuts.RefreshAsync(TestData.Snapshot());
        var before = Engine(settings, today);

        foreach (var scope in new[] { SearchScope.All, SearchScope.Files, SearchScope.Apps })
            foreach (var query in new[] { "", "x", "wiki", "wiki @3" })
                Assert.Equal(Rows(before.Search(Query.Parse(query), TestData.Snapshot(), scope)),
                    Rows(withShortcuts.Search(Query.Parse(query), TestData.Snapshot(), scope)));
        Assert.Equal(before.AvailableScopes(), withShortcuts.AvailableScopes());
        Assert.DoesNotContain(SearchScope.Files, withShortcuts.AvailableScopes());

        // With shortcuts, the Files chip comes back for them.
        index.Items = [Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com")];
        Assert.Contains(SearchScope.Files, withShortcuts.AvailableScopes());
    }

    [Fact]
    public void An_alias_finds_a_shortcut()
    {
        var wiki = Item("Wiki", ShortcutKind.WebLink, "https://wiki.example.com");
        var settings = TestData.Settings(_dir, $$"""{ "aliases": { "kb": {{System.Text.Json.JsonSerializer.Serialize(wiki.Key)}} } }""");
        var index = new ShortcutFolderIndex(settings, null) { Items = [wiki] };
        var engine = Engine(settings, new ShortcutSearchProvider(index, TestData.Aliases(settings)));

        var row = engine.Search(Query.Parse("kb"), TestData.Snapshot()).Single(r => !r.IsHeader);

        Assert.Equal(("Wiki", "kb"), (row.Title, row.MatchedAlias));
    }

    [Fact]
    public void Index_hits_inside_a_shortcut_folder_are_left_to_the_shortcuts()
    {
        var on = TestData.Settings(_dir, """{ "indexedFolders": [ { "path": "C:/launcher shortcuts/" } ] }""").Current;
        var roots = FileSearchProvider.ShortcutRoots(on);

        Assert.True(FileSearchProvider.IsInside(@"C:\launcher shortcuts\Wiki.url", roots));
        Assert.True(FileSearchProvider.IsInside(@"c:\Launcher Shortcuts\Network\Notes.lnk", roots));
        Assert.False(FileSearchProvider.IsInside(@"C:\launcher shortcuts", roots));
        Assert.False(FileSearchProvider.IsInside(@"C:\launcher shortcuts old\Wiki.url", roots));
        Assert.Empty(FileSearchProvider.ShortcutRoots(new LauncherSettings()));
        var off = TestData.Settings(_dir, """{ "indexedFolders": [ { "path": "C:/launcher shortcuts" } ], "search": { "providers": { "shortcuts": false } } }""");
        Assert.Empty(FileSearchProvider.ShortcutRoots(off.Current));
    }

    // ---- settings ----------------------------------------------------------------------------------

    [Fact]
    public void Shortcut_settings_default_to_no_folders_on_with_four_rows()
    {
        var store = TestData.Settings(_dir);
        var text = File.ReadAllText(store.FilePath);

        Assert.Empty(store.Current.IndexedFolders);
        Assert.True(store.Current.Search.Providers.Shortcuts);
        Assert.True(store.Current.Search.Providers.IsOn(ProviderSwitches.ShortcutsKey));
        Assert.Equal(4, store.Current.Search.SectionSizes.Shortcuts);
        Assert.Equal(4, store.Current.Search.SectionSizes.For(ResultKind.Shortcut));
        Assert.Contains("\"indexedFolders\": []", text);
        Assert.Contains("\"shortcuts\": true", text);
        Assert.Contains("\"shortcuts\": 4", text);
    }

    [Fact]
    public void Indexed_folders_are_cleaned_up_and_unknown_keys_kept()
    {
        var store = TestData.Settings(_dir, """
            {
              "indexedFolders": [ { "path": "  C:/a  ", "badge": "  " }, { "path": "c:\\A\\" }, { "path": "" }, null,
                                  { "path": "D:/b", "badge": " Work ", "future": 1 } ],
              "search": { "sectionSizes": { "shortcuts": 99 } }
            }
            """);

        var folders = store.Current.IndexedFolders;
        Assert.Equal([("C:/a", (string?)null), ("D:/b", "Work")], folders.Select(f => (f.Path, f.Badge)));
        Assert.Equal(20, store.Current.Search.SectionSizes.Shortcuts);
        store.Update(s => s.WindowWidth = 800);
        Assert.Contains("\"future\": 1", File.ReadAllText(store.FilePath));
        Assert.Empty(TestData.Settings(_dir, """{ "indexedFolders": null }""").Current.IndexedFolders);
    }
}
