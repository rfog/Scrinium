using System.Text.Json;
using Scrinium.Core.Platform;
using Scrinium.Search.Extraction;

namespace Scrinium.Core;

/// <summary>One annotation with the PDF it belongs to.</summary>
public sealed class CatalogNote
{
    public string Path { get; init; } = "";
    public int Page { get; init; }
    public string Kind { get; init; } = "";
    public string Quote { get; init; } = "";
    public string Comment { get; init; } = "";
    /// <summary>«#RRGGBB», or empty when the PDF does not give one.</summary>
    public string Color { get; init; } = "";

    /// <summary>When the note was first found (UTC ticks); 0 for notes read before this was recorded, which count as already seen.</summary>
    public long Seen { get; init; }

    public string Document => System.IO.Path.GetFileName(Path);

    /// <summary>What the person sees and searches: the highlighted text and/or what was written.</summary>
    public string Text => Quote.Length > 0 && Comment.Length > 0 ? Quote + "  ›  " + Comment : Quote.Length > 0 ? Quote : Comment;
}

/// <summary>
/// The annotations of many PDFs, read once and remembered (port of Anaquel 1.12.0–1.21.0): each PDF's notes are cached by (size, modification date) in the
/// local data folder, so opening the view again only reads what is new or changed. Reading a PDF means parsing its pages, so a first pass over a big
/// library takes a while: it reports as it goes and can be cancelled. Cloud placeholders and PDFs of bases whose cloud content may not be read are skipped
/// (reading them would download them).
/// </summary>
public static class AnnotationCatalog
{
    private sealed class CacheEntry
    {
        public long Size { get; set; }
        public long Ticks { get; set; }
        public List<PdfNote> Notes { get; set; } = new();

        /// <summary>When each note (same order as <see cref="Notes"/>) was first found; absent in caches made before this existed.</summary>
        public List<long>? Seen { get; set; }

        /// <summary>Whether the colours were read; caches made before that have notes without them, and those PDFs are read again (keeping when each note was seen).</summary>
        public bool Colors { get; set; }

        /// <summary>Whether the words cut at the end of a line were put back together (3.1.0); the same as <see cref="Colors"/> for caches made before.</summary>
        public bool Joined { get; set; }
    }

    /// <summary>The cache file: the version of the reader that made it, and the notes of each PDF.</summary>
    private sealed class CacheFileModel
    {
        public int Version { get; set; }
        public Dictionary<string, CacheEntry> Entries { get; set; } = new();
    }

    private static bool Same(PdfNote a, PdfNote b) =>
        a.Page == b.Page && a.Kind == b.Kind && PdfAnnotations.QuoteKey(a.Quote) == PdfAnnotations.QuoteKey(b.Quote) && (a.Comment ?? "") == (b.Comment ?? "");

    private static string CacheFile(string dataDirectory) => System.IO.Path.Combine(dataDirectory, "annotations-cache.json");

