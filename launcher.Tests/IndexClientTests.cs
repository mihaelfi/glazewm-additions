using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace GlazeLauncher.Tests;

/// <summary>The GlazeIndex client against a fake GlazeIndex on a pipe of its own (never the real one).</summary>
public class IndexClientTests
{
    private static string PipeName() => "GlazeLauncher.Tests." + Guid.NewGuid().ToString("N");

    /// <summary>Accepts one connection, reads the request line, then answers <paramref name="reply"/> (null: never).</summary>
    private static Task Serve(string name, string? reply, CancellationToken stop) => Task.Run(async () =>
    {
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await server.WaitForConnectionAsync(stop);
        using var reader = new StreamReader(server, leaveOpen: true);
        await reader.ReadLineAsync(stop);
        if (reply is null)
        {
            try { await Task.Delay(Timeout.Infinite, stop); } catch (OperationCanceledException) { }
            return;
        }
        await server.WriteAsync(Encoding.UTF8.GetBytes(reply), stop);
        server.Disconnect();
    });

    [Theory]
    [InlineData("*base tfs", "search\t14\tbase tfs", MatchQuality.AnyOrder)]    // the loose * is the launcher's; one more row with it
    [InlineData("*.zip base", "search\t12\t*.zip base", MatchQuality.Substring)]   // the extension filter goes as typed
    [InlineData("tfs base", "search\t12\ttfs base", MatchQuality.Substring)]
    [InlineData("base tfs", "search\t12\tbase tfs", MatchQuality.AnyOrder)]     // GlazeIndex found them in another order
    public async Task File_search_sends_the_text_without_the_loose_star(string typed, string expected, object tier)
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        var line = new TaskCompletionSource<string>();
        var server = Task.Run(async () =>
        {
            await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync(stop.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            line.SetResult(await reader.ReadLineAsync(stop.Token) ?? "");
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(
                """{"query":"x","ready":true,"results":[{"path":"C:\\tfs notes base.txt","name":"tfs notes base.txt","folder":false,"size":1,"modified":1,"highlight":[0,3]}]}"""),
                stop.Token);
            pipe.Disconnect();
        });
        using var dir = new TempDir();
        var settings = TestData.Settings(dir, """{ "search": { "sectionSizes": { "files": 11 } } }""");
        var provider = new FileSearchProvider(new IndexClient(name), TestData.Shell(), settings);
        using var changed = new ManualResetEventSlim();
        provider.Changed += changed.Set;
        var query = Query.Parse(typed);
        var context = new SearchContext(query, TestData.Snapshot(), new Dictionary<string, double>(), AliasBook.NoHits);

        Assert.Empty(provider.Search(context));
        Assert.Equal(expected, await line.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(changed.Wait(TimeSpan.FromSeconds(5)));
        var hit = Assert.Single(provider.Search(context));
        Assert.Equal((MatchQuality)tier, hit.Match.Quality);
        var item = hit.Item;
        if (typed == "tfs base") Assert.Equal([0, 1, 2, 10, 11, 12, 13], item.FixedTitleMatches!);   // each word, not only GlazeIndex's one
        await server;
    }

    [Fact]
    public async Task Words_found_in_a_folder_above_are_marked_in_the_subtitle()
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        var server = Serve(name, """{"query":"x","ready":true,"results":[{"path":"C:\\Work\\Contoso.Base\\Activator\\Start-Activator.bat","name":"Start-Activator.bat","folder":false,"size":814,"modified":1,"highlight":[6,4]}]}""", stop.Token);
        using var dir = new TempDir();
        var provider = new FileSearchProvider(new IndexClient(name), TestData.Shell(), TestData.Settings(dir));
        using var changed = new ManualResetEventSlim();
        provider.Changed += changed.Set;
        var context = new SearchContext(Query.Parse("base acti .bat"), TestData.Snapshot(), new Dictionary<string, double>(), AliasBook.NoHits);

        Assert.Empty(provider.Search(context));
        Assert.True(changed.Wait(TimeSpan.FromSeconds(5)));
        var item = Assert.Single(provider.Search(context)).Item;
        item.Highlight(context.Terms);

