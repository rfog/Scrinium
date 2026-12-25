using System;
using System.Collections.Generic;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;
using Scrinium.Search.Extraction;

namespace Scrinium.Search.Scan
{
    /// <summary>
    /// Tells a PDF that is only scanned pictures (a letter scanned or photographed) from any other, and at which resolution to render its pages so they
    /// can be rebuilt as MRC pages (see MrcBuilder). Shared by «OCR a PDF» on Windows and «ocr FILE --pdf» on Linux.
    /// </summary>
    public static class ScannedPdf
    {
        /// <summary>Scans below this are rendered up to it before the 1-bit mask is made: at the 150-200 dpi of a phone or a quick scan its letters come out jagged.</summary>
        public const double MinDpi = 300;

        /// <summary>
        /// True when every page is only scanned pictures, with or without the hidden text of an earlier OCR, and the document has nothing a rebuild would
        /// lose (bookmarks, forms, links or notes on the pages). Anything that cannot be read counts as «not a scan».
        /// </summary>
        public static bool OnlyScannedPages(PdfDocument document) => WhyNotAScan(document) == null;

        /// <summary>What keeps a PDF from being rebuilt as scanned pages, in words for the user; null when it is one.</summary>
        public static string WhyNotAScan(PdfDocument document)
        {
            try
            {
                if (document.PageCount == 0) return "no tiene páginas";
                if (HasBookmarks(document)) return "tiene marcadores";
                if (HasForm(document)) return "tiene un formulario";
                for (var i = 0; i < document.PageCount; i++)
                {
                    var reason = WhyNotAScan(document.Pages[i]);
                    if (reason != null) return "la página " + (i + 1) + " " + reason;
                }
                return null;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return "no se pudo examinar"; }
        }

        /// <summary>What keeps one page from being rebuilt, to go after «la página 3»; null when it is only scanned pictures.</summary>
        public static string WhyNotAScan(PdfPage page)
        {
            try
            {
                var annots = page.Elements.GetArray("/Annots");
                if (annots != null && annots.Elements.Count > 0) return "tiene enlaces o notas";
                return new PageLook(page).OnlyPictures() ? null : "no es solo una imagen escaneada";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return "no se pudo examinar"; }
        }

