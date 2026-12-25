using System.Diagnostics;
using System.Net;
using System.Text;
using Ganss.Xss;

namespace Anaquel.Mac;

internal static class OfficePreviewService
{
    private const int MaxSourceBytes = 5 * 1024 * 1024;
    private const int MaxHtmlCharacters = 10 * 1024 * 1024;
    private const string TextUtil = "/usr/bin/textutil";
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".rtf", ".doc", ".dot", ".docx", ".odt", ".xlsx", ".pptx", ".xls", ".xlt", ".ppt", ".pps", ".pot" };
    private static readonly HashSet<string> LegacyBinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".xls", ".xlt", ".ppt", ".pps", ".pot" };

    public static async Task<string> ConvertToSafeHtmlAsync(string path, CancellationToken cancellationToken, string? dataDirectory = null)
        => await ConvertToSafeHtmlWithReadPolicyAsync(path, cancellationToken, dataDirectory, null).ConfigureAwait(false);

    internal static async Task<string> ConvertToSafeHtmlWithReadPolicyAsync(string path, CancellationToken cancellationToken,
        string? dataDirectory, Func<string, bool>? canReadSource)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La vista RTF enriquecida usa textutil de macOS.");
        var source = Path.GetFullPath(path);
        EnsureReadable(source, canReadSource);
        var extension = Path.GetExtension(source);
        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase))
            return await OpenXmlPreviewService.ConvertToSafeHtmlWithReadPolicyAsync(source, cancellationToken, canReadSource).ConfigureAwait(false);
        if (LegacyBinaryExtensions.Contains(extension))
        {
            if (string.IsNullOrWhiteSpace(dataDirectory)) throw new InvalidOperationException("Falta el perfil local para los temporales de vista previa.");
            if (!File.Exists(source)) throw new FileNotFoundException("No se encuentra el documento.", source);
            EnsureReadable(source, canReadSource);
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 128 * 1024, options: FileOptions.Asynchronous | FileOptions.SequentialScan);
            var extractor = new MacLegacyOfficeTextExtractor(dataDirectory);
            var text = await extractor.ExtractPreviewAsync(input, source, cancellationToken, 1_500_000).ConfigureAwait(false);
            return "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\"><style>body{font:14px/1.5 -apple-system,BlinkMacSystemFont,sans-serif;color:#222;margin:0 auto;padding:28px;max-width:1000px}h1{font-size:18px;color:#666}pre{font:13px/1.5 ui-monospace,Menlo,monospace;white-space:pre-wrap;overflow-wrap:anywhere}</style></head><body><h1>Vista de texto extraído</h1><pre>" + WebUtility.HtmlEncode(text) + "</pre></body></html>";
        }
        if (!SupportedExtensions.Contains(Path.GetExtension(source)))
            throw new InvalidDataException("El formato no es compatible con la vista enriquecida de Office.");
        if (!File.Exists(source)) throw new FileNotFoundException("No se encuentra el documento.", source);
        if (new FileInfo(source).Length > MaxSourceBytes)
            throw new InvalidDataException("El documento supera 5 MB.");
        if (!File.Exists(TextUtil)) throw new FileNotFoundException("No se encuentra textutil de macOS.", TextUtil);

        var start = new ProcessStartInfo(TextUtil)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, false),
            StandardErrorEncoding = new UTF8Encoding(false, false),
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-convert");
        start.ArgumentList.Add("html");
        start.ArgumentList.Add("-stdout");
        start.ArgumentList.Add(source);
        EnsureReadable(source, canReadSource);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar textutil.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            var html = new StringBuilder();
            var buffer = new char[8192];
            while (true)
            {
                var read = await process.StandardOutput.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (html.Length + read > MaxHtmlCharacters)
                    throw new InvalidDataException("El HTML convertido supera 10 MB.");
                html.Append(buffer, 0, read);
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var error = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException("textutil terminó con código " + process.ExitCode + ". " + error.Trim());

            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedSchemes.Clear();
            var safeBody = sanitizer.Sanitize(html.ToString());
            return "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:\"><style>body{font:15px/1.55 -apple-system,BlinkMacSystemFont,sans-serif;color:#222;margin:0 auto;padding:28px;max-width:850px}p{margin:0 0 .75em}img{max-width:100%}</style></head><body>" + safeBody + "</body></html>";
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try
            {
                using var reapTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await process.WaitForExitAsync(reapTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { }
            try { await stderrTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            throw;
        }
    }

    private static void EnsureReadable(string path, Func<string, bool>? canReadSource)
    {
        if (canReadSource is not null && !canReadSource(path))
            throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}».");
    }
}
