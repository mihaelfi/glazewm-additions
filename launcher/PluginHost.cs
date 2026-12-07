using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlazeLauncher;

/// <summary>One connection of a plugin (a VS Code window, a running script): its declaration and its pushed lists.</summary>
internal sealed class PluginInstance
{
    public required PluginConnection Rpc { get; init; }
    public required PluginDeclaration Declaration { get; init; }
    public required long Order { get; init; }
    /// <summary>The process that may take the foreground before an invoke: the stdio process, or the declared pid.</summary>
    public int? ProcessId { get; init; }
    public bool IsStdio { get; init; }
    /// <summary>Pushed lists by search id (replaced whole, never changed in place).</summary>
    public Dictionary<string, IReadOnlyList<PluginItem>> Lists { get; } = new(StringComparer.Ordinal);
    /// <summary>The newest pushed list of each search not applied yet (applied at most every 100 ms).</summary>
    public Dictionary<string, JsonElement> Pending { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DateTime> LastApplied { get; } = new(StringComparer.Ordinal);
    public DateTime LogWindow;
    public int LogLines, LogSuppressed;
}

/// <summary>One item as the launcher shows it: the item, the instance that sent it and its type.</summary>
internal sealed record PluginRow(PluginItem Item, PluginInstance Instance, PluginType Type, bool ShowInstance);

/// <summary>What Settings › Search shows for a plugin.</summary>
internal sealed record PluginStatus(string Id, string Name, string? Version, bool Enabled, string State,
    IReadOnlyList<PluginSearchStatus> Searches, IReadOnlyList<string> Problems);

/// <param name="Scope">The built-in scope the search joins (it has no prefix or section of its own), or null.</param>
internal sealed record PluginSearchStatus(string Id, string Title, string Mode, char? DeclaredPrefix, char? Prefix, int SectionSize,
    string? Scope = null);

/// <summary>The services built-in actions need (null in tests that don't run actions).</summary>
internal sealed record PluginServices(Actions? Actions, ClipboardPaster? Paster, Func<IntPtr> PreviousWindow, WindowIdentity? Identity)
{
    public static readonly PluginServices None = new(null, null, () => IntPtr.Zero, null);
}

/// <summary>
/// The launcher's side of the plugin protocol (docs/plugins.md): the pipe live plugins connect to, the manifest folder and
/// the stdio plugins it starts, and one <see cref="PluginSearchProvider"/> per search of each plugin that's on. Everything
/// runs off the UI thread; providers read immutable snapshots. A plugin can't block or break the launcher: its requests
/// have timeouts and a misbehaving connection is closed.
/// </summary>
internal sealed class PluginHost : IDisposable
{
    public const string DefaultPipeName = "GlazeLauncher.Plugins";
    public const int MaxPipeConnections = 32;
    /// <summary>A new connection must send <c>initialize</c> within this (shorter in tests).</summary>
    internal TimeSpan InitializeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ApplyInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan InvokeWait = TimeSpan.FromMilliseconds(1500);
    /// <summary>A <c>preview</c> reply may take this long (a plugin may take the picture first).</summary>
    public static readonly TimeSpan PreviewTimeout = TimeSpan.FromSeconds(3);
    private const int LogLinesPerMinute = 20;

    private sealed class PluginEntry(string id)
    {
        public string Id => id;
        public PluginManifest? Manifest;
        public string? ManifestError;
        public readonly List<PluginInstance> Instances = [];
        public PluginRunner? Runner;
        public string? LastProblem;
        public List<string> Warnings = [];
        public int QueryTimeouts;
        /// <summary>The declaration of the last instance that disconnected, for Settings while it's away.</summary>
        public PluginDeclaration? LastDeclaration;
        public PluginDeclaration? Declaration => Instances.Count > 0 ? Instances[0].Declaration : Manifest?.Declaration;
    }

