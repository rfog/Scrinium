using Lucene.Net.Index;
using Scrinium.Search.Searching;

namespace Scrinium.Search.Indexing;

/// <summary>
/// The path, the folded file name and the date of every document of an index, by its document number. The date is only stored, not indexed, so filtering or ordering by it
/// (and looking in the names alone) is done here. Read once for each state of an index and kept in memory.
/// </summary>
internal sealed class IndexFileList
{
    /// <summary>Null for a deleted document.</summary>
    public string[] Paths { get; }
    public string[] Names { get; }
    public long[] Ticks { get; }

    private static readonly Dictionary<string, (string State, Lazy<IndexFileList> List)> Cache = new(IndexSchema.PathComparer);

    /// <summary>The list for the state <paramref name="reader"/> has open: its document numbers are the ones of that reader.</summary>
    public static IndexFileList For(string indexDirectory, DirectoryReader reader)
    {
        // The name of the commit tells a rebuild from an update that happens to reach the same version
        var state = reader.IndexCommit.SegmentsFileName + "|" + reader.Version + "|" + reader.MaxDoc + "|" + reader.NumDocs;
        Lazy<IndexFileList> list;
        lock (Cache)
        {
            if (Cache.TryGetValue(indexDirectory, out var hit) && hit.State == state) list = hit.List;
            else Cache[indexDirectory] = (state, list = new Lazy<IndexFileList>(() => new IndexFileList(reader)));
        }
        try { return list.Value; }
        catch
        {
            lock (Cache) if (Cache.TryGetValue(indexDirectory, out var failed) && failed.List == list) Cache.Remove(indexDirectory); // tried again the next time
            throw;
        }
    }

    private IndexFileList(DirectoryReader reader)
    {
        Paths = new string[reader.MaxDoc];
        Names = new string[reader.MaxDoc];
        Ticks = new long[reader.MaxDoc];
        var liveDocs = MultiFields.GetLiveDocs(reader);
        const int block = 512;
        Parallel.For(0, (Paths.Length + block - 1) / block, new ParallelOptions { MaxDegreeOfParallelism = 4 }, b =>
        {
            for (var doc = b * block; doc < Math.Min(Paths.Length, (b + 1) * block); doc++)
            {
                if (liveDocs is not null && !liveDocs.Get(doc)) continue;
                var visitor = new Visitor();
                reader.Document(doc, visitor);
                if (visitor.Path is null) continue;
                Paths[doc] = visitor.Path;
                Names[doc] = TermMatcher.Normalize(System.IO.Path.GetFileName(visitor.Path));
                Ticks[doc] = visitor.Ticks;
            }
        });
    }

    /// <summary>Stops at the date, which is stored before the text: going on would unpack the whole text of every document (minutes in a large index).</summary>
    private sealed class Visitor : StoredFieldVisitor
    {
        private bool _dated;
        public string Path { get; private set; }
        public long Ticks { get; private set; }

        public override Status NeedsField(FieldInfo field) =>
            _dated ? Status.STOP : field.Name is IndexSchema.Path or IndexSchema.ModifiedTicks ? Status.YES : Status.NO;

        public override void StringField(FieldInfo field, string value)
        {
            if (field.Name == IndexSchema.Path) { Path = value; return; }
            _dated = true;
            if (long.TryParse(value, out var ticks)) Ticks = ticks;
        }
    }
}
