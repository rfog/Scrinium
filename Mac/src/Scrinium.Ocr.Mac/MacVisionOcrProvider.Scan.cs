using System.Globalization;
using System.Text.Json;
using Scrinium.Search.Scan;

namespace Anaquel.Mac;

/// <summary>The pictures of scanned pages, to rebuild them as MRC layers.</summary>
internal sealed partial class MacVisionOcrProvider
{
    private sealed class ScanSize
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public double Dpi { get; set; }
        public bool AsStored { get; set; } = true;
    }

    /// <summary>An image of a scanner folder, with the resolution its file says (0 = none).</summary>
    /// <param name="turns">Quarter turns as Vision gave them (<see cref="MacOcrPage.Rotation"/>).</param>
    /// <param name="asStored">It is the same way up as the dots of the file: its EXIF does not turn it.</param>
    internal ScanImage LoadScan(string path, int turns, CancellationToken ct, out bool asStored, int maxSide = MacScanPdf.MaxImageSide) =>
        LoadPixels(path, turns, new[] { FormattableString.Invariant($"--max-side={maxSide}") }, ct, out asStored);

    /// <param name="page">From 1.</param>
    /// <param name="width">Pixels of the page as displayed, before the turn.</param>
    internal ScanImage LoadPdfPage(string path, int page, int width, int turns, CancellationToken ct) =>
        LoadPixels(path, turns, new[] { FormattableString.Invariant($"--page={page}"), FormattableString.Invariant($"--width={width}") }, ct, out _);

    /// <summary>One page for each run of the helper: a whole book of uncompressed pages would not fit in the disk or in memory.</summary>
    private ScanImage LoadPixels(string path, int turns, string[] how, CancellationToken ct, out bool asStored)
    {
        EnsureReadableSources(new[] { path });
        var folder = Path.Combine(_dataDirectory, "Temp", "ScanPages");
        Directory.CreateDirectory(folder);
        var raw = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".rgb");
        try
        {
            var arguments = new List<string> { "--scan-pixels", path, raw, "--turns=" + (((turns % 4) + 4) % 4).ToString(CultureInfo.InvariantCulture) };
            arguments.AddRange(how);
            ScanSize? size = null;
            RunLinesAsync(arguments, line => size = JsonSerializer.Deserialize<ScanSize>(line, LineJson), ct).GetAwaiter().GetResult();
            var rgb = File.ReadAllBytes(raw);
            if (size is null || size.Width <= 0 || size.Height <= 0 || rgb.LongLength != (long)size.Width * size.Height * 3)
                throw new InvalidDataException("lectura incompleta de " + Path.GetFileName(path));
            asStored = size.AsStored;
            return new ScanImage { Rgb = rgb, Width = size.Width, Height = size.Height, Dpi = size.Dpi };
        }
        finally { try { File.Delete(raw); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
}
