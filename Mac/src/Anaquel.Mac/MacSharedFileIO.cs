using System.Text;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>
/// The shared file through <see cref="MacSharedFileAccess"/> (coordinated with the sync clients). A write is refused when the file changed between the read that
/// preceded it and the write itself, so two writers never silently overwrite each other.
/// </summary>
internal sealed class MacSharedFileIO : ISharedFileIO
{
    public static readonly MacSharedFileIO Instance = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]?> _lastRead = new(StringComparer.Ordinal);

    public string? ReadAllText(string path)
    {
        var bytes = MacSharedFileAccess.ReadBytes(path);
        lock (_gate) _lastRead[Path.GetFullPath(path)] = bytes;
        return bytes is null ? null : new UTF8Encoding(false).GetString(bytes);
    }

    public void WriteAllTextAtomic(string path, string text)
    {
        byte[]? expected;
        lock (_gate) _lastRead.TryGetValue(Path.GetFullPath(path), out expected);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        MacSharedFileAccess.WriteBytes(path, new UTF8Encoding(false).GetBytes(text), enforceExpected: true, expectedContent: expected);
    }
}
