namespace GlazeLauncher.Tests;

/// <summary>The Windows actions (lock, sleep, shut down…) and the result list's second-Enter confirmation. Every test uses
/// <see cref="FakeSession"/>: nothing here ever locks, sleeps, shuts down or empties the Recycle Bin.</summary>
public sealed class WindowsActionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public WindowsActionTests()
    {
        _settings = TestData.Settings(_dir);
        _aliases = TestData.Aliases(_settings);
    }

    public void Dispose() => _dir.Dispose();

    private sealed class FakeSession : IWindowsSession
    {
        public bool CanSleep { get; set; } = true;
        public bool CanHibernate { get; set; } = true;
        public bool HasUefi { get; set; } = true;
        public RecycleBinInfo? Bin { get; set; }
        public List<string> Calls { get; } = [];

        public RecycleBinInfo? RecycleBin() => Bin;

        public Task Run(SessionAction action)
        {
            Calls.Add(action.ToString());
            return Task.CompletedTask;
        }
    }

    private WindowsActionSearchProvider Provider(FakeSession session, Action? beforeSessionEnd = null) =>
        new(session, beforeSessionEnd);

    private static SearchContext Context(string query, SearchScope scope = SearchScope.All,
        IReadOnlyDictionary<string, double>? recents = null) =>
        new(Query.Parse(query).ToLower(), TestData.Snapshot(), recents ?? NoRecents, AliasBook.NoHits, scope);

    private static ProviderResult Find(WindowsActionSearchProvider provider, string query, string title,
        SearchScope scope = SearchScope.All) =>
        Assert.Single(provider.Search(Context(query, scope)), r => r.Item.Title == title);

    private static WindowsAction Def(SessionAction action) => WindowsActionSearchProvider.All.Single(a => a.Action == action);

    [Fact]
    public void Actions_match_by_name_or_another_word_for_them()
    {
        var provider = Provider(new FakeSession());

        var lockResult = Find(provider, "lock", "Lock");
        Assert.Equal("Windows", lockResult.Item.Subtitle);
        Assert.Equal("cmd:win:lock", lockResult.Item.UsageKey);

        // The user's own words: shown, and highlighted, in the subtitle.
        var off = Find(provider, "poweroff", "Shut down");
        Assert.Equal("Windows · poweroff", off.Item.Subtitle);
        Assert.Equal("Windows · ".Length, off.Item.SubtitleMatchStart);
        Assert.Equal("Windows · reboot", Find(provider, "reboot", "Restart").Item.Subtitle);
        Assert.Equal("Windows · log off", Find(provider, "log off", "Sign out").Item.Subtitle);
        Find(provider, "shutdown", "Shut down");

        Assert.Empty(provider.Search(Context("lock @3")));
        Assert.Empty(provider.Search(Context("")));                                        // home: only recent ones
        Assert.Equal(11, provider.Search(Context("", SearchScope.Commands)).Count());
        var recents = new Dictionary<string, double> { ["cmd:win:lock"] = 1 };
        Assert.Equal(["Lock"], provider.Search(Context("", recents: recents)).Select(r => r.Item.Title));
    }

    [Fact]
    public void Loose_matches_only_count_inside_the_commands_scope()
    {
        var provider = Provider(new FakeSession());

        Assert.DoesNotContain(provider.Search(Context("lck")), r => r.Item.Title == "Lock");      // no stray top hit in All
        Assert.DoesNotContain(provider.Search(Context("lk")), r => r.Item.Title == "Lock");
        Find(provider, "lk", "Lock", SearchScope.Commands);
    }

    [Fact]
    public async Task Sleep_and_hibernate_show_only_when_Windows_offers_them()
    {
        var session = new FakeSession { CanSleep = false, CanHibernate = false };
        var provider = Provider(session);
        string[] Listed() => provider.Search(Context("", SearchScope.Commands)).Select(r => r.Item.Title).ToArray();

        Assert.DoesNotContain("Sleep", Listed());
        Assert.DoesNotContain("Hibernate", Listed());

        session.CanHibernate = true; // powercfg /h on: seen on the next open
        await provider.RefreshAsync(TestData.Snapshot());
        Assert.Contains("Hibernate", Listed());
        Assert.DoesNotContain("Sleep", Listed());
    }

    [Fact]
    public void Shut_down_restart_sign_out_sleep_hibernate_and_emptying_the_bin_need_a_second_Enter()
    {
        var provider = Provider(new FakeSession());
        foreach (var action in WindowsActionSearchProvider.All)
        {
            var flags = provider.ActionFor(action).Flags;
            bool confirm = action.Action is not (SessionAction.Lock or SessionAction.ScreenOff or SessionAction.LockAndScreenOff
                or SessionAction.OpenRecycleBin);
            Assert.Equal(confirm, flags.HasFlag(ActionFlags.Confirm));
            if (confirm) Assert.StartsWith("Press Enter again to ", action.ConfirmTitle);
        }
        Assert.Equal("Press Enter again to shut down", Def(SessionAction.ShutDown).ConfirmTitle);
        Assert.True(provider.ActionFor(Def(SessionAction.Lock)).Flags.HasFlag(ActionFlags.RestoreFocus));
        Assert.True(provider.ActionFor(Def(SessionAction.ShutDown)).Flags.HasFlag(ActionFlags.Destructive));
        Assert.True(provider.ActionFor(Def(SessionAction.LockAndScreenOff)).Flags.HasFlag(ActionFlags.RestoreFocus));
        var firmware = provider.ActionFor(Def(SessionAction.RestartToFirmware)).Flags;
        Assert.True(firmware.HasFlag(ActionFlags.Destructive));
        Assert.False(firmware.HasFlag(ActionFlags.RestoreFocus));
        Assert.Equal(ActionFlags.None, provider.ActionFor(Def(SessionAction.OpenRecycleBin)).Flags);   // opens a window: no focus back
    }

    [Fact]
    public async Task Open_Recycle_Bin_firmware_settings_and_lock_with_the_screen_off()
    {
        var session = new FakeSession { Bin = new RecycleBinInfo(2, 2048) };
        var provider = Provider(session, () => session.Calls.Add("save usage"));
        await provider.RefreshAsync(TestData.Snapshot());

        Assert.Equal("Windows · 2 items, 2 KB", Find(provider, "open recycle", "Open Recycle Bin").Item.Subtitle);
        Find(provider, "trash", "Open Recycle Bin");
        // "recycle bin" finds both; opening it (the harmless one) first.
        Assert.Equal(["Open Recycle Bin", "Empty Recycle Bin"], provider.Search(Context("recycle bin"))
            .OrderByDescending(r => r.Match.Score).Select(r => r.Item.Title).Where(t => t.Contains("Recycle")));
        var firmware = Find(provider, "bios", "UEFI firmware settings");
        Assert.Equal("Windows · bios", firmware.Item.Subtitle);
        Assert.Equal("Windows · restarts; asks for administrator rights", Find(provider, "uefi firm", "UEFI firmware settings").Item.Subtitle);
        Assert.Equal("Press Enter again to restart into the firmware settings", Def(SessionAction.RestartToFirmware).ConfirmTitle);
        Find(provider, "lock and", "Lock and turn off screen");

        await provider.RunAsync(Def(SessionAction.OpenRecycleBin));
        await provider.RunAsync(Def(SessionAction.LockAndScreenOff));
        await provider.RunAsync(Def(SessionAction.RestartToFirmware));
        Assert.Equal(["OpenRecycleBin", "LockAndScreenOff", "save usage", "RestartToFirmware"], session.Calls);

        // A PC that started from BIOS (or a VM without UEFI) has no firmware settings to restart into.
        var bios = Provider(new FakeSession { HasUefi = false });
        Assert.DoesNotContain(bios.Search(Context("", SearchScope.Commands)), r => r.Item.Title == "UEFI firmware settings");
        Assert.Empty(bios.Search(Context("bios")));
    }

    [Fact]
    public async Task Running_an_action_calls_Windows_and_saves_frecency_before_the_session_ends()
    {
        var session = new FakeSession();
        var provider = Provider(session, () => session.Calls.Add("save usage"));

        await provider.RunAsync(Def(SessionAction.Lock));
        await provider.RunAsync(Def(SessionAction.ShutDown));
        await provider.RunAsync(Def(SessionAction.Restart));
        await provider.RunAsync(Def(SessionAction.SignOut));
        await provider.RunAsync(Def(SessionAction.ScreenOff));

        Assert.Equal(["Lock", "save usage", "ShutDown", "save usage", "Restart", "save usage", "SignOut", "ScreenOff"], session.Calls);
    }

    [Fact]
    public async Task The_recycle_bin_row_says_what_is_in_it_and_does_nothing_when_empty()
    {
        var session = new FakeSession { Bin = new RecycleBinInfo(3, 1536 * 1024) };
        var provider = Provider(session);
        await provider.RefreshAsync(TestData.Snapshot());

        var full = Find(provider, "empty recycle", "Empty Recycle Bin");
        Assert.Equal("Windows · 3 items, 1.5 MB", full.Item.Subtitle);
        Assert.False(full.Item.Actions(default)[0].IsInert);

        session.Bin = new RecycleBinInfo(0, 0);
        await provider.RefreshAsync(TestData.Snapshot());
        var empty = Find(provider, "empty recycle", "Empty Recycle Bin");
        Assert.Equal("Windows · already empty", empty.Item.Subtitle);
        Assert.True(empty.Item.Actions(default)[0].IsInert);
    }

    [Fact]
    public void The_switch_is_on_by_default_and_off_keeps_them_out_of_every_scope()
    {
        var usage = TestData.Usage(_dir);
        Assert.True(new LauncherSettings().Search.Providers.WindowsActions);
        var engine = new SearchEngine([Provider(new FakeSession())], usage, _aliases, _settings);

        Assert.Equal(["Top hit", "Lock", "Commands", "Lock and turn off screen"],
            engine.Search(Query.Parse("lock"), TestData.Snapshot()).Select(r => r.Title));
        Assert.Contains(SearchScope.Commands, engine.AvailableScopes());

        Assert.True(_settings.Update(s => s.Search.Providers.Set(ProviderSwitches.WindowsActionsKey, false)));
        Assert.Empty(engine.Search(Query.Parse("lock"), TestData.Snapshot()));
        Assert.Empty(engine.Search(Query.Parse("lock"), TestData.Snapshot(), SearchScope.Commands));
        Assert.DoesNotContain(SearchScope.Commands, engine.AvailableScopes());
    }

    [Fact]
    public void An_alias_names_its_windows_action()
    {
        var provider = Provider(new FakeSession());
        Assert.Equal("Shut down", provider.DescribeAlias("cmd:win:shutdown"));
        Assert.Null(provider.DescribeAlias("cmd:win:nope"));
    }

    // ---- the result list's confirmation ----

    private static readonly ResultAction Plain = new("Lock", "", () => Task.CompletedTask);
    private static readonly ResultAction Risky = new("Shut down", "", () => Task.CompletedTask, Flags: ActionFlags.Confirm,
        ConfirmTitle: "Press Enter again to shut down");

    [Fact]
    public void The_first_Enter_arms_the_row_and_the_second_runs_it()
    {
        var confirm = new ResultConfirmation();
        var item = TestData.Item("Shut down");

        Assert.False(confirm.Press(item, Risky));
        Assert.True(item.IsArmed);
        Assert.Equal("Press Enter again to shut down", item.TitleText.Text);

        Assert.True(confirm.Press(item, Risky));
        Assert.False(item.IsArmed);
        Assert.Equal("Shut down", item.TitleText.Text);
        Assert.Null(confirm.Armed);
    }

    [Fact]
    public void Another_row_a_plain_action_or_cancelling_disarms()
    {
        var confirm = new ResultConfirmation();
        var first = TestData.Item("Shut down");
        var second = TestData.Item("Restart");

        confirm.Press(first, Risky);
        Assert.False(confirm.Press(second, Risky)); // Enter on another row arms that one instead
        Assert.False(first.IsArmed);
        Assert.True(second.IsArmed);

        Assert.True(confirm.Press(first, Plain));  // a plain action runs at once, and cancels the other
        Assert.False(second.IsArmed);

        confirm.Press(first, Risky);
        confirm.Cancel();                             // a key, a new query, the launcher closing
        Assert.False(first.IsArmed);
        Assert.False(confirm.Press(first, Risky));   // so the next Enter arms again
    }

    [Fact]
    public void Late_results_keep_the_same_result_armed_but_a_different_selection_cancels()
    {
        var confirm = new ResultConfirmation();
        var before = TestData.Item("Shut down", "cmd:win:shutdown");
        confirm.Press(before, Risky);

        var rebuilt = TestData.Item("Shut down", "cmd:win:shutdown");
        confirm.Carry(rebuilt);
        Assert.Same(rebuilt, confirm.Armed);
        Assert.True(rebuilt.IsArmed);
        Assert.False(before.IsArmed);
        Assert.True(confirm.Press(rebuilt, Risky));

        confirm.Press(rebuilt, Risky);
        confirm.Carry(TestData.Item("Lock"));
        Assert.Null(confirm.Armed);
        Assert.False(rebuilt.IsArmed);
    }
}
