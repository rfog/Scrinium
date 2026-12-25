namespace Anaquel.Mac;

internal static class MacWritableFolderPolicy
{
    public static string? Validate(string? candidate, IEnumerable<string> readOnlyRoots)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        if (!Path.IsPathRooted(candidate)) return "La ruta de salida debe ser absoluta.";
        string fullPath;
        try { fullPath = Path.GetFullPath(candidate); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { return "La ruta de salida no es válida."; }

        var rawSegments = candidate.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Any(segment => segment == "..")) return "La ruta de salida no puede contener «..».";

        foreach (var root in readOnlyRoots)
        {
            if (IsWithinRoot(fullPath, root)) return "La carpeta de salida no puede estar dentro de una base indexada, que permanece de solo lectura.";
        }

        if (File.Exists(fullPath)) return "La ruta de salida ya existe y es un archivo.";
        for (var current = new DirectoryInfo(fullPath); current is not null; current = current.Parent)
        {
            try
            {
                if (File.Exists(current.FullName)) return "La ruta de salida atraviesa un archivo y no una carpeta.";
                if (current.LinkTarget is not null) return "La ruta de salida no puede atravesar enlaces simbólicos.";
            }
            catch (IOException) { return "No se pudo comprobar la ruta de salida."; }
            catch (UnauthorizedAccessException) { return "No se pudo comprobar la ruta de salida."; }
        }
        return null;
    }

    /// <summary>
    /// A folder for what the app produces or shares (cache, PDF and summaries of feeds, processed audio, the shared configuration and its CSS). As in
    /// Anaquel for Windows it may be inside a base, so what lands there gets indexed; only the checks of the path itself apply.
    /// </summary>
    public static string? ValidateOutput(string? candidate) => Validate(candidate, Array.Empty<string>());

    public static bool Overlaps(string first, string second) => IsWithinRoot(first, second) || IsWithinRoot(second, first);

    public static bool IsWithin(string path, string root) => IsWithinRoot(path, root);

    private static bool IsWithinRoot(string path, string root)
    {
        return PathSemantics.IsWithinRoot(path, root);
    }
}
