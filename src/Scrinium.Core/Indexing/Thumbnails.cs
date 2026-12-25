using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Scrinium.Search.Indexing;

namespace Scrinium.Core
{
    /// <summary>What draws a thumbnail on this platform: the first page of a PDF, and a picture already decoded from a file (an ePub cover) brought down to size.</summary>
    public interface IThumbnailRenderer
    {
        /// <summary>The first page as a JPEG whose longer side is <paramref name="maxSide"/>, or null when there is nothing to draw. Throws when the PDF cannot be read.</summary>
        Task<byte[]> RenderPdfAsync(string path, int maxSide, CancellationToken ct);

        /// <summary>The picture as a JPEG whose longer side is at most <paramref name="maxSide"/>, or null when it cannot be decoded.</summary>
        byte[] ShrinkImage(byte[] image, int maxSide);
    }

    /// <summary>The files that get a thumbnail and its size.</summary>
    public static class ThumbnailFormat
    {
        /// <summary>Longer side in pixels: twice the tile on a high-density screen.</summary>
        public const int MaxSide = 256;

        /// <summary>Bump when the size or the way of drawing changes: older thumbnails are made again.</summary>
        public const int Version = 1;

        /// <summary>Pictures the platform decoders read (WIC, ImageIO); one that cannot be decoded is noted as without picture.</summary>
        static readonly HashSet<string> Images = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif" };

        /// <summary>Files that carry their own preview inside: OpenDocument always, Office when saved with one, and comic books (their first page).</summary>
        static readonly HashSet<string> Embedded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".odt", ".ods", ".odp", ".odg", ".docx", ".docm", ".xlsx", ".xlsm", ".pptx", ".pptm", ".cbz" };

