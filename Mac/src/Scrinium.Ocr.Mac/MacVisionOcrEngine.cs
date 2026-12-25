using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>Vision as the core's OCR engine for the document jobs: the same searchable PDF the window makes, with the languages and limits set in «OCR».</summary>
internal sealed class MacVisionOcrEngine : IOcrEngine
{
    private readonly MacVisionOcrProvider _provider;

    public MacVisionOcrEngine(MacVisionOcrProvider provider) { _provider = provider; }

    public bool IsAvailable => true;
    public bool CanRead(string path) => MacVisionOcrProvider.SupportsPath(path);
    public string PdfNeeds => "Vision";

    public Task<int> MakeSearchablePdfAsync(string path, string output, IReadOnlyList<string> languageKeys, int maxPages, CancellationToken ct, Action<string> progress) =>
        Task.Run(async () => (await _provider.MakeSearchablePdfAsync(new[] { path }, output, null, null, false, progress, ct).ConfigureAwait(false)).Pages, ct);
}
