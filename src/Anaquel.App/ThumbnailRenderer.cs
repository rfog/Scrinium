using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scrinium.Core;
using WPdf = Windows.Data.Pdf;

namespace Anaquel
{
    /// <summary>
    /// Thumbnails on Windows: the first page of a PDF with Windows.Data.Pdf (the same engine as the OCR and «Organizar páginas»), straight to JPEG, and
    /// pictures (images, ePub covers, the previews inside Office and OpenDocument files, comic pages) shrunk with WIC. Measured on 200 PDF of the user's bases: 71 ms the median, 1.4 s the slowest (a large scan), 17 KB each.
    /// </summary>
    internal sealed class ThumbnailRenderer : IThumbnailRenderer
    {
        public Task<byte[]> RenderPdfAsync(string path, int maxSide, CancellationToken ct) => RenderPdfPageAsync(path, 0, maxSide, ct);

        public static async Task<int> PageCountAsync(string path, CancellationToken ct)
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            return (int)(await WPdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false)).PageCount;
        }

        /// <param name="index">Zero-based; null is returned when there is no such page.</param>
        public static Task<byte[]> RenderPdfPageAsync(string path, int index, int maxSide, CancellationToken ct) =>
            WindowsPdf.DrawAsync(new PageDrawing(path, index) { MaxSide = maxSide, Jpeg = true }, ct);

        /// <summary>The turn (and mirror) the EXIF orientation of a photo asks for, or null when it is upright or says nothing.</summary>
        static Transform Orientation(BitmapFrame frame)
        {
            ushort value;
            try
            {
                var metadata = frame.Metadata as BitmapMetadata;
                var raw = metadata == null ? null : metadata.ContainsQuery("/app1/ifd/{ushort=274}") ? metadata.GetQuery("/app1/ifd/{ushort=274}")
                    : metadata.ContainsQuery("/ifd/{ushort=274}") ? metadata.GetQuery("/ifd/{ushort=274}") : null;
                if (raw == null) return null;
                value = Convert.ToUInt16(raw);
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException || ex is ArgumentException || ex is FormatException || ex is InvalidCastException)
            {
                return null;
            }
            switch (value)
            {
                case 2: return new ScaleTransform(-1, 1);
                case 3: return new RotateTransform(180);
                case 4: return new ScaleTransform(1, -1);
                case 5: return new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(270) } };
                case 6: return new RotateTransform(90);
                case 7: return new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(90) } };
                case 8: return new RotateTransform(270);
                default: return null;
            }
        }

        public byte[] ShrinkImage(byte[] image, int maxSide)
        {
            try
            {
                // Read the size first, so a large cover is decoded straight at thumbnail size (a 4000 px cover would otherwise take 60 MB)
                var frame = BitmapDecoder.Create(new MemoryStream(image), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.StreamSource = new MemoryStream(image);
                if (frame.PixelWidth >= frame.PixelHeight) { if (frame.PixelWidth > maxSide) bitmap.DecodePixelWidth = maxSide; }
                else if (frame.PixelHeight > maxSide) bitmap.DecodePixelHeight = maxSide;
                bitmap.EndInit();
                bitmap.Freeze();

                // JPEG has no transparency: a PNG cover with it is put on white, not on black. By hand, because drawing with WPF needs the
                // interface thread and this runs on any
                var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
                var pixels = new byte[stride * height];
                bgra.CopyPixels(pixels, stride, 0);
                var rgb = new byte[width * 3 * height];
                for (int i = 0, j = 0; i < pixels.Length; i += 4, j += 3)
                {
                    var alpha = pixels[i + 3];
                    rgb[j] = (byte)((pixels[i] * alpha + 255 * (255 - alpha)) / 255);
                    rgb[j + 1] = (byte)((pixels[i + 1] * alpha + 255 * (255 - alpha)) / 255);
                    rgb[j + 2] = (byte)((pixels[i + 2] * alpha + 255 * (255 - alpha)) / 255);
                }
                var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, rgb, width * 3);

                // Photos from a phone or a camera are stored sideways with an EXIF note of how to turn them; WIC does not apply it
                var turn = Orientation(frame);
                if (turn != null) { source = new TransformedBitmap(source, turn); source.Freeze(); }

                var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
                encoder.Frames.Add(BitmapFrame.Create(source));
                using (var output = new MemoryStream())
                {
                    encoder.Save(output);
                    return output.ToArray();
                }
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is FileFormatException || ex is ArgumentException || ex is InvalidOperationException || ex is OverflowException)
            {
                return null;
            }
        }
    }
}
