using Scrinium.Search;

namespace Anaquel.Mac;

internal static class CloudImportSettingsPolicy
{
    public static void Apply(IEnumerable<IndexDefinition> imported, IEnumerable<IndexDefinition> local, bool applyImportedPermissions)
    {
        var localDefinitions = local.ToArray();
        foreach (var definition in imported)
        {
            var previous = localDefinitions.FirstOrDefault(candidate => SameBase(candidate, definition));
            definition.DownloadOnlineFiles = applyImportedPermissions
                ? IndexSettingsDialog.IsDownloadCloudEnabled(definition)
                : previous?.DownloadOnlineFiles ?? false;

            // Normalize the old skip flag into the explicit per-machine consent above. Leaving it false could make older configurations
            // bypass DownloadOnlineFiles when read, especially for bases that are not classified as custom cloud roots.
            definition.SkipCloudPlaceholders = true;
        }
    }

    private static bool SameBase(IndexDefinition left, IndexDefinition right)
    {
        if (!string.IsNullOrWhiteSpace(left.PortableId) && !string.IsNullOrWhiteSpace(right.PortableId) &&
            string.Equals(left.PortableId, right.PortableId, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            return PathSemantics.PathsEqual(left.BaseRoot, right.BaseRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
