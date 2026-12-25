using System.Globalization;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>How the pages of one are placed, as they are displayed before that one is turned.</summary>
/// <param name="Stacked">One under another, instead of side by side.</param>
/// <param name="Reversed">The first page goes last: at the right, or at the bottom.</param>
internal readonly record struct JoinLayout(bool Stacked, bool Reversed)
{
    /// <summary>The one that, once the new page is turned, is seen with the first page at the left, or on top.</summary>
    public static JoinLayout Seen(bool stacked, int turns) => turns switch { 1 => new(!stacked, !stacked), 2 => new(stacked, true), 3 => new(!stacked, stacked), _ => new(stacked, false) };
}

/// <summary>Several pages that are one, as a mural printed on two facing pages.</summary>
internal sealed class JoinedPages : IDisposable
{
    /// <summary>As they were, to put them back.</summary>
    public IReadOnlyList<OcrProjectPage> Parts { get; init; }
    public JoinLayout Layout { get; init; }

    /// <summary>Quarter turns clockwise each one is given before being joined.</summary>
    public IReadOnlyList<int> Turns { get; init; }

    /// <summary>In a PDF, the joined page in a file of its own.</summary>
    public IPageSource Source { get; init; }

    /// <summary>What it is drawn at to be rebuilt as layers, in dots per inch of the page. Only in a PDF.</summary>
    public double DrawDpi { get; init; }

    /// <summary>The resolution that gives, for the builder: another one when the pages say they are as big as a poster, so each part is the size it would be alone.</summary>
    public double Dpi { get; init; }

    /// <summary>For images, the resolution they have when they are left as they are, and the width in pixels of the joined one.</summary>
    public double OwnDpi { get; init; }
    public int PixelWidth { get; init; }
    public string File { get; init; }

    public void Dispose()
    {
        Source?.Dispose();
        try { System.IO.File.Delete(File); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // WorkFile takes it away later
    }
}

/// <summary>Makes one page out of several, without drawing them again: each one goes whole inside the new one, with its text and its pictures as they are.</summary>
internal static class PageJoin
{
    readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public (double X, double Y) Of(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
        public Matrix Then(double scale, double dx, double dy) => new(A * scale, B * scale, C * scale, D * scale, E * scale + dx, F * scale + dy);
    }

    static int Quarter(int turns) => ((turns % 4) + 4) % 4;
    static int TurnsOf(PdfPage page, int more) => Quarter(page.Elements.GetInteger("/Rotate") / 90 + more);

    /// <summary>In points, as it is displayed once turned.</summary>
    public static (double Width, double Height) SizeOf(PdfPage page, int turns)
    {
        var seen = PdfNewLayer.SeenBox(page);
        return TurnsOf(page, turns) % 2 != 0 ? (seen.Height, seen.Width) : (seen.Width, seen.Height);
    }

    /// <summary>All of them are as high as the first one, or as wide when they go one under another.</summary>
    public static double ScaleOf((double Width, double Height) first, (double Width, double Height) part, JoinLayout layout) =>
        layout.Stacked ? first.Width / part.Width : first.Height / part.Height;

