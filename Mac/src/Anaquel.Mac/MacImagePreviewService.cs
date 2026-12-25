using System.Net;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;

namespace Anaquel.Mac;

internal static class MacImagePreviewService
{
    public const long MaximumSourceBytes = 256L * 1024 * 1024;
    public const long MaximumPdfSourceBytes = 10L * 1024 * 1024;
    public const int MaximumPreviewDimension = 1600;
    private const long MaximumConvertedBytes = 20L * 1024 * 1024;
    private static readonly TimeSpan ConversionTimeout = TimeSpan.FromSeconds(15);

    public static bool SupportsPath(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".heic" or ".heif" or ".svg";

    public static Bitmap Load(string path, string temporaryDirectory)
        => Load(path, temporaryDirectory, CancellationToken.None);

    public static Bitmap Load(string path, string temporaryDirectory, CancellationToken cancellationToken)
        => LoadWithReadPolicy(path, temporaryDirectory, cancellationToken, null);

    internal static Bitmap LoadWithReadPolicy(string path, string temporaryDirectory, CancellationToken cancellationToken,
        Func<string, bool>? canReadSource)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportsPath(path)) throw new NotSupportedException("El formato de imagen no está admitido para vista previa.");
        EnsureReadable(path, canReadSource);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("La imagen ya no existe.", path);
        if (info.Length > MaximumSourceBytes)
            throw new InvalidDataException("La imagen supera el límite de 30 MB y se omite la vista previa.");

        using var converted = NeedsImageIo(path) ? ConvertForPreview(path, temporaryDirectory, MaximumPreviewDimension, cancellationToken, canReadSource) : null;
        cancellationToken.ThrowIfCancellationRequested();
        if (converted is null) EnsureReadable(path, canReadSource);
        using var stream = new FileStream(converted?.Path ?? path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoded = Bitmap.DecodeToWidth(stream, MaximumPreviewDimension, BitmapInterpolationMode.HighQuality);
        var maxDimension = Math.Max(decoded.PixelSize.Width, decoded.PixelSize.Height);
        if (maxDimension <= MaximumPreviewDimension) return decoded;

        var ratio = (double)MaximumPreviewDimension / maxDimension;
        var size = new PixelSize(
            Math.Max(1, (int)Math.Round(decoded.PixelSize.Width * ratio)),
            Math.Max(1, (int)Math.Round(decoded.PixelSize.Height * ratio)));
        var scaled = decoded.CreateScaledBitmap(size, BitmapInterpolationMode.HighQuality);
        decoded.Dispose();
        return scaled;
    }

    public static string BuildPdfBody(string path, string temporaryDirectory)
        => BuildPdfBodyWithReadPolicy(path, temporaryDirectory, null);

    internal static string BuildPdfBodyWithReadPolicy(string path, string temporaryDirectory, Func<string, bool>? canReadSource)
    {
        if (!SupportsPath(path)) throw new NotSupportedException("El formato de imagen no está admitido para crear PDF.");
        EnsureReadable(path, canReadSource);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("La imagen ya no existe.", path);
        if (info.Length > MaximumPdfSourceBytes)
            throw new InvalidDataException("La imagen supera el límite de 10 MB para crear un PDF.");
        using var converted = NeedsImageIo(path) ? ConvertForPreview(path, temporaryDirectory, MaximumPreviewDimension, CancellationToken.None, canReadSource) : null;
        var sourcePath = converted?.Path ?? path;
        var mediaType = converted is not null ? "image/png" : Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            _ => throw new NotSupportedException("El formato de imagen no está admitido para crear PDF."),
        };
        if (converted is null) EnsureReadable(path, canReadSource);
        var bytes = File.ReadAllBytes(sourcePath);
        if (bytes.LongLength > (converted is null ? MaximumPdfSourceBytes : MaximumConvertedBytes))
            throw new InvalidDataException("La imagen convertida supera el límite permitido para crear un PDF.");
        var encoded = Convert.ToBase64String(bytes);
        return $"<figure><img alt=\"{WebUtility.HtmlEncode(Path.GetFileName(path))}\" src=\"data:{mediaType};base64,{encoded}\"></figure>";
    }

    private static bool NeedsImageIo(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".tif" or ".tiff" or ".heic" or ".heif" or ".svg";

    private static TemporaryImage ConvertForPreview(string path, string temporaryDirectory, int maximumDimension,
        CancellationToken cancellationToken, Func<string, bool>? canReadSource)
    {
        if (!MacSvgPreviewService.SupportsPath(path))
            return ConvertToPng(path, temporaryDirectory, maximumDimension, cancellationToken, "/usr/bin/sips", canReadSource);

        var sanitized = MacSvgPreviewService.CreateSanitizedCopy(path, temporaryDirectory, cancellationToken, canReadSource);
        try { return ConvertToPng(sanitized, temporaryDirectory, maximumDimension, cancellationToken, "/usr/bin/sips"); }
        finally
        {
            try { File.Delete(sanitized); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static TemporaryImage ConvertToPng(string path, string temporaryDirectory, int maximumDimension,
        CancellationToken cancellationToken, string imageIoExecutable) =>
        ConvertToPng(path, temporaryDirectory, maximumDimension, cancellationToken, imageIoExecutable, null);

    private static TemporaryImage ConvertToPng(string path, string temporaryDirectory, int maximumDimension,
        CancellationToken cancellationToken, string imageIoExecutable, Func<string, bool>? canReadSource)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureReadable(path, canReadSource);
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("La conversión de TIFF requiere ImageIO de macOS.");
        var folder = Path.GetFullPath(temporaryDirectory);
        Directory.CreateDirectory(folder);
        var output = Path.Combine(folder, "image-preview-" + Guid.NewGuid().ToString("N") + ".png");
        var start = new ProcessStartInfo(imageIoExecutable) { UseShellExecute = false };
        start.ArgumentList.Add("-s");
        start.ArgumentList.Add("format");
        start.ArgumentList.Add("png");
        start.ArgumentList.Add("-Z");
        start.ArgumentList.Add(maximumDimension.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(path);
        start.ArgumentList.Add("--out");
        start.ArgumentList.Add(output);
        using var process = new Process { StartInfo = start };
        try
        {
            EnsureReadable(path, canReadSource);
            if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar ImageIO para convertir la imagen.");
            try
            {
                process.WaitForExitAsync(cancellationToken).WaitAsync(ConversionTimeout).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                TerminateAndReap(process);
                throw new TimeoutException("La conversión de la imagen superó 15 segundos.");
            }
            catch (OperationCanceledException) { TerminateAndReap(process); throw; }
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new InvalidDataException("ImageIO no pudo convertir la imagen TIFF.");
            var length = new FileInfo(output).Length;
            if (length <= 0 || length > MaximumConvertedBytes)
                throw new InvalidDataException("La imagen convertida supera el límite de 20 MB.");
            return new TemporaryImage(output);
        }
        catch
        {
            try { File.Delete(output); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void EnsureReadable(string path, Func<string, bool>? canReadSource)
    {
        if (canReadSource is not null && !canReadSource(path))
            throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}».");
    }

    private static void TerminateAndReap(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        try { process.WaitForExit(2_000); } catch (InvalidOperationException) { }
    }

    private sealed class TemporaryImage(string path) : IDisposable
    {
        public string Path { get; } = path;
        public void Dispose()
        {
            try { File.Delete(Path); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
