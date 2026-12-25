using System.Diagnostics;
using Scrinium.Ocr;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    /// <summary>The OCR application (in /Applications or ~/Applications), or null.</summary>
    private static string? FindOcrApp() =>
        new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") }
            .Select(folder => Path.Combine(folder, OcrAppLink.Name + ".app")).FirstOrDefault(MacAppBundleService.IsAppBundle);

    /// <summary>«Abrir en Pedefinator»: hands the selection to the OCR application, a separate program. If it was open, it takes the document in the same window.</summary>
    private async Task OpenInOcrAppAsync()
    {
        var app = FindOcrApp();
        if (app is null) { _status.Text = $"No se encuentra {OcrAppLink.Name} en /Applications ni en ~/Applications."; return; }
        var paths = GetSelectedCopyPaths();
        if (!OcrAppLink.Accepts(paths, MacVisionOcrProvider.ImageExtensions)) { _status.Text = "Selecciona un PDF, un comprimido con imágenes, una carpeta de imágenes o varias imágenes."; return; }
        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add("-a");
        start.ArgumentList.Add(app);
        foreach (var path in paths) start.ArgumentList.Add(path);
        try
        {
            await MacAppBundleService.RunProcessAsync(start, TimeSpan.FromSeconds(15));
            _status.Text = paths.Count == 1 ? $"Abierto en {OcrAppLink.Name}: {Path.GetFileName(paths[0])}." : $"{paths.Count} imágenes abiertas en {OcrAppLink.Name}.";
        }
        catch (Exception ex) { _status.Text = $"No se pudo abrir {OcrAppLink.Name}: {ex.Message}"; }
    }
}