    /// <summary>
    /// The first page becomes all of them, and what led to any of them leads to it. The others stay in the document, for whoever asked to take out.
    /// It has to be saved and opened again before anything else is drawn in it: PDFsharp remembers the size it had.
    /// </summary>
    public static void Join(PdfDocument document, IReadOnlyList<PdfPage> pages, IReadOnlyList<int> turns, JoinLayout layout)
    {
        var sizes = pages.Select((p, i) => SizeOf(p, turns[i])).ToList();
        var scales = sizes.Select(s => ScaleOf(sizes[0], s, layout)).ToList();
        double width = layout.Stacked ? sizes[0].Width : sizes.Select((s, i) => s.Width * scales[i]).Sum(), height = layout.Stacked ? sizes.Select((s, i) => s.Height * scales[i]).Sum() : sizes[0].Height;

        var objects = new PdfDictionary(document);
        var content = new StringBuilder();
        var notes = new PdfArray(document);
        double x = 0, top = height;
        foreach (var i in layout.Reversed ? Enumerable.Range(0, pages.Count).Reverse() : Enumerable.Range(0, pages.Count))
        {
            var place = Upright(PdfNewLayer.SeenBox(pages[i]), TurnsOf(pages[i], turns[i])).Then(scales[i], x, layout.Stacked ? top - sizes[i].Height * scales[i] : 0);
            if (layout.Stacked) top -= sizes[i].Height * scales[i]; else x += sizes[i].Width * scales[i];
            objects.Elements["/P" + i] = Form(document, pages[i]).Reference;
            content.Append("q ").AppendJoin(' ', new[] { place.A, place.B, place.C, place.D, place.E, place.F }.Select(n => n.ToString("0.######", CultureInfo.InvariantCulture))).Append(" cm /P").Append(i).Append(" Do Q\n");
            MoveNotes(pages[i], pages[0], place, notes);
        }

        var page = pages[0];
        foreach (var key in new[] { "/CropBox", "/BleedBox", "/TrimBox", "/ArtBox", "/Rotate", "/Group", "/Thumb", "/Annots", "/B" }) page.Elements.Remove(key);
        var resources = new PdfDictionary(document);
        resources.Elements["/XObject"] = objects;
        var drawing = new PdfDictionary(document);
        drawing.CreateStream(Encoding.ASCII.GetBytes(content.ToString()));
        document.Internals.AddObject(drawing);
        page.Elements["/MediaBox"] = new PdfRectangle(new PdfSharp.Drawing.XPoint(0, 0), new PdfSharp.Drawing.XPoint(width, height));
        page.Elements.SetInteger("/Rotate", 0); // written although it is 0: it may come from the parent
        page.Elements["/Resources"] = resources;
        page.Elements["/Contents"] = drawing.Reference;
        if (notes.Elements.Count > 0) page.Elements["/Annots"] = notes;
        LeadHere(document, pages);
    }

    /// <summary>From the stored page to the one displayed, whose lower left corner is 0, 0.</summary>
    static Matrix Upright(PdfRectangle box, int turns) => turns switch
    {
        1 => new(0, -1, 1, 0, -box.Y1, box.Width + box.X1),
        2 => new(-1, 0, 0, -1, box.Width + box.X1, box.Height + box.Y1),
        3 => new(0, 1, -1, 0, box.Height + box.Y1, -box.X1),
        _ => new(1, 0, 0, 1, -box.X1, -box.Y1),
    };

    static PdfDictionary Form(PdfDocument document, PdfPage page)
    {
        var form = new PdfDictionary(document);
        form.CreateStream(ContentOf(page));
        form.Elements.SetName("/Type", "/XObject");
        form.Elements.SetName("/Subtype", "/Form");
        form.Elements["/BBox"] = new PdfArray(document, new[] { PdfNewLayer.SeenBox(page) }.SelectMany(b => new[] { b.X1, b.Y1, b.X2, b.Y2 }).Select(n => (PdfItem)new PdfReal(n)).ToArray());
        foreach (var key in new[] { "/Resources", "/Group" })
        {
            var own = page.Elements.GetDictionary(key);
            if (own == null) continue;
            page.Elements.Remove(key);
            if (own.Reference == null) document.Internals.AddObject(own); // it had no number while it was only of the page
            form.Elements[key] = own.Reference;
        }
        document.Internals.AddObject(form);
        return form;
    }

    /// <summary>All that draws the page, in one piece.</summary>
    public static byte[] ContentOf(PdfPage page)
    {
        static PdfItem At(PdfItem item) => item is PdfReference reference ? reference.Value : item;
        using var all = new MemoryStream();
        var content = At(page.Elements["/Contents"]);
        foreach (var part in content is PdfArray several ? several.Elements.Select(At) : new[] { content })
        {
            if (part is not PdfDictionary { Stream: { } stream }) continue;
            all.Write(stream.UnfilteredValue);
            all.WriteByte((byte)'\n');
        }
        return all.ToArray();
    }

