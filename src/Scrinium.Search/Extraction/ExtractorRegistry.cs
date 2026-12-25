namespace Scrinium.Search.Extraction;

public sealed class ExtractorRegistry
{
    private readonly Dictionary<string, ITextExtractor> _byExtension = new(StringComparer.OrdinalIgnoreCase);

    public ExtractorRegistry(IEnumerable<ITextExtractor> extractors)
    {
        foreach (var extractor in extractors)
        {
            foreach (var extension in extractor.Extensions)
            {
                _byExtension[extension] = extractor;
            }
        }
    }

    public static ExtractorRegistry CreateDefault(IEnumerable<ITextExtractor>? additionalExtractors = null)
    {
        // The zip extractor needs the registry itself to dispatch its entries, hence the deferred lookup.
        ExtractorRegistry? registry = null;
        var extractors = new List<ITextExtractor>
        {
            new PlainTextExtractor(),
            new PdfTextExtractor(),
            new OcrImageExtractor(),
            new HtmlTextExtractor(),
            new OpenXmlTextExtractor(),
            new OpenDocumentTextExtractor(),
            new EpubTextExtractor(),
            new RtfTextExtractor(),
        };
        if (additionalExtractors is not null) extractors.AddRange(additionalExtractors);
        extractors.Add(new ZipTextExtractor(() => registry!));
        registry = new ExtractorRegistry(extractors);
        return registry;
    }

    public IReadOnlyList<string> SupportedExtensions => _byExtension.Keys.OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToList();

    public bool TryGet(string extension, out ITextExtractor extractor) => _byExtension.TryGetValue(extension, out extractor!);

    public bool IsSupported(string extension) => _byExtension.ContainsKey(extension);
}