    private readonly Lock _gate = new();
    private readonly SettingsStore? _settings;
    private readonly string? _pipeName;
    private readonly string? _manifestDir;
    private readonly Dictionary<string, PluginEntry> _entries = new(StringComparer.Ordinal);
    /// <summary>Manifest files with a JSON or declaration error and no last good version, by file.</summary>
    private readonly Dictionary<string, string> _brokenManifests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Text, PluginManifest Manifest)> _manifestFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PluginSearchProvider> _providerCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginScopeMember> _memberCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), IReadOnlyList<PluginRow>> _rows = [];
    private readonly CancellationTokenSource _stop = new();
    private IReadOnlyList<ISearchProvider> _providers = [];
    private FileSystemWatcher? _watcher;
    private Timer? _rescan, _idle;
    private long _order;
    private int _pipeConnections;
    /// <summary>Each plugin's switch as last acted on, to notice it turning on or off.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _lastEnabled = new(StringComparer.Ordinal);
    private static readonly JsonElement EmptyArray = JsonDocument.Parse("[]").RootElement.Clone();

    public PluginHost(SettingsStore? settings, PluginServices? services = null, string? pipeName = DefaultPipeName, string? manifestDir = null)
    {
        _settings = settings;
        Services = services ?? PluginServices.None;
        _pipeName = pipeName;
        _manifestDir = manifestDir;
        if (_settings is not null) _settings.Changed += _ => OnSettingsChanged();
    }

    public PluginServices Services { get; }

    /// <summary>A pushed list or a query reply changed what a search shows (any thread).</summary>
    public event Action? ResultsChanged;

    /// <summary>Plugins, their searches, prefixes, switches or states changed (any thread): rebuild scope chips and Settings.</summary>
    public event Action? PluginsChanged;

    /// <summary>One provider per search of each plugin that is on, in plugin id order (an immutable snapshot).</summary>
    public IReadOnlyList<ISearchProvider> Providers => Volatile.Read(ref _providers);

    public void Start()
    {
        if (_pipeName is not null) Background.Run("plugin pipe", () => PipeLoop(_stop.Token));
        if (_manifestDir is not null)
        {
            ScanManifests();
            WatchManifests();
        }
        _idle = new Timer(_ => StopIdleRunners(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    // ---- connections ----

    private async Task PipeLoop(CancellationToken ct)
    {
        var retry = TimeSpan.FromMilliseconds(500);
        bool failing = false;
        int number = 0;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try { server = CreatePipe(_pipeName!); }
            catch (Exception e)
            {
                if (!failing) Log.Error($"plugins: can't create the pipe {_pipeName}", e);
                failing = true;
                try { await Task.Delay(retry, ct); } catch (OperationCanceledException) { return; }
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromSeconds(30).Ticks));
                continue;
            }
            try { await server.WaitForConnectionAsync(ct); }
            catch (OperationCanceledException) { await server.DisposeAsync(); return; }
            catch (IOException) { await server.DisposeAsync(); continue; }
            if (failing) { Log.Info("plugins: serving the pipe again"); failing = false; }
            retry = TimeSpan.FromMilliseconds(500);
            if (Interlocked.Increment(ref _pipeConnections) > MaxPipeConnections)
            {
                Interlocked.Decrement(ref _pipeConnections);
                Log.Info($"plugins: more than {MaxPipeConnections} pipe connections; one refused");
                await server.DisposeAsync();
                continue;
            }
            var connection = new PluginConnection(server, server, $"pipe {++number}");
            connection.Closed += _ => Interlocked.Decrement(ref _pipeConnections);
            Attach(connection);
        }
    }

    /// <summary>A duplex byte pipe only this Windows user can open, and never from another computer.</summary>
    internal static NamedPipeServerStream CreatePipe(string name)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024, security);
    }

    /// <summary>Starts talking to a new connection: it must send <c>initialize</c> within 5 s. <paramref name="manifest"/> is
    /// set for a stdio plugin the host started.</summary>
    internal void Attach(PluginConnection connection, PluginManifest? manifest = null, int? processId = null)
    {
        PluginInstance? instance = null;
        connection.Received = async (method, id, parameters) =>
        {
            if (instance is null)
            {
                if (method == "initialize" && id is { } initId)
                    instance = await InitializeAsync(connection, initId, parameters, manifest, processId);
                else if (id is { } other)
                    await connection.RespondErrorAsync(other, PluginRpcException.InvalidRequest, "Send initialize first");
                else Log.Info($"plugin {connection.Name}: '{method}' before initialize; ignored");
                return;
            }
            await HandleAsync(instance, method, id, parameters);
        };
        connection.Closed += reason =>
        {
            if (instance is not null) Remove(instance, reason);
            else if (reason is not null) Log.Info($"plugin {connection.Name}: closed before initialize ({reason})");
        };
        connection.Start();
        Background.Run("plugin initialize timeout", async () =>
        {
            await Task.Delay(InitializeTimeout);
            if (instance is null && !connection.IsClosed)
            {
                Log.Info($"plugin {connection.Name}: no initialize within {InitializeTimeout.TotalSeconds:0} s; disconnected");
                connection.Close("no initialize within 5 s");
            }
        });
    }

    private async Task<PluginInstance?> InitializeAsync(PluginConnection connection, JsonElement id, JsonElement parameters,
        PluginManifest? manifest, int? processId)
    {
        var problems = new PluginProblems();
        int theirs = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("protocolVersion", out var pv)
            && pv.TryGetInt32(out int v) ? v : 0;
        if (theirs < 1)
        {
            await connection.RespondErrorAsync(id, PluginRpcException.UnsupportedVersion, "Unsupported protocol version",
                new JsonObject { ["supported"] = new JsonObject { ["min"] = 1, ["max"] = PluginParser.ProtocolVersion } });
            connection.Close("unsupported protocol version");
            return null;
        }
        var declaration = PluginParser.ParseDeclaration(parameters, problems, requireSearches: manifest is null);
        if (declaration is not null && manifest is not null)
        {
            if (declaration.Id != manifest.Declaration.Id)
                problems.Errors.Add($"plugin.id: '{declaration.Id}' isn't the manifest's '{manifest.Declaration.Id}'");
            else
            {
                var m = manifest.Declaration;
                declaration = declaration with
                {
                    Searches = parameters.TryGetProperty("searches", out _) && declaration.Searches.Count > 0 ? declaration.Searches : m.Searches,
                    Types = parameters.TryGetProperty("types", out _) ? declaration.Types : m.Types,
                    UrlSchemes = parameters.TryGetProperty("urlSchemes", out _) ? declaration.UrlSchemes : m.UrlSchemes,
                    Icon = declaration.Icon ?? m.Icon,
                    Version = declaration.Version ?? m.Version,
                };
            }
        }
        if (declaration is null || problems.Errors.Count > 0)
        {
            var list = new JsonArray([.. problems.Errors.Concat(problems.Warnings).Select(p => (JsonNode?)JsonValue.Create(p))]);
            Log.Info($"plugin {connection.Name}: declaration refused: {string.Join("; ", problems.Errors)}");
            var knownId = declaration?.Id ?? manifest?.Declaration.Id;
            if (knownId is not null)
                lock (_gate) Entry(knownId).LastProblem = "declaration error: " + string.Join("; ", problems.Errors.Take(3));
            await connection.RespondErrorAsync(id, PluginRpcException.InvalidParams, "Invalid declaration", new JsonObject { ["problems"] = list });
            connection.Close("declaration error");
            PluginsChanged?.Invoke();
            return null;
        }

        connection.Name = declaration.Instance is { } inst ? $"{declaration.Id}[{inst}]" : declaration.Id;
        var instance = new PluginInstance
        {
            Rpc = connection,
            Declaration = declaration,
            Order = Interlocked.Increment(ref _order),
            ProcessId = processId ?? declaration.Pid,
            IsStdio = manifest is not null,
        };
        bool enabled = IsEnabled(declaration.Id);
        lock (_gate)
        {
            var entry = Entry(declaration.Id);
            entry.Instances.Add(instance);
            entry.LastProblem = null;
            entry.Warnings = problems.Warnings;
            _rows.Clear();
        }
        Log.Info($"plugin {connection.Name}: connected (v{declaration.Version ?? "?"}, protocol {Math.Min(theirs, PluginParser.ProtocolVersion)}, " +
            $"{declaration.Searches.Count} searches, {declaration.Types.Count} types{(enabled ? "" : ", switched off")})" +
            (problems.Warnings.Count > 0 ? $"; warnings: {string.Join("; ", problems.Warnings.Take(5))}" : ""));
        RebuildProviders();
        await connection.RespondAsync(id, new JsonObject
        {
            ["protocolVersion"] = Math.Min(theirs, PluginParser.ProtocolVersion),
            ["launcher"] = new JsonObject { ["name"] = "GlazeLauncher", ["version"] = LauncherVersion },
            ["enabled"] = enabled,
            ["limits"] = new JsonObject { ["maxItems"] = PluginParser.MaxItems, ["maxMessageBytes"] = PluginParser.MaxMessageBytes },
            ["warnings"] = new JsonArray([.. problems.Warnings.Select(w => (JsonNode?)JsonValue.Create(w))]),
        });
        PluginsChanged?.Invoke();
        return instance;
    }

    private static string LauncherVersion =>
        typeof(PluginHost).Assembly.GetName().Version?.ToString(3) ?? "0";

    private async Task HandleAsync(PluginInstance instance, string method, JsonElement? id, JsonElement parameters)
    {
        switch (method)
        {
            case "results/set" when id is null:
                OnResultsSet(instance, parameters);
                return;
            case "log" when id is null:
                OnLog(instance, parameters);
                return;
            case "initialize" when id is { } again:
                await instance.Rpc.RespondErrorAsync(again, PluginRpcException.InvalidRequest, "Already initialized");
                return;
        }
        if (id is { } requestId)
            await instance.Rpc.RespondErrorAsync(requestId, PluginRpcException.MethodNotFound, $"Method not found: {method}");
    }

    private void OnResultsSet(PluginInstance instance, JsonElement parameters)
    {
        var searchId = PluginParser.Str(parameters, "search");
        var search = instance.Declaration.Searches.FirstOrDefault(s => s.Id == searchId);
        if (search is null || search.Mode != PluginSearchMode.Push)
        {
            Log.Info($"plugin {instance.Rpc.Name}: results/set for {(search is null ? $"unknown search '{searchId}'" : $"query search '{searchId}'")}; ignored");
            return;
        }
        if (!IsEnabled(instance.Declaration.Id)) return;
        if (!parameters.TryGetProperty("items", out var items)) items = default;
        TimeSpan wait;
        lock (_gate)
        {
            bool scheduled = instance.Pending.ContainsKey(search.Id);
            instance.Pending[search.Id] = items.ValueKind == JsonValueKind.Undefined ? EmptyArray : items.Clone();
            if (scheduled) return;
            var since = DateTime.UtcNow - instance.LastApplied.GetValueOrDefault(search.Id);
            wait = since >= ApplyInterval ? TimeSpan.Zero : ApplyInterval - since;
        }
        if (wait == TimeSpan.Zero) Apply(instance, search);
        else Background.Run("plugin apply", async () =>
        {
            await Task.Delay(wait);
            Apply(instance, search);
        });
    }

    private void Apply(PluginInstance instance, PluginSearch search)
    {
        JsonElement raw;
        lock (_gate)
        {
            if (!instance.Pending.Remove(search.Id, out raw)) return;
            instance.LastApplied[search.Id] = DateTime.UtcNow;
        }
        var reasons = new List<string>();
        var items = PluginParser.ParseItems(raw, instance.Declaration, search, PluginParser.MaxItems, out int dropped, reasons);
        if (dropped > 0) Log.Info($"plugin {instance.Rpc.Name}: {search.Id}: {dropped} items dropped ({string.Join("; ", reasons)})");
        lock (_gate)
        {
            if (instance.Rpc.IsClosed) return;
            instance.Lists[search.Id] = items;
            _rows.Remove((instance.Declaration.Id, search.Id));
        }
        ResultsChanged?.Invoke();
    }

    private void OnLog(PluginInstance instance, JsonElement parameters)
    {
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            if (now - instance.LogWindow > TimeSpan.FromMinutes(1))
            {
                if (instance.LogSuppressed > 0) Log.Info($"plugin {instance.Rpc.Name}: {instance.LogSuppressed} more log lines not written");
                instance.LogWindow = now;
                instance.LogLines = 0;
                instance.LogSuppressed = 0;
            }
            if (++instance.LogLines > LogLinesPerMinute) { instance.LogSuppressed++; return; }
        }
        var level = PluginParser.Str(parameters, "level") ?? "info";
        Log.Info($"plugin {instance.Rpc.Name} ({level}): {PluginParser.Cut(PluginParser.Str(parameters, "message"), 1000)}");
    }

    private void Remove(PluginInstance instance, string? reason)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(instance.Declaration.Id, out var entry))
            {
                entry.Instances.Remove(instance);
                entry.LastDeclaration = instance.Declaration;
                if (reason is not null) entry.LastProblem = "disconnected: " + reason;
            }
            _rows.Clear();
        }
        Log.Info($"plugin {instance.Rpc.Name}: disconnected{(reason is null ? "" : $" ({reason})")}");
        RebuildProviders();
        PluginsChanged?.Invoke();
        ResultsChanged?.Invoke();
    }

    private PluginEntry Entry(string id)
    {
        if (!_entries.TryGetValue(id, out var entry)) _entries[id] = entry = new PluginEntry(id);
        return entry;
    }

    // ---- what the providers read ----

    /// <summary>A push search's items from every instance (connection order; a shared search shows each item id once).</summary>
    public IReadOnlyList<PluginRow> Rows(string pluginId, string searchId)
    {
        lock (_gate)
        {
            if (_rows.TryGetValue((pluginId, searchId), out var cached)) return cached;
            if (!_entries.TryGetValue(pluginId, out var entry)) return [];
            var instances = entry.Instances.OrderBy(i => i.Order).ToList();
            bool multi = instances.Count > 1;
            var rows = new List<PluginRow>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var instance in instances)
            {
                if (!instance.Lists.TryGetValue(searchId, out var list)) continue;
                bool shared = instance.Declaration.Searches.FirstOrDefault(s => s.Id == searchId)?.Shared == true;
                foreach (var item in list)
                {
                    if (shared && !seen.Add(item.Id)) continue;
                    if (instance.Declaration.TypeFor(item.Type) is not { } type) continue;
                    rows.Add(new PluginRow(item, instance, type, multi && !shared));
                }
            }
            _rows[(pluginId, searchId)] = rows;
            return rows;
        }
    }

    public string? PluginName(string pluginId)
    {
        lock (_gate) return _entries.GetValueOrDefault(pluginId)?.Declaration?.Name;
    }

    public PluginIcon? PluginIconFor(string pluginId)
    {
        lock (_gate) return _entries.GetValueOrDefault(pluginId)?.Declaration?.Icon;
    }

    public bool NotAnswering(string pluginId)
    {
        lock (_gate) return _entries.GetValueOrDefault(pluginId)?.QueryTimeouts >= 5;
    }

    /// <summary>A query search: asks every instance at once and joins their answers in connection order.</summary>
    public async Task<(IReadOnlyList<PluginRow> Rows, bool More)> QueryAsync(string pluginId, PluginSearch search, string text, int limit,
        bool ownScope, CancellationToken cancel, bool loose = false)
    {
        Touch(pluginId);
        List<PluginInstance> instances;
        lock (_gate) instances = _entries.GetValueOrDefault(pluginId)?.Instances.OrderBy(i => i.Order).ToList() ?? [];
        bool multi = instances.Count > 1;
        var asks = instances.Select(async instance =>
        {
            var parameters = new JsonObject { ["search"] = search.Id, ["query"] = text, ["limit"] = limit, ["scope"] = ownScope ? "own" : "all" };
            // A loose query (*): the text comes without the *; the plugin may match its words in any order.
            if (loose) parameters["loose"] = true;
            try
            {
                var reply = await instance.Rpc.RequestAsync("search", parameters, QueryTimeout, cancel);
                lock (_gate) if (_entries.TryGetValue(pluginId, out var e)) e.QueryTimeouts = 0;
                var reasons = new List<string>();
                var items = reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("items", out var list)
                    ? PluginParser.ParseItems(list, instance.Declaration, search, limit, out int dropped, reasons) : [];
                bool more = reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("more", out var m) && m.ValueKind == JsonValueKind.True;
                return (Instance: instance, Items: items, More: more);
            }
            catch (TimeoutException)
            {
                lock (_gate) if (_entries.TryGetValue(pluginId, out var e)) e.QueryTimeouts++;
                Log.Info($"plugin {instance.Rpc.Name}: search '{search.Id}' took longer than {QueryTimeout.TotalSeconds:0} s; cancelled");
            }
            catch (PluginRpcException e) when (e.Code == PluginRpcException.Cancelled) { }
            catch (PluginRpcException e) { Log.Info($"plugin {instance.Rpc.Name}: search '{search.Id}' failed: {e.Message}"); }
            catch (OperationCanceledException) { }
            return (Instance: instance, Items: new List<PluginItem>(), More: false);
        });
        var answers = await Task.WhenAll(asks);
        var rows = new List<PluginRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (instance, items, _) in answers)
            foreach (var item in items)
            {
                if (search.Shared && !seen.Add(item.Id)) continue;
                if (instance.Declaration.TypeFor(item.Type) is { } type) rows.Add(new PluginRow(item, instance, type, multi && !search.Shared));
            }
        return (rows, answers.Any(a => a.More));
    }

    /// <summary>Asks the plugins whose <paramref name="searchId"/> has <c>refreshOnOpen</c> for a fresh list.</summary>
    public void RequestRefresh(string pluginId, string searchId)
    {
        Touch(pluginId);
        List<PluginInstance> instances;
        lock (_gate) instances = _entries.GetValueOrDefault(pluginId)?.Instances.ToList() ?? [];
        foreach (var instance in instances)
            instance.Rpc.Notify("refresh", new JsonObject { ["searches"] = new JsonArray(searchId) });
    }

    /// <summary>Runs a plugin action: waits up to 1.5 s for the reply. Returns the reply's window to focus, if any. Throws
    /// <see cref="ActionFailedException"/> with a message for the user when the plugin says it failed.</summary>
    public async Task<WindowRef?> InvokeAsync(PluginRow row, string searchId, string actionId, bool shift, string query)
    {
        var instance = row.Instance;
        var item = row.Item;
        var name = instance.Declaration.Name;
        if (instance.Rpc.IsClosed) throw new ActionFailedException($"{name} isn't connected any more");
        var itemNode = new JsonObject { ["id"] = item.Id, ["type"] = item.Type };
        if (item.Data is { } data) itemNode["data"] = JsonNode.Parse(data.GetRawText());
        if (item.Path is { } path) itemNode["path"] = path;
        if (item.IsFolder is { } folder) itemNode["isFolder"] = folder;
        if (item.Url is { } url) itemNode["url"] = url;
        if (item.Text is { } text) itemNode["text"] = text;
        if (instance.ProcessId is { } pid) AllowSetForegroundWindow((uint)pid);
        Touch(instance.Declaration.Id);
        Log.Info($"plugin {instance.Rpc.Name}: invoke {actionId}");

        var request = instance.Rpc.RequestAsync("invoke", new JsonObject
        {
            ["search"] = searchId,
            ["action"] = actionId,
            ["item"] = itemNode,
            ["modifiers"] = new JsonObject { ["shift"] = shift },
            ["query"] = query,
        }, TimeSpan.FromSeconds(30));
        if (await Task.WhenAny(request, Task.Delay(InvokeWait)) != request)
        {
            // Probably busy doing it: the launcher goes on as if it worked; a late failure is only logged.
            _ = request.ContinueWith(t =>
            {
                if (t.Exception?.InnerException is PluginRpcException e) Log.Info($"plugin {instance.Rpc.Name}: {actionId} failed late: {e.Message}");
            }, TaskScheduler.Default);
            return null;
        }
        try
        {
            var reply = await request;
            return reply.ValueKind == JsonValueKind.Object ? PluginParser.ParseWindow(reply, "focus") : null;
        }
        catch (PluginRpcException e)
        {
            Log.Info($"plugin {instance.Rpc.Name}: {actionId} failed ({e.Code}): {e.Message}");
            if (e.Code == PluginRpcException.ItemGone) ItemGone(row, searchId);
            throw new ActionFailedException($"{name}: {e.Message}");
        }
        catch (OperationCanceledException) { throw new ActionFailedException($"{name} disconnected"); }
        catch (TimeoutException) { return null; }
    }

    /// <summary>Asks the instance that sent <paramref name="row"/> for a picture of it (<c>preview</c>). Null when it has none,
    /// doesn't answer within <see cref="PreviewTimeout"/>, or sends something that isn't a valid picture; cancelling
    /// (the selection moved) sends <c>$/cancelRequest</c>.</summary>
    /// <param name="windowVisible">The item's window is on screen now, so the plugin may take a new picture of it.</param>
    public async Task<PreviewImage?> PreviewAsync(PluginRow row, string searchId, int maxWidth, bool windowVisible,
        CancellationToken cancel)
    {
        var instance = row.Instance;
        if (instance.Rpc.IsClosed || !IsEnabled(instance.Declaration.Id)) return null;
        var itemNode = new JsonObject { ["id"] = row.Item.Id, ["type"] = row.Item.Type };
        if (row.Item.Data is { } data) itemNode["data"] = JsonNode.Parse(data.GetRawText());
        try
        {
            var reply = await instance.Rpc.RequestAsync("preview", new JsonObject
            {
                ["search"] = searchId,
                ["item"] = itemNode,
                ["maxWidth"] = maxWidth,
                ["windowVisible"] = windowVisible,
            }, PreviewTimeout, cancel);
            var image = PluginParser.ParsePreviewReply(reply, out var problem);
            if (problem is not null) Log.Info($"plugin {instance.Rpc.Name}: preview ignored: {problem}");
            return image;
        }
        catch (PluginRpcException e) when (e.Code is PluginRpcException.Cancelled or PluginRpcException.ItemGone) { return null; }
        catch (PluginRpcException e) { Log.Info($"plugin {instance.Rpc.Name}: preview failed: {e.Message}"); return null; }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>The processes whose built-in <paramref name="builtin"/> rows a connected, switched-on plugin replaces
    /// (<c>supersedes</c> with <c>plugin.pid</c>).</summary>
    public IReadOnlySet<int> SupersededProcesses(string builtin)
    {
        var pids = new HashSet<int>();
        lock (_gate)
            foreach (var entry in _entries.Values)
                if (IsEnabled(entry.Id))
                    foreach (var instance in entry.Instances)
                        if (!instance.Rpc.IsClosed && instance.Declaration.Pid is { } pid && instance.Declaration.Supersedes?.Contains(builtin) == true)
                            pids.Add(pid);
        return pids;
    }

    /// <summary>Hides an item the plugin says is gone, until its next list.</summary>
    public void ItemGone(PluginRow row, string searchId)
    {
        lock (_gate)
        {
            if (!row.Instance.Lists.TryGetValue(searchId, out var list)) return;
            row.Instance.Lists[searchId] = list.Where(i => i.Id != row.Item.Id).ToList();
            _rows.Remove((row.Instance.Declaration.Id, searchId));
        }
        ResultsChanged?.Invoke();
    }

    /// <summary>For aliases: the title of a plugin item by its usage key, if it's listed now.</summary>
    public string? Describe(string usageKey)
    {
        if (!usageKey.StartsWith(PluginSearchProvider.KeyPrefix, StringComparison.Ordinal)) return null;
        foreach (var provider in SearchProviders())
            foreach (var row in Rows(provider.PluginId, provider.Search.Id))
                if (provider.UsageKey(row.Item) == usageKey) return row.Item.Title;
        return null;
    }

    /// <summary>Every plugin search's provider, joined to a built-in scope or not.</summary>
    private IEnumerable<PluginSearchProvider> SearchProviders() =>
        Providers.Select(p => p as PluginSearchProvider ?? (p as PluginScopeMember)?.Inner).OfType<PluginSearchProvider>();

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);

    // ---- settings and providers ----

    public bool IsEnabled(string pluginId) =>
        _settings?.Current.Plugins.GetValueOrDefault(pluginId)?.Enabled ?? true;

    private void OnSettingsChanged()
    {
        List<PluginEntry> entries;
        lock (_gate) entries = _entries.Values.ToList();
        foreach (var entry in entries)
        {
            bool on = IsEnabled(entry.Id);
            bool known = _lastEnabled.TryGetValue(entry.Id, out bool was);
            if (known && was == on) continue;
            _lastEnabled[entry.Id] = on;
            if (!known && on) continue; // first sight, on as it was
            Log.Info($"plugin {entry.Id}: switched {(on ? "on" : "off")}");
            List<PluginInstance> instances;
            lock (_gate)
            {
                instances = entry.Instances.ToList();
                if (!on) foreach (var i in instances) i.Lists.Clear();
                _rows.Clear();
            }
            foreach (var instance in instances) instance.Rpc.Notify("setEnabled", new JsonObject { ["enabled"] = on });
            if (entry.Runner is { } runner)
            {
                if (!on) runner.Stop("switched off");
                else
                {
                    runner.ResetCrashes();
                    if (entry.Manifest?.Resident == true) runner.Start();
                }
            }
        }
        RebuildProviders();
        PluginsChanged?.Invoke();
        ResultsChanged?.Invoke();
    }

    /// <summary>Rebuilds the providers: every search of every plugin that's on, with its prefix (the user's, else its
    /// own; a prefix already used goes to the plugin whose id sorts first) and its rows in All.</summary>
    private void RebuildProviders()
    {
        var list = new List<ISearchProvider>();
        var used = new Dictionary<char, string>();
        lock (_gate)
        {
            foreach (var entry in _entries.Values.OrderBy(e => e.Id, StringComparer.Ordinal))
            {
                bool on = IsEnabled(entry.Id);
                _lastEnabled.TryAdd(entry.Id, on);
                if (!on || entry.Declaration is not { } declaration) continue;
                var overrides = _settings?.Current.Plugins.GetValueOrDefault(entry.Id);
                foreach (var search in declaration.Searches)
                {
                    var own = overrides?.Searches.GetValueOrDefault(search.Id);
                    var key = $"{entry.Id}:{search.Id}";
                    if (!_providerCache.TryGetValue(key, out var provider))
                        _providerCache[key] = provider = new PluginSearchProvider(this, entry.Id, key);
                    // A search that joins a built-in scope has no prefix or section of its own.
                    if (search.Scope is { } joined && PluginParser.JoinableScopes.TryGetValue(joined, out var kind))
                    {
                        provider.Configure(declaration, search, null, 0);
                        if (!_memberCache.TryGetValue(key, out var member) || member.Kind != kind)
                            _memberCache[key] = member = new PluginScopeMember(provider, kind);
                        list.Add(member);
                        continue;
                    }
                    char? prefix = search.Prefix;
                    if (own?.Prefix is { } text) prefix = text.Length == 1 && PluginParser.IsAllowedPrefix(text[0]) ? text[0] : null;
                    if (prefix is { } p)
                    {
                        if (used.TryGetValue(p, out var other))
                        {
                            Log.Info($"plugin {entry.Id}: prefix '{p}' of '{search.Id}' is already used by {other}; it has none");
                            prefix = null;
                        }
                        else used[p] = $"{entry.Id}:{search.Id}";
                    }
                    provider.Configure(declaration, search, prefix, Math.Clamp(own?.SectionSize ?? search.SectionSize, 0, SectionSizes.Max));
                    list.Add(provider);
                }
            }
        }
        Volatile.Write(ref _providers, list);
    }

    /// <summary>Every plugin there is: connected, with a manifest, or with settings.</summary>
    public IReadOnlyList<PluginStatus> Statuses()
    {
        var statuses = new List<PluginStatus>();
        var prefixes = Providers.OfType<PluginSearchProvider>().ToDictionary(p => p.Key, p => p.ScopeInfo.Prefix);
        lock (_gate)
        {
            var ids = _entries.Keys.Concat(_settings?.Current.Plugins.Keys ?? Enumerable.Empty<string>()).Distinct().Order(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                var entry = _entries.GetValueOrDefault(id);
                var declaration = entry?.Declaration ?? entry?.LastDeclaration;
                bool on = IsEnabled(id);
                var overrides = _settings?.Current.Plugins.GetValueOrDefault(id);
                string state = entry switch
                {
                    null or { Instances.Count: 0, Manifest: null } => entry?.LastProblem ?? "not connected",
                    { Instances.Count: > 1 } e => $"connected · {e.Instances.Count} instances",
                    { Instances.Count: 1 } e => e.Instances[0].IsStdio ? "running" : "connected",
                    { Runner: { StoppedForCrashes: true } } => "stopped after 3 crashes; switch it off and on to try again",
                    _ => entry.LastProblem is { } problem && !problem.StartsWith("disconnected", StringComparison.Ordinal) ? problem : "not running",
                };
                if (!on) state = "off · " + state;
                if (entry?.QueryTimeouts >= 5) state += " · not answering";
                var searches = declaration?.Searches.Select(s =>
                {
                    var own = overrides?.Searches.GetValueOrDefault(s.Id);
                    return new PluginSearchStatus(s.Id, s.Title, s.Mode == PluginSearchMode.Push ? "push" : "query", s.Prefix,
                        prefixes.TryGetValue($"{id}:{s.Id}", out var p) ? p : own?.Prefix is { Length: 1 } t ? t[0] : s.Prefix,
                        own?.SectionSize ?? s.SectionSize, s.Scope);
                }).ToList() ?? [];
                var problems = new List<string>();
                if (entry?.ManifestError is { } me) problems.Add(me);
                if (entry is not null) problems.AddRange(entry.Warnings.Take(5));
                statuses.Add(new PluginStatus(id, declaration?.Name ?? id, declaration?.Version, on, state, searches, problems));
            }
            foreach (var (file, error) in _brokenManifests)
                statuses.Add(new PluginStatus(Path.GetFileName(Path.GetDirectoryName(file)!) + "\\" + Path.GetFileName(file),
                    Path.GetFileName(file), null, false, "manifest error", [], [error]));
        }
        return statuses;
    }

    /// <summary>The pipe command <c>plugins</c>: every plugin's state, in the log.</summary>
    public void LogStatus()
    {
        var statuses = Statuses();
        if (statuses.Count == 0) Log.Info("plugins: none");
        foreach (var s in statuses)
            Log.Info($"plugins: {s.Id} ({s.Name} {s.Version}) {s.State}; searches: " +
                string.Join(", ", s.Searches.Select(x => $"{x.Id} [{x.Mode}, prefix {x.Prefix?.ToString() ?? "none"}, {x.SectionSize} rows, " +
                    $"{(x.Mode == "push" ? Rows(s.Id, x.Id).Count + " items" : "query")}]")) +
                (s.Problems.Count > 0 ? "; problems: " + string.Join("; ", s.Problems) : ""));
    }

    // ---- stdio plugins and the manifest folder ----

    /// <summary>A stdio plugin is about to be needed: start it if it isn't running (and note the use, for the idle stop).</summary>
    public void Touch(string pluginId)
    {
        PluginRunner? runner;
        lock (_gate) runner = _entries.GetValueOrDefault(pluginId)?.Runner;
        if (runner is null) return;
        runner.LastUse = DateTime.UtcNow;
        if (!runner.IsRunning && IsEnabled(pluginId)) runner.Start();
    }

    private void StopIdleRunners()
    {
        List<PluginRunner> runners;
        lock (_gate) runners = _entries.Values.Select(e => e.Runner).OfType<PluginRunner>().ToList();
        foreach (var runner in runners)
            if (!runner.Manifest.Resident && runner.IsRunning && DateTime.UtcNow - runner.LastUse > TimeSpan.FromSeconds(runner.Manifest.IdleSeconds))
                runner.Stop($"idle for {runner.Manifest.IdleSeconds} s");
    }

    private void WatchManifests()
    {
        try
        {
            Directory.CreateDirectory(_manifestDir!);
            _rescan = new Timer(_ => ScanManifests(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(_manifestDir!)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
            };
            FileSystemEventHandler changed = (_, e) => { if (e.FullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Directory.Exists(e.FullPath) || !File.Exists(e.FullPath)) _rescan.Change(500, Timeout.Infinite); };
            _watcher.Changed += changed;
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (_, _) => _rescan.Change(500, Timeout.Infinite);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Error("plugins: watching the manifest folder", e); }
    }

    /// <summary>Reads <c>plugins\*.json</c> and <c>plugins\*\plugin.json</c>: adds, changes (restarting a running process)
    /// and removes stdio plugins. A broken manifest keeps its last good version.</summary>
    internal void ScanManifests()
    {
        if (_manifestDir is null || !Directory.Exists(_manifestDir)) return;
        var files = new List<string>();
        try
        {
            files.AddRange(Directory.EnumerateFiles(_manifestDir, "*.json"));
            foreach (var dir in Directory.EnumerateDirectories(_manifestDir))
                if (File.Exists(Path.Combine(dir, "plugin.json"))) files.Add(Path.Combine(dir, "plugin.json"));
        }
        catch (Exception e) { Log.Error("plugins: reading the manifest folder", e); return; }

        var toStop = new List<PluginRunner>();
        var toStart = new List<PluginRunner>();
        bool changed = false;
        lock (_gate)
        {
            var found = new Dictionary<string, PluginManifest>(StringComparer.Ordinal);
            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception) { if (_manifestFiles.TryGetValue(file, out var last)) found.TryAdd(last.Manifest.Declaration.Id, last.Manifest); continue; }
                PluginManifest? manifest;
                if (_manifestFiles.TryGetValue(file, out var known) && known.Text == text) manifest = known.Manifest;
                else
                {
                    var problems = new PluginProblems();
                    manifest = PluginParser.ParseManifest(file, text, problems);
                    if (manifest is null)
                    {
                        var error = $"{Path.GetFileName(file)}: {string.Join("; ", problems.Errors.Take(3))}";
                        Log.Info($"plugins: manifest {file} refused: {string.Join("; ", problems.Errors)}");
                        if (_manifestFiles.TryGetValue(file, out var good))
                        {
                            manifest = good.Manifest;
                            Entry(manifest.Declaration.Id).ManifestError = error + " (the last good version is in use)";
                        }
                        else { _brokenManifests[file] = error; changed = true; continue; }
                    }
                    else
                    {
                        _manifestFiles[file] = (text, manifest);
                        if (problems.Warnings.Count > 0) Log.Info($"plugins: manifest {file}: {string.Join("; ", problems.Warnings)}");
                        Entry(manifest.Declaration.Id).ManifestError = null;
                    }
                }
                _brokenManifests.Remove(file);
                if (!found.TryAdd(manifest.Declaration.Id, manifest))
                    Log.Info($"plugins: {file} has the same id as another manifest ({manifest.Declaration.Id}); ignored");
            }
            foreach (var file in _manifestFiles.Keys.Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList()) _manifestFiles.Remove(file);
            foreach (var file in _brokenManifests.Keys.Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList()) { _brokenManifests.Remove(file); changed = true; }

            foreach (var entry in _entries.Values.ToList())
            {
                found.TryGetValue(entry.Id, out var manifest);
                if (ReferenceEquals(manifest, entry.Manifest)) continue;
                changed = true;
                var old = entry.Runner;
                if (old is not null) { toStop.Add(old); entry.Runner = null; }
                entry.Manifest = manifest;
                if (manifest is not null)
                {
                    entry.Runner = new PluginRunner(this, manifest);
                    Log.Info($"plugins: manifest {manifest.File} ({manifest.Declaration.Id}) {(old is null ? "added" : "changed")}");
                    if (manifest.Resident || old?.IsRunning == true) toStart.Add(entry.Runner);
                }
                else Log.Info($"plugins: manifest for {entry.Id} removed");
            }
            foreach (var (id, manifest) in found)
            {
                if (_entries.ContainsKey(id)) continue;
                var entry = Entry(id);
                entry.Manifest = manifest;
                entry.Runner = new PluginRunner(this, manifest);
                Log.Info($"plugins: manifest {manifest.File} ({id}) added");
                if (manifest.Resident) toStart.Add(entry.Runner);
                changed = true;
            }
            foreach (var entry in _entries.Values.Where(e => e.Manifest is null && e.Instances.Count == 0 && e.Runner is null).ToList())
                _entries.Remove(entry.Id);
        }
        foreach (var runner in toStop) runner.Stop("its manifest changed");
        foreach (var runner in toStart) if (IsEnabled(runner.Manifest.Declaration.Id)) runner.Start();
        if (!changed) return;
        RebuildProviders();
        PluginsChanged?.Invoke();
    }

    /// <summary>Called by a runner whose process ended without being asked to.</summary>
    internal void RunnerChanged() => PluginsChanged?.Invoke();

    /// <summary>A query search got its answer.</summary>
    internal void RaiseResultsChanged() => ResultsChanged?.Invoke();

    // ---- lifetime ----

    /// <summary>Quitting: tells every plugin (<c>exit</c>), closes the connections and ends the stdio processes.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _watcher?.Dispose();
        _rescan?.Dispose();
        _idle?.Dispose();
        List<PluginInstance> instances;
        List<PluginRunner> runners;
        lock (_gate)
        {
            instances = _entries.Values.SelectMany(e => e.Instances).ToList();
            runners = _entries.Values.Select(e => e.Runner).OfType<PluginRunner>().ToList();
        }
        foreach (var instance in instances.Where(i => !i.IsStdio)) instance.Rpc.Notify("exit", null);
        foreach (var runner in runners) runner.Stop("the launcher is quitting", quick: true);
        Thread.Sleep(instances.Count > 0 ? 100 : 0);
        foreach (var instance in instances) instance.Rpc.Close(null);
    }

    // ---- one stdio plugin's process ----

    internal sealed class PluginRunner(PluginHost host, PluginManifest manifest)
    {
        private readonly Lock _gate = new();
        private System.Diagnostics.Process? _process;
        private PluginConnection? _connection;
        private readonly List<DateTime> _crashes = [];
        private bool _stopping;
        private int _stderrLines;
        private DateTime _stderrWindow;

        public PluginManifest Manifest => manifest;
        public DateTime LastUse { get; set; } = DateTime.UtcNow;
        public bool StoppedForCrashes { get; private set; }
        public bool IsRunning { get { lock (_gate) return _process is { HasExited: false }; } }

        public void ResetCrashes()
        {
            lock (_gate) { _crashes.Clear(); StoppedForCrashes = false; }
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_process is { HasExited: false } || StoppedForCrashes) return;
                _stopping = false;
                var info = new System.Diagnostics.ProcessStartInfo(manifest.Command)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = manifest.WorkingDirectory,
                    StandardErrorEncoding = System.Text.Encoding.UTF8,
                };
                foreach (var arg in manifest.Args) info.ArgumentList.Add(arg);
                foreach (var (name, value) in manifest.Environment) info.Environment[name] = value;
                System.Diagnostics.Process process;
                try { process = System.Diagnostics.Process.Start(info)!; }
                catch (Exception e)
                {
                    Log.Info($"plugin {manifest.Declaration.Id}: can't start {manifest.Command}: {e.Message}");
                    lock (host._gate) host.Entry(manifest.Declaration.Id).LastProblem = $"can't start {Path.GetFileName(manifest.Command)}: {e.Message}";
                    RecordCrash();
                    host.RunnerChanged();
                    return;
                }
                JobObject.Add(process);
                _process = process;
                process.EnableRaisingEvents = true;
                process.ErrorDataReceived += (_, e) => Stderr(e.Data);
                process.BeginErrorReadLine();
                process.Exited += (_, _) => Exited(process);
                var connection = _connection = new PluginConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream,
                    $"stdio {manifest.Declaration.Id}");
                Log.Info($"plugin {manifest.Declaration.Id}: started {Path.GetFileName(manifest.Command)} (pid {process.Id})");
                LastUse = DateTime.UtcNow;
                host.Attach(connection, manifest, process.Id);
            }
        }

        private void Stderr(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            var now = DateTime.UtcNow;
            if (now - _stderrWindow > TimeSpan.FromMinutes(1)) { _stderrWindow = now; _stderrLines = 0; }
            if (++_stderrLines <= LogLinesPerMinute) Log.Info($"plugin {manifest.Declaration.Id} (stderr): {PluginParser.Cut(line, 1000)}");
        }

        private void Exited(System.Diagnostics.Process process)
        {
            bool expected;
            lock (_gate)
            {
                if (!ReferenceEquals(process, _process)) return;
                expected = _stopping;
                _process = null;
            }
            _connection?.Close(expected ? null : $"its process exited (code {SafeExitCode(process)})");
            if (expected) return;
            RecordCrash();
            host.RunnerChanged();
        }

        private void RecordCrash()
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                _crashes.Add(now);
                _crashes.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
                if (_crashes.Count >= 3 && !StoppedForCrashes)
                {
                    StoppedForCrashes = true;
                    Log.Info($"plugin {manifest.Declaration.Id}: 3 unexpected exits within 10 minutes; not started again until its manifest changes or it's switched off and on");
                }
            }
        }

        private static string SafeExitCode(System.Diagnostics.Process p)
        {
            try { return p.ExitCode.ToString(); } catch (Exception) { return "?"; }
        }

        /// <summary>Asks it to finish (<c>shutdown</c>, then <c>exit</c>), and ends the process if it doesn't.</summary>
        public void Stop(string why, bool quick = false)
        {
            System.Diagnostics.Process? process;
            PluginConnection? connection;
            lock (_gate)
            {
                process = _process;
                connection = _connection;
                if (process is null) return;
                _stopping = true;
            }
            Log.Info($"plugin {manifest.Declaration.Id}: stopping ({why})");
            if (quick)
            {
                connection?.Notify("exit", null);
                Kill(process, TimeSpan.FromMilliseconds(200));
                return;
            }
            Background.Run("plugin stop", async () =>
            {
                if (connection is { IsClosed: false })
                {
                    try { await connection.RequestAsync("shutdown", null, TimeSpan.FromSeconds(2)); }
                    catch (Exception) { /* ending it anyway */ }
                    connection.Notify("exit", null);
                }
                Kill(process, TimeSpan.FromSeconds(2));
            });
        }

        private static void Kill(System.Diagnostics.Process process, TimeSpan grace)
        {
            try
            {
                if (!process.WaitForExit(grace)) process.Kill(entireProcessTree: true);
            }
            catch (Exception) { /* already gone */ }
        }
    }
}

/// <summary>A job object that ends the stdio plugins with the launcher (even when it's killed). Processes they start
/// themselves (an editor they open) break away and stay.</summary>
internal static class JobObject
{
    private static readonly Lazy<IntPtr> Handle = new(Create);

    public static void Add(System.Diagnostics.Process process)
    {
        try
        {
            if (Handle.Value != IntPtr.Zero) AssignProcessToJobObject(Handle.Value, process.Handle);
        }
        catch (Exception e) { Log.Info($"plugins: job object: {e.Message}"); }
    }

    private static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK;
        if (!SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            Log.Info($"plugins: job object limits failed ({Marshal.GetLastWin32Error()})");
        return job;
    }

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000, JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
