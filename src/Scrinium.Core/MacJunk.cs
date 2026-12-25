using System.Text;
using Scrinium.Core.Platform;

namespace Scrinium.Core;

/// <summary>A folder to look in: a base or the Inbox.</summary>
public sealed record MacJunkScope(string Name, string Root);

/// <summary>A leftover of macOS found in a base: one file, or one folder taken as a whole.</summary>
public sealed class MacJunkItem
{
    public string ScopeName { get; init; }
    public string Root { get; init; }
    public string FullPath { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public int FileCount { get; init; }
    public long ModifiedTicks { get; init; }

    /// <summary>What it is, for the list.</summary>
    public string Kind { get; init; }

    /// <summary>Starts selected: losing it costs nothing on this system. The rest is listed, but the user has to ask for it.</summary>
    public bool Recommended { get; init; }

    /// <summary>Why it is (or is not) recommended.</summary>
    public string Note { get; init; }

    public string Name => Path.GetFileName(FullPath);
    public string Relative => Path.GetRelativePath(Root, FullPath);
    public string Folder => Path.GetDirectoryName(Relative) ?? "";
    public string SizeText => SizeFormat.Format(Size);
    public override string ToString() => Name;
}

public sealed class MacJunkScanResult
{
    public List<MacJunkItem> Items { get; } = new();

    /// <summary>Folders and bases that could not be read; what they hold is not in the list.</summary>
    public List<string> Problems { get; } = new();

    /// <summary>Files called «._something» that are not AppleDouble: they are somebody's files and are left out of the list.</summary>
    public int ForeignDotUnderscore { get; set; }
}

public sealed class MacJunkTrashResult
{
    public List<MacJunkItem> Removed { get; } = new();
    public List<string> Problems { get; } = new();
    public long FreedBytes => Removed.Sum(i => i.Size);
}

/// <summary>
/// Finds what macOS leaves behind in folders that also live on other systems. Read-only: sending to the trash is each app's, through <see cref="TrashAsync"/>.
/// </summary>
public static class MacJunkFinder
{
    public const string AppleDoublePrefix = "._";

    /// <summary>Shown by the Mac window, where these files belong to the running system.</summary>
    public const string MacWarning =
        "En un Mac, estos ficheros son del propio sistema: .DS_Store y las carpetas de Spotlight vuelven a aparecer solos, así que borrarlos sirve de poco y se pierde cómo tenías colocada cada carpeta. " +
        "Y en discos que no son APFS ni HFS+ (exFAT, unidades de red) un fichero «._» puede ser el único sitio donde están las etiquetas y otros datos del fichero al que acompaña. " +
        "Por eso aquí solo salen marcados los «._» que ya no acompañan a nada y los restos de un ZIP.";

    /// <summary>Shown by every window: a synced base takes the deletion to its other computers.</summary>
    public const string SyncWarning = "Si la base está sincronizada, el borrado llega también a los demás equipos.";

    const string SystemNote = "Lo crea macOS; fuera de un Mac no sirve para nada.";
    const string SystemMacNote = "Es del sistema y volverá a aparecer.";
    const string NetatalkNote = "En un servidor de ficheros para Mac (Netatalk) guarda datos reales de los ficheros: mira antes de quitarlo.";
    const int HeaderBytes = 64 * 1024;

    sealed record Rule(string Kind, bool Safe, bool SafeOnMac, string Note, string MacNote = null);

    // Case is ignored because these names come from case-insensitive volumes, and the names are too specific to catch anything else.
    static readonly Dictionary<string, Rule> FileRules = new(StringComparer.OrdinalIgnoreCase)
    {
        [".DS_Store"] = new("Ajustes de carpeta de Finder", true, false, SystemNote, "Finder lo vuelve a crear, y al borrarlo se pierde cómo tenías colocada esta carpeta."),
        [".LSOverride"] = new("Preferencias de Finder", true, false, SystemNote, SystemMacNote),
        [".apdisk"] = new("Datos de disco de AirPort", true, false, SystemNote, SystemMacNote),
    };

