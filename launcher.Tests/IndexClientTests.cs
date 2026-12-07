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
        var provider = new FileSearchProvider(new IndexClient(name), new ShellIndex(new StaWorker("test")), settings);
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
}
