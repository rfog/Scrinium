using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>One way of exchanging JSON-RPC messages with an MCP server (DEVONthink's): over HTTP, or through the helper process of the same Mac.</summary>
    internal interface IMcpTransport : IAsyncDisposable
    {
        /// <summary>Sends a request and returns its JSON-RPC response, or null for a notification (no id).</summary>
        Task<JsonNode> SendAsync(JsonObject message, CancellationToken ct);
    }

    /// <summary>
    /// A minimal MCP client: initialise, then call tools. It is used per operation (connect, call, dispose), so there is no session state to keep alive between clicks.
    /// What carries the messages is the <see cref="IMcpTransport"/>: HTTP with a bearer token from any computer, or the helper of DEVONthink as a child process on the Mac.
    /// </summary>
    internal sealed class McpClient : IAsyncDisposable
    {
        const string ProtocolVersion = "2025-03-26";

        readonly IMcpTransport _transport;
        int _nextId;

        McpClient(IMcpTransport transport) { _transport = transport; }

        public static async Task<McpClient> ConnectAsync(IMcpTransport transport, CancellationToken ct)
        {
            var client = new McpClient(transport);
            try
            {
                await client.RequestAsync("initialize", new JsonObject
                {
                    ["protocolVersion"] = ProtocolVersion,
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "Scrinium", ["version"] = "1" },
                }, ct).ConfigureAwait(false);
                await transport.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, ct).ConfigureAwait(false);
                return client;
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>Calls a tool and returns the text of its answer (DEVONthink answers with one JSON document as text).</summary>
        public async Task<string> CallToolAsync(string name, JsonObject arguments, CancellationToken ct)
        {
            var result = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments }, ct).ConfigureAwait(false);
            var text = string.Concat((result?["content"] as JsonArray ?? new JsonArray())
                .Select(part => part?["type"]?.GetValue<string>() == "text" ? part["text"]?.GetValue<string>() : null)
                .Where(t => t != null));
            if (result?["isError"]?.GetValue<bool>() == true) throw new McpException("DEVONthink devolvió un error en «" + name + "»: " + text);
            return text;
        }

        public ValueTask DisposeAsync() => _transport.DisposeAsync();

        async Task<JsonNode> RequestAsync(string method, JsonObject parameters, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var response = await _transport.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, ct).ConfigureAwait(false)
                           ?? throw new McpException("El servidor MCP no respondió a «" + method + "».");
            var error = response["error"];
            if (error != null) throw new McpException("Error MCP en «" + method + "»: " + (error["message"]?.GetValue<string>() ?? error.ToJsonString()));
            return response["result"];
        }
    }

    /// <summary>MCP over HTTP (JSON-RPC in POST bodies; the answer is plain JSON or a one-event stream) with a bearer token, to any host.</summary>
    internal sealed class HttpMcpTransport : IMcpTransport
    {
        // One HttpClient for the process; each operation has its own timeout through the cancellation token
        static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        readonly Uri _endpoint;
        readonly string _token;
        string _sessionId;

        public HttpMcpTransport(string host, int port, string token)
        {
            _endpoint = EndpointFor(host, port);
            _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }

        public static Uri EndpointFor(string host, int port)
        {
            var name = (host ?? "").Trim();
            if (name.Length == 0) throw new McpException("Falta el nombre o la IP del Mac (Configuración › DEVONthink).");
            // An IPv6 address goes between brackets in a URL
            if (name.Contains(":") && !name.StartsWith("[")) name = "[" + name + "]";
            if (!Uri.TryCreate("http://" + name + ":" + port + "/mcp", UriKind.Absolute, out var uri))
                throw new McpException("«" + host + "» no es un nombre ni una IP válidos.");
            return uri;
        }

        public async Task<JsonNode> SendAsync(JsonObject message, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") })
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                if (_token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                if (_sessionId != null) request.Headers.Add("Mcp-Session-Id", _sessionId);

                HttpResponseMessage response;
                try { response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false); }
                catch (HttpRequestException ex)
                {
                    throw new McpException("No se pudo conectar con DEVONthink en " + _endpoint.Host + ":" + _endpoint.Port +
                                           " (¿está el Mac encendido y despierto, DEVONthink abierto y su servidor MCP activo?): " + Innermost(ex), ex);
                }

                using (response)
                {
                    if (response.Headers.TryGetValues("Mcp-Session-Id", out var session)) _sessionId = session.FirstOrDefault();
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                        throw new McpException("El servidor MCP de DEVONthink rechazó el token (401). Revisa el token en Configuración › DEVONthink.");
                    var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new McpException("El servidor MCP de DEVONthink respondió HTTP " + (int)response.StatusCode + ": " + (body.Length > 200 ? body.Substring(0, 200) + "…" : body));
                    if (message["id"] == null || string.IsNullOrWhiteSpace(body)) return null;

                    if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
                    {
                        // Each event carries one message in its data: lines; the one with an id is the answer
                        foreach (var data in body.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l.Substring(5).Trim()))
                        {
                            var node = JsonNode.Parse(data);
                            if (node?["id"] != null) return node;
                        }
                        return null;
                    }

                    return JsonNode.Parse(body);
                }
            }
        }

        public ValueTask DisposeAsync() => default; // the HttpClient is shared; a session is not closed explicitly (the server drops idle ones)

        static string Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex.Message;
        }
    }

    /// <summary>MCP over a child process's stdin/stdout, one JSON message per line: DEVONthink's own helper on the Mac. Needs no port and no token.</summary>
    internal sealed class StdioMcpTransport : IMcpTransport
    {
        public const string DefaultCommand = "/Applications/DEVONthink.app/Contents/Library/LoginItems/DEVONthink MCP.app/Contents/MacOS/DEVONthink MCP";

        static readonly TimeSpan ReplyTimeout = TimeSpan.FromMinutes(5);

        readonly Process _process;
        readonly Dictionary<int, TaskCompletionSource<JsonNode>> _pending = new Dictionary<int, TaskCompletionSource<JsonNode>>();
        readonly object _gate = new object();

        public StdioMcpTransport(string command)
        {
            var path = string.IsNullOrWhiteSpace(command) ? DefaultCommand : command;
            if (!File.Exists(path)) throw new McpException("No se encuentra el ayudante MCP de DEVONthink en '" + path + "'.");

            var info = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add("--stdio");
            _process = Process.Start(info) ?? throw new McpException("No se pudo iniciar el ayudante MCP de DEVONthink.");

            // The helper logs to stderr; an unread pipe would eventually block it
            _process.ErrorDataReceived += (_, _) => { };
            _process.BeginErrorReadLine();
            _ = Task.Run(ReadLoopAsync);
        }

        public async Task<JsonNode> SendAsync(JsonObject message, CancellationToken ct)
        {
            TaskCompletionSource<JsonNode> completion = null;
            if (message["id"]?.GetValue<int>() is int id)
            {
                completion = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate) _pending[id] = completion;
            }

            await _process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            return completion == null ? null : await completion.Task.WaitAsync(ReplyTimeout, ct).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                _process.StandardInput.Close();
                if (!_process.WaitForExit(2_000)) _process.Kill(true);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException)
            {
                PlatformServices.Log.Warn("DEVONthink: no se pudo cerrar limpiamente el ayudante MCP: " + ex.Message);
            }

            _process.Dispose();
            return default;
        }

        async Task ReadLoopAsync()
        {
            try
            {
                string line;
                while ((line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    // The helper may print banners to stdout too; only JSON objects are protocol messages
                    if (!line.StartsWith("{")) continue;
                    var node = JsonNode.Parse(line);
                    if (node?["id"]?.GetValue<int>() is int id)
                    {
                        TaskCompletionSource<JsonNode> completion;
                        lock (_gate) { _pending.TryGetValue(id, out completion); _pending.Remove(id); }
                        completion?.TrySetResult(node);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is ObjectDisposedException)
            {
                // Falls through to failing whatever is still waiting
            }

            lock (_gate)
            {
                foreach (var completion in _pending.Values) completion.TrySetException(new McpException("El ayudante MCP de DEVONthink terminó antes de responder."));
                _pending.Clear();
            }
        }
    }
}
