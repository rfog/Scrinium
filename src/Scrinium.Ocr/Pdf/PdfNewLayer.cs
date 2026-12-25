using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Scrinium.Search.Extraction;

namespace Scrinium.Core
{
    /// <summary>What was done to the text of a PDF.</summary>
    internal sealed class NewTextLayer
    {
        public int Pages { get; set; }
        public int Changed { get; set; }

        /// <summary>The whole text before and after.</summary>
        public TextScore Before { get; set; }
        public TextScore After { get; set; }

        /// <summary>Hash of the PDF it was made from.</summary>
        public string SourceHash { get; set; }

        public static NewTextLayer Of(IReadOnlyCollection<PdfPageTexts> pages, ICollection<int> changed) => new NewTextLayer
        {
            Pages = pages.Count, Changed = changed.Count,
            Before = TextScore.Of(string.Join("\n", pages.Select(p => p.Current))),
            After = TextScore.Of(string.Join("\n", pages.Select(p => changed.Contains(p.Page) ? p.Ours : p.Current))),
        };
    }

    /// <summary>The rules and checks for putting our text in a PDF that do not depend on the OCR of each system (OcrService.Layer.cs on Windows, MacPdfTexts on the Mac).</summary>
    internal static class PdfNewLayer
    {
        /// <summary>Share of the small squares of a page that may look different after changing its text.</summary>
        public const double SameLook = 0.0001;

        /// <summary>Throws when the PDF must not be changed.</summary>
        public static void EnsureCanChange(string source)
        {
            var about = Scrinium.Search.PdfPages.Inspect(source);
            if (about.Signed) throw new InvalidOperationException("está firmado y al cambiarlo se perdería la firma");
            if (about.IsEncrypted || about.NeedsPassword || IsEncrypted(source)) throw new InvalidOperationException("está protegido con contraseña");
            if (about.ReadOnly) throw new InvalidOperationException("es de solo lectura");
        }

        /// <summary>PDFsharp says no when the password is only for changing it, and then cannot read what the pages have.</summary>
        static bool IsEncrypted(string source)
        {
            using (var document = UglyToad.PdfPig.PdfDocument.Open(source)) return document.IsEncrypted;
        }

        /// <summary>Our text goes where it is better, and where there was none if what we read looks like writing.</summary>
        public static bool TakeOurs(PdfPageTexts page)
        {
            if (page.Verdict != null) return page.Verdict == PdfTextVerdict.OursBetter;
            var ours = TextScore.Of(page.Ours);
            return TextScore.Of(page.Current).Words == 0 && ours.Words >= 3 && ours.WellFormed >= 0.7;
        }

        /// <summary>Takes the old text nobody sees out of the page. Null when done; otherwise why the page stays as it was.</summary>
        public static string RemoveOld(PdfPage page, string current)
        {
            var layer = PdfTextLayer.Of(page);
            if (layer.Locked) return layer.Problem;
            // Letters that are seen stay, and so would their bad text beside ours
            if (layer.Visible * 10 > layer.Visible + layer.Hidden && TextScore.Of(current).Words > 0) return "su texto son letras visibles, no una capa de OCR";
            layer.Remove();
            return null;
        }

        public static string NothingChanged(ICollection<string> reasons) =>
            reasons.Count > 0 ? "no se puede cambiar su texto: " + string.Join("; ", reasons) : "leído entero, nuestro texto no es mejor en ninguna página";

        /// <summary>The part of the sheet that is seen: the CropBox, within the MediaBox.</summary>
        public static PdfRectangle SeenBox(PdfPage page)
        {
            PdfRectangle media = page.MediaBox, crop = page.Elements.GetRectangle("/CropBox");
            if (crop == null || crop.IsEmpty) return media;
            double x1 = Math.Max(media.X1, crop.X1), y1 = Math.Max(media.Y1, crop.Y1), x2 = Math.Min(media.X2, crop.X2), y2 = Math.Min(media.Y2, crop.Y2);
            return x2 - x1 < 1 || y2 - y1 < 1 ? media : new PdfRectangle(new XPoint(x1, y1), new XPoint(x2, y2));
        }

        /// <summary>What a PDF has besides its pages' content, to see that nothing is lost.</summary>
        public static string Extras(PdfDocument document)
        {
            var catalog = document.Internals.Catalog.Elements;
            var parts = new List<string> { document.PageCount + " páginas" };
            foreach (var key in new[] { "/AcroForm", "/Names", "/Dests", "/PageLabels", "/StructTreeRoot" }) if (catalog.ContainsKey(key)) parts.Add(key);
            parts.Add(Bookmarks(catalog.GetDictionary("/Outlines"), 0) + " marcadores");
            foreach (var page in document.Pages)
                parts.Add((page.Elements.GetArray("/Annots")?.Elements.Count ?? 0) + "a" + page.Rotate + "/" + page.MediaBox.Width.ToString("0") + "x" + page.MediaBox.Height.ToString("0"));
            return string.Join(" ", parts);
        }

        static int Bookmarks(PdfDictionary parent, int depth)
        {
            var count = 0;
            for (var item = parent?.Elements.GetDictionary("/First"); item != null && count < 100000 && depth < 50; item = item.Elements.GetDictionary("/Next")) count += 1 + Bookmarks(item, depth + 1);
            return count;
        }

        /// <summary>The copy has everything the original had and, in each page, the words it should. How it looks is for each system to check.</summary>
        public static void CheckContents(string target, IReadOnlyList<PdfPageTexts> pages, ICollection<int> changed, string extras, CancellationToken ct)
        {
            using (var document = PdfReader.Open(target, PdfDocumentOpenMode.Import))
                if (Extras(document) != extras) throw new InvalidOperationException("el PDF nuevo perdía algo (páginas, marcadores o notas)");

            string bad = null;
            PdfPageText.Read(target, pages.Select(p => p.Page).ToList(), (i, text, _) =>
            {
                int got = TextScore.Of(text).Words, wanted = TextScore.Of(changed.Contains(pages[i].Page) ? pages[i].Ours : pages[i].Current).Words;
                if (Math.Abs(got - wanted) > Math.Max(5, wanted * 0.2)) bad ??= "el texto de la página " + pages[i].Page + " no quedaba bien (" + got + " palabras en vez de " + wanted + ")";
            }, ct);
            if (bad != null) throw new InvalidOperationException(bad);
        }

        /// <summary>
        /// The share of small squares that differ clearly between two drawings of the same size, in RGB. Squares and not dots: PDFsharp rounds the size of a page,
        /// which moves its picture by less than a dot and changes the edges of everything a little.
        /// </summary>
        public static double Different(byte[] a, byte[] b, int width, int height)
        {
            const int side = 4;
            int across = width / side, down = height / side, different = 0;
            for (var row = 0; row < down; row++)
                for (var column = 0; column < across; column++)
                {
                    var apart = 0.0;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var sum = 0;
                        for (var r = 0; r < side; r++)
                            for (var c = 0; c < side; c++)
                            {
                                var i = ((row * side + r) * width + column * side + c) * 3 + channel;
                                sum += a[i] - b[i];
                            }
                        apart += Math.Abs(sum) / (double)(side * side);
                    }
                    if (apart > 75) different++;
                }
            return different / (double)Math.Max(1, across * down);
        }
    }
}
