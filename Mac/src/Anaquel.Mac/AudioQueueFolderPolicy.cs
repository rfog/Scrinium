namespace Anaquel.Mac;

internal static class AudioQueueFolderPolicy
{
    internal static bool IsStale(string path, bool fromConfiguredFolder, bool busy, ISet<string> availableFiles) =>
        fromConfiguredFolder && !busy && !availableFiles.Contains(Path.GetFullPath(path));

    internal static async Task<HashSet<string>> FilterReadablePathsAsync(IEnumerable<string> paths,
        Func<string, CancellationToken, Task<bool>> canReadSource, CancellationToken cancellationToken)
    {
        var readable = new HashSet<string>(PathSemantics.Comparer);
        foreach (var path in paths.Distinct(PathSemantics.Comparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await canReadSource(path, cancellationToken).ConfigureAwait(false))
                readable.Add(Path.GetFullPath(path));
        }
        return readable;
    }
}
