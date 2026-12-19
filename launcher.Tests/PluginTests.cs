using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary>A plugin on the other end of the plugin pipe, as a test drives it: one JSON message per line.</summary>
internal sealed class FakePlugin : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly List<JsonElement> _received = [];
    private readonly SemaphoreSlim _arrived = new(0);
    private readonly Task _reading;

    private FakePlugin(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false));
        _reading = Task.Run(async () =>
        {
            try
            {
                while (await _reader.ReadLineAsync() is { } line)
                {
                    lock (_received) _received.Add(JsonDocument.Parse(line).RootElement.Clone());
                    _arrived.Release();
                }
            }
            catch (Exception e) { Error = e.Message; }
            Closed = true;
            _arrived.Release();
        });
    }

    public string? Error { get; private set; }

    public bool Closed { get; private set; }

    /// <summary>Requests from the launcher that the test answers itself (invoke, search).</summary>
    public Func<JsonElement, JsonNode?>? OnRequest { get; set; }

    public static async Task<FakePlugin> ConnectAsync(string pipe)
    {
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        return new FakePlugin(client);
    }

    public async Task SendRawAsync(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await _pipe.WriteAsync(bytes);
        await _pipe.FlushAsync();
    }

    public Task SendAsync(JsonObject message)
    {
        message["jsonrpc"] = "2.0";
        return SendRawAsync(message.ToJsonString());
    }

    /// <summary>The next message matching <paramref name="match"/>, waiting up to 5 s; requests are answered with
    /// <see cref="OnRequest"/> on the way.</summary>
    public async Task<JsonElement> ExpectAsync(Func<JsonElement, bool> match, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        int seen = 0;
        while (true)
        {
            JsonElement[] snapshot;
            lock (_received) snapshot = [.. _received];
            for (; seen < snapshot.Length; seen++)
            {
                var m = snapshot[seen];
                if (match(m)) { lock (_received) _received.Remove(m); return m; }
            }
            if (Closed) throw new InvalidOperationException($"the launcher closed the connection {Error}");
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException("no matching message");
            await _arrived.WaitAsync(left);
        }
    }

    public Task<JsonElement> ReplyAsync(long id) => ExpectAsync(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number
        && i.GetInt64() == id && !m.TryGetProperty("method", out _));

    public static Task<JsonElement> Method(FakePlugin p, string method) =>
        p.ExpectAsync(m => m.TryGetProperty("method", out var x) && x.GetString() == method);

    /// <summary>Sends initialize and returns the reply.</summary>
    public async Task<JsonElement> InitializeAsync(string declaration)
    {
        await SendRawAsync($$$"""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{{{JsonNode.Parse(declaration)!.ToJsonString()}}}}""");
        return await ReplyAsync(1);
    }

    public Task PushAsync(string search, string items) =>
        SendRawAsync($$$"""{"jsonrpc":"2.0","method":"results/set","params":{"search":"{{{search}}}","items":{{{JsonNode.Parse(items)!.ToJsonString()}}}}}""");

    /// <summary>Answers the launcher's requests with <see cref="OnRequest"/> until disposed.</summary>
    public void AnswerRequests() => _ = Task.Run(async () =>
    {
        while (!Closed)
        {
            JsonElement request;
            try { request = await ExpectAsync(m => m.TryGetProperty("method", out var x) && m.TryGetProperty("id", out _) && x.GetString() is "invoke" or "search" or "preview", 60_000); }
            catch (Exception) { return; }
            var reply = OnRequest?.Invoke(request);
            var id = JsonNode.Parse(request.GetProperty("id").GetRawText());
            if (reply is JsonObject { } error && error.ContainsKey("code"))
                await SendAsync(new JsonObject { ["id"] = id, ["error"] = reply });
            else if (reply is not null)
                await SendAsync(new JsonObject { ["id"] = id, ["result"] = reply });
        }
    });

    public async ValueTask DisposeAsync()
    {
        await _pipe.DisposeAsync();
        try { await _reading.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { /* gone */ }
    }
}

