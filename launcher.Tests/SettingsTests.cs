namespace GlazeLauncher.Tests;

/// <summary>settings.json (Settings.cs): defaults, normalization, unknown keys, broken files, and Open with rules.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Defaults_are_todays_behaviour()
    {
        var s = new LauncherSettings();

        Assert.Equal(1, s.Version);
        Assert.Equal("Alt+Space", s.Hotkey);
        Assert.Equal("primaryFirst", s.WorkspaceOrder);
        Assert.Empty(s.Aliases);
        Assert.Empty(s.IndexedFolders);
        Assert.Empty(s.OpenWith);
        Assert.Null(s.Unknown);
    }

    [Fact]
    public void A_missing_file_is_written_with_defaults()
    {
        var store = TestData.Settings(_dir);

        var text = File.ReadAllText(store.FilePath);
        Assert.Contains("\"version\": 1", text);
        Assert.Contains("\"hotkey\": \"Alt+Space\"", text);
        Assert.Contains("\"workspaceOrder\": \"primaryFirst\"", text);
        Assert.False(store.IsBroken);
    }

    [Fact]
    public void Comments_trailing_commas_and_nulls_are_accepted()
    {
        var store = TestData.Settings(_dir, """
            {
              // a hand edit
              "hotkey": null,
              "aliases": null,
              "indexedFolders": [ null, { "path": " " }, { "path": "C:/shortcuts", "badge": "Shortcut" } ],
              "openWith": null,
            }
            """);

        var s = store.Current;
        Assert.Equal("Alt+Space", s.Hotkey);
        Assert.Empty(s.Aliases);
        Assert.Equal("C:/shortcuts", Assert.Single(s.IndexedFolders).Path);
        Assert.Empty(s.OpenWith);
    }

    [Theory]
    [InlineData("leftToRight", "leftToRight")]
    [InlineData(" LEFTTORIGHT ", "leftToRight")]
    [InlineData("primaryFirst", "primaryFirst")]
    [InlineData("sideways", "primaryFirst")]
    public void Workspace_order_is_one_of_two_values(string value, string expected)
    {
        var store = TestData.Settings(_dir, $$"""{ "workspaceOrder": "{{value}}" }""");

        Assert.Equal(expected, store.Current.WorkspaceOrder);
    }

    [Fact]
    public void Alias_keys_are_case_insensitive_after_loading()
    {
        var store = TestData.Settings(_dir, """{ "aliases": { "Codex": "app:x" } }""");

        Assert.Equal("app:x", store.Current.Aliases["CODEX"]);
    }

    [Fact]
    public void Unknown_keys_survive_a_save()
    {
        var store = TestData.Settings(_dir, """
            {
              "futureKey": { "nested": [1, 2] },
              "openWith": [ { "exe": "C:\\Tools\\edit.exe", "futureRuleKey": true } ],
              "indexedFolders": [ { "path": "C:/x", "futureFolderKey": "y" } ]
            }
            """);

        Assert.True(store.Update(s => s.Hotkey = "Ctrl+Space"));

        var text = File.ReadAllText(store.FilePath);
        Assert.Contains("\"futureKey\"", text);
        Assert.Contains("\"nested\"", text);
        Assert.Contains("\"futureRuleKey\": true", text);
        Assert.Contains("\"futureFolderKey\": \"y\"", text);
        Assert.Contains("\"hotkey\": \"Ctrl+Space\"", text);
    }

    [Fact]
    public void Update_works_on_a_copy_and_raises_Changed()
    {
        var store = TestData.Settings(_dir);
        var before = store.Current;
        LauncherSettings? raised = null;
        store.Changed += s => raised = s;

        store.Update(s => s.Aliases["x"] = "app:x");

        Assert.Empty(before.Aliases);
        Assert.Same(store.Current, raised);
        Assert.Equal("app:x", store.Current.Aliases["x"]);
    }

    [Fact]
    public void A_broken_file_keeps_the_last_good_settings_and_refuses_to_save()
    {
        var store = TestData.Settings(_dir, """{ "hotkey": "Ctrl+Space" }""");
        File.WriteAllText(store.FilePath, """{ "hotkey": "Alt+X", """);

        store.Load();

        Assert.True(store.IsBroken);
        Assert.Equal("Ctrl+Space", store.Current.Hotkey);
        Assert.False(store.Update(s => s.Hotkey = "Alt+Y"));
        Assert.Equal("""{ "hotkey": "Alt+X", """, File.ReadAllText(store.FilePath));

        File.WriteAllText(store.FilePath, """{ "hotkey": "Alt+X" }""");
        store.Load();
        Assert.False(store.IsBroken);
        Assert.Equal("Alt+X", store.Current.Hotkey);
    }

    [Fact]
    public void Open_with_rules_are_cleaned_up_on_load()
    {
        var store = TestData.Settings(_dir, """
            {
              "openWith": [
                { "name": "No program" },
                { "exe": "  C:\\Tools\\Edit Plus.exe  ", "arguments": null, "extensions": ["MD", "*.txt", ".md", "bad name", "*"] },
                { "name": "Viewer", "exe": "C:\\Tools\\view.exe", "arguments": "-r {path}", "enter": true }
              ]
            }
            """);

        var rules = store.Current.OpenWith;
        Assert.Equal(2, rules.Count);
        Assert.Equal(@"C:\Tools\Edit Plus.exe", rules[0].Exe);
        Assert.Equal("Edit Plus", rules[0].Name);
        Assert.Equal("\"{path}\"", rules[0].Arguments);
        Assert.Equal([".md", ".txt", "*"], rules[0].Extensions);
        Assert.False(rules[0].Enter);
        Assert.Equal("-r {path}", rules[1].Arguments);
        Assert.True(rules[1].Enter);
        Assert.Empty(rules[1].Extensions);
    }

    [Theory]
    [InlineData("md", ".md")]
    [InlineData(".MD", ".md")]
    [InlineData("*.md", ".md")]
    [InlineData("  txt ", ".txt")]
    [InlineData("*", "*")]
    [InlineData("*.*", "*")]
    [InlineData("folder", "<folder>")]
    [InlineData("Folders", "<folder>")]
    [InlineData("<folder>", "<folder>")]
    [InlineData("tar.gz", null)]
    [InlineData("m d", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Extensions_normalize_to_a_lower_case_dot_form(string? text, string? expected)
    {
        Assert.Equal(expected, OpenWithRule.NormalizeExtension(text));
    }

    // ---- saving and change events ----------------------------------------------------------------

    [Fact]
    public void A_save_that_fails_changes_nothing_and_says_so()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, """{ "switchToEnglish": true }""");
        int moves = 0;
        var store = new SettingsStore(path) { MoveFile = (_, _) => { moves++; throw new IOException("locked by a scanner"); } };
        store.Load();
        var raised = new List<LauncherSettings>();
        store.Changed += raised.Add;

        Assert.False(store.Update(s => s.SwitchToEnglish = false));

        Assert.True(store.Current.SwitchToEnglish);
        Assert.Empty(raised);
        Assert.Equal(3, moves); // tried again before giving up
        Assert.Contains("\"switchToEnglish\": true", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_save_that_works_on_a_retry_is_saved()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, "{}");
        int moves = 0;
        var store = new SettingsStore(path)
        {
            MoveFile = (from, to) => { if (++moves == 1) throw new IOException("briefly locked"); File.Move(from, to, overwrite: true); },
        };
        store.Load();

        Assert.True(store.Update(s => s.SwitchToEnglish = false));
        Assert.False(store.Current.SwitchToEnglish);
        Assert.Contains("\"switchToEnglish\": false", File.ReadAllText(path));
    }

    [Fact]
    public void Changed_always_carries_the_current_settings_in_order()
    {
        var store = TestData.Settings(_dir);
        var seen = new List<int>();
        store.Changed += s =>
        {
            if (s.WindowWidth == 600) store.Update(n => n.WindowWidth = 700); // a handler that changes them again
        };
        store.Changed += s => seen.Add(s.WindowWidth);

        Assert.True(store.Update(s => s.WindowWidth = 600));

        Assert.Equal([700], seen); // never the older 600 after the newer 700
        Assert.Equal(700, store.Current.WindowWidth);
    }

    [Fact]
    public void Computed_values_are_not_written_and_old_copies_of_them_are_dropped()
    {
        using var dir = new TempDir();
        Assert.DoesNotContain("maxSizeBytes", File.ReadAllText(TestData.Settings(dir).FilePath));
        Assert.DoesNotContain("\"scale\"", File.ReadAllText(TestData.Settings(dir).FilePath));

        var store = TestData.Settings(dir, """{ "clipboard": { "maxSizeBytes": 5 }, "presentMode": { "scale": 1.25, "size": "large" } }""");
        Assert.True(store.Update(s => s.WindowWidth = 800));
        var saved = File.ReadAllText(store.FilePath);
        Assert.DoesNotContain("maxSizeBytes", saved);
        Assert.DoesNotContain("\"scale\"", saved);
        Assert.Equal(1.25, store.Current.PresentMode.Scale);
    }
}