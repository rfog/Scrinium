namespace Anaquel.Mac;

internal static class InboxImportService
{
    public static (int Copied, int SkippedLinks, List<string> Errors) CopyToFolder(IEnumerable<string> sources, string destinationFolder) =>
        CopyToFolder(sources, destinationFolder, publishedCopies: null);

    public static (int Copied, int SkippedLinks, List<string> Errors) CopyToFolder(IEnumerable<string> sources, string destinationFolder,
        ICollection<(string Source, string Destination)>? publishedCopies)
        => CopyToFolderWithReadPolicy(sources, destinationFolder, publishedCopies, null);

    internal static (int Copied, int SkippedLinks, List<string> Errors) CopyToFolderWithReadPolicy(IEnumerable<string> sources, string destinationFolder,
        ICollection<(string Source, string Destination)>? publishedCopies, Func<string, bool>? canReadSource)
    {
        var targetRoot = Path.GetFullPath(destinationFolder);
        if (!Directory.Exists(targetRoot)) throw new DirectoryNotFoundException("La carpeta de destino no existe.");
        if (ContainsSymlink(targetRoot)) throw new IOException("El destino atraviesa un enlace simbólico.");
        var copied = 0;
        var skippedLinks = 0;
        var errors = new List<string>();
        foreach (var source in sources.Distinct(PathComparer))
        {
            string? destination = null;
            try
            {
                var fullSource = Path.GetFullPath(source);
                var isDirectory = Directory.Exists(fullSource);
                if (!isDirectory && !File.Exists(fullSource)) throw new FileNotFoundException("El elemento ya no está disponible.");
                if (ContainsSymlink(fullSource) || (File.GetAttributes(fullSource) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("No se copian elementos que atraviesen enlaces simbólicos.");
                if (IsSameOrWithin(targetRoot, fullSource)) throw new IOException("No se puede copiar una carpeta dentro de sí misma.");
                if (PathsEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullSource)) ?? "", targetRoot))
                    throw new IOException("El elemento ya está en la carpeta de destino.");
                EnsureReadableTree(fullSource, canReadSource);
                if (isDirectory)
                    skippedLinks += CopyDirectoryUnique(fullSource, targetRoot, Path.GetFileName(Path.TrimEndingDirectorySeparator(fullSource)),
                        path => publishedCopies?.Add((fullSource, path)), canReadSource);
                else
                    CopyFileUnique(fullSource, targetRoot, Path.GetFileName(fullSource), path => publishedCopies?.Add((fullSource, path)), canReadSource);
                copied++;
            }
            catch (Exception ex)
            {
                if (destination is not null)
                {
                    try { if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true); else if (File.Exists(destination)) File.Delete(destination); }
                    catch { }
                }
                errors.Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(source)) + ": " + ex.Message);
            }
        }
        return (copied, skippedLinks, errors);
    }

    public static (int Copied, List<string> Errors) CopyFiles(IEnumerable<string> sources, string inbox) =>
        CopyFilesWithReadPolicy(sources, inbox, null);

    internal static (int Copied, List<string> Errors) CopyFilesWithReadPolicy(IEnumerable<string> sources, string inbox, Func<string, bool>? canReadSource)
    {
        var copied = 0;
        var errors = new List<string>();
        foreach (var source in sources.Distinct(PathComparer))
        {
            try
            {
                var fullSource = Path.GetFullPath(source);
                if (!File.Exists(fullSource)) throw new FileNotFoundException("El archivo ya no está disponible.");
                if (ContainsSymlink(fullSource) || (File.GetAttributes(fullSource) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("No se importan archivos que atraviesen enlaces simbólicos.");
                EnsureReadableTree(fullSource, canReadSource);
                var inboxRoot = PrepareDestination(inbox);
                CopyFileUnique(fullSource, inboxRoot, Path.GetFileName(fullSource), canReadSource: canReadSource);
                copied++;
            }
            catch (Exception ex) { errors.Add(Path.GetFileName(source) + ": " + ex.Message); }
        }
        return (copied, errors);
    }

    public static (int Copied, int SkippedLinks, List<string> Errors) CopyFolders(IEnumerable<string> sources, string inbox) =>
        CopyFoldersWithReadPolicy(sources, inbox, null);

    internal static (int Copied, int SkippedLinks, List<string> Errors) CopyFoldersWithReadPolicy(IEnumerable<string> sources, string inbox,
        Func<string, bool>? canReadSource)
    {
        var copied = 0; var skippedLinks = 0; var errors = new List<string>();
        foreach (var source in sources.Distinct(PathComparer))
        {
            try
            {
                var fullSource = Path.GetFullPath(source);
                if (!Directory.Exists(fullSource)) throw new DirectoryNotFoundException("La carpeta ya no está disponible.");
                if (ContainsSymlink(fullSource) || (File.GetAttributes(fullSource) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("No se importan carpetas que atraviesen enlaces simbólicos.");
                EnsureReadableTree(fullSource, canReadSource);
                var root = PrepareDestination(inbox);
                if (IsSameOrWithin(fullSource, root) || IsSameOrWithin(root, fullSource))
                    throw new IOException("No se puede importar una carpeta desde el propio Inbox.");
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullSource));
                skippedLinks += CopyDirectoryUnique(fullSource, root, name, canReadSource: canReadSource);
                copied++;
            }
            catch (Exception ex) { errors.Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(source)) + ": " + ex.Message); }
        }
        return (copied, skippedLinks, errors);
    }

    private static int CopyDirectory(string source, string destination, Func<string, bool>? canReadSource = null)
    {
        var skippedLinks = 0;
        Directory.CreateDirectory(destination);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) { skippedLinks++; continue; }
                var target = Path.Combine(destination, Path.GetFileName(entry));
                if ((attributes & FileAttributes.Directory) != 0) skippedLinks += CopyDirectory(entry, target, canReadSource);
                else
                {
                    ManagedFileTransferService.CopyFileVerified(entry, target, canReadSource);
                }
            }
            return skippedLinks;
        }
        catch
        {
            Directory.Delete(destination, recursive: true);
            throw;
        }
    }

    private static string PrepareDestination(string inbox)
    {
        var fullPath = Path.GetFullPath(inbox);
        if (ContainsSymlink(fullPath)) throw new IOException("El Inbox atraviesa un enlace simbólico.");
        Directory.CreateDirectory(fullPath);
        if (ContainsSymlink(fullPath)) throw new IOException("El Inbox atraviesa un enlace simbólico.");
        return fullPath;
    }

    private static void CopyFileUnique(string source, string destinationDirectory, string name, Action<string>? published = null,
        Func<string, bool>? canReadSource = null)
    {
        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var staging = Path.Combine(destinationDirectory, ".anaquel-import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            ManagedFileTransferService.CopyFileVerified(source, staging, canReadSource);
            for (var suffix = 1; ; suffix++)
            {
                var candidateName = suffix == 1 ? name : stem + " (" + suffix + ")" + extension;
                var candidate = Path.Combine(destinationDirectory, candidateName);
                try { File.Move(staging, candidate); published?.Invoke(candidate); return; }
                catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { }
            }
        }
        finally { try { if (File.Exists(staging)) File.Delete(staging); } catch { } }
    }

    private static int CopyDirectoryUnique(string source, string destinationDirectory, string name, Action<string>? published = null,
        Func<string, bool>? canReadSource = null)
    {
        var staging = Path.Combine(destinationDirectory, ".anaquel-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            var skippedLinks = CopyDirectory(source, staging, canReadSource);
            for (var suffix = 1; ; suffix++)
            {
                var candidateName = suffix == 1 ? name : name + " (" + suffix + ")";
                var candidate = Path.Combine(destinationDirectory, candidateName);
                try { Directory.Move(staging, candidate); published?.Invoke(candidate); return skippedLinks; }
                catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { }
            }
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { } }
    }

    private static void EnsureReadableTree(string source, Func<string, bool>? canReadSource)
    {
        if (canReadSource is null) return;
        var pending = new Stack<string>();
        pending.Push(source);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
            if ((attributes & FileAttributes.Directory) != 0)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(current)) pending.Push(child);
            }
            else if (!canReadSource(current))
                throw new UnauthorizedAccessException($"No se copió «{Path.GetFileName(current)}»: la política cloud no autoriza leerlo.");
        }
    }

    private static bool PathsEqual(string left, string right) => PathSemantics.PathsEqual(left, right);

    private static StringComparer PathComparer => PathSemantics.Comparer;

    private static bool IsSameOrWithin(string path, string root)
    {
        return PathSemantics.IsWithinRoot(path, root);
    }

    private static bool ContainsSymlink(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            try { if (new DirectoryInfo(current).LinkTarget is not null || new FileInfo(current).LinkTarget is not null) return true; }
            catch { return true; }
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            if (string.IsNullOrEmpty(parent) || PathsEqual(parent, current)) break;
            current = parent;
        }
        return false;
    }
}
