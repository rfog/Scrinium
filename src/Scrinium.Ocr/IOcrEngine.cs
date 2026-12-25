namespace Scrinium.Core;

/// <summary>Makes a searchable PDF from an image or a PDF; each platform brings its own.</summary>
internal interface IOcrEngine
{
    bool IsAvailable { get; }
    bool CanRead(string path);

    /// <summary>What a PDF needs on this system, for the message when it is missing.</summary>
    string PdfNeeds { get; }

    /// <summary>Writes <paramref name="output"/>; <paramref name="languageKeys"/> are the wanted languages as keys («es», «en»…), empty for the engine's default. Returns the pages read.</summary>
    Task<int> MakeSearchablePdfAsync(string path, string output, IReadOnlyList<string> languageKeys, int maxPages, CancellationToken ct, Action<string> progress);
}
