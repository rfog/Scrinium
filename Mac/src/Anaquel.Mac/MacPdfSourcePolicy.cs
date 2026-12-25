namespace Anaquel.Mac;

internal static class MacPdfSourcePolicy
{
    public static bool CanRead(string path, IEnumerable<string> allowedRoots)
    {
        if (!File.Exists(path)) return false;
        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }

        var root = allowedRoots
            .Where(candidate => IsWithinRoot(fullPath, candidate))
            .OrderByDescending(candidate => Path.GetFullPath(candidate).Length)
            .FirstOrDefault();
        if (root is null) return false;

        try
        {
            var fullRoot = Path.GetFullPath(root);
            if (!Directory.Exists(fullRoot) || new DirectoryInfo(fullRoot).LinkTarget is not null) return false;
            var info = new FileInfo(fullPath);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null) return false;

            var parent = Path.GetDirectoryName(fullPath);
            while (parent is not null && IsWithinRoot(parent, fullRoot))
            {
                if (new DirectoryInfo(parent).LinkTarget is not null) return false;
                if (PathsEqual(parent, fullRoot)) break;
                parent = Path.GetDirectoryName(parent);
            }
            return parent is not null && PathsEqual(parent, fullRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool IsWithinRoot(string path, string root)
    {
        try
        {
            return PathSemantics.IsWithinRoot(path, root) && !PathSemantics.PathsEqual(path, root);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool PathsEqual(string left, string right) => PathSemantics.PathsEqual(left, right);
}
