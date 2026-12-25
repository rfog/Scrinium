using System.Numerics;
using Microsoft.Data.Sqlite;

namespace Scrinium.Server.Semantic;

/// <summary>A document in the index of meaning: a file of an index or an article of the reader, with what it was like when it was read.</summary>
sealed class SemanticSource
{
    public string Key { get; set; } = "";

    /// <summary>«file» or «article».</summary>
    public string Kind { get; set; } = "file";
    public string Title { get; set; } = "";
    public string IndexName { get; set; } = "";
    public string FullPath { get; set; }
    public long? EntryId { get; set; }

    /// <summary>What changes when the document changes (its hash, or its size and date; for an article, the length of its texts).</summary>
    public string Signature { get; set; } = "";
    public int Chunks { get; set; }
}

/// <summary>A passage found, with what its document is.</summary>
sealed class SemanticHit
{
    public SemanticSource Source { get; set; }
    public int Position { get; set; }
    public string Text { get; set; } = "";
    public double Score { get; set; }
}

/// <summary>
/// <c>semantic.db</c>: the documents and their passages with a vector each. A vector is kept in 8 bits with its own scale (384 bytes and a float instead of 1.5 KB): for
/// ranking passages the difference does not show, and a big archive fits in memory (400 bytes a passage). The search goes through every vector in memory, on several
/// processors, and needs no index of its own. The vectors are in blocks, because one array cannot go over 2 GB, and what is saved or deleted is changed in memory too:
/// with millions of passages, reading them all again after each document would make every search wait minutes while a base is being prepared.
/// </summary>
sealed class SemanticStore
{
    const int BlockBits = 16, BlockSize = 1 << BlockBits;

    /// <summary>What a passage takes in memory, and more or less in the file (measured: 2 GB with 946 000).</summary>
    public const int MemoryPerPassage = E5Embedder.Dimensions + 16, DiskPerPassage = 2200;

    sealed class Block
    {
        public readonly sbyte[] Vectors = new sbyte[BlockSize * E5Embedder.Dimensions];
        public readonly float[] Scales = new float[BlockSize];
        public readonly long[] Ids = new long[BlockSize];
        public readonly int[] SourceOf = new int[BlockSize];
        public int Count;
    }

    readonly string _connection;

    /// <summary>For what is in memory and for writing: what is saved goes to the file and to memory with nothing in between.</summary>
    readonly object _gate = new();
    bool _loaded;
    readonly List<Block> _blocks = new();

    /// <summary>Null where a document has been replaced or deleted: its passages stay in the blocks, skipped, until there are too many.</summary>
    readonly List<SemanticSource> _sources = new();
    readonly Dictionary<string, int> _places = new(StringComparer.Ordinal);
    int _dead;

    public SemanticStore(string path)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        using var db = Open();
        Execute(db, "PRAGMA journal_mode=WAL");
        Execute(db, @"
CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS sources(key TEXT PRIMARY KEY, kind TEXT NOT NULL, title TEXT NOT NULL DEFAULT '', index_name TEXT NOT NULL DEFAULT '', full_path TEXT, entry_id INTEGER,
  signature TEXT NOT NULL DEFAULT '', chunks INTEGER NOT NULL DEFAULT 0, updated INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS chunks(id INTEGER PRIMARY KEY, source_key TEXT NOT NULL REFERENCES sources(key) ON DELETE CASCADE, position INTEGER NOT NULL, text TEXT NOT NULL,
  scale REAL NOT NULL, vector BLOB NOT NULL);
CREATE INDEX IF NOT EXISTS chunks_by_source ON chunks(source_key);");
    }

    SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        Execute(db, "PRAGMA foreign_keys=ON");
        return db;
    }

