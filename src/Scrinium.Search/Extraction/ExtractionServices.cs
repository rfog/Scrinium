namespace Scrinium.Search.Extraction;

public static class ExtractionServices
{
    public static IOcrProvider? Ocr { get; set; }

    /// <summary>What was read of pages written by hand; null = the program does not read any.</summary>
    public static HandwritingStore? Handwriting { get; set; }
}
