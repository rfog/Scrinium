using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Scrinium.Core
{
    internal sealed class McpException : Exception
    {
        public McpException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>How this computer reaches DEVONthink on the Mac (per computer: config.json, never the shared file). The token is in the SecretStore.</summary>
    internal sealed class DevonthinkSettings
    {
        /// <summary>Shows the «DEVONthink» branch under the Inbox.</summary>
        public bool Enabled { get; set; }

        /// <summary>Name or IP of the Mac (LAN or VPN). Its MCP server listens on every interface.</summary>
        public string Host { get; set; } = "";
        public int Port { get; set; } = 8420;
        public int MaxResults { get; set; } = 200;

        public const string TransportHttp = "Http";
        public const string TransportStdio = "Stdio";

        /// <summary><see cref="TransportHttp"/>: DEVONthink's MCP server on <see cref="Host"/>:<see cref="Port"/> with a token (any computer); <see cref="TransportStdio"/>: its MCP helper as a child process of the Mac (no port, no token).</summary>
        public string Transport { get; set; } = TransportHttp;

        /// <summary>The helper for the stdio transport; empty = the one inside DEVONthink.app.</summary>
        public string StdioCommand { get; set; } = "";

        /// <summary>The databases read last time, and which of them the tree shows. Empty = read them when the branch opens, and show all.</summary>
        public List<DevonthinkDatabase> Databases { get; set; } = new List<DevonthinkDatabase>();
    }

    internal sealed class DevonthinkDatabase
    {
        public string Name { get; set; } = "";
        public string Uuid { get; set; } = "";
        public string RootUuid { get; set; } = "";
        public bool Show { get; set; } = true;
    }

    /// <summary>A database or group in the tree: what the list shows when it is selected.</summary>
    internal sealed class DevonthinkGroup
    {
        public DevonthinkGroup(string databaseUuid, string databaseName, string groupUuid, string title, bool isDatabase)
        {
            DatabaseUuid = databaseUuid;
            DatabaseName = databaseName;
            GroupUuid = groupUuid;
            Title = title;
            IsDatabase = isDatabase;
        }

        public string DatabaseUuid { get; }
        public string DatabaseName { get; }
        public string GroupUuid { get; }
        public string Title { get; }
        public bool IsDatabase { get; }
        public string Path => IsDatabase ? DatabaseName : DatabaseName + " › " + Title;
    }

    /// <summary>A record of DEVONthink in the list: a group to go into, or a document to preview as text.</summary>
    internal sealed class DevonthinkItem
    {
        public DevonthinkItem(string uuid, string name, string type, string kind, DateTime modified, string databaseUuid, string databaseName, string location)
        {
            Uuid = uuid;
            Name = name;
            Type = type;
            Kind = kind;
            Modified = modified;
            DatabaseUuid = databaseUuid;
            DatabaseName = databaseName;
            Location = location;
        }

        public string Uuid { get; }
        public string Name { get; }
        public string Type { get; }
        public string Kind { get; }
        public DateTime Modified { get; }
        public string DatabaseUuid { get; }
        public string DatabaseName { get; }
        public string Location { get; }

        /// <summary>Set for search results, whose rows say where each record is.</summary>
        public bool ShowWhere { get; set; }

        /// <summary>Groups and smart groups (whose type DEVONthink spells in more than one way): they hold records instead of being a document.</summary>
        public bool IsGroup => Type.IndexOf("group", StringComparison.OrdinalIgnoreCase) >= 0 || Kind.IndexOf("group", StringComparison.OrdinalIgnoreCase) >= 0;
        public bool IsDatabase => Kind == DevonthinkService.DatabaseKind;
        public string ItemUrl => "x-devonthink-item://" + Uuid;
        public string Icon => IsDatabase ? "Database" : IsGroup ? (Kind.IndexOf("smart", StringComparison.OrdinalIgnoreCase) >= 0 ? "FolderSearchOutline" : "FolderOutline") : "FileDocumentOutline";

        public string Details => string.Join(" · ", new[]
        {
            IsDatabase ? Kind : IsGroup ? (Kind.IndexOf("smart", StringComparison.OrdinalIgnoreCase) >= 0 ? "Grupo inteligente" : "Grupo") : Kind,
            Modified == DateTime.MinValue ? "" : Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            ShowWhere ? DatabaseName + (Location.Length > 1 ? " " + Location : "") : "",
        }.Where(part => !string.IsNullOrWhiteSpace(part)));

        public string Tooltip => Name + "\n" + DatabaseName + Location;
        public override string ToString() => Name;
    }

    internal sealed class DevonthinkSearchResult
    {
        public DevonthinkSearchResult(List<DevonthinkItem> items, int total) { Items = items; Total = total; }
        public List<DevonthinkItem> Items { get; }
        public int Total { get; }
    }

    /// <summary>
    /// DEVONthink of the Mac through its MCP server, read-only tools only (databases, children of a group, search, the text of a record), as
    /// AnaquelMac does. Each operation opens its own session. The record's file is on the Mac, so the preview is its text sent over the network.
    /// </summary>
    internal static class DevonthinkService
    {
        public const string TokenSecret = "devonthink-mcp-token";
        public const string DatabaseKind = "Base de datos";

        /// <summary>Opens a session with DEVONthink through the transport the settings ask for.</summary>
        public static async Task<McpClient> ConnectAsync(DevonthinkSettings settings, string token, CancellationToken ct)
        {
            IMcpTransport transport = settings.Transport == DevonthinkSettings.TransportStdio
                ? new StdioMcpTransport(settings.StdioCommand)
                : new HttpMcpTransport(settings.Host, settings.Port, token);
            try { return await McpClient.ConnectAsync(transport, ct).ConfigureAwait(false); }
            catch
            {
                await transport.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>For tests and callers with their own transport: the same operations over a session already opened by <paramref name="connect"/>.</summary>
        internal static Func<DevonthinkSettings, string, CancellationToken, Task<McpClient>> Connector = ConnectAsync;

        public static async Task<List<DevonthinkDatabase>> ReadDatabasesAsync(DevonthinkSettings settings, string token, CancellationToken ct)
        {
            await using (var client = await Connector(settings, token, ct).ConfigureAwait(false))
            {
                var databases = new List<DevonthinkDatabase>();
                foreach (var entry in Array(JsonNode.Parse(await client.CallToolAsync("get_databases", new JsonObject(), ct).ConfigureAwait(false))))
                {
                    var uuid = entry?["uuid"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(uuid)) continue;
                    databases.Add(new DevonthinkDatabase
                    {
                        Name = entry["name"]?.GetValue<string>() ?? uuid,
                        Uuid = uuid,
                        RootUuid = entry["rootUUID"]?.GetValue<string>() ?? "",
                    });
                }
                return databases.OrderBy(database => database.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        /// <summary>Everything inside a group (pages of 500 until the total), groups first.</summary>
        public static async Task<List<DevonthinkItem>> ChildrenAsync(DevonthinkSettings settings, string token, string groupUuid, CancellationToken ct)
        {
            await using (var client = await Connector(settings, token, ct).ConfigureAwait(false))
            {
                var items = new List<DevonthinkItem>();
                for (var offset = 0; ; offset += 500)
                {
                    var page = JsonNode.Parse(await client.CallToolAsync("get_record_children",
                        new JsonObject { ["uuid"] = groupUuid, ["offset"] = offset, ["limit"] = 500 }, ct).ConfigureAwait(false));
                    var batch = page?["items"] as JsonArray ?? new JsonArray();
                    items.AddRange(batch.Select(ToItem).Where(item => item != null));
                    var total = page?["total"]?.GetValue<int>() ?? 0;
                    if (batch.Count == 0 || offset + batch.Count >= total || offset >= 50000) break;
                }
                return items.OrderBy(item => item.IsGroup ? 0 : 1).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        /// <param name="databaseUuid">Null = every open database.</param>
        /// <param name="groupUuid">Only inside this group (and its subgroups), or null.</param>
        public static async Task<DevonthinkSearchResult> SearchAsync(DevonthinkSettings settings, string token, string query, string databaseUuid, string groupUuid, CancellationToken ct)
        {
            await using (var client = await Connector(settings, token, ct).ConfigureAwait(false))
            {
                var arguments = new JsonObject { ["query"] = query, ["limit"] = Math.Max(1, Math.Min(settings.MaxResults, 1000)) };
                if (!string.IsNullOrEmpty(databaseUuid)) arguments["database_uuid"] = databaseUuid;
                if (!string.IsNullOrEmpty(groupUuid)) arguments["group_uuid"] = groupUuid;
                var root = JsonNode.Parse(await client.CallToolAsync("search_records", arguments, ct).ConfigureAwait(false)) ?? throw new McpException("Respuesta vacía de search_records.");
                var items = (root["results"] as JsonArray ?? new JsonArray()).Select(ToItem).Where(item => item != null).ToList();
                foreach (var item in items) item.ShowWhere = true;
                return new DevonthinkSearchResult(items, root["total"]?.GetValue<int>() ?? items.Count);
            }
        }

        /// <summary>
        /// The text of a document, for the preview: <c>get_record_text</c> (its plain text, which DEVONthink also has for PDFs) and, when that gives
        /// nothing, <c>extract_record_content</c>. Their answers are read loosely (plain text, or JSON with the text in a field or in sections),
        /// because only the browsing tools were measured on the Mac. Null when neither gives text.
        /// </summary>
        public static async Task<string> TextAsync(DevonthinkSettings settings, string token, string uuid, CancellationToken ct)
        {
            await using (var client = await Connector(settings, token, ct).ConfigureAwait(false))
            {
                McpException first = null;
                foreach (var tool in new[] { "get_record_text", "extract_record_content" })
                {
                    try
                    {
                        var text = TextOf(await client.CallToolAsync(tool, new JsonObject { ["uuid"] = uuid }, ct).ConfigureAwait(false));
                        if (!string.IsNullOrWhiteSpace(text)) return text;
                    }
                    catch (McpException ex) { first = first ?? ex; }
                }
                if (first != null) throw first;
                return null;
            }
        }

        /// <summary>The text inside a tool's answer: the answer itself, or the first text field of its JSON, or its sections joined.</summary>
        internal static string TextOf(string answer)
        {
            if (string.IsNullOrWhiteSpace(answer)) return null;
            var trimmed = answer.TrimStart();
            if (!trimmed.StartsWith("{") && !trimmed.StartsWith("[")) return answer;
            JsonNode node;
            try { node = JsonNode.Parse(answer); }
            catch (System.Text.Json.JsonException) { return answer; }
            return FromNode(node) ?? answer;
        }

        static string FromNode(JsonNode node)
        {
            if (node is JsonValue value) return value.TryGetValue<string>(out var s) ? s : null;
            if (node is JsonArray array)
            {
                var parts = array.Select(FromNode).Where(part => !string.IsNullOrWhiteSpace(part)).ToList();
                return parts.Count == 0 ? null : string.Join("\n\n", parts);
            }
            if (node is JsonObject obj)
            {
                foreach (var key in new[] { "text", "plainText", "plain_text", "content", "markdown", "body" })
                {
                    var found = obj[key] == null ? null : FromNode(obj[key]);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
                foreach (var key in new[] { "sections", "pages", "chunks", "items" })
                {
                    var found = obj[key] == null ? null : FromNode(obj[key]);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
            }
            return null;
        }

        static IEnumerable<JsonNode> Array(JsonNode node) => node as JsonArray ?? (node?["databases"] as JsonArray) ?? new JsonArray();

        static DevonthinkItem ToItem(JsonNode node)
        {
            var uuid = node?["uuid"]?.GetValue<string>();
            if (string.IsNullOrEmpty(uuid)) return null;
            string Text(string name) => node[name]?.GetValue<string>() ?? "";
            var modified = DateTime.TryParse(Text("modificationDate"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeLocal, out var date)
                ? date : DateTime.MinValue;
            return new DevonthinkItem(uuid, Text("name"), Text("type"), Text("kind"), modified, Text("databaseUUID"), Text("databaseName"), Text("location"));
        }
    }
}
