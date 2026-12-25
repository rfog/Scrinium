using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;

namespace Scrinium.Search.Extraction
{
    /// <summary>One annotation worth keeping: its page, what kind it is, the text it covers (highlights) and what was written in it.</summary>
    public sealed class PdfNote
    {
        public int Page { get; set; }
        public string Kind { get; set; }
        /// <summary>The text under a highlight, underline or strike-out; empty for the others.</summary>
        public string Quote { get; set; } = "";
        /// <summary>What the person wrote (comment of a markup, sticky note, free text).</summary>
        public string Comment { get; set; } = "";
        /// <summary>The colour the annotation is drawn with, as «#RRGGBB»; empty when the PDF does not say (or for notes cached before colours were read).</summary>
        public string Color { get; set; } = "";
    }

    /// <summary>
    /// Reads the annotations of a PDF (highlights with the text they cover, notes, free text, hand drawing) so they can be listed as Markdown, and tells
    /// which pages have any so those pages can be extracted with <see cref="PdfPages.Extract"/>. Links, form fields and pop-ups are not annotations a person made.
    /// </summary>
    public static class PdfAnnotations
    {
        /// <summary>
        /// Raise this whenever <see cref="Read"/> starts finding something different from before (new kinds, a fix in the quoted text): the annotation
        /// catalogs that apps keep (cached per PDF by size and date) are then discarded and read again instead of keeping the old, outdated result.
        /// </summary>
        // Colours (3.1.0) and words cut at the end of a line put back together (3.1.0) came without raising it, because a new version throws away when each note was
        // first seen: a cached PDF with notes read before them is read again on its own (CacheEntry.Joined), and QuoteKey matches the old quote with the new.
        public const int FormatVersion = 2;

        static readonly HashSet<AnnotationType> Ignored = new HashSet<AnnotationType>
        {
            AnnotationType.Link, AnnotationType.Widget, AnnotationType.Popup, AnnotationType.Watermark, AnnotationType.PrinterMark, AnnotationType.TrapNet,
        };

        static bool IsMarkup(AnnotationType type) =>
            type == AnnotationType.Highlight || type == AnnotationType.Underline || type == AnnotationType.StrikeOut || type == AnnotationType.Squiggly;

        static string KindName(AnnotationType type)
        {
            switch (type)
            {
                case AnnotationType.Highlight: return "Resaltado";
                case AnnotationType.Underline: return "Subrayado";
                case AnnotationType.StrikeOut: return "Tachado";
                case AnnotationType.Squiggly: return "Subrayado ondulado";
                case AnnotationType.Text: return "Nota";
                case AnnotationType.FreeText: return "Texto";
                case AnnotationType.Ink: return "Dibujo a mano";
                case AnnotationType.Caret: return "Inserción";
                case AnnotationType.Stamp: return "Sello";
                case AnnotationType.FileAttachment: return "Adjunto";
                default: return "Anotación (" + type + ")";
            }
        }

        /// <summary>All the annotations of the document in page order. Throws what PdfPig throws for a damaged or password-protected PDF.</summary>
        public static List<PdfNote> Read(string path)
        {
            return PdfFontTolerance.Read(options =>
            {
            var notes = new List<PdfNote>();
            using (var document = PdfDocument.Open(path, options))
            {
                for (var number = 1; number <= document.NumberOfPages; number++)
                {
                    var page = document.GetPage(number);
                    var annotations = page.GetAnnotations().Where(a => !Ignored.Contains(a.Type)).ToList();
                    if (annotations.Count == 0) continue;

                    List<Word> words = null; // read only when a markup needs the text under it
                    foreach (var annotation in annotations)
                    {
                        var note = new PdfNote { Page = number, Kind = KindName(annotation.Type), Comment = Clean(annotation.Content), Color = ColorOf(annotation) };
                        if (IsMarkup(annotation.Type))
                        {
                            if (words == null) words = PdfLetters.WordsOf(page).ToList();
                            note.Quote = TextUnder(annotation, words);
                        }
                        notes.Add(note);
                    }
                }
            }
            return notes;
            });
        }

        /// <summary>1-based numbers of the pages that have at least one annotation a person made.</summary>
        public static List<int> PagesWithAnnotations(string path)
        {
            var pages = new List<int>();
            using (var document = PdfDocument.Open(path))
            {
                for (var number = 1; number <= document.NumberOfPages; number++)
                    if (document.GetPage(number).GetAnnotations().Any(a => !Ignored.Contains(a.Type))) pages.Add(number);
            }
            return pages;
        }

