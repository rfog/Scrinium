using Scrinium.Search;

namespace Anaquel.Mac;

internal static class ManagedItemService
{
    public static string Rename(string source, string requestedName, IReadOnlyList<string> managedRoots)
    {
        var fullSource = Path.GetFullPath(source);
        if (InboxTrashService.PrepareManagedTrashPaths(new[] { fullSource }, managedRoots).Count != 1)
            throw new FileNotFoundException("El elemento ya no está disponible.", fullSource);
        var name = FileNames.Sanitize(requestedName);
        if (name.Length == 0) throw new ArgumentException("Escribe un nombre válido.", nameof(requestedName));
        var destination = Path.Combine(Path.GetDirectoryName(fullSource)!, name);
        if (string.Equals(fullSource, destination, StringComparison.Ordinal)) return fullSource;
        var sameOnVolume = PathSemantics.PathsEqual(fullSource, destination);
        if (sameOnVolume)
        {
            MacCaseOnlyRename.Move(fullSource, destination, Directory.Exists(fullSource));
            return destination;
        }
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Ya existe un archivo o carpeta con ese nombre en esta carpeta.");

        if (Directory.Exists(fullSource)) Directory.Move(fullSource, destination);
        else File.Move(fullSource, destination);
        return destination;
    }
}
