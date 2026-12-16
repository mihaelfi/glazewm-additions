using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary>The keyboard-shortcut cheat sheet: <see cref="KeyCatalog"/> (ported from the older launcher's
/// <c>ShortcutCatalogTests</c>, on synthetic config files in a temp folder), its cache, and <see cref="KeySearchProvider"/>
/// in the engine (the <c>!</c> scope).</summary>
public sealed class KeyCatalogTests : IDisposable
{
    private const string Config = """
        general:
          focus_follows_cursor: false

        binding_modes:
          # When enabled, resize with arrows. More text here.
          - name: 'resize'
            keybindings:
              - commands: ['resize --width -2%']
                bindings: ['h', 'left']
              # Leave the mode.
              - commands: ['wm-disable-binding-mode --name resize']
                bindings: ['escape']

        keybindings:
          # Shift focus in a given direction.
          - commands: ['focus --direction left']
            bindings: ['alt+h', 'alt+left']
          - commands: ['focus --direction right']
            bindings: ['alt+l']

          - commands: ['toggle-fullscreen']
            bindings: ['alt+f']

          # Move window to a workspace.
          - commands: ['move --workspace 3', 'focus --workspace 3']
            bindings: ['alt+shift+3']
        """;

    private readonly TempDir _dir = new();
    private readonly string _path;
    private readonly UsageStore _usage;

    public KeyCatalogTests()
    {
        _path = _dir.File("config.yaml");
        File.WriteAllText(_path, Config);
        _usage = TestData.Usage(_dir);
    }

    public void Dispose() => _dir.Dispose();

    // ---- the catalog (ported) ----

    [Fact]
    public void Keybindings_get_titles_keys_and_groups_from_comments()
    {
        var entries = KeyCatalog.LoadGlazeConfig(_path);

        Assert.Equal("Focus window left", entries[0].Title);
        Assert.Equal("Alt+H Alt+←", entries[0].KeysText);
        Assert.Equal("Alt+H   Alt+←", entries[0].KeycapText);
        Assert.Equal("Shift focus in a given direction", entries[0].Group);
        Assert.Equal("GlazeWM", entries[0].Source);
    }

    [Fact]
    public void Group_continues_until_a_blank_line()
    {
        var entries = KeyCatalog.LoadGlazeConfig(_path);

        Assert.Equal("Shift focus in a given direction", entries[1].Group);
        Assert.Equal("Toggle fullscreen", entries[2].Title);
        Assert.Equal("", entries[2].Group);
    }

    [Fact]
    public void Move_then_focus_reads_as_follow()
    {
        var entries = KeyCatalog.LoadGlazeConfig(_path);

        Assert.Equal("Move window to workspace 3 and follow", entries[3].Title);
        Assert.Equal("Move window to a workspace", entries[3].Group);
        Assert.Equal(["move --workspace 3", "focus --workspace 3"], entries[3].Commands);
    }

    [Fact]
    public void Binding_modes_come_after_the_keybindings_with_their_own_source()
    {
        var entries = KeyCatalog.LoadGlazeConfig(_path);
        var modeEntries = entries.Where(e => e.Source == "resize mode").ToList();

        Assert.Equal(4, entries.FindIndex(e => e.Source == "resize mode"));
        Assert.Equal(2, modeEntries.Count);
        Assert.Equal("Resize width -2%", modeEntries[0].Title);
        Assert.Equal("H ←", modeEntries[0].KeysText);
        Assert.Equal("When enabled, resize with arrows", modeEntries[0].Group);
        Assert.Equal("Leave resize mode", modeEntries[1].Title);
        Assert.Equal("Leave the mode", modeEntries[1].Group);
    }

    [Theory]
    [InlineData(new[] { "move --workspace-in-direction left", "focus --workspace-in-direction left" }, "Move window to the screen left and follow")]
    [InlineData(new[] { "shell-exec cmd" }, "Run cmd")]
    [InlineData(new[] { "wm-enable-binding-mode --name resize" }, "Enter resize mode")]
    [InlineData(new[] { "toggle-floating --centered" }, "Toggle floating (centered)")]
    [InlineData(new[] { "focus --workspace 3", "wm-redraw" }, "Go to workspace 3, then Redraw all windows")]
    [InlineData(new[] { "some-new-command" }, "Some new command")]
    public void Commands_are_described_readably(string[] commands, string expected)
    {
        Assert.Equal(expected, KeyCatalog.Describe(commands));
    }

    [Theory]
    [InlineData("oem_question", "/")]
    [InlineData("OemQuestion", "/")]
    [InlineData("left", "←")]
    [InlineData("f", "F")]
    [InlineData("control", "Ctrl")]
    [InlineData("page_down", "PgDn")]
    [InlineData("PgUp", "PgUp")]
    public void Keys_get_friendly_labels(string key, string expected)
    {
        Assert.Equal(expected, KeyCatalog.KeyLabel(key));
    }

    // ---- the catalog (new) ----

    [Fact]
    public void Bindings_and_modes_that_drive_the_launcher_are_left_out()
    {
        File.WriteAllText(_path, """
            binding_modes:
              - name: 'glazelauncher-open'
                keybindings:
                  - commands: ['wm-disable-binding-mode --name glazelauncher-open']
                    bindings: ['escape']
              - name: 'my-open'
                keybindings:
                  - commands: ['wm-disable-binding-mode --name my-open']
                    bindings: ['escape']
            keybindings:
              - commands:
                  - 'wm-enable-binding-mode --name glazelauncher-open'
                  - 'wm-disable-binding-mode --name glazelauncher-open'
                  - 'shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe --ensure'
                bindings: ['alt+space']
              - commands: ['shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe --ensure']
                bindings: ['alt+shift+space']
              - commands: ['wm-enable-binding-mode --name my-open', 'wm-disable-binding-mode --name my-open']
                bindings: ['alt+o']
              - commands: ['wm-redraw']
                bindings: ['alt+shift+w']
            """);

        Assert.Equal(["Enter my-open mode, then Leave my-open mode", "Redraw all windows", "Leave my-open mode"],
            KeyCatalog.LoadGlazeConfig(_path).Select(e => e.Title));
        Assert.Equal(["Redraw all windows"], KeyCatalog.LoadGlazeConfig(_path, signalMode: "My-Open").Select(e => e.Title));
    }

    [Fact]
    public void Block_lists_and_anchors_are_read()
    {
        File.WriteAllText(_path, """
            keybindings:
              - commands: &redraw ['wm-redraw']
                bindings: ['alt+shift+w']
              - commands:
                  - 'move --workspace 3'
                  - 'focus --workspace 3'
                bindings:
                  - 'alt+shift+3'
              - commands: *redraw
                bindings: ['alt+w']
            """);

        var entries = KeyCatalog.LoadGlazeConfig(_path);

        Assert.Equal(["Redraw all windows", "Move window to workspace 3 and follow", "Redraw all windows"], entries.Select(e => e.Title));
        Assert.Equal("Alt+W", entries[2].KeysText);
    }

    [Fact]
    public void The_config_path_follows_GLAZEWM_CONFIG_PATH()
    {
        using (new ScopedEnv("GLAZEWM_CONFIG_PATH", _path)) Assert.Equal(_path, KeyCatalog.ConfigPath);
        using (new ScopedEnv("GLAZEWM_CONFIG_PATH", null))
            Assert.EndsWith(Path.Combine(".glzr", "glazewm", "config.yaml"), KeyCatalog.ConfigPath);
    }

    [Fact]
    public void The_cache_parses_again_only_when_the_file_or_signal_mode_changes()
    {
        var cache = new KeyCatalogCache(() => _path);
        var before = File.ReadAllText(_path);

        Assert.True(cache.Refresh("glazelauncher-open"));
        Assert.Equal(6, cache.Glaze.Count);
        Assert.False(cache.Refresh("glazelauncher-open"));
        Assert.True(cache.Refresh("other-mode"));
        File.WriteAllText(_path, before.Replace("alt+f", "alt+shift+f"));
        Assert.True(cache.Refresh("other-mode"));
        Assert.Equal("Alt+Shift+F", cache.Glaze[2].KeysText);
        Assert.Equal(before.Replace("alt+f", "alt+shift+f"), File.ReadAllText(_path)); // read, never written
    }

    [Fact]
    public void A_config_being_written_is_read_again_on_the_next_open()
    {
        var cache = new KeyCatalogCache(() => _path);
        Assert.True(cache.Refresh(null));
        int count = cache.Glaze.Count;

        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddMinutes(1)); // "changed"
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // an editor saving it
        {
            Assert.False(cache.Refresh(null));
            Assert.Null(cache.Error);
            Assert.Equal(count, cache.Glaze.Count); // the keys read before stay
        }

        File.WriteAllText(_path, File.ReadAllText(_path).Replace("alt+f", "alt+shift+f"));
        Assert.True(cache.Refresh(null));
        Assert.Null(cache.Error);
        Assert.Contains(cache.Glaze, k => k.KeysText == "Alt+Shift+F");
    }

    [Fact]
    public void A_missing_or_broken_config_is_an_error_not_an_exception()
    {
        var missing = new KeyCatalogCache(() => _path + ".missing");
        Assert.True(missing.Refresh(null));
        Assert.Empty(missing.Glaze);
        Assert.Contains("wasn't found", missing.Error);

        File.WriteAllText(_path, "keybindings:\n  - commands: ['a'\n    bindings: [");
        var broken = new KeyCatalogCache(() => _path);
        broken.Refresh(null);
        Assert.Equal("GlazeWM's config isn't valid YAML: a [ ] or { } list isn't closed, or the file ends early", broken.Error);

        File.WriteAllText(_path, "keybindings:\n  - commands: ['a']\n   bindings: ['b']");
        broken.Refresh(null);
        Assert.StartsWith("GlazeWM's config isn't valid YAML (line 3)", broken.Error);
        Assert.Empty(broken.Glaze);
    }

    [Fact]
    public void Launcher_keys_follow_the_settings()
    {
        var defaults = KeyCatalog.LauncherKeys(new LauncherSettings());
        Assert.Equal(("Open or close the launcher", "Alt+Space"), (defaults[0].Title, defaults[0].KeysText));
        Assert.DoesNotContain(defaults, e => e.Title.StartsWith("Open the launcher in Keys", StringComparison.Ordinal));
        Assert.Contains(defaults, e => e.KeysText == "Alt+0–9");
        Assert.Contains(defaults, e => e.KeysText == "Alt+Shift+0–9");
        Assert.Contains(defaults, e => e.KeysText == "Ctrl+Alt+R");
        Assert.Contains(defaults, e => e.KeysText == "Ctrl+J Ctrl+N");
        Assert.Contains(defaults, e => e.KeysText == "Ctrl+P Ctrl+U");
        Assert.All(defaults, e => Assert.True(e.IsLauncher && e.Commands.Count == 0));

        var custom = new LauncherSettings { Hotkey = "ctrl+alt+k", CheatSheetHotkey = "Alt+Shift+OemQuestion" };
        custom.Navigation.EmacsKeys = false;
        var keys = KeyCatalog.LauncherKeys(custom);
        Assert.Equal("Ctrl+Alt+K", keys[0].KeysText);
        Assert.Equal("Alt+Shift+/", keys.Single(e => e.Title.StartsWith("Open the launcher in Keys", StringComparison.Ordinal)).KeysText);
        Assert.DoesNotContain(keys, e => e.KeysText.Contains("Ctrl+J"));
        // The key that actually opens the launcher wins over the settings (another program may hold the new one).
        Assert.Equal("Win+Space", KeyCatalog.LauncherKeys(custom, "Win+Space")[0].KeysText);
    }

    [Fact]
    public void The_in_launcher_keys_list_every_scope_prefix()
    {
        var keys = KeyCatalog.InLauncher(emacsKeys: true).SelectMany(k => k.Combos).ToHashSet();

        foreach (var prefix in Scopes.List.Select(s => s.Prefix))
            if (prefix is { } p) Assert.Contains(p.ToString(), keys);
        Assert.Contains("Ctrl+K", keys);
        Assert.Contains("Ctrl+P", keys);
        Assert.Contains("F1", keys);
        Assert.Contains("??", keys);   // web search and @N were missing from the hand-written list
        Assert.Contains("@N", keys);
    }

    [Fact]
    public void Every_key_the_launcher_handles_is_in_the_list_it_shows()
    {
        var shown = LauncherKeys.All(emacsKeys: true).Select(k => k.Id).ToHashSet();
        var listed = LauncherKeys.All(emacsKeys: true).SelectMany(k => k.Combos).ToHashSet();
        foreach (var entry in LauncherKeys.Handled)
        {
            // Tab is shown under "Move the selection"; Ctrl+0–9 is one line for twenty chords.
            Assert.True(shown.Contains(entry.Id) || entry.Bindings.All(b => listed.Contains(b.Label)), $"{entry.Id} isn't listed");
            Assert.NotEmpty(entry.Bindings);
        }
        Assert.DoesNotContain(LauncherKeys.All(emacsKeys: false), k => k.EmacsOnly);
    }

    private static readonly KeyState Results = new(InActions: false, Browsing: false, QueryEmpty: false, CaretAtEnd: true, InScope: false, EmacsKeys: true);

    [Theory]
    [InlineData(Key.K, ModifierKeys.Control, "Actions")]
    [InlineData(Key.F1, ModifierKeys.None, "Help")]
    [InlineData(Key.Tab, ModifierKeys.Shift, "SelectPrevious")]
    [InlineData(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, "PreviousScope")]
    [InlineData(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift, "Enter")]
    [InlineData(Key.P, ModifierKeys.Control | ModifierKeys.Alt, "None")]   // AltGr+P types a letter
    [InlineData(Key.D3, ModifierKeys.Control, "None")]                     // on the results: the actions' Ctrl+3
    [InlineData(Key.Back, ModifierKeys.None, "None")]                       // text to delete
    [InlineData(Key.S, ModifierKeys.Control, "None")]                       // only while browsing
    [InlineData(Key.W, ModifierKeys.Control, "None")]                       // the selected result's Close
    public void The_key_table_says_what_a_key_does_on_the_results(Key key, ModifierKeys mods, string command)
    {
        Assert.Equal(Enum.Parse<KeyCommand>(command), LauncherKeys.Match(key, mods, Results));
    }

    [Fact]
    public void The_key_table_follows_the_launchers_state()
    {
        Assert.Equal(KeyCommand.RunRow, LauncherKeys.Match(Key.NumPad3, ModifierKeys.Control, Results with { InActions = true }));
        Assert.Equal(KeyCommand.ActionsBack, LauncherKeys.Match(Key.Left, ModifierKeys.None, Results with { InActions = true, QueryEmpty = true }));
        Assert.Equal(KeyCommand.BackToAll, LauncherKeys.Match(Key.Back, ModifierKeys.None, Results with { InScope = true, QueryEmpty = true }));
        Assert.Equal(KeyCommand.BrowseUp, LauncherKeys.Match(Key.Back, ModifierKeys.None, Results with { Browsing = true, QueryEmpty = true }));
        Assert.Equal(KeyCommand.BrowseSortReverse, LauncherKeys.Match(Key.S, ModifierKeys.Control | ModifierKeys.Shift, Results with { Browsing = true }));
        // Ctrl+F widens a folder search to all files, only while browsing (elsewhere it stays the result's chord).
        Assert.Equal(KeyCommand.BrowseWiden, LauncherKeys.Match(Key.F, ModifierKeys.Control, Results with { Browsing = true }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.F, ModifierKeys.Control, Results));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.F, ModifierKeys.Control, Results with { Browsing = true, InActions = true }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.Right, ModifierKeys.None, Results with { CaretAtEnd = false }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.J, ModifierKeys.Control, Results with { EmacsKeys = false }));
        // Ctrl+U moves up wherever Ctrl+P does: the results, browsing, the action list and its levels.
        foreach (var state in new[] { Results, Results with { Browsing = true }, Results with { InActions = true, QueryEmpty = true } })
            Assert.Equal(KeyCommand.SelectPrevious, LauncherKeys.Match(Key.U, ModifierKeys.Control, state));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.U, ModifierKeys.Control, Results with { EmacsKeys = false }));
        // Space shows a clipboard image large only with an empty box; otherwise it's a space to type.
        Assert.Equal(KeyCommand.ViewImage, LauncherKeys.Match(Key.Space, ModifierKeys.None, Results with { ImageRow = true, QueryEmpty = true }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.Space, ModifierKeys.None, Results with { ImageRow = true }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.Space, ModifierKeys.None, Results with { QueryEmpty = true }));
        Assert.Equal(KeyCommand.None, LauncherKeys.Match(Key.Space, ModifierKeys.None,
            Results with { ImageRow = true, QueryEmpty = true, InActions = true }));
    }

    [Fact]
    public void A_glazewm_command_shows_its_key_and_can_be_copied()
    {
        var cache = new KeyCatalogCache(() => _path);
        cache.Refresh(null);
        var provider = new CommandSearchProvider(TestData.Actions(_dir), cache);
        var row = provider.Search(new SearchContext(Query.Parse("fullscreen"), TestData.Snapshot(), new Dictionary<string, double>(),
            AliasBook.NoHits, SearchScope.Commands)).Single().Item;

        Assert.Equal("GlazeWM · focused window · Alt+F", row.Subtitle);
        var copy = row.Actions(new ActionContext(TestData.Snapshot(), null)).Single(a => a.Id == "command.copy");
        Assert.Equal("toggle-fullscreen", copy.Detail);
    }

    [Fact]
    public void Plugins_declared_shortcuts_are_listed_inside_the_launcher()
    {
        var keys = KeyCatalog.LauncherKeys(new LauncherSettings(), pluginKeys: [("VS Code: Close editor", "Ctrl+W")]);
        var entry = keys.Single(e => e.Title == "VS Code: Close editor");
        Assert.Equal((KeyCatalog.InsideGroup, "Ctrl+W"), (entry.Group, entry.KeysText));
    }

    // ---- the provider and the ! scope ----

    private KeySearchProvider Provider(SettingsStore? settings = null, Func<string, Task>? run = null, string? path = null) =>
        new(settings, run ?? (_ => Task.CompletedTask), cache: new KeyCatalogCache(() => path ?? _path));

    private SearchEngine Engine(SettingsStore settings, params ISearchProvider[] providers) =>
        new(providers, _usage, TestData.Aliases(settings), settings);

    private static string[] Titles(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToArray();

    [Fact]
    public async Task An_empty_bang_lists_global_launcher_keys_then_GlazeWM_then_the_keys_inside()
    {
        var settings = TestData.Settings(_dir);
        var provider = Provider(settings);
        await provider.RefreshAsync(TestData.Snapshot());

        var rows = Engine(settings, provider).Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Keys);

        var titles = Titles(rows);
        Assert.Equal(provider.Entries().Select(e => e.Title), titles);
        Assert.Equal("Open or close the launcher", titles[0]);
        int glaze = Array.IndexOf(titles, "Focus window left");
        Assert.Equal(Array.IndexOf(titles, "Sync workspaces to monitors") + 1, glaze);
        Assert.Equal(["Focus window left", "Focus window right", "Toggle fullscreen", "Move window to workspace 3 and follow",
            "Resize width -2%", "Leave resize mode"], titles[glaze..(glaze + 6)]);
        Assert.Equal("Run the selected result's default action", titles[glaze + 6]);
        Assert.Equal("Alt+H   Alt+←", rows[glaze].Keys);
        Assert.Equal("GlazeWM · Shift focus in a given direction", rows[glaze].Subtitle);
        Assert.Equal("", rows[glaze].Badge);
    }

    [Theory]
    [InlineData("fullscreen", "Toggle fullscreen")]
    [InlineData("alt+shift+3", "Move window to workspace 3 and follow")]
    [InlineData("alt shift 3", "Move window to workspace 3 and follow")]
    [InlineData("move --workspace", "Move window to workspace 3 and follow")]
    [InlineData("shift focus", "Focus window left")]
    [InlineData("with arrows", "Resize width -2%")]
    public async Task Typing_searches_titles_keys_commands_and_groups(string query, string expectedFirst)
    {
        var settings = TestData.Settings(_dir);
        var provider = Provider(settings);
        await provider.RefreshAsync(TestData.Snapshot());

        var rows = Engine(settings, provider).Search(Query.Parse(query), TestData.Snapshot(), SearchScope.Keys);

        Assert.Equal(expectedFirst, rows[0].Title);
    }

    [Fact]
    public async Task A_command_or_group_match_is_shown_and_highlighted_in_the_subtitle()
    {
        var settings = TestData.Settings(_dir);
        var provider = Provider(settings);
        await provider.RefreshAsync(TestData.Snapshot());
        var engine = Engine(settings, provider);

        var byCommand = engine.Search(Query.Parse("focus --workspace"), TestData.Snapshot(), SearchScope.Keys)
            .First(r => r.Title == "Move window to workspace 3 and follow");
        Assert.Equal("GlazeWM · move --workspace 3; focus --workspace 3", byCommand.Subtitle);
        Assert.NotNull(byCommand.SubtitleText.Positions);

        var byGroup = engine.Search(Query.Parse("given direction"), TestData.Snapshot(), SearchScope.Keys)[0];
        Assert.Equal("GlazeWM · Shift focus in a given direction", byGroup.Subtitle);
        Assert.Equal(10, byGroup.SubtitleMatchStart);
    }

    [Fact]
    public async Task Keys_are_keyword_only_by_default_and_a_size_mixes_them_into_All()
    {
        var provider = Provider(TestData.Settings(_dir));
        await provider.RefreshAsync(TestData.Snapshot());
        var app = new FakeProvider(ResultKind.App, TestData.Hit("Fullscreen viewer", MatchQuality.Strong, 900));

        var settings = TestData.Settings(_dir);
        Assert.Equal(["Top hit", "Fullscreen viewer"], Titles(Engine(settings, app, Provider(settings)).Search(Query.Parse("fullscreen"), TestData.Snapshot())));
        Assert.DoesNotContain(Engine(settings, Provider(settings)).Search(Query.Parse(""), TestData.Snapshot()), r => r.Keys.Length > 0);

        var mixed = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "keys": 1 } } }""");
        var withKeys = Provider(mixed);
        await withKeys.RefreshAsync(TestData.Snapshot());
        var rows = Engine(mixed, app, withKeys).Search(Query.Parse("focus"), TestData.Snapshot());
        var header = rows.Single(r => r.IsHeader && r.Title == "Keys");
        Assert.Equal("! for all", header.Subtitle);
        Assert.Equal(SearchScope.Keys, rows[rows.IndexOf(header) + 2].ScopeLink); // one row, then "Show all"
        Assert.Empty(Engine(mixed, withKeys).Search(Query.Parse(""), TestData.Snapshot())); // never on the home screen
    }

    [Fact]
    public async Task An_alias_finds_a_key_in_All_where_keys_are_kept_out()
    {
        var settings = TestData.Settings(_dir);
        var provider = Provider(settings);
        await provider.RefreshAsync(TestData.Snapshot());
        var engine = Engine(settings, provider);
        var key = engine.Search(Query.Parse("open or close the launcher"), TestData.Snapshot(), SearchScope.Keys)[0];
        Assert.Empty(engine.Search(Query.Parse("tfx"), TestData.Snapshot()));

        settings.Update(s => s.Aliases["tfx"] = key.AliasKey!);
        var rows = engine.Search(Query.Parse("tfx"), TestData.Snapshot());

        var found = Assert.Single(rows, r => !r.IsHeader);
        Assert.Equal(key.Title, found.Title);
        Assert.Equal("tfx", found.MatchedAlias);
        Assert.Equal(key.UsageKey, key.AliasKey);
    }

    [Fact]
    public async Task At_N_finds_no_keys()
    {
        var settings = TestData.Settings(_dir);
        var provider = Provider(settings);
        await provider.RefreshAsync(TestData.Snapshot());

        Assert.Empty(Engine(settings, provider).Search(Query.Parse("focus @3"), TestData.Snapshot(), SearchScope.Keys));
    }

    [Fact]
    public async Task A_config_that_cant_be_read_is_a_pinned_row_in_bang_and_the_launcher_keys_stay()
    {
        var settings = TestData.Settings(_dir);
        var provider = Provider(settings, path: _path + ".missing");
        await provider.RefreshAsync(TestData.Snapshot());

        var rows = Engine(settings, provider).Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Keys);

        Assert.StartsWith("GlazeWM's config wasn't found", rows[0].Title);
        Assert.True(rows[0].Actions(default)[0].IsInert);
        Assert.Equal("Open or close the launcher", rows[1].Title);
        Assert.All(rows.Skip(1), r => Assert.StartsWith("Launcher", r.Subtitle));
    }

    [Fact]
    public async Task Enter_runs_the_commands_exactly_as_written_in_order()
    {
        File.WriteAllText(_path, """
            keybindings:
              - commands: ['move --workspace 12', 'focus --workspace 12']
                bindings: ['alt+shift+2']
              - commands: ['shell-exec "C:/Program Files/Tool/tool.exe" --flag']
                bindings: ['alt+t']
            """);
        var sent = new List<string>();
        var provider = Provider(TestData.Settings(_dir), run: command => { sent.Add(command); return Task.CompletedTask; });
        await provider.RefreshAsync(TestData.Snapshot());
        var glaze = provider.Entries().Where(e => !e.IsLauncher).ToList();

        foreach (var entry in glaze)
        {
            var run = provider.ActionsFor(entry)[0];
            Assert.Equal("Run", run.Title);
            Assert.True(run.Flags.HasFlag(ActionFlags.RestoreFocus));
            await run.Run!();
        }

        Assert.Equal(["move --workspace 12", "focus --workspace 12", "shell-exec \"C:/Program Files/Tool/tool.exe\" --flag"], sent);
    }

    [Fact]
    public async Task A_refused_command_stops_the_rest()
    {
        var sent = new List<string>();
        var provider = Provider(run: command =>
        {
            sent.Add(command);
            return command.StartsWith("move", StringComparison.Ordinal) ? Task.FromException(new GlazeException("no")) : Task.CompletedTask;
        });

        await provider.RunAsync(["move --workspace 3", "focus --workspace 3"]);

        Assert.Equal(["move --workspace 3"], sent);
    }

    [Fact]
    public async Task GlazeWM_rows_copy_keys_and_command_and_launcher_rows_have_nothing_to_run()
    {
        var provider = Provider();
        await provider.RefreshAsync(TestData.Snapshot());
        var move = provider.Entries().Single(e => e.Title == "Move window to workspace 3 and follow");
        var launcher = provider.Entries().First(e => e.IsLauncher);

        var glazeActions = provider.ActionsFor(move);
        Assert.Equal(["Run", "Copy keys", "Copy command"], glazeActions.Select(a => a.Title));
        Assert.Equal("Alt+Shift+3", glazeActions[1].Detail);
        Assert.Equal("move --workspace 3; focus --workspace 3", glazeActions[2].Detail);

        var launcherActions = provider.ActionsFor(launcher);
        Assert.True(launcherActions[0].IsInert);
        Assert.Equal(["Press the keys to use it", "Copy keys"], launcherActions.Select(a => a.Title));
        // No Ctrl chord (Ctrl+1–9 = workspace) does anything on a cheat-sheet row.
        foreach (var actions in new[] { glazeActions, launcherActions })
            for (int digit = 0; digit <= 9; digit++)
                Assert.Null(ResultAction.Find(actions, KeyChord.CtrlDigit(digit), allowConfirm: false));
    }

    [Fact]
    public void The_keys_settings_default_to_on_keyword_only_and_no_hotkey()
    {
        var s = new LauncherSettings();
        Assert.True(s.Search.Providers.Keys);
        Assert.Equal(0, s.Search.SectionSizes.Keys);
        Assert.Equal(0, s.Search.SectionSizes.For(ResultKind.Key));
        Assert.Equal("", s.CheatSheetHotkey);

        var loaded = TestData.Settings(_dir, """
            { "cheatSheetHotkey": "  Alt+Shift+OemQuestion ", "search": { "providers": { "keys": false }, "sectionSizes": { "keys": 99 } } }
            """).Current;
        Assert.Equal("Alt+Shift+OemQuestion", loaded.CheatSheetHotkey);
        Assert.False(loaded.Search.Providers.IsOn(ProviderSwitches.KeysKey));
        Assert.Equal(20, loaded.Search.SectionSizes.Keys);
        Assert.Equal("", TestData.Settings(_dir, """{ "cheatSheetHotkey": null }""").Current.CheatSheetHotkey);
    }

    [Fact]
    public void Switching_keys_off_hides_the_chip_and_bang_is_typed_as_text()
    {
        ISearchProvider[] providers = [new FakeProvider(ResultKind.App, _ => [], settingKey: ProviderSwitches.AppsKey), Provider()];

        Assert.Contains(SearchScope.Keys, Engine(TestData.Settings(_dir), providers).AvailableScopes());
        Assert.DoesNotContain(SearchScope.Keys,
            Engine(TestData.Settings(_dir, """{ "search": { "providers": { "keys": false } } }"""), providers).AvailableScopes());
    }
}
