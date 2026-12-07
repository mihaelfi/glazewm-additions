using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace GlazeLauncher;

public sealed record WmMonitor(int X, int Y, int Width, int Height, double Scale, bool HasFocus)
{
    /// <summary>The Windows primary monitor always has its top-left corner at (0,0).</summary>
    public bool IsPrimary => X == 0 && Y == 0;
}

public sealed record WmWorkspace(string Id, string Name, string Label, bool IsDisplayed, bool HasFocus, int MonitorIndex);

/// <param name="State">GlazeWM's state type: "tiling", "floating", "fullscreen" or "minimized".</param>
/// <param name="X">Where GlazeWM placed the window (physical pixels).</param>
/// <param name="Shown">GlazeWM's display state is "shown" (its workspace is displayed).</param>
/// <param name="ShownOnTop">A floating or fullscreen window GlazeWM keeps above the others (<c>--shown-on-top</c>).</param>
public sealed record WmWindow(string Id, long Handle, string Title, string ProcessName, string? WorkspaceName, bool HasFocus,
    string State = "tiling", int X = 0, int Y = 0, bool Shown = false, bool ShownOnTop = false);

public sealed class WmSnapshot
{
    public static readonly WmSnapshot Empty = new([], [], []);

    public WmSnapshot(IReadOnlyList<WmMonitor> monitors, IReadOnlyList<WmWorkspace> workspaces, IReadOnlyList<WmWindow> windows)
    {
        Monitors = monitors;
        Workspaces = workspaces;
        Windows = windows;
        FocusedMonitor = monitors.FirstOrDefault(m => m.HasFocus) ?? monitors.FirstOrDefault();
        FocusedWorkspace = workspaces.FirstOrDefault(w => w.HasFocus)
            ?? workspaces.FirstOrDefault(w => w.IsDisplayed && FocusedMonitor is not null && monitors[w.MonitorIndex] == FocusedMonitor);
    }

    public IReadOnlyList<WmMonitor> Monitors { get; }
    public IReadOnlyList<WmWorkspace> Workspaces { get; }
    public IReadOnlyList<WmWindow> Windows { get; }
    public WmMonitor? FocusedMonitor { get; }
    public WmWorkspace? FocusedWorkspace { get; }

    /// <summary>The monitor a one-digit workspace number refers to. Defaults to GlazeWM's focused monitor;
    /// the launcher sets it to the monitor the user was on (see <see cref="WorkspaceGroups.TargetMonitor"/>).</summary>
    public WmMonitor? TargetMonitor { get; private init; }

    public WmSnapshot WithTarget(WmMonitor? monitor) =>
        new(Monitors, Workspaces, Windows) { TargetMonitor = monitor is not null && Monitors.Contains(monitor) ? monitor : null };

    /// <summary>
    /// Maps a typed workspace number to a workspace name, the same rule as Alt+N:
    /// one digit means "slot N in the target monitor's group" (1N on the primary monitor, 2N on the
    /// next one, ...); two digits are taken literally.
    /// </summary>
    public string ResolveWorkspace(string typed)
    {
        if (typed.Length != 1) return typed;
        return WorkspaceGroups.GroupOf(this, TargetMonitor ?? FocusedMonitor) + typed;
    }

    public string LabelFor(string? workspaceName) =>
        workspaceName is null ? "?" : Workspaces.FirstOrDefault(w => w.Name == workspaceName)?.Label ?? workspaceName;
}

public sealed class GlazeException(string message) : Exception(message);

/// <summary>
/// WebSocket client for GlazeWM's IPC server (ws://127.0.0.1:6123). Keeps a live snapshot of
/// monitors / workspaces / windows: it re-queries the tree (debounced) whenever GlazeWM pushes an
/// event, and forwards window_managed events so launches can be routed to a workspace.
/// </summary>
public sealed class GlazeClient
{
    private const string Url = "ws://127.0.0.1:6123";

    private static readonly string[] Events =
    [
        "window_managed", "window_unmanaged", "focus_changed", "focused_container_moved",
        "workspace_activated", "workspace_deactivated", "workspace_updated",
        "monitor_added", "monitor_updated", "monitor_removed", "user_config_changed",
        "binding_modes_changed",
    ];

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<TaskCompletionSource<JsonElement>>> _pending = new();
    private readonly Timer _refreshTimer;
    private ClientWebSocket? _ws;

