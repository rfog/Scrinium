using System.Security.Cryptography;
using System.Text.Json;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

internal sealed record DuplicateScope(string Name, string Root, string IndexDirectory);

internal sealed class DuplicateFile
{
    public required string ScopeName { get; init; }
    public required string Root { get; init; }
    public required string RelativePath { get; init; }
    public required string Hash { get; init; }
    public required long Size { get; init; }
    public required long ModifiedUtcTicks { get; init; }
    public bool IsAllowed { get; set; }
    public string FullPath => Path.GetFullPath(Path.Combine(Root, RelativePath.Replace('/', Path.DirectorySeparatorChar)));
    public string Name => Path.GetFileName(RelativePath);
    public string SizeText => FormatSize(Size);
    public string GroupKey => Size.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Hash;
    public string AllowedKey => FullPath;
    public string GroupTitle { get; set; } = "";

    private static string FormatSize(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024
        ? $"{bytes / 1024.0:0.#} KB" : bytes < 1024L * 1024 * 1024
            ? $"{bytes / 1048576.0:0.#} MB" : $"{bytes / 1073741824.0:0.##} GB";
}

internal sealed record DuplicateSearchResult(IReadOnlyList<DuplicateFile> Files, int StaleFiles, int UnreadableFiles, long WastedBytes);

/// <summary>Groups exact content duplicates using the SHA-256 stored in the selected Lucene indexes.</summary>
internal sealed class DuplicateService
{
    private readonly string _allowedFile;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public DuplicateService(string appDataDirectory) => _allowedFile = Path.Combine(appDataDirectory, "Duplicates", "allowed.json");

    internal static bool SelectionLeavesCurrentCopy(IReadOnlyCollection<DuplicateFile> allFiles,
        IReadOnlyCollection<DuplicateFile> selectedFiles, out string groupTitle)
    {
        var selectedPaths = new HashSet<string>(selectedFiles.Select(item => item.FullPath), PathSemantics.Comparer);
        foreach (var selectedGroup in selectedFiles.GroupBy(item => item.GroupKey, StringComparer.Ordinal))
        {
            var group = allFiles.Where(item => string.Equals(item.GroupKey, selectedGroup.Key, StringComparison.Ordinal)).ToArray();
            if (selectedPaths.Count(path => group.Any(item => PathSemantics.PathsEqual(item.FullPath, path))) >= group.Length)
            {
                groupTitle = selectedGroup.First().GroupTitle;
                return false;
            }
        }
        groupTitle = string.Empty;
        return true;
    }

    public DuplicateSearchResult Find(IEnumerable<DuplicateScope> scopes, long minimumBytes, bool showAllowed, CancellationToken ct,
        Func<string, bool>? canReadSource = null)
    {
        var allowed = LoadAllowed();
        var all = new List<DuplicateFile>();
        var stale = 0;
        var unreadable = 0;
        foreach (var scope in scopes)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var indexed in IndexInventory.Read(scope.IndexDirectory))
            {
                ct.ThrowIfCancellationRequested();
                if (indexed.Size <= 0 || indexed.Size < minimumBytes || string.IsNullOrWhiteSpace(indexed.Hash)) continue;
                var path = Path.GetFullPath(Path.Combine(scope.Root, indexed.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                FileInfo info;
                try { info = new FileInfo(path); if (!info.Exists || !IsWithinRoot(scope.Root, path) || HasReparsePoint(scope.Root, path)) { stale++; continue; } }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stale++; continue; }
                if (info.Length != indexed.Size || info.LastWriteTimeUtc.Ticks != indexed.ModifiedTicks) { stale++; continue; }
                var item = new DuplicateFile
                {
                    ScopeName = scope.Name,
                    Root = scope.Root,
                    RelativePath = indexed.RelativePath,
                    Hash = indexed.Hash,
                    Size = indexed.Size,
                    ModifiedUtcTicks = indexed.ModifiedTicks,
                    IsAllowed = allowed.Contains(path),
                };
                if (!item.IsAllowed || showAllowed) all.Add(item);
            }
        }

