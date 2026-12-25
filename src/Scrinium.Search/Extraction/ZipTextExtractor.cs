using System.IO.Compression;
using System.Text;

namespace Scrinium.Search.Extraction;

/// <summary>
/// Indexes what is inside a zip by running each entry through the extractor for its own extension, so a zip of
/// PDFs or a zip containing a .docx is searchable. Entry paths are included as text so files can be found by name.
/// </summary>
public sealed class ZipTextExtractor : ICancellableTextExtractor
{
    // These bound the damage of a zip bomb: entries are size-checked while being read, not from the header.
    private static long MaxEntryBytes => ExtractionLimits.ZipEntryBytes;
    private static long MaxTotalBytes => ExtractionLimits.ZipTotalBytes;
    private static int MaxTextChars => ExtractionLimits.ZipChars;
    private const int MaxNestingDepth = 2;

    [ThreadStatic]
    private static int _depth;

    private readonly Func<ExtractorRegistry> _registry;

    public ZipTextExtractor(Func<ExtractorRegistry> registry) => _registry = registry;

    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".zip" };

    public string Extract(Stream stream, string fileName) => Extract(stream, fileName, CancellationToken.None);

    public string Extract(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_depth >= MaxNestingDepth)
        {
            return "";
        }

        _depth++;
        try
        {
            return ExtractEntries(stream, cancellationToken);
        }
        finally
        {
            _depth--;
        }
    }

    private string ExtractEntries(Stream stream, CancellationToken cancellationToken)
    {
        var registry = _registry();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var builder = new StringBuilder();
        long totalBytes = 0;

        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Name.Length == 0)
            {
                continue; // directory entry
            }

            builder.Append('\n').Append(entry.FullName).Append('\n');

            var extension = Path.GetExtension(entry.Name);
            if (!registry.TryGet(extension, out var extractor)
                || entry.Length > MaxEntryBytes
                || totalBytes + entry.Length > MaxTotalBytes
                || builder.Length > MaxTextChars)
            {
                continue;
            }

            try
            {
                // Spilled to disk rather than held in memory: a zip of scanned PDFs easily has entries of hundreds of MB.
                using var entryStream = entry.Open();
                var bufferPath = Path.Combine(Path.GetTempPath(), $"anaquel-{Guid.NewGuid():N}.tmp");
                var bufferOptions = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    BufferSize = 1 << 16,
                    Options = FileOptions.DeleteOnClose,
                };
                if (OperatingSystem.IsMacOS()) bufferOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var buffer = new FileStream(bufferPath, bufferOptions);
                CopyLimited(entryStream, buffer, MaxEntryBytes, cancellationToken);
                buffer.Position = 0;
                totalBytes += buffer.Length;
                builder.Append(extractor is ICancellableTextExtractor cancellable
                    ? cancellable.Extract(buffer, entry.Name, cancellationToken)
                    : extractor.Extract(buffer, entry.Name));
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException
                                           or IOException or System.Xml.XmlException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
            {
                // Encrypted or damaged entries must not make the whole archive unsearchable; its name is still indexed.
            }
        }

        return builder.ToString();
    }

    private static void CopyLimited(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var chunk = new byte[1 << 16];
        long total = 0;
        int read;
        while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes) throw new InvalidDataException($"Content exceeds {maxBytes / (1024 * 1024)} MB limit.");
            destination.Write(chunk, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