    public GlazeClient() => _refreshTimer = new Timer(_ => _ = RefreshSafe(), null, Timeout.Infinite, Timeout.Infinite);

    public WmSnapshot Snapshot { get; private set; } = WmSnapshot.Empty;
    public bool IsConnected => SendOverride is not null || _ws?.State == WebSocketState.Open;

    /// <summary>Test seam: answers every message instead of GlazeWM (and the client counts as connected).</summary>
    internal Func<string, Task<JsonElement>>? SendOverride { get; init; }

    /// <summary>Raised on a thread-pool thread for every newly managed window.</summary>
    public event Action<WmWindow>? WindowManaged;

    /// <summary>Raised on a thread-pool thread with the type of every subscribed event.</summary>
    public event Action<string>? EventReceived;

    /// <summary>Raised on a thread-pool thread with the names of the binding modes now active (empty when they all
    /// turned off). The launcher's GlazeWM keybinding turns a mode on and straight off again to signal "open".</summary>
    public event Action<IReadOnlyList<string>>? BindingModesChanged;

    /// <summary>Raised on a thread-pool thread with the handle of the window GlazeWM now focuses, straight from its
    /// <c>focus_changed</c> event (no re-query); 0 when it focuses something else (an empty workspace).</summary>
    public event Action<long>? FocusChanged;

    /// <summary>Raised on a thread-pool thread: true once connected and the first snapshot is in, false when the connection drops.</summary>
    public event Action<bool>? ConnectionChanged;

    public void Start() => Background.Run("glazewm connection", RunAsync);

    public void Stop() => _cts.Cancel();

    private async Task RunAsync()
    {
        bool loggedDown = false, connected = false;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                await ws.ConnectAsync(new Uri(Url), _cts.Token);
                _ws = ws;
                Log.Info("connected to GlazeWM IPC");
                loggedDown = false;

                var receive = ReceiveLoop(ws);
                await SendAsync("sub --events " + string.Join(' ', Events));
                await RefreshAsync();
                connected = true;
                Raise(ConnectionChanged, true);
                await receive;
            }
            catch (Exception e) when (!_cts.IsCancellationRequested)
            {
                if (!loggedDown) Log.Info($"GlazeWM IPC unavailable: {e.Message}");
                loggedDown = true;
            }
            finally
            {
                _ws = null;
                FailPending();
                if (connected) Raise(ConnectionChanged, false);
                connected = false;
            }