    static readonly Dictionary<string, Rule> FolderRules = new(StringComparer.OrdinalIgnoreCase)
    {
        [".Spotlight-V100"] = new("Índice de Spotlight", true, false, SystemNote, "Es del sistema: reaparece, y el Mac tendrá que volver a indexar este disco."),
        [".fseventsd"] = new("Registro de cambios de macOS", true, false, SystemNote, SystemMacNote),
        [".TemporaryItems"] = new("Temporales de macOS", true, false, SystemNote, "Puede estar en uso por una aplicación abierta."),
        [".Trashes"] = new("Papelera de un Mac", false, false, "Puede contener ficheros que alguien tiró a la Papelera en un Mac y aún podría querer recuperar."),
        [".AppleDouble"] = new("Metadatos de Netatalk", false, false, NetatalkNote),
        [".AppleDB"] = new("Base de datos de Netatalk", false, false, NetatalkNote),
        [".AppleDesktop"] = new("Base de datos de Netatalk", false, false, NetatalkNote),
    };

    // Not ours to walk through: other tools' private data, where a missing file can be a broken repository or a confused sync client
    internal static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".SynologyWorkingDirectory", "@eaDir", "#recycle", "#snapshot", "$RECYCLE.BIN", "System Volume Information", ".dropbox.cache",
    };

