namespace Anaquel.Mac;

internal static class MacArchiveByDateService
{
    internal sealed record Outcome(List<(string Source, string Destination)> Moves, int Skipped, List<string> Errors);

    public static string? Validate(string? archiveFolder, string? subfolder, IEnumerable<string> baseRoots)
    {
        if (string.IsNullOrWhiteSpace(archiveFolder)) return null;
        string full;
        try { full = Path.GetFullPath(archiveFolder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return "La carpeta de archivo no es válida."; }
        var roots = baseRoots.Where(root => !string.IsNullOrWhiteSpace(root)).Select(Path.GetFullPath).ToArray();
        var archiveBase = roots.FirstOrDefault(root => IsSameOrWithin(full, root));
        if (archiveBase is null) return "La carpeta de archivo debe estar dentro de una base configurada.";
        if (!Directory.Exists(full)) return "La carpeta de archivo debe existir.";
        if (HasSymlinkInPath(full, archiveBase)) return "La carpeta de archivo no puede atravesar enlaces simbólicos.";
        return Scrinium.Core.RuleRunner.ArchiveProblem(full, subfolder, roots);
    }

    public static Outcome Apply(IEnumerable<string> paths, string archiveFolder, string subfolder, IEnumerable<string> baseRoots)
        => ApplyCore(paths, archiveFolder, subfolder, baseRoots, canCopySource: null, forceCopyFallback: false, inboxRoot: null);

    public static Outcome ApplyWithReadPolicy(IEnumerable<string> paths, string archiveFolder, string subfolder,
        IEnumerable<string> baseRoots, Func<string, bool> canCopySource, bool forceCopyFallback = false, string? inboxRoot = null)
    {
        ArgumentNullException.ThrowIfNull(canCopySource);
        return ApplyCore(paths, archiveFolder, subfolder, baseRoots, canCopySource, forceCopyFallback, inboxRoot);
    }

    private static Outcome ApplyCore(IEnumerable<string> paths, string archiveFolder, string subfolder,
        IEnumerable<string> baseRoots, Func<string, bool>? canCopySource, bool forceCopyFallback, string? inboxRoot)
    {
        if (string.IsNullOrWhiteSpace(archiveFolder)) throw new InvalidOperationException("Configura una carpeta de archivo dentro de una base.");
        var roots = baseRoots.Where(root => !string.IsNullOrWhiteSpace(root)).Select(Path.GetFullPath).ToArray();
        var validation = Validate(archiveFolder, subfolder, roots);
        if (validation is not null) throw new InvalidOperationException(validation);
        var archiveRoot = Path.GetFullPath(archiveFolder);
        // Files may come from the Inbox too (it is not a base): archiving what was just captured is the usual case
        var sourceRoots = string.IsNullOrWhiteSpace(inboxRoot) ? roots : roots.Append(Path.GetFullPath(inboxRoot)).ToArray();
        var moves = new List<(string Source, string Destination)>();
        var errors = new List<string>();
        var skipped = 0;
        foreach (var path in paths.Distinct(PathSemantics.Comparer))
        {
            try
            {
                var source = Path.GetFullPath(path);
                var baseRoot = sourceRoots.Where(root => IsSameOrWithin(source, root)).OrderByDescending(root => root.Length).FirstOrDefault();
                if (baseRoot is null || !File.Exists(source) || IsLink(source) || HasSymlinkInPath(source, baseRoot))
                { skipped++; continue; }
                var created = File.GetCreationTime(source);
                var destinationFolder = Path.GetFullPath(Path.Combine(Scrinium.Core.RuleRunner.ArchiveRoot(archiveRoot, subfolder),
                    created.Year.ToString("0000", System.Globalization.CultureInfo.InvariantCulture),
                    created.Month.ToString("00", System.Globalization.CultureInfo.InvariantCulture)));
                var destinationBase = roots.FirstOrDefault(root => IsSameOrWithin(destinationFolder, root));
                if (destinationBase is null || HasSymlinkInPath(destinationFolder, destinationBase))
                    throw new InvalidOperationException("El destino sale de la base o atraviesa un enlace simbólico.");
                if (PathSemantics.PathsEqual(Path.GetDirectoryName(source) ?? "", destinationFolder))
                { skipped++; continue; }
                Directory.CreateDirectory(destinationFolder);
                if (HasSymlinkInPath(destinationFolder, destinationBase))
                    throw new InvalidOperationException("El destino contiene un enlace simbólico.");
                var destination = UniquePath(Path.Combine(destinationFolder, Path.GetFileName(source)));
                if (canCopySource is null)
                    ManagedFileTransferService.MoveToPath(source, destination, forceCopyFallback);
                else
                    ManagedFileTransferService.MoveToPathWithReadPolicy(source, destination, canCopySource, forceCopyFallback);
                moves.Add((source, destination));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            { errors.Add(Path.GetFileName(path) + ": " + ex.Message); }
        }
        return new Outcome(moves, skipped, errors);
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var folder = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 2; i < 10000; i++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new IOException("No se pudo encontrar un nombre de archivo disponible.");
    }

    private static bool IsSameOrWithin(string path, string root)
    {
        return PathSemantics.IsWithinRoot(path, root);
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static bool HasSymlinkInPath(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(path);
        if (!IsSameOrWithin(fullPath, fullRoot)) return true;
        var current = fullRoot;
        if (Directory.Exists(current) && IsLink(current)) return true;
        var relative = Path.GetRelativePath(fullRoot, fullPath);
        if (relative == ".") return false;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) && IsLink(current)) return true;
        }
        return false;
    }
}
