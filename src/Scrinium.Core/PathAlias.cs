namespace Scrinium.Core;

/// <summary>{Alias}/sub paths, exactly as the Windows app writes them (src\Anaquel.App\SharedConfig.cs), so an index gets the same folder name on every computer.</summary>
public static class PathAlias
{
    /// <summary>
    /// {Alias}/rest → local path. A path without an alias, or with one this computer does not define, is returned unchanged (and kept as is on the next write).
    /// A relative part that climbs out of the alias (".." or ".") is refused: a shared file is not trusted to point anywhere.
    /// </summary>
    public static string Resolve(string path, IDictionary<string, string> roots)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '{') return path;
        var end = path.IndexOf('}');
        if (end < 0) return path;
        if (!roots.TryGetValue(path.Substring(1, end - 1), out var root) || string.IsNullOrWhiteSpace(root)) return path;
        var rest = path.Substring(end + 1).TrimStart('/', '\\');
        if (rest.Split('/', '\\').Any(part => part == ".." || part == "."))
            throw new InvalidDataException("El archivo compartido contiene una ruta relativa insegura: " + path);
        return rest.Length == 0 ? root : Path.Combine(root, rest.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
    }

    /// <summary>Local path → {Alias}/rest using the longest alias that contains it (by the rules of the file system that holds it); paths outside every alias are returned as they are.</summary>
    public static string MakePortable(string path, IDictionary<string, string> roots)
    {
        if (string.IsNullOrEmpty(path) || path[0] == '{') return path;
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception) { return path; }
        string bestAlias = null, bestRoot = null;
        foreach (var pair in roots)
        {
            var root = pair.Value?.TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(root) || !PathSemantics.IsWithinRoot(full, root)) continue;
            if (bestRoot == null || root.Length > bestRoot.Length) { bestAlias = pair.Key; bestRoot = root; }
        }
        if (bestAlias == null) return path;
        var rest = PathSemantics.GetRelativePathWithinRoot(bestRoot, full);
        return "{" + bestAlias + "}" + (rest == "." || rest.Length == 0 ? "" : "/" + rest.Replace('\\', '/'));
    }

    /// <summary>
    /// <see cref="MakePortable"/> for a name another computer must recognise. The Mac defines an alias «Inbox» by itself, for whatever folder it has there: written with it,
    /// an Inbox kept in the synced folder would not be the same one as in Windows, and two private ones would be.
    /// </summary>
    public static string MakePortableForOthers(string path, IDictionary<string, string> roots) =>
        MakePortable(path, roots.Where(r => !string.Equals(r.Key, "Inbox", StringComparison.OrdinalIgnoreCase)).ToDictionary(r => r.Key, r => r.Value));

    /// <summary>The alias a path uses that <paramref name="roots"/> does not define, or null.</summary>
    public static string MissingAlias(string path, IDictionary<string, string> roots)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '{') return null;
        var end = path.IndexOf('}');
        if (end < 0) return null;
        var alias = path.Substring(1, end - 1);
        return roots.ContainsKey(alias) ? null : alias;
    }
}