        /// <summary>Nothing but scanned pictures is seen in it, whatever links or notes it has over them: any text in it is the hidden one of an earlier OCR.</summary>
        public static bool ShowsOnlyPictures(PdfPage page)
        {
            try { return new PageLook(page).OnlyPictures(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return false; }
        }

        /// <summary>
        /// About how many letters the page writes itself, seen by whoever reads it: a PDF made by a program, or a stamp on a scan. In some fonts each one counts twice.
        /// </summary>
        public static int VisibleLetters(PdfPage page)
        {
            try { return new PageLook(page).VisibleLetters(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return 0; }
        }

        /// <summary>
        /// What was read in a page is mostly the text it shows itself (<see cref="VisibleLetters"/>): it stays with that one, since with both every word would be found and
        /// copied twice. A stamp or a footer on a scan is much less than what is read.
        /// </summary>
        public static bool KeepsItsText(int visibleLetters, string read) => visibleLetters > 0 && visibleLetters >= read.Count(c => !char.IsWhiteSpace(c)) * 0.5;

        /// <summary>
        /// Takes the hidden text of an earlier OCR out of a page, before a new one is written: with both, every word was found, copied and summarised twice.
        /// </summary>
        /// <param name="scanned">The page is of a scan (<see cref="ShowsOnlyPictures"/>), so all its text is hidden.</param>
        public static void RemoveHiddenText(PdfPage page, bool scanned = true)
        {
            var layer = PdfTextLayer.Of(page);
            if (!layer.Locked && (layer.Visible == 0 || !scanned)) { layer.Remove(); return; }
            if (!scanned) return;
            var content = ContentReader.ReadContent(page);
            // PDFsharp writes a picture of the content without its dots, and what follows it is lost
            if (HasPicturesInside(content)) { if (!layer.Locked) layer.Remove(); return; }
            if (WithoutText(content, page.Resources, 0)) page.Contents.ReplaceContent(content);
        }

        static bool HasPicturesInside(CSequence content) => content.Any(item => item is COperator { Name: "BI" });

        static bool WithoutText(CSequence content, PdfDictionary resources, int depth)
        {
            var changed = false;
            for (var i = content.Count - 1; i >= 0; i--)
            {
                if (!(content[i] is COperator op)) continue;
                if (ShowsText.Contains(op.Name)) { content.RemoveAt(i); changed = true; continue; }
                if (op.Name != "Do" || depth > 2) continue;
                var form = Named(op, resources, "/XObject");
                if (form?.Elements.GetName("/Subtype") != "/Form" || form.Stream == null) continue;
                var inner = ContentReader.ReadContent(form.Stream.UnfilteredValue);
                if (!WithoutText(inner, form.Elements.GetDictionary("/Resources") ?? resources, depth + 1)) continue;
                form.Elements.Remove("/Filter");
                form.Elements.Remove("/DecodeParms");
                form.Stream.Value = inner.ToContent();
                form.Elements.SetInteger("/Length", form.Stream.Value.Length);
            }
            return changed;
        }

        static PdfDictionary Named(COperator op, PdfDictionary resources, string kind)
        {
            var name = op.Operands.Count == 1 ? op.Operands[0] as CName : null;
            return name == null ? null : resources?.Elements.GetDictionary(kind)?.Elements.GetDictionary(name.Name);
        }

        /// <summary>
        /// Read from the catalog and never through PdfDocument.Outlines: that one adds an outline to a document without any, which failed («Object already
        /// in table») in a real scanned magazine, and the scan was then taken for something else.
        /// </summary>
        static bool HasBookmarks(PdfDocument document)
        {
            var catalog = document.Internals.Catalog;
            if (IsNothing(catalog.Elements["/Outlines"])) return false;
            var outlines = catalog.Elements.GetDictionary("/Outlines");
            return outlines == null || outlines.Elements.ContainsKey("/First");
        }

        /// <summary>Not there, or there as a null: the magazines of the user have «/Outlines 311 0 R» and object 311 is null.</summary>
        static bool IsNothing(PdfItem item)
        {
            if (item is PdfReference reference) item = reference.Value;
            return item == null || item is PdfNull || item is PdfNullObject;
        }

        /// <summary>A form with something in it. Some programs leave an empty one (/Fields []) in PDFs that are only pictures: nothing is lost with it.</summary>
        static bool HasForm(PdfDocument document)
        {
            var catalog = document.Internals.Catalog;
            if (IsNothing(catalog.Elements["/AcroForm"])) return false;
            var form = catalog.Elements.GetDictionary("/AcroForm");
            if (form == null || form.Elements.ContainsKey("/XFA")) return true;
            if (!form.Elements.ContainsKey("/Fields")) return false;
            var fields = form.Elements.GetArray("/Fields");
            return fields == null || fields.Elements.Count > 0;
        }

        /// <summary>The same for a file; false when it cannot be opened.</summary>
        public static bool OnlyScannedPages(string path)
        {
            try
            {
                using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Import)) return OnlyScannedPages(document);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return false; }
        }

        /// <summary>
        /// The page has JPEG 2000 and JBIG2 pictures together: Windows draws some of these without their letters, so a page that came out empty may not be.
        /// </summary>
        public static bool MayLoseItsText(PdfPage page)
        {
            try
            {
                var filters = new HashSet<string>();
                var xobjects = page.Resources?.Elements.GetDictionary("/XObject");
                if (xobjects != null) foreach (var key in xobjects.Elements.Keys) AddFilters(xobjects.Elements.GetDictionary(key), filters, 0);
                return filters.Contains("/JPXDecode") && filters.Contains("/JBIG2Decode");
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return true; }
        }

        static void AddFilters(PdfDictionary picture, HashSet<string> filters, int depth)
        {
            if (picture == null || depth > 3) return;
            var several = picture.Elements.GetValue("/Filter") as PdfArray;
            if (several != null) foreach (var filter in several.Elements) filters.Add(filter.ToString());
            else filters.Add(picture.Elements.GetName("/Filter"));
            foreach (var mask in new[] { "/Mask", "/SMask" })
                if (picture.Elements.GetValue(mask) is PdfArray == false) AddFilters(picture.Elements.GetDictionary(mask), filters, depth + 1);
            var inner = picture.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject");
            if (inner != null) foreach (var key in inner.Elements.Keys) AddFilters(inner.Elements.GetDictionary(key), filters, depth + 1);
        }