        public static ThumbnailKind KindOf(string path)
        {
            var extension = Path.GetExtension(path);
            if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase)) return ThumbnailKind.Pdf;
            if (string.Equals(extension, ".epub", StringComparison.OrdinalIgnoreCase)) return ThumbnailKind.Epub;
            if (Images.Contains(extension)) return ThumbnailKind.Image;
            if (Embedded.Contains(extension)) return ThumbnailKind.Embedded;
            return ThumbnailKind.None;
        }

        public static bool Handles(string path) => KindOf(path) != ThumbnailKind.None;
    }

    public enum ThumbnailKind { None, Pdf, Epub, Image, Embedded }

    /// <summary>
    /// The preview a file keeps inside itself: «Thumbnails/thumbnail.png» of OpenDocument, «docProps/thumbnail.jpeg» of Office (only if it was saved with
    /// one; the WMF and EMF ones are left out), and the first page of a comic book (.cbz), by natural order of the names.
    /// </summary>
    public static class EmbeddedPreview
    {
        const long MaxBytes = 30L * 1024 * 1024;
        static readonly string[] PictureExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" };

        public static byte[] Read(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            ZipArchiveEntry entry;
            if (string.Equals(Path.GetExtension(path), ".cbz", StringComparison.OrdinalIgnoreCase))
            {
                entry = zip.Entries
                    .Where(e => e.Length > 0 && PictureExtensions.Contains(Path.GetExtension(e.FullName), StringComparer.OrdinalIgnoreCase) &&
                                !e.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(e.FullName).StartsWith("."))
                    .OrderBy(e => e.FullName, Comparer<string>.Create(Scrinium.Search.Extraction.ImageFolder.NaturalCompare))
                    .FirstOrDefault();
            }
            else
            {
                entry = zip.GetEntry("Thumbnails/thumbnail.png")
                        ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("docProps/thumbnail.", StringComparison.OrdinalIgnoreCase) &&
                                                           PictureExtensions.Contains(Path.GetExtension(e.FullName), StringComparer.OrdinalIgnoreCase));
            }
            if (entry == null || entry.Length == 0 || entry.Length > MaxBytes) return null;
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
    }

    /// <summary>
    /// The cover of an ePub: the image the book declares as its cover (ePub 3 «cover-image», ePub 2 «meta name=cover»), or else the first image of its
    /// manifest. Only the container, the package document and that one image are read.
    /// </summary>
    public static class EpubCover
    {
        const long MaxImageBytes = 30L * 1024 * 1024;
        const long MaxPackageBytes = 8L * 1024 * 1024;

        public static byte[] Read(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            var container = zip.GetEntry("META-INF/container.xml");
            if (container == null) return null;
            var rootfile = Load(container)?.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
            if (string.IsNullOrEmpty(rootfile)) return null;
            var packageEntry = Find(zip, rootfile);
            if (packageEntry == null) return null;
            var package = Load(packageEntry);
            if (package == null) return null;

            var items = package.Descendants().Where(e => e.Name.LocalName == "item").ToList();
            static string Attr(XElement e, string name) => e.Attribute(name)?.Value ?? "";
            static bool IsImage(XElement e) => Attr(e, "media-type").StartsWith("image/", StringComparison.OrdinalIgnoreCase);

            var cover = items.FirstOrDefault(i => IsImage(i) && Attr(i, "properties").Split(' ').Contains("cover-image"));
            if (cover == null)
            {
                var id = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta" && Attr(e, "name") == "cover")?.Attribute("content")?.Value;
                if (!string.IsNullOrEmpty(id)) cover = items.FirstOrDefault(i => IsImage(i) && Attr(i, "id") == id);
            }
            // Some books name the file «cover» without declaring it
            cover ??= items.FirstOrDefault(i => IsImage(i) && (Attr(i, "id").Contains("cover", StringComparison.OrdinalIgnoreCase) || Attr(i, "href").Contains("cover", StringComparison.OrdinalIgnoreCase)));
            cover ??= items.FirstOrDefault(IsImage);
            if (cover == null) return null;

            var folder = rootfile.Contains('/') ? rootfile.Substring(0, rootfile.LastIndexOf('/') + 1) : "";
            var href = Uri.UnescapeDataString(Attr(cover, "href")).Split('#')[0];
            var entry = Find(zip, Combine(folder, href));
            if (entry == null || entry.Length > MaxImageBytes) return null;
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        static XDocument Load(ZipArchiveEntry entry)
        {
            if (entry.Length > MaxPackageBytes) return null;
            try
            {
                using var stream = entry.Open();
                // No DTD: a package document never needs one, and it would be a way to make the reader fetch or expand things
                using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
                return XDocument.Load(reader);
            }
            catch (System.Xml.XmlException) { return null; }
        }

        static ZipArchiveEntry Find(ZipArchive zip, string name) =>
            zip.GetEntry(name) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Resolves «../images/x.jpg» against the folder of the package document.</summary>
        static string Combine(string folder, string href)
        {
            var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
            foreach (var part in href.Replace('\\', '/').Split('/'))
            {
                if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (part.Length > 0 && part != ".") parts.Add(part);
            }
            return string.Join("/", parts);
        }
    }

    /// <summary>One base's thumbnails: a SQLite file with one row per PDF or ePub (its index key, size, date and content hash, and the JPEG or a mark that it has none).</summary>
    public sealed class ThumbnailStore
    {
        public const int Ok = 1;
        public const int NoImage = 0;

        public sealed record Row(string Key, long Size, long Ticks, string Hash, int State, int Version, byte[] Image);

        readonly string _connection;
        readonly object _gate = new object();

        public string FilePath { get; }

        public ThumbnailStore(string file)
        {
            FilePath = file;
            _connection = new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true, DefaultTimeout = 30 }.ToString();
        }

        SqliteConnection Open()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var connection = new SqliteConnection(_connection);
            connection.Open();
            using var setup = connection.CreateCommand();
            setup.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=10000;" +
                "CREATE TABLE IF NOT EXISTS thumbs(key TEXT PRIMARY KEY, size INTEGER NOT NULL, ticks INTEGER NOT NULL, hash TEXT, state INTEGER NOT NULL, version INTEGER NOT NULL, image BLOB);" +
                "CREATE INDEX IF NOT EXISTS thumbs_hash ON thumbs(hash);";
            setup.ExecuteNonQuery();
            return connection;
        }

        public bool Exists => File.Exists(FilePath);

        public Row Get(string key)
        {
            if (!Exists) return null;
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT key, size, ticks, hash, state, version, image FROM thumbs WHERE key = $k";
            command.Parameters.AddWithValue("$k", key);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRow(reader) : null;
        }

        /// <summary>Every row without its picture: what a pass compares with the index.</summary>
        public Dictionary<string, Row> Headers()
        {
            var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
            if (!Exists) return rows;
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT key, size, ticks, hash, state, version FROM thumbs";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows[reader.GetString(0)] = new Row(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4), reader.GetInt32(5), null);
            return rows;
        }

        /// <summary>A current picture of the same content (the file was moved or renamed, or is a copy), or null.</summary>
        public byte[] ImageWithHash(string hash)
        {
            if (string.IsNullOrEmpty(hash) || !Exists) return null;
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT image FROM thumbs WHERE hash = $h AND state = $ok AND version = $v AND image IS NOT NULL LIMIT 1";
            command.Parameters.AddWithValue("$h", hash);
            command.Parameters.AddWithValue("$ok", Ok);
            command.Parameters.AddWithValue("$v", ThumbnailFormat.Version);
            return command.ExecuteScalar() as byte[];
        }

        public void Put(string key, long size, long ticks, string hash, byte[] image)
        {
            lock (_gate)
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT OR REPLACE INTO thumbs(key, size, ticks, hash, state, version, image) VALUES($k, $s, $t, $h, $st, $v, $i)";
                command.Parameters.AddWithValue("$k", key);
                command.Parameters.AddWithValue("$s", size);
                command.Parameters.AddWithValue("$t", ticks);
                command.Parameters.AddWithValue("$h", (object)hash ?? DBNull.Value);
                command.Parameters.AddWithValue("$st", image == null ? NoImage : Ok);
                command.Parameters.AddWithValue("$v", ThumbnailFormat.Version);
                command.Parameters.AddWithValue("$i", (object)image ?? DBNull.Value);
                command.ExecuteNonQuery();
            }
        }

        public int Delete(IEnumerable<string> keys)
        {
            var count = 0;
            lock (_gate)
            {
                using var connection = Open();
                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM thumbs WHERE key = $k";
                var parameter = command.Parameters.Add("$k", SqliteType.Text);
                foreach (var key in keys) { parameter.Value = key; count += command.ExecuteNonQuery(); }
                transaction.Commit();
            }
            return count;
        }

        /// <summary>Removes every thumbnail and gives the space back.</summary>
        public void Clear()
        {
            if (!Exists) return;
            lock (_gate)
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM thumbs; VACUUM;";
                command.ExecuteNonQuery();
            }
        }

        /// <summary>Deletes the file (and the journal SQLite keeps next to it). False when it is in use.</summary>
        public bool DeleteFile()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                foreach (var suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(FilePath + suffix)) File.Delete(FilePath + suffix);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        static Row ReadRow(SqliteDataReader reader) =>
            new Row(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4), reader.GetInt32(5), reader.IsDBNull(6) ? null : (byte[])reader[6]);
    }

    /// <summary>What a pass over a base's thumbnails did.</summary>
    public sealed class ThumbnailPassResult
    {
        public int Made, Reused, NoImage, Failed, Removed, Unchanged, InCloud, Waiting;
        public TimeSpan Elapsed;
        public readonly List<string> Failures = new List<string>();

        public bool Changed => Made + Reused + NoImage + Failed + Removed > 0;

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "{0} nuevas, {1} reaprovechadas, {2} sin imagen, {3} con error, {4} quitadas, {5} al día{6}{7} en {8:0.0} s",
                Made, Reused, NoImage, Failed, Removed, Unchanged, InCloud > 0 ? ", " + InCloud + " solo en la nube (sin hacer)" : "", Waiting > 0 ? ", " + Waiting + " sin hacer (no arrancó el dibujo de PDF; se harán otra vez)" : "", Elapsed.TotalSeconds);
    }

    /// <summary>A file that should have a thumbnail: its key in the index, where it is now, and what the index knows of it.</summary>
    public sealed record ThumbnailCandidate(string Key, string FullPath, long Size, long Ticks, string Hash);

    /// <summary>
    /// Makes and keeps the thumbnails of a base: it compares what should have one (from the index, or from the folders a move or copy touched) with the
    /// store, makes what is missing or out of date, reuses a picture of the same content (a file moved or renamed), and removes what is gone.
    /// Files only in the cloud are left alone: reading them would download them.
    /// </summary>
    public sealed class ThumbnailMaker
    {
        static readonly FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;
        static readonly TimeSpan PerFile = TimeSpan.FromSeconds(60);

        readonly IThumbnailRenderer _renderer;

        public ThumbnailMaker(IThumbnailRenderer renderer) { _renderer = renderer; }

        /// <summary>Platform check of cloud placeholders (the Mac's File Provider ones have no attribute), or null.</summary>
        public Func<string, bool> IsCloudPlaceholder { get; set; }

        bool InCloud(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & CloudOnly) != 0) return true;
                return IsCloudPlaceholder != null && IsCloudPlaceholder(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }
        }

        /// <summary>What <see cref="MakeOneAsync"/> returns, by reference, for a file only in the cloud: it was not read.</summary>
        public static readonly byte[] SkippedInCloud = new byte[0];

        /// <summary>The picture of one file, or <see cref="SkippedInCloud"/> when reading it would download it.</summary>
        public Task<byte[]> MakeOneAsync(ThumbnailCandidate candidate, CancellationToken ct) =>
            InCloud(candidate.FullPath) ? Task.FromResult(SkippedInCloud) : MakeAsync(candidate.FullPath, ct);

        /// <summary>The picture of one file, made now. Null when it has none (no cover, an empty PDF). Throws when the file cannot be read.</summary>
        public async Task<byte[]> MakeAsync(string path, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PerFile);
            try
            {
                switch (ThumbnailFormat.KindOf(path))
                {
                    case ThumbnailKind.Pdf:
                        return await _renderer.RenderPdfAsync(path, ThumbnailFormat.MaxSide, timeout.Token).ConfigureAwait(false);
                    case ThumbnailKind.None:
                        return null;
                }
                var picture = await Task.Run(() => PictureOf(path), timeout.Token).ConfigureAwait(false);
                return picture == null ? null : _renderer.ShrinkImage(picture, ThumbnailFormat.MaxSide);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("tardó más de " + PerFile.TotalSeconds + " s");
            }
        }

        /// <summary>A picture larger than this is not read whole into memory for a thumbnail (a poster scan, a panorama): it is noted as without picture.</summary>
        const long MaxImageBytes = 200L * 1024 * 1024;

        /// <summary>The picture inside the file (an ePub cover, an embedded preview) or the file itself when it is an image.</summary>
        static byte[] PictureOf(string path)
        {
            switch (ThumbnailFormat.KindOf(path))
            {
                case ThumbnailKind.Epub: return EpubCover.Read(path);
                case ThumbnailKind.Embedded: return EmbeddedPreview.Read(path);
                case ThumbnailKind.Image: return new FileInfo(path).Length > MaxImageBytes ? null : File.ReadAllBytes(path);
                default: return null;
            }
        }

        /// <summary>
        /// One pass. <paramref name="onlyMake"/>, when given, limits what is drawn to those keys. <paramref name="inScope"/> says which stored keys this pass is responsible for (all of them in a full pass): only those can be removed.
        /// <paramref name="retryFailed"/> tries again the files that had no picture or failed (they are not retried on every pass).
        /// </summary>
        public async Task<ThumbnailPassResult> SyncAsync(ThumbnailStore store, IReadOnlyCollection<ThumbnailCandidate> candidates, Func<string, bool> inScope,
            bool retryFailed, IProgress<IndexProgress> progress, CancellationToken ct, IReadOnlySet<string> onlyMake = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = new ThumbnailPassResult();
            var stored = await Task.Run(() => store.Headers(), ct).ConfigureAwait(false);
            var wanted = new HashSet<string>(candidates.Select(c => c.Key), StringComparer.Ordinal);

            // What is gone is removed at the end: a file moved or renamed shows up as one key gone and one new, and the new one takes the old picture
            // (same content hash; or, without hash, same size and same date, which a move keeps)
            var gone = stored.Keys.Where(k => !wanted.Contains(k) && inScope(k)).ToList();
            var goneByFile = new Dictionary<(long, long), string>();
            foreach (var key in gone)
            {
                var row = stored[key];
                if (row.State == ThumbnailStore.Ok && row.Version == ThumbnailFormat.Version) goneByFile.TryAdd((row.Size, row.Ticks), key);
            }

            var todo = new List<ThumbnailCandidate>();
            foreach (var candidate in candidates)
            {
                if (stored.TryGetValue(candidate.Key, out var row) && row.Size == candidate.Size && row.Ticks == candidate.Ticks && row.Version == ThumbnailFormat.Version &&
                    (row.State == ThumbnailStore.Ok || !retryFailed))
                {
                    result.Unchanged++;
                    continue;
                }
                // After a save or a move only what was touched is drawn; the rest of the folder waits for the next index update
                if (onlyMake != null && !onlyMake.Contains(candidate.Key)) continue;
                todo.Add(candidate);
            }

            // The newest first: what was added lately is what is being looked at
            todo = todo.OrderByDescending(c => c.Ticks).ToList();
            var done = 0;
            progress?.Report(new IndexProgress("Miniaturas", 0, todo.Count, null));
            var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4) };
            await Parallel.ForEachAsync(todo, options, async (candidate, token) =>
            {
                try
                {
                    if (InCloud(candidate.FullPath)) { Interlocked.Increment(ref result.InCloud); return; }
                    var reused = store.ImageWithHash(candidate.Hash);
                    if (reused == null && goneByFile.TryGetValue((candidate.Size, candidate.Ticks), out var previous)) reused = store.Get(previous)?.Image;
                    if (reused != null)
                    {
                        store.Put(candidate.Key, candidate.Size, candidate.Ticks, candidate.Hash, reused);
                        Interlocked.Increment(ref result.Reused);
                    }
                    else
                    {
                        var image = await MakeAsync(candidate.FullPath, token).ConfigureAwait(false);
                        store.Put(candidate.Key, candidate.Size, candidate.Ticks, candidate.Hash, image);
                        if (image == null) Interlocked.Increment(ref result.NoImage); else Interlocked.Increment(ref result.Made);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (DrawingUnavailableException ex) when (ex is not DrawingStuckException) { Interlocked.Increment(ref result.Waiting); } // nothing wrong with the file: the next pass makes it
                catch (Exception ex)
                {
                    // Marked as without picture so the next pass does not try it again; «Completar las miniaturas» does
                    try { store.Put(candidate.Key, candidate.Size, candidate.Ticks, candidate.Hash, null); } catch (Exception) { }
                    Interlocked.Increment(ref result.Failed);
                    lock (result.Failures) result.Failures.Add(candidate.FullPath + ": " + ex.Message);
                }
                var count = Interlocked.Increment(ref done);
                if (count % 20 == 0 || count == todo.Count) progress?.Report(new IndexProgress("Miniaturas", count, todo.Count, Path.GetFileName(candidate.FullPath)));
            }).ConfigureAwait(false);

            if (gone.Count > 0) result.Removed = await Task.Run(() => store.Delete(gone), ct).ConfigureAwait(false);
            result.Elapsed = watch.Elapsed;
            return result;
        }

        /// <summary>What the index says should have a thumbnail: every PDF and ePub it has read (not those it knows only by name, still in the cloud).</summary>
        public static List<ThumbnailCandidate> FromIndex(string indexDirectory, string baseRoot)
        {
            var list = new List<ThumbnailCandidate>();
            foreach (var file in IndexInventory.Read(indexDirectory))
            {
                if (!ThumbnailFormat.Handles(file.RelativePath)) continue;
                list.Add(new ThumbnailCandidate(IndexSchema.MakeKey(file.RelativePath), Path.Combine(baseRoot, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)), file.Size, file.ModifiedTicks, file.Hash));
            }
            return list;
        }

        /// <summary>The PDF and ePub files on disk in some folders of a base (what a move or copy touched), without hash.</summary>
        public static List<ThumbnailCandidate> FromFolders(string baseRoot, IReadOnlyList<IndexScope> scopes)
        {
            var list = new List<ThumbnailCandidate>();
            var seen = new HashSet<string>(IndexSchema.PathComparer);
            foreach (var scope in scopes)
            {
                var folder = scope.Folder.Length == 0 ? baseRoot : Path.Combine(baseRoot, scope.Folder.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(folder)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(folder, "*", scope.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Where(ThumbnailFormat.Handles).ToList(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                foreach (var path in files)
                {
                    if (!seen.Add(path)) continue;
                    try
                    {
                        var info = new FileInfo(path);
                        if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        var relative = Path.GetRelativePath(baseRoot, path).Replace('\\', '/');
                        list.Add(new ThumbnailCandidate(IndexSchema.MakeKey(relative), path, info.Length, info.LastWriteTimeUtc.Ticks, null));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            }
            return list;
        }

        /// <summary>True when <paramref name="key"/> is inside one of the scopes (same rule as the indexer's partial pass).</summary>
        public static bool InScopes(string key, IReadOnlyList<IndexScope> scopes)
        {
            foreach (var scope in scopes)
            {
                var folder = scope.Folder.Replace('\\', '/').Trim('/');
                var prefix = folder.Length == 0 ? "" : IndexSchema.MakeKey(folder) + "/";
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (scope.Recursive || key.IndexOf('/', prefix.Length) < 0) return true;
            }
            return false;
        }
    }
}
