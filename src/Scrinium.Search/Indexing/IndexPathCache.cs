using Scrinium.Search.Searching;

namespace Scrinium.Search.Indexing;

/// <summary>
/// The paths of every index in memory, as they are and folded for matching, for the file-name search. An index is read once, however many
/// searches ask for it meanwhile (typing cancels a search, not the reading), and again when it was updated since.
/// </summary>
public static class IndexPathCache
{
    public sealed record Entry(string[] Paths, string[] Folded);

    private static readonly Dictionary<string, (DateTimeOffset Stamp, Task<Entry> Load)> Cache = new(IndexSchema.PathComparer);

    /// <summary>The paths of an index, starting to read them when they are not in memory. <paramref name="stamp"/> is when the index was last updated.</summary>
    public static Task<Entry> Load(string indexDirectory, DateTimeOffset stamp)
    {
        lock (Cache)
        {
            // A reading that failed (an index being replaced, a disk that was away) is tried again
            if (Cache.TryGetValue(indexDirectory, out var hit) && hit.Stamp == stamp && !hit.Load.IsFaulted) return hit.Load;
            var load = Task.Run(() =>
            {
                var paths = IndexInventory.ReadPaths(indexDirectory).ToArray();
                return new Entry(paths, Array.ConvertAll(paths, TermMatcher.Normalize));
            });
            Cache[indexDirectory] = (stamp, load);
            return load;
        }
    }

    /// <summary>Waits for <see cref="Load"/>; cancelling gives up the wait and leaves the reading going for the next search.</summary>
    public static Entry Get(string indexDirectory, DateTimeOffset stamp, CancellationToken ct) =>
        Load(indexDirectory, stamp).WaitAsync(ct).GetAwaiter().GetResult();
}