    private static Dictionary<string, CacheEntry> LoadCache(string dataDirectory)
    {
        try
        {
            var file = CacheFile(dataDirectory);
            if (File.Exists(file))
            {
                var loaded = JsonSerializer.Deserialize<CacheFileModel>(File.ReadAllText(file));
                if (loaded is not null && loaded.Version == PdfAnnotations.FormatVersion && loaded.Entries is not null)
                    return new Dictionary<string, CacheEntry>(loaded.Entries, PathSemantics.Comparer);
                PlatformServices.Log.Info($"Anotaciones: la caché es de otra versión del lector ({loaded?.Version ?? 0} en vez de {PdfAnnotations.FormatVersion}), se rehace.");
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException) { PlatformServices.Log.Warn("Anotaciones: caché ilegible, se rehace: " + ex.Message); }
        return new Dictionary<string, CacheEntry>(PathSemantics.Comparer);
    }

    private static void SaveCache(string dataDirectory, Dictionary<string, CacheEntry> cache)
    {
        try
        {
            Directory.CreateDirectory(dataDirectory);
            var file = CacheFile(dataDirectory);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new CacheFileModel { Version = PdfAnnotations.FormatVersion, Entries = cache }), new System.Text.UTF8Encoding(false));
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) { PlatformServices.Log.Warn("Anotaciones: no se pudo guardar la caché: " + ex.Message); }
    }

    private static IEnumerable<FileInfo> Pdfs(IEnumerable<string> folders)
    {
        foreach (var folder in folders.Where(Directory.Exists).Distinct(PathSemantics.Comparer))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*.pdf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive }); }
            catch (Exception) { continue; }
            foreach (var file in files)
            {
                FileInfo info;
                try { info = new FileInfo(file); }
                catch (Exception) { continue; }
                if (info.Name.StartsWith('~') || info.Name.StartsWith('.')) continue;
                yield return info;
            }
        }
    }

    /// <summary>
    /// Reads the annotations of every PDF under the folders. <paramref name="found"/> gets each PDF's notes as soon as they are known (also from the cache);
    /// <paramref name="progress"/> gets (done, total). Returns when all are read or the token is cancelled (what was read is kept in the cache).
    /// </summary>
    public static Task ScanAsync(string dataDirectory, IEnumerable<string> folders, Func<string, bool> mayRead,
        Func<IReadOnlyList<FileInfo>, CancellationToken, IReadOnlySet<string>>? placeholders,
        Action<IList<CatalogNote>> found, Action<int, int> progress, CancellationToken ct) => Task.Run(() =>
    {
        var cache = LoadCache(dataDirectory);
        var files = Pdfs(folders).ToList();
        var skip = placeholders is null ? new HashSet<string>() : placeholders(files, ct);
        files = files.Where(info => !skip.Contains(info.FullName) && mayRead(info.FullName)).ToList();
        var total = files.Count;
        var done = 0;
        var changed = false;
        var gate = new object();
        progress(0, total);

        try
        {
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)), CancellationToken = ct }, info =>
            {
                List<PdfNote> notes;
                List<long> seen;
                CacheEntry? entry;
                lock (gate) cache.TryGetValue(info.FullName, out entry);
                if (entry is not null && entry.Size == info.Length && entry.Ticks == info.LastWriteTimeUtc.Ticks && (entry.Joined || entry.Notes.Count == 0))
                {
                    notes = entry.Notes;
                    seen = entry.Seen is { } stored && stored.Count == notes.Count ? stored : notes.Select(_ => 0L).ToList(); // made before the date was kept: already seen
                }
                else
                {
                    try { notes = PdfAnnotations.Read(info.FullName); }
                    catch (Exception ex) { PlatformServices.Log.Info($"Anotaciones: no se pudo leer «{info.Name}»: {ex.Message}"); notes = new List<PdfNote>(); }

                    // A note that was already there keeps its date; only what appeared since gets today's (a PDF annotated again shows just the new notes)
                    var stamp = DateTime.UtcNow.Ticks;
                    seen = notes.Select(n =>
                    {
                        var index = entry is null ? -1 : entry.Notes.FindIndex(o => Same(o, n));
                        return index >= 0 && entry!.Seen is { } previous && index < previous.Count ? previous[index] : stamp;
                    }).ToList();
                    lock (gate) { cache[info.FullName] = new CacheEntry { Size = info.Length, Ticks = info.LastWriteTimeUtc.Ticks, Notes = notes, Seen = seen, Colors = true, Joined = true }; changed = true; }
                }

                if (notes.Count > 0)
                    found(notes.Select((n, i) => new CatalogNote { Path = info.FullName, Page = n.Page, Kind = n.Kind ?? "", Quote = n.Quote ?? "", Comment = n.Comment ?? "", Color = n.Color ?? "", Seen = seen[i] }).ToList());
                int count;
                lock (gate)
                {
                    count = ++done;
                    // A first pass over a big library takes hours: what is read must survive a crash or a closed window
                    if (changed && count % 300 == 0) { SaveCache(dataDirectory, cache); changed = false; }
                }
                if (count % 5 == 0 || count == total) progress(count, total);
            });
        }
        catch (OperationCanceledException) { } // what was read is still kept below

        if (changed) lock (gate) SaveCache(dataDirectory, cache);
    });
}
