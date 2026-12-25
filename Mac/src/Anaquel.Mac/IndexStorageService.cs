namespace Anaquel.Mac;

/// <summary>Manages the local folder that holds Lucene indexes without reindexing source documents.</summary>
internal static class IndexStorageService
{
    public static IReadOnlyList<string> IndexFolders(string storage) => IndexStorage.IndexFolders(storage);

    public static long SizeOf(IEnumerable<string> folders) => IndexStorage.SizeOf(folders);

    public static string FormatSize(long bytes) => IndexStorage.FormatSize(bytes);

    public static long? FreeSpace(string folder) => IndexStorage.FreeSpace(folder);

    public static string? Validate(string folder, string currentFolder, string dataDirectory, string inboxDirectory,
        IEnumerable<string> baseRoots, string userHome)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) return "Elige una ruta absoluta para los índices.";
        string full;
        try { full = Path.GetFullPath(folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return "La ruta de índices no es válida."; }
        var current = Path.GetFullPath(currentFolder);
        if (SamePath(full, current)) return null;
        var defaultFolder = Path.Combine(dataDirectory, "Indexes");
        var isDefaultFolder = SamePath(full, defaultFolder);
        if (MacWritableFolderPolicy.Overlaps(full, current)) return "La carpeta elegida no puede contener la carpeta actual de índices ni estar dentro de ella.";
        if (!isDefaultFolder && MacWritableFolderPolicy.Overlaps(full, dataDirectory)) return "Guarda los índices fuera de la carpeta de datos de ScriniumMac.";
        if (MacWritableFolderPolicy.Overlaps(full, inboxDirectory)) return "Guarda los índices fuera del Inbox.";
        foreach (var root in baseRoots)
            if (MacWritableFolderPolicy.Overlaps(full, root)) return "Guarda los índices fuera de las bases documentales.";
        if (CloudProviderPathPolicy.IsPotentialOnlineOnlyFile(Path.Combine(full, ".anaquel-index-probe"), userHome))
            return "Los índices deben estar en una carpeta local que no gestione un proveedor de nube.";
        var rawSegments = folder.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Any(segment => segment == "..")) return "La ruta de índices no puede contener «..».";
        var forbiddenRoots = baseRoots.Append(inboxDirectory);
        if (!isDefaultFolder) forbiddenRoots = forbiddenRoots.Append(dataDirectory);
        var pathError = MacWritableFolderPolicy.Validate(full, forbiddenRoots);
        if (pathError is not null) return pathError;
        try
        {
            Directory.CreateDirectory(full);
            var probe = Path.Combine(full, ".anaquel-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return "No se puede escribir en la carpeta elegida: " + ex.Message; }
        return null;
    }

    public static Task<int> MoveAsync(string from, string to, IProgress<string>? progress, CancellationToken cancellationToken) =>
        IndexStorage.MoveAsync(from, to, progress, cancellationToken);

    private static bool SamePath(string first, string second) => PathSemantics.PathsEqual(first, second);
}
