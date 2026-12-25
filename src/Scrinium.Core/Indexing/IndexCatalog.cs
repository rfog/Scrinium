using System;
using Scrinium.Core.Platform;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Scrinium.Core
{
    /// <summary>
    /// Every "database" (the inbox and each base) has its own Lucene index under the local profile. Indexes are only written from the Indexes window and after files
    /// are moved or copied, never while browsing, so the explorer and the sync clients never contend with the writer. The definitions (which folders, with which options)
    /// are the app's; this is how their indexes are found, updated, searched and read, the same on every platform.
    /// </summary>
    internal sealed class IndexCatalog : IDocumentIndex
    {
        readonly Func<IReadOnlyList<IndexDefinition>> _definitions;
        readonly Func<string> _storageFolder;
        readonly Func<string> _inbox;
        readonly FolderIndexer _indexer;
        readonly SearchService _search = new SearchService();
        readonly SimilarityService _similar = new SimilarityService();

        public ExtractorRegistry Extractors { get; }

        /// <param name="definitions">Every index of this computer: the Inbox and each base.</param>
        /// <param name="storageFolder">Where the indexes are kept (the configured folder, or the default one).</param>
        /// <param name="indexer">The writer, already given what this platform adds (OCR, cloud detection).</param>
        /// <param name="extractors">What reads each kind of file, for previews and suggestions.</param>
        /// <param name="inbox">The Inbox folder: it is never suggested as a destination.</param>
        public IndexCatalog(Func<IReadOnlyList<IndexDefinition>> definitions, Func<string> storageFolder, FolderIndexer indexer, ExtractorRegistry extractors, Func<string> inbox)
        {
            _definitions = definitions;
            _storageFolder = storageFolder;
            _indexer = indexer;
            Extractors = extractors;
            _inbox = inbox;
        }

        public static string DefaultStorageFolder => Path.Combine(PlatformServices.Paths.DataDir, "Indexes");

        /// <summary>The configured folder, or the default under the local profile when none is set.</summary>
        public static string Effective(string configured) => string.IsNullOrWhiteSpace(configured) ? DefaultStorageFolder : configured;

        public string StorageFolder => _storageFolder();

        public IReadOnlyList<IndexDefinition> Definitions() => _definitions();

        /// <summary>Only one indexing run at a time across every window: Lucene allows a single writer per index.</summary>
        public SemaphoreSlim UpdateLock { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// True when another process (the desktop app) is the only writer of these indexes: nothing here updates, rebuilds or deletes them, only reads.
        /// Several processes can read a Lucene index, but a second writer is what breaks it.
        /// </summary>
        public bool ReadOnly { get; set; }

        /// <summary>Where the changes made from Scrinium are written down for «Verificar ficheros»; null = nowhere.</summary>
        public ChangeJournal Journal { get; set; }

        /// <summary>What makes the thumbnails of PDF and ePub files on this platform; null where there are none (the server, the Linux core).</summary>
        public ThumbnailMaker Thumbnails
        {
            get => _thumbnails;
            set
            {
                _thumbnails = value;
                // The indexer already knows this platform's cloud placeholders (on the Mac, those of the File Provider, which carry no attribute)
                if (value != null && value.IsCloudPlaceholder == null && _indexer.CloudPlaceholderDetector is { } detector)
                    value.IsCloudPlaceholder = path => detector(new[] { new FileInfo(path) }, CancellationToken.None).Contains(path);
            }
        }
        ThumbnailMaker _thumbnails;

        /// <summary>Whether each index update also brings its base's thumbnails up to date (the setting of the app).</summary>
        public Func<bool> ThumbnailsAutomatic { get; set; } = () => true;

        readonly Dictionary<string, ThumbnailStore> _thumbnailStores = new Dictionary<string, ThumbnailStore>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The thumbnails of a base live beside the indexes, in «Thumbnails», not inside the index folder: rebuilding an index deletes its folder, and the
        /// pictures of unchanged files are still good.
        /// </summary>
        public ThumbnailStore ThumbnailStoreFor(IndexDefinition definition)
        {
            var file = Path.Combine(StorageFolder, "Thumbnails", Path.GetFileName(DirectoryFor(definition)) + ".db");
            lock (_thumbnailStores)
            {
                if (!_thumbnailStores.TryGetValue(file, out var store)) _thumbnailStores[file] = store = new ThumbnailStore(file);
                return store;
            }
        }

        public bool TryBeginUpdate() => !ReadOnly && UpdateLock.Wait(0);

        public void EndUpdate() => UpdateLock.Release();

        public string DirectoryFor(IndexDefinition definition)
        {
            var directory = IndexLocator.GetIndexDirectory(StorageFolder, definition);
            if (!Directory.Exists(directory))
            {
                // Indexes made before the portable naming carry the hash of the full local path: rename once
                var legacy = IndexLocator.GetIndexDirectory(StorageFolder, definition, absolute: true);
                if (!string.Equals(legacy, directory, StringComparison.OrdinalIgnoreCase) && Directory.Exists(legacy))
                {
                    try { Directory.Move(legacy, directory); PlatformServices.Log.Info("Índice de «" + definition.Name + "» renombrado a su nombre portable: " + Path.GetFileName(directory)); }
                    catch (Exception ex) { PlatformServices.Log.Warn("No se pudo renombrar el índice " + legacy, ex); }
                }
            }
            if (!Directory.Exists(directory))
            {
                // Before 2.17 the folder took the display name, so a base renamed on the Mac had it under that name: move it to the folder's own name.
                // A read-only catalog (another program writes the indexes) uses it where it is
                var byName = IndexLocator.GetIndexDirectory(StorageFolder, definition, byDisplayName: true);
                if (!string.Equals(byName, directory, StringComparison.OrdinalIgnoreCase) && Directory.Exists(byName))
                {
                    if (ReadOnly) return byName;
                    try { Directory.Move(byName, directory); PlatformServices.Log.Info("Índice de «" + definition.Name + "» renombrado al nombre de su carpeta: " + Path.GetFileName(directory)); }
                    catch (Exception ex) { PlatformServices.Log.Warn("No se pudo renombrar el índice " + byName, ex); return byName; }
                }
            }
            return directory;
        }

        /// <summary>
        /// Deletes the index of a base that is being removed from the list (it can always be rebuilt). Returns the bytes freed, or -1 when it was
        /// not deleted (an update is running, or a file is locked): the message says why.
        /// </summary>
        public long DeleteIndexOf(IndexDefinition definition, out string message)
        {
            message = null;
            var directory = DirectoryFor(definition);
            var baseRoot = definition.BaseRoot;
            // The index folder may have been deleted by hand: its thumbnails, kept apart, must go all the same
            if (!Directory.Exists(directory) && !ThumbnailStoreFor(definition).Exists) return 0;
            if (ReadOnly) { message = "los índices los escribe otro programa"; return -1; }

            if (!TryBeginUpdate()) { message = "hay una actualización de índices en curso"; return -1; }
            try
            {
                var hasIndex = Directory.Exists(directory);
                var size = hasIndex ? SizeOf(directory) : 0;
                var thumbnails = ThumbnailStoreFor(definition);
                if (thumbnails.Exists)
                {
                    var bytes = new FileInfo(thumbnails.FilePath).Length;
                    if (thumbnails.DeleteFile()) size += bytes;
                    else PlatformServices.Log.Warn("No se pudieron borrar las miniaturas de " + baseRoot + " (" + thumbnails.FilePath + ")");
                }
                if (hasIndex) Directory.Delete(directory, true);
                PlatformServices.Log.Info((hasIndex ? "Índice borrado" : "Miniaturas borradas (el índice ya no estaba)") + " al quitar la base " + baseRoot + " (" + SizeFormat.Format(size) + ")");
                return size;
            }
            catch (Exception ex)
            {
                PlatformServices.Log.Warn("No se pudo borrar el índice de " + baseRoot, ex);
                message = ex.Message;
                return -1;
            }
            finally { EndUpdate(); }
        }

        static long SizeOf(string directory)
        {
            try { return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return 0; }
        }

        public IndexMetadata MetadataFor(IndexDefinition definition) => IndexMetadata.TryLoad(DirectoryFor(definition));

        public async Task<IndexUpdateResult> UpdateAsync(IndexDefinition definition, bool rebuild, IProgress<IndexProgress> progress, CancellationToken ct)
        {
            if (ReadOnly) throw new InvalidOperationException("Los índices están en modo solo lectura: los actualiza otro programa.");
            PlatformServices.Log.Info("Índice «" + definition.Name + "»: " + (rebuild ? "reconstruyendo" : "actualizando") + " " + definition.BaseRoot);
            try
            {
                var result = await _indexer.UpdateAsync(definition, definition.BaseRoot, DirectoryFor(definition), rebuild, progress, ct);
                LogResult(definition, result);
                if (Thumbnails != null && ThumbnailsAutomatic())
                {
                    // A failure here never fails the index, which is already saved; a pause does stop the run
                    try { await UpdateThumbnailsAsync(definition, false, false, progress, ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { PlatformServices.Log.Warn("Miniaturas de «" + definition.Name + "»: no se pudieron poner al día", ex); }
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                PlatformServices.Log.Warn("Índice «" + definition.Name + "»: cancelado");
                throw;
            }
            catch (Exception ex)
            {
                PlatformServices.Log.Error("Índice «" + definition.Name + "»: la actualización falló", ex);
                throw;
            }
        }

        /// <summary>
        /// Brings a base's thumbnails in line with its index: makes the missing and out-of-date ones and removes those of files gone.
        /// <paramref name="retryFailed"/> also tries again what had no picture or failed; <paramref name="redoAll"/> starts from nothing.
        /// Null when the base has no index yet (the index is what says which files there are).
        /// </summary>
        public async Task<ThumbnailPassResult> UpdateThumbnailsAsync(IndexDefinition definition, bool retryFailed, bool redoAll, IProgress<IndexProgress> progress, CancellationToken ct)
        {
            if (Thumbnails == null || ReadOnly || MetadataFor(definition) == null) return null;
            var store = ThumbnailStoreFor(definition);
            if (redoAll) await Task.Run(store.Clear, ct);
            progress?.Report(new IndexProgress("Miniaturas: leyendo el índice", 0, 0, null));
            var candidates = await Task.Run(() => ThumbnailMaker.FromIndex(DirectoryFor(definition), definition.BaseRoot), ct);
            var result = await Thumbnails.SyncAsync(store, candidates, _ => true, retryFailed || redoAll, progress, ct);
            LogThumbnails(definition, result, "");
            return result;
        }

        void LogThumbnails(IndexDefinition definition, ThumbnailPassResult result, string when)
        {
            if (!result.Changed && result.InCloud == 0 && result.Waiting == 0 && (when.Length > 0 || result.Unchanged == 0)) return;
            PlatformServices.Log.Info("Miniaturas de «" + definition.Name + "»" + when + ": " + result);
            foreach (var failure in result.Failures.Take(MaxLoggedFiles)) PlatformServices.Log.Warn("Miniaturas de «" + definition.Name + "», sin miniatura: " + failure);
            if (result.Failures.Count > MaxLoggedFiles) PlatformServices.Log.Warn("Miniaturas de «" + definition.Name + "»: … y " + (result.Failures.Count - MaxLoggedFiles) + " más sin miniatura");
        }

        /// <summary>
        /// The thumbnail of one PDF or ePub for the list: the stored one if it is still that file's, otherwise (with <paramref name="make"/>) made now and
        /// kept. Null when there is none, when it is not made yet and <paramref name="make"/> is false, or when the file is only in the cloud.
        /// </summary>
        public async Task<byte[]> GetThumbnailAsync(string fullPath, bool make, CancellationToken ct)
        {
            if (Thumbnails == null || !ThumbnailFormat.Handles(fullPath)) return null;
            FileInfo info;
            try { info = new FileInfo(fullPath); if (!info.Exists) return null; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return null; }

            var definition = Definitions().Where(d => FileOps.IsSameOrInside(fullPath, d.BaseRoot)).OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
            ThumbnailStore store = null;
            string key = null;
            if (definition != null && !ReadOnly)
            {
                store = ThumbnailStoreFor(definition);
                key = IndexSchema.MakeKey(Path.GetRelativePath(definition.BaseRoot, fullPath));
                var row = await Task.Run(() => store.Get(key), ct);
                if (row != null && row.Size == info.Length && row.Ticks == info.LastWriteTimeUtc.Ticks && row.Version == ThumbnailFormat.Version)
                    return row.State == ThumbnailStore.Ok ? row.Image : null;
            }
            if (!make) return null;

            var probe = new ThumbnailCandidate(key ?? "", fullPath, info.Length, info.LastWriteTimeUtc.Ticks, null);
            byte[] image;
            try { image = await Thumbnails.MakeOneAsync(probe, ct); }
            catch (OperationCanceledException) { throw; }
            catch (DrawingUnavailableException ex) when (ex is not DrawingStuckException) { return null; } // nothing wrong with the file: it is made another day
            catch (Exception ex)
            {
                PlatformServices.Log.Warn("Miniatura de " + fullPath + ": " + ex.Message);
                image = null;
            }
            // Only in the cloud: nothing was read and nothing is noted, so it is made once the file is on disk
            if (image == ThumbnailMaker.SkippedInCloud) return null;
            if (store != null) await Task.Run(() => store.Put(key, info.Length, info.LastWriteTimeUtc.Ticks, null, image), CancellationToken.None);
            return image;
        }

        const int MaxLoggedFiles = 300;

        /// <summary>The run's summary, then one line per file that failed (error) or yielded no text (warning), with its full path.</summary>
        void LogResult(IndexDefinition definition, IndexUpdateResult result)
        {
            PlatformServices.Log.Info("Índice «" + definition.Name + "»: " + result);
            LogFiles(definition, result.Failures, "ERROR al leer");
            LogFiles(definition, result.Warnings, "Aviso");
        }

        void LogFiles(IndexDefinition definition, List<string> lines, string label)
        {
            var failure = label.StartsWith("ERROR");
            foreach (var line in lines.Take(MaxLoggedFiles))
            {
                // Each line is "relative/path: reason": show the full path so the file can be found
                var split = line.IndexOf(": ", StringComparison.Ordinal);
                var text = split < 0 ? line : Path.Combine(definition.BaseRoot, line.Substring(0, split).Replace('/', Path.DirectorySeparatorChar)) + " — " + line.Substring(split + 2);
                var message = "Índice «" + definition.Name + "» " + label + ": " + text;
                if (failure) PlatformServices.Log.Error(message); else PlatformServices.Log.Warn(message);
            }
            if (lines.Count > MaxLoggedFiles) PlatformServices.Log.Warn("Índice «" + definition.Name + "»: … y " + (lines.Count - MaxLoggedFiles) + " más (" + label + ")");
        }

        /// <summary>
        /// After files were moved or copied: refreshes only the folders involved (where they landed and, for a move, where they left),
        /// and only in databases whose index already exists. Returns the names of the indexes updated; an index busy with another
        /// run is skipped (the next full update catches up).
        /// </summary>
        /// <param name="ours">False when Scrinium did not change the files (only what is known of them, such as their recognised text), or only passed on a change made elsewhere.</param>
        public async Task<List<string>> UpdateAfterTransferAsync(IReadOnlyList<KeyValuePair<string, string>> items, bool moved, bool ours = true)
        {
            var updated = new List<string>();
            if (ours && Journal != null) await Task.Run(() => Journal.Note(items, moved));
            if (ReadOnly) return updated;
            foreach (var definition in Definitions().Where(d => MetadataFor(d) != null))
            {
                var scopes = new List<IndexScope>();
                void Add(string path, bool isFolder)
                {
                    if (!FileOps.IsSameOrInside(path, definition.BaseRoot)) return;
                    var folder = isFolder ? path : Path.GetDirectoryName(path);
                    var relative = folder.Length <= definition.BaseRoot.TrimEnd((char)92).Length ? "" : folder.Substring(definition.BaseRoot.TrimEnd((char)92).Length).Trim((char)92, (char)47).Replace((char)92, (char)47);
                    if (!scopes.Any(s => s.Recursive == isFolder && string.Equals(s.Folder, relative, IndexSchema.PathComparison))) scopes.Add(new IndexScope(relative, isFolder));
                }

                foreach (var item in items)
                {
                    var folder = Directory.Exists(item.Value); // the destination tells whether the item is a folder, even when the source is gone
                    Add(item.Value, folder);
                    if (moved) Add(item.Key, folder);
                }
                if (scopes.Count == 0) continue;

                if (!TryBeginUpdate()) { PlatformServices.Log.Info("Índice «" + definition.Name + "» ocupado: no se actualiza tras mover o copiar"); continue; }
                try
                {
                    var result = await _indexer.UpdateAsync(definition, definition.BaseRoot, DirectoryFor(definition), false, null, CancellationToken.None, scopes);
                    PlatformServices.Log.Info("Índice «" + definition.Name + "» tras mover o copiar: " + result);
                    LogFiles(definition, result.Failures, "ERROR al leer");
                    LogFiles(definition, result.Warnings, "Aviso");
                    updated.Add(definition.Name);
                    if (Thumbnails != null && ThumbnailsAutomatic())
                    {
                        try
                        {
                            var candidates = ThumbnailMaker.FromFolders(definition.BaseRoot, scopes);
                            // Files that were saved, made, moved or copied get theirs now; a folder that arrived gets all of its own
                            HashSet<string> touched = null;
                            if (!items.Any(item => Directory.Exists(item.Value)))
                                touched = new HashSet<string>(items.Where(item => FileOps.IsSameOrInside(item.Value, definition.BaseRoot))
                                    .Select(item => IndexSchema.MakeKey(Path.GetRelativePath(definition.BaseRoot, item.Value))), StringComparer.Ordinal);
                            var thumbnails = await Thumbnails.SyncAsync(ThumbnailStoreFor(definition), candidates, key => ThumbnailMaker.InScopes(key, scopes), false, null, CancellationToken.None, touched);
                            LogThumbnails(definition, thumbnails, " tras mover o copiar");
                        }
                        catch (Exception ex) { PlatformServices.Log.Warn("Miniaturas de «" + definition.Name + "» tras mover o copiar", ex); }
                    }
                }
                catch (Exception ex) { PlatformServices.Log.Error("Índice «" + definition.Name + "» tras mover o copiar", ex); }
                finally { EndUpdate(); }
            }
            return updated;
        }

        /// <summary>Reads some files of a base again although they have not changed (<see cref="FolderIndexer.RereadAsync"/>). The caller holds the update lock.</summary>
        public async Task<IndexUpdateResult> RereadAsync(IndexDefinition definition, IReadOnlyCollection<string> relativePaths, IProgress<IndexProgress> progress, CancellationToken ct)
        {
            if (ReadOnly) throw new InvalidOperationException("Los índices están en modo solo lectura: los actualiza otro programa.");
            var result = await _indexer.RereadAsync(definition.BaseRoot, DirectoryFor(definition), relativePaths, progress, ct);
            PlatformServices.Log.Info("Índice «" + definition.Name + "», leídos de nuevo: " + result);
            LogFiles(definition, result.Failures, "ERROR al leer");
            return result;
        }

        /// <summary>The text the index already holds for this file (instant), or null when it is not indexed or changed since.</summary>
        public string TryGetIndexedContent(string fullPath)
        {
            try
            {
                var definition = Definitions().Where(d => FileOps.IsSameOrInside(fullPath, d.BaseRoot) && MetadataFor(d) != null).OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
                return definition == null ? null : IndexContentReader.TryGetContent(DirectoryFor(definition), definition.BaseRoot, fullPath);
            }
            catch (Exception ex) { PlatformServices.Log.Warn("Contenido del índice para la vista previa", ex); return null; }
        }

        /// <summary>Only indexes that have been built at least once can be searched.</summary>
        public List<SearchTarget> Targets(IEnumerable<IndexDefinition> definitions) =>
            definitions.Where(d => MetadataFor(d) != null)
                       .Select(d => new SearchTarget(d.Name, DirectoryFor(d), d.BaseRoot))
                       .ToList();

        const long MaxBytesToReadForSuggestions = 60L * 1024 * 1024;

        /// <summary>
        /// Folders (other than where the files are now, and never the Inbox) that hold documents similar to <paramref name="sources"/>.
        /// Several files vote together; only the first few are read, since more adds time without changing the answer.
        /// </summary>
        public async Task<IReadOnlyList<FolderSuggestion>> SuggestFoldersAsync(IReadOnlyList<string> sources)
        {
            var definitions = Definitions().Where(d => !FileOps.SamePath(d.BaseRoot, _inbox())).ToList();
            var targets = Targets(definitions);
            if (targets.Count == 0 || sources.Count == 0) return new List<FolderSuggestion>();

            var excludeFiles = new HashSet<string>(sources, IndexSchema.PathComparer);
            var excludeFolders = new HashSet<string>(
                sources.Select(s => Path.GetDirectoryName(s.TrimEnd((char)92, (char)47))).Where(f => f != null).Concat(new[] { _inbox() }),
                IndexSchema.PathComparer);

            var merged = new Dictionary<string, FolderSuggestion>(IndexSchema.PathComparer);
            foreach (var source in sources.Take(3))
            {
                var text = await Task.Run(() => ReadText(source));
                var found = await _similar.SuggestAsync(targets, text, Path.GetFileName(source.TrimEnd((char)92, (char)47)), excludeFiles, excludeFolders, 6);
                foreach (var s in found)
                {
                    if (!merged.TryGetValue(s.Folder, out var total)) merged[s.Folder] = total = new FolderSuggestion { Folder = s.Folder };
                    total.Score += s.Score;
                    total.Count += s.Count;
                    foreach (var example in s.Examples) if (total.Examples.Count < 3 && !total.Examples.Contains(example)) total.Examples.Add(example);
                }
            }
            return merged.Values.OrderByDescending(s => s.Score).Take(6).ToList();
        }

        /// <summary>The documents of the indexed bases (and the Inbox) most like <paramref name="source"/>, best first.</summary>
        public async Task<IReadOnlyList<SimilarDocument>> SimilarDocumentsAsync(string source, int max)
        {
            var targets = Targets(Definitions());
            if (targets.Count == 0) return new List<SimilarDocument>();
            var text = await Task.Run(() => ReadText(source));
            return await _similar.FindAsync(targets, text, Path.GetFileName(source), new HashSet<string>(new[] { source }, StringComparer.OrdinalIgnoreCase), max);
        }

        string ReadText(string path)
        {
            try
            {
                if (Directory.Exists(path) || new FileInfo(path).Length > MaxBytesToReadForSuggestions) return ""; // the file name still counts
                return Extractors.TryGet(Path.GetExtension(path), out var extractor) ? extractor.ExtractFile(path) : "";
            }
            catch (Exception ex) { PlatformServices.Log.Warn("ReadText " + path, ex); return ""; }
        }

        public Task<SearchResult> SearchAsync(IReadOnlyList<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix = null,
            IReadOnlyList<string> onlyFiles = null, IReadOnlyList<string> onlyFolders = null) =>
            _search.SearchAsync(targets, query, max, ct, folderPrefix, onlyFiles, onlyFolders);

        Task<SearchResult> IDocumentIndex.SearchAsync(List<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix, IReadOnlyList<string> onlyFiles) =>
            SearchAsync(targets, query, max, ct, folderPrefix, onlyFiles);
    }
}
