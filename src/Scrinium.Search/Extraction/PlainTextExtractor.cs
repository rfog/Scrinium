namespace Scrinium.Search.Extraction;

public sealed class PlainTextExtractor : ITextExtractor
{
    public IReadOnlyCollection<string> Extensions { get; } = BuiltIn.Concat(ExtractionLimits.ExtraTextExtensions).ToArray();

    private static readonly string[] BuiltIn = new[]
    {
        ".txt", ".md", ".markdown", ".rst", ".org", ".tex", ".csv", ".tsv", ".log", ".srt", ".vtt", ".eml",
        ".json", ".xml", ".ini", ".cfg", ".conf", ".toml", ".properties", ".yaml", ".yml",
        ".cs", ".cpp", ".h", ".hpp", ".c", ".java", ".go", ".rs", ".js", ".ts", ".css", ".py", ".vb",
        ".ps1", ".bat", ".cmd", ".sh", ".sql", ".xaml", ".csproj", ".sln",
    };

    public string Extract(Stream stream, string fileName)
    {
        var text = TextDecoding.ReadStreamSmart(stream);
        var extension = Path.GetExtension(fileName ?? "");
        return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ? WithoutEmbeddedData(text) : text;
    }

    // The images a captured note carries at its end ([aq-img-1]: data:image/jpeg;base64,…): megabytes of base64 that would fill the index, the
    // passages of «Preguntar» and what a summary sends to the model with nonsense words
    static readonly System.Text.RegularExpressions.Regex EmbeddedData = new(@"^[ ]{0,3}\[[^\]\r\n]+\]:[ \t]*<?data:[^\r\n]*(\r?\n|$)",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A Markdown text without its reference definitions to <c>data:</c> addresses (the embedded images).</summary>
    public static string WithoutEmbeddedData(string text) =>
        string.IsNullOrEmpty(text) || text.IndexOf("data:", StringComparison.Ordinal) < 0 ? text : EmbeddedData.Replace(text, "").TrimEnd() + "\n";
}
