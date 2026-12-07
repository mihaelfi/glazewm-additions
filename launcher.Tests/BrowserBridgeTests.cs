using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;

namespace GlazeLauncher.Tests;

/// <summary>The browser extension's relay (BrowserBridge.cs): native messages to pipe lines and back, reconnecting to the
/// launcher, and the browser's limits.</summary>
public sealed class BrowserBridgeTests
{
    /// <summary>One end of an in-memory duplex stream.</summary>
    private sealed class End(PipeReader reader, PipeWriter writer) : Stream
    {
        private readonly Stream _in = reader.AsStream(), _out = writer.AsStream();
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _out.Flush();
        public override Task FlushAsync(CancellationToken cancel) => _out.FlushAsync(cancel);
        public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => _in.ReadAsync(buffer, cancel);
        public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default) => _out.WriteAsync(buffer, cancel);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { writer.Complete(); reader.Complete(); }
            base.Dispose(disposing);
        }
    }

    private static (Stream A, Stream B) Duplex()
    {
        var ab = new Pipe();
        var ba = new Pipe();
        return (new End(ba.Reader, ab.Writer), new End(ab.Reader, ba.Writer));
    }

    private static async Task WriteNative(Stream s, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await s.WriteAsync(header);
        await s.WriteAsync(body);
        await s.FlushAsync();
    }

    private static async Task<JsonElement> ReadNative(Stream s)
    {
        var json = await BrowserBridge.ReadNativeMessageAsync(s, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        return JsonDocument.Parse(json!).RootElement.Clone();
    }

    private static async Task<string> ReadLine(Stream s)
    {
        var line = await new BrowserBridge.LineReader(s, 1 << 20).ReadAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        return Encoding.UTF8.GetString(line!);
    }

    private static string Method(JsonElement m) => m.GetProperty("method").GetString()!;

    [Fact]
    public async Task Messages_cross_both_ways_after_the_extension_is_told_the_launcher_is_there()
    {
        var (browser, bridgeBrowser) = Duplex();
        var (launcher, bridgePipe) = Duplex();
        var relay = BrowserBridge.RelayAsync(bridgeBrowser, bridgeBrowser, _ => Task.FromResult(bridgePipe), 4242, CancellationToken.None);

        var connected = await ReadNative(browser);
        Assert.Equal(BrowserBridge.ConnectedMethod, Method(connected));
        Assert.Equal(4242, connected.GetProperty("params").GetProperty("browserPid").GetInt32());

        // A pretty-printed message still becomes one line.
        await WriteNative(browser, "{\"jsonrpc\":\"2.0\",\n \"method\":\"initialize\",\"params\":{\"text\":\"a\\nb\"}}");
        var line = await ReadLine(launcher);
        Assert.DoesNotContain('\n', line);
        Assert.Equal("a\nb", JsonDocument.Parse(line).RootElement.GetProperty("params").GetProperty("text").GetString());

        await launcher.WriteAsync(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}\r\n"));
        await launcher.FlushAsync();
        Assert.Equal(1, (await ReadNative(browser)).GetProperty("id").GetInt32());

        // The browser closing the port ends the relay.
        browser.Dispose();
        await relay.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_relay_waits_for_the_launcher_and_reconnects_after_it_goes()
    {
        var (browser, bridgeBrowser) = Duplex();
        var pipes = new Queue<(Stream Launcher, Stream Bridge)>([Duplex(), Duplex()]);
        int attempts = 0;
        var waits = new List<TimeSpan>();
        Task<Stream> Connect(CancellationToken _)
        {
            // The launcher isn't running for the first two attempts.
            if (++attempts <= 2) throw new TimeoutException();
            return Task.FromResult(pipes.Peek().Bridge);
        }
        Task NoDelay(TimeSpan wait, CancellationToken cancel) { waits.Add(wait); return Task.CompletedTask; }
        var relay = BrowserBridge.RelayAsync(bridgeBrowser, bridgeBrowser, Connect, null, CancellationToken.None, NoDelay);

        Assert.Equal(BrowserBridge.ConnectedMethod, Method(await ReadNative(browser)));
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], waits);

        // The launcher quits: the extension hears about it, and the next launcher gets a new connection.
        var first = pipes.Dequeue();
        first.Launcher.Dispose();
        Assert.Equal(BrowserBridge.DisconnectedMethod, Method(await ReadNative(browser)));
        Assert.Equal(BrowserBridge.ConnectedMethod, Method(await ReadNative(browser)));

        await WriteNative(browser, """{"jsonrpc":"2.0","method":"log","params":{}}""");
        Assert.Contains("\"log\"", await ReadLine(pipes.Peek().Launcher));
        browser.Dispose();
        await relay.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Lines_too_large_for_the_browser_are_dropped()
    {
        var (browser, bridgeBrowser) = Duplex();
        var (launcher, bridgePipe) = Duplex();
        var relay = BrowserBridge.RelayAsync(bridgeBrowser, bridgeBrowser, _ => Task.FromResult(bridgePipe), null, CancellationToken.None);
        await ReadNative(browser);

        var huge = "{\"x\":\"" + new string('a', BrowserBridge.MaxToBrowser) + "\"}\n";
        await launcher.WriteAsync(Encoding.UTF8.GetBytes(huge + "{\"id\":2}\n"));
        await launcher.FlushAsync();

        Assert.Equal(2, (await ReadNative(browser)).GetProperty("id").GetInt32());
        browser.Dispose();
        await relay.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(new[] { "chrome-extension://abcdefghijklmnopabcdefghijklmnop/", "--parent-window=0" }, true)]
    [InlineData(new[] { "--show" }, false)]
    [InlineData(new string[0], false)]
    public void The_browser_launch_is_recognised_by_its_origin_argument(string[] args, bool expected) =>
        Assert.Equal(expected, BrowserBridge.IsBrowserLaunch(args));
}
