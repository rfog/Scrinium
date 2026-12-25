using System.Diagnostics;

namespace Anaquel.Mac;

internal static class MacFinderService
{
    public static ProcessStartInfo CreateRevealStartInfo(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            throw new FileNotFoundException("El archivo o carpeta ya no está disponible para mostrar en Finder.", fullPath);
        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add("-R");
        start.ArgumentList.Add(fullPath);
        return start;
    }
}
