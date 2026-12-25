using Lucene.Net.Analysis;
using Lucene.Net.Analysis.Core;
using Lucene.Net.Analysis.Miscellaneous;
using Lucene.Net.Analysis.Standard;
using Lucene.Net.Util;

namespace Scrinium.Search.Indexing;

public static class IndexSchema
{
    /// <summary>
    /// Bump whenever fields or the analyzer change. Indexes are copied between machines, so a silent mismatch
    /// would produce wrong results instead of an error; the version check forces a rebuild instead.
    /// </summary>
    public const int Version = 1;

    /// <summary>Bump when extracted text can change without source file size or modification time changing.</summary>
    public const int ExtractorVersion = 1;

    public const LuceneVersion MatchVersion = LuceneVersion.LUCENE_48;

    public const string PathKey = "pathkey";
    public const string Path = "path";
    public const string Name = "name";
    public const string Extension = "ext";
    public const string ModifiedTicks = "mtime";
    public const string Size = "size";
    public const string Hash = "sha256";
    public const string Content = "content";

    /// <summary>Characters of text stored for the document (0 = none: a scanned PDF, possibly worth OCR later).</summary>
    public const string TextLength = "textlen";

    public const string MetaFileName = "anaquel-index.json";

    /// <summary>The sidecar name before the app was renamed; indexes built then are still read and are renamed on their next save.</summary>
    public const string LegacyMetaFileName = "devonwin-index.json";

    public static Analyzer CreateAnalyzer() => new FoldingAnalyzer();

    /// <summary>How paths compare here: on Linux, Doc.txt and doc.txt can sit side by side and are two files.</summary>
    public static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    public static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>Windows paths are case-insensitive, so the key must be too, or a rename-by-case duplicates documents. On Linux an upper-cased key would make one file replace another.</summary>
    public static string MakeKey(string relativePath)
    {
        var path = relativePath.Replace('\\', '/');
        return OperatingSystem.IsLinux() ? path : path.ToUpperInvariant();
    }

    /// <summary>
    /// Standard tokenization plus lower-casing and accent folding, so "canción" and "cancion" match.
    /// No stemming: the corpus mixes Spanish and English and a single-language stemmer hurts the other one.
    /// </summary>
    private sealed class FoldingAnalyzer : Analyzer
    {
        protected override TokenStreamComponents CreateComponents(string fieldName, TextReader reader)
        {
            var tokenizer = new StandardTokenizer(MatchVersion, reader);
            TokenStream stream = new StandardFilter(MatchVersion, tokenizer);
            stream = new LowerCaseFilter(MatchVersion, stream);
            stream = new ASCIIFoldingFilter(stream);
            return new TokenStreamComponents(tokenizer, stream);
        }
    }
}
