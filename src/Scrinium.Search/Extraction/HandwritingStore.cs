using System.Collections.Concurrent;
using System.Text;

namespace Scrinium.Search.Extraction;

/// <summary>
/// What was read of pages written by hand: one text per document, named after the SHA-256 of its bytes, so it stays with the file when it is moved or renamed.
/// The indexer adds it to whatever text the file has of its own (a notebook exported by a Kindle has printed captions around the notes).
/// </summary>
public sealed class HandwritingStore
{
    readonly string _folder;
    // Asked for every file of every pass: looking at the disk each time would be noticed in a base of 300,000
    readonly Lazy<ConcurrentDictionary<string, bool>> _known;

    public HandwritingStore(string folder)
    {
        _folder = folder;
        _known = new Lazy<ConcurrentDictionary<string, bool>>(() =>
        {
            var known = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(folder)) foreach (var file in Directory.EnumerateFiles(folder, "*.txt")) known[Path.GetFileNameWithoutExtension(file)] = true;
            return known;
        });
    }

    string FileFor(string hash) => Path.Combine(_folder, hash + ".txt");

    public static string HashOf(string path) => Indexing.FolderIndexer.ComputeHash(path);

    /// <summary>The text of the document with those bytes, or null.</summary>
    public string? TextFor(string? hash)
    {
        if (hash is null || !_known.Value.ContainsKey(hash)) return null;
        try
        {
            var text = File.ReadAllText(FileFor(hash), Encoding.UTF8);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(string hash, string text)
    {
        Directory.CreateDirectory(_folder);
        var staging = Path.Combine(_folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(staging, text, new UTF8Encoding(false));
            File.Move(staging, FileFor(hash), true);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
        _known.Value[hash] = true;
    }

    /// <summary>The file is about to be replaced by another version of itself (annotations were added): what was read stays with it.</summary>
    public void Carry(string oldPath, string newPath)
    {
        if (_known.Value.IsEmpty) return;
        if (TextFor(HashOf(oldPath)) is { } text) Write(HashOf(newPath), text);
    }

    /// <summary>The text a file has of its own with what was read of it by hand behind.</summary>
    public static string Join(string own, string? handwritten) =>
        handwritten is null ? own : string.IsNullOrWhiteSpace(own) ? handwritten : own + "\n\n" + handwritten;
}
