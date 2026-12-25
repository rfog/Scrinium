using System.Diagnostics;
using System.Text;
using Scrinium.Search.Extraction;

namespace Anaquel.Mac;

/// <summary>Extracts text from legacy binary Word documents through macOS textutil.</summary>
internal sealed class MacLegacyWordTextExtractor : ICancellableTextExtractor
{
    private const string TextUtil = "/usr/bin/textutil";
    private const long MaximumInputBytes = 100L * 1024 * 1024;
    private const int MaximumOutputCharacters = 100_000_000;
    private static readonly IReadOnlyCollection<string> SupportedExtensions = new[] { ".doc", ".dot" };
    private readonly string _temporaryDirectory;
    private readonly string _textUtil;

    public IReadOnlyCollection<string> Extensions => SupportedExtensions;

    public MacLegacyWordTextExtractor(string dataDirectory) : this(dataDirectory, TextUtil) { }

    internal MacLegacyWordTextExtractor(string dataDirectory, string textUtil)
    {
        _temporaryDirectory = Path.Combine(dataDirectory, "Temp", "LegacyOffice");
        _textUtil = textUtil;
    }

    public string Extract(Stream stream, string fileName) =>
        ExtractAsync(stream, fileName, CancellationToken.None).GetAwaiter().GetResult();

    public string Extract(Stream stream, string fileName, CancellationToken cancellationToken) =>
        ExtractAsync(stream, fileName, cancellationToken).GetAwaiter().GetResult();

    public async Task<string> ExtractAsync(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("La extracción de documentos Word antiguos usa textutil de macOS.");
        if (!SupportedExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("El formato Word antiguo no es compatible.");
        if (!File.Exists(_textUtil)) throw new FileNotFoundException("No se encuentra textutil de macOS.", _textUtil);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(_temporaryDirectory);
        if ((File.GetAttributes(_temporaryDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("La carpeta temporal de extracción no puede ser un enlace simbólico.");

        var input = Path.Combine(_temporaryDirectory, Guid.NewGuid().ToString("N") + Path.GetExtension(fileName).ToLowerInvariant());
        try
        {
            await using (var target = new FileStream(input, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, options: FileOptions.Asynchronous))
            {
                await CopyLimitedAsync(stream, target, Math.Min(MaximumInputBytes, ExtractionLimits.TextBytes), cancellationToken).ConfigureAwait(false);
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.SetUnixFileMode(input, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var start = new ProcessStartInfo(_textUtil)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false, false),
                StandardErrorEncoding = new UTF8Encoding(false, false),
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-convert");
            start.ArgumentList.Add("txt");
            start.ArgumentList.Add("-stdout");
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(input);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar textutil.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                var text = new StringBuilder();
                var buffer = new char[8192];
                while (true)
                {
                    var read = await process.StandardOutput.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    if (text.Length + read > MaximumOutputCharacters)
                        throw new InvalidDataException("El texto extraído supera 100 millones de caracteres.");
                    text.Append(buffer, 0, read);
                }
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                var error = (await errorTask.ConfigureAwait(false)).Trim();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("textutil terminó con código " + process.ExitCode + ". " + error);
                return text.ToString();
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
                try { _ = await errorTask.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
                if (timeout.IsCancellationRequested) throw new TimeoutException("La extracción del documento Word superó 30 segundos.");
                throw;
            }
        }
        finally
        {
            try { if (File.Exists(input)) File.Delete(input); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task CopyLimitedAsync(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidDataException($"Content exceeds {maxBytes / (1024 * 1024)} MB limit.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }
}
