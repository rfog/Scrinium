using System;
using System.IO;
using System.Linq;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

/// <summary>
/// Builds a PDF of four pages with annotations on some (a highlight with a comment over known words, a sticky note, free text and a hand drawing)
/// and checks what PdfAnnotations reads back, the Markdown it writes, which pages it picks, and that the extracted PDF keeps the annotations
/// (read back with PdfPig, a different library).
/// </summary>
static class Program
{
    static int _failures, _checks;

    static void Check(bool ok, string what)
    {
        _checks++;
        if (!ok) { _failures++; Console.WriteLine("  FALLA: " + what); }
    }

    const double PageHeight = 842;

    static PdfDictionary Annotation(PdfDocument doc, string subtype, double x1, double y1, double x2, double y2, string contents)
    {
        var a = new PdfDictionary(doc);
        a.Elements.SetName("/Type", "/Annot");
        a.Elements.SetName("/Subtype", subtype);
        a.Elements.SetRectangle("/Rect", new PdfRectangle(new XPoint(x1, y1), new XPoint(x2, y2)));
        if (contents != null) a.Elements.SetString("/Contents", contents);
        doc.Internals.AddObject(a);
        return a;
    }

    static PdfArray Numbers(PdfDocument doc, params double[] values)
    {
        var array = new PdfArray(doc);
        foreach (var v in values) array.Elements.Add(new PdfReal(v));
        return array;
    }

    static void Attach(PdfDocument doc, PdfPage page, params PdfDictionary[] annotations)
    {
        var array = new PdfArray(doc);
        foreach (var a in annotations) array.Elements.Add(a.Reference);
        page.Elements["/Annots"] = array;
    }

    static string Build(string path)
    {
        TestFontResolver.Use();
        var doc = new PdfDocument();
        var font = new XFont("Arial", 14);
        for (var i = 1; i <= 4; i++)
        {
            var page = doc.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            using (var gfx = XGraphics.FromPdfPage(page))
            {
                gfx.DrawString("Pagina " + i + " alfa beta gamma delta", font, XBrushes.Black, new XPoint(72, 100));
                gfx.DrawString("segunda linea epsilon zeta eta", font, XBrushes.Black, new XPoint(72, 130));
            }
        }

        // Page 1: highlight over the first line (a comment too) plus a link, which must be ignored
        var highlight = Annotation(doc, "/Highlight", 60, PageHeight - 112, 520, PageHeight - 88, "importante");
        highlight.Elements["/QuadPoints"] = Numbers(doc, 60, PageHeight - 88, 520, PageHeight - 88, 60, PageHeight - 112, 520, PageHeight - 112);
        highlight.Elements["/C"] = Numbers(doc, 1, 1, 0.596); // pdf.js's yellow highlighter, #FFFF98
        var link = Annotation(doc, "/Link", 60, 60, 200, 80, null);
        Attach(doc, doc.Pages[0], highlight, link);

        // Page 3: sticky note, free text and a hand drawing
        var note = Annotation(doc, "/Text", 300, 300, 320, 320, "revisar esta cifra");
        var free = Annotation(doc, "/FreeText", 100, 400, 300, 430, "texto libre escrito encima");
        var ink = Annotation(doc, "/Ink", 100, 500, 300, 560, null);
        ink.Elements["/InkList"] = new PdfArray(doc);
        note.Elements["/C"] = Numbers(doc, 0, 0, 0, 0.5); // CMYK: a mid grey
        free.Elements.SetString("/DA", "/Helv 12 Tf 0 0.4 1 rg"); // free text: the letters' colour is in /DA, not /C
        free.Elements["/C"] = Numbers(doc, 1, 1, 1);
        ink.Elements["/C"] = Numbers(doc, 1, 0.796, 0.902); // pdf.js's pink, #FFCBE6
        Attach(doc, doc.Pages[2], note, free, ink);

        doc.Save(path);
        return path;
    }

