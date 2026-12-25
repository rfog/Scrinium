namespace Anaquel.Mac;

internal static class CloudProviderPathPolicy
{
    public static bool IsPotentialOnlineOnlyFile(string path, string userHome)
    {
        var fullPath = Path.GetFullPath(path);
        var roots = new[]
        {
            Path.Combine(userHome, "Library", "Mobile Documents", "com~apple~CloudDocs"),
            Path.Combine(userHome, "Library", "CloudStorage"),
            Path.Combine(userHome, "Dropbox"),
            Path.Combine(userHome, "Box"),
            Path.Combine(userHome, "Google Drive"),
            Path.Combine(userHome, "GoogleDrive"),
            Path.Combine(userHome, "OneDrive"),
            Path.Combine(userHome, "Nextcloud"),
            Path.Combine(userHome, "Nextcloud Files"),
            Path.Combine(userHome, "pCloud Drive"),
            Path.Combine(userHome, "Proton Drive"),
            Path.Combine(userHome, "SynologyDrive"),
            Path.Combine(userHome, "Synology Drive"),
        };
        return roots.Any(root => IsWithin(fullPath, root));
    }

    private static bool IsWithin(string path, string root)
    {
        return PathSemantics.IsWithinRoot(path, root) && !PathSemantics.PathsEqual(path, root);
    }
}
