using System.Text.Json;
using System.Text.Json.Nodes;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>How the shared file is read and written. The default is plain files; an app can supply a safer one (macOS coordinates file access with the sync clients).</summary>
    internal interface ISharedFileIO
    {
        /// <summary>The text of the file, or null when it does not exist.</summary>
        string ReadAllText(string path);

        /// <summary>Writes the file so a sync client never uploads it half done.</summary>
        void WriteAllTextAtomic(string path, string text);
    }

    internal sealed class PlainSharedFileIO : ISharedFileIO
    {
        public string ReadAllText(string path) => Scrinium.Feeds.SyncedFile.ReadAllText(path);
        public void WriteAllTextAtomic(string path, string text) => Scrinium.Feeds.SyncedFile.WriteAllText(path, text);
    }

    /// <summary>
    /// Reads and writes the shared settings file (<c>scrinium-shared.json</c>), the same way on every platform. Writing merges against what this computer last
    /// accounted for (<see cref="SharedMerge"/>), so only what it changed is published and another computer's newer values are never put back to old ones.
    /// The merged result is written as JSON, never through <see cref="SharedSettings"/>: keys the class lacks (a newer version's) would be dropped.
    /// </summary>
    internal sealed class SharedConfigStore
    {
        public const string FileName = "scrinium-shared.json";

        static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        readonly ISharedFileIO _io;

        /// <summary>The settings as this computer last accounted for them (when it read or wrote the file), without the stamp of who saved them.</summary>
        JsonNode _baseline;

        public SharedConfigStore(ISharedFileIO io = null) { _io = io ?? new PlainSharedFileIO(); }

        /// <summary>Set when the shared file must not be written (the user chose to load it and the app has not restarted yet).</summary>
        public bool WriteSuspended { get; set; }

        /// <summary>The shared settings with this computer's paths, or null when it does not share or the file is missing or unreadable.</summary>
        public SharedSettings Read(MachineSettings machine)
        {
            var file = machine.SharedFile;
            if (file == null) return null;
            try
            {
                var text = _io.ReadAllText(file);
                if (text == null) return null;
                var settings = JsonSerializer.Deserialize<SharedSettings>(text);
                return settings?.Resolve(machine.Roots);
            }
            catch (Exception ex) { PlatformServices.Log.Warn("SharedConfigStore.Read", ex); return null; }
        }

        /// <summary>Records what this computer now holds (after it applied the file), so the next write publishes only what changes from here.</summary>
        public void AccountFor(SharedSettings current, MachineSettings machine) => _baseline = Plain(current.ToPortable(machine.Roots));

        /// <summary>What a write did.</summary>
        public sealed class WriteResult
        {
            /// <summary>False when there was nothing to publish (the file already says it) or writing is suspended.</summary>
            public bool Written { get; set; }

            /// <summary>The file keeps values another computer saved meanwhile, which this computer has not loaded yet.</summary>
            public bool TookOthers { get; set; }

            /// <summary>The text now in the file (null when nothing was written).</summary>
            public string Text { get; set; }
        }

        /// <summary>The settings as they would be published, without the stamp of who saved them: what a computer accounts for after reading or writing.</summary>
        public static JsonObject Snapshot(SharedSettings current, IDictionary<string, string> roots) => Plain(current.ToPortable(roots));

        /// <summary>Writes the shared file against this store's own baseline (<see cref="AccountFor"/>); skipped when nothing changed.</summary>
        public WriteResult Write(SharedSettings current, MachineSettings machine) => Write(current, machine, _baseline, true);

        /// <summary>
        /// Writes the shared file against <paramref name="baseline"/>, for an app that keeps the baseline itself. Throws <see cref="InvalidDataException"/> when the file
        /// on disk is not JSON, is not an object, or has an object where this version has a list (and the other way round): it is never replaced, to protect what it holds.
        /// </summary>
        public WriteResult Write(SharedSettings current, MachineSettings machine, JsonNode baseline) => Write(current, machine, baseline, false);

        WriteResult Write(SharedSettings current, MachineSettings machine, JsonNode baseline, bool useOwnBaseline)
        {
            var result = new WriteResult();
            if (WriteSuspended) return result;
            var file = machine.SharedFile;
            if (file == null) return result;

            var snapshot = current.ToPortable(machine.Roots);
            var local = Plain(snapshot);
            JsonObject disk = null;
            var text = _io.ReadAllText(file);
            if (text != null)
            {
                try { disk = JsonNode.Parse(text) as JsonObject; }
                catch (JsonException ex) { throw new InvalidDataException(FileName + " contiene JSON no válido; no se ha reemplazado para proteger los datos compartidos.", ex); }
                if (disk == null) throw new InvalidDataException(FileName + " debe contener un objeto JSON; no se ha reemplazado para proteger los datos compartidos.");
                CheckShapes(local, disk);
                disk.Remove("SavedAt");
                disk.Remove("SavedBy");
            }

            // Publish only what this computer changed since it last read or wrote the file; the rest stays as another computer left it
            JsonNode merged = local;
            if (disk != null && baseline != null)
            {
                merged = SharedMerge.Merge(baseline, local, disk);
                if (!JsonNode.DeepEquals(merged, SharedMerge.Overlay(disk, local)))
                {
                    result.TookOthers = true;
                    PlatformServices.Log.Info("Configuración compartida: se respetan los cambios que otro equipo hizo en el fichero desde que se leyó");
                }
            }
            else if (disk != null) merged = SharedMerge.Overlay(disk, local);
            if (disk != null && JsonNode.DeepEquals(merged, disk)) { if (useOwnBaseline) _baseline = local; return result; } // nothing to publish

            var toWrite = new JsonObject
            {
                ["Version"] = merged["Version"]?.DeepClone() ?? snapshot.Version,
                ["SavedBy"] = Environment.MachineName,
                ["SavedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            };
            foreach (var pair in merged.AsObject())
                if (pair.Key != "Version") toWrite[pair.Key] = pair.Value?.DeepClone();

            var output = toWrite.ToJsonString(Options);
            _io.WriteAllTextAtomic(file, output);
            if (useOwnBaseline) _baseline = local;
            PlatformServices.Log.Info("Configuración compartida guardada en " + file);
            result.Written = true;
            result.Text = output;
            return result;
        }

        /// <summary>An object where this version writes a list, or a list where it writes an object, means a file this version does not understand.</summary>
        static void CheckShapes(JsonObject local, JsonObject disk)
        {
            foreach (var pair in local)
            {
                if (!disk.ContainsKey(pair.Key) || disk[pair.Key] == null || pair.Value == null) continue;
                var onDisk = disk[pair.Key];
                if ((pair.Value is JsonObject && onDisk is not JsonObject) || (pair.Value is JsonArray && onDisk is not JsonArray))
                    throw new InvalidDataException("El campo " + pair.Key + " de " + FileName + " no tiene el tipo esperado; no se ha reemplazado para proteger sus datos.");
                if (pair.Value is JsonObject localObject && onDisk is JsonObject diskObject) CheckShapes(localObject, diskObject);
            }
        }

        /// <summary>Aliases the shared file uses that this computer does not define (their folders will not be found here).</summary>
        public List<string> MissingAliases(MachineSettings machine)
        {
            var found = new List<string>();
            try
            {
                var file = machine.SharedFile;
                var text = file == null ? null : _io.ReadAllText(file);
                if (text == null) return found;
                var settings = JsonSerializer.Deserialize<SharedSettings>(text);
                foreach (var path in settings.AllPaths())
                {
                    var alias = PathAlias.MissingAlias(path, machine.Roots);
                    if (alias != null && !found.Contains(alias, StringComparer.OrdinalIgnoreCase)) found.Add(alias);
                }
            }
            catch (Exception ex) { PlatformServices.Log.Warn("SharedConfigStore.MissingAliases", ex); }
            return found;
        }

        /// <summary>The settings without the stamp of who saved them and when, which is not a setting.</summary>
        static JsonObject Plain(SharedSettings settings)
        {
            var node = JsonSerializer.SerializeToNode(settings, Options).AsObject();
            node.Remove("SavedAt");
            node.Remove("SavedBy");
            return node;
        }
    }
}