    /// <summary>A page whose lines end in cut words, highlighted twice: one quad per line (as pdf.js does) and one rectangle over all of it (no quads).</summary>
    static string BuildCuts(string path)
    {
        // Only «-»: the fonts the test finds on each system may lack U+2011 (Arial has no glyph for it and the word comes out cut); a real magazine checked that one
        var lines = new[] { "le suene al públi-", "co y a asegurar-", "te de que Man-", "Kind es franco-", "-alemán y el ﬁlm del año 1956-", "1960 sin retocar" };
        var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        var font = new XFont("Arial", 14);
        using (var gfx = XGraphics.FromPdfPage(page))
            for (var i = 0; i < lines.Length; i++) gfx.DrawString(lines[i], font, XBrushes.Black, new XPoint(72, 100 + 30 * i));
        var quads = new System.Collections.Generic.List<double>();
        for (var i = 0; i < lines.Length; i++)
        {
            double top = PageHeight - (100 + 30 * i) + 18, bottom = PageHeight - (100 + 30 * i) - 6;
            quads.AddRange(new double[] { 60, top, 520, top, 60, bottom, 520, bottom });
        }
        var byLine = Annotation(doc, "/Highlight", 60, PageHeight - 260, 520, PageHeight - 82, "por líneas");
        byLine.Elements["/QuadPoints"] = Numbers(doc, quads.ToArray());
        var whole = Annotation(doc, "/Underline", 60, PageHeight - 260, 520, PageHeight - 82, "de una vez");
        Attach(doc, page, byLine, whole);
        doc.Save(path);
        return path;
    }

