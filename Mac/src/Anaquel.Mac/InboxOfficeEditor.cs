using System.Diagnostics;
using System.Security.Cryptography;

namespace Anaquel.Mac;

internal static class InboxOfficeEditor
{
    private static readonly HashSet<string> EditableExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".odt", ".xls", ".xlt", ".xlsx", ".ppt", ".pps", ".pot", ".pptx" };

    public static string? ValidatePath(string? path, string inboxDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return "Selecciona un documento Office del Inbox.";
        string fullPath;
        string fullInbox;
        try
        {
            fullPath = Path.GetFullPath(path);
            fullInbox = Path.GetFullPath(inboxDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "La ruta del documento no es válida.";
        }
        var inboxRoot = Path.TrimEndingDirectorySeparator(fullInbox);
        if (PathSemantics.PathsEqual(fullPath, inboxRoot) || !PathSemantics.IsWithinRoot(fullPath, inboxRoot))
            return "Solo se pueden editar copias del Inbox local; las bases indexadas son de solo lectura.";
        if (!EditableExtensions.Contains(Path.GetExtension(fullPath))) return "La edición externa admite documentos Word, hojas de cálculo y presentaciones del Inbox.";
        if (!File.Exists(fullPath)) return "El documento ya no existe.";

        try
        {
            if (new DirectoryInfo(fullInbox).LinkTarget is not null) return "El Inbox no puede ser un enlace simbólico.";
            var current = Path.TrimEndingDirectorySeparator(fullInbox);
            var relativeDirectory = RelativePathWithinRoot(fullInbox, Path.GetDirectoryName(fullPath)!);
            foreach (var part in relativeDirectory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if (new DirectoryInfo(current).LinkTarget is not null) return "No se editan documentos del Inbox que atraviesen enlaces simbólicos.";
            }
            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0) return "No se editan enlaces simbólicos desde el Inbox.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "No se pudo comprobar la ruta del documento: " + ex.Message;
        }
        return null;
    }

    public static async Task<byte[]> FingerprintAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 128 * 1024, options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false);
    }

    public static async Task OpenAndWaitAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La edición externa de Office requiere macOS.");
        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, RedirectStandardError = true };
        start.ArgumentList.Add("-W");
        start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo abrir el documento con su aplicación predeterminada.");
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        var error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "La aplicación predeterminada no pudo abrir el documento." : error.Trim());
    }

    private static string RelativePathWithinRoot(string root, string path)
    {
        return PathSemantics.GetRelativePathWithinRoot(root, path);
    }
}
