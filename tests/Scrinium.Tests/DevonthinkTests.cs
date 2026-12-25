using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Scrinium.Core;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>DEVONthink through the core's MCP client: the operations over a fake transport, the HTTP transport (JSON and event stream, token, session) and, when asked, the real one.</summary>
[Collection("devonthink")]
public sealed class DevonthinkTests : IDisposable
{
    /// <summary>Answers the JSON-RPC calls with what each tool is told to say.</summary>
    sealed class FakeTransport : IMcpTransport
    {
        public readonly Dictionary<string, Func<JsonObject, string>> Tools = new();
        public readonly List<string> Calls = new();

        public Task<JsonNode> SendAsync(JsonObject message, CancellationToken ct)
        {
            var method = message["method"]!.GetValue<string>();
            if (message["id"] == null) return Task.FromResult<JsonNode>(null);
            var id = message["id"]!.GetValue<int>();
            if (method == "initialize") return Task.FromResult<JsonNode>(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() });
            var name = message["params"]!["name"]!.GetValue<string>();
            Calls.Add(name);
            var arguments = message["params"]!["arguments"]!.AsObject();
            var result = new JsonObject();
            try { result["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = Tools[name](arguments) }); }
            catch (InvalidOperationException ex) { result["isError"] = true; result["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = ex.Message }); }
            return Task.FromResult<JsonNode>(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
        }

        public ValueTask DisposeAsync() => default;
    }

    readonly FakeTransport _fake = new();
    readonly DevonthinkSettings _settings = new() { Host = "mac", Port = 8420, MaxResults = 50 };

    public DevonthinkTests() { DevonthinkService.Connector = (_, _, ct) => McpClient.ConnectAsync(_fake, ct); }
    public void Dispose() { DevonthinkService.Connector = DevonthinkService.ConnectAsync; }

    static string Record(string uuid, string name, string type, string kind = "PDF") =>
        new JsonObject { ["uuid"] = uuid, ["name"] = name, ["type"] = type, ["kind"] = kind, ["modificationDate"] = "2026-10-01T10:00:00Z", ["databaseUUID"] = "db1", ["databaseName"] = "Archivo", ["location"] = "/Contratos/" }.ToJsonString();

    [Fact]
    public async Task DatabasesAreReadAndSortedByName()
    {
        _fake.Tools["get_databases"] = _ => "[{\"uuid\":\"b\",\"name\":\"Zeta\",\"rootUUID\":\"rb\"},{\"uuid\":\"a\",\"name\":\"Archivo\",\"rootUUID\":\"ra\"},{\"name\":\"sin uuid\"}]";
        var databases = await DevonthinkService.ReadDatabasesAsync(_settings, null, default);
        Assert.Equal(new[] { "Archivo", "Zeta" }, databases.Select(d => d.Name).ToArray());
        Assert.Equal("ra", databases[0].RootUuid);
    }

    [Fact]
    public async Task ChildrenArePagedAndGroupsComeFirst()
    {
        var pages = new List<int>();
        _fake.Tools["get_record_children"] = a =>
        {
            var offset = a["offset"]!.GetValue<int>();
            pages.Add(offset);
            var items = offset == 0
                ? string.Join(",", Enumerable.Range(0, 500).Select(i => Record("d" + i, "Doc " + i.ToString("D3"), "pdf")))
                : Record("g1", "Carpeta", "group", "Group") + "," + Record("d500", "Doc 500", "pdf");
            return "{\"total\":502,\"items\":[" + items + "]}";
        };
        var items = await DevonthinkService.ChildrenAsync(_settings, null, "root", default);
        Assert.Equal(new[] { 0, 500 }, pages);
        Assert.Equal(502, items.Count);
        Assert.True(items[0].IsGroup); // the group, though it came on the second page
        Assert.Equal("x-devonthink-item://g1", items[0].ItemUrl);
    }

    [Fact]
    public async Task SearchPassesTheScopeAndLimitAndMarksWhereTheyAre()
    {
        JsonObject seen = null;
        _fake.Tools["search_records"] = a => { seen = a; return "{\"total\":7,\"results\":[" + Record("r1", "Contrato", "pdf") + "]}"; };
        var result = await DevonthinkService.SearchAsync(_settings, null, "fianza", "db1", "grp", default);
        Assert.Equal("fianza", seen["query"]!.GetValue<string>());
        Assert.Equal("db1", seen["database_uuid"]!.GetValue<string>());
        Assert.Equal("grp", seen["group_uuid"]!.GetValue<string>());
        Assert.Equal(50, seen["limit"]!.GetValue<int>());
        Assert.Equal(7, result.Total);
        Assert.True(result.Items[0].ShowWhere);
    }

    [Fact]
    public async Task TextFallsBackToTheSecondToolAndReadsLooseAnswers()
    {
        _fake.Tools["get_record_text"] = _ => throw new InvalidOperationException("sin texto");
        _fake.Tools["extract_record_content"] = _ => "{\"sections\":[{\"text\":\"Primera parte\"},{\"text\":\"Segunda parte\"}]}";
        var text = await DevonthinkService.TextAsync(_settings, null, "r1", default);
        Assert.Equal("Primera parte\n\nSegunda parte", text);
        Assert.Equal(new[] { "get_record_text", "extract_record_content" }, _fake.Calls.Where(c => c.Contains("record")).ToArray());

        _fake.Tools["extract_record_content"] = _ => throw new InvalidOperationException("nada");
        await Assert.ThrowsAsync<McpException>(() => DevonthinkService.TextAsync(_settings, null, "r1", default));
    }

    [Fact]
    public async Task AToolErrorIsAMessageNotACrash()
    {
        _fake.Tools["get_databases"] = _ => throw new InvalidOperationException("DEVONthink está ocupado");
        var ex = await Assert.ThrowsAsync<McpException>(() => DevonthinkService.ReadDatabasesAsync(_settings, null, default));
        Assert.Contains("DEVONthink está ocupado", ex.Message);
    }

    [Fact]
    public async Task HttpTransportSendsTheTokenKeepsTheSessionAndReadsJsonAndEventStreams()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var sessions = new List<string>();
        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch { return; }
                if (c.Request.Headers["Authorization"] != "Bearer secreto") { c.Response.StatusCode = 401; c.Response.Close(); continue; }
                sessions.Add(c.Request.Headers["Mcp-Session-Id"] ?? "");
                var body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
                var message = JsonNode.Parse(body)!;
                c.Response.Headers["Mcp-Session-Id"] = "sesion-1";
                if (message["id"] == null) { c.Response.StatusCode = 202; c.Response.Close(); continue; }
                var id = message["id"]!.GetValue<int>();
                object result = message["method"]!.GetValue<string>() == "initialize"
                    ? new { }
                    : new { content = new[] { new { type = "text", text = "[{\"uuid\":\"a\",\"name\":\"Archivo\",\"rootUUID\":\"ra\"}]" } } };
                var json = System.Text.Json.JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result });
                var asStream = message["method"]!.GetValue<string>() == "tools/call"; // the tool answer comes as an event stream
                var payload = Encoding.UTF8.GetBytes(asStream ? "event: message\ndata: " + json + "\n\n" : json);
                c.Response.ContentType = asStream ? "text/event-stream" : "application/json";
                await c.Response.OutputStream.WriteAsync(payload);
                c.Response.Close();
            }
        });
        try
        {
            DevonthinkService.Connector = DevonthinkService.ConnectAsync; // the real transport
            var settings = new DevonthinkSettings { Host = "127.0.0.1", Port = port };
            var databases = await DevonthinkService.ReadDatabasesAsync(settings, "secreto", default);
            Assert.Single(databases);
            Assert.Equal("", sessions[0]);                  // the first request has no session yet
            Assert.All(sessions.Skip(1), s => Assert.Equal("sesion-1", s)); // the next ones carry it
            var ex = await Assert.ThrowsAsync<McpException>(() => DevonthinkService.ReadDatabasesAsync(settings, "incorrecto", default));
            Assert.Contains("401", ex.Message);
        }
        finally { listener.Close(); await server; }
    }

    [Fact]
    public async Task AHostThatIsDownIsAHelpfulMessage()
    {
        DevonthinkService.Connector = DevonthinkService.ConnectAsync;
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var ex = await Assert.ThrowsAsync<McpException>(() => DevonthinkService.ReadDatabasesAsync(new DevonthinkSettings { Host = "127.0.0.1", Port = port }, null, default));
        Assert.Contains("DEVONthink", ex.Message);
        Assert.Throws<McpException>(() => HttpMcpTransport.EndpointFor("", 8420));
    }

    /// <summary>With DEVONthink open on this Mac: set SCRINIUM_TEST_DEVONTHINK=1. Reads only (databases and the children of the first one), through DEVONthink's own helper.</summary>
    [Fact]
    public async Task TheRealDevonthinkAnswersThroughItsHelper()
    {
        if (Environment.GetEnvironmentVariable("SCRINIUM_TEST_DEVONTHINK") != "1") return;
        DevonthinkService.Connector = DevonthinkService.ConnectAsync;
        var settings = new DevonthinkSettings { Transport = DevonthinkSettings.TransportStdio };
        var databases = await DevonthinkService.ReadDatabasesAsync(settings, null, default);
        Assert.NotEmpty(databases);
        var children = await DevonthinkService.ChildrenAsync(settings, null, databases[0].RootUuid, default);
        Assert.NotNull(children);
    }
}
