using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlazeLauncher;

/// <summary>An error reply to a request (JSON-RPC <c>error</c>), or one the launcher sends back.</summary>
internal sealed class PluginRpcException(int code, string message, JsonNode? data = null) : Exception(message)
{
    public int Code => code;
    public JsonNode? ErrorData => data;

    public const int ParseError = -32700, InvalidRequest = -32600, MethodNotFound = -32601, InvalidParams = -32602,
        InternalError = -32603, Cancelled = -32800, ActionFailed = -32001, ItemGone = -32002, UnsupportedVersion = -32003,
        NotNow = -32004;
}

/// <summary>
/// JSON-RPC 2.0 over a byte stream, one compact JSON message per line (docs/plugins.md, Transport): a named-pipe
/// connection or a process's stdin and stdout. Reads on its own task and hands requests and notifications to
/// <see cref="Received"/> one at a time, in order. Closes itself on a line over the size limit, on too many lines that
/// aren't JSON-RPC, or when a write doesn't get through within <see cref="WriteTimeout"/> (a plugin that stopped reading).
/// </summary>
internal sealed class PluginConnection : IAsyncDisposable
{
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private const int BadLinesPerMinute = 10;

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly int _maxBytes;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Queue<DateTime> _badLines = new();
    private long _nextId;
    private int _closed;

    public PluginConnection(Stream input, Stream output, string name, int maxMessageBytes = PluginParser.MaxMessageBytes)
    {
        _input = input;
        _output = output;
        Name = name;
        _maxBytes = maxMessageBytes;
    }

    /// <summary>For the log: "pipe 3" or "stdio projects".</summary>
    public string Name { get; set; }

    /// <summary>A request (<c>id</c> set) or notification (<c>id</c> null) from the other side. Called on the reader task;
    /// the next message waits until the returned task completes, so handlers keep the order of messages.</summary>
    public Func<string, JsonElement?, JsonElement, Task>? Received { get; set; }

    /// <summary>Raised once when the connection ends, with the reason (null for an ordinary end of stream).</summary>
    public event Action<string?>? Closed;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;
    public string? CloseReason { get; private set; }

    public void Start() => Background.Run("plugin connection", ReadLoop);

