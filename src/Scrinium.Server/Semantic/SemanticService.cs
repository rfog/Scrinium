using System.Globalization;
using System.Text.Json;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Scrinium.Server.Semantic;

/// <summary>
/// The index of meaning of «Preguntar»: what the bases chosen, the Inbox and the reader's articles say, cut in the same passages as <see cref="AskService"/> and turned into
/// vectors by multilingual-e5-small on this computer. It keeps up on its own: every few minutes it compares what there is with what it has (by the file's hash, or its size
/// and date; by the length of an article's texts), newest first, so what just arrived can be asked about soon. The text of a file is the one its index already holds: a base
/// that is not indexed is not in here either. Nothing goes to the network.
/// </summary>
sealed class SemanticService : ISemanticSearch
{
    public const string ReaderNone = "none", ReaderFavorites = "favorites", ReaderAll = "all";
    const int Batch = 16;
    const int MaxTextChars = 2_000_000;
    static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);

    /// <summary>All the vectors are in memory: up to a quarter of what this computer has (with 64 GB, some 40 million passages).</summary>
    internal static long MaxPassages = Math.Min(500_000_000, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4 / SemanticStore.MemoryPerPassage);

    /// <summary>What must be left free in the disk of the server's data.</summary>
    const long FreeDisk = 10L << 30;

    /// <summary>A big base takes days: every so often it looks again at what there is, so that what arrives meanwhile goes first.</summary>
    internal static TimeSpan Slice = TimeSpan.FromMinutes(30);

    // Measured on a mini PC with 420 000 passages: 830 to 940 for each MB of a base's index, and 23 to 26 ms each. Enough to say hours or weeks
    const double PassagesPerByte = 900.0 / 1_000_000, SecondsPerPassage = 0.025;

    readonly ServerContext _context;
    readonly Lazy<SemanticStore> _store;
    readonly SemaphoreSlim _wake = new(0);
    readonly object _gate = new();
    E5Embedder _embedder;
    string _embedderFolder;
    volatile int _pending;
    volatile string _working = "", _problem = "";
    volatile bool _running, _more;

    public SemanticService(ServerContext context)
    {
        _context = context;
        _store = new Lazy<SemanticStore>(() => new SemanticStore(Path.Combine(context.DataDir, "semantic.db")));
    }

    public SemanticStore Store => _store.Value;
    bool HasDatabase => _store.IsValueCreated || File.Exists(Path.Combine(_context.DataDir, "semantic.db"));

    /// <summary>For the tests: an embedder of their own instead of the model.</summary>
    internal Func<IReadOnlyList<string>, float[][]> PassageVectors { get; set; }
    internal Func<string, float[]> QueryVector { get; set; }

    // ---- settings ----

    public IReadOnlyList<string> Bases
    {
        get
        {
            try { return JsonSerializer.Deserialize<List<string>>(Store.Setting("bases") ?? "[]") ?? new List<string>(); }
            catch (JsonException) { return new List<string>(); }
        }
        set => Store.SetSetting("bases", JsonSerializer.Serialize(value ?? new List<string>()));
    }

    public bool Inbox
    {
        get => Store.Setting("inbox") != "0";
        set => Store.SetSetting("inbox", value ? "1" : "0");
    }

    public string Reader
    {
        get { var r = Store.Setting("reader"); return r is ReaderNone or ReaderFavorites or ReaderAll ? r : ReaderAll; }
        set => Store.SetSetting("reader", value is ReaderNone or ReaderFavorites or ReaderAll ? value : ReaderAll);
    }

    /// <summary>What each base would take, before choosing it, and how far it has got.</summary>
    public List<Core.Projects.MeaningBase> Plan()
    {
        var done = HasDatabase ? Store.ByIndex() : new Dictionary<string, (int Sources, int Chunks)>();
        var chosen = new HashSet<string>(HasDatabase ? Bases : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var plan = new List<Core.Projects.MeaningBase>();
        foreach (var definition in _context.Catalog.Definitions().Where(d => d.PortableId != "{Inbox}"))
        {
            var data = _context.Catalog.MetadataFor(definition);
            var have = done.GetValueOrDefault(definition.Name);
            var one = new Core.Projects.MeaningBase { Name = definition.Name, Indexed = data != null, Chosen = chosen.Contains(definition.Name), Documents = data?.DocumentCount ?? 0, Done = have.Sources };
            if (data != null)
            {
                long bytes = 0;
                try { bytes = new DirectoryInfo(_context.Catalog.DirectoryFor(definition)).EnumerateFiles().Sum(f => f.Length); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // being replaced by a rebuild: no estimate this time
                one.Passages = Math.Max(have.Chunks, (long)(bytes * PassagesPerByte));
                one.Hours = Math.Max(0, one.Passages - have.Chunks) * SecondsPerPassage / 3600;
                one.TooBig = one.Passages > MaxPassages;
            }
            plan.Add(one);
        }
        return plan;
    }

    /// <summary>Why those bases cannot be all prepared; null when they can. Leaving some out is always allowed.</summary>
    public string Refuse(IReadOnlyCollection<string> bases)
    {
        var wanted = Plan().Where(p => bases.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (wanted.All(p => p.Chosen)) return null;
        if (wanted.FirstOrDefault(p => p.TooBig && !p.Chosen) is { } big) return "«" + big.Name + "» es demasiado grande para buscar en ella por significado: no cabría en la memoria del servidor.";
        if (wanted.Sum(p => p.Passages) > MaxPassages) return "Esas bases juntas son demasiado grandes para buscar en ellas por significado: deja alguna fuera.";
        var needed = wanted.Sum(p => (long)(p.Hours * 3600 / SecondsPerPassage)) * SemanticStore.DiskPerPassage;
        return needed > FreeSpace() - FreeDisk ? "Esas bases no caben en el disco del servidor: harían falta unos " + Math.Ceiling(needed / 1e9).ToString("0", CultureInfo.InvariantCulture) + " GB más y dejar " + (FreeDisk >> 30) + " libres." : null;
    }

    /// <summary>In the disk of the server's data; where it cannot be known, as if there were no limit.</summary>
    long FreeSpace()
    {
        try { return new DriveInfo(Path.GetFullPath(_context.DataDir)).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue; }
    }

    public void Changed()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    // ---- the model ----

    /// <summary>Where the model is: the tools folder of the profile («ToolsFolder» of machine.json) or the server's own; null when it is in neither.</summary>
    public string ModelFolder()
    {
        var configured = _context.Audio().ToolsFolder;
        foreach (var tools in new[] { configured, Path.Combine(_context.DataDir, "tools") })
        {
            if (string.IsNullOrWhiteSpace(tools)) continue;
            var folder = E5Embedder.ModelFolder(tools);
            if (E5Embedder.Exists(folder)) return folder;
        }
        return null;
    }

    public bool HasModel => PassageVectors != null || ModelFolder() != null;

    E5Embedder Embedder()
    {
        var folder = ModelFolder() ?? throw new InvalidOperationException("Falta el modelo de Preguntar (multilingual-e5-small): instálalo con «Instalar ffmpeg y Whisper para el servidor».");
        lock (_gate)
        {
            if (_embedder != null && _embedderFolder == folder) return _embedder;
            _embedder?.Dispose();
            _embedder = E5Embedder.Load(folder, Math.Max(1, Environment.ProcessorCount / 2));
            _embedderFolder = folder;
            return _embedder;
        }
    }

    float[][] Passages(IReadOnlyList<string> texts) => PassageVectors != null ? PassageVectors(texts) : Embedder().Passages(texts);
    float[] Query(string question) => QueryVector != null ? QueryVector(question) : Embedder().Query(question);

    // ---- search ----

    public bool Ready => HasModel && HasDatabase && Store.Counts().Chunks > 0;

    public Task<IReadOnlyList<SemanticPassage>> SearchAsync(string question, int max, CancellationToken ct) => Task.Run<IReadOnlyList<SemanticPassage>>(() =>
    {
        var hits = Store.Search(Query(question), max);
        return hits.Select(h => new SemanticPassage
        {
            Key = h.Source.Key, Title = h.Source.Title, FullPath = h.Source.FullPath, IndexName = h.Source.IndexName, EntryId = h.Source.EntryId,
            Position = h.Position, Text = h.Text, Score = h.Score,
        }).ToList();
    }, ct);

    /// <summary>The documents of those indexes closest to each question.</summary>
    public Task<List<List<SemanticHit>>> SearchDocumentsAsync(IReadOnlyList<string> questions, int max, Func<SemanticSource, bool> allowed, CancellationToken ct) => Task.Run(() =>
        questions.Select(q => { ct.ThrowIfCancellationRequested(); return Store.SearchDocuments(Query(q), max, allowed); }).ToList(), ct);

    // ---- status ----

    public object Status()
    {
        var (sources, chunks) = HasDatabase ? Store.Counts() : (0, 0);
        return new
        {
            model = HasModel, sources, chunks, pending = _pending, running = _running, working = _working, problem = _problem,
            bases = HasDatabase ? Bases : Array.Empty<string>(), inbox = !HasDatabase || Inbox, reader = HasDatabase ? Reader : ReaderAll,
        };
    }

    // ---- keeping up ----

    public async Task RunAsync(CancellationToken ct)
    {
        // With millions of passages it takes a while: better now than in the first search
        try { if (HasModel && HasDatabase) await Task.Run(Store.Load, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { PlatformServices.Log.Warn("Preguntar: no se pudo leer el índice por significado", ex); }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (HasModel) await Task.Run(() => Pass(ct), ct).ConfigureAwait(false);
                else _problem = "Falta el modelo de Preguntar en la carpeta de herramientas.";
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _problem = ex.Message; PlatformServices.Log.Warn("Preguntar: falló el índice por significado", ex); }
            finally { _running = false; _working = ""; }
            if (_more) continue;
            try { await _wake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    sealed class Wanted
    {
        public SemanticSource Source;
        public long Order;

        /// <summary>The articles, the Inbox and then the bases, the smaller first: a new document of a small one does not wait days for a big one to finish.</summary>
        public int Rank;
        public Func<string> Text;
    }

    /// <summary>One comparison of what there is with what is indexed, and the work it gives. True when something changed.</summary>
    internal bool Pass(CancellationToken ct)
    {
        _more = false;
        _problem = "";
        var wanted = WantedSources();
        var have = Store.Signatures();
        var gone = have.Keys.Where(k => !wanted.ContainsKey(k)).ToList();
        if (gone.Count > 0) Store.Delete(gone);
        var todo = wanted.Values.Where(w => !have.TryGetValue(w.Source.Key, out var signature) || signature != w.Source.Signature).OrderBy(w => w.Rank).ThenByDescending(w => w.Order).ToList();
        _pending = todo.Count;
        if (todo.Count == 0) return gone.Count > 0;
        _running = true;
        int done = 0, saved = 0;
        var room = MaxPassages - Store.Counts().Chunks;
        var full = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var item in todo)
        {
            ct.ThrowIfCancellationRequested();
            if (saved > 0 && clock.Elapsed > Slice) { _more = true; break; }
            if (saved % 50 == 0 && FreeSpace() < FreeDisk) { _problem = "Queda poco sitio en el disco del servidor: la búsqueda por significado no sigue preparándose."; break; }
            _working = item.Source.Title;
            string text;
            try { text = item.Text(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text = null; PlatformServices.Log.Warn("Preguntar: no se pudo leer «" + item.Source.Title + "»: " + ex.Message); }
            // Null is «not yet» (its index has only its name, or the file changed since it was indexed): left for the next pass, not kept as done
            if (text == null) { _pending = todo.Count - ++done; continue; }
            var passages = string.IsNullOrWhiteSpace(text) ? new List<string>() : AskService.Chunk(text.Length > MaxTextChars ? text.Substring(0, MaxTextChars) : text).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (passages.Count > room) { full++; _pending = todo.Count - ++done; continue; }
            room -= passages.Count;
            var vectors = new List<float[]>(passages.Count);
            for (var start = 0; start < passages.Count; start += Batch)
            {
                ct.ThrowIfCancellationRequested();
                vectors.AddRange(Passages(passages.Skip(start).Take(Batch).ToList()));
            }
            // A document with no text is kept too, with no passages: it is not read again until it changes
            Store.Save(item.Source, passages, vectors);
            saved++;
            _pending = todo.Count - ++done;
        }
        if (full > 0) _problem = "No cabe más en la búsqueda por significado: " + full + " documentos se han quedado fuera. Quita alguna base.";
        PlatformServices.Log.Info("Preguntar: índice por significado " + (done == todo.Count ? "al día" : "a medias, quedan " + (todo.Count - done)) + " (" + saved + " documentos nuevos o cambiados, " + gone.Count + " quitados" + (full > 0 ? ", " + full + " sin sitio" : "") + ")");
        return true;
    }

    Dictionary<string, Wanted> WantedSources()
    {
        var wanted = new Dictionary<string, Wanted>(StringComparer.Ordinal);
        var bases = new HashSet<string>(Bases, StringComparer.OrdinalIgnoreCase);
        var inbox = Inbox;
        var catalog = _context.Catalog;
        foreach (var definition in catalog.Definitions())
        {
            var isInbox = definition.PortableId == "{Inbox}";
            if (isInbox ? !inbox : !bases.Contains(definition.Name)) continue;
            List<IndexedFileInfo> files;
            try { files = IndexInventory.Read(catalog.DirectoryFor(definition)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Lucene.Net.Index.CorruptIndexException) { PlatformServices.Log.Warn("Preguntar: no se pudo leer el índice de «" + definition.Name + "»: " + ex.Message); continue; }
            var root = Path.GetFullPath(isInbox ? _context.InboxPath : definition.BaseRoot);
            var indexFolder = catalog.DirectoryFor(definition);
            foreach (var file in files)
            {
                var full = Path.GetFullPath(Path.Combine(root, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                var signature = string.IsNullOrEmpty(file.Hash) ? file.Size.ToString(CultureInfo.InvariantCulture) + ":" + file.ModifiedTicks.ToString(CultureInfo.InvariantCulture) : file.Hash;
                wanted[full] = new Wanted
                {
                    Source = new SemanticSource { Key = full, Kind = "file", Title = Path.GetFileName(full), IndexName = definition.Name, FullPath = full, Signature = signature },
                    Order = file.ModifiedTicks,
                    Rank = isInbox ? 1 : 2 + files.Count,
                    // The text its own index holds (asked to that index, not guessed from the path, which a base written with «/» did not match): the files
                    // themselves are not read again (they may be in the cloud, or big)
                    Text = () => IndexContentReader.TryGetContent(indexFolder, root, full),
                };
            }
        }

        var reader = Reader;
        if (reader != ReaderNone && _context.Reader.HasDatabase)
        {
            var order = long.MaxValue / 2;
            foreach (var (id, title, feed, signature) in _context.Reader.Store.SemanticArticles(reader == ReaderFavorites))
            {
                var key = Reader_ + id.ToString(CultureInfo.InvariantCulture);
                var entryId = id;
                wanted[key] = new Wanted
                {
                    Source = new SemanticSource { Key = key, Kind = "article", Title = title + " — " + feed, EntryId = id, Signature = signature },
                    Order = order--, // newest first
                    Text = () => _context.Reader.Store.Entry(entryId) is { } entry ? entry.Title + "\n\n" + FeedSummaryPrompt.ToPlainText(entry.FullContent ?? entry.Content) : null,
                };
            }
        }
        return wanted;
    }

    const string Reader_ = "reader:";
}
