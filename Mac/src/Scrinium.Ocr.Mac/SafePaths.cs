namespace Anaquel.Mac;

internal static class SafePaths
{
    /// <summary>Fails closed when a source is missing, cannot be inspected, or traverses a symbolic link.</summary>
    public static bool IsSafeSource(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            return (File.Exists(fullPath) || Directory.Exists(fullPath)) && !ContainsSymlink(fullPath, includeDescendants: false);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool ContainsSymlink(string path, bool includeDescendants = true)
    {
        var full = Path.GetFullPath(path);
        for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current))!)
        {
            var info = Directory.Exists(current) ? (FileSystemInfo)new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null) return true;
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            if (string.IsNullOrEmpty(parent) || PathSemantics.PathsEqual(parent, current)) break;
        }
        if (!includeDescendants) return false;
        if (File.Exists(full)) return false;
        if (!Directory.Exists(full)) return false;
        var pending = new Stack<string>();
        pending.Push(full);
        while (pending.Count > 0)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                var info = Directory.Exists(entry) ? (FileSystemInfo)new DirectoryInfo(entry) : new FileInfo(entry);
                if (info.LinkTarget is not null) return true;
                if (Directory.Exists(entry)) pending.Push(entry);
            }
        }
        return false;
    }
}