        Assert.Equal("Acti.bat", Marked(item.TitleText));
        Assert.Equal("Base", Marked(item.SubtitleText));
        Assert.Equal(@"File · 814 B · C:\Work\Contoso.Base\Activator", item.SubtitleText.Text);
        await server;
    }

    private static string Marked(HighlightedText text) =>
        text.Positions is null ? "" : string.Concat(text.Positions.Select(p => text.Text[p + text.Offset]));

    [Theory]
    [InlineData("base acti .bat", "Start-Activator.bat", @"C:\Work\Contoso.Base\Activator", "Base")]
    [InlineData("tools base", "base-tools.txt", @"C:\Tools\Base", "")]                          // matched in the name
    [InlineData("base fix", "fix.txt", @"C:\wt\Contoso.Base\100-base-fix", "Basebase")]          // every folder holding it
    [InlineData("*.bat ext:bat in:C:\\Work sort:size file: base x", "x.bat", @"C:\Work\Base", "Base")] // filters aren't words
    [InlineData("*base x", "x.txt", @"C:\Base", "Base")]                                         // the loose * isn't part of it
    [InlineData("c x", "x.txt", @"C:\Cab", "C")]                                                  // never the drive
    [InlineData(@"tools\setup", "setup.exe", @"C:\Projects\tools", "tools")]                    // a path fragment
    [InlineData(@"jects\tools\setup", "setup.exe", @"C:\Projects\tools", @"jects\tools")]
    [InlineData(@"\projects\tools\setup", "setup.exe", @"C:\Projects\tools", @"Projects\tools")]
    [InlineData(@"\jects\tools\setup", "setup.exe", @"C:\Projects\tools", "")]                  // anchored to a whole name
    [InlineData(@"other\setup", "setup.exe", @"C:\Projects\tools", "")]
    [InlineData("", "x.txt", @"C:\Base", "")]
    public void Folder_matches_follow_how_GlazeIndex_matched(string query, string fileName, string folders, string marked)
    {
        var text = "File · " + folders;
        var positions = FileSearchProvider.FolderMatches(query, fileName, text, "File · ".Length);
        Assert.Equal(marked, Marked(new HighlightedText(text, positions, "File · ".Length)));
    }

    [Fact]
    public async Task A_service_that_never_answers_gives_up_after_the_request_timeout()
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        var server = Serve(name, null, stop.Token);
        var client = new IndexClient(name) { RequestTimeout = TimeSpan.FromMilliseconds(300) };

        var clock = Stopwatch.StartNew();
        var reply = await client.SearchAsync("report", 12).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(reply);
        Assert.InRange(clock.ElapsedMilliseconds, 250, 3000);
        stop.Cancel();
        await server;
    }

    [Fact]
    public async Task An_unexpected_reply_is_null_not_an_exception()
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        // A highlight with one number instead of two.
        var server = Serve(name, """{"query":"a","ready":true,"results":[{"path":"C:\\a","name":"a","folder":false,"size":1,"modified":1,"highlight":[1]}]}""", stop.Token);
        var client = new IndexClient(name);

        Assert.Null(await client.SearchAsync("a", 12).WaitAsync(TimeSpan.FromSeconds(5)));
        await server;
    }

    [Fact]
    public async Task A_normal_reply_is_read()
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        var server = Serve(name, """{"query":"a","ready":true,"results":[{"path":"C:\\a.txt","name":"a.txt","folder":false,"size":1,"modified":1,"highlight":[0,1]}]}""", stop.Token);
        var client = new IndexClient(name);

        var reply = await client.SearchAsync("a", 12).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(@"C:\a.txt", Assert.Single(reply!.Hits).Path);
        await server;
    }

    // ---- the file provider's cache (roadmap R2) ----

    /// <summary>A fake GlazeIndex answering every connection from <paramref name="answer"/> (by the request's text);
    /// <paramref name="asked"/> collects the texts.</summary>
    private static Task ServeMany(string name, Func<string, string> answer, List<string> asked, CancellationToken stop) => Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try { await server.WaitForConnectionAsync(stop); }
            catch (OperationCanceledException) { return; }
            using var reader = new StreamReader(server, leaveOpen: true);
            var line = await reader.ReadLineAsync(stop) ?? "";
            var text = line.Split('\t')[^1];
            lock (asked) asked.Add(text);
            await server.WriteAsync(Encoding.UTF8.GetBytes(answer(text)), stop);
            server.Disconnect();
        }
    });

    private static string Reply(bool ready, params string[] paths) =>
        $$"""{"query":"x","ready":{{(ready ? "true" : "false")}},"results":[{{string.Join(",", paths.Select(p =>
            $$"""{"path":"{{p.Replace("\\", "\\\\")}}","name":"{{Path.GetFileName(p)}}","folder":false,"size":1,"modified":1,"highlight":[0,1]}"""))}}]}""";

    private static SearchContext Context(string text, SearchScope scope = SearchScope.All) =>
        new(Query.Parse(text), TestData.Snapshot(), new Dictionary<string, double>(), AliasBook.NoHits, scope);

    /// <summary>The file rows' paths (not the "isn't running" row).</summary>
    private static List<string> Paths(FileSearchProvider provider, string text, SearchScope scope = SearchScope.All) =>
        provider.Search(Context(text, scope)).Where(r => r.Item.Id.StartsWith("path:", StringComparison.Ordinal))
            .Select(r => r.Item.Id["path:".Length..]).ToList();

    [Fact]
    public async Task An_empty_answer_replaces_a_path_only_interim_hit_and_tells_the_window()
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        var asked = new List<string>();
        var server = ServeMany(name, text => text == "rep" ? Reply(true, @"C:\report\rep.txt") : Reply(true), asked, stop.Token);
        var provider = new FileSearchProvider(new IndexClient(name), TestData.Shell());
        using var changed = new SemaphoreSlim(0);
        provider.Changed += () => changed.Release();

        Assert.Empty(Paths(provider, "rep"));
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([@"C:\report\rep.txt"], Paths(provider, "rep"));

        // GlazeIndex needs a word in the name: "report" only in the folder isn't a hit, so it isn't shown meanwhile either.
        Assert.Empty(Paths(provider, "report"));
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(5)), "a ready answer with no hits must re-render");
        Assert.Empty(Paths(provider, "report"));
        stop.Cancel();
        await server;
    }

    [Fact]
    public async Task Typing_the_same_text_again_after_going_short_asks_again()
    {
        var name = PipeName();
        using var stop = new CancellationTokenSource();
        var asked = new List<string>();
        var answer = Reply(true, @"C:\docs\notes.txt");
        var server = ServeMany(name, _ => answer, asked, stop.Token);
        var provider = new FileSearchProvider(new IndexClient(name), TestData.Shell());
        using var changed = new SemaphoreSlim(0);
        provider.Changed += () => changed.Release();

        Paths(provider, "notes");
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(Paths(provider, "notes"));

        // The file is deleted; the user backspaces to "no" and types "notes" again.
        answer = Reply(true);
        Assert.Empty(Paths(provider, "no"));
        Paths(provider, "notes");
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(5)), "the same text must be asked again");
        Assert.Empty(Paths(provider, "notes"));
        lock (asked) Assert.Equal(["notes", "notes"], asked);
        stop.Cancel();
        await server;
    }

    /// <summary>A file provider with a fake GlazeIndex, clock and timer: <c>Asked</c> counts requests.</summary>
    private sealed class FakeIndex
    {
        public readonly List<(string Text, int Limit)> Asked = [];
        public Func<string, IndexReply?> Answer = _ => new IndexReply("", [], true);
        public DateTime Now = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        public DateTime RetryAfter = DateTime.MinValue;
        public readonly List<(TimeSpan Delay, Action Run)> Timers = [];
        public readonly FileSearchProvider Provider;
        public int Changes;

        public FakeIndex(SettingsStore? settings = null)
        {
            Provider = new FileSearchProvider(new IndexClient("GlazeLauncher.Tests.unused"), TestData.Shell(), settings)
            {
                Searcher = (text, limit) =>
                {
                    lock (Asked) Asked.Add((text, limit));
                    return Task.FromResult(Answer(text));
                },
                Clock = () => Now,
                RetryAfter = () => RetryAfter,
                Later = (delay, run) => { lock (Timers) Timers.Add((delay, run)); },
            };
            Provider.Changed += () => Interlocked.Increment(ref Changes);
        }

        /// <summary>Searches, then waits for the request it sent (if any) to be answered.</summary>
        public List<string> Search(string text, SearchScope scope = SearchScope.All)
        {
            Paths(Provider, text, scope);
            Assert.True(SpinWait.SpinUntil(() => !Provider.Busy, TimeSpan.FromSeconds(5)));
            return Paths(Provider, text, scope);
        }

        public static IndexHit Hit(string path) => new(path, Path.GetFileName(path), false, 1, 1, 0, (0, 1));
    }

    [Fact]
    public void A_ready_answer_is_drawn_again_without_asking()
    {
        var index = new FakeIndex { Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt")], true) };

        Assert.Single(index.Search("report"));
        for (int i = 0; i < 5; i++) Paths(index.Provider, "report");

        Assert.Single(index.Asked);
        Assert.Null(index.Provider.StatusFor("report"));
    }

    [Fact]
    public void A_new_launcher_open_asks_again_and_a_redraw_doesnt()
    {
        var index = new FakeIndex { Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt")], true) };
        index.Search("report");

        index.Answer = _ => new IndexReply("", [], true); // deleted since
        index.Provider.RefreshAsync(TestData.Snapshot());
        Assert.Empty(index.Search("report"));
        Paths(index.Provider, "report");

        Assert.Equal(2, index.Asked.Count);
    }

    [Fact]
    public void File_search_starts_at_the_letters_the_settings_ask_for()
    {
        using var dir = new TempDir();
        var index = new FakeIndex(TestData.Settings(dir, """{ "search": { "fileMinLetters": 2 } }"""));
        index.Search("ab");
        Assert.Equal("ab", Assert.Single(index.Asked).Text);
        index = new FakeIndex();
        index.Search("ab");
        Assert.Empty(index.Asked);   // 3 by default
    }

    [Fact]
    public void While_GlazeIndex_is_down_it_is_asked_again_only_after_its_back_off()
    {
        var index = new FakeIndex { Answer = _ => null, RetryAfter = new DateTime(2026, 12, 12, 10, 0, 15, DateTimeKind.Utc) };

        // No file rows; one row says file search isn't running, and Enter on it starts GlazeIndex.
        Assert.Empty(index.Search("report"));
        var status = Assert.Single(index.Provider.Search(Context("report"))).Item;
        Assert.Equal(("files:status", "File search isn't running"), (status.Id, status.Title));
        Assert.Equal("files.start", Assert.Single(status.Actions(new ActionContext(TestData.Snapshot(), null))).Id);
        Assert.Equal("File index not reachable; retrying shortly", index.Provider.StatusFor("report"));
        Paths(index.Provider, "report"); // a redraw before the back-off ends: no request
        Assert.Single(index.Asked);
        // One look later, when the back-off ends (not a loop).
        var timer = Assert.Single(index.Timers);
        Assert.Equal(TimeSpan.FromSeconds(15), timer.Delay);

        index.Now = index.RetryAfter;
        index.Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt")], true);
        int before = index.Changes;
        timer.Run();
        Assert.Equal(before + 1, index.Changes); // the window draws again, which asks
        Assert.Single(index.Search("report"));
        Assert.Equal(2, index.Asked.Count);
        Assert.Null(index.Provider.StatusFor("report"));
        Assert.Single(index.Timers);
    }

    [Fact]
    public void A_partial_answer_while_indexing_shows_and_is_asked_again_a_second_later()
    {
        var index = new FakeIndex { Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt")], false) };

        Assert.Single(index.Search("report"));
        Assert.Equal("Indexing… file results may be incomplete", index.Provider.StatusFor("report"));
        Assert.Equal("Indexing… file results may be incomplete", index.Provider.StatusFor("Report"));
        index.Now = index.Now.AddMilliseconds(999);
        Paths(index.Provider, "report");
        Assert.Single(index.Asked);

        index.Now = index.Now.AddMilliseconds(1);
        index.Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt"), FakeIndex.Hit(@"C:\b\report.md")], true);
        Paths(index.Provider, "report");
        Assert.True(SpinWait.SpinUntil(() => !index.Provider.Busy, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, Paths(index.Provider, "report").Count);
        Assert.Null(index.Provider.StatusFor("report"));
    }

    [Fact]
    public void A_failing_request_doesnt_stop_file_search()
    {
        var index = new FakeIndex { Answer = _ => throw new InvalidOperationException("boom") };
        Assert.Empty(index.Search("report"));
        Assert.Equal("files:status", Assert.Single(index.Provider.Search(Context("report"))).Item.Id);

        index.Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\notes.txt")], true);
        Assert.Single(index.Search("notes"));
    }

    [Fact]
    public void Filters_get_no_interim_rows_and_Files_asks_for_more()
    {
        var index = new FakeIndex { Answer = _ => new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt")], true) };
        index.Search("report");
        index.Answer = _ => new IndexReply("", [], true);

        // "report *.zip": the previous hits weren't checked against the filter, so none is shown meanwhile.
        Assert.Empty(Paths(index.Provider, "report *.zip"));
        Assert.True(SpinWait.SpinUntil(() => !index.Provider.Busy, TimeSpan.FromSeconds(5)));

        index.Search("report", SearchScope.Files);
        Assert.Equal([12, 12, 60], index.Asked.Select(a => a.Limit));
    }

    [Fact]
    public async Task An_answer_for_an_earlier_text_doesnt_replace_the_latest()
    {
        var slow = new TaskCompletionSource<IndexReply?>();
        var provider = new FileSearchProvider(new IndexClient("GlazeLauncher.Tests.unused"), TestData.Shell())
        {
            Searcher = (text, _) => text == "repo" ? slow.Task
                : Task.FromResult<IndexReply?>(new IndexReply("", [FakeIndex.Hit(@"C:\a\report.txt")], true)),
        };
        using var changed = new SemaphoreSlim(0);
        provider.Changed += () => changed.Release();

        Paths(provider, "repo");
        Paths(provider, "report");   // typed on while "repo" is on its way
        slow.SetResult(new IndexReply("", [FakeIndex.Hit(@"C:\a\repository.txt")], true));
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(SpinWait.SpinUntil(() => !provider.Busy, TimeSpan.FromSeconds(5)));

        Assert.Equal([@"C:\a\report.txt"], Paths(provider, "report"));
    }

    // ---- GlazeIndex's sort kept (roadmap R3) ----

    [Theory]
    [InlineData("report", "score")]
    [InlineData("*.zip", "size")]                  // filters only: the biggest first
    [InlineData("ext:zip,rar folder:", "size")]
    [InlineData("*.zip sort:size", "size")]
    [InlineData("*.zip sort:modified", "modified")]
    [InlineData("report sort:date", "modified")]
    [InlineData("report sort:size sort:modified", "modified")] // the last one wins, as in GlazeIndex
    [InlineData("*.zip sort:name", "size")]        // unknown: relevance, and without words that's size
    [InlineData("report sort:name", "score")]
    [InlineData("in:\"D:\\My Mods\" sort:size", "size")]
    [InlineData("docs\\notes", "score")]           // a pasted relative path is a name search
    public void The_sort_rule_matches_GlazeIndex(string text, string sort) => Assert.Equal(sort, FileQuery.EffectiveSort(text));

    [Fact]
    public void A_newer_GlazeIndex_says_how_it_sorted_and_an_older_one_is_worked_out()
    {
        Assert.Equal("modified", new IndexReply("", [], true, "modified").SortFor("report"));
        Assert.Equal("size", new IndexReply("", [], true).SortFor("*.zip"));
        Assert.Equal("score", new IndexReply("", [], true, "sideways").SortFor("report"));
    }

    private static IndexHit Sized(string path, long size, long modified, int score = 0) =>
        new(path, Path.GetFileName(path), false, size, modified, score, (0, 1));

    /// <summary>Z.zip (bigger, newer) then A.zip, both with relevance 0, in GlazeIndex's order; A.zip used a lot.</summary>
    private static (SearchEngine Engine, FakeIndex Index) SortedFiles(TempDir dir, string? effectiveSort, params IndexHit[] hits)
    {
        var index = new FakeIndex { Answer = _ => new IndexReply("", hits, true, effectiveSort) };
        var usage = TestData.Usage(dir);
        for (int i = 0; i < 20; i++) usage.Record(@"path:C:\x\A.zip", "11");
        return (new SearchEngine([index.Provider], usage, TestData.Aliases(TestData.Settings(dir))), index);
    }

    private static List<string> FileTitles(SearchEngine engine, FakeIndex index, string text, SearchScope scope)
    {
        engine.Search(Query.Parse(text), TestData.Snapshot(), scope);
        Assert.True(SpinWait.SpinUntil(() => !index.Provider.Busy, TimeSpan.FromSeconds(5)));
        return engine.Search(Query.Parse(text), TestData.Snapshot(), scope)
            .Where(r => !r.IsHeader && r.ScopeLink is null).Select(r => r.Title).ToList();
    }

    [Theory]
    [InlineData("*.zip", null)]
    [InlineData("*.zip sort:size", null)]
    [InlineData("*.zip sort:modified", null)]
    [InlineData("*.zip", "size")]
    [InlineData("*.zip sort:modified", "modified")]
    public void Files_sorted_by_size_or_date_keep_GlazeIndexs_order(string text, string? effectiveSort)
    {
        using var dir = new TempDir();
        var hits = new[] { Sized(@"C:\x\Z.zip", 9000, 2_000_000), Sized(@"C:\x\A.zip", 10, 1_000_000) };
        foreach (var scope in new[] { SearchScope.Files, SearchScope.All })
        {
            var (engine, index) = SortedFiles(dir, effectiveSort, hits);
            Assert.Equal(["Z.zip", "A.zip"], FileTitles(engine, index, text, scope));
        }
    }

    [Fact]
    public void A_name_search_still_ranks_by_use()
    {
        using var dir = new TempDir();
        var (engine, index) = SortedFiles(dir, "score", Sized(@"C:\x\Z.zip", 9000, 2), Sized(@"C:\x\A.zip", 10, 1));

        Assert.Equal(["A.zip", "Z.zip"], FileTitles(engine, index, "zip", SearchScope.Files));
    }

    [Fact]
    public void In_All_a_sorted_section_shows_the_first_rows_in_order_and_the_top_hit_is_the_first()
    {
        using var dir = new TempDir();
        var hits = Enumerable.Range(0, 8).Select(i => Sized($@"C:\x\f{i}.zip", 1000 - i, 1, score: i * 100)).ToArray();
        var (engine, index) = SortedFiles(dir, "size", hits);

        var titles = FileTitles(engine, index, "*.zip sort:size", SearchScope.All);

        Assert.Equal(hits.Select(h => h.Name).Take(titles.Count), titles);
        Assert.True(titles.Count < hits.Length);
        Assert.Equal(hits.Select(h => h.Name), FileTitles(engine, index, "*.zip sort:size", SearchScope.Files));
    }

    [Fact]
    public void A_date_sort_shows_the_date_and_the_Files_footer_says_how_it_is_sorted()
    {
        using var dir = new TempDir();
        var modified = new DateTimeOffset(2026, 12, 1, 14, 3, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var (engine, index) = SortedFiles(dir, "modified", Sized(@"C:\x\Z.zip", 2048, modified));

        FileTitles(engine, index, "*.zip sort:modified", SearchScope.Files);
        var row = engine.Search(Query.Parse("*.zip sort:modified"), TestData.Snapshot(), SearchScope.Files).Single();

        var local = DateTimeOffset.FromUnixTimeMilliseconds(modified).LocalDateTime;
        Assert.Equal($@"File · modified {local:yyyy-MM-dd HH:mm} · 2 KB · C:\x", row.Subtitle);
        Assert.Equal("Sorted by date modified", index.Provider.StatusFor("*.zip sort:modified"));
        index.Answer = _ => new IndexReply("", [], true, "score");
        FileTitles(engine, index, "report", SearchScope.Files);
        Assert.Null(index.Provider.StatusFor("report"));
    }
}
