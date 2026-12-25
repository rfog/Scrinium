namespace Anaquel.Mac;

internal static class InboxCaptureService
{
    public static string PrepareDirectory(string inboxDirectory)
    {
        if (string.IsNullOrWhiteSpace(inboxDirectory)) throw new ArgumentException("Falta la carpeta Inbox.", nameof(inboxDirectory));
        var fullPath = Path.GetFullPath(inboxDirectory);
        Directory.CreateDirectory(fullPath);
        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("No se escriben archivos en un Inbox que sea un enlace simbólico.");
        return fullPath;
    }
}