        /// <summary>The operators a scanner writes around its pictures: state, transforms, clipping and the images themselves (also inside a form).</summary>
        static readonly HashSet<string> Harmless = new HashSet<string>
        {
            "q", "Q", "cm", "gs", "w", "J", "j", "M", "d", "ri", "i", "re", "m", "l", "c", "v", "y", "h", "W", "W*", "n", "Do",
            "cs", "CS", "sc", "scn", "SC", "SCN", "g", "G", "rg", "RG", "k", "K",
            // Marks that draw nothing: an OCR program tags its text with them
            "BMC", "BDC", "EMC", "MP", "DP", "Dictionary", // PDFsharp reads the «<< >>» of a mark as an operator of that name
            "BT", "ET", "Tc", "Tw", "Tz", "TL", "Tf", "Ts", "Td", "TD", "Tm", "T*",
        };

        /// <summary>
        /// Acrobat, when it reads a scan, draws over it the straight lines it finds in it (the edge of the sheet, a fold, an underlining) and some specks. They are seen in the page
        /// that is drawn to rebuild it, so nothing is lost.
        /// </summary>
        static readonly HashSet<string> DrawsMark = new HashSet<string> { "S", "s", "BI" };

        /// <summary>With more, it is a drawing.</summary>
        const int MostMarks = 50;

        static readonly HashSet<string> ShowsText = new HashSet<string> { "Tj", "TJ", "'", "\"" };

        /// <summary>
        /// Looks at what a page draws. The text of an earlier OCR does not count when it cannot be seen: written with no ink (rendering mode 3 or fully
        /// transparent), or covered afterwards by an opaque picture as big as the page, which is where Scrinium for Windows and others put it.
        /// </summary>
        sealed class PageLook
        {
            struct State { public double A, B, C, D, E, F, Opacity; public int Mode; }

            readonly PdfPage _page;
            int _pictures;
            int _marks;
            bool _covered; // by a picture as big as the page
            bool _uncovered; // text with ink, not covered by a picture so far
            int _letters;    // of that text
            bool _all;       // goes on after what a scan does not have

            public PageLook(PdfPage page) { _page = page; }

            public bool OnlyPictures()
            {
                var start = new State { A = 1, D = 1, Opacity = 1 };
                return Look(ContentReader.ReadContent(_page), _page.Resources, start, 0) && _pictures > 0 && !_uncovered && (_marks == 0 || _covered && _marks <= MostMarks);
            }

            public int VisibleLetters()
            {
                _all = true;
                Look(ContentReader.ReadContent(_page), _page.Resources, new State { A = 1, D = 1, Opacity = 1 }, 0);
                return _letters;
            }

            static int Letters(IEnumerable<CObject> shown) => shown.Sum(o => o is CString text ? text.Value.Count(c => c > ' ') : o is CArray several ? Letters(several) : 0);

            bool Look(CSequence content, PdfDictionary resources, State now, int depth)
            {
                var saved = new Stack<State>();
                foreach (var item in content)
                {
                    if (!(item is COperator op)) continue;
                    switch (op.Name)
                    {
                        case "q": saved.Push(now); break;
                        case "Q": if (saved.Count > 0) now = saved.Pop(); break;
                        case "cm": now = Moved(now, i => Number(op.Operands[i])); break;
                        case "Tr": now.Mode = (int)Number(op.Operands[0]); break;
                        case "gs":
                            var set = Named(op, resources, "/ExtGState");
                            if (set != null && set.Elements.ContainsKey("/ca")) now.Opacity = set.Elements.GetReal("/ca");
                            break;
                        case "Do":
                            var drawn = Named(op, resources, "/XObject");
                            if (drawn == null) { if (_all) break; return false; }
                            var subtype = drawn.Elements.GetName("/Subtype");
                            if (subtype == "/Image")
                            {
                                _pictures++;
                                if (now.Opacity >= 1 && IsOpaque(drawn) && Covers(now)) { _covered = true; _uncovered = false; _letters = 0; }
                                break;
                            }
                            if (subtype != "/Form" || depth > 2 || drawn.Stream == null) { if (_all) break; return false; }
                            var matrix = drawn.Elements.GetArray("/Matrix");
                            var inside = matrix != null && matrix.Elements.Count == 6 ? Moved(now, i => matrix.Elements.GetReal(i)) : now;
                            if (!Look(ContentReader.ReadContent(drawn.Stream.UnfilteredValue), drawn.Elements.GetDictionary("/Resources") ?? resources, inside, depth + 1)) return false;
                            break;
                        default:
                            if (ShowsText.Contains(op.Name)) { if (now.Mode != 3 && now.Opacity > 0) { _uncovered = true; _letters += Letters(op.Operands); } }
                            else if (DrawsMark.Contains(op.Name)) _marks++;
                            else if (!_all && !Harmless.Contains(op.Name)) return false;
                            break;
                    }
                }
                return true;
            }

