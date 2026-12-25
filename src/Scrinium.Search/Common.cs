using System.Text;

namespace Scrinium.Search;

/// <summary>One searchable root (a "database" in Anaquel: a folder with its own index).</summary>
public sealed class IndexDefinition
{
    public string Name { get; set; } = "";
    public string BaseRoot { get; set; } = "";

    /// <summary>Machine-independent identity of the base ({Alias}/sub, or "{Inbox}"); names the index folder so a copied index is found on another computer. Empty = BaseRoot.</summary>
    public string PortableId { get; set; } = "";
    public List<string> IncludedFolders { get; set; } = new();
    public List<string> Extensions { get; set; } = new();
    public bool Recursive { get; set; } = true;
    public bool SkipCloudPlaceholders { get; set; } = true;

    /// <summary>Conservatively treat every supported file in this custom root as potentially online-only unless the user opts into reading it.</summary>
    public bool TreatAsCloudManaged { get; set; }

    /// <summary>
    /// Online-only files stay represented by name and path without a content hash or stored text. With this on, a new or changed candidate is
    /// read (which may start a provider download) and indexed; off, extraction waits until the provider reports the file as locally available.
    /// </summary>
    public bool DownloadOnlineFiles { get; set; }

    /// <summary>
    /// A full pass first writes every new file by name only (no reading, so search by name works at once) and then fills in the content,
    /// newest and smallest first, saving as it goes: a huge or slow base (a cloud mount) becomes usable early and a pause loses nothing.
    /// </summary>
    public bool NamesFirst { get; set; }

    /// <summary>Hash unchanged local files on incremental passes to detect content changes that preserve size and modification time.</summary>
    public bool VerifyContentHashes { get; set; }
}

public static class FileNames
{
    static readonly HashSet<char> Invalid = new(Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*"));

    public static string Sanitize(string name, int maxLength = 120)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Trim())
        {
            builder.Append(Invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        }

        var result = builder.ToString().Trim(' ', '.');
        if (result.Length > maxLength)
        {
            result = result.Substring(0, maxLength).TrimEnd(' ', '.');
        }

        return result.Length == 0 ? "untitled" : result;
    }
}

internal static class Retry
{
    /// <summary>Runs the action again for a few seconds while another process holds a file or folder (sharing violation, access denied on Windows).</summary>
    public static void OnSharing(Action action, int seconds = 5)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        for (var delay = 25; ; delay = Math.Min(delay * 2, 400))
        {
            try { action(); return; }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && DateTime.UtcNow < until)
            {
                System.Threading.Thread.Sleep(delay);
            }
        }
    }
}

internal static class IndexOpen
{
    /// <summary>
    /// Opens a reader on an index another process may be rebuilding: a rebuild swaps folders, so for a moment the index folder is gone
    /// (or its files are being replaced). Waits a few seconds in that case; null when there is no index.
    /// </summary>
    public static (Lucene.Net.Store.Directory Directory, Lucene.Net.Index.DirectoryReader Reader)? TryOpen(string indexDirectory, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        for (var delay = 20; ; delay = Math.Min(delay * 2, 300))
        {
            Lucene.Net.Store.Directory directory = null;
            try
            {
                if (!Directory.Exists(indexDirectory))
                {
                    if (!SwapInProgress(indexDirectory) || DateTime.UtcNow >= until) return null;
                }
                else
                {
                    directory = Lucene.Net.Store.FSDirectory.Open(indexDirectory);
                    if (!Lucene.Net.Index.DirectoryReader.IndexExists(directory))
                    {
                        // IndexExists also says no when the folder is moved away under it, or a writer is replacing the commit: only a folder without metadata, with no swap going on, is not an index
                        directory.Dispose();
                        directory = null;
                        if (DateTime.UtcNow >= until || Directory.Exists(indexDirectory) && !File.Exists(Path.Combine(indexDirectory, Indexing.IndexSchema.MetaFileName)) && !SwapInProgress(indexDirectory)) return null;
                    }
                    else return (directory, Lucene.Net.Index.DirectoryReader.Open(directory));
                }
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && DateTime.UtcNow < until)
            {
                directory?.Dispose();
            }
            System.Threading.Thread.Sleep(delay);
        }
    }

    // The staged rebuild moves the live folder to «.name.previous-…» just before putting the new one in its place: that is the only moment there is no index folder
    internal static bool SwapInProgress(string indexDirectory)
    {
        try
        {
            var full = Path.GetFullPath(indexDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(full);
            if (parent == null || !Directory.Exists(parent)) return false;
            var name = Path.GetFileName(full);
            return Directory.EnumerateDirectories(parent, "." + name + ".previous-*").Any();
        }
        catch (IOException) { return false; }
    }
}

internal static class AtomicFile
{
    /// <summary>Temp file plus rename, so a sync client or a crash never sees a half-written file.</summary>
    public static void WriteAllText(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "~" + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            // A reader (another process reading the index) can hold the file for a moment
            Retry.OnSharing(() =>
            {
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            });
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

/// <summary>Replacements for APIs that only exist on modern .NET.</summary>
internal static class Compat
{
    public static string RelativePath(string root, string fullPath)
    {
        var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(fullPath);
        return f.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? f.Substring(r.Length) : f;
    }

    public static string ToHex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("X2"));
        return sb.ToString();
    }

    public static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
    public static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

    public static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
}
