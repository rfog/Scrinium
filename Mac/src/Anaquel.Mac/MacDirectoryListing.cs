namespace Anaquel.Mac;

internal static class MacDirectoryListing
{
    internal static List<string> ReadVisible(
        Func<IEnumerable<string>> enumerate,
        Func<string, bool> isVisible,
        CancellationToken cancellationToken = default,
        bool sortResults = true)
    {
        ArgumentNullException.ThrowIfNull(enumerate);
        ArgumentNullException.ThrowIfNull(isVisible);
        var entries = new List<string>();
        try
        {
            foreach (var path in enumerate())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (isVisible(path)) entries.Add(path);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
                {
                    // An entry that disappears or becomes inaccessible should not hide its siblings.
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            // Keep any entries yielded before an enumeration error, as the Windows file list does.
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!sortResults) return entries;
        var indexed = entries.Select((path, index) => (Path: path, Index: index, Name: Path.GetFileName(path))).ToArray();
        Array.Sort(indexed, (left, right) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var byName = StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
            return byName != 0 ? byName : left.Index.CompareTo(right.Index);
        });
        return indexed.Select(entry => entry.Path).ToList();
    }
}
