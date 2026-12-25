using System.Reflection;
using Scrinium.Search.Extraction;

namespace Scrinium.Ocr;

/// <summary>What Scrinium needs to know of the OCR application to hand it documents: its name (AppName.props) and what it can open at once.</summary>
public static class OcrAppLink
{
    public static string Name { get; } = typeof(OcrAppLink).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "OcrAppName").Value;

    // A menu asks this while it opens, and the folder may be on the network
    const int FilesLookedAt = 100;

    /// <summary>One PDF, one archive, one folder with images, or any number of images: the same as MainWindow.OpenAsync of the application.</summary>
    /// <param name="images">Extensions of the pictures this system can read, with their dot and in lower case.</param>
    public static bool Accepts(IReadOnlyList<string> paths, IReadOnlyCollection<string> images)
    {
        bool IsImage(string path) => images.Contains(Path.GetExtension(path).ToLowerInvariant());
        if (paths.Count != 1) return paths.Count > 1 && paths.All(IsImage) && !paths.Any(Directory.Exists);
        var path = paths[0];
        try
        {
            if (Directory.Exists(path)) return Directory.EnumerateFiles(path).Take(FilesLookedAt).Any(file => !Path.GetFileName(file).StartsWith('.') && IsImage(file));
            return File.Exists(path) && (IsImage(path) || ImageArchive.Is(path) || string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
