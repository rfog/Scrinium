using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Anaquel.Mac;

internal sealed record InboxTextDocument(string Text, int CodePage, bool HasBom, string LineEnding, string Fingerprint)
{
    public byte[] Encode(string text)
    {
        var encoding = InboxTextDocumentService.GetEncoding(CodePage);
        var normalized = Regex.Replace(text ?? "", "\\r\\n|\\r|\\n", LineEnding);
        var body = encoding.GetBytes(normalized);
        if (!HasBom) return body;
        var bom = InboxTextDocumentService.GetBom(CodePage);
        return bom.Concat(body).ToArray();
    }
}

internal static class InboxTextDocumentService
{
    private const int MaxEditableBytes = 5 * 1024 * 1024;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    static InboxTextDocumentService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static InboxTextDocument Read(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("No se editan enlaces simbólicos desde el Inbox.");
        if (!File.Exists(path)) throw new FileNotFoundException("El archivo ya no existe.", path);
        if (new FileInfo(path).Length > MaxEditableBytes) throw new IOException("El archivo supera el límite de 5 MB para el editor.");
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > MaxEditableBytes) throw new IOException("El archivo supera el límite de 5 MB para el editor.");
        var (encoding, hasBom, offset) = DetectEncoding(bytes);
        string text;
        try { text = encoding.GetString(bytes, offset, bytes.Length - offset); }
        catch (DecoderFallbackException) when (encoding.CodePage == Encoding.UTF8.CodePage)
        {
            encoding = GetEncoding(1252);
            hasBom = false;
            text = encoding.GetString(bytes);
        }
        return new InboxTextDocument(text, encoding.CodePage, hasBom, DetectLineEnding(text), Fingerprint(bytes));
    }

    public static void Save(string path, InboxTextDocument original, string text)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("El archivo se eliminó mientras estaba abierto.", path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("El archivo se convirtió en un enlace simbólico y no se guardará.");
        var current = File.ReadAllBytes(path);
        if (!string.Equals(Fingerprint(current), original.Fingerprint, StringComparison.Ordinal))
            throw new InboxTextConflictException("El archivo cambió fuera de Scrinium mientras estaba abierto.");

        var output = original.Encode(text);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temporary, output);
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));

            // Check again just before the atomic replacement so a sync client change during encoding is not overwritten.
            if (!File.Exists(path) || !string.Equals(Fingerprint(File.ReadAllBytes(path)), original.Fingerprint, StringComparison.Ordinal))
                throw new InboxTextConflictException("El archivo cambió fuera de Scrinium mientras se preparaba el guardado.");
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static (Encoding Encoding, bool HasBom, int Offset) DetectEncoding(byte[] bytes)
    {
        if (StartsWith(bytes, 0xEF, 0xBB, 0xBF)) return (new UTF8Encoding(false, true), true, 3);
        if (StartsWith(bytes, 0xFF, 0xFE)) return (new UnicodeEncoding(false, false, true), true, 2);
        if (StartsWith(bytes, 0xFE, 0xFF)) return (new UnicodeEncoding(true, false, true), true, 2);
        try
        {
            _ = StrictUtf8.GetString(bytes);
            return (StrictUtf8, false, 0);
        }
        catch (DecoderFallbackException)
        {
            return (GetEncoding(1252), false, 0);
        }
    }

    private static bool StartsWith(byte[] bytes, params byte[] prefix) =>
        bytes.Length >= prefix.Length && prefix.Select((value, index) => bytes[index] == value).All(match => match);

    private static string DetectLineEnding(string text)
    {
        var crlf = Regex.Matches(text, "\\r\\n").Count;
        var lf = Regex.Matches(text, "(?<!\\r)\\n").Count;
        var cr = Regex.Matches(text, "\\r(?!\\n)").Count;
        if (crlf == 0 && lf == 0 && cr == 0) return Environment.NewLine;
        if (lf > crlf && lf >= cr) return "\n";
        if (cr > crlf && cr > lf) return "\r";
        return "\r\n";
    }

    internal static Encoding GetEncoding(int codePage) => codePage switch
    {
        65001 => new UTF8Encoding(false, true),
        1200 => new UnicodeEncoding(false, false, true),
        1201 => new UnicodeEncoding(true, false, true),
        _ => Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
    };

    internal static byte[] GetBom(int codePage) => codePage switch
    {
        65001 => new byte[] { 0xEF, 0xBB, 0xBF },
        1200 => new byte[] { 0xFF, 0xFE },
        1201 => new byte[] { 0xFE, 0xFF },
        _ => GetEncoding(codePage).GetPreamble(),
    };

    private static string Fingerprint(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

internal sealed class InboxTextConflictException(string message) : IOException(message);
