using PdfSharp.Drawing;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr
{
    /// <summary>The invisible text of a page whose look does not change.</summary>
    internal static class HiddenText
    {
        /// <summary>Only for checking by eye that the words land on the print: makes the otherwise invisible text red.</summary>
        internal static bool DebugVisible = false;

        /// <summary>
        /// Writes every recognised word with fully transparent ink, stretched to the width of its box so selecting it matches the print.
        /// The boxes are in pixels of the page as displayed. A page with /Rotate 90, 180 or 270 stores its content unturned, so each word is moved to
        /// where that place is in the stored page and written turned back by the same angle: displayed, it reads upright over the print.
        /// </summary>
        /// <param name="rotate">The page's /Rotate (0, 90, 180, 270).</param>
        /// <param name="pageWidth">Stored (unturned) size in points of the part of the page that is seen; only needed when rotate is not 0.</param>
        /// <param name="left">Where that part starts in the stored page, from its left edge and (top) from the bottom one to its upper edge; 0 when it is the whole page.</param>
        public static void Draw(XGraphics gfx, IEnumerable<ScanWord> words, double pointsPerPixel, int rotate = 0, double pageWidth = 0, double pageHeight = 0, double left = 0, double top = 0)
        {
            var ink = new XSolidBrush(DebugVisible ? XColor.FromArgb(255, 255, 0, 0) : XColor.FromArgb(0, 0, 0, 0));
            var fonts = new Dictionary<int, XFont>();
            foreach (var word in words)
            {
                var w = word.Width * pointsPerPixel;
                var h = word.Height * pointsPerPixel;
                if (w <= 0 || h <= 0 || string.IsNullOrWhiteSpace(word.Text)) continue;

                var size = Math.Max(2.0, Math.Round(h * 0.85 * 2) / 2); // half-point steps, so fonts are reused
                var key = (int)(size * 2);
                if (!fonts.TryGetValue(key, out var font))
                    fonts[key] = font = new XFont("Arial", size, XFontStyleEx.Regular, new XPdfFontOptions(PdfSharp.Pdf.PdfFontEncoding.Unicode));

                var natural = gfx.MeasureString(word.Text, font).Width;
                if (natural <= 0) continue;
                var stretch = Math.Max(0.1, Math.Min(10.0, w / natural));

                // Top-left corner of the box in the displayed page, then in the stored one
                double xd = word.X * pointsPerPixel, yd = word.Y * pointsPerPixel, xu = xd, yu = yd;
                if (rotate == 90) { xu = yd; yu = pageHeight - xd; }
                else if (rotate == 180) { xu = pageWidth - xd; yu = pageHeight - yd; }
                else if (rotate == 270) { xu = pageWidth - yd; yu = xd; }
                // PDFsharp sizes the drawing surface of a page that was opened turned 90/270 by its DISPLAYED size (it reports 178x300 for a stored 300x178 sheet)
                // and flips y with that height, so what is drawn lands off by the difference. That size comes from the /Rotate the page had when it was opened,
                // not the one set since (a sideways page turned upright still reports the swapped size), so compare with the stored height instead of using the angle
                if (pageHeight > 0) { yu += gfx.PageSize.Height - (top > 0 ? top : pageHeight); xu += left; }

                var state = gfx.Save();
                gfx.TranslateTransform(xu, yu);
                if (rotate != 0) gfx.RotateTransform(-rotate);
                gfx.ScaleTransform(stretch, 1);
                gfx.DrawString(word.Text + " ", font, ink, 0, 0, XStringFormats.TopLeft); // the space keeps extractors from gluing words together
                gfx.Restore(state);
            }
        }
    }
}
