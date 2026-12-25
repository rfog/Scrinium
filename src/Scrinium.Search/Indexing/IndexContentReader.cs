using System.Security.Cryptography;
using System.IO;
using System.Threading;
using Lucene.Net.Index;
using Lucene.Net.Search;
using LuceneDirectory = Lucene.Net.Store.Directory;

namespace Scrinium.Search.Indexing;

/// <summary>Reads back the text the indexer stored for a file, so a preview does not have to extract it again.</summary>
public static class IndexContentReader
{
    /// <summary>Returns previously stored text without inspecting or opening the source file.</summary>
    public static string? TryGetStoredContent(string indexDirectory, string baseRoot, string fullPath)
    {
        if (!System.IO.Directory.Exists(indexDirectory)) return null;
        var relative = Compat.RelativePath(baseRoot, fullPath).Replace((char)92, '/');
        if (IndexOpen.TryOpen(indexDirectory) is not { } open) return null;
        using LuceneDirectory directory = open.Directory;
        using var reader = open.Reader;
        var searcher = new IndexSearcher(reader);
        var hits = searcher.Search(new TermQuery(new Term(IndexSchema.PathKey, IndexSchema.MakeKey(relative))), 1);
        if (hits.TotalHits == 0) return null;
        var doc = searcher.Doc(hits.ScoreDocs[0].Doc);
        if (doc.Get(IndexSchema.TextLength) == FolderIndexer.PendingTextLength.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null;
        return doc.Get(IndexSchema.Content);
    }

    /// <returns>The stored text, or null when the file is not in the index or has changed since it was indexed.</returns>
    public static string? TryGetContent(string indexDirectory, string baseRoot, string fullPath)
        => TryGetContent(indexDirectory, baseRoot, fullPath, CancellationToken.None);

    /// <summary>Cancellation-aware variant for previews and other bounded-lifetime readers.</summary>
    public static string? TryGetContent(string indexDirectory, string baseRoot, string fullPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new FileInfo(fullPath);
        if (!info.Exists || !System.IO.Directory.Exists(indexDirectory))
        {
            return null;
        }

        var relative = Compat.RelativePath(baseRoot, fullPath).Replace((char)92, '/');
        if (IndexOpen.TryOpen(indexDirectory) is not { } open) return null;
        using LuceneDirectory directory = open.Directory;
        using var reader = open.Reader;
        var searcher = new IndexSearcher(reader);
        var hits = searcher.Search(new TermQuery(new Term(IndexSchema.PathKey, IndexSchema.MakeKey(relative))), 1);
        if (hits.TotalHits == 0)
        {
            return null;
        }

        var doc = searcher.Doc(hits.ScoreDocs[0].Doc);
        if (doc.Get(IndexSchema.TextLength) == FolderIndexer.PendingTextLength.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null; // name only: the caller reads the file
        var sameSize = long.TryParse(doc.Get(IndexSchema.Size), out var size) && size == info.Length;
        var sameTime = long.TryParse(doc.Get(IndexSchema.ModifiedTicks), out var ticks) && ticks == info.LastWriteTimeUtc.Ticks;
        if (!sameSize || !sameTime) return null;

        var indexedHash = doc.Get(IndexSchema.Hash);
        if (string.IsNullOrEmpty(indexedHash)) return doc.Get(IndexSchema.Content); // compatibility with indexes predating stored hashes
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        var currentHash = HashStream(stream, cancellationToken);
        info.Refresh();
        if (info.Length != size || info.LastWriteTimeUtc.Ticks != ticks ||
            !string.Equals(currentHash, indexedHash, StringComparison.Ordinal)) return null;
        return doc.Get(IndexSchema.Content);
    }

    internal static string HashStream(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Compat.ToHex(hash.GetHashAndReset());
    }
}
