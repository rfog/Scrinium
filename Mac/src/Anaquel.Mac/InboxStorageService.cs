using System.Security;

namespace Anaquel.Mac;

internal sealed record InboxRelocationResult(int Moved, IReadOnlyList<string> Errors);

/// <summary>Validates a custom Inbox location and moves its immediate entries without overwriting.</summary>
internal static class InboxStorageService
{
    public static int CountContents(string folder)
    {
        var count = 0;
        foreach (var _ in Directory.EnumerateFileSystemEntries(folder)) checked { count++; }
        return count;
    }

    public static string? Validate(string? target, string current, string data, string indexes,
        IEnumerable<string> bases, string? watchFolder, string? sharedFolder)
    {
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathRooted(target)) return "Elige una ruta absoluta para el Inbox.";
        string full;
        try { full = Path.GetFullPath(target); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return "La ruta del Inbox no es válida."; }
        if (target.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar).Contains(".."))
            return "La ruta del Inbox no puede contener «..».";
        if (!Directory.Exists(full)) return "La carpeta elegida para el Inbox no existe.";
        if (PathHasLink(full)) return "La ruta del Inbox no puede atravesar enlaces simbólicos.";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && (SamePath(full, home) || MacWritableFolderPolicy.IsWithin(home, full)))
            return "El Inbox no puede ser la carpeta personal ni una carpeta que la contenga.";
        var defaultInbox = Path.Combine(Path.GetFullPath(data), "Inbox");
        var isDefault = SamePath(full, defaultInbox);
        foreach (var protectedRoot in bases.Concat(new[] { indexes, watchFolder ?? "", sharedFolder ?? "" }))
        {
            if (string.IsNullOrWhiteSpace(protectedRoot)) continue;
            if (Overlaps(full, Path.GetFullPath(protectedRoot))) return "El Inbox no puede coincidir ni solaparse con una base, los índices, la carpeta vigilada o la configuración compartida.";
        }
        if (!isDefault && Overlaps(full, Path.GetFullPath(data)))
            return "El Inbox personalizado debe estar fuera de los datos internos de ScriniumMac.";
        if (!SamePath(full, current) && Overlaps(full, Path.GetFullPath(current)))
            return "El nuevo Inbox no puede estar dentro del actual ni contenerlo.";
        return null;
    }

    public static InboxRelocationResult MoveContents(string source, string destination)
        => MoveContentsCore(source, destination, canCopySource: null, forceCopyFallback: false);

    public static InboxRelocationResult MoveContentsWithReadPolicy(string source, string destination,
        Func<string, bool> canCopySource, bool forceCopyFallback = false)
    {
        ArgumentNullException.ThrowIfNull(canCopySource);
        return MoveContentsCore(source, destination, canCopySource, forceCopyFallback);
    }

    private static InboxRelocationResult MoveContentsCore(string source, string destination,
        Func<string, bool>? canCopySource, bool forceCopyFallback)
    {
        source = Path.GetFullPath(source); destination = Path.GetFullPath(destination);
        if (Overlaps(source, destination)) throw new IOException("Las carpetas de origen y destino del Inbox se solapan.");
        Directory.CreateDirectory(destination);
        var moved = 0; var errors = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var name = Path.GetFileName(entry);
            try
            {
                if (IsLink(entry) || (Directory.Exists(entry) && ContainsLink(entry)))
                    throw new IOException("contiene un enlace simbólico y se dejó en su ubicación original");
                MoveUnique(entry, destination, canCopySource, forceCopyFallback);
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            { errors.Add(name + ": " + ex.Message); }
        }
        return new InboxRelocationResult(moved, errors);
    }

    private static void MoveUnique(string source, string destination, Func<string, bool>? canCopySource, bool forceCopyFallback)
    {
        var directory = Directory.Exists(source);
        var name = Path.GetFileName(source);
        for (var suffix = 1; ; suffix++)
        {
            var ext = directory ? "" : Path.GetExtension(name);
            var stem = directory ? name : Path.GetFileNameWithoutExtension(name);
            var candidateName = suffix == 1 ? name : stem + " (" + suffix + ")" + ext;
            var target = Path.Combine(destination, candidateName);
            if (File.Exists(target) || Directory.Exists(target)) continue;
            if (canCopySource is null)
                ManagedFileTransferService.MoveToPath(source, target, forceCopyFallback);
            else
                ManagedFileTransferService.MoveToPathWithReadPolicy(source, target, canCopySource, forceCopyFallback);
            return;
        }
    }

    private static bool ContainsLink(string path)
    {
        var pending = new Stack<string>(); pending.Push(path);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if (IsLink(entry)) return true;
                if (Directory.Exists(entry)) pending.Push(entry);
            }
        }
        return false;
    }

    private static bool PathHasLink(string path)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(path)); current is not null; current = current.Parent)
        {
            try { if (current.LinkTarget is not null) return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool Overlaps(string a, string b) => MacWritableFolderPolicy.Overlaps(a, b);
    private static bool SamePath(string a, string b) => PathSemantics.PathsEqual(a, b);
}
