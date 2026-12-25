namespace Anaquel.Mac;

internal static class MacFileListRefreshPolicy
{
    internal static IReadOnlyList<string> RetainExistingSelection(
        IEnumerable<string> selectedPaths,
        IEnumerable<string> currentPaths,
        Func<string, string, bool> pathsEqual)
    {
        ArgumentNullException.ThrowIfNull(selectedPaths);
        ArgumentNullException.ThrowIfNull(currentPaths);
        ArgumentNullException.ThrowIfNull(pathsEqual);
        var available = currentPaths.ToArray();
        var retained = new List<string>();
        foreach (var selected in selectedPaths)
        {
            var current = available.FirstOrDefault(path => pathsEqual(selected, path));
            if (current is not null && !retained.Any(path => pathsEqual(path, current))) retained.Add(current);
        }
        return retained;
    }
}
