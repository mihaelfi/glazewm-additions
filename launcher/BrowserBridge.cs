using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace GlazeLauncher;

/// <summary>
/// The browser extension's native messaging host (docs/plugins.md, "Browser extension"): Chrome and Edge start
/// <c>GlazeLauncher.exe chrome-extension://&lt;id&gt;/ --parent-window=0</c> for the extension, and this process only relays
/// between the browser (stdin/stdout, each message a 4-byte little-endian length and UTF-8 JSON) and the launcher's plugin
/// pipe (one JSON message per line). The extension itself is the plugin. The relay lives as long as the browser keeps the
/// port open, and connects to the pipe (again) whenever it can: <c>$/bridge/connected</c> tells the extension to send
/// <c>initialize</c>, <c>$/bridge/disconnected</c> that the launcher went away. No window, no mutex, no settings.
/// </summary>
internal static class BrowserBridge
{
    public const string ConnectedMethod = "$/bridge/connected", DisconnectedMethod = "$/bridge/disconnected";
    /// <summary>Chrome refuses a message to the extension larger than 1 MB.</summary>
    public const int MaxToBrowser = 1024 * 1024;
    /// <summary>The largest message accepted from the extension (the plugin pipe's own limit).</summary>
    public const int MaxFromBrowser = PluginParser.MaxMessageBytes;
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1), LastRetry = TimeSpan.FromSeconds(30);

    /// <summary>The browser starts its native host with the extension's origin as the first argument.</summary>
    public static bool IsBrowserLaunch(IReadOnlyList<string> args) =>
        args.Count >= 1 && args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs the relay on this process's stdin and stdout until the browser closes the port. Returns the exit code.</summary>
    public static int Run(IReadOnlyList<string> args)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            int? browser = BrowserProcessId();
            string? exe = null;
            if (browser is { } pid)
                try { using var process = Process.GetProcessById(pid); exe = process.MainModule?.FileName; }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            // Off the UI thread: awaits here must not post back to WPF's dispatcher, which this mode never runs.
            Task.Run(() => RelayAsync(input, output, ConnectPipeAsync, browser, CancellationToken.None, browserExe: exe)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"GlazeLauncher browser bridge: {e.GetType().Name}: {e.Message}");
            return 1;
        }
    }

    private static async Task<Stream> ConnectPipeAsync(CancellationToken cancel)
    {
        var pipe = new NamedPipeClientStream(".", PluginHost.DefaultPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(1000, cancel);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The relay: messages from the browser go to the pipe while connected (and are dropped otherwise; the extension waits
    /// for <c>$/bridge/connected</c>), lines from the pipe go to the browser. Returns when the browser's side ends.
    /// </summary>
    /// <param name="connect">Opens the plugin pipe; throws while the launcher isn't there (retried with back-off).</param>
    /// <param name="browserPid">Sent with <c>$/bridge/connected</c> so the extension can name its browser's process.</param>
    /// <param name="browserExe">The browser's exe, sent along for the plugin's icon.</param>
    public static async Task RelayAsync(Stream fromBrowser, Stream toBrowser, Func<CancellationToken, Task<Stream>> connect, int? browserPid,
        CancellationToken cancel, Func<TimeSpan, CancellationToken, Task>? delay = null, string? browserExe = null)
    {
        delay ??= Task.Delay;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var writeGate = new SemaphoreSlim(1, 1);
        Stream? pipe = null;
        var pipeGate = new SemaphoreSlim(1, 1);

        async Task ToBrowserAsync(byte[] json)
        {
            if (json.Length > MaxToBrowser)
            {
                Console.Error.WriteLine($"GlazeLauncher browser bridge: a {json.Length}-byte message is too large for the browser; dropped");
                return;
            }
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, json.Length);
            await writeGate.WaitAsync(stop.Token);
            try
            {
                await toBrowser.WriteAsync(header, stop.Token);
                await toBrowser.WriteAsync(json, stop.Token);
                await toBrowser.FlushAsync(stop.Token);
            }
            finally { writeGate.Release(); }
        }

        Task Control(string method, JsonObject? parameters = null)
        {
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (parameters is not null) message["params"] = parameters;
            return ToBrowserAsync(Encoding.UTF8.GetBytes(message.ToJsonString()));
        }

        // Browser → pipe. Ends the relay when the browser closes the port (end of stdin).
        var fromBrowserLoop = Task.Run(async () =>
        {
            try
            {
                while (await ReadNativeMessageAsync(fromBrowser, stop.Token) is { } json)
                {
                    await pipeGate.WaitAsync(stop.Token);
                    try
                    {
                        if (pipe is null) continue;
                        try
                        {
                            await pipe.WriteAsync(ToLine(json), stop.Token);
                            await pipe.FlushAsync(stop.Token);
                        }
                        catch (IOException) { }
                    }
                    finally { pipeGate.Release(); }
                }
            }
            finally { stop.Cancel(); }
        }, CancellationToken.None);

        // Pipe ↔ browser: connect, relay lines until the launcher goes, then try again.
        var retry = FirstRetry;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Stream connected;
                try { connected = await connect(stop.Token); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception)
                {
                    try { await delay(retry, stop.Token); } catch (OperationCanceledException) { break; }
                    retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, LastRetry.Ticks));
                    continue;
                }
                retry = FirstRetry;
                await pipeGate.WaitAsync(stop.Token);
                pipe = connected;
                pipeGate.Release();
                try
                {
                    var info = new JsonObject();
                    if (browserPid is { } pid) info["browserPid"] = pid;
                    if (browserExe is not null) info["browserExe"] = browserExe;
                    await Control(ConnectedMethod, info);
                    var lines = new LineReader(connected, MaxFromBrowser);
                    while (await lines.ReadAsync(stop.Token) is { } line)
                        if (line.Length > 0) await ToBrowserAsync(line);
                }
                catch (IOException) { }
                finally
                {
                    await pipeGate.WaitAsync(CancellationToken.None);
                    pipe = null;
                    pipeGate.Release();
                    await connected.DisposeAsync();
                }
                if (stop.IsCancellationRequested) break;
                await Control(DisconnectedMethod);
                try { await delay(FirstRetry, stop.Token); } catch (OperationCanceledException) { break; }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await fromBrowserLoop;
    }

    /// <summary>One native message, or null at the end of the stream. Throws <see cref="InvalidDataException"/> for a length
    /// above <see cref="MaxFromBrowser"/>.</summary>
    internal static async Task<byte[]?> ReadNativeMessageAsync(Stream stream, CancellationToken cancel)
    {
        var header = new byte[4];
        if (!await ReadExactlyAsync(stream, header, cancel)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxFromBrowser) throw new InvalidDataException($"a native message of {length} bytes");
        var body = new byte[length];
        if (!await ReadExactlyAsync(stream, body, cancel)) return null;
        return body;
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), cancel);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    /// <summary>A JSON message as one pipe line. Raw line breaks can only be whitespace between JSON tokens (inside strings
    /// they are escaped), so they become spaces.</summary>
    internal static byte[] ToLine(byte[] json)
    {
        var line = new byte[json.Length + 1];
        for (int i = 0; i < json.Length; i++) line[i] = json[i] is (byte)'\n' or (byte)'\r' ? (byte)' ' : json[i];
        line[^1] = (byte)'\n';
        return line;
    }

    /// <summary>Reads newline-delimited messages (LF or CRLF); a line longer than the limit is skipped.</summary>
    internal sealed class LineReader(Stream stream, int maxLine)
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _start, _end;
        private readonly MemoryStream _line = new();
        private bool _skipping;

        public async Task<byte[]?> ReadAsync(CancellationToken cancel)
        {
            while (true)
            {
                int newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                if (newline >= 0)
                {
                    if (!_skipping) _line.Write(_buffer, _start, newline - _start);
                    _start = newline + 1;
                    bool skipped = _skipping;
                    _skipping = false;
                    var bytes = _line.ToArray();
                    _line.SetLength(0);
                    if (skipped) continue;
                    if (bytes.Length > 0 && bytes[^1] == (byte)'\r') bytes = bytes[..^1];
                    return bytes;
                }
                if (!_skipping) _line.Write(_buffer, _start, _end - _start);
                if (_line.Length > maxLine) { _skipping = true; _line.SetLength(0); }
                _start = _end = 0;
                int n = await stream.ReadAsync(_buffer, cancel);
                if (n == 0) return null;
                _end = n;
            }
        }
    }

    // ---- the browser's process ----

    /// <summary>The browser that started this relay: the parent process, or its parent when the browser went through
    /// <c>cmd.exe</c> (Chrome and Edge start native hosts that way on Windows).</summary>
    private static int? BrowserProcessId()
    {
        int? parent = ParentOf(Environment.ProcessId);
        if (parent is not { } p) return null;
        try
        {
            using var process = Process.GetProcessById(p);
            if (process.ProcessName.Equals("cmd", StringComparison.OrdinalIgnoreCase)) return ParentOf(p);
        }
        catch (ArgumentException) { return null; }
        return p;
    }

    private static int? ParentOf(int pid)
    {
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == new IntPtr(-1)) return null;
        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            for (bool ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
                if (entry.th32ProcessID == pid) return entry.th32ParentProcessID == 0 ? null : (int)entry.th32ParentProcessID;
            return null;
        }
        finally { CloseHandle(snapshot); }
    }

    private const uint TH32CS_SNAPPROCESS = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
