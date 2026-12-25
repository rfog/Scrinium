using PdfSharp.Drawing;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using System.Text;

namespace Anaquel.Mac;

internal static partial class MacSearchablePdfWriter
{
    /// <summary>Test aid: draws the text layer in red and visible, to check by eye where each line lands.</summary>
    internal static bool DebugVisibleText;

    static MacSearchablePdfWriter()
    {
        Scrinium.Ocr.SystemFonts.Use();
    }

    /// <summary>PDFsharp has no fonts of its own on the Mac: for whoever writes with it without going through here.</summary>
    internal static void EnsureFonts() { }

    /// <summary>
    /// A PDF with a password gets its text here and keeps the password and its pages; the others are made by <see cref="Scrinium.Ocr.OcrProcess"/>, which writes no protected files.
    /// </summary>
    public static int WriteProtected(string source, string destination, MacOcrDocument ocr, string password, CancellationToken cancellationToken)
    {
        var temporary = Scrinium.Search.WorkFile.NewPath(".pdf"); // never in the Inbox, which is on view and synchronised
        string? rebuilt = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = OpenForModify(source, password, temporary, out rebuilt);
            var pages = Math.Min(document.PageCount, ocr.Pages.Count);
            if (pages == 0) throw new InvalidDataException("El OCR no devolvió páginas para el PDF.");
            var isScan = Scrinium.Search.Scan.ScannedPdf.OnlyScannedPages(document);
            for (var i = 0; i < pages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A page read turned (scanned sideways or upside down) is shown upright in the new PDF (Anaquel 1.24.4): Vision
                // turned the image counter-clockwise and /Rotate is clockwise. Changed before drawing, so the text layer
                // goes where the words are in the page as now shown.
                var page = document.Pages[i];
                var visible = isScan ? 0 : Scrinium.Search.Scan.ScannedPdf.VisibleLetters(page);
                var turns = ((ocr.Pages[i]?.Rotation ?? 0) % 4 + 4) % 4;
                var shown = ((page.Rotate + 360 - 90 * turns) % 360 + 360) % 360;
                // PDFsharp draws in the stored (unturned) page whatever /Rotate says: draw there with Rotate 0 and map each line
                // from the page as shown, then put the rotation back
                page.Rotate = 0;
                page.Orientation = PdfSharp.PageOrientation.Portrait;
                if (ocr.Pages[i]?.Lines.Count > 0 && Scrinium.Search.Scan.ScannedPdf.KeepsItsText(visible, string.Concat(ocr.Pages[i].Lines.Select(line => line.Text))))
                {
                    page.Rotate = shown; // a PDF made by a program already has its text
                    continue;
                }
                if (ocr.Pages[i]?.Lines.Count > 0 && (isScan || Scrinium.Search.Scan.ScannedPdf.ShowsOnlyPictures(page))) Scrinium.Search.Scan.ScannedPdf.RemoveHiddenText(page); // of an earlier OCR: the new one takes its place
                var originalContentLength = page.Contents.CreateSingleContent().Stream.UnfilteredValue.Length;
                using (var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
                    DrawTextLayer(graphics, ocr.Pages[i], page.MediaBox.Width, page.MediaBox.Height, shown);
                page.Rotate = shown;
                if (ocr.Pages[i]?.Lines.Count > 0 && !DebugVisibleText)
                    MakeAppendedTextInvisible(page, originalContentLength);
            }
            document.SecuritySettings.UserPassword = password;
            document.SecuritySettings.OwnerPassword = password;
            cancellationToken.ThrowIfCancellationRequested();
            Scrinium.Search.PdfPages.DropOddInfoEntries(document); // a /Title that is not text would make the save fail
            document.Save(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            Scrinium.Search.WorkFile.Publish(temporary, destination);
            return pages;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
            try { if (rebuilt is not null && File.Exists(rebuilt)) File.Delete(rebuilt); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Opens the PDF for adding the text layer. Some PDFs cannot be opened for modification (PDFsharp breaks on a damaged trailer /Info) but their
    /// pages import fine: then it works on a rebuilt copy of the pages, next to <paramref name="temporary"/>, returned in <paramref name="rebuilt"/>.
    /// </summary>
    static PdfDocument OpenForModify(string source, string? password, string temporary, out string? rebuilt)
    {
        rebuilt = null;
        try
        {
            return string.IsNullOrEmpty(password)
                ? PdfReader.Open(source, PdfDocumentOpenMode.Modify)
                : PdfReader.Open(source, password, PdfDocumentOpenMode.Modify);
        }
        catch (PdfReaderException) when (!string.IsNullOrEmpty(password))
        {
            // Already read with it, so it opens the document: what it does not do is let it be changed
            throw new InvalidOperationException("esa contraseña abre el PDF, pero no deja cambiarlo; hace falta la de permisos (la del propietario).");
        }
        catch (InvalidOperationException)
        {
            rebuilt = temporary + ".rebuilt.pdf";
            var pageCount = Scrinium.Search.PdfPages.Inspect(source, password ?? string.Empty).PageCount;
            Scrinium.Search.PdfPages.Extract(source, Enumerable.Range(1, pageCount), rebuilt, password ?? string.Empty);
            return string.IsNullOrEmpty(password)
                ? PdfReader.Open(rebuilt, PdfDocumentOpenMode.Modify)
                : PdfReader.Open(rebuilt, password, PdfDocumentOpenMode.Modify);
        }
    }

    private static void MakeAppendedTextInvisible(PdfPage page, int originalContentLength)
    {
        var content = page.Contents.CreateSingleContent();
        var stream = content.Stream;
        var bytes = stream.UnfilteredValue;
        if (originalContentLength < 0 || originalContentLength > bytes.Length)
            throw new InvalidDataException("No se pudo delimitar la capa OCR del PDF.");

        var prefix = Encoding.Latin1.GetString(bytes, 0, originalContentLength);
        var appended = Encoding.Latin1.GetString(bytes, originalContentLength, bytes.Length - originalContentLength);
        var invisible = new StringBuilder(appended.Length + 32);
        var position = 0;
        var count = 0;
        while (position < appended.Length)
        {
            var textStart = appended.IndexOf("BT", position, StringComparison.Ordinal);
            if (textStart < 0) { invisible.Append(appended, position, appended.Length - position); break; }
            invisible.Append(appended, position, textStart - position).Append("BT\n3 Tr");
            position = textStart + 2;
            count++;
        }
        // Some scanned pages are intentionally blank or produce no usable OCR
        // glyphs. Keep the source page and its appended empty graphics state;
        // only pages that actually contain OCR text need the invisible render
        // mode applied.
        if (count == 0) return;
        var modified = Encoding.Latin1.GetBytes(prefix + invisible);
        page.Contents.ReplaceContent(ContentReader.ReadContent(modified));
    }

    /// <param name="pageWidth">Width of the stored page (unturned), in points.</param>
    /// <param name="rotate">The page's /Rotate (clockwise): the OCR saw the page turned that way.</param>
    private static void DrawTextLayer(XGraphics graphics, MacOcrPage? page, double pageWidth, double pageHeight, int rotate = 0)
    {
        if (page is null || page.PixelWidth <= 0 || page.PixelHeight <= 0) return;
        rotate = ((rotate % 360) + 360) % 360;
        var sideways = rotate is 90 or 270;
        var shownWidth = sideways ? pageHeight : pageWidth;
        var shownHeight = sideways ? pageWidth : pageHeight;
        var scaleX = shownWidth / page.PixelWidth;
        var scaleY = shownHeight / page.PixelHeight;
        var invisible = new XSolidBrush(DebugVisibleText ? XColor.FromArgb(160, 220, 0, 0) : XColor.FromArgb(0, 0, 0, 0));
        foreach (var line in page.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text) || line.Width <= 0 || line.Height <= 0) continue;
            var x = Math.Clamp(line.X * scaleX, 0, shownWidth);
            var y = Math.Clamp(line.Y * scaleY, 0, shownHeight);
            var width = Math.Min(line.Width * scaleX, shownWidth - x);
            var height = Math.Min(line.Height * scaleY, shownHeight - y);
            var fontSize = Math.Clamp(height * 0.82, 2, 96);
            var font = new XFont("Arial", fontSize, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
            var naturalWidth = graphics.MeasureString(line.Text, font).Width;
            if (naturalWidth <= 0) continue;
            var state = graphics.Save();
            // Where the top-left corner of the line, as shown, lies on the stored page; the line runs turned back by /Rotate
            var (storedX, storedY) = rotate switch
            {
                90 => (y, pageHeight - x),
                180 => (pageWidth - x, pageHeight - y),
                270 => (pageWidth - y, x),
                _ => (x, y),
            };
            graphics.TranslateTransform(storedX, storedY);
            if (rotate != 0) graphics.RotateTransform(-rotate);
            graphics.ScaleTransform(Math.Clamp(width / naturalWidth, 0.1, 10), 1);
            graphics.DrawString(line.Text + " ", font, invisible, 0, 0, XStringFormats.TopLeft);
            graphics.Restore(state);
        }
    }
}
