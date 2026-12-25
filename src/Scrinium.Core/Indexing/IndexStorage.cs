using Scrinium.Core.Platform;
using System.Globalization;

namespace Scrinium.Core;

/// <summary>
/// The folder that holds the indexes and how to relocate it. An index is a self-contained folder ("Name-hash": Lucene files plus a sidecar, no absolute
/// paths inside), so moving it needs no re-indexing: it is found again by the same name wherever the store is.
/// </summary>
public static class IndexStorage
{
    static readonly string[] SidecarNames = { "anaquel-index.json", "devonwin-index.json" };

    /// <summary>Index folders directly inside <paramref name="storage"/>.</summary>
    public static IReadOnlyList<string> IndexFolders(string storage)
    {
        if (!Directory.Exists(storage)) return Array.Empty<string>();
        return Directory.EnumerateDirectories(storage).Where(folder => SidecarNames.Any(sidecar => File.Exists(Path.Combine(folder, sidecar)))).ToArray();
    }

    public static long SizeOf(IEnumerable<string> folders)
    {
        long total = 0;
        foreach (var folder in folders)
        {
            try { foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) total = checked(total + file.Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException) { }
        }
        return total;
    }

    public static string FormatSize(long bytes) => SizeFormat.Format(bytes);

    /// <summary>Free space of the drive that holds <paramref name="folder"/> (it need not exist yet), or null if unknown.</summary>
    public static long? FreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    /// <summary>True for folders that a sync client watches: Lucene files change constantly and would be uploaded and conflict.</summary>
    public static bool LooksSynchronized(string? folder)
    {
        var upper = (folder ?? "").Replace('\\', '/').ToUpperInvariant();
        return new[] { "ONEDRIVE", "DROPBOX", "SYNOLOGYDRIVE", "GOOGLE DRIVE", "GOOGLEDRIVE", "ICLOUD", "/BOX/", "NEXTCLOUD" }.Any(upper.Contains);
    }

    /// <summary>Null when the folder can hold the indexes, otherwise why not. <paramref name="forbiddenRoots"/> are folders the indexes must stay out of (bases, Inbox…).</summary>
    public static string? Validate(string folder, string currentFolder, IEnumerable<string> forbiddenRoots)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) return "Elige una ruta completa para los índices.";
        if (folder.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == "..")) return "La ruta de índices no puede contener «..».";
        string full;
        try { full = Path.GetFullPath(folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return "La ruta de índices no es válida."; }
        if (PathSemantics.PathsEqual(full, currentFolder)) return null;
        if (FileOps.IsSameOrInside(full, currentFolder) || FileOps.IsSameOrInside(currentFolder, full))
            return "La carpeta elegida no puede contener la carpeta actual de índices ni estar dentro de ella.";
        foreach (var configured in forbiddenRoots)
        {
            if (string.IsNullOrWhiteSpace(configured)) continue;
            var root = configured;
            try { root = Path.GetFullPath(configured); } // IsSameOrInside compares text: a root written with mixed separators would never match the normalized folder
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            if (FileOps.IsSameOrInside(full, root) || FileOps.IsSameOrInside(root, full))
                return "Guarda los índices fuera de las bases y del Inbox: se indexarían a sí mismos.";
        }
        try
        {
            Directory.CreateDirectory(full);
            var probe = Path.Combine(full, ".scrinium-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "No se puede escribir en la carpeta elegida: " + ex.Message; }
        return null;
    }

    /// <summary>
    /// Moves every index folder from <paramref name="from"/> to <paramref name="to"/>. Same volume: a rename, instant. Another volume: copy to a staging folder,
    /// commit complete index folders, and only then remove the originals, so a failure never loses an index. An index that already exists at the destination
    /// stops the whole move before anything is touched.
    /// </summary>
    public static Task<int> MoveAsync(string from, string to, IProgress<string>? progress, CancellationToken ct) => Task.Run(() => Move(from, to, progress, ct), ct);

    static int Move(string from, string to, IProgress<string>? progress, CancellationToken ct)
    {
        var sources = IndexFolders(from);
        if (sources.Count == 0) return 0;
        foreach (var source in sources)
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Un índice está enlazado simbólicamente y no se puede mover con seguridad.");
        Directory.CreateDirectory(to);
        var targets = sources.Select(source => Path.Combine(to, Path.GetFileName(source))).ToArray();
        if (targets.Any(Directory.Exists)) throw new IOException("Ya existe un índice con el mismo nombre en la carpeta elegida. No se movió ningún índice.");

        var sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase);
        var committed = new List<(string Source, string Target)>();
        if (sameVolume)
        {
            try
            {
                for (var i = 0; i < sources.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report("Moviendo " + Path.GetFileName(sources[i]) + "…");
                    Directory.Move(sources[i], targets[i]);
                    committed.Add((sources[i], targets[i]));
                }
            }
            catch
            {
                foreach (var done in Enumerable.Reverse(committed)) try { Directory.Move(done.Target, done.Source); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
            MoveThumbnails(from, to, progress);
            return sources.Count;
        }

        var staging = Path.Combine(to, ".scrinium-index-move-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var staged = new List<string>(sources.Count);
        try
        {
            for (var i = 0; i < sources.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report("Copiando " + Path.GetFileName(sources[i]) + "…");
                var stagedFolder = Path.Combine(staging, Path.GetFileName(sources[i]));
                CopyTree(sources[i], stagedFolder, ct);
                staged.Add(stagedFolder);
            }
            for (var i = 0; i < staged.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                Directory.Move(staged[i], targets[i]);
                committed.Add((sources[i], targets[i]));
            }
        }
        catch
        {
            foreach (var done in Enumerable.Reverse(committed))
                try { if (Directory.Exists(done.Target)) Directory.Delete(done.Target, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        foreach (var source in sources)
        {
            progress?.Report("Retirando copia anterior de " + Path.GetFileName(source) + "…");
            try { Directory.Delete(source, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the destination copy is complete; a leftover source is a harmless duplicate
        }
        MoveThumbnails(from, to, progress);
        return sources.Count;
    }

    /// <summary>
    /// The thumbnails (the «Thumbnails» folder beside the indexes) follow them. Best effort: they are only pictures, and whatever does not arrive is made
    /// again on the next update.
    /// </summary>
    static void MoveThumbnails(string from, string to, IProgress<string>? progress)
    {
        var source = Path.Combine(from, "Thumbnails");
        var target = Path.Combine(to, "Thumbnails");
        if (!Directory.Exists(source) || Directory.Exists(target)) return;
        progress?.Report("Moviendo las miniaturas…");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase)) { Directory.Move(source, target); return; }
            CopyTree(source, target, CancellationToken.None);
            Directory.Delete(source, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudieron mover las miniaturas de " + source, ex); }
    }

    static void CopyTree(string source, string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            ct.ThrowIfCancellationRequested();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Un índice contiene un enlace simbólico y no se puede mover con seguridad.");
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        foreach (var folder in Directory.EnumerateDirectories(source))
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException("Un índice contiene un enlace simbólico y no se puede mover con seguridad.");
            CopyTree(folder, Path.Combine(destination, Path.GetFileName(folder)), ct);
        }
    }
}
