using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Anaquel.Mac;

internal static partial class MacSearchablePdfWriter
{
    /// <summary>
    /// A copy of the PDF with our text only in the pages where it is better; everything else stays. Returns the pages changed and what the PDF had besides them,
    /// to check the copy (<see cref="PdfNewLayer"/>). Throws when no page can be improved.
    /// </summary>
    public static (HashSet<int> Changed, string Extras) WriteNewLayer(string source, string target, IReadOnlyList<PdfPageTexts> pages,
        IReadOnlyDictionary<int, MacPageReading> readings, CancellationToken ct)
    {
        PdfDocument document;
        try { document = PdfReader.Open(source, PdfDocumentOpenMode.Modify); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidOperationException("no se puede modificar (¿está dañado?): " + ex.Message); }
        using (document)
        {
            if (document.PageCount != pages.Count) throw new InvalidOperationException("no se leen bien todas sus páginas");
            var extras = PdfNewLayer.Extras(document);
            var changed = new HashSet<int>();
            var reasons = new HashSet<string>();
            foreach (var page in pages)
            {
                ct.ThrowIfCancellationRequested();
                if (!readings.TryGetValue(page.Page, out var read) || read.PixelWidth <= 0 || !PdfNewLayer.TakeOurs(page)) continue;
                var stored = document.Pages[page.Page - 1];
                if (PdfNewLayer.RemoveOld(stored, page.Current) is { } reason) { reasons.Add(reason); continue; }
                using (var graphics = XGraphics.FromPdfPage(stored, DebugVisibleText ? XGraphicsPdfPageOptions.Append : XGraphicsPdfPageOptions.Prepend))
                    DrawLines(graphics, stored, read);
                changed.Add(page.Page);
            }
            if (changed.Count == 0) throw new InvalidOperationException(PdfNewLayer.NothingChanged(reasons));
            Scrinium.Search.PdfPages.DropOddInfoEntries(document);
            document.Save(target);
            return (changed, extras);
        }
    }

    /// <summary>
    /// Writes the lines with fully transparent ink, each stretched to the width of its box. The page itself is not turned: a line is moved to where that place
    /// is in the stored sheet and written turned back, so it reads along the print.
    /// </summary>
    private static void DrawLines(XGraphics graphics, PdfPage page, MacPageReading read)
    {
        var ink = new XSolidBrush(DebugVisibleText ? XColor.FromArgb(160, 220, 0, 0) : XColor.FromArgb(0, 0, 0, 0));
        // Vision turned the picture counter-clockwise and /Rotate is clockwise
        var rotate = ((page.Rotate - 90 * read.Rotation) % 360 + 360) % 360;
        var seen = PdfNewLayer.SeenBox(page);
        var points = (rotate is 90 or 270 ? seen.Height : seen.Width) / read.PixelWidth;
        var fonts = new Dictionary<int, XFont>();
        foreach (var line in read.Lines)
        {
            double w = line.Width * points, h = line.Height * points;
            if (w <= 0 || h <= 0 || string.IsNullOrWhiteSpace(line.Text)) continue;
            var half = (int)Math.Round(Math.Clamp(h * 0.82, 2, 200) * 2); // half-point steps, so fonts are reused
            if (!fonts.TryGetValue(half, out var font)) fonts[half] = font = new XFont("Arial", half / 2.0, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
            var natural = graphics.MeasureString(line.Text, font).Width;
            if (natural <= 0) continue;

            // Top-left corner of the line in the page as it reads, then in the stored one
            double x = line.X * points, y = line.Y * points;
            var (left, top) = rotate switch
            {
                90 => (y, seen.Height - x),
                180 => (seen.Width - x, seen.Height - y),
                270 => (seen.Width - y, x),
                _ => (x, y),
            };
            // PDFsharp flips y with the height it gives the page, which for one opened turned 90/270 is the displayed one, and starts at the corner of the sheet
            var state = graphics.Save();
            graphics.TranslateTransform(seen.X1 + left, graphics.PageSize.Height - seen.Y2 + top);
            if (rotate != 0) graphics.RotateTransform(-rotate);
            graphics.ScaleTransform(Math.Clamp(w / natural, 0.1, 10), 1);
            graphics.DrawString(line.Text + " ", font, ink, 0, 0, XStringFormats.TopLeft);
            graphics.Restore(state);
        }
    }
}