            static double Number(CObject value) => value is CInteger whole ? whole.Value : value is CReal real ? real.Value : throw new InvalidOperationException("not a number");

            static State Moved(State s, Func<int, double> m)
            {
                double a = m(0), b = m(1), c = m(2), d = m(3), e = m(4), f = m(5);
                var r = s;
                r.A = a * s.A + b * s.C; r.B = a * s.B + b * s.D;
                r.C = c * s.A + d * s.C; r.D = c * s.B + d * s.D;
                r.E = e * s.A + f * s.C + s.E; r.F = e * s.B + f * s.D + s.F;
                return r;
            }

            static bool IsOpaque(PdfDictionary picture) =>
                !picture.Elements.ContainsKey("/SMask") && !picture.Elements.ContainsKey("/Mask") && !picture.Elements.GetBoolean("/ImageMask");

            /// <summary>A picture fills the unit square of its state: nearly the whole page must be under it.</summary>
            bool Covers(State s)
            {
                double x1 = s.E + Math.Min(0, s.A) + Math.Min(0, s.C), x2 = s.E + Math.Max(0, s.A) + Math.Max(0, s.C);
                double y1 = s.F + Math.Min(0, s.B) + Math.Min(0, s.D), y2 = s.F + Math.Max(0, s.B) + Math.Max(0, s.D);
                var straight = Math.Abs(s.B) + Math.Abs(s.C) < 0.01 * (Math.Abs(s.A) + Math.Abs(s.D)) || Math.Abs(s.A) + Math.Abs(s.D) < 0.01 * (Math.Abs(s.B) + Math.Abs(s.C));
                var box = _page.MediaBox;
                double left = Math.Min(box.X1, box.X2), right = Math.Max(box.X1, box.X2), bottom = Math.Min(box.Y1, box.Y2), top = Math.Max(box.Y1, box.Y2);
                var width = Math.Min(x2, right) - Math.Max(x1, left);
                var height = Math.Min(y2, top) - Math.Max(y1, bottom);
                return straight && width >= 0.95 * (right - left) && height >= 0.95 * (top - bottom);
            }
        }

        /// <summary>
        /// Resolution at which to render a scanned page, in pixels per inch of the page: that of its largest picture, raised to <see cref="MinDpi"/> when
        /// lower, and never more than <paramref name="maxSide"/> pixels on the long side. <paramref name="known"/> is false when the picture claims under
        /// 100 dpi (a page as big as a poster at 72 dpi): it is then taken as an A4 sheet, and the page size is best left to the builder. 0 when the page
        /// has no picture.
        /// </summary>
        /// <param name="wholeInches">The page is a piece of one whose longest side this is, and draws the picture of it all; 0 = it is a whole one.</param>
        public static double RenderDpi(PdfPage page, int maxSide, out bool known, double wholeInches = 0)
        {
            known = false;
            double longest = 0;
            var xobjects = page.Resources?.Elements.GetDictionary("/XObject");
            if (xobjects != null)
                foreach (var key in xobjects.Elements.Keys)
                {
                    var image = xobjects.Elements.GetDictionary(key);
                    if (image?.Elements.GetName("/Subtype") != "/Image") continue;
                    longest = Math.Max(longest, Math.Max(image.Elements.GetInteger("/Width"), image.Elements.GetInteger("/Height")));
                }
            var pageInches = Math.Max(page.MediaBox.Width, page.MediaBox.Height) / 72.0;
            if (longest <= 0 || pageInches <= 0) return 0;
            if (wholeInches > pageInches) longest *= pageInches / wholeInches;
            var native = longest / pageInches;
            known = native >= 100 && native <= 1200;
            var effective = known ? native : longest / 11.69;
            var factor = Math.Min(Math.Max(1.0, MinDpi / effective), maxSide / longest);
            return native * factor;
        }
    }
}
