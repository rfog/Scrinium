using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed record MacFolderEntry(string Path, string Leaf, string Context, string SearchKey);

/// <summary>Indexes directory names (never file contents) for the in-app folder picker.</summary>
internal static class MacFolderCatalog
{
    private const int MaxDepth = 40;
    private const int MaxEntries = 300_000;
    private static readonly object CacheGate = new();
    private static string? _cachedRootsKey;
    private static IReadOnlyList<MacFolderEntry> _cachedEntries = Array.Empty<MacFolderEntry>();
    private static DateTime _cachedAtUtc = DateTime.MinValue;

    internal static Task<IReadOnlyList<MacFolderEntry>> ScanAsync(IEnumerable<string> roots, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var rootPaths = roots.Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(Path.GetFullPath).Distinct(PathSemantics.Comparer).ToArray();
        var rootsKey = string.Join("\0", rootPaths);
        lock (CacheGate)
        {
            if (string.Equals(rootsKey, _cachedRootsKey, StringComparison.Ordinal) &&
                DateTime.UtcNow - _cachedAtUtc < TimeSpan.FromSeconds(60))
                return Task.FromResult(_cachedEntries);
        }

        return Task.Run<IReadOnlyList<MacFolderEntry>>(() =>
        {
            var entries = Scan(rootPaths, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            lock (CacheGate)
            {
                _cachedRootsKey = rootsKey;
                _cachedEntries = entries;
                _cachedAtUtc = DateTime.UtcNow;
            }
            return entries;
        }, cancellationToken);
    }

    internal static IReadOnlyList<MacFolderEntry> Scan(IEnumerable<string> roots, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var entries = new List<MacFolderEntry>();
        var seen = new HashSet<string>(PathSemantics.Comparer);
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            var fullRoot = Path.GetFullPath(root);
            try
            {
                if ((File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0) continue;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) { continue; }
            Add(fullRoot, "Base", 0);
            Walk(fullRoot, Path.GetFileName(Path.TrimEndingDirectorySeparator(fullRoot)), 1);
            if (entries.Count >= MaxEntries) break;
        }
        return entries;

        void Walk(string folder, string context, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > MaxDepth || entries.Count >= MaxEntries) return;
            IEnumerable<string> children;
            try { children = Directory.EnumerateDirectories(folder); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) { return; }
            try
            {
                foreach (var child in children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var leaf = Path.GetFileName(child);
                    if (leaf.Length == 0 || leaf[0] is '.' or '@' or '#' or '~') continue;
                    try
                    {
                        var attributes = File.GetAttributes(child);
                        if ((attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) { continue; }

                    Add(child, context, depth);
                    if (entries.Count >= MaxEntries) return;
                    Walk(child, context + " › " + leaf, depth + 1);
                    if (entries.Count >= MaxEntries) return;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) { }
        }

        void Add(string path, string context, int depth)
        {
            var full = Path.GetFullPath(path);
            if (!seen.Add(full)) return;
            var leaf = depth == 0 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(full)) : Path.GetFileName(full);
            if (string.IsNullOrEmpty(leaf)) leaf = full;
            var shownContext = depth == 0 ? "Base" : context;
            entries.Add(new MacFolderEntry(full, leaf, shownContext, TermMatcher.Normalize(shownContext + " " + leaf + " " + full)));
        }
    }
}