    /// <summary>Links and notes go with the page they were on.</summary>
    static void MoveNotes(PdfPage from, PdfPage to, Matrix place, PdfArray notes)
    {
        var own = from.Elements.GetArray("/Annots");
        if (own == null) return;
        for (var i = 0; i < own.Elements.Count; i++)
        {
            if (own.Elements.GetDictionary(i) is not { } note) continue;
            if (note.Elements.ContainsKey("/Rect"))
            {
                var box = note.Elements.GetRectangle("/Rect");
                var ((ax, ay), (bx, by)) = (place.Of(box.X1, box.Y1), place.Of(box.X2, box.Y2));
                note.Elements.SetRectangle("/Rect", new PdfRectangle(new PdfSharp.Drawing.XPoint(Math.Min(ax, bx), Math.Min(ay, by)), new PdfSharp.Drawing.XPoint(Math.Max(ax, bx), Math.Max(ay, by))));
            }
            foreach (var key in new[] { "/QuadPoints", "/Vertices", "/L", "/CL" }) if (note.Elements.GetArray(key) is { } points) Move(points, place);
            if (note.Elements.GetArray("/InkList") is { } strokes) for (var k = 0; k < strokes.Elements.Count; k++) if (strokes.Elements.GetArray(k) is { } stroke) Move(stroke, place);
            if (note.Elements.ContainsKey("/P")) note.Elements["/P"] = to.Reference;
            notes.Elements.Add(note.Reference ?? (PdfItem)note);
        }
    }

    static void Move(PdfArray points, Matrix place)
    {
        for (var i = 0; i + 1 < points.Elements.Count; i += 2)
        {
            var (x, y) = place.Of(points.Elements.GetReal(i), points.Elements.GetReal(i + 1));
            (points.Elements[i], points.Elements[i + 1]) = (new PdfReal(x), new PdfReal(y));
        }
    }

    /// <summary>Bookmarks and links to any of the pages lead to the whole new one: where in the page they led to is somewhere else now.</summary>
    static void LeadHere(PdfDocument document, IReadOnlyList<PdfPage> pages)
    {
        var parts = pages.Select(p => p.Reference.ObjectID).ToHashSet();
        void Look(PdfItem item, int depth)
        {
            if (depth > 30) return;
            if (item is PdfArray array)
            {
                if (array.Elements.Count > 1 && array.Elements[0] is PdfReference to && parts.Contains(to.ObjectID) && array.Elements[1] is PdfName)
                {
                    while (array.Elements.Count > 2) array.Elements.RemoveAt(array.Elements.Count - 1);
                    (array.Elements[0], array.Elements[1]) = (pages[0].Reference, new PdfName("/Fit"));
                    return;
                }
                for (var i = 0; i < array.Elements.Count; i++) if (array.Elements[i] is not PdfReference) Look(array.Elements[i], depth + 1);
            }
            else if (item is PdfDictionary dictionary)
                foreach (var key in dictionary.Elements.Keys.ToList()) if (dictionary.Elements[key] is { } value and not PdfReference) Look(value, depth + 1);
        }
        foreach (var item in document.Internals.GetAllObjects()) Look(item, 0);
    }

    /// <summary>The pictures of several images as one.</summary>
    /// <param name="parts">In the order they are placed; those that are a dot larger or smaller than the others are cut or left with a white line.</param>
    public static ScanImage Compose(IReadOnlyList<ScanImage> parts, bool stacked)
    {
        int width = stacked ? parts.Min(p => p.Width) : parts.Sum(p => p.Width), height = stacked ? parts.Sum(p => p.Height) : parts.Min(p => p.Height);
        var rgb = new byte[checked(width * height * 3)];
        int x = 0, y = 0;
        foreach (var part in parts)
        {
            int columns = Math.Min(part.Width, width - x), rows = Math.Min(part.Height, height - y);
            for (var row = 0; row < rows; row++) Buffer.BlockCopy(part.Rgb, row * part.Width * 3, rgb, ((y + row) * width + x) * 3, columns * 3);
            if (stacked) y += part.Height; else x += part.Width;
        }
        return new ScanImage { Rgb = rgb, Width = width, Height = height };
    }
}