    private async Task ReadLoop()
    {
        var buffer = new byte[64 * 1024];
        var line = new MemoryStream();
        string? reason = null;
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                int read = await _input.ReadAsync(buffer, _closing.Token);
                if (read == 0) break;
                int start = 0;
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != (byte)'\n') continue;
                    line.Write(buffer, start, i - start);
                    start = i + 1;
                    // A whole line over the limit is refused too, not only one still arriving.
                    if (line.Length > _maxBytes) { reason = TooLarge; break; }
                    if (!await HandleLine(line.GetBuffer().AsMemory(0, (int)line.Length))) return;
                    line.SetLength(0);
                }
                if (reason is not null) break;
                line.Write(buffer, start, read - start);
                if (line.Length > _maxBytes)
                {
                    reason = TooLarge;
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        catch (Exception e)
        {
            Log.Error($"plugin {Name}: reading", e);
            reason = "internal error while reading";
        }
        Close(reason);
    }

    private string TooLarge => _maxBytes >= 1024 * 1024
        ? $"a message is larger than {_maxBytes / (1024 * 1024)} MiB" : $"a message is larger than {_maxBytes} bytes";

    /// <summary>One line; false when the connection was closed because of it.</summary>
    private async Task<bool> HandleLine(ReadOnlyMemory<byte> bytes)
    {
        var span = bytes.Span;
        if (span.Length > 0 && span[^1] == (byte)'\r') { bytes = bytes[..^1]; span = bytes.Span; }
        if (span.StartsWith("\uFEFF"u8)) { bytes = bytes[3..]; span = bytes.Span; }
        if (span.Trim(" \t"u8).IsEmpty) return true;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes); }
        catch (JsonException) { return BadLine("a line isn't valid JSON"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                await SendAsync(ErrorMessage(null, PluginRpcException.InvalidRequest, "Batches aren't supported"));
                return BadLine("a batch was sent");
            }
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("jsonrpc", out var v) || v.ValueKind != JsonValueKind.String
                || v.GetString() != "2.0")
                return BadLine("a message isn't JSON-RPC 2.0");

            bool hasId = root.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
            // An id that is an object, array or boolean, or a method that isn't a string: not a request (JSON-RPC's
            // Invalid Request, answered with a null id), never taken for a notification or a reply.
            bool badId = root.TryGetProperty("id", out _) && !hasId && id.ValueKind != JsonValueKind.Null;
            bool hasMethod = root.TryGetProperty("method", out var method);
            if (badId || (hasMethod && method.ValueKind != JsonValueKind.String))
            {
                await SendAsync(ErrorMessage(hasId ? id.Clone() : null, PluginRpcException.InvalidRequest,
                    badId ? "id must be a number or a string" : "method must be a string"));
                return BadLine(badId ? "a message's id isn't a number or a string" : "a message's method isn't a string");
            }
            if (hasMethod)
            {
                var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
                if (Received is { } handler)
                {
                    try { await handler(method.GetString()!, hasId ? id.Clone() : null, parameters); }
                    catch (Exception e) { Log.Error($"plugin {Name}: handling {method.GetString()}", e); }
                }
                return !IsClosed;
            }
            // A reply to one of ours: ids are numbers the launcher chose.
            if (hasId && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long n) && _pending.TryRemove(n, out var waiter))
            {
                // Any error that isn't null fails the request, whatever its shape (a bare string, a code that isn't a number).
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                {
                    int code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var c)
                        && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int cv) ? cv : PluginRpcException.InternalError;
                    var message = PluginParser.Cut(error.ValueKind == JsonValueKind.String ? error.GetString() : PluginParser.Str(error, "message"), 300)
                        ?? "error";
                    waiter.TrySetException(new PluginRpcException(code, message));
                }
                else waiter.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
                return true;
            }
            // A reply to a request that timed out or was cancelled: ignored.
            return hasId || BadLine("a message has neither a method nor an id");
        }
    }

    private bool BadLine(string what)
    {
        var now = DateTime.UtcNow;
        _badLines.Enqueue(now);
        while (_badLines.Count > 0 && now - _badLines.Peek() > TimeSpan.FromMinutes(1)) _badLines.Dequeue();
        if (_badLines.Count == 1) Log.Info($"plugin {Name}: {what}; ignored");
        if (_badLines.Count < BadLinesPerMinute) return true;
        Close($"{BadLinesPerMinute} invalid messages within a minute (last: {what})");
        return false;
    }

    /// <summary>Sends a request and waits for its reply. Throws <see cref="PluginRpcException"/> for an error reply,
    /// <see cref="TimeoutException"/> after <paramref name="timeout"/> (the plugin gets <c>$/cancelRequest</c>), and
    /// <see cref="OperationCanceledException"/> when <paramref name="cancel"/> fires or the connection closes.</summary>
    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters, TimeSpan timeout, CancellationToken cancel = default)
    {
        long id = Interlocked.Increment(ref _nextId);
        var waiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        if (IsClosed) { _pending.TryRemove(id, out _); throw new OperationCanceledException("the plugin disconnected"); }
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null) message["params"] = parameters;
        await SendAsync(message);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, _closing.Token);
        try { return await waiter.Task.WaitAsync(timeout, linked.Token); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            _pending.TryRemove(id, out _);
            if (!IsClosed) Notify("$/cancelRequest", new JsonObject { ["id"] = id });
            throw;
        }
    }

    public void Notify(string method, JsonNode? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters is not null) message["params"] = parameters;
        _ = SendAsync(message);
    }

    public Task RespondAsync(JsonElement id, JsonNode? result) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()), ["result"] = result ?? new JsonObject() });

    public Task RespondErrorAsync(JsonElement? id, int code, string message, JsonNode? data = null) =>
        SendAsync(ErrorMessage(id, code, message, data));

    private static JsonObject ErrorMessage(JsonElement? id, int code, string message, JsonNode? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data;
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id is { } i ? JsonNode.Parse(i.GetRawText()) : null, ["error"] = error };
    }

    private async Task SendAsync(JsonObject message)
    {
        if (IsClosed) return;
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        bool entered = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            timeout.CancelAfter(WriteTimeout);
            await _writeGate.WaitAsync(timeout.Token);
            entered = true;
            await _output.WriteAsync(bytes, timeout.Token);
            await _output.FlushAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!_closing.IsCancellationRequested)
        {
            Close("it stopped reading (a write timed out)");
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            Close(null);
        }
        finally { if (entered) _writeGate.Release(); }
    }

    /// <summary>Ends the connection; pending requests fail. Safe to call more than once.</summary>
    public void Close(string? reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        CloseReason = reason;
        _closing.Cancel();
        foreach (var (key, waiter) in _pending)
            if (_pending.TryRemove(key, out _)) waiter.TrySetCanceled();
        try { _input.Dispose(); } catch (Exception) { /* closing anyway */ }
        try { if (!ReferenceEquals(_input, _output)) _output.Dispose(); } catch (Exception) { /* closing anyway */ }
        try { Closed?.Invoke(reason); }
        catch (Exception e) { Log.Error($"plugin {Name}: closed handler", e); }
    }

    public ValueTask DisposeAsync()
    {
        Close(null);
        return ValueTask.CompletedTask;
    }
}
