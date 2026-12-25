#if WINDOWS
using Windows.Data.Pdf;
using Windows.Storage;
#endif

using Scrinium.Core;

namespace Scrinium.Server;

/// <summary>
/// Turns the pages of a PDF into PNG images for the OCR. Windows renders them with the system's own PDF engine (Windows.Data.Pdf: nothing to install);
/// macOS and Linux use poppler's <c>pdftoppm</c>. The Windows build of the server targets net10.0-windows (see Scrinium.Server.csproj), which is what defines WINDOWS.
/// </summary>
static class PdfRasterizer
{
    /// <summary>What a PDF needs on this system, for the message when it is missing.</summary>
    public static string Needs =>
#if WINDOWS
        "el motor de PDF de Windows";
#else
        "pdftoppm de poppler";
#endif

    public static bool IsAvailable =>
#if WINDOWS
        true;
#else
        ExternalTools.Find("pdftoppm") != null;
#endif

    /// <summary>Writes one PNG per page (at most <paramref name="maxPages"/> when it is above 0) into <paramref name="folder"/>, named so that sorting them as text keeps the page order.</summary>
    public static Task<List<string>> RenderAsync(string pdf, string folder, int dpi, int maxPages, CancellationToken ct) =>
#if WINDOWS
        RenderWithWindowsAsync(pdf, folder, dpi, maxPages, ct);
#else
        RenderWithPopplerAsync(pdf, folder, dpi, maxPages, ct);
#endif

#if WINDOWS
    // The longest side Windows.Data.Pdf is asked for: a huge page at 300 dpi would not fit in memory for nothing
    const int MaxSide = 8000;

    static async Task<List<string>> RenderWithWindowsAsync(string pdf, string folder, int dpi, int maxPages, CancellationToken ct)
    {
        PdfDocument document;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdf)).AsTask(ct);
            document = await PdfDocument.LoadFromFileAsync(file).AsTask(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A password-protected or damaged PDF is refused when it is opened; Windows says which with the HRESULT (ERROR_WRONG_PASSWORD), and its text is not for users
            if (ex.HResult == unchecked((int)0x8007052B)) throw new InvalidOperationException("El PDF está protegido con contraseña.");
            throw new InvalidOperationException("No se pudo abrir el PDF (¿está dañado?). Código 0x" + ex.HResult.ToString("X8") + ".");
        }
        if (document.IsPasswordProtected) throw new InvalidOperationException("El PDF está protegido con contraseña.");

        var count = (int)document.PageCount;
        if (maxPages > 0) count = Math.Min(count, maxPages);
        var images = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = document.GetPage((uint)i);
            // Page.Size is in 1/96 inch: scale it to the dpi the OCR wants, keeping the longest side within MaxSide
            var scale = dpi / 96.0;
            var width = page.Size.Width * scale;
            var height = page.Size.Height * scale;
            var longest = Math.Max(width, height);
            if (longest > MaxSide) width = width * MaxSide / longest;
            var bytes = await Scrinium.Drawing.WindowsPdf.DrawAsync(new PageDrawing(Path.GetFullPath(pdf), i) { Width = (int)Math.Max(1, Math.Round(width)) }, ct);
            var path = Path.Combine(folder, "p-" + (i + 1).ToString("D5") + ".png");
            await File.WriteAllBytesAsync(path, bytes, ct);
            images.Add(path);
        }
        return images;
    }
#else
    static async Task<List<string>> RenderWithPopplerAsync(string pdf, string folder, int dpi, int maxPages, CancellationToken ct)
    {
        var args = new List<string> { "-r", dpi.ToString(), "-gray", "-png" };
        if (maxPages > 0) { args.Add("-l"); args.Add(maxPages.ToString()); }
        args.Add(pdf); args.Add(Path.Combine(folder, "p"));
        var raster = await ExternalTools.RunAsync(ExternalTools.Find("pdftoppm") ?? "pdftoppm", args, TimeSpan.FromMinutes(10), ct);
        if (!raster.Ok) throw new InvalidOperationException("pdftoppm: " + ((raster.Error ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "falló sin mensaje"));
        return Directory.GetFiles(folder, "p-*.png").OrderBy(f => f, StringComparer.Ordinal).ToList();
    }
#endif
}

/// <summary>The server's PDF rasteriser as the core's job code sees it.</summary>
sealed class ServerPdfRasterizer : IPdfRasterizer
{
    public bool IsAvailable => PdfRasterizer.IsAvailable;
    public string Needs => PdfRasterizer.Needs;
    public Task<List<string>> RenderAsync(string pdf, string folder, int dpi, int maxPages, CancellationToken ct) => PdfRasterizer.RenderAsync(pdf, folder, dpi, maxPages, ct);
}
