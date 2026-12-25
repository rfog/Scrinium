using Scrinium.Core;
using Scrinium.Ocr;

namespace Anaquel.Mac;

internal sealed partial class MacVisionOcrProvider
{
    /// <summary>A searchable PDF from a PDF, an image or the images of a folder, made as on Windows (<see cref="OcrProcess"/>).</summary>
    /// <param name="files">One PDF, or the images in the order of their pages.</param>
    /// <param name="scan">Text weight and background of scanned pages; null = the ones of the settings.</param>
    /// <param name="folder">The images are scanned pages, to be rebuilt as layers. One chosen on its own may well be a photo: it goes in as it is.</param>
    public async Task<WrittenPdf> MakeSearchablePdfAsync(IReadOnlyList<string> files, string target, string? password, MacScanOptions? scan, bool folder, Action<string>? progress, CancellationToken ct)
    {
        if (files.Count == 0 || files.Any(file => !SupportsPath(file))) throw new NotSupportedException("El OCR admite PDF e imágenes compatibles.");
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Vision está disponible en macOS.");
        EnsureReadableSources(files);
        if (!string.IsNullOrEmpty(password)) return WriteProtected(files[0], target, password, ct);

        var settings = new OcrSettings { MaxPages = MaxPages, RenderWidth = RenderWidth, ScanThickness = scan?.Thickness ?? ScanThickness, ScanBackground = scan?.Background ?? ScanBackground, ScanRemoveSpecks = scan?.RemoveSpecks ?? ScanRemoveSpecks };
        settings.SetActive(MacOcrLanguages.Effective(Active, Spanish, English, French));
        var caches = files.Select(file => CachePath(file, ct)).ToList();
        using var process = await OcrProcess.OpenAsync(PageEngine, files, settings, ct, wholeDocument: true).ConfigureAwait(false);
        process.Project.Document.Language = ForcedLanguage.Value!; // null = the active ones
        if (!process.Project.IsPdf && !folder) process.Project.Document.Layers = false;
        if (process.Project.Document.Language is null && settings.Active.Count == 0) throw new InvalidOperationException("Selecciona al menos un idioma en la configuración de OCR.");
        var written = await process.WriteAsync(target, new Steps(step => progress?.Invoke($"Página {step.Page + 1} de {step.Total}…")), ct).ConfigureAwait(false);
        KeepTexts(files, caches, process.Project);
        return written;
    }

    /// <summary>What was read also serves the index and «Leer el texto», unless a page is missing or the file changed meanwhile.</summary>
    private void KeepTexts(IReadOnlyList<string> files, List<string> caches, OcrProject project)
    {
        for (var i = 0; i < files.Count; i++)
        {
            var pages = project.IsPdf ? project.Pages.Take(MaxPages > 0 ? MaxPages : int.MaxValue).ToList() : new List<OcrProjectPage> { project.Pages[i] };
            if (pages.Any(page => page.Reading is null || page.Problem is not null) || CachePath(files[i]) != caches[i]) continue;
            CacheResult(caches[i], string.Join(Environment.NewLine + Environment.NewLine, pages.Select(page => page.Reading.Text).Where(text => !string.IsNullOrWhiteSpace(text))));
        }
    }

    private WrittenPdf WriteProtected(string source, string target, string password, CancellationToken ct)
    {
        var ocr = RecognizeDetailedNow(source, password, ct);
        ct.ThrowIfCancellationRequested();
        return new WrittenPdf
        {
            Pages = MacSearchablePdfWriter.WriteProtected(source, target, ocr, password, ct), NotCompressed = "tiene contraseña",
            Text = string.Join(Environment.NewLine + Environment.NewLine, ocr.Pages.Select(page => page.Text)).Trim(),
        };
    }

    /// <summary>Hands each step over at once; Progress would do it later and in any order.</summary>
    private sealed class Steps(Action<PageStep> report) : IProgress<PageStep>
    {
        public void Report(PageStep step) => report(step);
    }
}
