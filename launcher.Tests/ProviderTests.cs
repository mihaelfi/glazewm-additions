namespace GlazeLauncher.Tests;

/// <summary>The built-in providers (SearchProviders.cs) on in-memory data.</summary>
public sealed class ProviderTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Actions _actions;
    private readonly AliasBook _aliases;
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public ProviderTests()
    {
        WorkspaceGroups.LeftToRight = false;
        _actions = TestData.Actions(_dir);
        _aliases = TestData.Aliases(TestData.Settings(_dir));
    }

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("stop presenting", "off")]
    [InlineData("turn off presenting", "off")]
    [InlineData("hide keys", "off")]
    [InlineData("show keys on screen", "on")]
    [InlineData("start presenting", "on")]
    [InlineData("show keystrokes", "on")]
    public async Task Explicit_presentation_requests_cannot_reverse_direction(string text, string target)
    {
        using var settings = TestData.Settings(_dir);
        using var usage = TestData.Usage(_dir);
        var sent = new List<string>();
        _actions.InternalCommand += sent.Add;
        var wm = TestData.Snapshot();
        foreach (bool on in new[] { true, false })
        {
            var provider = new CommandSearchProvider(_actions, presenting: () => on);
            var engine = new SearchEngine([provider], usage, _aliases, settings);
            foreach (var rows in new[] { engine.Search(Query.Parse(text), wm), engine.PublicCommands(Query.Parse(text), wm) })
            {
                var row = rows.First(r => !r.IsHeader);
                Assert.Equal("cmd:Present mode", row.Id);
                await row.Actions(new ActionContext(wm, null))[0].Run!();
                Assert.Equal("present:" + target, Assert.Single(sent));
                sent.Clear();
            }
            var help = HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, text, null, presenting: on);
            Assert.Equal(new FeatureRoute.LauncherSetting("PresentOn"), help[0].HelpFeature?.Route);
            Assert.Equal(on ? "On" : "Off", help[0].Badge);
        }
    }

    [Theory]
    [InlineData("pause presentation", false, "pause")]
    [InlineData("resume presenting", true, "resume")]
    [InlineData("clear keys", false, "clear")]
    [InlineData("replay last shortcut", false, "replay")]
    [InlineData("preview keys", false, "preview")]
    public void Speaker_commands_carry_no_history(string text, bool paused, string verb)
    {
        var provider = new CommandSearchProvider(_actions, presenting: () => true, paused: () => paused);
        var first = provider.Search(Context(text)).First().Item;
        Assert.Equal("present:" + verb, first.Id);
        Assert.True(first.NoHistory);
    }

    [Fact]
    public void Private_view_uses_only_built_in_commands()
    {
        using var usage = TestData.Usage(_dir);
        var provider = new CommandSearchProvider(_actions, recentWindows: () => true,
            plugins: () => throw new InvalidOperationException("Must not enumerate plugins"));
        var engine = new SearchEngine([provider], usage, _aliases, dynamicProviders: () => throw new InvalidOperationException());
        var rows = engine.PublicCommands(Query.Parse(""), TestData.Snapshot());
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.True(row.NoHistory));
        Assert.DoesNotContain(rows, row => row.Id == CommandSearchProvider.RecentWindowsCommand.UsageKey);
    }

    private static SearchContext Context(string query, WmSnapshot? wm = null, SearchScope scope = SearchScope.All,
        IReadOnlyDictionary<string, double>? recents = null) =>
        new(Query.Parse(query).ToLower(), wm ?? TestData.Snapshot(), recents ?? NoRecents, AliasBook.NoHits, scope);

    [Fact]
    public void The_commands_are_the_same()
    {
        Assert.Equal([
            "Toggle tiling direction", "Toggle floating", "Toggle fullscreen", "Redraw windows", "Reload GlazeWM config",
            "Pause / resume GlazeWM", "Sync workspaces to monitors", "Launcher settings", "Help", "Aliases", "Present mode", "Re-index apps", "Quit launcher",
            "Return to recent windows",   // listed only while Recent windows is on (FocusHistoryTests)
        ], CommandSearchProvider.Commands.Select(c => c.Title));
        Assert.Equal("cmd:Launcher settings", CommandSearchProvider.Commands[7].UsageKey);
    }

    [Fact]
    public void Commands_match_by_name_list_all_in_their_scope_and_hide_with_a_workspace()
    {
        var provider = new CommandSearchProvider(_actions);

        Assert.Equal(["Reload GlazeWM config"], provider.Search(Context("reload")).Select(r => r.Item.Title));
        Assert.Empty(provider.Search(Context("reload @3")));
        Assert.Empty(provider.Search(Context("")));                                 // home: only recent ones
        Assert.Equal(13, provider.Search(Context("", scope: SearchScope.Commands)).Count());
        var recents = new Dictionary<string, double> { ["cmd:Quit launcher"] = 1 };
        Assert.Equal(["Quit launcher"], provider.Search(Context("", recents: recents)).Select(r => r.Item.Title));
    }

    [Theory]
    [InlineData("present")]
    [InlineData("Present mode")]
    [InlineData("presentation")]
    [InlineData("presenting mode")]
    [InlineData("demo")]
    [InlineData("show keys")]
    [InlineData("screencast")]
    public void Present_mode_is_discoverable_in_all_and_commands(string query)
    {
        var provider = new CommandSearchProvider(_actions);
        foreach (var scope in new[] { SearchScope.All, SearchScope.Commands })
        {
            var hit = Assert.Single(provider.Search(Context(query, scope: scope)), r => r.Item.Id == "cmd:Present mode");
            Assert.Equal(MatchQuality.Exact, hit.Match.Quality);
            for (int length = 3; length < query.Length; length++)
                Assert.Contains(provider.Search(Context(query[..length], scope: scope)), r => r.Item.Id == hit.Item.Id);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Present_mode_uses_the_advertised_state_and_configure_never_toggles(bool consistent)
    {
        using var settings = TestData.Settings(_dir);
        using var usage = TestData.Usage(_dir);
        settings.Current.Actions.Consistent = consistent;
        bool on = false;
        var sent = new List<string>();
        _actions.InternalCommand += sent.Add;
        var provider = new CommandSearchProvider(_actions, presenting: () => on);
        var engine = new SearchEngine([provider], usage, _aliases, settings);
        var wm = TestData.Snapshot();
        var context = new ActionContext(wm, null);
        ResultItem Row() => engine.Search(Query.Parse("present"), wm).First(r => !r.IsHeader);
        var start = Row();
        Assert.Equal("Turn on Present mode", start.Title);
        var menu = engine.ActionsFor(start, context);
        Assert.Equal(start.Title, menu[0].Title);
        Assert.Equal("Configure Present mode", menu[1].Title);
        Assert.True(menu[1].Flags.HasFlag(ActionFlags.NoUsage));
        Assert.Empty(sent);
        on = true; // a tray change between drawing and executing must not invert the action
        await menu[0].Run!();
        await menu[1].Run!();
        var stop = Row();
        Assert.Equal("Turn off Present mode", stop.Title);
        Assert.Equal((start.Id, start.UsageKey, start.AliasKey), (stop.Id, stop.UsageKey, stop.AliasKey));
        Assert.Equal("Present mode", provider.DescribeAlias(stop.UsageKey));
        await engine.ActionsFor(stop, context)[0].Run!();
        Assert.Equal(["present:on", "setting:PresentOn", "present:off"], sent);
        Assert.Equal(stop.Title, Assert.Single(provider.Search(Context("", recents:
            new Dictionary<string, double> { [start.UsageKey] = 1 }))).Item.Title);
        settings.Current.Search.Providers.Commands = false;
        Assert.DoesNotContain(engine.Search(Query.Parse("present"), wm), r => r.Id == start.Id);
    }

    [Fact]
    public void A_lone_workspace_number_offers_to_go_there()
    {
        var provider = new WorkspaceSearchProvider(_actions);
        var wm = TestData.TwoMonitors();

        var result = Assert.Single(provider.Search(Context("@3", wm)));
        Assert.True(result.Pinned);
        Assert.Equal("Go to workspace 13", result.Item.Title);
        Assert.Equal("GlazeWM · switch workspace", result.Item.Subtitle);

        var shown = Assert.Single(provider.Search(Context("@1", wm.WithTarget(wm.Monitors[1]))));
        Assert.Equal("Go to workspace 21", shown.Item.Title);
        Assert.Equal("GlazeWM · already shown", shown.Item.Subtitle);

        Assert.Empty(provider.Search(Context("chrome @3", wm)));
        Assert.Empty(provider.Search(Context("", wm)));
    }

    [Fact]
    public void The_app_named_after_the_typed_exe_wins_and_open_windows_show_as_a_badge()
    {
        var shell = new ShellIndex(TestData.Sta)
        {
            Apps =
            [
                new AppEntry { Name = "Chrome Remote Desktop", Id = "crd", MatchIds = ["remoting_host"] },
                new AppEntry { Name = "Google Chrome", Id = "Chrome", MatchIds = ["chrome", "googlechrome"] },
            ],
        };
        var wm = TestData.TwoMonitors(TestData.Window("a", "chrome", "21"), TestData.Window("b", "chrome", "12"));
        var provider = new AppSearchProvider(shell, new WindowIdentity(), _actions);

        var results = provider.Search(Context("chrome", wm)).OrderByDescending(r => r.Match).ToList();

        Assert.Equal(["Google Chrome", "Chrome Remote Desktop"], results.Select(r => r.Item.Title));
        Assert.Equal(MatchQuality.Exact, results[0].Match.Quality);
        Assert.Equal("● 12 21", results[0].Item.Badge);
        Assert.Equal("Application · 2 open", results[0].Item.Subtitle);
        Assert.All(results, hit => Assert.Equal(ResultTarget.App, hit.Item.Target));
        Assert.Equal("", results[1].Item.Badge);
        Assert.Equal("app:Chrome", results[0].Item.UsageKey);
    }

    private const string Sys32Ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
    private const string Wow64Ps = @"C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe";
    private const string MsixPwshAumid = "microsoft.powershell_8wekyb3d8bbwe!app";

    private static AppEntry ShellApp(string name, string id, string? target, bool arguments, params string[] ids) =>
        new() { Name = name, Id = id, TargetPath = target, HasArguments = arguments, MatchIds = new(ids, StringComparer.OrdinalIgnoreCase) };

    /// <summary>In name order, as the AppsFolder lists them: several shortcuts start powershell.exe, pwsh.exe or cmd.exe.</summary>
    private static ShellIndex Shells() => new(TestData.Sta)
    {
        Apps =
        [
            ShellApp("Command Prompt", @"{1AC14E77}\cmd.exe", @"C:\windows\system32\cmd.exe", false, "cmd", "commandprompt"),
            ShellApp("Debuggable Package Manager", "Microsoft.AutoGenerated.{88C1}", @"C:\windows\system32\WindowsPowerShell\v1.0\powershell.exe", true, "powershell", "debuggablepackagemanager"),
            ShellApp("Developer Command Prompt for VS", "Microsoft.AutoGenerated.{C70A}", @"C:\windows\system32\cmd.exe", true, "cmd", "developercommandpromptforvs"),
            ShellApp("Developer PowerShell for VS", "Microsoft.AutoGenerated.{0A2D}", Wow64Ps, true, "powershell", "developerpowershellforvs"),
            ShellApp("PowerShell", "Microsoft.PowerShell_8wekyb3d8bbwe!App", null, false, MsixPwshAumid, "powershell", "pwsh"),
            ShellApp("PowerShell 7 (x64)", "Microsoft.AutoGenerated.{A492}", @"C:\Program Files\PowerShell\7\pwsh.exe", true, "pwsh", "powershell7x64"),
            ShellApp("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, false, "microsoft.windowsterminal_8wekyb3d8bbwe!app", "terminal", "windowsterminal"),
            ShellApp("Windows PowerShell", @"{1AC14E77}\WindowsPowerShell\v1.0\powershell.exe", @"C:\windows\system32\WindowsPowerShell\v1.0\powershell.exe", false, "powershell", "windowspowershell"),
            ShellApp("Windows PowerShell (x86)", @"{D65231B0}\WindowsPowerShell\v1.0\powershell.exe", Wow64Ps, false, "powershell", "windowspowershellx86"),
        ],
    };

    private static Dictionary<string, string> Badges(AppSearchProvider provider, WmSnapshot wm) =>
        provider.Search(Context("", wm, SearchScope.Apps)).ToDictionary(r => r.Item.Title, r => r.Item.Badge);

    [Fact]
    public void A_console_window_belongs_to_the_plain_shortcut_of_its_exe_not_the_first_one_that_starts_it()
    {
        var ps = TestData.Window("Windows PowerShell", "powershell", "12");
        var ps32 = TestData.Window("Windows PowerShell (x86)", "powershell", "13");
        var cmd = TestData.Window(@"C:\windows\system32\cmd.exe", "cmd", "14");
        var pwsh = TestData.Window("PowerShell 7", "pwsh", "15");
        var identity = new WindowIdentity();
        identity.Remember(ps, Sys32Ps);
        identity.Remember(ps32, Wow64Ps);
        identity.Remember(cmd, @"C:\Windows\System32\cmd.exe");
        identity.Remember(pwsh, @"C:\Program Files\WindowsApps\Microsoft.PowerShell_7.7.0.0_x64__8wekyb3d8bbwe\pwsh.exe", MsixPwshAumid);
        var provider = new AppSearchProvider(Shells(), identity, _actions);

        var badges = Badges(provider, TestData.Snapshot(ps, ps32, cmd, pwsh));

        Assert.Equal("● 12", badges["Windows PowerShell"]);
        Assert.Equal("● 13", badges["Windows PowerShell (x86)"]);
        Assert.Equal("● 14", badges["Command Prompt"]);
        Assert.Equal("● 15", badges["PowerShell"]);        // the Store PowerShell's own window, by its AUMID
        Assert.Equal("", badges["Debuggable Package Manager"]);
        Assert.Equal("", badges["Developer PowerShell for VS"]);
        Assert.Equal("", badges["Developer Command Prompt for VS"]);
        Assert.Equal("", badges["PowerShell 7 (x64)"]);
    }

    [Fact]
    public void A_terminal_window_counts_for_terminal_and_for_the_shell_its_title_names()
    {
        var ps = TestData.Window("Windows PowerShell 5.1", "WindowsTerminal", "12");
        var cmd = TestData.Window(@"Administrator: C:\Windows\System32\cmd.exe", "WindowsTerminal", "13");
        var custom = TestData.Window("glz-test", "WindowsTerminal", "14");
        var identity = new WindowIdentity();
        foreach (var w in new[] { ps, cmd, custom })
            identity.Remember(w, @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.23.0.0_x64__8wekyb3d8bbwe\WindowsTerminal.exe",
                "microsoft.windowsterminal_8wekyb3d8bbwe!app");
        var provider = new AppSearchProvider(Shells(), identity, _actions);

        var badges = Badges(provider, TestData.Snapshot(ps, cmd, custom));

        Assert.Equal("● 12 13 14", badges["Terminal"]);
        Assert.Equal("● 12", badges["Windows PowerShell"]);
        Assert.Equal("● 13", badges["Command Prompt"]);
        Assert.Equal("", badges["Developer Command Prompt for VS"]);
        Assert.Equal("", badges["Debuggable Package Manager"]);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe", "cmd")]
    [InlineData(@"C:\Windows\System32\cmd.exe - ping host", "cmd")]
    [InlineData(@"Administrator: C:\Program Files\PowerShell\7\pwsh.exe", "pwsh")]
    [InlineData("Windows PowerShell", "powershell")]
    [InlineData("Administrator: Windows PowerShell", "powershell")]
    [InlineData("Command Prompt", "cmd")]
    [InlineData("PowerShell 7.5", "pwsh")]
    [InlineData("PowerShellish", null)]
    [InlineData("notes.exe in a sentence", null)]
    [InlineData("glz-test", null)]
    public void A_terminal_title_names_its_shell(string title, string? stem) =>
        Assert.Equal(stem, TerminalShells.FromTitle(title)?.Stem);

    [Fact]
    public void Windows_match_by_title_or_by_process_name()
    {
        var wm = TestData.Snapshot(TestData.Window("Inbox", "outlook", "12"), TestData.Window("", "notepad", "11"));
        var provider = new WindowSearchProvider(new WindowIdentity(), _actions);

        var byProcess = Assert.Single(provider.Search(Context("outlook", wm)));
        Assert.Equal("Inbox", byProcess.Item.Title);
        Assert.Equal("Window · outlook", byProcess.Item.Subtitle);
        Assert.Equal(ResultTarget.Window, byProcess.Item.Target);
        Assert.Equal("Window · ".Length, byProcess.Item.SubtitleMatchStart);
        Assert.Equal("ws 12", byProcess.Item.Badge);
        Assert.False(byProcess.Item.BadgeHere);
        Assert.NotNull(byProcess.TargetWindow);

        var untitled = Assert.Single(provider.Search(Context("notepad", wm)));
        Assert.Equal("notepad", untitled.Item.Title);
        Assert.Null(untitled.Item.SubtitleMatchStart);
        Assert.True(untitled.Item.BadgeHere);
        Assert.Equal("win:notepad", untitled.Item.UsageKey);

        Assert.Equal(2, provider.Search(Context("", wm)).Count());
    }

    [Fact]
    public void Known_folders_match_by_name_and_can_be_browsed()
    {
        var id = Guid.NewGuid();
        var shell = new ShellIndex(TestData.Sta) { Folders = [new KnownFolder(id, "Downloads", @"C:\Users\someone\Downloads")] };
        var provider = new FolderSearchProvider(shell);

        var result = Assert.Single(provider.Search(Context("down")));
        Assert.Equal($"folder:{id:D}", result.Item.Id);
        Assert.Equal(@"Folder · C:\Users\someone\Downloads", result.Item.Subtitle);
        Assert.Equal(@"C:\Users\someone\Downloads", result.Item.BrowsePath);
        Assert.Equal(@"C:\Users\someone\Downloads", Assert.Single(provider.Search(Context("down @3"))).Item.LaunchTarget);
        Assert.Empty(provider.Search(Context("@3")));   // "@3" alone: Go to workspace 3, not every folder
    }

    [Fact]
    public void A_browser_tab_shows_the_tab_glyph_with_its_browser_as_the_badge()
    {
        var chrome = TestData.Window("Google Chrome", "chrome", "12");
        var notepad = TestData.Window("notes.txt - Notepad", "notepad", "11");
        var identity = new WindowIdentity();
        identity.Remember(chrome, @"C:\Browsers\chrome.exe");
        var wm = TestData.Snapshot(chrome, notepad);
        var provider = new BrowserTabSearchProvider(new GlazeClient(), identity, _actions)
        {
            Tabs = [new BrowserTabSearchProvider.BrowserTab(chrome, 1, "42.1", "Release notes")],
        };

        var tab = Assert.Single(provider.Search(Context("release", wm))).Item;
        Assert.Null(tab.IconPath);
        Assert.Equal("\uE774", tab.Glyph);
        Assert.Equal(@"C:\Browsers\chrome.exe", tab.SourceIconPath);
        Assert.Equal("Chrome tab", tab.Subtitle);
        Assert.Equal("ws 12", tab.Badge);

        // Only results that live inside another app carry a source icon.
        var window = Assert.Single(new WindowSearchProvider(identity, _actions).Search(Context("notes", wm))).Item;
        Assert.Null(window.SourceIconPath);
    }
}

internal static class QueryExtensions
{
    /// <summary>The engine lower-cases the text before providers see it.</summary>
    public static Query ToLower(this Query query) => query with { Text = query.Text.ToLowerInvariant() };
}