        /// <summary>The words whose centre falls inside any of the quadrilaterals of the markup, quad by quad (a highlight over several lines has several).</summary>
        static string TextUnder(Annotation annotation, List<Word> words)
        {
            var rectangles = new List<double[]>(); // left, bottom, right, top
            if (annotation.QuadPoints != null)
                foreach (var quad in annotation.QuadPoints)
                {
                    var points = quad.Points; // a span: walked, not queried
                    if (points.Length == 0) continue;
                    double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
                    for (var i = 0; i < points.Length; i++)
                    {
                        left = Math.Min(left, points[i].X); right = Math.Max(right, points[i].X);
                        bottom = Math.Min(bottom, points[i].Y); top = Math.Max(top, points[i].Y);
                    }
                    rectangles.Add(new[] { left, bottom, right, top });
                }
            if (rectangles.Count == 0)
            {
                var r = annotation.Rectangle;
                rectangles.Add(new[] { r.Left, r.Bottom, r.Right, r.Top });
            }

            var taken = new HashSet<Word>();
            var text = new StringBuilder();
            Word previous = null;
            foreach (var rectangle in rectangles)
            {
                var inside = words.Where(w =>
                {
                    var cx = (w.BoundingBox.Left + w.BoundingBox.Right) / 2;
                    var cy = (w.BoundingBox.Bottom + w.BoundingBox.Top) / 2;
                    return cx >= rectangle[0] && cx <= rectangle[2] && cy >= rectangle[1] && cy <= rectangle[3] && !taken.Contains(w);
                }).ToList(); // the order the document gives its words (a sort by position scrambles a line: ascenders make each word's top differ)
                foreach (var word in inside)
                {
                    taken.Add(word);
                    var piece = Letters(word.Text);
                    if (previous != null) AppendAfterLine(text, piece, !SameLine(previous, word));
                    else text.Append(piece);
                    previous = word;
                }
            }
            return Clean(text.ToString());
        }

        /// <summary>
        /// The next word follows on the same line: to its right and at its height. Anything else (the next line, or the top of the next column) is a line
        /// change. Positions, not quads, decide it: a quad usually covers a line, but some apps split one line into several.
        /// </summary>
        static bool SameLine(Word previous, Word word)
        {
            var middle = (word.BoundingBox.Bottom + word.BoundingBox.Top) / 2;
            return word.BoundingBox.Left >= previous.BoundingBox.Left && middle >= previous.BoundingBox.Bottom && middle <= previous.BoundingBox.Top;
        }

        static bool IsHyphen(char c) => c == '-' || c == '‐' || c == '‑';

        /// <summary>
        /// Adds a word after the one before. A word cut at the end of a line («públi‑» «co») is put back together: the hyphen goes and so does the space. Measured
        /// on a magazine made with InDesign: its cuts are U+2011 (the non-breaking hyphen), and another typesetter's pages in it use «-», so both count; a soft
        /// hyphen is dropped anywhere. If the next line does not start with a small letter («1956-» «1960», «Man-» «Kind») the hyphen is the word's own and stays,
        /// without the space; Spanish repeats it at the start of the next line when a compound word is cut at its hyphen («franco-» «-alemán»), and one is kept.
        /// Limit: an English compound cut at its hyphen («well-» «known») comes out joined, because it looks the same as a cut word.
        /// </summary>
        static void AppendAfterLine(StringBuilder text, string word, bool newLine)
        {
            var n = text.Length;
            if (newLine && word.Length > 0 && n >= 2 && IsHyphen(text[n - 1]) && char.IsLetterOrDigit(text[n - 2]))
            {
                if (char.IsLower(word[0])) { text.Length = n - 1; text.Append(word); return; }
                text[n - 1] = '-';
                text.Append(IsHyphen(word[0]) ? word.Substring(1) : word);
                return;
            }
            text.Append(' ').Append(word);
        }

        /// <summary>A word as it reads: no soft hyphens, ligatures as their letters («ﬁ» is not found by a search for «fi») and the typographic hyphens as «-».</summary>
        static string Letters(string word)
        {
            if (string.IsNullOrEmpty(word)) return "";
            var text = new StringBuilder(word.Length);
            foreach (var c in word)
            {
                if (c == '­') continue;
                if (c >= 'ﬀ' && c <= 'ﬆ') text.Append(c.ToString().Normalize(NormalizationForm.FormKC));
                else text.Append(c);
            }
            return text.ToString(); // the hyphen of a cut keeps its kind here: AppendAfterLine needs it, and Clean turns the ones left into «-»
        }

        /// <summary>
        /// The quote reduced to what two readings of the same highlight share, whether its words were put back together or not (an older reading cached
        /// «públi‑ co»): so the catalog of annotations keeps when each one was first seen.
        /// </summary>
        public static string QuoteKey(string quote)
        {
            if (string.IsNullOrEmpty(quote)) return "";
            var text = new StringBuilder(quote.Length);
            foreach (var c in Letters(quote))
                if (!IsHyphen(c) && !char.IsWhiteSpace(c)) text.Append(c);
            return text.ToString();
        }

