using Avalonia.Platform.Storage;

namespace Anaquel.Mac;

internal static class MacStorageItemPaths
{
    /// <summary>Copies local paths out of Avalonia storage items and releases the items.</summary>
    public static string[] GetLocalPathsAndDispose(IEnumerable<IStorageItem>? items)
    {
        if (items is null) return Array.Empty<string>();
        var materialized = items.ToArray();
        try
        {
            return materialized
                .Where(item => item is not null)
                .Select(item => item.TryGetLocalPath() ?? (item.Path.IsFile ? item.Path.LocalPath : null))
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Cast<string>()
                .ToArray();
        }
        finally
        {
            DisposeAll(materialized);
        }
    }

    public static void DisposeAll(IEnumerable<IStorageItem> items)
    {
        foreach (var item in items)
        {
            if (item is null) continue;
            try { item.Dispose(); }
            catch (Exception ex) { MacAppLog.Warn("No se pudo liberar un elemento de almacenamiento local (" + ex.GetType().Name + ")."); }
        }
    }
}

internal static class ExternalDropPolicy
{
    public static bool CanAcceptFinderFiles(string? target, IEnumerable<string>? managedRoots)
    {
        if (string.IsNullOrWhiteSpace(target) || managedRoots is null || !Directory.Exists(target)) return false;

        try
        {
            var fullTarget = Path.GetFullPath(target);
            return MacWritableFolderPolicy.Validate(fullTarget, Array.Empty<string>()) is null &&
                   managedRoots.Any(root => !string.IsNullOrWhiteSpace(root) && Directory.Exists(root) &&
                       MacWritableFolderPolicy.IsWithin(fullTarget, root));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                                   System.Security.SecurityException)
        {
            return false;
        }
    }
}

/// <summary>Keeps file-system storage items alive while the app-owned clipboard transfer can still request them.</summary>
internal sealed class MacStorageItemLease
{
    private IStorageItem[] _items = Array.Empty<IStorageItem>();

    public void Replace(IEnumerable<IStorageItem> items)
    {
        var previous = _items;
        _items = items.ToArray();
        DisposeItems(previous);
    }

    public void Clear()
    {
        var previous = _items;
        _items = Array.Empty<IStorageItem>();
        DisposeItems(previous);
    }

    private static void DisposeItems(IEnumerable<IStorageItem> items)
        => MacStorageItemPaths.DisposeAll(items);
}
