using System.Security.Cryptography;
using System.Text;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Remote;

namespace Scrinium.Server;

/// <summary>
/// Saving a PDF annotated in the web viewer: the new version goes to a temporary file beside the original, is checked to be a PDF, and replaces the original in one move.
/// The version it replaces is kept in <c>PdfBackups</c> of the data folder (one per document, the last), so a save that goes wrong can be undone by hand.
/// </summary>
sealed partial class ServerBackend : IPdfEditBackend
{
    public bool AllowAnnotate => _web.AllowAnnotations;

    readonly SemaphoreSlim _saving = new SemaphoreSlim(1, 1);

    public async Task ReplacePdfAsync(string fullPath, Stream body, long length)
    {
        var folder = Path.GetDirectoryName(fullPath);
        var temp = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp"); // the watchers ignore ~ files
        long total = 0;
        await _saving.WaitAsync(); // one save at a time: two at once (a second tap on the phone) fought over the same file
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buffer)) > 0) { await file.WriteAsync(buffer.AsMemory(0, read)); total += read; }
            }
            if (total != length) throw new InvalidOperationException("El envío se cortó antes de terminar: no se ha cambiado nada.");
            if (!StartsWithPdfHeader(temp)) throw new InvalidOperationException("Lo recibido no es un PDF: no se ha cambiado nada.");

            var backup = BackupPath(fullPath);
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            File.Copy(fullPath, backup, true);
            // Another program may hold the file for a moment (the sync client of the folder, an indexer, a reader): seen as «Unable to remove the file to be replaced»
            await ReplaceWhenFreeAsync(temp, fullPath, TimeSpan.FromSeconds(15));
            PlatformServices.Log.Info("PDF anotado desde la web: " + Path.GetFileName(fullPath) + " (" + SizeFormat.Format(total) + "); la versión anterior en " + backup);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            PlatformServices.Log.Warn("No se pudo escribir el PDF anotado " + fullPath, ex);
            throw new InvalidOperationException("No se pudo escribir el PDF en el servidor (¿lo tiene abierto otro programa o la carpeta es de solo lectura?): " + ex.Message);
        }
        finally { _saving.Release(); if (File.Exists(temp)) File.Delete(temp); }

        try { await Catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(fullPath, fullPath) }, false).ConfigureAwait(false); }
        catch (Exception ex) { PlatformServices.Log.Warn("Índice tras anotar " + fullPath, ex); }
    }

    internal static async Task ReplaceWhenFreeAsync(string source, string target, TimeSpan patience)
    {
        var until = DateTime.UtcNow + patience;
        for (var delay = 100; ; delay = Math.Min(delay * 2, 1000))
        {
            try { File.Replace(source, target, null, true); return; }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && DateTime.UtcNow < until) { await Task.Delay(delay); }
        }
    }

    string BackupPath(string fullPath)
    {
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())))[..12].ToLowerInvariant();
        return Path.Combine(_context.DataDir, "PdfBackups", key + " - " + Path.GetFileName(fullPath));
    }

    static bool StartsWithPdfHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var head = new byte[1024]; // the header may follow a few bytes of junk
        var n = stream.Read(head, 0, head.Length);
        return Encoding.Latin1.GetString(head, 0, n).Contains("%PDF-", StringComparison.Ordinal);
    }
}
