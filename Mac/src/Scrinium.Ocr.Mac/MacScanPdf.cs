using Scrinium.Search.Scan;
using SkiaSharp;

namespace Anaquel.Mac;

/// <summary>What the Mac puts in the making of scanned pages as MRC layers: the JPEG encoder.</summary>
internal static class MacScanPdf
{
    /// <summary>Longest side of a page picture, as on Windows.</summary>
    public const int MaxImageSide = 4000;

    internal static readonly IScanCodec Jpeg = new SkiaJpegCodec();

    /// <summary>JPEG with the encoder of Skia, which Avalonia already brings.</summary>
    private sealed class SkiaJpegCodec : IScanCodec
    {
        public byte[] EncodeJpeg(byte[] rgb, int width, int height, bool gray, int quality)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, gray ? SKColorType.Gray8 : SKColorType.Rgba8888, SKAlphaType.Opaque));
            var row = new byte[bitmap.RowBytes];
            for (var y = 0; y < height; y++)
            {
                var from = y * width * 3;
                for (var x = 0; x < width; x++, from += 3)
                {
                    byte r = rgb[from], g = rgb[from + 1], b = rgb[from + 2];
                    if (gray) { row[x] = (byte)((299 * r + 587 * g + 114 * b) / 1000); continue; }
                    row[x * 4] = r; row[x * 4 + 1] = g; row[x * 4 + 2] = b; row[x * 4 + 3] = 255;
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, bitmap.GetPixels() + y * bitmap.RowBytes, row.Length);
            }
            using var pixels = bitmap.PeekPixels();
            using var data = pixels.Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore))
                ?? throw new InvalidOperationException("no se pudo comprimir la imagen de una página");
            return data.ToArray();
        }
    }
}
