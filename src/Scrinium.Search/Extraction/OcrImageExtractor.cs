namespace Scrinium.Search.Extraction;

/// <summary>Registers common raster image types so platform OCR providers can index their recognised text.</summary>
public sealed class OcrImageExtractor : ITextExtractor
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif", ".heic", ".heif" };

    // Image text recognition is provided by the host application through ExtractionServices.Ocr.
    public string Extract(Stream stream, string fileName) => string.Empty;
}