    static void Execute(SqliteConnection db, string sql, params (string, object)[] values)
    {
        using var command = Command(db, sql, values);
        command.ExecuteNonQuery();
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params (string, object)[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public string Setting(string key)
    {
        using var db = Open();
        using var command = Command(db, "SELECT value FROM settings WHERE key=$k", ("$k", key));
        return command.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        using var db = Open();
        Execute(db, "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$k", key), ("$v", value));
    }

    /// <summary>Every source and its signature, to compare with what there is now.</summary>
    public Dictionary<string, string> Signatures()
    {
        using var db = Open();
        using var command = Command(db, "SELECT key,signature FROM sources");
        using var row = command.ExecuteReader();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        while (row.Read()) map[row.GetString(0)] = row.GetString(1);
        return map;
    }

    /// <summary>From the documents, not counting the passages one by one: it is asked often, and there may be millions.</summary>
    public (int Sources, int Chunks) Counts()
    {
        using var db = Open();
        using var command = Command(db, "SELECT (SELECT COUNT(*) FROM sources WHERE chunks>0),(SELECT COALESCE(SUM(chunks),0) FROM sources)");
        using var row = command.ExecuteReader();
        row.Read();
        return (row.GetInt32(0), row.GetInt32(1));
    }

    /// <summary>What there is of each index: its documents looked at (also the ones with no text) and their passages.</summary>
    public Dictionary<string, (int Sources, int Chunks)> ByIndex()
    {
        using var db = Open();
        using var command = Command(db, "SELECT index_name,COUNT(*),SUM(chunks) FROM sources WHERE kind='file' GROUP BY index_name");
        using var row = command.ExecuteReader();
        var map = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        while (row.Read()) map[row.GetString(0)] = (row.GetInt32(1), row.GetInt32(2));
        return map;
    }

    /// <summary>Replaces the passages of a source in one go: a search never sees it half done.</summary>
    public void Save(SemanticSource source, IReadOnlyList<string> passages, IReadOnlyList<float[]> vectors)
    {
        var ready = vectors.Take(passages.Count).Select(Quantize).ToList();
        lock (_gate)
        {
            var ids = Write(source, passages, ready);
            if (!_loaded) return;
            try
            {
                Forget(source.Key);
                if (ids.Count == 0) return;
                var place = Place(new SemanticSource { Key = source.Key, Kind = source.Kind, IndexName = source.IndexName ?? "", FullPath = source.FullPath, Chunks = ids.Count });
                for (var i = 0; i < ids.Count; i++) Append(ids[i], ready[i].Scale, ready[i].Bytes, place);
            }
            catch { _loaded = false; throw; } // half in memory: read again from the file
        }
    }

    List<long> Write(SemanticSource source, IReadOnlyList<string> passages, List<(byte[] Bytes, float Scale)> vectors)
    {
        var ids = new List<long>(passages.Count);
        using var db = Open();
        using var transaction = db.BeginTransaction();
        void Run(string sql, params (string, object)[] values) { using var c = Command(db, sql, values); c.Transaction = transaction; c.ExecuteNonQuery(); }
        Run("DELETE FROM chunks WHERE source_key=$k", ("$k", source.Key));
        Run(@"INSERT INTO sources(key,kind,title,index_name,full_path,entry_id,signature,chunks,updated) VALUES($k,$kind,$t,$i,$p,$e,$s,$c,$u)
ON CONFLICT(key) DO UPDATE SET kind=excluded.kind,title=excluded.title,index_name=excluded.index_name,full_path=excluded.full_path,entry_id=excluded.entry_id,
  signature=excluded.signature,chunks=excluded.chunks,updated=excluded.updated",
            ("$k", source.Key), ("$kind", source.Kind), ("$t", source.Title), ("$i", source.IndexName ?? ""), ("$p", source.FullPath), ("$e", source.EntryId),
            ("$s", source.Signature), ("$c", passages.Count), ("$u", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        using (var insert = Command(db, "INSERT INTO chunks(source_key,position,text,scale,vector) VALUES($k,$p,$t,$s,$v) RETURNING id"))
        {
            insert.Transaction = transaction;
            var key = insert.Parameters.AddWithValue("$k", source.Key);
            var position = insert.Parameters.AddWithValue("$p", 0);
            var text = insert.Parameters.AddWithValue("$t", "");
            var scale = insert.Parameters.AddWithValue("$s", 0.0);
            var vector = insert.Parameters.AddWithValue("$v", Array.Empty<byte>());
            for (var i = 0; i < passages.Count; i++)
            {
                var (bytes, factor) = vectors[i];
                position.Value = i;
                text.Value = passages[i];
                scale.Value = (double)factor;
                vector.Value = bytes;
                ids.Add((long)insert.ExecuteScalar());
            }
        }
        transaction.Commit();
        return ids;
    }

    public void Delete(IEnumerable<string> keys)
    {
        lock (_gate)
        {
            var gone = keys.ToList();
            using (var db = Open())
            using (var transaction = db.BeginTransaction())
            {
                foreach (var key in gone)
                    using (var c = Command(db, "DELETE FROM sources WHERE key=$k", ("$k", key))) { c.Transaction = transaction; c.ExecuteNonQuery(); }
                transaction.Commit();
            }
            if (_loaded) foreach (var key in gone) Forget(key);
        }
    }

    // ---- in memory (always inside the gate) ----

    int Place(SemanticSource source)
    {
        _places[source.Key] = _sources.Count;
        _sources.Add(source);
        return _sources.Count - 1;
    }

    void Forget(string key)
    {
        if (!_places.Remove(key, out var place)) return;
        _dead += _sources[place].Chunks;
        _sources[place] = null;
        // A quarter of them for nothing: the next search reads what there is again
        if (_dead > BlockSize && _dead > _blocks.Sum(b => (long)b.Count) / 4) _loaded = false;
    }

    void Append(long id, float scale, byte[] vector, int place)
    {
        if (_blocks.Count == 0 || _blocks[^1].Count == BlockSize) _blocks.Add(new Block());
        var block = _blocks[^1];
        block.Ids[block.Count] = id;
        block.Scales[block.Count] = scale;
        block.SourceOf[block.Count] = place;
        if (vector.Length == E5Embedder.Dimensions) Buffer.BlockCopy(vector, 0, block.Vectors, block.Count * E5Embedder.Dimensions, vector.Length);
        else block.Scales[block.Count] = 0; // the block is new or its place never used: zeros, close to nothing
        block.Count++;
    }

    /// <summary>Reads the vectors now, so that the first search does not have to wait for it.</summary>
    public void Load()
    {
        lock (_gate) LoadIfNeeded();
    }

    void LoadIfNeeded()
    {
        if (_loaded) return;
        _blocks.Clear();
        _sources.Clear();
        _places.Clear();
        _dead = 0;
        using var db = Open();
        using (var c = Command(db, "SELECT key,kind,index_name,full_path,chunks FROM sources WHERE chunks>0"))
        using (var row = c.ExecuteReader())
            while (row.Read())
                Place(new SemanticSource { Key = row.GetString(0), Kind = row.GetString(1), IndexName = row.GetString(2), FullPath = row.IsDBNull(3) ? null : row.GetString(3), Chunks = row.GetInt32(4) });
        using (var c = Command(db, "SELECT id,scale,vector,source_key FROM chunks"))
        using (var row = c.ExecuteReader())
            while (row.Read())
                if (_places.TryGetValue(row.GetString(3), out var place)) Append(row.GetInt64(0), (float)row.GetDouble(1), (byte[])row.GetValue(2), place);
        _loaded = true;
    }

    /// <summary>Each value over the largest of the vector, in -127…127; the scale gives it back.</summary>
    internal static (byte[] Bytes, float Scale) Quantize(float[] vector)
    {
        var max = 0f;
        foreach (var v in vector) max = Math.Max(max, Math.Abs(v));
        var scale = max > 0 ? max / 127f : 1f;
        var bytes = new byte[vector.Length];
        for (var i = 0; i < vector.Length; i++) bytes[i] = unchecked((byte)(sbyte)Math.Clamp(MathF.Round(vector[i] / scale), -127, 127));
        return (bytes, scale);
    }

    static readonly ParallelOptions Several = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

    /// <summary>The <paramref name="max"/> passages closest to the vector, best first.</summary>
    public List<SemanticHit> Search(float[] query, int max)
    {
        var ranked = new List<(long Id, float Score)>();
        if (max <= 0) return new List<SemanticHit>();
        lock (_gate)
        {
            LoadIfNeeded();
            Parallel.ForEach(_blocks, Several, block =>
            {
                var top = new PriorityQueue<int, float>();
                for (var i = 0; i < block.Count; i++)
                {
                    if (_sources[block.SourceOf[i]] == null) continue;
                    var dot = Closeness(query, block, i);
                    if (top.Count < max) top.Enqueue(i, dot);
                    else if (top.TryPeek(out _, out var lowest) && dot > lowest) { top.Dequeue(); top.Enqueue(i, dot); }
                }
                lock (ranked) while (top.TryDequeue(out var i, out var score)) ranked.Add((block.Ids[i], score));
            });
        }
        return Read(ranked.OrderByDescending(r => r.Score).ThenBy(r => r.Id).Take(max).ToList());
    }

    static float Closeness(float[] query, Block block, int chunk)
    {
        var bytes = new ReadOnlySpan<sbyte>(block.Vectors, chunk * E5Embedder.Dimensions, E5Embedder.Dimensions);
        var step = Vector<float>.Count;
        var sum = Vector<float>.Zero;
        var k = 0;
        for (; k <= E5Embedder.Dimensions - Vector<sbyte>.Count; k += Vector<sbyte>.Count)
        {
            Vector.Widen(new Vector<sbyte>(bytes.Slice(k)), out var low, out var high);
            Vector.Widen(low, out var a, out var b);
            Vector.Widen(high, out var c, out var d);
            sum += new Vector<float>(query, k) * Vector.ConvertToSingle(a) + new Vector<float>(query, k + step) * Vector.ConvertToSingle(b)
                + new Vector<float>(query, k + 2 * step) * Vector.ConvertToSingle(c) + new Vector<float>(query, k + 3 * step) * Vector.ConvertToSingle(d);
        }
        var dot = Vector.Sum(sum);
        for (; k < E5Embedder.Dimensions; k++) dot += query[k] * bytes[k];
        return dot * block.Scales[chunk];
    }

    /// <summary>
    /// The <paramref name="max"/> documents closest to the vector among those <paramref name="allowed"/>, each with its best passage. What is not allowed is left out before
    /// choosing: afterwards, a big base nobody asked for would have taken every place. One entry per document, for the same reason: a book has hundreds of passages.
    /// </summary>
    public List<SemanticHit> SearchDocuments(float[] query, int max, Func<SemanticSource, bool> allowed)
    {
        List<(long Id, float Score)> ranked;
        lock (_gate)
        {
            LoadIfNeeded();
            var wanted = _sources.Select(s => s != null && allowed(s)).ToArray();
            var best = new (long Id, float Score)[wanted.Length];
            Array.Fill(best, (-1L, 0f));
            Parallel.ForEach(_blocks, Several, block =>
            {
                // The passages of a document are together, so each block gives a few documents
                var own = new Dictionary<int, (long Id, float Score)>();
                for (var i = 0; i < block.Count; i++)
                {
                    var source = block.SourceOf[i];
                    if (!wanted[source]) continue;
                    var dot = Closeness(query, block, i);
                    if (!own.TryGetValue(source, out var before) || dot > before.Score) own[source] = (block.Ids[i], dot);
                }
                lock (best)
                    foreach (var (source, one) in own)
                        if (best[source].Id < 0 || one.Score > best[source].Score) best[source] = one;
            });
            ranked = best.Where(b => b.Id >= 0).OrderByDescending(b => b.Score).ThenBy(b => b.Id).Take(max).ToList();
        }
        return Read(ranked);
    }

    List<SemanticHit> Read(List<(long Id, float Score)> best)
    {
        if (best.Count == 0) return new List<SemanticHit>();

        using var db = Open();
        var hits = new List<SemanticHit>();
        for (var i = 0; i < best.Count; i++)
        {
            using var command = Command(db, "SELECT c.position,c.text,s.key,s.kind,s.title,s.index_name,s.full_path,s.entry_id FROM chunks c JOIN sources s ON s.key=c.source_key WHERE c.id=$i", ("$i", best[i].Id));
            using var row = command.ExecuteReader();
            if (!row.Read()) continue;
            hits.Add(new SemanticHit
            {
                Position = row.GetInt32(0), Text = row.GetString(1), Score = best[i].Score,
                Source = new SemanticSource { Key = row.GetString(2), Kind = row.GetString(3), Title = row.GetString(4), IndexName = row.GetString(5), FullPath = row.IsDBNull(6) ? null : row.GetString(6), EntryId = row.IsDBNull(7) ? null : row.GetInt64(7) },
            });
        }
        return hits;
    }
}
