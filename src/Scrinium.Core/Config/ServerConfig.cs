using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scrinium.Core
{
    /// <summary>What the desktop app of this computer knows that its server must use too: its folders and aliases, the AI connection, the tools.</summary>
    internal sealed class ServerConfigSource
    {
        public string InboxFolder { get; set; } = "";
        public string IndexFolder { get; set; } = "";
        public string SharedFolder { get; set; } = "";
        public IDictionary<string, string> Roots { get; set; } = new Dictionary<string, string>();
        public bool DownloadOnlineFiles { get; set; }
        public bool NamesFirst { get; set; }
        public bool LaminaPdfText { get; set; }
        public AiSettings Ai { get; set; } = new AiSettings();
        public string ToolsFolder { get; set; } = "";

        /// <summary>Where the app keeps what «Verificar ficheros» has accepted: the server answers the other computers with it.</summary>
        public string VerifyFolder { get; set; } = "";

        /// <summary>The user's style for Markdown notes; empty = the built-in one.</summary>
        public string MarkdownCss { get; set; } = "";

        /// <summary>The app's bases: the server only needs them when there is no shared profile to read them from.</summary>
        public List<string> Bases { get; set; } = new List<string>();

        /// <summary>The names of those bases (only used, like them, when there is no shared profile).</summary>
        public Dictionary<string, string> BaseNames { get; set; } = new Dictionary<string, string>();

        /// <summary>The bases of this computer only: the server is on the same computer, so it uses them whether or not there is a shared profile.</summary>
        public List<LocalBase> LocalBases { get; set; } = new List<LocalBase>();
    }

    /// <summary>One setting that differs between the server and the app, as shown to the person.</summary>
    internal sealed class ServerConfigChange
    {
        public string Label { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        public override string ToString() => Label + ": " + From + " → " + To;
    }

    /// <summary>
    /// The server's machine.json as seen by the app of the same computer. It works on the JSON and not on <see cref="MachineSettings"/>, so keys only the server has
    /// (a newer version's, or «Calibre») stay as they are. The web block belongs to the server: the app only touches the fields its tab shows.
    /// </summary>
    internal static class ServerConfig
    {
        // Readable accents and paths: this file is also opened by hand
        internal static readonly JsonSerializerOptions Indented = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            ["InboxFolder"] = "Inbox",
            ["IndexFolder"] = "Carpeta de índices",
            ["IndexReadOnly"] = "Índices en solo lectura",
            ["SharedFolder"] = "Carpeta compartida",
            ["Roots"] = "Alias de carpetas",
            ["DownloadOnlineFiles"] = "Descargar lo que está solo en la nube",
            ["NamesFirst"] = "Indexar los nombres primero",
            ["LaminaPdfText"] = "Leer los PDF con LaminaPDF",
            ["ToolsFolder"] = "Carpeta de herramientas",
            ["VerifyFolder"] = "Carpeta de las verificaciones",
            ["MarkdownCss"] = "Estilo de los Markdown",
            ["Bases"] = "Bases",
            ["BaseNames"] = "Nombres de las bases",
            ["LocalBases"] = "Bases de este equipo",
        };

        static readonly Dictionary<string, string> AiLabels = new Dictionary<string, string>
        {
            ["Provider"] = "IA: proveedor",
            ["LmStudioUrl"] = "IA: dirección de LM Studio",
            ["LmStudioModel"] = "IA: modelo de LM Studio",
            ["GeminiModel"] = "IA: modelo de Gemini",
            ["ClaudeModel"] = "IA: modelo de Claude",
            ["Temperature"] = "IA: temperatura",
            ["Language"] = "IA: idioma",
            ["TaskModels"] = "IA: modelo por tarea",
            ["ExtraModels"] = "IA: modelos añadidos",
            ["LocalModels"] = "IA: modelos de LM Studio conocidos",
            ["LmStudioNativeApi"] = "IA: API propia de LM Studio",
            ["LmStudioProfiles"] = "IA: perfiles de LM Studio",
        };

        public static JsonObject Read(string dataDir)
        {
            var path = MachineSettings.PathIn(dataDir);
            if (!File.Exists(path)) return new JsonObject();
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("machine.json no es un objeto.");
        }

        /// <summary>The previous version stays beside it, as «machine.json.anterior», to undo by hand.</summary>
        public static void Write(string dataDir, JsonObject machine)
        {
            var path = MachineSettings.PathIn(dataDir);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, machine.ToJsonString(Indented), new UTF8Encoding(false));
                if (File.Exists(path)) File.Copy(path, path + ".anterior", true);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        /// <summary>The keys that come from the app, with the values it would write. A key that is absent here is removed from the server's file.</summary>
        static JsonObject Desired(ServerConfigSource app)
        {
            var desired = new JsonObject
            {
                ["InboxFolder"] = app.InboxFolder ?? "",
                ["IndexFolder"] = app.IndexFolder ?? "",
                // The app writes the indexes and the server only reads them (D13)
                ["IndexReadOnly"] = true,
                ["DownloadOnlineFiles"] = app.DownloadOnlineFiles,
                ["NamesFirst"] = app.NamesFirst,
                ["LaminaPdfText"] = app.LaminaPdfText,
                ["Ai"] = AiNode(app.Ai),
            };
            if (!string.IsNullOrWhiteSpace(app.SharedFolder)) desired["SharedFolder"] = app.SharedFolder;
            else
            {
                desired["Bases"] = JsonSerializer.SerializeToNode(app.Bases ?? new List<string>());
                if (app.BaseNames != null && app.BaseNames.Count > 0) desired["BaseNames"] = JsonSerializer.SerializeToNode(new Dictionary<string, string>(app.BaseNames));
            }
            if (app.LocalBases != null && app.LocalBases.Count > 0) desired["LocalBases"] = JsonSerializer.SerializeToNode(app.LocalBases);
            if (app.Roots != null && app.Roots.Count > 0) desired["Roots"] = JsonSerializer.SerializeToNode(new Dictionary<string, string>(app.Roots));
            if (!string.IsNullOrWhiteSpace(app.ToolsFolder)) desired["ToolsFolder"] = app.ToolsFolder;
            if (!string.IsNullOrWhiteSpace(app.VerifyFolder)) desired["VerifyFolder"] = app.VerifyFolder;
            if (!string.IsNullOrWhiteSpace(app.MarkdownCss)) desired["MarkdownCss"] = app.MarkdownCss;
            return desired;
        }

        // Nobody is there to answer the question a server would ask before falling back to the default model
        static JsonNode AiNode(AiSettings ai)
        {
            var node = JsonSerializer.SerializeToNode(ai ?? new AiSettings());
            node["AskBeforeFallback"] = false;
            return node;
        }

        static readonly string[] ManagedKeys = { "InboxFolder", "IndexFolder", "IndexReadOnly", "SharedFolder", "Roots", "DownloadOnlineFiles", "NamesFirst", "LaminaPdfText", "ToolsFolder", "VerifyFolder", "MarkdownCss", "Bases", "BaseNames", "LocalBases", "Ai" };

        /// <summary>A copy of the server's file with everything that comes from the app replaced; the rest is left as it was.</summary>
        public static JsonObject Apply(JsonObject server, ServerConfigSource app)
        {
            var result = (JsonObject)server.DeepClone();
            var desired = Desired(app);
            foreach (var key in ManagedKeys)
            {
                if (desired[key] == null) result.Remove(key);
                else result[key] = desired[key].DeepClone();
            }
            return result;
        }

        /// <summary>What would change on the server if the app's settings were copied now. Empty = they are the same.</summary>
        public static List<ServerConfigChange> Differences(JsonObject server, ServerConfigSource app)
        {
            var changes = new List<ServerConfigChange>();
            var desired = Desired(app);
            foreach (var key in ManagedKeys)
            {
                if (key == "Ai") continue;
                var from = server[key];
                var to = desired[key];
                if (Same(from, to)) continue;
                // A whole style sheet would not fit in the list
                if (key == "MarkdownCss") changes.Add(new ServerConfigChange { Label = Labels[key], From = IsEmpty(from) ? "el de serie" : "otro", To = IsEmpty(to) ? "el de serie" : "el de la aplicación" });
                else changes.Add(new ServerConfigChange { Label = Labels[key], From = Show(from), To = Show(to) });
            }

            // Both through the class, so a key the file lacks counts as its default and not as a difference
            var serverAi = server["Ai"] as JsonObject;
            var fromAi = AiNode(ReadAi(serverAi)).AsObject();
            var toAi = desired["Ai"].AsObject();
            if (serverAi == null) changes.Add(new ServerConfigChange { Label = "IA", From = "sin configurar", To = Show(toAi["Provider"]) });
            else
                foreach (var property in toAi)
                    if (!JsonNode.DeepEquals(fromAi[property.Key], property.Value))
                        changes.Add(new ServerConfigChange { Label = AiLabels.TryGetValue(property.Key, out var label) ? label : "IA: " + property.Key, From = Show(fromAi[property.Key]), To = Show(property.Value) });
            return changes;
        }

        static AiSettings ReadAi(JsonObject node)
        {
            if (node == null) return new AiSettings();
            try { return node.Deserialize<AiSettings>() ?? new AiSettings(); }
            catch (JsonException) { return new AiSettings(); }
        }

        // A missing key, an empty text and an unset switch all mean the same thing to the server; Windows paths are not case-sensitive
        static bool Same(JsonNode a, JsonNode b)
        {
            if (IsEmpty(a) && IsEmpty(b)) return true;
            if (IsEmpty(a) || IsEmpty(b)) return false;
            if (a is JsonValue && b is JsonValue && a.GetValueKind() == JsonValueKind.String && b.GetValueKind() == JsonValueKind.String)
                return string.Equals(TrimPath(a.GetValue<string>()), TrimPath(b.GetValue<string>()), StringComparison.OrdinalIgnoreCase);
            return JsonNode.DeepEquals(a, b);
        }

        static string TrimPath(string path) => path.Length > 3 ? path.TrimEnd('\\', '/') : path;

        static bool IsEmpty(JsonNode node) => node switch
        {
            null => true,
            JsonObject o => o.Count == 0,
            JsonArray a => a.Count == 0,
            JsonValue v => v.GetValueKind() == JsonValueKind.False || v.GetValueKind() == JsonValueKind.Null || (v.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetValue<string>())),
            _ => false,
        };

        static string Show(JsonNode node)
        {
            if (IsEmpty(node) && node?.GetValueKind() != JsonValueKind.False) return "(nada)";
            string text = node switch
            {
                JsonObject o => string.Join("; ", o.Select(p => p.Key + " = " + Show(p.Value))),
                JsonArray a => string.Join(", ", a.Select(Show)),
                _ => node.GetValueKind() switch
                {
                    JsonValueKind.True => "sí",
                    JsonValueKind.False => "no",
                    JsonValueKind.String => node.GetValue<string>(),
                    _ => node.ToJsonString(),
                },
            };
            return text.Length > 160 ? text.Substring(0, 157) + "…" : text;
        }

        /// <summary>The server's own switch (not copied from the app): use the cloud model when LM Studio does not answer.</summary>
        public const string CloudFallbackKey = "CloudFallback";

        public static bool ReadCloudFallback(JsonObject server) => server[CloudFallbackKey] is JsonValue value && value.GetValueKind() == JsonValueKind.True;

        public static void SetCloudFallback(JsonObject server, bool on) => server[CloudFallbackKey] = on;

        /// <summary>The web settings of the server's file.</summary>
        public static WebSettings ReadWeb(JsonObject server)
        {
            if (server["Web"] is not JsonObject web) return new WebSettings();
            try { return web.Deserialize<WebSettings>() ?? new WebSettings(); }
            catch (JsonException) { return new WebSettings(); }
        }

        /// <summary>Writes the fields the app's tab edits; the password and token hashes, the upload limit and whatever else the block holds stay.</summary>
        public static void SetWeb(JsonObject server, WebSettings values)
        {
            if (server["Web"] is not JsonObject web) server["Web"] = web = new JsonObject();
            web["Enabled"] = true;
            web["Lan"] = values.Lan;
            web["Port"] = values.Port;
            web["Https"] = values.Https;
            web["AllowDownloads"] = values.AllowDownloads;
            web["AllowUploads"] = values.AllowUploads;
            web["AllowInbox"] = values.AllowInbox;
            web["AllowAnnotations"] = values.AllowAnnotations;
            web["PublishedIndexes"] = JsonSerializer.SerializeToNode(values.PublishedIndexes ?? new List<string>());
        }
    }

    /// <summary>
    /// The feed style sheets on the server's own css folder: it reads those instead of the app's, because the built-in ones (and any edit of them) only live in each data folder.
    /// Sheets the app no longer has are left alone. A name with a path in it is ignored: the names may come from a shared folder.
    /// </summary>
    internal static class ServerStyles
    {
        static string Folder(string dataDir) => Path.Combine(dataDir, "css");

        static bool IsPlainName(string name) => !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name && name.IndexOfAny(new[] { '/', (char)92 }) < 0 && name.EndsWith(".css", StringComparison.OrdinalIgnoreCase);

        // Line endings do not make a sheet different: the same one can be checked out either way
        static bool Same(string a, string b) => string.Equals(a.Replace("\r", ""), b.Replace("\r", ""), StringComparison.Ordinal);

        static IEnumerable<KeyValuePair<string, string>> Outdated(string dataDir, IReadOnlyDictionary<string, string> sheets) =>
            sheets.Where(s => IsPlainName(s.Key) && s.Value != null && !IsUpToDate(Path.Combine(Folder(dataDir), s.Key), s.Value));

        static bool IsUpToDate(string path, string css) => File.Exists(path) && Same(File.ReadAllText(path), css);

        public static List<ServerConfigChange> Differences(string dataDir, IReadOnlyDictionary<string, string> sheets) =>
            Outdated(dataDir, sheets).OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .Select(s => new ServerConfigChange { Label = "Estilo " + s.Key, From = File.Exists(Path.Combine(Folder(dataDir), s.Key)) ? "otro" : "no lo tiene", To = "el de la aplicación" }).ToList();

        /// <summary>Returns how many sheets it wrote.</summary>
        public static int Copy(string dataDir, IReadOnlyDictionary<string, string> sheets)
        {
            var outdated = Outdated(dataDir, sheets).ToList();
            if (outdated.Count == 0) return 0;
            Directory.CreateDirectory(Folder(dataDir));
            foreach (var sheet in outdated)
            {
                var path = Path.Combine(Folder(dataDir), sheet.Key);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, sheet.Value, new UTF8Encoding(false));
                    File.Move(temp, path, true);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            return outdated.Count;
        }
    }

    /// <summary>
    /// What the running server says about itself, in server-status.json of its data folder: when it started, with what, and why it refused the last restart. The app compares
    /// it with machine.json to tell whether a change is waiting for a restart. The file also tells the app that this server restarts itself when asked (older ones do not).
    /// </summary>
    internal sealed class ServerStatus
    {
        public const string FileName = "server-status.json";

        /// <summary>Its presence in the data folder asks the service to restart itself; whoever can write machine.json can ask, no administrator needed.</summary>
        public const string RestartRequestFile = "restart-request";

        public DateTime StartedUtc { get; set; }
        public int Pid { get; set; }
        public string Version { get; set; } = "";
        public int Port { get; set; }
        public bool Https { get; set; }
        public bool Lan { get; set; }
        public bool RunsAsService { get; set; }
        public DateTime RestartRefusedUtc { get; set; }
        public string RestartRefused { get; set; } = "";

        public static ServerStatus Read(string dataDir)
        {
            try
            {
                var path = Path.Combine(dataDir, FileName);
                return File.Exists(path) ? JsonSerializer.Deserialize<ServerStatus>(File.ReadAllText(path)) : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { return null; }
        }

        public void Write(string dataDir)
        {
            var path = Path.Combine(dataDir, FileName);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
