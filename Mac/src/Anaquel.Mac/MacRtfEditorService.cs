using System.Diagnostics;
using System.Security.Cryptography;

namespace Anaquel.Mac;

/// <summary>Opens Inbox RTF files in TextEdit so rich formatting survives editing.</summary>
internal static class MacRtfEditorService
{
    private const string TextEdit = "/System/Applications/TextEdit.app";

    public static ProcessStartInfo BuildStartInfo(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(fullPath), ".rtf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El editor nativo solo admite documentos RTF.");

        var start = new ProcessStartInfo("/usr/bin/open")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-W");
        start.ArgumentList.Add("-a");
        start.ArgumentList.Add(TextEdit);
        start.ArgumentList.Add(fullPath);
        return start;
    }

    public static Process Start(string path)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La edición RTF nativa requiere macOS.");
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("El documento RTF ya no existe.", fullPath);
        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("No se editan enlaces simbólicos desde el Inbox.");
        return Process.Start(BuildStartInfo(fullPath)) ?? throw new IOException("No se pudo abrir TextEdit.");
    }

    /// <summary>Reports saved edits while TextEdit remains open, and checks once more when it exits.</summary>
    public static async Task WatchEditsAsync(Process editor, string path, Func<Task> onChanged,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(onChanged);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("El RTF no tiene carpeta contenedora.");
        var name = Path.GetFileName(fullPath);
        var observed = Fingerprint(fullPath);
        using var signal = new SemaphoreSlim(0, 1);
        void Notify(object? _, FileSystemEventArgs args)
        {
            if (!string.Equals(Path.GetFullPath(args.FullPath), fullPath, StringComparison.Ordinal)) return;
            try { signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
        }
        using var watcher = new FileSystemWatcher(directory, name)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
        };
        watcher.Changed += Notify;
        watcher.Created += Notify;
        watcher.Deleted += Notify;
        watcher.Renamed += (sender, args) => Notify(sender, args);
        watcher.EnableRaisingEvents = true;
        var exited = editor.WaitForExitAsync(cancellationToken);

        while (!editor.HasExited)
        {
            var pendingChange = signal.WaitAsync(cancellationToken);
            if (await Task.WhenAny(pendingChange, exited) == exited) break;
            await pendingChange;
            var current = await WaitForStableFingerprintAsync(fullPath, cancellationToken);
            if (CryptographicOperations.FixedTimeEquals(observed, current)) continue;
            observed = current;
            await onChanged();
        }

        // TextEdit can save immediately before its process exits; catch that last write as well.
        var final = await WaitForStableFingerprintAsync(fullPath, cancellationToken);
        if (!CryptographicOperations.FixedTimeEquals(observed, final)) await onChanged();
    }

    private static async Task<byte[]> WaitForStableFingerprintAsync(string path, CancellationToken cancellationToken)
    {
        byte[]? previous = null;
        var stableReads = 0;
        while (stableReads < 3)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(250, cancellationToken);
            byte[] current;
            try { current = Fingerprint(path); }
            catch (IOException) { stableReads = 0; continue; }
            catch (UnauthorizedAccessException) { stableReads = 0; continue; }
            if (previous is not null && CryptographicOperations.FixedTimeEquals(previous, current)) stableReads++;
            else stableReads = 0;
            previous = current;
        }
        return previous!;
    }

    private static byte[] Fingerprint(string path)
    {
        if (!File.Exists(path)) return Array.Empty<byte>();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return SHA256.HashData("ScriniumMac:RtfSymlink"u8);
        return SHA256.HashData(File.ReadAllBytes(path));
    }
}