        // The same physical file may be covered by two nested indexes; show it once.
        var unique = all.GroupBy(item => item.FullPath, PathSemantics.Comparer).Select(group => group.First()).ToList();
        // Only equal-size files can be duplicates. Verify their current bytes before trusting
        // the index hash, otherwise a same-size replacement with a preserved timestamp can
        // create a false duplicate group.
        var current = new List<DuplicateFile>(unique.Count);
        foreach (var sameSize in unique.GroupBy(item => item.Size).Where(group => group.Count() > 1))
        {
            foreach (var item in sameSize)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (canReadSource is not null && !canReadSource(item.FullPath))
                    {
                        unreadable++;
                        continue;
                    }
                    var info = new FileInfo(item.FullPath);
                    var hash = HashFile(item.FullPath);
                    info.Refresh();
                    if (!info.Exists || info.Length != item.Size || info.LastWriteTimeUtc.Ticks != item.ModifiedUtcTicks ||
                        !string.Equals(hash, item.Hash, StringComparison.Ordinal))
                    {
                        stale++;
                        continue;
                    }
                    current.Add(item);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    stale++;
                }
            }
        }

        var files = current.GroupBy(item => item.GroupKey, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .SelectMany(group =>
            {
                var members = group.OrderBy(item => item.FullPath, PathSemantics.Comparer).ToArray();
                var first = members[0];
                var title = $"{members.Length} copias de «{first.Name}» · {first.SizeText} cada una";
                foreach (var member in members) member.GroupTitle = title;
                return members;
            })
            .OrderBy(item => item.GroupTitle, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.FullPath, PathSemantics.Comparer)
            .ToArray();
        var wasted = files.GroupBy(item => item.GroupKey, StringComparer.Ordinal)
            .Sum(group => group.First().Size * Math.Max(0, group.Count(item => !item.IsAllowed) - (group.Any(item => item.IsAllowed) ? 0 : 1)));
        return new DuplicateSearchResult(files, stale, unreadable, wasted);
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1024 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public bool IsCurrentForTrash(DuplicateFile item, Func<string, bool>? canReadSource, out string reason)
    {
        var path = item.FullPath;
        try
        {
            if (!IsWithinRoot(item.Root, path) || HasReparsePoint(item.Root, path))
            {
                reason = "la ruta ya no pertenece a una base gestionada o atraviesa un enlace simbólico";
                return false;
            }
            if (!File.Exists(path))
            {
                reason = "el archivo ya no existe";
                return false;
            }
            if (canReadSource is not null && !canReadSource(path))
            {
                reason = "no hay permiso para volver a leer el archivo sincronizado";
                return false;
            }

            var info = new FileInfo(path);
            var size = info.Length;
            var modified = info.LastWriteTimeUtc.Ticks;
            if (size != item.Size || modified != item.ModifiedUtcTicks)
            {
                reason = "el tamaño o la fecha cambiaron desde la búsqueda";
                return false;
            }

            var hash = HashFile(path);
            info.Refresh();
            if (!info.Exists || info.Length != item.Size || info.LastWriteTimeUtc.Ticks != item.ModifiedUtcTicks ||
                !string.Equals(hash, item.Hash, StringComparison.Ordinal))
            {
                reason = "el contenido cambió desde la búsqueda";
                return false;
            }

            reason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            reason = "no se pudo volver a validar: " + ex.Message;
            return false;
        }
    }

    private static bool IsWithinRoot(string root, string path)
    {
        return PathSemantics.IsWithinRoot(path, root) && !PathSemantics.PathsEqual(path, root);
    }

    private static bool HasReparsePoint(string root, string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(fullRoot, fullPath);
        if (relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return true;
        var current = fullRoot;
        try
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true;
        }
    }

    public void SetAllowed(IEnumerable<DuplicateFile> files, bool allow)
    {
        var allowed = LoadAllowed();
        foreach (var item in files)
        {
            if (allow) allowed.Add(item.AllowedKey);
            else allowed.Remove(item.AllowedKey);
            item.IsAllowed = allow;
        }
        MacConfigStore.EnsurePrivateDirectory(Path.GetDirectoryName(_allowedFile)!);
        MacConfigStore.Write(_allowedFile,
            JsonSerializer.Serialize(allowed.OrderBy(path => path, PathSemantics.Comparer).ToArray(), JsonOptions));
    }

    private HashSet<string> LoadAllowed()
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(_allowedFile); }
        catch (FileNotFoundException) { return new HashSet<string>(PathSemantics.Comparer); }
        catch (DirectoryNotFoundException) { return new HashSet<string>(PathSemantics.Comparer); }
        if ((attributes & FileAttributes.Directory) != 0 || (attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("El estado de excepciones de duplicados no puede ser una carpeta ni un enlace simbólico. Se detuvo la búsqueda para preservar las copias intencionadas.");
        string[]? paths;
        try { paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(_allowedFile), JsonOptions); }
        catch (JsonException ex)
        {
            throw new InvalidDataException("El estado de excepciones de duplicados está dañado. Se detuvo la búsqueda para no tratar copias intencionadas como sobrantes.", ex);
        }

        if (paths is null || paths.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)))
            throw new InvalidDataException("El estado de excepciones de duplicados contiene rutas inválidas. Se detuvo la búsqueda para preservar las copias intencionadas.");
        try { return new HashSet<string>(paths.Select(Path.GetFullPath), PathSemantics.Comparer); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException("El estado de excepciones de duplicados contiene una ruta inválida. Se detuvo la búsqueda para preservar las copias intencionadas.", ex);
        }
    }
}
