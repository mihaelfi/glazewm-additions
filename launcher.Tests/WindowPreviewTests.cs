namespace GlazeLauncher.Tests;

/// <summary>The window preview beside the launcher (WindowPreview.cs): which window each result previews, where the
/// preview goes, when it follows the selection, and its settings.</summary>
public sealed class WindowPreviewTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public WindowPreviewTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _actions = TestData.Actions(_dir);
    }

    public void Dispose() => _dir.Dispose();

    private static SearchContext Context(string query, WmSnapshot wm) =>
        new(Query.Parse(query).ToLower(), wm, NoRecents, AliasBook.NoHits, SearchScope.All);

    // ---- which window ----

    [Fact]
    public void A_window_result_previews_its_window()
    {
        var outlook = TestData.Window("Inbox", "outlook", "12");
        var wm = TestData.Snapshot(outlook);

        var item = Assert.Single(new WindowSearchProvider(new WindowIdentity(), _actions).Search(Context("inbox", wm))).Item;

        Assert.Equal(new PreviewTarget(outlook.Handle), item.Preview);
    }

    [Fact]
    public void A_tab_previews_its_window_and_says_so_when_it_is_not_the_tab_in_front()
    {
        var chrome = TestData.Window("Google Chrome", "chrome", "12");
        var wm = TestData.Snapshot(chrome);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), _actions)
        {
            Tabs =
            [
                new BrowserTabSearchProvider.BrowserTab(chrome, 1, "42.1", "Release notes", IsActive: true),
                new BrowserTabSearchProvider.BrowserTab(chrome, 1, "42.2", "Release plan"),
            ],
        };

        var items = provider.Search(Context("release", wm)).Select(r => r.Item).ToDictionary(i => i.Title);

        Assert.Equal(new PreviewTarget(chrome.Handle), items["Release notes"].Preview);
        Assert.Equal(new PreviewTarget(chrome.Handle, PreviewTargets.BackgroundTabNote), items["Release plan"].Preview);
    }

    [Fact]
    public void A_running_app_previews_the_window_Enter_focuses_and_an_app_that_is_not_running_none()
    {
        var shell = new ShellIndex(TestData.Sta)
        {
            Apps =
            [
                new AppEntry { Name = "Google Chrome", Id = "Chrome", MatchIds = ["chrome"] },
                new AppEntry { Name = "Notepad", Id = "Notepad", MatchIds = ["notepad"] },
            ],
        };
        var focused = TestData.Window("a", "chrome", "11", focus: true);
        var other = TestData.Window("b", "chrome", "12");
        var wm = TestData.Snapshot(focused, other);
        var provider = new AppSearchProvider(shell, new WindowIdentity(), _actions);

        var chrome = Assert.Single(provider.Search(Context("chrome", wm))).Item;
        var notepad = Assert.Single(provider.Search(Context("notepad", wm))).Item;

        // Enter on Chrome cycles away from the focused window, so the preview shows the other one.
        Assert.Equal(other.Handle, chrome.Preview?.Handle);
        Assert.Equal("1 of 2 windows: the one Enter focuses", chrome.Preview?.Note);
        Assert.Null(notepad.Preview);
    }

    [Fact]
    public void A_single_window_app_has_no_note()
    {
        var only = TestData.Window("a", "chrome", "12");
        var target = PreviewTargets.ForApp([only], TestData.Snapshot(only));

        Assert.Equal(new PreviewTarget(only.Handle), target);
        Assert.Null(PreviewTargets.ForApp([], TestData.Snapshot()));
    }

    [Fact]
    public void A_plugin_item_previews_its_resolved_window_else_the_handle_it_named()
    {
        var managed = TestData.Window("Code", "code", "11");

        Assert.Equal(new PreviewTarget(managed.Handle), PreviewTargets.ForPlugin(managed, new WindowRef(999, null, null, null)));
        Assert.Equal(new PreviewTarget(999), PreviewTargets.ForPlugin(null, new WindowRef(999, null, null, null)));
        Assert.Null(PreviewTargets.ForPlugin(null, new WindowRef(null, 12, "code", null)));
        Assert.Null(PreviewTargets.ForPlugin(null, null));
        Assert.Null(PreviewTargets.ForWindow(0));
    }

    private static PreviewPicture Picture(string key) =>
        new(key, "Release plan", "Edge", windowVisible: false, _ => Task.FromResult<PreviewImage?>(null));

    [Fact]
    public void A_plugin_item_with_a_picture_asks_for_it_unless_it_is_in_front()
    {
        var edge = TestData.Window("Edge", "msedge", "12");
        var picture = Picture("edge#1:tabs:7@100");

        // A background tab: its window meanwhile, with the note; the picture replaces it when it comes.
        Assert.Equal(new PreviewTarget(edge.Handle, PreviewTargets.BackgroundTabNote, picture),
            PreviewTargets.ForPlugin(edge, null, picture));
        // The tab in front: the live window is exact.
        Assert.Equal(new PreviewTarget(edge.Handle), PreviewTargets.ForPlugin(edge, null, picture, front: true));
        // No window found: only the picture.
        Assert.Equal(new PreviewTarget(0, null, picture), PreviewTargets.ForPlugin(null, new WindowRef(null, 5, "msedge", null), picture));
    }

    [Fact]
    public void Pictures_are_the_same_target_until_the_plugin_takes_a_new_one()
    {
        Assert.Equal(new PreviewTarget(1, null, Picture("a@100")), new PreviewTarget(1, null, Picture("a@100")));
        Assert.NotEqual(new PreviewTarget(1, null, Picture("a@100")), new PreviewTarget(1, null, Picture("a@200")));
        Assert.Null(PreviewTiming.DelayFor(new PreviewTarget(1, null, Picture("a@100")), new PreviewTarget(1, null, Picture("a@100"))));
    }

    [Theory]
    [InlineData(20, "captured just now")]
    [InlineData(185, "captured 3 min ago")]
    [InlineData(2 * 3600 + 5, "captured 2 h ago")]
    [InlineData(3 * 86400, "captured 3 d ago")]
    public void The_caption_says_how_old_the_picture_is(int secondsAgo, string expected)
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        Assert.Equal(expected, PreviewPicture.Age(now.AddSeconds(-secondsAgo).ToUnixTimeMilliseconds(), now));
        Assert.Equal("captured earlier", PreviewPicture.Age(0, now));
    }

    [Fact]
    public void Results_that_are_not_windows_have_no_preview()
    {
        var shell = new ShellIndex(TestData.Sta) { Folders = [new KnownFolder(Guid.NewGuid(), "Downloads", @"C:\Users\someone\Downloads")] };

        Assert.Null(Assert.Single(new FolderSearchProvider(shell).Search(Context("down", TestData.Snapshot()))).Item.Preview);
        Assert.All(new CommandSearchProvider(_actions).Search(Context("reload", TestData.Snapshot())), r => Assert.Null(r.Item.Preview));
    }

    // ---- where it goes ----

    private const double Aspect = 1010.0 / 1880;
    private static readonly PixelRect FullHd = new(0, 0, 1920, 1040);

    [Fact]
    public void It_goes_right_of_the_launcher_at_the_set_width_top_aligned()
    {
        var launcher = new PixelRect(600, 216, 1320, 616);

        var fit = PreviewFit.For(launcher, FullHd, 1.0, 1880, 1010, 360, PreviewSettings.Auto)!.Value;

        Assert.Equal(PreviewSide.Right, fit.Side);
        Assert.Equal(1320 + 10, fit.X);
        Assert.Equal(216, fit.Y);
        Assert.Equal(360, fit.Width);
        Assert.Equal((int)Math.Round(40 + 344 * Aspect + 16), fit.Height);
        Assert.Equal((8, 48, 344), (fit.ThumbLeft, fit.ThumbTop, fit.ThumbWidth));
        Assert.True(fit.ThumbTop + fit.ThumbHeight <= fit.Height && fit.ThumbLeft + fit.ThumbWidth <= fit.Width);
    }

    [Fact]
    public void On_a_scaled_small_screen_it_gets_narrower_before_it_changes_side()
    {
        // 1920 × 1032 px at 150 %: 1280 DIPs wide; the launcher is 640 DIPs (960 px), centred.
        var work = new PixelRect(0, 0, 1920, 1032);
        var launcher = new PixelRect(480, 206, 1440, 806);

        var fit = PreviewFit.For(launcher, work, 1.5, 1880, 1010, 360, PreviewSettings.Auto)!.Value;

        Assert.Equal(PreviewSide.Right, fit.Side);
        // (1920 - 1440) px / 1.5 = 320 DIPs, less the 10 DIP gap and the 16 DIP margin: 294 DIPs = 441 px.
        Assert.Equal(441, fit.Width);
        Assert.Equal(1440 + 15, fit.X);
        Assert.True(fit.X + fit.Width <= work.Right - 24);
    }

    [Fact]
    public void With_no_room_on_the_sides_it_goes_below_centred_and_inside_the_screen()
    {
        var work = new PixelRect(0, 0, 1366, 728);
        var launcher = new PixelRect(83, 153, 1283, 453);

        var fit = PreviewFit.For(launcher, work, 1.0, 1880, 1010, 360, PreviewSettings.Auto)!.Value;

        Assert.Equal(PreviewSide.Below, fit.Side);
        Assert.Equal(83 + (1200 - 360) / 2, fit.X);
        Assert.Equal(453 + 10, fit.Y);
        Assert.True(fit.Y + fit.Height <= work.Bottom - 16);
    }

    [Fact]
    public void The_left_side_is_used_when_the_right_has_no_room()
    {
        var launcher = new PixelRect(1300, 216, 1900, 616);

        var fit = PreviewFit.For(launcher, FullHd, 1.0, 1880, 1010, 360, PreviewSettings.Auto)!.Value;

        Assert.Equal(PreviewSide.Left, fit.Side);
        Assert.Equal(1300 - 10 - 360, fit.X);
    }

    [Fact]
    public void Nothing_fits_means_no_preview_and_a_forced_side_never_moves()
    {
        var work = new PixelRect(0, 0, 1366, 728);
        var tall = new PixelRect(83, 40, 1283, 700);
        Assert.Null(PreviewFit.For(tall, work, 1.0, 1880, 1010, 360, PreviewSettings.Auto));

        var nearRight = new PixelRect(1300, 216, 1900, 616);
        Assert.Null(PreviewFit.For(nearRight, FullHd, 1.0, 1880, 1010, 360, PreviewSettings.Right));
        Assert.Equal(PreviewSide.Left, PreviewFit.For(nearRight, FullHd, 1.0, 1880, 1010, 360, PreviewSettings.Left)?.Side);
        var centred = new PixelRect(600, 216, 1320, 616);
        Assert.Equal(PreviewSide.Below, PreviewFit.For(centred, FullHd, 1.0, 1880, 1010, 360, PreviewSettings.Below)?.Side);
    }

    [Fact]
    public void A_tall_window_keeps_its_shape_narrower_when_the_screen_is_short()
    {
        var work = new PixelRect(0, 0, 1920, 700);
        var launcher = new PixelRect(600, 140, 1320, 540);

        // 1000 × 2000 is taller than the 1.6 the shape is kept within.
        var fit = PreviewFit.For(launcher, work, 1.0, 1000, 2000, 360, PreviewSettings.Auto)!.Value;

        double maxThumb = 700 - 16 - 140 - 40 - 16;
        Assert.Equal((int)Math.Round(maxThumb / 1.6 + 16), fit.Width);
        Assert.Equal((int)Math.Round(maxThumb), fit.ThumbHeight);
        Assert.True(fit.Y + fit.Height <= work.Bottom - 16);
    }

    [Fact]
    public void A_window_of_unknown_size_gets_the_default_shape_and_a_second_monitor_its_own_coordinates()
    {
        var work = new PixelRect(1920, 0, 3840, 1040);
        var launcher = new PixelRect(2520, 216, 3240, 616);

        var fit = PreviewFit.For(launcher, work, 1.0, 0, 0, 360, PreviewSettings.Auto)!.Value;

        Assert.Equal(3250, fit.X);
        Assert.Equal((int)Math.Round(40 + 344 * PreviewFit.DefaultAspect + 16), fit.Height);
    }

    // ---- when it follows ----

    [Fact]
    public void The_first_preview_waits_longer_than_a_swap_and_nothing_changes_for_the_same_window()
    {
        var a = new PreviewTarget(1);
        var b = new PreviewTarget(2, "note");

        Assert.Equal(PreviewTiming.FirstDelay, PreviewTiming.DelayFor(null, a));
        Assert.Equal(PreviewTiming.SwapDelay, PreviewTiming.DelayFor(a, b));
        Assert.Equal(PreviewTiming.SwapDelay, PreviewTiming.DelayFor(a, null));
        Assert.Null(PreviewTiming.DelayFor(a, new PreviewTarget(1)));
        Assert.Null(PreviewTiming.DelayFor(null, null));
        Assert.True(PreviewTiming.FirstDelay > PreviewTiming.SwapDelay);
    }

    // ---- settings ----

    [Fact]
    public void Preview_settings_default_on_and_are_cleaned()
    {
        var defaults = new LauncherSettings().Preview;
        Assert.True(defaults.Enabled);
        Assert.Equal(360, defaults.Width);
        Assert.Equal("auto", defaults.Position);

        var store = TestData.Settings(_dir, """{ "preview": { "enabled": false, "width": 5000, "position": " LEFT " } }""");
        Assert.False(store.Current.Preview.Enabled);
        Assert.Equal(PreviewSettings.MaxWidth, store.Current.Preview.Width);
        Assert.Equal("left", store.Current.Preview.Position);

        var odd = new PreviewSettings { Width = 10, Position = "up" };
        odd.Clean();
        Assert.Equal((PreviewSettings.MinWidth, "auto"), (odd.Width, odd.Position));
    }

    // ---- an app's windows in turn (roadmap R4) ----

    /// <summary>A snapshot where <paramref name="focused"/> (or none) has the focus and its workspace (or
    /// <paramref name="workspace"/>) is the focused one.</summary>
    private static (WmSnapshot Wm, List<WmWindow> Running) FocusedOn(WmWindow? focused, IEnumerable<WmWindow> all, string workspace = "11")
    {
        var windows = all.Select(w => w with { HasFocus = focused is not null && w.Id == focused.Id }).ToList();
        var ws = focused?.WorkspaceName ?? workspace;
        var names = new[] { "11", "12", "13", "14", "15", "web" };
        return (new WmSnapshot([TestData.Monitor(0, focus: true)], names.Select(n => TestData.Workspace(n, focus: n == ws)).ToList(), windows),
            windows);
    }

    private static WmWindow AppWindow(string id, string workspace) => TestData.Window(id, "app", workspace) with { Id = id };

    private static List<string> Cycle(WmWindow start, IReadOnlyList<WmWindow> windows, int presses)
    {
        var seen = new List<string>();
        var current = start;
        for (int i = 0; i < presses; i++)
        {
            var (wm, running) = FocusedOn(current, windows);
            current = Actions.NextAppWindow(running, wm);
            // A preview of the same state shows that window and doesn't move the cycle on.
            Assert.Equal(current.Handle, PreviewTargets.ForApp(running, wm)!.Handle);
            seen.Add(current.Id);
        }
        return seen;
    }

    [Fact]
    public void Repeated_use_visits_every_window_of_the_app_in_turn()
    {
        var windows = new[] { AppWindow("A", "11"), AppWindow("B", "12"), AppWindow("C", "13") };

        Assert.Equal(["B", "C", "A", "B", "C", "A"], Cycle(windows[0], windows, 6));
        // The order GlazeWM lists them in doesn't matter.
        Assert.Equal(["B", "C", "A", "B", "C", "A"], Cycle(windows[0], [windows[2], windows[0], windows[1]], 6));
        Assert.Equal(["A", "B", "C"], Cycle(windows[2], [windows[1], windows[2], windows[0]], 3));
    }

    [Fact]
    public void Two_windows_on_one_workspace_and_names_that_arent_numbers_each_come_once_per_round()
    {
        var windows = new[] { AppWindow("w2", "11"), AppWindow("w1", "11"), AppWindow("web", "web"), AppWindow("w3", "13") };

        var round = Cycle(windows[1], windows, 8);

        Assert.Equal(["w2", "w3", "web", "w1", "w2", "w3", "web", "w1"], round);
    }

    [Fact]
    public void Without_a_focused_window_of_the_app_one_here_comes_first()
    {
        var windows = new[] { AppWindow("A", "11"), AppWindow("B", "12"), AppWindow("C", "13") };

        var (here, running) = FocusedOn(null, windows, workspace: "12");
        Assert.Equal("B", Actions.NextAppWindow(running, here).Id);
        var (elsewhere, others) = FocusedOn(null, windows, workspace: "15");
        Assert.Equal("A", Actions.NextAppWindow(others, elsewhere).Id);
        var (one, single) = FocusedOn(windows[1], [windows[1]]);
        Assert.Equal("B", Actions.NextAppWindow(single, one).Id);
    }
}
