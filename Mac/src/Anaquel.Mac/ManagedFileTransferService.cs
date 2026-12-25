using System.Security.Cryptography;

namespace Anaquel.Mac;

internal static class ManagedFileTransferService
{
    /// <summary>See <see cref="SafePaths.IsSafeSource"/>.</summary>
    public static bool IsSafeSourcePath(string path) => SafePaths.IsSafeSource(path);

    public static string MoveToPath(string source, string targetPath, bool forceCopyFallback = false)
        => MoveToPathCore(source, targetPath, forceCopyFallback, canCopySource: null);

    public static string MoveToPathWithReadPolicy(string source, string targetPath, Func<string, bool> canCopySource,
        bool forceCopyFallback = false)
    {
        ArgumentNullException.ThrowIfNull(canCopySource);
        return MoveToPathCore(source, targetPath, forceCopyFallback, canCopySource);
    }

    private static string MoveToPathCore(string source, string targetPath, bool forceCopyFallback, Func<string, bool>? canCopySource)
    {
        var fullSource = Path.GetFullPath(source);
        var fullTarget = Path.GetFullPath(targetPath);
        var targetFolder = Path.GetDirectoryName(fullTarget);
        if ((!File.Exists(fullSource) && !Directory.Exists(fullSource)) || string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            throw new FileNotFoundException("El origen o la carpeta de destino ya no está disponible.", fullSource);
        if (ContainsSymlink(fullSource) || ContainsSymlink(targetFolder, includeDescendants: false))
            throw new IOException("No se mueven elementos que atraviesen o contengan enlaces simbólicos.");
        if (IsWithin(targetFolder, fullSource)) throw new IOException("No se puede mover una carpeta dentro de sí misma.");
        if (PathsEqual(fullSource, fullTarget)) return fullSource;
        if (File.Exists(fullTarget) || Directory.Exists(fullTarget))
            throw new IOException("Ya existe un elemento en la ruta de destino; no se sobrescribirá.");

        var isDirectory = Directory.Exists(fullSource);
        if (!forceCopyFallback)
        {
            try
            {
                if (isDirectory) Directory.Move(fullSource, fullTarget);
                else File.Move(fullSource, fullTarget);
                return fullTarget;
            }
            catch (IOException) when (!File.Exists(fullTarget) && !Directory.Exists(fullTarget))
            {
                // Cross-volume rename (EXDEV): copy beside the destination, publish atomically, then remove the source.
            }
        }
        return CopyThenRemoveSource(fullSource, fullTarget, targetFolder, isDirectory, canCopySource);
    }

    private static void EnsureCopyFallbackAllowed(Func<string, bool>? canCopySource, string sourcePath)
    {
        if (canCopySource is not null && !canCopySource(sourcePath))
            throw new UnauthorizedAccessException("El movimiento entre volúmenes requiere leer el archivo; la base no autoriza su copia.");
    }

    public static string MoveToFolder(string source, string targetFolder, bool forceCopyFallback = false)
        => MoveToFolderCore(source, targetFolder, forceCopyFallback, canCopySource: null);

    public static string MoveToFolderWithReadPolicy(string source, string targetFolder, Func<string, bool> canCopySource,
        bool forceCopyFallback = false)
    {
        ArgumentNullException.ThrowIfNull(canCopySource);
        return MoveToFolderCore(source, targetFolder, forceCopyFallback, canCopySource);
    }

    private static string MoveToFolderCore(string source, string targetFolder, bool forceCopyFallback, Func<string, bool>? canCopySource)
    {
        var fullSource = Path.GetFullPath(source);
        var fullTarget = Path.GetFullPath(targetFolder);
        if ((!File.Exists(fullSource) && !Directory.Exists(fullSource)) || !Directory.Exists(fullTarget))
            throw new FileNotFoundException("El origen o el destino ya no está disponible.", fullSource);
        if (ContainsSymlink(fullSource) || ContainsSymlink(fullTarget, includeDescendants: false))
            throw new IOException("No se mueven elementos que atraviesen o contengan enlaces simbólicos.");
        if (IsWithin(fullTarget, fullSource)) throw new IOException("No se puede mover una carpeta dentro de sí misma.");
        if (PathsEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullSource))!, fullTarget))
            return fullSource;

        var isDirectory = Directory.Exists(fullSource);
        for (var suffix = 1; ; suffix++)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullSource));
            var candidateName = suffix == 1
                ? name
                : isDirectory
                    ? name + $" ({suffix})"
                    : Path.GetFileNameWithoutExtension(name) + $" ({suffix})" + Path.GetExtension(name);
            var destination = Path.Combine(fullTarget, candidateName);
            if (File.Exists(destination) || Directory.Exists(destination)) continue;

            if (!forceCopyFallback)
            {
                try
                {
                    if (isDirectory) Directory.Move(fullSource, destination);
                    else File.Move(fullSource, destination);
                    return destination;
                }
                catch (IOException) when (!File.Exists(destination) && !Directory.Exists(destination))
                {
                    // Cross-volume rename (EXDEV): copy beside the destination, publish atomically, then remove the source.
                }
            }
            return CopyThenRemoveSource(fullSource, destination, fullTarget, isDirectory, canCopySource);
        }
    }

    private static string CopyThenRemoveSource(string source, string destination, string targetFolder, bool isDirectory,
        Func<string, bool>? canCopySource)
    {
        var staging = Path.Combine(targetFolder, ".anaquel-move-" + Guid.NewGuid().ToString("N") + (isDirectory ? "" : ".tmp"));
        try
        {
            if (isDirectory)
            {
                CopyDirectoryVerified(source, staging, canCopySource);
                Directory.Move(staging, destination);
            }
            else
            {
                CopyFileVerified(source, staging, canCopySource);
                File.Move(staging, destination);
            }

            try
            {
                if (isDirectory) Directory.Delete(source, recursive: true);
                else File.Delete(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("La copia completa quedó en el destino, pero no se pudo eliminar completamente el origen; puede quedar allí contenido parcial.", ex);
            }
            return destination;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (IOException) { }
        }
    }

    private static void CopyDirectoryVerified(string source, string destination, Func<string, bool>? canCopySource)
    {
        Directory.CreateDirectory(destination);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("La carpeta contiene un enlace simbólico y no se movió.");
                var target = Path.Combine(destination, Path.GetFileName(entry));
                if ((attributes & FileAttributes.Directory) != 0) CopyDirectoryVerified(entry, target, canCopySource);
                else CopyFileVerified(entry, target, canCopySource);
            }
            Directory.SetLastWriteTimeUtc(destination, Directory.GetLastWriteTimeUtc(source));
        }
        catch
        {
            try { Directory.Delete(destination, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    internal static void CopyFileVerified(string source, string destination, Func<string, bool>? canCopySource)
    {
        EnsureCopyFallbackAllowed(canCopySource, source);
        var before = new FileInfo(source);
        var sourceLength = before.Length;
        var sourceWriteTime = before.LastWriteTimeUtc;
        File.Copy(source, destination, overwrite: false);
        var sourceAfter = new FileInfo(source);
        var destinationInfo = new FileInfo(destination);
        if (sourceAfter.Length != sourceLength || sourceAfter.LastWriteTimeUtc != sourceWriteTime ||
            destinationInfo.Length != sourceLength || !HashesEqual(source, destination))
        {
            File.Delete(destination);
            throw new IOException("El archivo cambió durante la copia o la copia no superó la verificación.");
        }
        File.SetLastWriteTimeUtc(destination, sourceWriteTime);
    }

    private static bool HashesEqual(string left, string right)
    {
        using var first = File.OpenRead(left);
        using var second = File.OpenRead(right);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(first), SHA256.HashData(second));
    }

    private static bool ContainsSymlink(string path, bool includeDescendants = true) => SafePaths.ContainsSymlink(path, includeDescendants);

    private static bool IsWithin(string path, string root)
        => PathSemantics.IsWithinRoot(path, root);

    private static bool PathsEqual(string left, string right) =>
        PathSemantics.PathsEqual(left, right);
}
