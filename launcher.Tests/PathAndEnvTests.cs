namespace GlazeLauncher.Tests;

/// <summary>Typed paths, the % scope (environment variables and folders) and the secret rule.</summary>
public sealed class PathAndEnvTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private const string Home = @"C:\Users\me";
    private const string SecretValue = "s3cr3t-value-xyz";

    private readonly TempDir _dir = new();
    private readonly UsageStore _usage;

    public PathAndEnvTests() => _usage = TestData.Usage(_dir);

    public void Dispose() => _dir.Dispose();

    private static string? Var(string name) => name.ToUpperInvariant() switch
    {
        "APPDATA" => @"C:\Users\me\AppData\Roaming",
        "SHARE" => @"\\srv\share",
        _ => null,
    };

    // ---- TypedPath ----

    [Theory]
    [InlineData(@"C:\Win", @"C:\Win", @"C:\", "Win")]
    [InlineData("C:", @"C:\", @"C:\", "")]
    [InlineData("c:/Windows/", @"c:\Windows", @"c:\Windows\", "")]
    [InlineData(@"~\Docs", @"C:\Users\me\Docs", @"C:\Users\me\", "Docs")]
    [InlineData("~", @"C:\Users\me", @"C:\Users\me\", "")]
    [InlineData(@"%appdata%\Co", @"C:\Users\me\AppData\Roaming\Co", @"C:\Users\me\AppData\Roaming\", "Co")]
    [InlineData(@".\src", @"D:\proj\src", @"D:\proj\", "src")]
    [InlineData(@"..\", @"D:\", @"D:\", "")]
    [InlineData(@"\\srv\share\", @"\\srv\share", @"\\srv\share\", "")]
    [InlineData(@"%share%\docs\re", @"\\srv\share\docs\re", @"\\srv\share\docs\", "re")]
    [InlineData(@"C:\100%\x", @"C:\100%\x", @"C:\100%\", "x")]
    public void A_typed_path_resolves_to_the_path_its_folder_and_the_typed_name(string text, string full, string parent, string leaf)
    {
        var typed = TypedPath.Resolve(text, Var, Home, @"D:\proj");
        Assert.Equal(new TypedPathResult(full, parent, leaf), typed);
    }

    [Theory]
    [InlineData(@"C:\\src\\worktrees\\Contoso.Base\\12345-some-feature", @"C:\src\worktrees\Contoso.Base\12345-some-feature")]
    [InlineData("C:/src/worktrees/Contoso.Base/12345-some-feature/", @"C:\src\worktrees\Contoso.Base\12345-some-feature")]
    [InlineData(@"""C:\src\worktrees\x\""", @"C:\src\worktrees\x")]
    [InlineData(@"'C:\\src\\x'", @"C:\src\x")]
    [InlineData(@"  ""C:\\src\\x\\""  ", @"C:\src\x")]
    [InlineData(@"\\\\srv\\share\\docs\\x", @"\\srv\share\docs\x")]
    [InlineData(@"\\srv\share\\docs", @"\\srv\share\docs")]
    [InlineData(@"%appdata%\\Code", @"C:\Users\me\AppData\Roaming\Code")]
    public void Pasted_paths_with_quotes_doubled_backslashes_or_slashes_resolve(string text, string full)
    {
        Assert.True(TypedPath.LooksLikePath(text));
        Assert.Equal(full, TypedPath.Resolve(text, Var, Home)?.Full);
    }

    [Fact]
    public void A_pasted_path_with_a_trailing_separator_lists_its_folder()
    {
        var typed = TypedPath.Resolve(@"""C:\\src\\x\\""", Var, Home);
        Assert.Equal(new TypedPathResult(@"C:\src\x", @"C:\src\x\", ""), typed);
    }

    [Fact]
    public void A_relative_path_starts_from_the_profile_without_an_Explorer_folder()
    {
        Assert.Equal(@"C:\Users\me\x", TypedPath.Resolve(@".\x", Var, Home)?.Full);
    }

    [Theory]
    [InlineData(@"\\srv")]
    [InlineData(@"\\srv\share")]
    public void A_server_or_share_name_is_never_listed(string text)
    {
        var typed = TypedPath.Resolve(text, Var, Home);
        Assert.NotNull(typed);
        Assert.Null(typed.Value.Parent);
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("C:foo")]
    [InlineData(@"%nope%\x")]
    [InlineData(@"%secret%\x")]
    [InlineData(@"\\?\C:\x")]
    [InlineData(@"C:\a*b")]
    [InlineData("%user")]
    [InlineData("50% off")]
    public void Other_text_and_unknown_or_secret_variables_are_no_path(string text)
    {
        Assert.Null(TypedPath.Resolve(text, Var, Home));
    }

    [Fact]
    public void A_folder_token_and_words_are_a_search_inside_that_folder()
    {
        Assert.True(TypedPath.SplitScoped("%appdata% code settings", out var folder, out var words));
        Assert.Equal(("%appdata%", "code settings"), (folder, words));
        Assert.True(TypedPath.SplitScoped("~ notes", out folder, out _));
        Assert.Equal("~", folder);
        Assert.False(TypedPath.SplitScoped(@"C:\Program Files\x", out _, out _));
        Assert.False(TypedPath.SplitScoped(@"%appdata%\Code", out _, out _));
    }

    // ---- the secret rule ----

    [Theory]
    [InlineData("REGISTRY_PAT")]
    [InlineData("GH_TOKEN")]
    [InlineData("NUGET_API_KEY")]
    [InlineData("AWS_SECRET_ACCESS_KEY")]
    [InlineData("DB_PASSWORD")]
    [InlineData("db_pass")]
    [InlineData("AZURE_CREDENTIALS")]
    [InlineData("SSH_AUTH_SOCK")]
    [InlineData("STORAGE_SAS")]
    [InlineData("my-pat")]
    public void Names_that_look_like_secrets_are_secrets(string name) => Assert.True(EnvSecrets.IsSecret(name));

    [Theory]
    [InlineData("PATH")]
    [InlineData("PATHEXT")]
    [InlineData("PSModulePath")]
    [InlineData("APPDATA")]
    [InlineData("USERPROFILE")]
    [InlineData("ProgramFiles")]
    [InlineData("PATTERN_DIR")]
    [InlineData("PROCESSOR_ARCHITECTURE")]
    public void Ordinary_names_are_not(string name) => Assert.False(EnvSecrets.IsSecret(name));

    // ---- the table ----

    [Fact]
    public void Registry_values_win_over_the_process_and_Path_joins_the_machine_and_the_user()
    {
        var merged = EnvironmentTable.Merge(
        [
            ("TEMP", @"C:\old", EnvSource.Process),
            ("Temp", @"C:\Users\me\Temp", EnvSource.User),
            ("Path", @"C:\Windows;", EnvSource.System),
            ("PATH", @"C:\Users\me\bin", EnvSource.User),
            ("APPDATA", @"C:\Users\me\AppData\Roaming", EnvSource.Session),
            ("EMPTY", "", EnvSource.User),
        ]);

        Assert.Equal(["APPDATA", "Path", "Temp"], merged.Select(v => v.Name));
        Assert.Equal(@"C:\Windows;C:\Users\me\bin", merged.Single(v => v.Name == "Path").Value);
        Assert.Equal((@"C:\Users\me\Temp", EnvSource.User), merged.Single(v => v.Name == "Temp") is var t ? (t.Value, t.Source) : default);
        Assert.Equal("session", merged[0].Badge);
    }

    [Fact]
    public void A_secret_is_never_a_value_for_a_path()
    {
        var env = Table();
        Assert.Equal(SecretValue, env.Find("registry_pat")?.Value);
        Assert.Null(env.ValueForPath("REGISTRY_PAT"));
        Assert.Equal(@"C:\Users\me\AppData\Roaming", env.ValueForPath("appdata"));
    }

    // ---- the % scope ----

    [Fact]
    public void The_well_known_folders_resolve_on_this_PC()
    {
        var folders = ShellFolders.Resolve().ToDictionary(f => f.Name, f => f.Path);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"), folders["Fonts"], ignoreCase: true);
        Assert.EndsWith(@"\Startup", folders["Startup"]);
        Assert.EndsWith(@"\SendTo", folders["SendTo"]);
        Assert.EndsWith(@"\Recent", folders["Recent"]);
        Assert.EndsWith(@"\Programs", folders["Start menu programs (all users)"]);
        Assert.EndsWith(@"\.glzr\glazewm", folders["GlazeWM config"]);
        Assert.Equal(18, folders.Count);
    }
    private static EnvironmentTable Table(params ShellFolder[] folders)
    {
        var env = new EnvironmentTable(() =>
        [
            ("USERPROFILE", Home, EnvSource.Session),
            ("USERNAME", "me", EnvSource.Session),
            ("USERDOMAIN", "HOME-PC", EnvSource.Session),
            ("APPDATA", @"C:\Users\me\AppData\Roaming", EnvSource.Session),
            ("LOCALAPPDATA", @"C:\Users\me\AppData\Local", EnvSource.Session),
            ("TEMP", @"C:\Users\me\AppData\Local\Temp", EnvSource.User),
            ("ProgramFiles", @"C:\Program Files", EnvSource.Process),
            ("ProgramData", @"C:\ProgramData", EnvSource.Process),
            ("COMPUTERNAME", "HOME-PC", EnvSource.Process),
            ("Path", @"C:\Windows;C:\Users\me\bin", EnvSource.System),
            ("REGISTRY_PAT", SecretValue, EnvSource.User),
        ], () => folders);
        env.Reload();
        return env;
    }

    private static PathExistence Existence(Func<string, PathState> check) => new(check, _ => false);

    private SearchEngine Engine(SettingsStore? settings, params ISearchProvider[] providers) =>
        new(providers, _usage, TestData.Aliases(settings ?? TestData.Settings(_dir)), settings);

    private static List<ResultItem> Rows(SearchEngine engine, string text, SearchScope scope) =>
        engine.Search(Query.Parse(text), TestData.Snapshot(), scope).Where(r => !r.IsHeader).ToList();

    private (SearchEngine Engine, PathExistence Existence) EnvEngine(Func<string, PathState>? check = null, SettingsStore? settings = null,
        params ShellFolder[] folders)
    {
        var env = Table(folders);
        var existence = Existence(check ?? (_ => PathState.Missing));
        var rows = new PathRows(env, new PathChildren(null, _ => [], _ => false), existence, null, isNetwork: _ => false, home: Home);
        return (Engine(settings, new EnvSearchProvider(env, rows, existence, _ => false)), existence);
    }

    [Fact]
    public void An_environment_variable_takes_an_alias_like_other_results()
    {
        var settings = TestData.Settings(_dir);
        var (engine, _) = EnvEngine(settings: settings);
        var temp = Rows(engine, "temp", SearchScope.Env).Single(r => r.Title == "%TEMP%");
        Assert.Equal("env:TEMP", temp.AliasKey);
        Assert.Contains(engine.ActionsFor(temp, new ActionContext(TestData.Snapshot(), null)), a => a.Id == "alias.add");
        Assert.Equal("environment variable", AliasKinds.NameOf("env:TEMP"));

        Assert.True(settings.Update(s => s.Aliases["scratch"] = "env:TEMP"));
        var hit = Rows(engine, "scratch", SearchScope.Env).Single();
        Assert.Equal(("%TEMP%", "scratch"), (hit.Title, hit.MatchedAlias));
    }

    [Theory]
    [InlineData("user", new[] { "%USERDOMAIN%", "%USERNAME%", "%USERPROFILE%" })]
    [InlineData("appd", new[] { "%APPDATA%", "%LOCALAPPDATA%" })]
    [InlineData("temp", new[] { "%TEMP%" })]
    [InlineData("prog", new[] { "%ProgramData%", "%ProgramFiles%" })]
    public void Typing_after_the_percent_finds_variables_by_name(string text, string[] titles)
    {
        var (engine, _) = EnvEngine();
        Assert.Equal(titles, Rows(engine, text, SearchScope.Env).Select(r => r.Title).Order().ToArray());
    }

    [Fact]
    public void A_closing_percent_puts_that_variable_on_top_and_its_name_is_highlighted()
    {
        var (engine, _) = EnvEngine();
        var rows = Rows(engine, "appdata%", SearchScope.Env);
        Assert.Equal("%APPDATA%", rows[0].Title);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], rows[0].FixedTitleMatches!);
        Assert.Equal("session", rows[0].Badge);
    }

    [Fact]
    public void A_secret_is_masked_never_matched_by_value_and_its_copy_needs_a_second_enter()
    {
        var (engine, _) = EnvEngine();
        var row = Rows(engine, "registry", SearchScope.Env).Single();
        Assert.Equal(EnvSearchProvider.Masked, row.Subtitle);
        Assert.Empty(Rows(engine, "s3cr3t", SearchScope.Env));
        Assert.Empty(Rows(engine, @"REGISTRY_PAT%\x", SearchScope.Env));

        var actions = row.Actions(default!);
        var copy = actions[0];
        Assert.Equal("Copy value", copy.Title);
        Assert.True(copy.Flags.HasFlag(ActionFlags.Confirm));
        Assert.True(copy.Flags.HasFlag(ActionFlags.NoUsage));
        Assert.DoesNotContain(actions, a => (a.Detail ?? "").Contains(SecretValue) || a.Title.Contains(SecretValue)
            || (a.ConfirmTitle ?? "").Contains(SecretValue));
        // Every row of the scope: the value is nowhere.
        Assert.DoesNotContain(Rows(engine, "", SearchScope.Env), r => r.Title.Contains(SecretValue) || r.Subtitle.Contains(SecretValue));
    }

    [Fact]
    public void A_folder_value_opens_browses_and_offers_the_folder_actions_a_text_value_copies()
    {
        var (engine, existence) = EnvEngine(p => p == @"C:\Program Files" ? PathState.Folder : PathState.Missing);
        existence.Get(@"C:\Program Files");
        Assert.True(SpinWait.SpinUntil(() => existence.Get(@"C:\Program Files") is not null, Wait));

        var folder = Rows(engine, "programfiles", SearchScope.Env)[0];
        Assert.Equal(@"C:\Program Files · folder", folder.Subtitle);
        Assert.Equal(@"C:\Program Files", folder.BrowsePath);
        Assert.Equal(["Open", "Copy value", "Copy %ProgramFiles%", "Open shell here", "Open file location", "Edit environment variables"],
            folder.Actions(default!).Select(a => a.Title));

        var text = Rows(engine, "computername", SearchScope.Env)[0];
        Assert.Equal("HOME-PC", text.Subtitle);
        Assert.Null(text.BrowsePath);
        Assert.Equal(["Copy value", "Copy %COMPUTERNAME%", "Edit environment variables"], text.Actions(default!).Select(a => a.Title));
        // A list such as PATH isn't a path.
        Assert.False(EnvSearchProvider.IsPathValue(@"C:\Windows;C:\Users\me\bin"));
    }

    [Fact]
    public void The_scope_lists_everything_and_matches_values_and_folders()
    {
        var (engine, _) = EnvEngine(_ => PathState.Folder, folders: new ShellFolder("Startup", @"C:\Users\me\Start Menu\Programs\Startup"));
        Assert.Equal(12, Rows(engine, "", SearchScope.Env).Count);
        Assert.Contains(Rows(engine, "roaming", SearchScope.Env), r => r.Title == "%APPDATA%" && r.SubtitleMatchStart == 0);
        var startup = Rows(engine, "startup", SearchScope.Env).First();
        Assert.Equal(("Startup", "folder"), (startup.Title, startup.Badge));
    }

    [Fact]
    public void Variables_stay_out_of_All_unless_the_section_has_rows()
    {
        var (engine, _) = EnvEngine();
        Assert.Empty(Rows(engine, "appdata", SearchScope.All));

        var settings = TestData.Settings(_dir, """{ "search": { "sectionSizes": { "env": 2 } } }""");
        (engine, _) = EnvEngine(settings: settings);
        var all = engine.Search(Query.Parse("appdata"), TestData.Snapshot());
        Assert.Contains(all, r => r.IsHeader && r.Title == "Environment variables");
        Assert.Contains(all, r => r.Title == "%APPDATA%");
    }

    // ---- typed paths ----

    private static readonly PathChild[] DriveC =
    [
        new("Darwin", @"C:\Darwin", true, false),
        new("Program Files", @"C:\Program Files", true, false),
        new("Windows", @"C:\Windows", true, false),
        new("$Recycle.Bin", @"C:\$Recycle.Bin", true, true),
        new("winlog.txt", @"C:\winlog.txt", false, false),
    ];

    private (PathSearchProvider Provider, PathRows Rows, PathChildren Children) Paths(
        Func<string, IReadOnlyList<PathChild>> list, Func<string, PathState>? check = null, Func<string, bool>? network = null,
        Func<string?>? explorer = null)
    {
        var env = Table();
        network ??= _ => false;
        var children = new PathChildren(null, list, network);
        var rows = new PathRows(env, children, Existence(check ?? (_ => PathState.Missing)), null, explorer, network, Home);
        return (new PathSearchProvider(rows, env), rows, children);
    }

    private static IReadOnlyList<PathChild> Listing(string folder) => folder == @"C:\" ? DriveC : [];

    /// <summary>Searches until the background answers are in (the first search starts them).</summary>
    private static List<ResultItem> Settled(Func<List<ResultItem>> search)
    {
        List<ResultItem> rows = [];
        Assert.True(SpinWait.SpinUntil(() => (rows = search()).All(r => !r.Title.StartsWith("Looking", StringComparison.Ordinal)), Wait));
        // An existence answer may change the rows once more.
        Thread.Sleep(50);
        return search();
    }

    [Fact]
    public void A_typed_name_is_completed_from_its_folder_starting_names_first()
    {
        var (provider, _, _) = Paths(Listing);
        var engine = Engine(null, provider);

        var rows = Settled(() => Rows(engine, @"C:\Win", SearchScope.Files));
        Assert.Equal(["Windows", "winlog.txt", "Darwin"], rows.Select(r => r.Title));
        Assert.Equal(@"C:\Windows", rows[0].BrowsePath);
        Assert.Null(rows[1].BrowsePath);
        Assert.Equal([0, 1, 2], rows[0].FixedTitleMatches!);
        Assert.Equal([3, 4, 5], rows[2].FixedTitleMatches!);
    }

    [Fact]
    public void A_trailing_backslash_lists_the_folder_and_hidden_items_only_when_typed()
    {
        var (provider, _, _) = Paths(Listing, p => p == @"C:\" ? PathState.Folder : PathState.Missing);
        var engine = Engine(null, provider);

        var rows = Settled(() => Rows(engine, @"C:\", SearchScope.Files));
        Assert.Equal([@"C:\", "Darwin", "Program Files", "Windows", "winlog.txt"], rows.Select(r => r.Title));
        Assert.Contains(Settled(() => Rows(engine, @"C:\$r", SearchScope.Files)), r => r.Title == "$Recycle.Bin");
    }

    [Fact]
    public void An_existing_path_comes_first_in_All_and_a_missing_one_says_so()
    {
        var (provider, _, _) = Paths(Listing, p => p == @"C:\Windows" ? PathState.Folder : PathState.Missing);
        var engine = Engine(null, provider, new FakeProvider(ResultKind.App, TestData.Hit("Windows Terminal")));

        var all = Settled(() => engine.Search(Query.Parse(@"C:\Windows"), TestData.Snapshot()).ToList());
        Assert.Equal(["Top hit", "Windows"], all.Take(2).Select(r => r.Title));
        Assert.Equal(@"Folder · C:\Windows", all[1].Subtitle);

        var missing = Settled(() => Rows(engine, @"C:\Nothing\", SearchScope.Files));
        Assert.Equal("Not found", missing.Single().Title);
    }

    [Fact]
    public void Typed_paths_follow_their_switch_and_stay_out_of_the_percent_scope()
    {
        var (provider, _, _) = Paths(Listing);
        var off = TestData.Settings(_dir, """{ "search": { "providers": { "paths": false } } }""");
        Assert.Empty(Engine(off, provider).Search(Query.Parse(@"C:\Win"), TestData.Snapshot()));
        Assert.Empty(Rows(Engine(null, provider), @"C:\Win", SearchScope.Env));
        Assert.Empty(Rows(Engine(null, provider), "windows", SearchScope.Files));
    }

    [Fact]
    public void Completions_outrank_a_window_titled_like_the_path_and_hidden_items_need_their_start_typed()
    {
        PathChild[] profile = [new("Documents", @"C:\Users\me\Documents", true, false), new("My Documents", @"C:\Users\me\My Documents", true, true)];
        var (provider, _, _) = Paths(f => f == @"C:\Users\me" ? profile : DriveC);
        var engine = Engine(null, provider, new FakeProvider(ResultKind.Window, TestData.Hit(@"C:\windows\system32\cmd.exe", MatchQuality.Strong, 990)));

        var all = Settled(() => engine.Search(Query.Parse(@"C:\Win"), TestData.Snapshot()).ToList());
        Assert.Equal(["Top hit", "Windows"], all.Take(2).Select(r => r.Title));
        Assert.Equal(["Documents"], Settled(() => Rows(Engine(null, provider), @"~\Doc", SearchScope.Files)).Select(r => r.Title));
    }

    [Fact]
    public void A_network_folder_is_listed_off_the_callers_thread_and_completes_instead_of_browsing()
    {
        using var release = new ManualResetEventSlim();
        int caller = Environment.CurrentManagedThreadId, lister = 0;
        var (provider, _, _) = Paths(folder =>
        {
            lister = Environment.CurrentManagedThreadId;
            release.Wait(Wait);
            return [new PathChild("docs", @"\\srv\share\docs", true, false)];
        }, network: p => p.StartsWith(@"\\", StringComparison.Ordinal));
        var engine = Engine(null, provider);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("Looking…", Rows(engine, @"\\srv\share\d", SearchScope.Files).Single().Title);
        Assert.True(clock.Elapsed < Wait / 2); // the listing waits for the release; the search doesn't
        release.Set();

        var row = Settled(() => Rows(engine, @"\\srv\share\d", SearchScope.Files)).Single();
        Assert.NotEqual(caller, lister);
        Assert.Equal("docs", row.Title);
        Assert.Null(row.BrowsePath);
        Assert.Equal(@"\\srv\share\docs\", row.CompletePath);
    }

    [Fact]
    public void A_server_name_is_one_row_and_nothing_is_read()
    {
        bool read = false;
        var (provider, _, _) = Paths(_ => { read = true; return []; }, network: _ => true);
        var row = Rows(Engine(null, provider), @"\\srv", SearchScope.Files).Single();
        Assert.Equal(@"\\srv", row.Title);
        Assert.Equal(@"\\srv\", row.CompletePath);
        Assert.Equal("Open", row.Actions(default!)[0].Title);
        Thread.Sleep(50);
        Assert.False(read);
    }

    [Fact]
    public void Relative_paths_start_from_the_Explorer_folder_in_front_and_the_browse_filter_from_the_browsed_one()
    {
        var listed = new List<string>();
        var (provider, rows, _) = Paths(folder => { lock (listed) listed.Add(folder); return []; }, explorer: () => @"D:\proj");
        Rows(Engine(null, provider), @".\sr", SearchScope.Files);
        rows.BrowseRows(@"..\x", @"E:\work\sub");
        Assert.True(SpinWait.SpinUntil(() => { lock (listed) return listed.Count == 2; }, Wait));
        Assert.Equal([@"D:\proj", @"E:\work"], listed.Order());
        Assert.Null(rows.BrowseRows("notes", @"E:\work"));
    }

    [Fact]
    public void In_the_percent_scope_a_closing_percent_and_a_backslash_is_a_typed_path()
    {
        var listed = new List<string>();
        var env = Table();
        var existence = Existence(_ => PathState.Missing);
        var children = new PathChildren(null, folder => { lock (listed) listed.Add(folder); return [new PathChild("Code", folder + @"\Code", true, false)]; }, _ => false);
        var rows = new PathRows(env, children, existence, null, isNetwork: _ => false, home: Home);
        var engine = Engine(null, new EnvSearchProvider(env, rows, existence, _ => false));

        var found = Settled(() => Rows(engine, @"appdata%\Co", SearchScope.Env));
        Assert.Equal("Code", found.Single().Title);
        Assert.Equal([@"C:\Users\me\AppData\Roaming"], listed);
    }
}
