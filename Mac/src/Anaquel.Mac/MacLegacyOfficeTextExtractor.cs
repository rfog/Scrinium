using System.Diagnostics;
using System.Text;
using Scrinium.Search.Extraction;

namespace Anaquel.Mac;

/// <summary>Extracts legacy binary spreadsheets and presentations through an existing LibreOffice installation.</summary>
internal sealed class MacLegacyOfficeTextExtractor : ICancellableTextExtractor
{
    private const long MaximumInputBytes = 100L * 1024 * 1024;
    private const long MaximumConvertedBytes = 250L * 1024 * 1024;
    private const long MaximumExpandedXmlBytes = 512L * 1024 * 1024;
    private const int MaximumOutputCharacters = 100_000_000;
    private static readonly IReadOnlyCollection<string> SupportedExtensions = new[] { ".xls", ".xlt", ".ppt", ".pps", ".pot" };
    private readonly string _temporaryRoot;

    public IReadOnlyCollection<string> Extensions => SupportedExtensions;

    public MacLegacyOfficeTextExtractor(string dataDirectory) =>
        _temporaryRoot = Path.Combine(dataDirectory, "Temp", "LegacyOfficeBinary");

    public string Extract(Stream stream, string fileName) =>
        ExtractAsync(stream, fileName, CancellationToken.None).GetAwaiter().GetResult();

    public string Extract(Stream stream, string fileName, CancellationToken cancellationToken) =>
        ExtractAsync(stream, fileName, cancellationToken).GetAwaiter().GetResult();

    public Task<string> ExtractAsync(Stream stream, string fileName, CancellationToken cancellationToken) =>
        ExtractBoundedAsync(stream, fileName, cancellationToken, MaximumOutputCharacters);

    public Task<string> ExtractPreviewAsync(Stream stream, string fileName, CancellationToken cancellationToken, int maximumOutputCharacters) =>
        ExtractBoundedAsync(stream, fileName, cancellationToken, maximumOutputCharacters);

    private async Task<string> ExtractBoundedAsync(Stream stream, string fileName, CancellationToken cancellationToken, int maximumOutputCharacters)
    {
        if (maximumOutputCharacters <= 0 || maximumOutputCharacters > MaximumOutputCharacters)
            throw new ArgumentOutOfRangeException(nameof(maximumOutputCharacters));
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("La extracción de Office binario antiguo usa LibreOffice de macOS.");
        var extension = Path.GetExtension(fileName);
        if (!SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("El formato Office binario no es compatible.");
        var office = FindLibreOffice() ?? throw new InvalidOperationException(
            "Para extraer archivos .xls, .xlt, .ppt, .pps o .pot hace falta tener LibreOffice instalado.");

        Directory.CreateDirectory(_temporaryRoot);
        if ((File.GetAttributes(_temporaryRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("La carpeta temporal de extracción no puede ser un enlace simbólico.");
        File.SetUnixFileMode(_temporaryRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var work = Path.Combine(_temporaryRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        File.SetUnixFileMode(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var inputDirectory = Path.Combine(work, "input");
        var outputDirectory = Path.Combine(work, "output");
        var profileDirectory = Path.Combine(work, "profile");
        Directory.CreateDirectory(inputDirectory);
        Directory.CreateDirectory(outputDirectory);
        Directory.CreateDirectory(profileDirectory);
        var safeName = "document" + extension.ToLowerInvariant();
        var inputPath = Path.Combine(inputDirectory, safeName);
        var outputExtension = extension.Equals(".xls", StringComparison.OrdinalIgnoreCase) || extension.Equals(".xlt", StringComparison.OrdinalIgnoreCase)
            ? ".xlsx" : ".pptx";
        var outputPath = Path.Combine(outputDirectory, "document" + outputExtension);

        try
        {
            await using (var target = new FileStream(inputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, options: FileOptions.Asynchronous))
            {
                await CopyLimitedAsync(stream, target, Math.Min(MaximumInputBytes, ExtractionLimits.TextBytes), cancellationToken).ConfigureAwait(false);
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.SetUnixFileMode(inputPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var start = new ProcessStartInfo(office)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false, false),
                StandardErrorEncoding = new UTF8Encoding(false, false),
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("-env:UserInstallation=" + new Uri(profileDirectory + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/'));
            start.ArgumentList.Add("--headless");
            start.ArgumentList.Add("--nologo");
            start.ArgumentList.Add("--nodefault");
            start.ArgumentList.Add("--nolockcheck");
            start.ArgumentList.Add("--norestore");
            start.ArgumentList.Add("--convert-to");
            start.ArgumentList.Add(outputExtension[1..]);
            start.ArgumentList.Add("--outdir");
            start.ArgumentList.Add(outputDirectory);
            start.ArgumentList.Add(inputPath);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar LibreOffice.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                var exitTask = process.WaitForExitAsync(timeout.Token);
                while (!exitTask.IsCompleted)
                {
                    if (File.Exists(outputPath) && new FileInfo(outputPath).Length > MaximumConvertedBytes)
                        throw new InvalidDataException("El documento convertido supera 250 MiB.");
                    await Task.WhenAny(exitTask, Task.Delay(200, timeout.Token)).ConfigureAwait(false);
                }
                await exitTask.ConfigureAwait(false);
                var output = outputTask.GetAwaiter().GetResult();
                var error = errorTask.GetAwaiter().GetResult();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("LibreOffice terminó con código " + process.ExitCode + ". " + CompactError(error, output));
                if (!File.Exists(outputPath))
                    throw new InvalidDataException("LibreOffice no generó una copia Open XML legible. " + CompactError(error, output));
                if (new FileInfo(outputPath).Length > MaximumConvertedBytes)
                    throw new InvalidDataException("El documento convertido supera 250 MiB.");

                var text = await Task.Run(() =>
                {
                    using var converted = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return new OpenXmlTextExtractor().ExtractBounded(converted, outputPath,
                        maximumOutputCharacters, MaximumExpandedXmlBytes, cancellationToken);
                }, cancellationToken).ConfigureAwait(false);
                if (text.Length > MaximumOutputCharacters)
                    throw new InvalidDataException("El texto extraído supera 100 millones de caracteres.");
                return text;
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                try { process.WaitForExit(2000); } catch (InvalidOperationException) { }
                try { _ = outputTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                try { _ = errorTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                if (timeout.IsCancellationRequested)
                    throw new TimeoutException("La conversión Office superó 45 segundos.");
                throw;
            }
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string? FindLibreOffice()
    {
        var candidates = new List<string>();
        var configured = Environment.GetEnvironmentVariable("ANAQUEL_MAC_SOFFICE");
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
        candidates.AddRange(new[]
        {
            "/Applications/LibreOffice.app/Contents/MacOS/soffice",
            "/opt/homebrew/bin/soffice",
            "/usr/local/bin/soffice",
            "/usr/bin/soffice",
        });
        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
            candidates.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => Path.Combine(directory, "soffice")));
        return candidates.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).FirstOrDefault(File.Exists);
    }

    private static string CompactError(string error, string output)
    {
        var detail = string.Join(" ", (error + " " + output).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return detail.Length <= 500 ? detail : detail[..500];
    }

    private static async Task CopyLimitedAsync(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Content exceeds {maxBytes / (1024 * 1024)} MB limit.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }
}
