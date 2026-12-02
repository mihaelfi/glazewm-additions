using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace GlazeLauncher.Tests;

/// <summary>The GlazeIndex client against a fake service on a pipe of its own (never the real one).</summary>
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
