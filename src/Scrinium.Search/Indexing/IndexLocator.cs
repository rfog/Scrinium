using System.Security.Cryptography;
using System.Text;

namespace Scrinium.Search.Indexing;

public static class IndexLocator
{
    /// <summary>
    /// Folder label plus a short hash of the base's identity: two bases called "Docs" in different places must not share an index.
    /// The identity is the portable form ({Cloud}/Docs) when there is one, so the same folder copied to another computer is found there;
    /// <paramref name="absolute"/> asks for the old name, made from the full local path, to migrate indexes created before.
    /// The label is the base's folder name, never its display name (<see cref="IndexDefinition.Name"/>), so renaming a base keeps its index;
    /// <paramref name="byDisplayName"/> asks for the name used before 2.17, when the two could differ (bases renamed on the Mac).
    /// </summary>
    public static string GetIndexDirectory(string storageFolder, IndexDefinition definition, bool absolute = false, bool byDisplayName = false)
    {
        var key = absolute || string.IsNullOrEmpty(definition.PortableId) ? definition.BaseRoot : definition.PortableId;
        using var sha = SHA1.Create();
        var hash = Compat.ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToUpperInvariant()))).Substring(0, 8);
        var label = byDisplayName ? definition.Name : FolderLabel(definition);
        return Path.Combine(storageFolder, FileNames.Sanitize(label, 60) + "-" + hash);
    }

    /// <summary>The part of the index folder's name a person can read: the base folder's own name ("Inbox" for the Inbox, wherever it lives).</summary>
    public static string FolderLabel(IndexDefinition definition)
    {
        if (string.Equals(definition.PortableId, "{Inbox}", StringComparison.OrdinalIgnoreCase)) return "Inbox";
        var leaf = Path.GetFileName((definition.BaseRoot ?? "").TrimEnd('/', '\\'));
        return leaf.Length > 0 ? leaf : string.IsNullOrEmpty(definition.Name) ? "base" : definition.Name;
    }
}
