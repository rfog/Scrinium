using System.Buffers.Binary;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>What half a page comes from.</summary>
/// <param name="Whole">The page as it was, to put it back.</param>
/// <param name="At">Where it was cut, as a fraction of its width once upright.</param>
/// <param name="Turns">Those it needed to be upright.</param>
/// <param name="Second">The one at the right.</param>
internal sealed record PageHalf(OcrProjectPage Whole, double At, int Turns, bool Second)
{
    /// <summary>In inches, the longest side of the whole page, whose picture both halves have; 0 = an image, that each half has its own.</summary>
    public double WholeInches { get; set; }

    /// <summary>Of a page that needs <paramref name="turns"/> quarters to be upright, as it lies before that.</summary>
    public static PageBox BoxOf(double at, int turns, bool second) => new PageCrop(second ? new(at, 0, 1, 1) : new(0, 0, at, 1), turns).At(0);
}

/// <summary>Makes two pages of one, without drawing them again.</summary>
internal static class PageSplit
{
    /// <summary>
    /// The page becomes its first half, and the second one goes after it. Both draw all there was; only their half is seen. What led to the page leads to the first.
    /// The document has to be saved and opened again before anything else is done with them.
    /// </summary>
    /// <param name="turns">Quarters clockwise the page as displayed needs to be upright.</param>
    public static void Split(PdfDocument document, int index, double at, int turns)
    {
        var page = document.Pages[index];
        var seen = PdfNewLayer.SeenBox(page);
        var stored = (((turns + page.Elements.GetInteger("/Rotate") / 90) % 4) + 4) % 4;
        PdfRectangle Box(bool second)
        {
            var box = PageHalf.BoxOf(at, stored, second);
            return new(new PdfSharp.Drawing.XPoint(seen.X1 + box.Left * seen.Width, seen.Y1 + (1 - box.Bottom) * seen.Height), new PdfSharp.Drawing.XPoint(seen.X1 + box.Right * seen.Width, seen.Y1 + (1 - box.Top) * seen.Height));
        }
        var content = PageJoin.ContentOf(page);
        foreach (var key in new[] { "/CropBox", "/BleedBox", "/TrimBox", "/ArtBox", "/Thumb", "/B" }) page.Elements.Remove(key);
        var other = document.Pages.Insert(index + 1);
        foreach (var key in new[] { "/Rotate", "/UserUnit", "/Group" }) if (page.Elements[key] is { } value) other.Elements[key] = value is PdfReference ? value : value.Clone();
        // Each one with its own lists of what it draws: text is added to one and not to the other
        if (page.Elements.GetDictionary("/Resources") is { } resources) other.Elements["/Resources"] = CopyOf(document, resources, 0);
        var second = Box(true);
        (page.Elements["/MediaBox"], other.Elements["/MediaBox"]) = (Box(false), second);
        foreach (var half in new[] { page, other })
        {
            var drawing = new PdfDictionary(document);
            drawing.CreateStream(content);
            document.Internals.AddObject(drawing);
            half.Elements["/Contents"] = drawing.Reference;
        }
        ShareNotes(document, page, other, second);
    }

    static PdfDictionary CopyOf(PdfDocument document, PdfDictionary from, int depth)
    {
        var copy = new PdfDictionary(document);
        foreach (var key in from.Elements.Keys)
        {
            var value = from.Elements[key];
            if (value is PdfReference reference && depth == 0 && reference.Value is PdfDictionary { Stream: null } listed) value = listed;
            copy.Elements[key] = value is PdfDictionary { Stream: null } own && depth == 0 ? CopyOf(document, own, 1) : value is PdfReference ? value : value.Clone();
        }
        return copy;
    }

    /// <summary>Links and notes stay in the half they are on.</summary>
    static void ShareNotes(PdfDocument document, PdfPage page, PdfPage other, PdfRectangle second)
    {
        if (page.Elements.GetArray("/Annots") is not { } notes) return;
        var (left, right) = (new PdfArray(document), new PdfArray(document));
        for (var i = 0; i < notes.Elements.Count; i++)
        {
            var note = notes.Elements.GetDictionary(i);
            var box = note?.Elements.ContainsKey("/Rect") == true ? note.Elements.GetRectangle("/Rect") : null;
            double x = box == null ? 0 : (box.X1 + box.X2) / 2, y = box == null ? 0 : (box.Y1 + box.Y2) / 2;
            var goes = box != null && x >= second.X1 && x <= second.X2 && y >= second.Y1 && y <= second.Y2;
            if (goes && note.Elements.ContainsKey("/P")) note.Elements["/P"] = other.Reference;
            (goes ? right : left).Elements.Add(notes.Elements[i]);
        }
        page.Elements.Remove("/Annots");
        if (left.Elements.Count > 0) page.Elements["/Annots"] = left;
        if (right.Elements.Count > 0) other.Elements["/Annots"] = right;
    }

    /// <summary>A piece of a picture.</summary>
    public static ScanImage Piece(ScanImage page, PageBox box)
    {
        var cut = PixelBox.Of(box, page.Width, page.Height);
        var rgb = new byte[checked(cut.Width * cut.Height * 3)];
        for (var y = 0; y < cut.Height; y++) Buffer.BlockCopy(page.Rgb, ((cut.Top + y) * page.Width + cut.Left) * 3, rgb, y * cut.Width * 3, cut.Width * 3);
        return new ScanImage { Rgb = rgb, Width = cut.Width, Height = cut.Height, Dpi = page.Dpi };
    }

    /// <summary>The JPEG saying its resolution, that the encoders of the systems leave out or make up.</summary>
    public static byte[] WithDpi(byte[] jpeg, double dpi)
    {
        var says = (ushort)Math.Clamp(Math.Round(dpi), 1, 65535);
        var at = 2;
        // The JFIF header goes right after the start, when there is one
        if (jpeg.Length > 20 && jpeg[2] == 0xFF && jpeg[3] == 0xE0 && jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8)) at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(4));
        var made = new byte[2 + 18 + jpeg.Length - at];
        new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 1, (byte)(says >> 8), (byte)says, (byte)(says >> 8), (byte)says, 0, 0 }.CopyTo(made, 0);
        jpeg.AsSpan(at).CopyTo(made.AsSpan(20));
        return made;
    }
}
