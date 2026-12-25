namespace Anaquel.Mac;

/// <summary>Applies a spelling-only rename on case-insensitive volumes without replacing the source entry.</summary>
internal static class MacCaseOnlyRename
{
    public static void Move(string source, string destination, bool isDirectory)
    {
        var sourceParent = Path.GetDirectoryName(source);
        if (!string.Equals(sourceParent, Path.GetDirectoryName(destination), StringComparison.Ordinal) ||
            string.Equals(Path.GetFileName(source), Path.GetFileName(destination), StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(source), Path.GetFileName(destination), StringComparison.OrdinalIgnoreCase) ||
            !PathSemantics.PathsEqual(source, destination))
            throw new ArgumentException("Las rutas no representan un cambio de mayúsculas/minúsculas en el mismo elemento.");

        var temporary = CreateTemporaryPath(sourceParent!);
        MoveEntry(source, temporary, isDirectory);
        try
        {
            MoveEntry(temporary, destination, isDirectory);
        }
        catch (Exception renameError)
        {
            try
            {
                MoveEntry(temporary, source, isDirectory);
            }
            catch (Exception rollbackError)
            {
                throw new IOException(
                    $"No se pudo completar el cambio de nombre ni restaurar el elemento; permanece en «{temporary}».",
                    new AggregateException(renameError, rollbackError));
            }
            throw;
        }
    }

    private static string CreateTemporaryPath(string parent)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var candidate = Path.Combine(parent, ".anaquel-case-rename-" + Guid.NewGuid().ToString("N"));
            if (!File.Exists(candidate) && !Directory.Exists(candidate) && new FileInfo(candidate).LinkTarget is null)
                return candidate;
        }
        throw new IOException("No se pudo reservar un nombre temporal para el cambio de mayúsculas/minúsculas.");
    }

    private static void MoveEntry(string source, string destination, bool isDirectory)
    {
        if (isDirectory) Directory.Move(source, destination);
        else File.Move(source, destination);
    }
}
