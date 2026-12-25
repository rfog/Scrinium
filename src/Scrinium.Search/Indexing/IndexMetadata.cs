using System.Text.Json;

namespace Scrinium.Search.Indexing;

/// <summary>Sidecar stored inside each index folder, so the app can show when it was updated without opening Lucene.</summary>
public sealed class IndexMetadata
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public int SchemaVersion { get; set; }
    public int ExtractorVersion { get; set; }
    public string Name { get; set; } = "";
    public string BaseRoot { get; set; } = "";
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public int DocumentCount { get; set; }
    public string LastUpdatedOnMachine { get; set; }

    public static IndexMetadata TryLoad(string indexDirectory)
    {
        // A writer in another process can be replacing this file (not atomic on Windows) or swapping the whole folder in a rebuild:
        // for an instant the file is not there or is locked. Read sharing everything and wait that out, but not for a folder with no index
        var names = new[] { IndexSchema.MetaFileName, IndexSchema.LegacyMetaFileName };
        var started = DateTime.UtcNow;
        while (true)
        {
            var transient = false;
            foreach (var name in names)
            {
                try
                {
                    using var stream = new FileStream(System.IO.Path.Combine(indexDirectory, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    return JsonSerializer.Deserialize<IndexMetadata>(reader.ReadToEnd(), Options);
                }
                catch (JsonException) { return null; }
                catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) { }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { transient = true; }
            }

            var waited = DateTime.UtcNow - started;
            var wait = transient || IndexOpen.SwapInProgress(indexDirectory)
                ? waited < TimeSpan.FromSeconds(5)
                : Directory.Exists(indexDirectory) && waited < TimeSpan.FromMilliseconds(300);
            if (!wait) return null;
            System.Threading.Thread.Sleep(30);
        }
    }

    public void Save(string indexDirectory)
    {
        AtomicFile.WriteAllText(System.IO.Path.Combine(indexDirectory, IndexSchema.MetaFileName), JsonSerializer.Serialize(this, Options));
        var legacy = System.IO.Path.Combine(indexDirectory, IndexSchema.LegacyMetaFileName);
        if (File.Exists(legacy)) File.Delete(legacy);
    }
}
