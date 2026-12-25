namespace Anaquel.Mac;

internal static class MacCacheMirror
{
    public static string? Copy(string cacheDirectory, string sourcePath, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !File.Exists(sourcePath)) return null;
        string? staging = null;
        try
        {
            if ((File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0) return null;
            var folder = Path.GetFullPath(cacheDirectory);
            var source = Path.GetFullPath(sourcePath);
            if (PathSemantics.PathsEqual(folder, Path.GetDirectoryName(source) ?? "")) return null;
            Directory.CreateDirectory(folder);
            var name = Path.GetFileName(source);
            string destination;
            if (overwrite) destination = Path.Combine(folder, name);
            else
            {
                // The same document asked for twice leaves one copy, not a «(2)» with the same bytes
                var same = Path.Combine(folder, name);
                if (File.Exists(same) && CacheCopy.SameContent(same, source)) return null;
                var baseName = Path.GetFileNameWithoutExtension(name);
                var extension = Path.GetExtension(name);
                destination = Path.Combine(folder, name);
                for (var suffix = 2; File.Exists(destination) || Directory.Exists(destination); suffix++)
                    destination = Path.Combine(folder, $"{baseName} ({suffix}){extension}");
            }

            staging = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N") + ".tmp");
            File.Copy(source, staging, overwrite: true);
            File.Move(staging, destination, overwrite);
            staging = null;
            OwnChanges.Changed(destination); // the cache may be inside a base
            return destination;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MacAppLog.Warn("No se pudo copiar a la caché (" + sourcePath + "): " + ex.Message);
            return null;
        }
        finally
        {
            try { if (staging is not null && File.Exists(staging)) File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
