using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary><c>folders.openIn</c>: where a folder opens (<see cref="ExplorerFolders.Decide"/>) and the folder actions in
/// both modes. The COM and UI Automation steps need a live Explorer and are checked by hand.</summary>
public sealed class ExplorerFolderTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;

    public ExplorerFolderTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
    }

    public void Dispose()
    {
        ExplorerFolders.Shared = null;
        _dir.Dispose();
    }

    private static ExplorerTab Tab(WmWindow window, string path, bool active = false) =>
        new(window.Handle, 0, path, Path.GetFileName(path), active);

    private void UseMode(string? json)
    {
        var settings = TestData.Settings(_dir, json);
        ExplorerFolders.Shared = new ExplorerFolders(settings, new ExplorerTabs(new StaWorker("test")), new GlazeClient(), _actions);
    }

    // ---- where a folder opens ----------------------------------------------------------------

    [Fact]
    public void An_open_tab_showing_the_folder_wins_on_any_workspace_this_one_first()
    {
        var hidden = TestData.Window("Explorer", "explorer", "13");
        var here = TestData.Window("Explorer", "explorer", "11");
        var wm = TestData.Snapshot(hidden, here);

        var elsewhere = ExplorerFolders.Decide(@"c:\users\me\downloads\", [Tab(hidden, @"C:\Users\me\Downloads")], wm);
        Assert.Equal(FolderOpenKind.SwitchToTab, elsewhere.Kind);
        Assert.Same(hidden, elsewhere.Host);

        var both = ExplorerFolders.Decide(@"C:\Users\me\Downloads",
            [Tab(hidden, @"C:\Users\me\Downloads", active: true), Tab(here, @"C:\Work"), Tab(here, @"C:\Users\me\Downloads")], wm);
        Assert.Equal(FolderOpenKind.SwitchToTab, both.Kind);
        Assert.Same(here, both.Host);
        Assert.Equal(@"C:\Users\me\Downloads", both.Tab?.Path);
    }

    [Fact]
    public void A_new_tab_goes_to_a_window_on_this_workspace_then_a_shown_one_then_any()
    {
        var hidden = TestData.Window("Explorer A", "explorer", "22");
        var shown = TestData.Window("Explorer B", "explorer", "21");
        var here = TestData.Window("Explorer C", "explorer", "11");
        var wm = TestData.TwoMonitors(hidden, shown, here);
        ExplorerTab[] tabs = [Tab(hidden, @"C:\A"), Tab(shown, @"C:\B"), Tab(here, @"C:\C")];

        Assert.Same(here, ExplorerFolders.Decide(@"D:\New", tabs, wm).Host);
        Assert.Same(shown, ExplorerFolders.Decide(@"D:\New", tabs[..2], wm).Host);
        var last = ExplorerFolders.Decide(@"D:\New", tabs[..1], wm);
        Assert.Equal(FolderOpenKind.NewTab, last.Kind);
        Assert.Same(hidden, last.Host);
    }

    [Fact]
    public void Without_an_Explorer_folder_window_GlazeWM_manages_it_opens_a_new_window()
    {
        // An Explorer window without tabs (e.g. a copy dialog) isn't a folder view; a tab of an unmanaged window doesn't count.
        var dialog = TestData.Window("Copying", "explorer", "11");
        var tabs = new[] { new ExplorerTab(0x4242, 0, @"C:\Unmanaged", "Unmanaged", true) };

        Assert.Equal(FolderOpenKind.NewWindow, ExplorerFolders.Decide(@"C:\Unmanaged", tabs, TestData.Snapshot(dialog)).Kind);
        Assert.Equal(FolderOpenKind.NewWindow, ExplorerFolders.Decide(@"C:\Any", [], WmSnapshot.Empty).Kind);
    }

    // ---- the folder actions -------------------------------------------------------------------

    [Fact]
    public void Window_mode_keeps_todays_folder_actions_without_a_Shift_variant()
    {
        UseMode(null);   // defaults: window
        Assert.False(ExplorerFolders.Shared!.OpenInTab);

        var list = ActionKits.Folder(@"D:\Projects");
        Assert.Equal(["Open", "Open shell here", "Open file location", "Copy path", "Exclude from the index"], list.Select(a => a.Title));
        Assert.Null(list[0].Shifted);

        ExplorerFolders.Shared = null;   // not set up at all (as in the other tests): the same
        Assert.Null(ActionKits.Folder(@"D:\Projects")[0].Shifted);
    }

    [Fact]
    public void Tab_mode_opens_in_a_tab_and_Shift_Enter_opens_a_new_window()
    {
        UseMode("""{ "folders": { "openIn": "tab" } }""");

        var list = ActionKits.Folder(@"D:\Projects");
        Assert.Equal(["Open", "Open shell here", "Open file location", "Copy path", "Exclude from the index"], list.Select(a => a.Title));
        Assert.Equal("Open in new window", list[0].Shifted?.Title);
        // Shift+Enter matches no shortcut, so Enter's handling runs the default's Shift variant; the other keys are unchanged.
        Assert.Null(ResultAction.Find(list, KeyChord.From(Key.Enter, ModifierKeys.Shift), allowConfirm: false));
        var shell = list[1].Children!()[0];
        Assert.Same(shell, ResultAction.Find(list, KeyChord.CtrlEnter, allowConfirm: false));
        Assert.Equal(shell.Title + " as administrator", ResultAction.Find(list, KeyChord.CtrlShiftEnter, allowConfirm: false)?.Title);
        Assert.Equal("Shift+↵ Open in new window", ActionKits.ShiftHint(list[0].Shifted!));
    }

    [Fact]
    public void Known_folders_follow_the_mode_too()
    {
        var id = Guid.NewGuid();
        var shell = new ShellIndex(new StaWorker("test")) { Folders = [new KnownFolder(id, "Downloads", @"C:\Users\someone\Downloads")] };
        var provider = new FolderSearchProvider(shell, TestData.Aliases(TestData.Settings(_dir)));
        var ctx = new ActionContext(TestData.Snapshot(), null);
        SearchContext Search() => new(Query.Parse("down"), TestData.Snapshot(), new Dictionary<string, double>(), AliasBook.NoHits);

        UseMode(null);
        var window = Assert.Single(provider.Search(Search())).Item.Actions(ctx);
        Assert.Equal("Open in File Explorer", window[0].Title);
        Assert.Null(window[0].Shifted);

        UseMode("""{ "folders": { "openIn": "tab" } }""");
        var tab = Assert.Single(provider.Search(Search())).Item.Actions(ctx);
        Assert.Equal("Open in File Explorer", tab[0].Title);
        Assert.Equal("Open in new window", tab[0].Shifted?.Title);
    }

    [Fact]
    public void The_stay_variant_keeps_its_short_footer_hint()
    {
        var stay = new ResultAction("Open on workspace 13, stay here", "", () => Task.CompletedTask);
        Assert.Equal("+ ⇧ stay", ActionKits.ShiftHint(stay));
    }

    // ---- the setting ------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "window")]
    [InlineData("""{ "folders": { "openIn": "tab" } }""", "tab")]
    [InlineData("""{ "folders": { "openIn": " TAB " } }""", "tab")]
    [InlineData("""{ "folders": { "openIn": "Window" } }""", "window")]
    [InlineData("""{ "folders": { "openIn": "pane" } }""", "window")]
    [InlineData("""{ "folders": { "openIn": null } }""", "window")]
    [InlineData("""{ "folders": null }""", "window")]
    public void Folders_open_in_a_new_window_unless_set_to_tab(string? json, string expected) =>
        Assert.Equal(expected, TestData.Settings(_dir, json).Current.Folders.OpenIn);

    [Fact]
    public void The_default_is_written_and_kept_with_unknown_keys()
    {
        Assert.Contains("\"openIn\": \"window\"", File.ReadAllText(TestData.Settings(_dir).FilePath));

        var store = TestData.Settings(_dir, """{ "folders": { "openIn": "tab", "futureFolders": 1 } }""");
        store.Update(s => s.WindowWidth = 800);
        var text = File.ReadAllText(store.FilePath);
        Assert.Contains("\"openIn\": \"tab\"", text);
        Assert.Contains("\"futureFolders\": 1", text);
    }
}