        /// <summary>
        /// The colour of the annotation: /C (gray, RGB or CMYK) for every kind but free text, where /C is the box's background and the colour of the letters is the «rg»
        /// (or «g») of its default appearance /DA. Empty when there is none.
        /// </summary>
        static string ColorOf(Annotation annotation)
        {
            var dictionary = annotation.AnnotationDictionary;
            if (dictionary == null) return "";
            if (annotation.Type == AnnotationType.FreeText)
            {
                StringToken appearance;
                if (!dictionary.TryGet(NameToken.Da, out appearance) || appearance == null) return "";
                var rgb = System.Text.RegularExpressions.Regex.Match(appearance.Data, @"([\d.]+)\s+([\d.]+)\s+([\d.]+)\s+rg\b");
                if (rgb.Success) return Hex(Number(rgb.Groups[1].Value), Number(rgb.Groups[2].Value), Number(rgb.Groups[3].Value));
                var gray = System.Text.RegularExpressions.Regex.Match(appearance.Data, @"([\d.]+)\s+g\b");
                return gray.Success ? Hex(Number(gray.Groups[1].Value), Number(gray.Groups[1].Value), Number(gray.Groups[1].Value)) : "";
            }
            ArrayToken array;
            if (!dictionary.TryGet(NameToken.C, out array) || array == null) return "";
            var values = array.Data.OfType<NumericToken>().Select(n => n.Double).ToList();
            if (values.Count != array.Data.Count) return "";
            switch (values.Count)
            {
                case 1: return Hex(values[0], values[0], values[0]);
                case 3: return Hex(values[0], values[1], values[2]);
                case 4: return Hex((1 - values[0]) * (1 - values[3]), (1 - values[1]) * (1 - values[3]), (1 - values[2]) * (1 - values[3]));
                default: return ""; // an empty array means transparent
            }
        }

        static double Number(string text)
        {
            double value;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        static string Hex(double r, double g, double b)
        {
            Func<double, int> channel = v => (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
            return "#" + channel(r).ToString("X2") + channel(g).ToString("X2") + channel(b).ToString("X2");
        }

        /// <summary>
        /// A coloured square for a «#RRGGBB» colour, to put before an annotation in Markdown: an emoji, because the notes are shown with HTML turned off and must also
        /// read well as plain text. There are nine squares, so the colour is placed by its hue (pdf.js's pink highlighter and Preview's pink fall on the purple one);
        /// greys go to black or white by lightness. Empty for an unknown colour.
        /// </summary>
        public static string ColorSquare(string color)
        {
            if (string.IsNullOrEmpty(color) || color.Length != 7 || color[0] != '#') return "";
            int value;
            if (!int.TryParse(color.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)) return "";
            double r = ((value >> 16) & 255) / 255.0, g = ((value >> 8) & 255) / 255.0, b = (value & 255) / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), lightness = (max + min) / 2, delta = max - min;
            if (delta < 0.12) return lightness < 0.6 ? "⬛" : "⬜"; // a mid grey reads as dark on paper
            double hue;
            if (max == r) hue = 60 * (((g - b) / delta) % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
            if (hue < 0) hue += 360;
            if (hue < 15 || hue >= 345) return "🟥";
            if (hue < 45) return lightness < 0.4 ? "🟫" : "🟧";
            if (hue < 70) return "🟨";
            if (hue < 165) return "🟩";
            if (hue < 255) return "🟦";
            return "🟪";
        }

        /// <summary>The square and a space, or nothing: what goes before the kind of an annotation in a Markdown line.</summary>
        public static string ColorPrefix(string color)
        {
            var square = ColorSquare(color);
            return square.Length == 0 ? "" : square + " ";
        }

        static string Clean(string text) =>
            string.IsNullOrWhiteSpace(text) ? "" : System.Text.RegularExpressions.Regex.Replace(text.Replace('\0', ' ').Replace('‐', '-').Replace('‑', '-'), @"\s+", " ").Trim();

        /// <summary>The annotations as a Markdown note: one section per page, a line per annotation.</summary>
        public static string ToMarkdown(string pdfName, IReadOnlyList<PdfNote> notes)
        {
            var title = System.IO.Path.GetFileNameWithoutExtension(pdfName);
            var md = new StringBuilder();
            md.Append("---\n")
              .Append("fuente: \"").Append(pdfName.Replace("\"", "'")).Append("\"\n")
              .Append("generado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append('\n')
              .Append("anotaciones: ").Append(notes.Count).Append('\n')
              .Append("---\n\n")
              .Append("# Notas de «").Append(title).Append("»\n");

            if (notes.Count == 0) return md.Append("\nEl PDF no tiene anotaciones.\n").ToString();

            foreach (var page in notes.GroupBy(n => n.Page).OrderBy(g => g.Key))
            {
                md.Append("\n## Página ").Append(page.Key).Append("\n\n");
                foreach (var note in page)
                {
                    md.Append("- ").Append(ColorPrefix(note.Color)).Append("**").Append(note.Kind).Append(note.Quote.Length > 0 || note.Comment.Length > 0 ? ":**" : "**");
                    if (note.Quote.Length > 0) md.Append(" «").Append(note.Quote).Append('»');
                    if (note.Quote.Length == 0 && note.Comment.Length > 0) md.Append(' ').Append(note.Comment);
                    md.Append('\n');
                    if (note.Quote.Length > 0 && note.Comment.Length > 0) md.Append("  - Comentario: ").Append(note.Comment).Append('\n');
                }
            }
            return md.ToString();
        }
    }
}