    // On a Mac these are one document: changing their contents breaks a code signature or a DEVONthink or Photos library
    internal static readonly HashSet<string> PackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".app", ".framework", ".bundle", ".plugin", ".kext", ".dtBase2", ".dtBase", ".dtSparse", ".photoslibrary", ".imovielibrary", ".fcpbundle", ".sparsebundle",
    };

    /// <param name="forMac">Null means the system this runs on.</param>
    /// <param name="canRead">Whether a file may be opened (false for a cloud file that must not be downloaded). Null: only the attributes of the file decide.</param>
    /// <param name="progress">Receives the number of folders read so far.</param>
    public static MacJunkScanResult Scan(IEnumerable<MacJunkScope> scopes, bool? forMac = null, Func<string, bool> canRead = null, IProgress<int> progress = null, CancellationToken ct = default)
    {
        var mac = forMac ?? OperatingSystem.IsMacOS();
        var result = new MacJunkScanResult();
        var seen = new HashSet<string>(PathSemantics.Comparer); // a base inside another one must not list its files twice
        var folders = 0;
        foreach (var scope in scopes)
        {
            if (!Directory.Exists(scope.Root)) { result.Problems.Add(scope.Name + ": la carpeta no está disponible"); continue; }
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(scope.Root));
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var folder = pending.Pop();
                List<FileSystemInfo> entries;
                try { entries = folder.EnumerateFileSystemInfos("*", ListOptions).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    result.Problems.Add(folder.FullName + ": " + ex.Message);
                    continue;
                }
                if (++folders % 200 == 0) progress?.Report(folders);

                foreach (var entry in entries)
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue; // a link's target is somewhere else, maybe outside the base
                    var item = Classify(entry, scope, mac, canRead, out var foreign, ct);
                    if (foreign) result.ForeignDotUnderscore++;
                    if (item != null)
                    {
                        if (seen.Add(item.FullPath)) result.Items.Add(item);
                    }
                    else if (entry is DirectoryInfo sub && ShouldWalk(sub.Name)) pending.Push(sub);
                }
            }
        }
        progress?.Report(folders);
        return result;
    }

    /// <summary>What a single path is, or null if it is not junk, is outside the root or is reached through a link or another tool's folder. For callers that receive a path from outside.</summary>
    public static MacJunkItem Inspect(MacJunkScope scope, string path, bool? forMac = null, Func<string, bool> canRead = null)
    {
        var full = Path.GetFullPath(path);
        if (!PathSemantics.IsWithinRoot(full, scope.Root) || PathSemantics.PathsEqual(full, Path.GetFullPath(scope.Root))) return null;

        FileSystemInfo entry = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        for (var parent = Path.GetDirectoryName(full); parent != null && !PathSemantics.PathsEqual(parent, Path.GetFullPath(scope.Root)); parent = Path.GetDirectoryName(parent))
        {
            var info = new DirectoryInfo(parent);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || !ShouldWalk(info.Name) || FolderRules.ContainsKey(info.Name) || IsZipLeftover(info.Name)) return null;
        }
        return Classify(entry, scope, forMac ?? OperatingSystem.IsMacOS(), canRead, out _, default);
    }

    /// <summary>
    /// Sends the items to the trash one by one, leaving a line in the log for each. An item that changed since it was listed is not touched.
    /// <paramref name="trashOne"/> throws if it fails; it returns false if the item is gone for good because that place has no trash.
    /// </summary>
    public static async Task<MacJunkTrashResult> TrashAsync(IEnumerable<MacJunkItem> items, Func<MacJunkItem, Task<bool>> trashOne, CancellationToken ct = default)
    {
        var result = new MacJunkTrashResult();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!Exists(item)) { result.Removed.Add(item); continue; } // already gone, maybe inside something trashed a moment ago
                if (!IsUnchanged(item)) { result.Problems.Add(item.Name + ": ha cambiado desde que se buscó"); continue; }
                var recycled = await trashOne(item);
                PlatformServices.Log.Info("Basura de macOS: " + (recycled ? "a la Papelera " : "borrado, aquí no hay Papelera: ") + item.FullPath + " (" + item.SizeText + ")");
                result.Removed.Add(item);
            }
            catch (Exception ex)
            {
                result.Problems.Add(item.Name + ": " + ex.Message);
                PlatformServices.Log.Warn("Basura de macOS: no se pudo enviar a la Papelera " + item.FullPath, ex);
            }
        }
        return result;
    }

    // Hidden and system files must be seen: that is how these are often marked. Errors are wanted too, to tell the user that a folder was not read
    static readonly EnumerationOptions ListOptions = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false };

    static bool ShouldWalk(string name) => !SkippedFolders.Contains(name) && !PackageExtensions.Contains(Path.GetExtension(name));

    static bool IsZipLeftover(string name) => string.Equals(name, "__MACOSX", StringComparison.OrdinalIgnoreCase);

    static MacJunkItem Classify(FileSystemInfo entry, MacJunkScope scope, bool mac, Func<string, bool> canRead, out bool foreign, CancellationToken ct)
    {
        foreign = false;
        if (entry is DirectoryInfo folder) return ClassifyFolder(folder, scope, mac, ct);
        var file = (FileInfo)entry;
        if (FileRules.TryGetValue(file.Name, out var rule))
            return NewFile(file, scope, rule.Kind, mac ? rule.SafeOnMac : rule.Safe, mac ? rule.MacNote ?? rule.Note : rule.Note);
        if (!file.Name.StartsWith(AppleDoublePrefix, StringComparison.Ordinal) || file.Name.Length == AppleDoublePrefix.Length) return null;

        var header = ReadAppleDouble(file, canRead);
        if (header == AppleDoubleHeader.NotAppleDouble) { foreign = true; return null; }

        const string kind = "Metadatos AppleDouble";
        if (header == AppleDoubleHeader.Unread) return NewFile(file, scope, kind, false, "No se ha podido comprobar qué contiene (puede estar solo en la nube).");
        if (header == AppleDoubleHeader.HasResourceFork) return NewFile(file, scope, kind, false, "Guarda una bifurcación de recursos: en ficheros antiguos de Mac puede ser parte del contenido.");
        if (header == AppleDoubleHeader.HasUserData) return NewFile(file, scope, kind, false, "Guarda etiquetas o comentarios de Finder que se perderían.");

        var companion = file.Name.Substring(AppleDoublePrefix.Length);
        var companionPath = Path.Combine(file.DirectoryName ?? "", companion);
        if (!File.Exists(companionPath) && !Directory.Exists(companionPath)) return NewFile(file, scope, kind, true, "Ya no acompaña a ningún fichero.");
        return mac
            ? NewFile(file, scope, kind, false, "En discos que no son APFS ni HFS+ puede ser el sitio donde el Mac guarda los datos de «" + companion + "».")
            : NewFile(file, scope, kind, true, "Datos de «" + companion + "» que solo entiende macOS.");
    }

    static MacJunkItem ClassifyFolder(DirectoryInfo folder, MacJunkScope scope, bool mac, CancellationToken ct)
    {
        var leftover = IsZipLeftover(folder.Name);
        if (!leftover && !FolderRules.ContainsKey(folder.Name)) return null;

        var (count, size, onlyMetadata) = Measure(folder, ct);
        if (leftover)
            return NewFolder(folder, scope, "Restos de un ZIP de Mac", onlyMetadata, count, size,
                onlyMetadata ? "Solo tiene metadatos que dejó un ZIP hecho en un Mac." : "Además de metadatos tiene otros ficheros: mira antes de quitarla.");
        var rule = FolderRules[folder.Name];
        return NewFolder(folder, scope, rule.Kind, mac ? rule.SafeOnMac : rule.Safe, count, size, mac ? rule.MacNote ?? rule.Note : rule.Note);
    }

    static MacJunkItem NewFile(FileInfo file, MacJunkScope scope, string kind, bool recommended, string note) => new()
    {
        ScopeName = scope.Name, Root = scope.Root, FullPath = file.FullName, Size = file.Length, FileCount = 1,
        ModifiedTicks = file.LastWriteTimeUtc.Ticks, Kind = kind, Recommended = recommended, Note = note,
    };

    static MacJunkItem NewFolder(DirectoryInfo folder, MacJunkScope scope, string kind, bool recommended, int count, long size, string note) => new()
    {
        ScopeName = scope.Name, Root = scope.Root, FullPath = folder.FullName, IsFolder = true, Size = size, FileCount = count,
        ModifiedTicks = folder.LastWriteTimeUtc.Ticks, Kind = kind, Recommended = recommended, Note = note,
    };

    static bool Exists(MacJunkItem item) => item.IsFolder ? Directory.Exists(item.FullPath) : File.Exists(item.FullPath);

    static bool IsUnchanged(MacJunkItem item)
    {
        if (item.IsFolder)
        {
            var folder = new DirectoryInfo(item.FullPath);
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var (count, size, _) = Measure(folder, default);
            return count == item.FileCount && size == item.Size;
        }
        var file = new FileInfo(item.FullPath);
        return (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == item.Size && file.LastWriteTimeUtc.Ticks == item.ModifiedTicks;
    }

    static (int Count, long Size, bool OnlyMetadata) Measure(DirectoryInfo root, CancellationToken ct)
    {
        int count = 0; long size = 0; var onlyMetadata = true;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            List<FileSystemInfo> entries;
            var folder = pending.Pop();
            try { entries = folder.EnumerateFileSystemInfos("*", ListOptions).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                onlyMetadata = false; // what could not be read cannot be vouched for
                continue;
            }
            foreach (var entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { onlyMetadata = false; continue; }
                if (entry is DirectoryInfo sub) { pending.Push(sub); continue; }
                count++;
                size += ((FileInfo)entry).Length;
                if (!entry.Name.StartsWith(AppleDoublePrefix, StringComparison.Ordinal) && !FileRules.ContainsKey(entry.Name)) onlyMetadata = false;
            }
        }
        return (count, size, onlyMetadata);
    }

    enum AppleDoubleHeader { NotAppleDouble, Plain, HasResourceFork, HasUserData, Unread }

    // Finder tags and comments travel as extended attributes, whose names are in clear in the header
    static readonly byte[][] UserDataMarkers = { Encoding.ASCII.GetBytes("kMDItemUserTags"), Encoding.ASCII.GetBytes("kMDItemFinderComment") };

    /// <summary>The name alone does not make a file AppleDouble: the magic number does. It also tells whether the file holds anything that would be missed.</summary>
    static AppleDoubleHeader ReadAppleDouble(FileInfo file, Func<string, bool> canRead)
    {
        if (file.Length == 0) return AppleDoubleHeader.Plain;

        // RECALL_ON_OPEN and RECALL_ON_DATA_ACCESS: opening a cloud placeholder would download it
        const FileAttributes recall = (FileAttributes)0x40000 | (FileAttributes)0x400000 | FileAttributes.Offline;
        if ((file.Attributes & recall) != 0 || canRead?.Invoke(file.FullName) == false) return AppleDoubleHeader.Unread;

        byte[] buffer;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            buffer = new byte[Math.Min(file.Length, HeaderBytes)];
            buffer = buffer.AsSpan(0, stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return AppleDoubleHeader.Unread; }
        return ParseAppleDouble(buffer);
    }

    static AppleDoubleHeader ParseAppleDouble(byte[] data)
    {
        // Magic 0x00051607 and the fixed part of the header: version (4), filler (16), number of entries (2). AppleSingle (0x00051600) holds the file itself, so it is not metadata
        if (data.Length < 26 || data[0] != 0x00 || data[1] != 0x05 || data[2] != 0x16 || data[3] != 0x07) return AppleDoubleHeader.NotAppleDouble;

        var entries = (data[24] << 8) | data[25];
        for (var i = 0; i < entries && 26 + (i + 1) * 12 <= data.Length; i++)
        {
            var at = 26 + i * 12;
            var id = ReadUInt32(data, at);
            var length = ReadUInt32(data, at + 8);
            if (length == 0) continue;
            if (id == 2) return AppleDoubleHeader.HasResourceFork;
            if (id == 4) return AppleDoubleHeader.HasUserData; // the Finder comment
        }
        return UserDataMarkers.Any(marker => data.AsSpan().IndexOf(marker) >= 0) ? AppleDoubleHeader.HasUserData : AppleDoubleHeader.Plain;
    }

    static uint ReadUInt32(byte[] data, int at) => (uint)((data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3]);
}