public sealed class PluginTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _pipe = "GlazeLauncher.Plugins.Test." + Guid.NewGuid().ToString("N");
    private readonly SettingsStore _settings;
    private readonly PluginHost _host;
    private readonly Dictionary<string, WindowProfile> _profiles = [];

    public PluginTests()
    {
        _settings = TestData.Settings(_dir);
        var services = PluginServices.None with { ProfileForWindow = window => _profiles.GetValueOrDefault(window.Id, WindowProfile.Unknown) };
        _host = new PluginHost(_settings, services, pipeName: _pipe) { InitializeTimeout = TimeSpan.FromMilliseconds(700) };
        _host.Start();
    }

    public void Dispose()
    {
        _host.Dispose();
        _settings.Dispose();
        _dir.Dispose();
    }

    private const string VsCode = """
        {"protocolVersion":1,
         "plugin":{"id":"vscode","name":"VS Code","version":"0.1.0","instance":"repo-a"},
         "searches":[
           {"id":"tabs","title":"VS Code tabs","chip":"VS Code","prefix":"{","mode":"push","types":["tab"],"sectionSize":3},
           {"id":"recent","title":"VS Code recent","mode":"push","sectionSize":2,"shared":true}],
         "types":[
           {"id":"tab","extends":"path","default":"focus",
            "actions":[{"id":"focus","title":"Focus tab","focusWindow":true},
                       {"id":"close","title":"Close tab","shortcut":"Ctrl+W","closesLauncher":false,"countsAsUse":false},
                       {"id":"reveal","title":"Reveal","shortcut":"Ctrl+Enter"}],
            "builtins":["path.copyPath","path.openLocation","path.terminal"]},
           {"id":"folder","extends":"path"}]}
        """;

    private static string Tabs(params string[] names) => "[" + string.Join(",", names.Select(n =>
        $$"""{"id":"{{n}}","type":"tab","title":"{{n}}","subtitle":"src","path":"C:\\src\\{{n}}","isFolder":false}""")) + "]";

    private static async Task Until(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    private SearchEngine Engine() =>
        new([], TestData.Usage(_dir), TestData.Aliases(_settings), _settings, () => _host.Providers);

    private static List<string> Titles(IEnumerable<ResultItem> rows) => rows.Select(r => r.Title).ToList();

    // ---- declarations and items ----

    [Fact]
    public void Declaration_parses_searches_types_and_actions_and_warns_about_what_it_drops()
    {
        var problems = new PluginProblems();
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse("""
            {"protocolVersion":1,"plugin":{"id":"notes","name":"Notes"},
             "searches":[{"id":"all","title":"Notes","prefix":">","mode":"query"},{"id":"bad","title":"x","mode":"pull"}],
             "types":[{"id":"note","extends":"text","default":"text.copy",
                       "actions":[{"id":"open","title":"Open note","shortcut":"Ctrl+K"},{"id":"pin","title":"Pin","shortcut":"Ctrl+Shift+Enter","confirm":true}],
                       "builtins":["text.copy","path.open"]}]}
            """).RootElement, problems)!;

        Assert.Empty(problems.Errors);
        var search = Assert.Single(d.Searches);
        Assert.Equal(PluginSearchMode.Query, search.Mode);
        Assert.Null(search.Prefix);                       // '>' is the launcher's Commands prefix
        var type = Assert.Single(d.Types);
        Assert.Equal(PluginBase.Text, type.Extends);
        Assert.Equal(["text.copy"], type.Builtins);       // path.open isn't a text built-in
        Assert.Equal("text.copy", type.Default);
        Assert.Null(type.Actions[0].Shortcut);            // Ctrl+K opens the action list
        Assert.Equal(new KeyChord(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift), type.Actions[1].Shortcut);
        Assert.True(type.Actions[1].Confirm);
        Assert.Equal(4, problems.Warnings.Count);         // prefix, mode, builtin, shortcut
    }

    [Fact]
    public void Actions_may_give_a_detail_a_Shift_variant_and_url_items_keep_their_windows_actions()
    {
        var problems = new PluginProblems();
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse("""
            {"protocolVersion":1,"plugin":{"id":"notes","name":"Notes"},
             "searches":[{"id":"all","title":"Notes","mode":"push"}],
             "types":[{"id":"tab","extends":"url","builtins":["url.copy"],
                       "actions":[{"id":"switch","title":"Switch to tab","detail":"in its window","shifted":"split"},
                                  {"id":"split","title":"Open beside"},{"id":"self","title":"Self","shifted":"self"}]},
                      {"id":"quiet","extends":"url","windowActions":false}]}
            """).RootElement, problems)!;
        var tab = d.Types[0];
        Assert.Equal(("in its window", "split"), (tab.Actions[0].Detail, tab.Actions[0].Shifted));
        Assert.Null(tab.Actions[2].Shifted);              // not another action: ignored, with a warning
        Assert.Single(problems.Warnings);
        Assert.True(tab.WindowActions);
        Assert.False(d.Types[1].WindowActions);

        var window = TestData.Window("Docs", "msedge", "12");
        var wm = TestData.Snapshot(window);
        var services = new PluginServices(TestData.Actions(_dir), null, () => IntPtr.Zero, null);
        var item = new PluginItem("1", "tab", "Docs", "", [], null, "", null, new WindowRef(window.Handle, null, null, null), null, null,
            null, null, "https://docs.example.com", null);
        // The extension lists only url.copy as built-ins; the window's actions still come (they're not "built-ins" of url).
        var moves = PluginActions.WindowBuiltins(tab, item, new ActionContext(wm, null), services).Select(a => a.Action.Id).ToList();
        Assert.Equal(["tab.bringHere", "tab.moveTo"], moves);
        using var usage = TestData.Usage(_dir);
        using var preferences = TestData.Settings(_dir);
        var engine = new SearchEngine([], usage, TestData.Aliases(preferences), preferences) { Launcher = services.Actions };
        var row = new ResultItem
        {
            Id = "docs", Title = "Docs", UsageKey = "tab:docs", Kind = ResultKind.Tab,
            Actions = ctx => PluginActions.WindowBuiltins(tab, item, ctx, services).Select(pair => pair.Action).ToList(),
        };
        var target = engine.ActionsFor(row, new(wm, "13"))[0];
        Assert.Equal("tab.moveToTarget", target.Id);
        Assert.Equal("13", target.Shifted?.UsageWorkspace);
        Assert.Equal("window.free", engine.ActionsFor(row, new(wm, null) { FreeWorkspace = true })[0].Id);
        Assert.Empty(PluginActions.WindowBuiltins(d.Types[1], item, new ActionContext(wm, null), services));
        Assert.Empty(PluginActions.WindowBuiltins(tab, item with { Window = null }, new ActionContext(wm, null), services));
    }

    [Theory]
    [InlineData("""{"protocolVersion":1,"plugin":{"id":"X","name":"x"},"searches":[{"id":"a","title":"A","mode":"push"}]}""")]
    [InlineData("""{"protocolVersion":1,"plugin":{"id":"ok","name":""},"searches":[{"id":"a","title":"A","mode":"push"}]}""")]
    [InlineData("""{"protocolVersion":1,"plugin":{"id":"ok","name":"x"}}""")]
    [InlineData("""{"plugin":{"id":"ok","name":"x"},"searches":[{"id":"a","title":"A","mode":"push"}]}""")]
    public void Declaration_without_a_valid_id_name_search_or_version_is_refused(string json)
    {
        var problems = new PluginProblems();
        Assert.Null(PluginParser.ParseDeclaration(JsonDocument.Parse(json).RootElement, problems));
        Assert.NotEmpty(problems.Errors);
    }

    private const string Browser = """
        {"protocolVersion":1,"plugin":{"id":"browser","name":"Edge","instance":"Work","pid":4242},
         "supersedes":["browserTabs","files"],
         "searches":[{"id":"tabs","title":"Edge tabs","mode":"push"}],
         "types":[{"id":"tab","extends":"url","actions":[{"id":"switch","title":"Switch to tab"}]}]}
        """;

    [Fact]
    public void A_plugin_may_supersede_the_built_in_browser_tabs_for_its_own_process()
    {
        var problems = new PluginProblems();
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse(Browser).RootElement, problems)!;
        Assert.Equal(["browserTabs"], d.Supersedes);
        Assert.Contains(problems.Warnings, w => w.Contains("'files'"));

        // Without plugin.pid there is no process to replace.
        problems = new PluginProblems();
        d = PluginParser.ParseDeclaration(JsonDocument.Parse(Browser.Replace(""","pid":4242""", "")).RootElement, problems)!;
        Assert.Null(d.Supersedes);
        Assert.Contains(problems.Warnings, w => w.Contains("needs plugin.pid"));
    }

    [Fact]
    public void Items_carry_their_preview_hint()
    {
        var problems = new PluginProblems();
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse(Browser).RootElement, problems)!;
        var items = PluginParser.ParseItems(JsonDocument.Parse("""
            [{"id":"1","type":"tab","title":"a","url":"https://a.example/","preview":{"capturedAt":1700000000000,"front":true}},
             {"id":"2","type":"tab","title":"b","url":"https://b.example/","preview":{}},
             {"id":"3","type":"tab","title":"c","url":"https://c.example/","preview":{"capturedAt":"soon"}},
             {"id":"4","type":"tab","title":"d","url":"https://d.example/"}]
            """).RootElement, d, d.Searches[0], 100, out _, []);

        Assert.Equal(new PluginPreview(1700000000000, true), items[0].Preview);
        Assert.Equal(new PluginPreview(null, false), items[1].Preview);
        Assert.Equal(new PluginPreview(null, false), items[2].Preview);
        Assert.Null(items[3].Preview);
    }

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0];

    private static JsonElement Reply(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void A_preview_reply_must_be_a_small_png_or_jpeg_data_url()
    {
        var jpeg = PluginParser.ParsePreviewReply(Reply($$"""{"image":"data:image/jpeg;base64,{{Convert.ToBase64String(Jpeg)}}","capturedAt":123}"""), out var problem);
        Assert.Null(problem);
        Assert.Equal(Jpeg, jpeg!.Bytes);
        Assert.Equal(123, jpeg.CapturedAt);
        Assert.Equal(Png, PluginParser.ParsePreviewReply(Reply($$"""{"image":"data:image/png;base64,{{Convert.ToBase64String(Png)}}"}"""), out _)!.Bytes);

        Assert.Null(PluginParser.ParsePreviewReply(Reply("""{"image":null}"""), out problem));
        Assert.Null(problem);
        Assert.Null(PluginParser.ParsePreviewReply(Reply($$"""{"image":"data:image/svg+xml;base64,{{Convert.ToBase64String(Png)}}"}"""), out problem));
        Assert.Contains("PNG or JPEG data URL", problem);
        Assert.Null(PluginParser.ParsePreviewReply(Reply("""{"image":"data:image/png;base64,***"}"""), out problem));
        Assert.Contains("base64", problem);
        // The bytes must be what the type says.
        Assert.Null(PluginParser.ParsePreviewReply(Reply($$"""{"image":"data:image/png;base64,{{Convert.ToBase64String("<svg/>"u8.ToArray())}}"}"""), out problem));
        Assert.Contains("isn't a PNG or JPEG", problem);
        var big = new byte[PluginParser.MaxPreviewBytes + 10];
        Jpeg.CopyTo(big, 0);
        Assert.Null(PluginParser.ParsePreviewReply(Reply($$"""{"image":"data:image/jpeg;base64,{{Convert.ToBase64String(big)}}"}"""), out problem));
        Assert.Contains("larger than", problem);
    }

    [Fact]
    public async Task Preview_asks_the_instance_that_sent_the_item_and_superseding_lasts_while_it_is_connected()
    {
        var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(Browser);
        await plugin.PushAsync("tabs", """[{"id":"7","type":"tab","title":"Plan","url":"https://plan.example/","data":{"tab":7},"preview":{"capturedAt":5}}]""");
        await Until(() => _host.Rows("browser", "tabs").Count == 1);
        Assert.Equal([4242], _host.SupersededProcesses(PluginParser.BrowserTabsBuiltin));

        JsonElement? asked = null;
        plugin.OnRequest = request =>
        {
            asked = request;
            return new JsonObject { ["image"] = "data:image/jpeg;base64," + Convert.ToBase64String(Jpeg), ["capturedAt"] = 5 };
        };
        plugin.AnswerRequests();
        var image = await _host.PreviewAsync(_host.Rows("browser", "tabs")[0], "tabs", 640, windowVisible: true, CancellationToken.None);

        Assert.Equal(Jpeg, image!.Bytes);
        var p = asked!.Value.GetProperty("params");
        Assert.Equal("preview", asked.Value.GetProperty("method").GetString());
        Assert.Equal("7", p.GetProperty("item").GetProperty("id").GetString());
        Assert.Equal(7, p.GetProperty("item").GetProperty("data").GetProperty("tab").GetInt32());
        Assert.Equal(640, p.GetProperty("maxWidth").GetInt32());
        Assert.True(p.GetProperty("windowVisible").GetBoolean());

        // Switched off, or gone: the built-in rows come back.
        Assert.True(_settings.Update(s => s.Plugins["browser"] = new PluginSettings { Enabled = false }));
        Assert.Empty(_host.SupersededProcesses(PluginParser.BrowserTabsBuiltin));
        Assert.True(_settings.Update(s => s.Plugins["browser"].Enabled = true));
        Assert.Equal([4242], _host.SupersededProcesses(PluginParser.BrowserTabsBuiltin));
        await plugin.DisposeAsync();
        await Until(() => _host.SupersededProcesses(PluginParser.BrowserTabsBuiltin).Count == 0);
    }

    [Fact]
    public async Task A_preview_the_launcher_stops_waiting_for_is_cancelled()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(Browser);
        await plugin.PushAsync("tabs", """[{"id":"7","type":"tab","title":"Plan","url":"https://plan.example/","preview":{}}]""");
        await Until(() => _host.Rows("browser", "tabs").Count == 1);
        using var cancel = new CancellationTokenSource();

        var preview = _host.PreviewAsync(_host.Rows("browser", "tabs")[0], "tabs", 640, false, cancel.Token);
        var request = await FakePlugin.Method(plugin, "preview");
        cancel.Cancel();

        Assert.Null(await preview);
        var cancelled = await FakePlugin.Method(plugin, "$/cancelRequest");
        Assert.Equal(request.GetProperty("id").GetInt64(), cancelled.GetProperty("params").GetProperty("id").GetInt64());
    }

    [Fact]
    public void Items_are_checked_one_by_one()
    {
        var problems = new PluginProblems();
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse(VsCode).RootElement, problems)! with { UrlSchemes = ["vscode"] };
        var json = JsonDocument.Parse("""
            [{"id":"a","type":"tab","title":"a.cs","path":"C:\\src\\a.cs"},
             {"id":"a","type":"tab","title":"again"},
             {"id":"b","type":"nope","title":"b"},
             {"id":"c","type":"tab"},
             {"id":"d","type":"tab","title":"line\none","path":"\\\\?\\C:\\x","url":"javascript:alert(1)","badge":"0123456789abcdef"},
             {"id":"e","type":"url","title":"site","url":"vscode://file/x"},
             {"id":"f","type":"url","title":"bad","url":"ms-settings:display"}]
            """).RootElement;
        var reasons = new List<string>();
        var items = PluginParser.ParseItems(json, d, d.Searches[1], 100, out int dropped, reasons);

        Assert.Equal(["a", "d", "e", "f"], items.Select(i => i.Id));
        Assert.Equal(3, dropped);
        var item = items[1];
        Assert.Equal("line one", item.Title);
        Assert.Null(item.Path);                            // a device path isn't a path
        Assert.Null(item.Url);
        Assert.Equal(12, item.Badge.Length);
        Assert.Equal("vscode://file/x", items[2].Url);     // a declared scheme
        Assert.Null(items[3].Url);                         // not declared
        Assert.Single(PluginParser.ParseItems(json, d, d.Searches[0], 1, out dropped, []));
        Assert.Equal(6, dropped);
    }

    [Theory]
    [InlineData("Ctrl+Enter", true)]
    [InlineData("Shift+Enter", true)]
    [InlineData("Ctrl+Delete", true)]
    [InlineData("Ctrl+E", true)]
    [InlineData("Enter", false)]
    [InlineData("Ctrl+J", false)]
    [InlineData("Ctrl+U", false)]
    [InlineData("Ctrl+1", false)]
    [InlineData("Alt+E", false)]
    public void Only_free_shortcuts_are_allowed(string text, bool allowed) =>
        Assert.Equal(allowed, PluginParser.ParseShortcut(text) is not null);

    // ---- the connection ----

    [Fact]
    public async Task Connection_reads_crlf_and_bom_and_closes_after_ten_bad_lines()
    {
        var (server, client) = await PipePair();
        var received = new List<string>();
        string? closed = "open";
        var connection = new PluginConnection(server, server, "test") { Received = (m, _, _) => { lock (received) received.Add(m); return Task.CompletedTask; } };
        connection.Closed += reason => closed = reason;
        connection.Start();
        await Write(client, "\uFEFF{\"jsonrpc\":\"2.0\",\"method\":\"a\"}\r\n{\"jsonrpc\":\"2.0\",\"method\":\"b\"}\n\n");
        await Until(() => { lock (received) return received.Count == 2; });
        Assert.Equal(["a", "b"], received);

        for (int i = 0; i < 10; i++) await Write(client, "not json\n");
        await Until(() => connection.IsClosed);
        Assert.Contains("invalid messages", closed);
    }

    [Fact]
    public async Task Connection_closes_on_a_line_over_the_limit()
    {
        var (server, client) = await PipePair();
        var connection = new PluginConnection(server, server, "test", maxMessageBytes: 1000);
        connection.Start();
        await Write(client, "{\"jsonrpc\":\"2.0\",\"method\":\"x\",\"params\":\"" + new string('a', 5000));
        await Until(() => connection.IsClosed);
        Assert.Contains("larger", connection.CloseReason);
    }

    [Fact]
    public async Task Request_times_out_and_cancels()
    {
        var (server, client) = await PipePair();
        var connection = new PluginConnection(server, server, "test");
        connection.Start();
        var reader = new StreamReader(client);
        var thrown = await Record.ExceptionAsync(() => connection.RequestAsync("search", null, TimeSpan.FromMilliseconds(100)));
        Assert.True(thrown is TimeoutException, $"{thrown?.GetType().Name}; closed: {connection.IsClosed} ({connection.CloseReason})");
        Assert.Contains("\"method\":\"search\"", await reader.ReadLineAsync());
        Assert.Contains("$/cancelRequest", await reader.ReadLineAsync());
    }

    private static async Task<(NamedPipeServerStream Server, NamedPipeClientStream Client)> PipePair()
    {
        var name = "GlazeLauncher.Test." + Guid.NewGuid().ToString("N");
        var server = PluginHost.CreatePipe(name);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(3000));
        return (server, client);
    }

    private static async Task Write(Stream s, string text)
    {
        await s.WriteAsync(Encoding.UTF8.GetBytes(text));
        await s.FlushAsync();
    }

    // ---- malformed messages (untrusted input) ----

    private static async Task<(PluginConnection Connection, NamedPipeClientStream Client, StreamReader Reader, List<string> Received)> Opened(
        int maxMessageBytes = PluginParser.MaxMessageBytes)
    {
        var (server, client) = await PipePair();
        var received = new List<string>();
        var connection = new PluginConnection(server, server, "test", maxMessageBytes)
        {
            Received = (m, _, _) => { lock (received) received.Add(m); return Task.CompletedTask; },
        };
        connection.Start();
        return (connection, client, new StreamReader(client), received);
    }

    [Fact]
    public async Task A_truncated_line_is_one_bad_line_and_a_frame_cut_off_by_the_end_is_dropped()
    {
        var (connection, client, _, received) = await Opened();
        await Write(client, "{\"jsonrpc\":\"2.0\",\"method\":\n{\"jsonrpc\":\"2.0\",\"method\":\"ok\"}\n");
        await Until(() => { lock (received) return received.Count == 1; });
        Assert.Equal(["ok"], received);
        Assert.False(connection.IsClosed);

        // The plugin dies in the middle of a message: the half is never handled, the connection ends quietly.
        await Write(client, "{\"jsonrpc\":\"2.0\",\"method\":\"half");
        await client.DisposeAsync();
        await Until(() => connection.IsClosed);
        Assert.Null(connection.CloseReason);
        Assert.Equal(["ok"], received);
    }

    [Fact]
    public async Task A_whole_line_over_the_limit_is_refused_even_when_it_arrives_at_once()
    {
        var (connection, client, _, received) = await Opened(maxMessageBytes: 1000);
        await Write(client, "{\"jsonrpc\":\"2.0\",\"method\":\"big\",\"params\":\"" + new string('a', 5000) + "\"}\n");
        await Until(() => connection.IsClosed);
        Assert.Equal("a message is larger than 1000 bytes", connection.CloseReason);
        Assert.Empty(received);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":{"n":1},"method":"initialize"}""", "null")]
    [InlineData("""{"jsonrpc":"2.0","id":true,"method":"results/set"}""", "null")]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":42}""", "5")]
    [InlineData("""{"jsonrpc":"2.0","method":["log"]}""", "null")]
    public async Task A_wrong_typed_id_or_method_is_an_invalid_request_not_a_notification(string line, string replyId)
    {
        var (connection, client, reader, received) = await Opened();
        await Write(client, line + "\n");
        var reply = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!).RootElement;
        Assert.Equal(PluginRpcException.InvalidRequest, reply.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(replyId, reply.GetProperty("id").GetRawText());
        Assert.Empty(received);
        Assert.False(connection.IsClosed);
    }

    [Fact]
    public async Task Wrong_typed_and_duplicate_replies_fail_the_request_or_are_ignored_without_closing()
    {
        var (connection, client, reader, _) = await Opened();
        async Task<long> Asked() =>
            JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!).RootElement.GetProperty("id").GetInt64();

        // An error that is a bare string.
        var first = connection.RequestAsync("invoke", null, TimeSpan.FromSeconds(5));
        await Write(client, $$"""{"jsonrpc":"2.0","id":{{await Asked()}},"error":"boom"}""" + "\n");
        var thrown = await Assert.ThrowsAsync<PluginRpcException>(() => first);
        Assert.Equal("boom", thrown.Message);

        // An error whose code isn't a number (this used to end the connection).
        var second = connection.RequestAsync("invoke", null, TimeSpan.FromSeconds(5));
        long id = await Asked();
        await Write(client, $$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":"x","message":"bad"}}""" + "\n");
        thrown = await Assert.ThrowsAsync<PluginRpcException>(() => second);
        Assert.Equal(PluginRpcException.InternalError, thrown.Code);

        // The same reply twice, and a reply to nothing: ignored; the next request still works.
        await Write(client, $$$"""{"jsonrpc":"2.0","id":{{{id}}},"result":{}}""" + "\n" + """{"jsonrpc":"2.0","id":999,"result":{}}""" + "\n");
        var third = connection.RequestAsync("search", null, TimeSpan.FromSeconds(5));
        await Write(client, $$$"""{"jsonrpc":"2.0","id":{{{await Asked()}}},"result":{"items":[]}}""" + "\n");
        Assert.Equal(JsonValueKind.Array, (await third).GetProperty("items").ValueKind);
        Assert.False(connection.IsClosed);
    }

    [Fact]
    public async Task Malformed_initialize_and_pushes_from_a_plugin_are_answered_or_dropped_item_by_item()
    {
        // A protocol version that is a string: refused at once, not left waiting for the initialize timeout.
        await using (var stringVersion = await FakePlugin.ConnectAsync(_pipe))
        {
            var refused = await stringVersion.InitializeAsync("""{"protocolVersion":"1","plugin":{"id":"xx","name":"x"}}""");
            Assert.Equal(PluginRpcException.UnsupportedVersion, refused.GetProperty("error").GetProperty("code").GetInt32());
        }

        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(VsCode);
        // initialize again with the same id: an error reply, still connected.
        var again = await plugin.InitializeAsync(VsCode);
        Assert.Equal(PluginRpcException.InvalidRequest, again.GetProperty("error").GetProperty("code").GetInt32());

        // Wrong-typed params and items: ignored without a reply (they're notifications), the connection stays.
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"results/set","params":"tabs"}""");
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"results/set","params":{"search":"tabs","items":{"id":"a"}}}""");
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"results/set","params":{"search":7,"items":[]}}""");
        // One bad item (a highlight that isn't numbers, used to drop the whole list) and a duplicate id: only those go.
        await plugin.PushAsync("tabs", """
            [{"id":"a","type":"tab","title":"alpha.cs","highlight":[["x",1]]},
             {"id":"a","type":"tab","title":"alpha again"},
             {"id":"b","type":"tab","title":"beta.cs","highlight":[[0,2]],"keywords":"not a list","isFolder":"no"},
             {"id":"c","type":"tab","title":7},
             {"id":"d","type":"tab","title":"delta.cs","window":"nope","icon":42,"data":{"deep":[1,2,3]}}]
            """);
        await Until(() => _host.Rows("vscode", "tabs").Count > 0);
        Assert.Equal(["alpha.cs", "beta.cs", "delta.cs"], _host.Rows("vscode", "tabs").Select(r => r.Item.Title));
        Assert.False(plugin.Closed);
    }

    // ---- the host ----

    [Fact]
    public async Task A_plugin_connects_pushes_and_its_items_are_searched_like_any_other()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        var reply = await plugin.InitializeAsync(VsCode);
        Assert.False(reply.TryGetProperty("error", out var error), error.ToString());
        Assert.Equal(1, reply.GetProperty("result").GetProperty("protocolVersion").GetInt32());

        await plugin.PushAsync("tabs", Tabs("main.ts", "app.cs", "readme.md"));
        var engine = Engine();
        await Until(() => Titles(engine.Search(Query.Parse("main"), TestData.Snapshot())).Contains("main.ts"));

        var all = engine.Search(Query.Parse("a"), TestData.Snapshot());
        Assert.Contains(all, r => r.IsHeader && r.Title == "VS Code tabs" && r.Subtitle == "{ for all");
        var scope = engine.ForPrefix('{')!.Value;
        Assert.Contains(scope, engine.AvailableScopes());
        Assert.Equal("VS Code", engine.Info(scope).Name);
        // Its own scope with nothing typed lists everything in the plugin's order.
        Assert.Equal(["main.ts", "app.cs", "readme.md"], Titles(engine.Search(Query.Parse(""), TestData.Snapshot(), scope)));

        await plugin.DisposeAsync();
        await Until(() => _host.Providers.Count == 0);
        Assert.DoesNotContain(scope, engine.AvailableScopes());
        Assert.DoesNotContain("main.ts", Titles(engine.Search(Query.Parse("main"), TestData.Snapshot())));
    }

    [Fact]
    public async Task Pushed_items_match_keywords_but_not_loosely_in_all()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(VsCode);
        await plugin.PushAsync("tabs", """[{"id":"1","type":"tab","title":"index.ts","keywords":["C:\\src\\launcher\\index.ts"]}]""");
        var engine = Engine();
        await Until(() => _host.Rows("vscode", "tabs").Count == 1);
        var row = Assert.Single(engine.Search(Query.Parse("launcher"), TestData.Snapshot()), r => !r.IsHeader && r.Title == "index.ts");
        Assert.EndsWith("C:\\src\\launcher\\index.ts", row.Subtitle);
        Assert.DoesNotContain("index.ts", Titles(engine.Search(Query.Parse("idts"), TestData.Snapshot())));
        Assert.Contains("index.ts", Titles(engine.Search(Query.Parse("idts"), TestData.Snapshot(), engine.ForPrefix('{')!.Value)));
    }

    [Fact]
    public void A_push_search_may_join_the_tabs_scope_and_then_has_no_prefix_of_its_own()
    {
        var problems = new PluginProblems();
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse("""
            {"protocolVersion":1,"plugin":{"id":"browser","name":"Browser"},
             "searches":[{"id":"tabs","title":"Open tabs","mode":"push","scope":"tabs","prefix":"~"},
                         {"id":"odd","title":"Odd","mode":"push","scope":"files"},
                         {"id":"asked","title":"Asked","mode":"query","scope":"tabs"}]}
            """).RootElement, problems)!;

        Assert.Equal("tabs", d.Searches[0].Scope);
        Assert.Null(d.Searches[0].Prefix);
        Assert.Null(d.Searches[1].Scope);                 // only built-in scopes a search can join
        Assert.Null(d.Searches[2].Scope);                 // only push searches
        Assert.Contains(problems.Warnings, w => w.Contains("searches[1].scope"));
        Assert.Contains(problems.Warnings, w => w.Contains("searches[2].scope"));
    }

    private const string JoinedBrowser = """
        {"protocolVersion":1,"plugin":{"id":"browser","name":"Browser extension","instance":"Edge","pid":4242},
         "supersedes":["browserTabs"],
         "searches":[{"id":"tabs","title":"Open tabs","chip":"Open tabs","mode":"push","scope":"tabs","types":["tab"]}],
         "types":[{"id":"tab","extends":"url","actions":[{"id":"switch","title":"Switch to tab"}]}]}
        """;

    [Fact]
    public async Task Chrome_subtitle_matches_in_all_and_tabs_with_title_matches_first()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(JoinedBrowser.Replace("Edge", "Chrome"));
        await plugin.PushAsync("tabs", """
            [{"id":"1","type":"tab","title":"Release plan","subtitle":"Chrome tab (active) · example.org"},
             {"id":"2","type":"tab","title":"Chrome guide","subtitle":"Chrome tab · docs.example.org"}]
            """);
        await Until(() => _host.Rows("browser", "tabs").Count == 2);
        var engine = Engine();

        foreach (var scope in new[] { SearchScope.All, SearchScope.Tabs })
        foreach (var query in new[] { "chro", "chrome" })
        {
            var rows = engine.Search(Query.Parse(query), TestData.Snapshot(), scope).Where(r => !r.IsHeader).ToList();
            Assert.Equal(["Chrome guide", "Release plan"], Titles(rows));
            Assert.All(rows, r => Assert.Equal(ResultTarget.Tab, r.Target));
            Assert.Null(rows[0].SubtitleMatchStart);
            Assert.Equal(0, rows[1].SubtitleMatchStart);
            Assert.Equal(Enumerable.Range(0, query.Length), rows[1].SubtitleText.Positions);
        }
    }

    [Fact]
    public async Task Chrome_connections_use_their_own_window_profile_for_every_tab()
    {
        var personal = TestData.Window("Inbox - Google Chrome", "chrome");
        var work = TestData.Window("Calendar - Google Chrome", "chrome");
        _profiles.Add(personal.Id, new WindowProfile("Default", "Personal", false, MultipleProfiles: true));
        _profiles.Add(work.Id, new WindowProfile("Profile 3", "Office Work", false, MultipleProfiles: true));
        var wm = TestData.Snapshot(personal, work);
        var declaration = JoinedBrowser.Replace("Edge", "Chrome");
        await using var first = await FakePlugin.ConnectAsync(_pipe);
        await using var second = await FakePlugin.ConnectAsync(_pipe);
        await first.InitializeAsync(declaration);
        await second.InitializeAsync(declaration);
        await first.PushAsync("tabs", $$$"""
            [{"id":"1","type":"tab","title":"Inbox","subtitle":"Chrome tab (active)","window":{"hwnd":{{{personal.Handle}}} }},
             {"id":"2","type":"tab","title":"Recipes","subtitle":"Chrome tab · example.org"}]
            """);
        await second.PushAsync("tabs", $$$"""
            [{"id":"3","type":"tab","title":"Calendar","subtitle":"Chrome tab (active)","window":{"hwnd":{{{work.Handle}}} }}]
            """);
        await Until(() => _host.Rows("browser", "tabs").Count == 3);
        var engine = Engine();

        var rows = engine.Search(Query.Parse("chrome"), wm, SearchScope.Tabs).ToDictionary(row => row.Title);
        Assert.Equal("Personal", rows["Inbox"].ProfileBadge?.Name);
        Assert.Equal("P", rows["Recipes"].ProfileBadge?.Text);
        Assert.Equal("OW", rows["Calendar"].ProfileBadge?.Text);
        Assert.Equal("Calendar", Assert.Single(engine.Search(Query.Parse("office work"), wm, SearchScope.Tabs)).Title);

        var unidentified = engine.Search(Query.Parse(""), WmSnapshot.Empty, SearchScope.Tabs).ToDictionary(row => row.Title);
        Assert.Equal("1", unidentified["Inbox"].ProfileBadge?.Text);
        Assert.Equal("1", unidentified["Recipes"].ProfileBadge?.Text);
        Assert.Equal("2", unidentified["Calendar"].ProfileBadge?.Text);
    }

    [Fact]
    public async Task A_joined_search_shows_in_the_tabs_scope_and_the_browser_tabs_section_without_a_chip()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(JoinedBrowser);
        await plugin.PushAsync("tabs", """[{"id":"1","type":"tab","title":"Release plan","url":"https://plan.example/"}]""");
        await Until(() => _host.Rows("browser", "tabs").Count == 1);
        var engine = Engine();

        var member = Assert.IsType<PluginScopeMember>(Assert.Single(_host.Providers));
        Assert.Equal(ResultKind.Tab, member.Kind);
        Assert.Empty(engine.PluginScopes());              // no chip of its own
        var all = engine.Search(Query.Parse("release"), TestData.Snapshot());
        Assert.Equal("Release plan", Assert.Single(all, r => !r.IsHeader).Title);
        Assert.Contains("Release plan", Titles(engine.Search(Query.Parse("release"), TestData.Snapshot(), SearchScope.Tabs)));
        Assert.Contains("Release plan", Titles(engine.Search(Query.Parse(""), TestData.Snapshot(), SearchScope.Tabs)));
        Assert.Equal("tabs", Assert.Single(Assert.Single(_host.Statuses()).Searches).Scope);

        // It follows the Browser tabs switch, like the built-in rows.
        Assert.True(_settings.Update(s => s.Search.Providers.Tabs = false));
        Assert.DoesNotContain("Release plan", Titles(engine.Search(Query.Parse("release"), TestData.Snapshot())));
    }

    [Fact]
    public async Task A_joined_search_shares_the_browser_tabs_section_in_all()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(JoinedBrowser);
        await plugin.PushAsync("tabs", """
            [{"id":"1","type":"tab","title":"Release plan","url":"https://plan.example/"},
             {"id":"2","type":"tab","title":"Release notes","url":"https://notes.example/"}]
            """);
        await Until(() => _host.Rows("browser", "tabs").Count == 2);

        var rows = Engine().Search(Query.Parse("release"), TestData.Snapshot());

        // The top hit, then the Browser tabs section with the other one; no "Open tabs" section.
        int header = rows.FindIndex(r => r.IsHeader && r.Title == "Browser tabs");
        Assert.True(header > 0);
        Assert.StartsWith("Release", rows[header + 1].Title);
        Assert.DoesNotContain(rows, r => r.IsHeader && r.Title == "Open tabs");
    }

    [Fact]
    public async Task A_saved_page_alias_still_finds_the_tab_when_the_browser_extension_connects()
    {
        // The roadmap's R5 case: "qqzz" names https://example.org/docs, open in Edge (process 4242) as the active tab.
        Assert.True(_settings.Update(s => s.Aliases["qqzz"] = "url:https://example.org/docs"));
        var edge = TestData.Window("Docs - Microsoft Edge", "msedge", "12");
        var wm = TestData.Snapshot(edge);
        var builtin = new BrowserTabSearchProvider(new GlazeClient(), new WindowIdentity(), TestData.Actions(_dir), _settings,
            superseded: () => _host.SupersededProcesses(PluginParser.BrowserTabsBuiltin),
            supersedingPages: () => _host.SupersedingPages(PluginParser.BrowserTabsBuiltin))
        {
            Tabs = [new(edge, 4242, "1.1", "Docs", IsActive: true, Url: "example.org/docs")],
        };
        var engine = new SearchEngine([builtin], TestData.Usage(_dir), TestData.Aliases(_settings), _settings, () => _host.Providers);
        List<ResultItem> Rows(string text, SearchScope scope = SearchScope.All) =>
            engine.Search(Query.Parse(text), wm, scope).Where(r => !r.IsHeader && r.ScopeLink is null).ToList();

        var before = Assert.Single(Rows("qqzz"));
        Assert.Equal(("Docs", "qqzz"), (before.Title, before.MatchedAlias));
        Assert.StartsWith("tab:", before.Id);

        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(JoinedBrowser);
        await plugin.PushAsync("tabs", """[{"id":"7","type":"tab","title":"Docs","url":"https://example.org/docs#intro"}]""");
        await Until(() => _host.Rows("browser", "tabs").Count == 1);

        // The extension's row (its own id and actions) answers the alias; no "not open" row opens a second copy.
        foreach (var scope in new[] { SearchScope.All, SearchScope.Tabs })
        {
            var row = Assert.Single(Rows("qqzz", scope));
            Assert.Equal(("Docs", "qqzz"), (row.Title, row.MatchedAlias));
            Assert.DoesNotContain("tab:", row.Id);
            Assert.Equal("url:https://example.org/docs", row.AliasKey);
            Assert.Equal("Docs", Assert.Single(Rows("docs", scope)).Title);
        }

        // An extension row without the page's address can't be the alias's tab: the page row opens it instead.
        await plugin.PushAsync("tabs", """[{"id":"7","type":"tab","title":"Docs"}]""");
        await Until(() => _host.Rows("browser", "tabs").All(r => r.Item.Url is null));
        var page = Assert.Single(Rows("qqzz"));
        Assert.Equal("url:https://example.org/docs", page.Id);

        // The page open in two profiles: one row each, both found.
        await plugin.PushAsync("tabs", """
            [{"id":"7","type":"tab","title":"Docs","url":"https://example.org/docs"},
             {"id":"8","type":"tab","title":"Docs (work)","url":"https://example.org/docs/"}]
            """);
        await Until(() => _host.Rows("browser", "tabs").Count == 2 && _host.Rows("browser", "tabs").All(r => r.Item.Url is not null));
        Assert.Equal(["Docs", "Docs (work)"], Titles(Rows("qqzz")).Order());
    }

    [Fact]
    public async Task The_extensions_tabs_keep_a_letter_by_letter_title_match_in_all_like_windows()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(JoinedBrowser);
        await plugin.PushAsync("tabs", """[{"id":"1","type":"tab","title":"Copilot","subtitle":"Edge tab · example.org"}]""");
        await Until(() => _host.Rows("browser", "tabs").Count == 1);

        var row = Assert.Single(Engine().Search(Query.Parse("coilot"), TestData.Snapshot()), r => !r.IsHeader);

        Assert.Equal("Copilot", row.Title);
    }

    [Fact]
    public async Task A_keyword_already_in_the_subtitle_is_highlighted_there_not_repeated()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(Browser);
        await plugin.PushAsync("tabs", """[{"id":"1","type":"tab","title":"Plan","subtitle":"Edge tab · plan.example/q3","keywords":["plan.example/q3"],"url":"https://plan.example/q3"}]""");
        var engine = Engine();
        await Until(() => _host.Rows("browser", "tabs").Count == 1);

        var row = Assert.Single(engine.Search(Query.Parse("example/q3"), TestData.Snapshot()), r => !r.IsHeader && r.Title == "Plan");

        Assert.Equal("Edge tab · plan.example/q3", row.Subtitle);
        Assert.Equal("Edge tab · ".Length, row.SubtitleMatchStart);
    }

    [Fact]
    public async Task Instances_merge_into_one_plugin_and_shared_searches_show_each_item_once()
    {
        await using var a = await FakePlugin.ConnectAsync(_pipe);
        await a.InitializeAsync(VsCode);
        await using var b = await FakePlugin.ConnectAsync(_pipe);
        await b.InitializeAsync(VsCode.Replace("repo-a", "repo-b"));
        await a.PushAsync("tabs", Tabs("one.cs"));
        await b.PushAsync("tabs", Tabs("one.cs", "two.cs"));
        await a.PushAsync("recent", """[{"id":"r1","type":"folder","title":"repo-a","path":"C:\\src\\repo-a","isFolder":true}]""");
        await b.PushAsync("recent", """[{"id":"r1","type":"folder","title":"repo-a","path":"C:\\src\\repo-a","isFolder":true}]""");

        await Until(() => _host.Rows("vscode", "tabs").Count == 3 && _host.Rows("vscode", "recent").Count == 1);
        Assert.Equal(2, _host.Providers.Count);
        var engine = Engine();
        var rows = engine.Search(Query.Parse("one"), TestData.Snapshot(), engine.ForPrefix('{')!.Value);
        Assert.Equal(["src · repo-a", "src · repo-b"], rows.Select(r => r.Subtitle).Order());
        Assert.Equal(2, rows.Select(r => r.Id).Distinct().Count());
        Assert.Single(rows.Select(r => r.UsageKey).Distinct());

        await a.DisposeAsync();
        await Until(() => _host.Rows("vscode", "tabs").Count == 2);
        Assert.Single(_host.Rows("vscode", "recent"));      // b still has it
    }

    [Fact]
    public async Task Actions_put_the_default_first_and_the_plugins_shortcuts_over_the_built_ins()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(VsCode);
        await plugin.PushAsync("tabs", Tabs("main.ts"));
        await Until(() => _host.Rows("vscode", "tabs").Count == 1);

        var row = _host.Rows("vscode", "tabs")[0];
        var actions = PluginActions.Build(_host, row, "tabs", new ActionContext(TestData.Snapshot(), null), "", PluginServices.None);
        Assert.Equal(["Focus tab", "Close tab", "Reveal", "Copy path", "Open file location", "Open shell in its folder"],
            actions.Select(a => a.Title));
        Assert.True(actions[0].Flags.HasFlag(ActionFlags.WaitForReply));
        Assert.True(actions[1].Flags.HasFlag(ActionFlags.KeepOpen));
        Assert.Equal("Reveal", ResultAction.Find(actions, KeyChord.CtrlEnter, allowConfirm: false)!.Title);
        Assert.Null(actions[4].Shortcut);                   // Open file location's Ctrl+Enter went to Reveal

        // An item without a path keeps only the plugin's actions; "actions" narrows them.
        var bare = row with { Item = row.Item with { Path = null, Actions = ["close"] } };
        Assert.Equal(["Close tab"], PluginActions.Build(_host, bare, "tabs", new ActionContext(TestData.Snapshot(), null), "", PluginServices.None)
            .Select(a => a.Title));
    }

    [Fact]
    public async Task Invoke_reports_success_errors_and_gone_items()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(VsCode);
        await plugin.PushAsync("tabs", Tabs("main.ts", "gone.ts"));
        await Until(() => _host.Rows("vscode", "tabs").Count == 2);
        JsonElement? last = null;
        plugin.OnRequest = request =>
        {
            last = request;
            var p = request.GetProperty("params");
            return p.GetProperty("item").GetProperty("id").GetString() switch
            {
                "gone.ts" => new JsonObject { ["code"] = -32002, ["message"] = "The tab was closed" },
                _ when p.GetProperty("action").GetString() == "close" => new JsonObject { ["code"] = -32001, ["message"] = "Can't close it" },
                _ => new JsonObject { ["focus"] = new JsonObject { ["hwnd"] = 1234 } },
            };
        };
        plugin.AnswerRequests();
        var rows = _host.Rows("vscode", "tabs");

        var focus = await _host.InvokeAsync(rows[0], "tabs", "focus", shift: true, "main");
        Assert.Equal(1234, focus?.Hwnd);
        var p = last!.Value.GetProperty("params");
        Assert.Equal("C:\\src\\main.ts", p.GetProperty("item").GetProperty("path").GetString());
        Assert.True(p.GetProperty("modifiers").GetProperty("shift").GetBoolean());
        Assert.Equal("main", p.GetProperty("query").GetString());

        var failed = await Assert.ThrowsAsync<ActionFailedException>(() => _host.InvokeAsync(rows[0], "tabs", "close", false, ""));
        Assert.Equal("VS Code: Can't close it", failed.Message);
        await Assert.ThrowsAsync<ActionFailedException>(() => _host.InvokeAsync(rows[1], "tabs", "focus", false, ""));
        Assert.Equal(["main.ts"], _host.Rows("vscode", "tabs").Select(r => r.Item.Title));
    }

    // ---- capabilities (W3): exact identity, the item in front, focus outcomes, project folders ----

    /// <summary>The VS Code declaration with <paramref name="capabilities"/> (JSON) and an optional project.</summary>
    private static string WithCapabilities(string capabilities, string? project = null) =>
        VsCode.Replace("\"protocolVersion\":1,", $"\"protocolVersion\":1,\"capabilities\":{capabilities},"
            + (project is null ? "" : $"\"project\":{project},"));

    private const string AllCapabilities = """{"activeItem":1,"focusAck":1,"identity":1,"project":1}""";

    private static string Activation(long sequence, string item, string search = "tabs", string extra = "", bool isPrivate = false) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"item/activated\",\"params\":{\"version\":1,\"sequence\":" + sequence + ",\"search\":\"" + search
        + "\",\"item\":\"" + item + "\",\"private\":" + (isPrivate ? "true" : "false") + ",\"cause\":\"user\"" + extra + "}}";

    [Fact]
    public async Task Capabilities_are_agreed_only_with_a_plugin_that_asks_and_unknown_ones_are_left_out()
    {
        await using var old = await FakePlugin.ConnectAsync(_pipe);
        var reply = (await old.InitializeAsync(VsCode)).GetProperty("result");
        Assert.False(reply.TryGetProperty("capabilities", out _));   // an old plugin sees the reply it always did

        await using var next = await FakePlugin.ConnectAsync(_pipe);
        reply = (await next.InitializeAsync(WithCapabilities("""{"activeItem":3,"identity":1,"teleport":1,"focusAck":"yes"}"""))).GetProperty("result");
        var agreed = reply.GetProperty("capabilities");
        Assert.Equal(1, agreed.GetProperty("activeItem").GetInt32());            // the lower version
        Assert.Equal(1, agreed.GetProperty("identity").GetInt32());
        Assert.False(agreed.TryGetProperty("teleport", out _));                   // not known: left out silently
        Assert.False(agreed.TryGetProperty("focusAck", out _));                   // not a number: left out with a warning
        Assert.Contains(reply.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("focusAck"));
    }

    [Fact]
    public async Task An_activation_names_a_listed_item_once_in_order_and_waits_for_a_list_that_comes_later()
    {
        var seen = new List<PluginActivation>();
        _host.ItemActivated += a => { lock (seen) seen.Add(a); };
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(WithCapabilities(AllCapabilities));

        // Before the list: kept until the list arrives.
        await plugin.SendRawAsync(Activation(1, "b.ts"));
        await plugin.PushAsync("tabs", Tabs("a.ts", "b.ts"));
        await Until(() => { lock (seen) return seen.Count == 1; });
        Assert.Equal(("b.ts", 1L, ActivationCause.User), (seen[0].Item.Id, seen[0].Sequence, seen[0].Cause));

        await plugin.SendRawAsync(Activation(1, "a.ts"));                        // stale sequence
        await plugin.SendRawAsync(Activation(2, "nope.ts"));                     // not listed: waits, then dropped
        await plugin.SendRawAsync(Activation(3, "a.ts", isPrivate: true));       // private
        await plugin.SendRawAsync(Activation(4, "a.ts", search: "recent"));      // not in that list
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"item/activated","params":{"sequence":"x","search":"tabs","item":"a.ts"}}""");
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"item/activated","params":{"version":2,"sequence":5,"search":"tabs","item":"a.ts","private":false}}""");
        await plugin.SendRawAsync(Activation(6, "a.ts"));
        await Until(() => { lock (seen) return seen.Count == 2; });
        await plugin.PushAsync("tabs", Tabs("a.ts", "b.ts"));                   // the next list doesn't revive nope.ts
        await Task.Delay(300);
        lock (seen) Assert.Equal(["b.ts", "a.ts"], seen.Select(a => a.Item.Id));
        Assert.Equal(6, seen[1].Sequence);
    }

    [Fact]
    public async Task Activations_need_the_capability_a_known_privacy_and_the_items_profile()
    {
        var seen = new List<PluginActivation>();
        _host.ItemActivated += a => { lock (seen) seen.Add(a); };
        await using var old = await FakePlugin.ConnectAsync(_pipe);
        await old.InitializeAsync(VsCode);                                       // no capabilities: ignored as before
        await old.PushAsync("tabs", Tabs("a.ts"));
        await Until(() => _host.Rows("vscode", "tabs").Count == 1);
        await old.SendRawAsync(Activation(1, "a.ts"));

        await using var browser = await FakePlugin.ConnectAsync(_pipe);
        await browser.InitializeAsync(Browser.Replace("\"protocolVersion\":1,", "\"protocolVersion\":1,\"capabilities\":" + AllCapabilities + ","));
        await browser.PushAsync("tabs", """
            [{"id":"t1","type":"tab","title":"Docs","url":"https://docs.example/a","profile":"p1"},
             {"id":"t2","type":"tab","title":"Mail","url":"https://mail.example/","profile":"p1","private":true}]
            """);
        await Until(() => _host.Rows("browser", "tabs").Count == 2);
        await browser.SendRawAsync("""{"jsonrpc":"2.0","method":"item/activated","params":{"sequence":1,"search":"tabs","item":"t1","cause":"user"}}""");   // privacy not said
        await browser.SendRawAsync(Activation(2, "t1", extra: ",\"profile\":\"p2\""));   // another profile's t1
        await browser.SendRawAsync(Activation(3, "t2"));                         // a private item
        await browser.SendRawAsync(Activation(4, "t1", extra: ",\"profile\":\"p1\""));
        await Until(() => { lock (seen) return seen.Count == 1; });
        await Task.Delay(200);
        lock (seen) Assert.Equal(("browser", "t1", 4L), (seen.Single().PluginId, seen[0].Item.Id, seen[0].Sequence));
    }

    [Fact]
    public async Task A_flood_of_activations_is_cut_and_a_closed_connection_raises_none()
    {
        int count = 0;
        _host.ItemActivated += _ => Interlocked.Increment(ref count);
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(WithCapabilities(AllCapabilities));
        await plugin.PushAsync("tabs", Tabs("a.ts"));
        await Until(() => _host.Rows("vscode", "tabs").Count == 1);
        await plugin.SendRawAsync(string.Join("\n", Enumerable.Range(1, 60).Select(i => Activation(i, "a.ts"))));
        await Task.Delay(400);
        Assert.InRange(count, 1, PluginHost.MaxActivationsPerSecond);

        await plugin.SendRawAsync(Activation(1000, "b.ts"));                     // waiting for a list…
        await plugin.DisposeAsync();
        await Until(() => _host.Rows("vscode", "tabs").Count == 0);
        int before = count;
        await Task.Delay(200);
        Assert.Equal(before, count);                                             // …that never comes
    }

    [Fact]
    public async Task A_focus_outcome_closed_or_refused_fails_the_action_only_for_a_plugin_that_agreed_to_send_it()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(WithCapabilities("""{"focusAck":1}"""));
        await plugin.PushAsync("tabs", Tabs("open.ts", "closed.ts", "busy.ts"));
        await Until(() => _host.Rows("vscode", "tabs").Count == 3);
        plugin.OnRequest = request => request.GetProperty("params").GetProperty("item").GetProperty("id").GetString() switch
        {
            "closed.ts" => new JsonObject { ["outcome"] = "closed" },
            "busy.ts" => new JsonObject { ["outcome"] = "refused", ["message"] = "A dialog is open" },
            _ => new JsonObject { ["outcome"] = "focused" },
        };
        plugin.AnswerRequests();
        var rows = _host.Rows("vscode", "tabs");
        Assert.Null(await _host.InvokeAsync(rows[0], "tabs", "focus", false, ""));
        var refused = await Assert.ThrowsAsync<ActionFailedException>(() => _host.InvokeAsync(rows[2], "tabs", "focus", false, ""));
        Assert.Equal("VS Code: A dialog is open", refused.Message);
        await Assert.ThrowsAsync<ActionFailedException>(() => _host.InvokeAsync(rows[1], "tabs", "focus", false, ""));
        Assert.Equal(["open.ts", "busy.ts"], _host.Rows("vscode", "tabs").Select(r => r.Item.Title));

        // An old plugin's reply with the same field is read as before: success.
        await using var old = await FakePlugin.ConnectAsync(_pipe);
        await old.InitializeAsync(VsCode.Replace("\"id\":\"vscode\"", "\"id\":\"vscode2\""));
        await old.PushAsync("tabs", Tabs("closed.ts"));
        await Until(() => _host.Rows("vscode2", "tabs").Count == 1);
        old.OnRequest = _ => new JsonObject { ["outcome"] = "closed" };
        old.AnswerRequests();
        Assert.Null(await _host.InvokeAsync(_host.Rows("vscode2", "tabs")[0], "tabs", "focus", false, ""));
    }

    [Fact]
    public void Identity_is_exact_url_and_profile_or_a_local_path_and_never_a_private_item()
    {
        var problems = new PluginProblems();
        var withIdentity = Browser.Replace("\"protocolVersion\":1,", "\"protocolVersion\":1,\"capabilities\":{\"identity\":1},");
        var d = PluginParser.ParseDeclaration(JsonDocument.Parse(withIdentity).RootElement, problems)!;
        var plain = PluginParser.ParseDeclaration(JsonDocument.Parse(Browser).RootElement, new PluginProblems())!;
        const string Items = """
            [{"id":"1","type":"tab","title":"a","url":"HTTPS://Docs.Example:8443/A?b=1&a=2#x","profile":"p1"},
             {"id":"2","type":"tab","title":"b","url":"https://docs.example:8443/A?a=2&b=1#x","profile":"p1"},
             {"id":"3","type":"tab","title":"c","url":"https://docs.example:8443/A?b=1&a=2#x","profile":"p2"},
             {"id":"4","type":"tab","title":"d","url":"https://docs.example/","profile":"p1","private":true}]
            """;
        var items = PluginParser.ParseItems(JsonDocument.Parse(Items).RootElement, d, d.Searches[0], 100, out _, []);
        var keys = items.Select(i => PluginContext.IdentityKey(i, d)).ToList();
        Assert.Equal("url:https://docs.example:8443/A?b=1&a=2#x|p1", keys[0]);   // scheme and host lower case, the rest as given
        Assert.NotEqual(keys[0], keys[1]);                                        // query order is part of the page
        Assert.NotEqual(keys[0], keys[2]);                                        // another profile
        Assert.Null(keys[3]);                                                     // private

        // Without the capability: no profile, no key.
        var old = PluginParser.ParseItems(JsonDocument.Parse(Items).RootElement, plain, plain.Searches[0], 100, out _, []);
        Assert.All(old, i => Assert.Null(i.Profile));
        Assert.All(old, i => Assert.Null(PluginContext.IdentityKey(i, plain)));

        var vs = PluginParser.ParseDeclaration(JsonDocument.Parse(WithCapabilities("""{"identity":1}""")).RootElement, new PluginProblems())!;
        var file = PluginParser.ParseItems(JsonDocument.Parse(Tabs("Main.ts")).RootElement, vs, vs.Searches[0], 10, out _, [])[0];
        Assert.Equal(PluginContext.PathKey(@"c:\SRC\main.ts"), PluginContext.IdentityKey(file, vs));
    }

    [Fact]
    public async Task An_editor_tab_names_its_file_as_an_open_destination_only_with_the_identity_capability()
    {
        var editor = TestData.Window("main.ts - repo-a - Visual Studio Code", "Code");
        var wm = TestData.Snapshot(editor);
        string tab = "[{\"id\":\"main.ts\",\"type\":\"tab\",\"title\":\"main.ts\",\"path\":\"C:\\\\src\\\\main.ts\",\"isFolder\":false,\"window\":{\"hwnd\":"
            + editor.Handle + "}}]";
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(WithCapabilities("""{"identity":1}"""));
        await plugin.PushAsync("tabs", tab);
        await Until(() => _host.Rows("vscode", "tabs").Count == 1);
        var row = Engine().Search(Query.Parse("main.ts"), wm).Single(r => r.Title == "main.ts");
        Assert.Equal((Destinations.File(@"C:\src\main.ts"), true, "editor tab"), (row.Destination, row.IsOpenDestination, row.DestinationSource));

        await using var old = await FakePlugin.ConnectAsync(_pipe);
        await old.InitializeAsync(VsCode.Replace("\"id\":\"vscode\"", "\"id\":\"vscode2\"").Replace("\"prefix\":\"{\",", ""));
        await old.PushAsync("tabs", tab.Replace("main.ts\"", "other.ts\"").Replace("main.ts", "other.ts"));
        await Until(() => _host.Rows("vscode2", "tabs").Count == 1);
        Assert.Null(Engine().Search(Query.Parse("other.ts"), wm).Single(r => r.Title == "other.ts").Destination);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_remembered_tab_shows_its_live_title_comes_back_through_its_plugin_and_is_forgotten_when_closed(bool joinsTabs)
    {
        await using var browser = await FakePlugin.ConnectAsync(_pipe);
        await browser.InitializeAsync((joinsTabs ? JoinedBrowser : Browser).Replace("\"protocolVersion\":1,", "\"protocolVersion\":1,\"capabilities\":" + AllCapabilities + ","));
        const string Both = """
            [{"id":"t1","type":"tab","title":"Docs","subtitle":"Edge tab · docs.example/a","url":"https://docs.example/a","profile":"p1"},
             {"id":"t2","type":"tab","title":"Mail","url":"https://mail.example/","profile":"p1"}]
            """;
        await browser.PushAsync("tabs", Both);
        await Until(() => _host.Rows("browser", "tabs").Count == 2);
        long instance = _host.Rows("browser", "tabs")[0].Instance.Order;
        var window = TestData.Window("Docs - Edge", "msedge");
        var wm = TestData.Snapshot(window);
        var history = new FocusHistory(_ => 4242) { Enabled = true, ItemsEnabled = true };
        var rows = new RecentItemRows(_host, history);
        var context = new SearchContext(Query.Parse(""), wm, new Dictionary<string, double>(), AliasBook.NoHits, SearchScope.Windows);
        var docs = new RecentEntry(window, new ItemRef("browser", instance, "tabs", "t1", "p1"));

        var row = rows.Row(docs, context)!;
        Assert.Equal(("Docs", "Edge tab · docs.example/a"), (row.Title, row.Subtitle));
        Assert.Equal(joinsTabs ? ResultTarget.Tab : ResultTarget.Plugin, row.Target);
        JsonElement? last = null;
        browser.OnRequest = request =>
        {
            last = request;
            return request.GetProperty("params").GetProperty("item").GetProperty("id").GetString() == "t2"
                ? new JsonObject { ["outcome"] = "closed" } : new JsonObject { ["outcome"] = "focused" };
        };
        browser.AnswerRequests();
        var enter = row.Actions(new ActionContext(wm, null))[0];
        Assert.True(enter.Flags.HasFlag(ActionFlags.WaitForReply));
        await enter.Run!();
        Assert.Equal(("switch", "t1"), (last!.Value.GetProperty("params").GetProperty("action").GetString(),
            last.Value.GetProperty("params").GetProperty("item").GetProperty("id").GetString()));

        // Closed meanwhile (the plugin says so): the row says it and the item is forgotten.
        var mail = rows.Row(docs with { Item = new ItemRef("browser", instance, "tabs", "t2", "p1") }, context)!;
        await Assert.ThrowsAsync<ActionFailedException>(() => mail.Actions(new ActionContext(wm, null))[0].Run!());

        // No longer listed, or from an earlier connection: no row (Recent windows shows the window instead).
        Assert.Equal(["t1"], _host.Rows("browser", "tabs").Select(r => r.Item.Id));   // the closed one went with its answer
        await browser.PushAsync("tabs", "[" + Both.Split("},")[1].Trim());
        await Until(() => _host.Rows("browser", "tabs") is [{ Item.Id: "t2" }]);
        Assert.Null(rows.Row(docs, context));
        Assert.Null(rows.Row(docs with { Item = new ItemRef("browser", instance + 100, "tabs", "t2", "p1") }, context));
    }

    [Fact]
    public async Task Review_links_offer_the_checkout_over_a_review_and_the_review_over_its_checkout()
    {
        var edge = TestData.Window("Fix the parser - Edge", "msedge");
        var code = TestData.Window("main.ts - repo - Visual Studio Code", "Code");
        var notes = TestData.Window("Notes", "notepad");
        var wm = TestData.Snapshot(edge, code, notes);
        await using var browser = await FakePlugin.ConnectAsync(_pipe);
        await browser.InitializeAsync(Browser.Replace("\"protocolVersion\":1,", "\"protocolVersion\":1,\"capabilities\":" + AllCapabilities + ","));
        await browser.PushAsync("tabs", "[" +
            $$"""{"id":"t1","type":"tab","title":"Fix the parser","url":"https://github.com/owner/repo/pull/42/files","window":{"hwnd":{{edge.Handle}}},"preview":{"front":true},"profile":"p1"},""" +
            $$"""{"id":"t2","type":"tab","title":"Another repo","url":"https://github.com/owner/repo2/pull/7","window":{"hwnd":{{edge.Handle}}},"preview":{"front":false},"profile":"p1"}""" + "]");
        await using var editor = await FakePlugin.ConnectAsync(_pipe);
        await editor.InitializeAsync(WithCapabilities("""{"project":1}""", """{"folders":["C:\\src\\repo"]}"""));
        await editor.PushAsync("tabs", "[{\"id\":\"main.ts\",\"type\":\"tab\",\"title\":\"main.ts\",\"path\":\"C:\\\\src\\\\repo\\\\main.ts\",\"window\":{\"hwnd\":"
            + code.Handle + "}}]");
        await Until(() => _host.Rows("browser", "tabs").Count == 2 && _host.Rows("vscode", "tabs").Count == 1);

        var settings = new LauncherSettings { ReviewLinks = [new ReviewLink { Url = "https://github.com/owner/repo/pull/", Folder = @"C:\src\repo" }] };
        var review = new ReviewLinkActions(() => settings, _host, TestData.Actions(_dir), folderExists: _ => true);
        FrontWindow Front(WmWindow w) => new(new IntPtr(w.Handle), w.Title, w.ProcessName, null, false);
        var ctx = new ActionContext(wm, null);

        // Over the review: its checkout, in the one editor window that has it open.
        var checkout = Assert.Single(review.For(Front(edge), ctx));
        Assert.Equal(("review.checkout", "Focus local checkout", @"C:\src\repo"), (checkout.Id, checkout.Title, checkout.Detail));
        Assert.NotNull(checkout.Run);

        // Over that editor: back to the review tab (not the other repository's).
        var back = Assert.Single(review.For(Front(code), ctx));
        Assert.Equal(("review.back", "Fix the parser"), (back.Id, back.Detail));
        Assert.True(back.Flags.HasFlag(ActionFlags.WaitForReply));
        JsonElement? asked = null;
        browser.OnRequest = request => { asked = request; return new JsonObject { ["outcome"] = "focused" }; };
        browser.AnswerRequests();
        // The plugin action reads the keyboard's Shift, which needs an STA thread.
        await await TestData.Sta.Invoke(() => back.Run!());
        Assert.Equal("t1", asked!.Value.GetProperty("params").GetProperty("item").GetProperty("id").GetString());

        // Elsewhere, without links, with the folder gone, or with no editor on it: nothing, a reason, or Open with.
        Assert.Empty(review.For(Front(notes), ctx));
        Assert.Empty(new ReviewLinkActions(() => new LauncherSettings(), _host, TestData.Actions(_dir)).For(Front(edge), ctx));
        var gone = Assert.Single(new ReviewLinkActions(() => settings, _host, TestData.Actions(_dir), folderExists: _ => false).For(Front(edge), ctx));
        Assert.True(gone.IsInert);
        settings.ReviewLinks[0].Folder = @"C:\src\elsewhere";
        var open = Assert.Single(review.For(Front(edge), ctx));
        Assert.Equal("review.checkout", open.Id);
        Assert.StartsWith("Open local checkout", open.Title);
        Assert.Empty(review.For(Front(code), ctx));       // the editor's folder isn't that checkout any more
    }

    [Fact]
    public async Task Project_folders_come_with_initialize_and_follow_project_set()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(WithCapabilities("""{"project":1}""", """{"folders":["C:\\src\\app","relative\\no","C:\\src\\app"]}"""));
        await Until(() => _host.Projects().Count == 1);
        Assert.Equal([@"C:\src\app"], _host.Projects()[0].Folders);
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"project/set","params":{"folders":["D:\\work\\api","C:\\src\\app"]}}""");
        await Until(() => _host.Projects()[0].Folders.Count == 2);
        await plugin.SendRawAsync("""{"jsonrpc":"2.0","method":"project/set","params":{"folders":[]}}""");
        await Until(() => _host.Projects().Count == 0);

        // Without the capability the field and the message are ignored.
        await using var old = await FakePlugin.ConnectAsync(_pipe);
        await old.InitializeAsync(VsCode.Replace("\"protocolVersion\":1,", "\"protocolVersion\":1,\"project\":{\"folders\":[\"C:\\\\x\"]},")
            .Replace("\"id\":\"vscode\"", "\"id\":\"vscode2\""));
        await old.SendRawAsync("""{"jsonrpc":"2.0","method":"project/set","params":{"folders":["C:\\y"]}}""");
        await Task.Delay(200);
        Assert.Empty(_host.Projects());
    }

    [Fact]
    public async Task Invoke_without_an_answer_goes_on_after_the_wait()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(VsCode);
        await plugin.PushAsync("tabs", Tabs("main.ts"));
        await Until(() => _host.Rows("vscode", "tabs").Count == 1);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await _host.InvokeAsync(_host.Rows("vscode", "tabs")[0], "tabs", "focus", false, ""));
        Assert.InRange(watch.ElapsedMilliseconds, 1400, 4000);
    }

    [Fact]
    public async Task Query_searches_ask_the_plugin_and_show_late_answers_in_its_order()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync("""
            {"protocolVersion":1,"plugin":{"id":"notes","name":"Notes"},
             "searches":[{"id":"notes","title":"Notes","prefix":"#","mode":"query","sectionSize":2}],
             "types":[{"id":"note","extends":"text","actions":[{"id":"open","title":"Open"}]}]}
            """);
        plugin.OnRequest = request =>
        {
            var q = request.GetProperty("params").GetProperty("query").GetString();
            return new JsonObject
            {
                ["items"] = new JsonArray(
                    new JsonObject { ["id"] = "2", ["type"] = "note", ["title"] = $"zebra {q}", ["text"] = "z" },
                    new JsonObject { ["id"] = "1", ["type"] = "note", ["title"] = "unrelated", ["text"] = "u" }),
                ["more"] = true,
            };
        };
        plugin.AnswerRequests();
        int changed = 0;
        _host.ResultsChanged += () => Interlocked.Increment(ref changed);
        var engine = Engine();

        Assert.DoesNotContain("unrelated", Titles(engine.Search(Query.Parse("meet"), TestData.Snapshot())));
        await Until(() => changed > 0);
        var rows = engine.Search(Query.Parse("meet"), TestData.Snapshot());
        int header = rows.FindIndex(r => r.IsHeader && r.Title == "Notes");
        Assert.True(header >= 0);
        Assert.Equal("Show more in Notes", rows.Last().Title);
        // The top hit takes the plugin's first row; the section keeps the plugin's order.
        Assert.Equal("zebra meet", rows[1].Title);
        Assert.Equal("unrelated", rows[header + 1].Title);
        // Too short for All.
        Assert.Empty(engine.Search(Query.Parse("m"), TestData.Snapshot()));
    }

    [Fact]
    public async Task A_loose_query_reaches_a_query_plugin_without_the_star_and_with_loose_set()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync("""
            {"protocolVersion":1,"plugin":{"id":"notes","name":"Notes"},
             "searches":[{"id":"notes","title":"Notes","mode":"query","sectionSize":2}],
             "types":[{"id":"note","extends":"text"}]}
            """);
        var asked = new System.Collections.Concurrent.ConcurrentQueue<(string? Query, bool Loose)>();
        plugin.OnRequest = request =>
        {
            var p = request.GetProperty("params");
            asked.Enqueue((p.GetProperty("query").GetString(), p.TryGetProperty("loose", out var l) && l.GetBoolean()));
            return new JsonObject { ["items"] = new JsonArray() };
        };
        plugin.AnswerRequests();
        var engine = Engine();

        engine.Search(Query.Parse("*base tfs"), TestData.Snapshot());
        await Until(() => asked.Count >= 1);
        engine.Search(Query.Parse("tfs base"), TestData.Snapshot());
        await Until(() => asked.Count >= 2);

        Assert.Equal([("base tfs", true), ("tfs base", false)], asked.ToArray());
    }

    [Fact]
    public async Task A_query_plugin_gets_the_text_as_typed_with_its_case()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync("""
            {"protocolVersion":1,"plugin":{"id":"notes","name":"Notes"},
             "searches":[{"id":"notes","title":"Notes","mode":"query","sectionSize":2}],
             "types":[{"id":"note","extends":"text"}]}
            """);
        var asked = new System.Collections.Concurrent.ConcurrentQueue<(string? Query, bool Loose)>();
        plugin.OnRequest = request =>
        {
            var p = request.GetProperty("params");
            asked.Enqueue((p.GetProperty("query").GetString(), p.TryGetProperty("loose", out var l) && l.GetBoolean()));
            return new JsonObject { ["items"] = new JsonArray() };
        };
        plugin.AnswerRequests();
        var engine = Engine();

        engine.Search(Query.Parse("GetUser"), TestData.Snapshot());
        await Until(() => asked.Count >= 1);
        engine.Search(Query.Parse("*base TFS"), TestData.Snapshot());
        await Until(() => asked.Count >= 2);

        Assert.Equal([("GetUser", false), ("base TFS", true)], asked.ToArray());
    }

    [Fact]
    public async Task A_plugin_switched_off_is_told_and_shows_nothing()
    {
        Assert.True(_settings.Update(s => s.Plugins["vscode"] = new PluginSettings { Enabled = false }));
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        var reply = await plugin.InitializeAsync(VsCode);
        Assert.False(reply.GetProperty("result").GetProperty("enabled").GetBoolean());
        Assert.Empty(_host.Providers);
        Assert.Contains(_host.Statuses(), s => s.Id == "vscode" && s.State.StartsWith("off"));

        Assert.True(_settings.Update(s => s.Plugins["vscode"].Enabled = true));
        var notice = await FakePlugin.Method(plugin, "setEnabled");
        Assert.True(notice.GetProperty("params").GetProperty("enabled").GetBoolean());
        Assert.Equal(2, _host.Providers.Count);
    }

    [Fact]
    public async Task A_prefix_goes_to_the_first_plugin_by_id_and_the_user_can_change_it()
    {
        await using var a = await FakePlugin.ConnectAsync(_pipe);
        await a.InitializeAsync(VsCode);
        await using var b = await FakePlugin.ConnectAsync(_pipe);
        await b.InitializeAsync("""{"protocolVersion":1,"plugin":{"id":"atom","name":"Atom"},"searches":[{"id":"tabs","title":"Atom","prefix":"{","mode":"push"}]}""");
        var engine = Engine();
        Assert.Equal("Atom", engine.Info(engine.ForPrefix('{')!.Value).Name);

        Assert.True(_settings.Update(s => s.Plugins["atom"] = new PluginSettings
            { Searches = { ["tabs"] = new PluginSearchSettings { Prefix = "" } } }));
        await Until(() => engine.ForPrefix('{') is { } scope && engine.Info(scope).Name == "VS Code");
    }

    [Fact]
    public async Task Misbehaving_plugins_are_disconnected()
    {
        await using var silent = await FakePlugin.ConnectAsync(_pipe);
        await using var noisy = await FakePlugin.ConnectAsync(_pipe);
        await using var invalid = await FakePlugin.ConnectAsync(_pipe);
        await using var old = await FakePlugin.ConnectAsync(_pipe);

        var refused = await invalid.InitializeAsync("""{"protocolVersion":1,"plugin":{"id":"x"}}""");
        Assert.Equal(-32602, refused.GetProperty("error").GetProperty("code").GetInt32());
        var tooOld = await old.InitializeAsync("""{"protocolVersion":0,"plugin":{"id":"xx","name":"x"}}""");
        Assert.Equal(-32003, tooOld.GetProperty("error").GetProperty("code").GetInt32());
        await noisy.InitializeAsync(VsCode);
        for (int i = 0; i < 10; i++) await noisy.SendRawAsync("{\"no\":\"rpc\"}");

        await Until(() => silent.Closed && noisy.Closed && invalid.Closed && old.Closed);
        await Until(() => _host.Providers.Count == 0);
    }

    [Fact]
    public async Task Too_many_items_are_cut_off_and_lists_are_applied_at_most_every_100_ms()
    {
        await using var plugin = await FakePlugin.ConnectAsync(_pipe);
        await plugin.InitializeAsync(VsCode);
        int changed = 0;
        _host.ResultsChanged += () => Interlocked.Increment(ref changed);
        var many = Tabs([.. Enumerable.Range(0, PluginParser.MaxItems + 10).Select(i => $"f{i}")]);
        await plugin.PushAsync("tabs", many);
        for (int i = 0; i < 20; i++) await plugin.PushAsync("tabs", Tabs($"burst{i}"));
        await Until(() => _host.Rows("vscode", "tabs") is [{ Item.Title: "burst19" }]);
        Assert.InRange(changed, 1, 4);
    }

    // ---- window references ----

    private static WindowRef Ref(string json) =>
        PluginParser.ParseWindow(JsonDocument.Parse($$"""{"window":{{json}}}""").RootElement, "window")!;

    [Theory]
    // VS Code's titles: "<editor> - <folder> - Visual Studio Code", or "<folder> - Visual Studio Code" with no editor.
    [InlineData("main.ts - app - Visual Studio Code", true)]
    [InlineData("app - Visual Studio Code", true)]
    [InlineData("main.ts - my-app - Visual Studio Code", false)]
    [InlineData("my-app - Visual Studio Code", false)]
    [InlineData("APP - Visual Studio Code", true)]                 // any case
    [InlineData("readme.md - app.old - Visual Studio Code", false)]
    [InlineData("● main.ts - app - Visual Studio Code", true)]     // unsaved editor
    [InlineData("a.ts - app - Work - Visual Studio Code", true)]   // a profile segment
    [InlineData("● a.ts - my-app - Work - Visual Studio Code", false)]
    public void A_title_segment_tells_app_from_my_app(string title, bool matches)
    {
        var reference = Ref("""{"process":"Code.exe","titleContains":"app - ","titleSegment":"app"}""");
        Assert.Equal(" - ", reference.TitleSeparator);
        Assert.Equal(matches, PluginWindows.Matches(reference, title, "Code", 1));
        // titleContains alone (what an older launcher does) can't tell them apart.
        Assert.True(PluginWindows.Matches(Ref("""{"process":"Code.exe","titleContains":"app - "}"""), title, "Code", 1)
            || !title.Contains("app - ", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_title_segment_uses_a_custom_separator_and_still_needs_the_other_fields()
    {
        var reference = Ref("""{"process":"notes","titleSegment":" Work ","titleSeparator":" | "}""");
        Assert.Equal("Work", reference.TitleSegment);
        Assert.True(PluginWindows.Matches(reference, "Inbox | Work | Notes", "notes", 1));
        Assert.False(PluginWindows.Matches(reference, "Inbox | Homework | Notes", "notes", 1));
        Assert.False(PluginWindows.Matches(reference, "Inbox - Work - Notes", "notes", 1));   // the separator counts
        Assert.False(PluginWindows.Matches(reference, "Inbox | Work | Notes", "other", 1));   // and the process
        // Too long or empty: the default separator.
        Assert.Equal(" - ", Ref("""{"titleSegment":"a","titleSeparator":"12345678901234567"}""").TitleSeparator);
        Assert.Equal(" - ", Ref("""{"titleSegment":"a","titleSeparator":""}""").TitleSeparator);
    }

    [Fact]
    public void A_missing_or_blank_title_segment_is_ignored()
    {
        var blank = Ref("""{"process":"Code","titleSegment":"   ","titleSeparator":" | "}""");
        Assert.Null(blank.TitleSegment);
        Assert.Null(blank.TitleSeparator);
        Assert.True(PluginWindows.Matches(blank, "anything - my-app", "Code", 1));
        Assert.Null(PluginParser.ParseWindow(JsonDocument.Parse("""{"window":{"titleSegment":""}}""").RootElement, "window"));
        // A segment alone is enough to name a window.
        Assert.Equal("app", Ref("""{"titleSegment":"app"}""").TitleSegment);
    }

    [Fact]
    public void Resolve_picks_the_window_whose_title_has_the_segment()
    {
        var mine = TestData.Window("my-app - Visual Studio Code", "Code", "12");
        var target = TestData.Window("index.ts - app - Visual Studio Code", "Code", "13");
        var wm = TestData.Snapshot(mine, target);
        Assert.Same(mine, PluginWindows.Resolve(Ref("""{"process":"Code.exe","titleContains":"app - "}"""), wm));
        Assert.Same(target, PluginWindows.Resolve(Ref("""{"process":"Code.exe","titleContains":"app - ","titleSegment":"app"}"""), wm));
    }

    // ---- manifests and stdio ----

    [Fact]
    public void Manifest_resolves_relative_commands_and_defaults()
    {
        var file = _dir.File("plugin.json");
        var problems = new PluginProblems();
        var manifest = PluginParser.ParseManifest(file, """
            {"protocolVersion":1,"plugin":{"id":"tool","name":"Tool"},
             "run":{"command":"bin\\tool.exe","args":["--stdio"],"idleSeconds":5},
             "searches":[{"id":"main","title":"X","mode":"push"}]}
            """, problems);
        Assert.Empty(problems.Errors);
        Assert.NotNull(manifest);
        Assert.Equal(Path.Combine(_dir.Path, "bin", "tool.exe"), manifest.Command);
        Assert.Equal(_dir.Path, manifest.WorkingDirectory);
        Assert.Equal(30, manifest.IdleSeconds);
        Assert.False(manifest.Resident);
        Assert.Null(PluginParser.ParseManifest(file, "{ not json", new PluginProblems()));
    }

    /// <summary>The sample plugin in docs/plugins/projects, run by the host as a stdio plugin (needs PowerShell 7).</summary>
    [Fact]
    public async Task The_sample_stdio_plugin_runs_from_its_manifest()
    {
        if (FindOnPath("pwsh.exe") is null) return;
        var sample = Path.Combine(RepoRoot(), "docs", "plugins", "projects");
        var plugins = Path.Combine(_dir.Path, "plugins");
        var folder = Path.Combine(plugins, "projects");
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(sample, "projects.ps1"), Path.Combine(folder, "projects.ps1"));
        var roots = Path.Combine(_dir.Path, "roots");
        Directory.CreateDirectory(Path.Combine(roots, "alpha"));
        Directory.CreateDirectory(Path.Combine(roots, "beta"));
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "plugin.json")))!;
        manifest["run"]!["env"]!["PROJECT_ROOTS"] = roots;
        File.WriteAllText(Path.Combine(folder, "plugin.json"), manifest.ToJsonString());

        using var host = new PluginHost(_settings, pipeName: null, manifestDir: plugins);
        host.Start();
        Assert.Single(host.Providers);                      // the chip is there before it runs
        Assert.Contains(host.Statuses(), s => s.Id == "projects" && s.State == "not running");

        var engine = new SearchEngine([], TestData.Usage(_dir), TestData.Aliases(_settings), _settings, () => host.Providers);
        engine.Search(Query.Parse("alp"), TestData.Snapshot());   // starts it
        await Until(() => host.Rows("projects", "projects").Count == 2, 20_000);
        var row = Assert.Single(engine.Search(Query.Parse("alp"), TestData.Snapshot()), r => r.Title == "alpha");
        Assert.Equal(Path.Combine(roots, "alpha"), row.BrowsePath);
        var actions = row.Actions(new ActionContext(TestData.Snapshot(), null));
        Assert.Equal("Open in VS Code", actions[0].Title);
        Assert.Equal(new KeyChord(Key.E, ModifierKeys.Control), actions[0].Shortcut);
        Assert.Contains(actions, a => a.Title == "Open shell here");

        await Assert.ThrowsAsync<ActionFailedException>(() =>
            host.InvokeAsync(host.Rows("projects", "projects")[0], "projects", "nope", false, ""));
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "docs", "plugins"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("repo root");
    }

    private static string? FindOnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim(), exe)).FirstOrDefault(File.Exists);
}