    static int Main(string[] args)
    {
        if (args.Length > 1 && args[1] == "arrange-all") // every sequence of 1-4 pages: which orders make Arrange fail?
        {
            var bad = 0;
            for (var len = 1; len <= 4; len++)
                for (var code = 0; code < Math.Pow(4, len); code++)
                {
                    var order = new System.Collections.Generic.List<int>();
                    int c = code; for (var k = 0; k < len; k++, c /= 4) order.Add(c % 4 + 1);
                    var outFile = Path.Combine(Path.GetTempPath(), "arrange-all.pdf");
                    File.Delete(outFile);
                    try { Scrinium.Search.PdfPages.Arrange(args[0], order, outFile); }
                    catch (Exception ex) { bad++; Console.WriteLine(string.Join(",", order) + " -> " + ex.Message); }
                }
            Console.WriteLine(bad + " failing orders");
            return 0;
        }
        if (args.Length > 1 && args[1] == "rotate") { Scrinium.Search.PdfPages.Rotate(args[0], new[] { 1 }, 90); Console.WriteLine("rotated page 1 (in place)"); return 0; } // PdfNotesSmoke COPY rotate
        if (args.Length > 1 && args[1] == "mark") { var n = Scrinium.Search.PdfMarks.Apply(args[0], new[] { new Scrinium.Search.PdfMark { Page = 1, Kind = "underline", Color = "#1E66D0", Quads = { new double[] { 100, 700, 300, 700, 100, 690, 300, 690 } } } }); Console.WriteLine(n + " marks written (in place)"); return 0; } // PdfNotesSmoke COPY mark
        if (args.Length > 2 && args[1] == "arrange") // PdfNotesSmoke FILE arrange 2,1,3 OUT: reorder any PDF
        {
            var order = args[2].Split(',').Select(int.Parse).ToList();
            Console.WriteLine(Scrinium.Search.PdfPages.Arrange(args[0], order, args[3]) + " pages written");
            return 0;
        }
        if (args.Length > 1 && args[1] == "read") { Console.WriteLine(PdfAnnotations.ToMarkdown(Path.GetFileName(args[0]), PdfAnnotations.Read(args[0]))); return 0; } // inspect any PDF: PdfNotesSmoke FILE read
        var dir = Path.Combine(Path.GetTempPath(), "pdfnotes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = Build(Path.Combine(dir, "Libro de prueba.pdf"));
            var before = File.ReadAllBytes(source);
            if (args.Length > 0) File.Copy(source, args[0], true); // optional: keep the sample, to try the app on it

            var notes = PdfAnnotations.Read(source);
            Check(notes.Count == 4, "4 anotaciones leídas (el enlace no cuenta), salieron " + notes.Count);
            Check(notes.All(n => n.Page == 1 || n.Page == 3), "solo las páginas 1 y 3");

            var highlighted = notes.FirstOrDefault(n => n.Kind == "Resaltado");
            Check(highlighted != null && highlighted.Quote.Contains("alfa") && highlighted.Quote.Contains("Pagina"), "el resaltado trae el texto de debajo: «" + (highlighted == null ? "" : highlighted.Quote) + "»");
            Check(highlighted != null && !highlighted.Quote.Contains("epsilon"), "no trae el texto de la segunda línea");
            Check(highlighted != null && highlighted.Comment == "importante", "el comentario del resaltado");
            Check(notes.Any(n => n.Kind == "Nota" && n.Comment == "revisar esta cifra"), "la nota adhesiva");
            Check(notes.Any(n => n.Kind == "Texto" && n.Comment.Contains("texto libre")), "el texto libre");
            Check(notes.Any(n => n.Kind == "Dibujo a mano"), "el dibujo a mano");

            var markdown = PdfAnnotations.ToMarkdown("Libro de prueba.pdf", notes);
            Console.WriteLine(markdown);
            Check(markdown.Contains("## Página 1") && markdown.Contains("## Página 3") && !markdown.Contains("## Página 2"), "el Markdown tiene solo las páginas con anotaciones");
            Check(markdown.Contains("- 🟨 **Resaltado:** «") && markdown.Contains("Comentario: importante"), "línea de resaltado con su color y su comentario");
            Check(highlighted != null && highlighted.Color == "#FFFF98", "color del resaltado: " + (highlighted == null ? "" : highlighted.Color));
            Check(notes.Any(n => n.Kind == "Nota" && n.Color == "#808080"), "color CMYK de la nota: " + string.Join(",", notes.Select(n => n.Color)));
            Check(notes.Any(n => n.Kind == "Texto" && n.Color == "#0066FF"), "color de la letra del texto libre (de /DA, no el fondo)");
            Check(notes.Any(n => n.Kind == "Dibujo a mano" && n.Color == "#FFCBE6") && markdown.Contains("- 🟪 **Dibujo a mano**"), "el rosa de pdf.js cae en el cuadro morado");
            Check(markdown.Contains("- ⬛ **Nota:**") && markdown.Contains("- 🟦 **Texto:**"), "gris y azul en el Markdown");
            Check(PdfAnnotations.ColorSquare("#FF4F5F") == "🟥" && PdfAnnotations.ColorSquare("#53FFBC") == "🟩" && PdfAnnotations.ColorSquare("#80EBFF") == "🟦"
                && PdfAnnotations.ColorSquare("#FFA500") == "🟧" && PdfAnnotations.ColorSquare("#FFFFFF") == "⬜" && PdfAnnotations.ColorSquare("") == "", "los demás colores de pdf.js y sin color");

            var pages = PdfAnnotations.PagesWithAnnotations(source);
            Check(pages.SequenceEqual(new[] { 1, 3 }), "páginas con anotaciones: " + string.Join(",", pages));

            var output = Path.Combine(dir, "Libro de prueba - notas.pdf");
            var written = Scrinium.Search.PdfPages.Extract(source, pages, output);
            Check(written == 2, "se extrajeron 2 páginas, salieron " + written);
            using (var extracted = UglyToad.PdfPig.PdfDocument.Open(output))
            {
                Check(extracted.NumberOfPages == 2, "el PDF extraído tiene 2 páginas");
                var first = extracted.GetPage(1);
                var second = extracted.GetPage(2);
                Check(first.Text.Contains("Pagina 1"), "la primera es la página 1: " + first.Text.Substring(0, Math.Min(20, first.Text.Length)));
                Check(second.Text.Contains("Pagina 3"), "la segunda es la página 3");
                Check(first.GetAnnotations().Count(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Highlight) == 1, "el resaltado sigue en la página extraída");
                var kinds = second.GetAnnotations().Select(a => a.Type).ToList();
                Check(kinds.Contains(UglyToad.PdfPig.Annotations.AnnotationType.Ink) && kinds.Contains(UglyToad.PdfPig.Annotations.AnnotationType.FreeText) && kinds.Contains(UglyToad.PdfPig.Annotations.AnnotationType.Text),
                    "el dibujo, el texto libre y la nota siguen en la página 3 extraída (" + string.Join(",", kinds) + ")");
            }
            Check(File.ReadAllBytes(source).SequenceEqual(before), "el original no se tocó");

            // Words cut at the end of a line are put back together, with quads per line and with one rectangle
            const string joined = "le suene al público y a asegurarte de que Man-Kind es franco-alemán y el film del año 1956-1960 sin retocar";
            var cuts = PdfAnnotations.Read(BuildCuts(Path.Combine(dir, "cortes.pdf")));
            foreach (var cut in cuts) Check(cut.Quote == joined, cut.Comment + ": «" + cut.Quote + "»");
            Check(cuts.Count == 2, "dos marcas sobre las palabras cortadas, salieron " + cuts.Count);
            Check(PdfAnnotations.QuoteKey("al públi‑ co y ﬁn") == PdfAnnotations.QuoteKey("al público y fin"), "una cita guardada antes de unir las palabras es la misma nota");
            Check(PdfAnnotations.QuoteKey("al público") != PdfAnnotations.QuoteKey("al públicos"), "pero no otra distinta");

            // Merging and reordering: the order asked for is the order written, and the annotations travel with their pages
            var merged = Path.Combine(dir, "unido.pdf");
            var mergedPages = Scrinium.Search.PdfPages.Merge(new[] { source, source }, merged);
            Check(mergedPages == 8, "unir dos PDF de 4 páginas da 8, dio " + mergedPages);
            using (var doc = UglyToad.PdfPig.PdfDocument.Open(merged))
            {
                Check(doc.NumberOfPages == 8 && doc.GetPage(5).Text.Contains("Pagina 1"), "la segunda copia empieza en la página 5");
                Check(doc.GetPage(1).GetAnnotations().Any(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Highlight)
                    && doc.GetPage(7).GetAnnotations().Any(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Ink), "las anotaciones siguen en las páginas unidas");
            }
            var arranged = Path.Combine(dir, "reordenado.pdf");
            Scrinium.Search.PdfPages.Arrange(source, new[] { 3, 1, 1 }, arranged);
            using (var doc = UglyToad.PdfPig.PdfDocument.Open(arranged))
            {
                Check(doc.NumberOfPages == 3, "reordenar 3,1,1 da 3 páginas");
                Check(doc.GetPage(1).Text.Contains("Pagina 3") && doc.GetPage(2).Text.Contains("Pagina 1") && doc.GetPage(3).Text.Contains("Pagina 1"), "el orden pedido es el escrito (con una página repetida)");
                Check(doc.GetPage(1).GetAnnotations().Any(a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.FreeText), "la página 3 conserva sus anotaciones");
            }
            var refused = false;
            try { Scrinium.Search.PdfPages.Arrange(source, new[] { 9 }, Path.Combine(dir, "mal.pdf")); } catch (Scrinium.Search.PdfPagesException) { refused = true; }
            Check(refused && !File.Exists(Path.Combine(dir, "mal.pdf")), "una página que no existe se rechaza sin dejar fichero");
            Check(File.ReadAllBytes(source).SequenceEqual(before), "unir y reordenar no tocan el original");

            // A PDF with no annotations: nothing to list
            var plain = Path.Combine(dir, "limpio.pdf");
            var clean = new PdfDocument(); clean.AddPage(); clean.Save(plain);
            Check(PdfAnnotations.Read(plain).Count == 0 && PdfAnnotations.PagesWithAnnotations(plain).Count == 0, "un PDF sin anotaciones no devuelve nada");
            Check(PdfAnnotations.ToMarkdown("limpio.pdf", new PdfNote[0]).Contains("no tiene anotaciones"), "el Markdown lo dice");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        Console.WriteLine(_failures == 0 ? "OK: " + _checks + " comprobaciones" : _failures + " fallos de " + _checks);
        return _failures == 0 ? 0 : 1;
    }
}
