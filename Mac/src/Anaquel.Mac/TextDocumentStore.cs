using Scrinium.Search;

namespace Anaquel.Mac;

internal static class TextDocumentStore
{
    public static string CreateEmpty(string folder, string requestedName, string extension, string allowedRoot)
    {
        extension = extension.ToLowerInvariant();
        if (extension is not (".txt" or ".md" or ".html" or ".htm"))
            throw new ArgumentException("Solo se admiten documentos .txt, .md, .html y .htm.", nameof(extension));
        var directory = Path.GetFullPath(folder);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));
        if (!IsWithinOrSame(directory, root) || !Directory.Exists(directory))
            throw new InvalidOperationException("La carpeta no pertenece a una base o al Inbox disponibles.");

        var current = directory;
        while (true)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("No se crean documentos a través de enlaces simbólicos.");
            if (PathsEqual(current, root)) break;
            var parent = Directory.GetParent(current)?.FullName;
            if (parent is null || PathsEqual(current, parent))
                throw new InvalidOperationException("No se pudo validar la ruta de la carpeta.");
            current = parent;
        }

        var requestedStem = (requestedName ?? "").Trim();
        if (requestedStem.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            requestedStem = requestedStem[..^extension.Length];
        var stem = FileNames.Sanitize(requestedStem);
        if (stem.Length == 0) throw new ArgumentException("Escribe un nombre de documento válido.", nameof(requestedName));
        for (var suffix = 1; ; suffix++)
        {
            var name = suffix == 1 ? stem : $"{stem} ({suffix})";
            var path = Path.Combine(directory, name + extension);
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
    }

    private static bool IsWithinOrSame(string path, string root) => PathSemantics.IsWithinRoot(path, root);

    private static bool PathsEqual(string first, string second) =>
        PathSemantics.PathsEqual(first, second);
}