            try { await Task.Delay(2000, _cts.Token); } catch (OperationCanceledException) { }
        }
    }

    private async Task ReceiveLoop(ClientWebSocket ws)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
        {
            var result = await ws.ReceiveAsync(buffer, _cts.Token);
            if (result.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;

            try { Dispatch(message.GetBuffer().AsMemory(0, (int)message.Length)); }
            catch (Exception e) { Log.Error("ipc dispatch", e); }
            message.SetLength(0);
        }
    }

    internal void Dispatch(ReadOnlyMemory<byte> json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var type = root.GetProperty("messageType").GetString();

        if (type == "client_response")
        {
            var key = root.GetProperty("clientMessage").GetString() ?? "";
            if (!_pending.TryGetValue(key, out var queue)) return;
            // Replies are matched to requests by their text, oldest first. A request that already gave up (timed out)
            // is skipped, so one reply GlazeWM never sent doesn't shift every later reply to the wrong request.
            while (queue.TryDequeue(out var tcs))
            {
                if (tcs.Task.IsCompleted) continue;
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                    tcs.TrySetException(new GlazeException(err.GetString()!));
                else
                    tcs.TrySetResult(root.TryGetProperty("data", out var data) ? data.Clone() : default);
                return;
            }
        }
        else if (type == "event_subscription")
        {
            if (!root.TryGetProperty("data", out var data)) return;
            var eventType = data.GetProperty("eventType").GetString();
            if (eventType == "binding_modes_changed")
            {
                // Changes nothing in the tree: no re-query, and raised first so the launcher opens without waiting.
                Raise(BindingModesChanged, BindingModeNames(data));
                Raise(EventReceived, eventType);
                return;
            }
            if (eventType == "focus_changed") Raise(FocusChanged, FocusedHandle(data));
            if (eventType == "window_managed" && data.TryGetProperty("managedWindow", out var w))
            {
                var win = ParseWindow(w, null);
                try { WindowManaged?.Invoke(win); } catch (Exception e) { Log.Error("window_managed handler", e); }
            }
            if (eventType is not null) Raise(EventReceived, eventType);
            _refreshTimer.Change(80, Timeout.Infinite);
        }
    }

    /// <summary>The focused window's handle in a <c>focus_changed</c> event; 0 when the focus is on a workspace.</summary>
    internal static long FocusedHandle(JsonElement data) =>
        data.TryGetProperty("focusedContainer", out var focused) && Str(focused, "type") == "window"
        && focused.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt64(out long handle)
            ? handle : 0;

    private static void Raise<T>(Action<T>? handler, T value)
    {
        try { handler?.Invoke(value); } catch (Exception e) { Log.Error("glaze event handler", e); }
    }

    /// <summary>Sends a raw IPC message and awaits GlazeWM's reply.</summary>
    public async Task<JsonElement> SendAsync(string message, int timeoutMs = 2000)
    {
        if (SendOverride is { } fake) return await fake(message);
        var ws = _ws ?? throw new GlazeException("GlazeWM is not connected");
        var tcs = Expect(message);

        await _sendLock.WaitAsync();
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, _cts.Token); }
        finally { _sendLock.Release(); }

        try { return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)); }
        catch (TimeoutException)
        {
            tcs.TrySetCanceled(); // its reply, if it ever comes, goes to no one (see Dispatch)
            throw;
        }
    }

    /// <summary>Queues a request's reply slot (tests use it to play a conversation through <see cref="Dispatch"/>).</summary>
    internal TaskCompletionSource<JsonElement> Expect(string message)
    {
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending.GetOrAdd(message, _ => new()).Enqueue(tcs);
        return tcs;
    }

    /// <summary>Runs a WM command, optionally with a subject container (window/workspace id).
    /// Arguments must not be quoted: GlazeWM keeps quotes as part of the value.</summary>
    public Task<JsonElement> RunCommand(string command, string? subjectId = null) =>
        SendAsync(subjectId is null ? $"command {command}" : $"command --id {subjectId} {command}");

    /// <summary>The window's state type as GlazeWM sees it ("tiling", "floating", "minimized", ...), or null.</summary>
    public async Task<string?> WindowStateAsync(string windowId)
    {
        var data = await SendAsync("query windows");
        foreach (var w in data.GetProperty("windows").EnumerateArray())
        {
            if (w.GetProperty("id").GetString() != windowId) continue;
            return w.TryGetProperty("state", out var s) && s.TryGetProperty("type", out var t) ? t.GetString() : null;
        }
        return null;
    }

    public async Task<WmSnapshot> RefreshAsync()
    {
        var data = await SendAsync("query monitors");
        Snapshot = ParseSnapshot(data);
        Raise(SnapshotRefreshed, Snapshot);
        return Snapshot;
    }

    /// <summary>Raised on a thread-pool thread with each new snapshot (after the re-query that follows GlazeWM's events).</summary>
    public event Action<WmSnapshot>? SnapshotRefreshed;

    private async Task RefreshSafe()
    {
        try { if (IsConnected) await RefreshAsync(); }
        catch (Exception e) { Log.Info($"refresh failed: {e.Message}"); }
    }

    private void FailPending()
    {
        foreach (var queue in _pending.Values)
            while (queue.TryDequeue(out var tcs)) tcs.TrySetException(new GlazeException("GlazeWM disconnected"));
    }

    // ---- parsing ---------------------------------------------------------------

    /// <summary>The <c>newBindingModes[].name</c> of a <c>binding_modes_changed</c> event's data.</summary>
    internal static IReadOnlyList<string> BindingModeNames(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("newBindingModes", out var modes)
            || modes.ValueKind != JsonValueKind.Array) return [];
        var names = new List<string>();
        foreach (var mode in modes.EnumerateArray())
            if (mode.ValueKind == JsonValueKind.Object && mode.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                names.Add(n);
        return names;
    }

    /// <summary>True when <paramref name="modeName"/> (the <c>glazeSignalMode</c> setting) is among the active modes.
    /// An empty setting turns the signal off.</summary>
    internal static bool IsSignal(IReadOnlyList<string> activeModes, string? modeName) =>
        !string.IsNullOrWhiteSpace(modeName)
        && activeModes.Any(mode => string.Equals(mode, modeName.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The tree of a <c>query monitors</c> reply. Read tolerantly: a field GlazeWM leaves out or renames gets a default,
    /// and a workspace or window that can't be read is skipped (logged once), so one odd node never leaves the launcher
    /// without workspaces. Monitors are always kept, because their positions are GlazeWM's monitor indexes.
    /// </summary>
    internal static WmSnapshot ParseSnapshot(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("monitors", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new GlazeException("GlazeWM's monitor tree has no 'monitors' list");
        var monitors = new List<WmMonitor>();
        var workspaces = new List<WmWorkspace>();
        var windows = new List<WmWindow>();

        foreach (var m in list.EnumerateArray())
        {
            int index = monitors.Count;
            monitors.Add(new WmMonitor(Int(m, "x"), Int(m, "y"), Int(m, "width"), Int(m, "height"),
                m.ValueKind == JsonValueKind.Object && m.TryGetProperty("scaleFactor", out var sf) && sf.ValueKind == JsonValueKind.Number && sf.TryGetDouble(out double scale) ? scale : 1.0,
                Bool(m, "hasFocus")));

            foreach (var ws in Children(m))
            {
                if (Str(ws, "type") != "workspace") continue;
                if (Str(ws, "name") is not { Length: > 0 } name)
                {
                    Odd("a workspace without a name", ws);
                    continue;
                }
                var display = Str(ws, "displayName");
                workspaces.Add(new WmWorkspace(Str(ws, "id") ?? "", name, string.IsNullOrEmpty(display) ? name : display,
                    Bool(ws, "isDisplayed"), Bool(ws, "hasFocus"), index));
                CollectWindows(ws, name, windows);
            }
        }
        return new WmSnapshot(monitors, workspaces, windows);
    }

    private static void CollectWindows(JsonElement node, string workspace, List<WmWindow> into)
    {
        foreach (var child in Children(node))
        {
            if (Str(child, "type") != "window") CollectWindows(child, workspace, into);
            else if (Str(child, "id") is { Length: > 0 }) into.Add(ParseWindow(child, workspace));
            else Odd("a window without an id", child);
        }
    }

    private static WmWindow ParseWindow(JsonElement w, string? workspace) => new(
        Str(w, "id") ?? "",
        w.ValueKind == JsonValueKind.Object && w.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt64(out long handle) ? handle : 0,
        Str(w, "title") ?? "",
        Str(w, "processName") ?? "",
        workspace,
        Bool(w, "hasFocus"),
        w.ValueKind == JsonValueKind.Object && w.TryGetProperty("state", out var s) ? Str(s, "type") ?? "tiling" : "tiling",
        Int(w, "x"),
        Int(w, "y"),
        Str(w, "displayState") == "shown",
        w.ValueKind == JsonValueKind.Object && w.TryGetProperty("state", out var st) && Bool(st, "shownOnTop"));

    private static IEnumerable<JsonElement> Children(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array
            ? children.EnumerateArray()
            : [];

    private static string? Str(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int Int(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : 0;

    private static bool Bool(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int _loggedOdd;

    private static void Odd(string what, JsonElement node)
    {
        if (Interlocked.Exchange(ref _loggedOdd, 1) == 1) return;
        var keys = node.ValueKind == JsonValueKind.Object ? string.Join(", ", node.EnumerateObject().Select(p => p.Name)) : node.ValueKind.ToString();
        Log.Info($"GlazeWM tree: skipped {what} (keys: {keys}); further odd nodes aren't logged");
    }
}