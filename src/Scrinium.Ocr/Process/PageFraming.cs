using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>What is kept of a page, chosen by hand.</summary>
/// <param name="Box">Of the page once straight and upright.</param>
/// <param name="Turns">Those it had then: if it is turned later, what is kept turns with it.</param>
internal sealed record PageCrop(PageBox Box, int Turns)
{
    public PageBox At(int turns)
    {
        var box = Box;
        for (var i = (((turns - Turns) % 4) + 4) % 4; i > 0; i--) box = new(1 - box.Bottom, box.Left, 1 - box.Top, box.Right);
        return box;
    }
}

/// <summary>The size most pages of the document have, and where they have what is printed. In the unit of <see cref="OcrProjectPage.Width"/>.</summary>
internal sealed record PageFormat(double Width, double Height, double PrintedWidth, double PrintedTop);

/// <summary>The piece of a page that is written, in dots of the page once straight.</summary>
/// <param name="Cut">What is taken of it.</param>
/// <param name="Window">The new page: where it reaches further than <paramref name="Cut"/> there is only paper.</param>
internal readonly record struct PageFrame(double Angle, PixelBox Cut, PixelBox Window)
{
    /// <summary>The margins may not grow or shrink more than this to make a page like the others: it is of another size.</summary>
    const double MostChange = 0.2;

    /// <param name="format">Null = the page keeps its size.</param>
    /// <param name="unit">What a dot measures in the unit of <paramref name="format"/>.</param>
    public static PageFrame Of(int width, int height, double angle, PageBox sheet, PageBox? printed, PageType? type, PageFormat format, double unit)
    {
        var cut = PixelBox.Of(sheet, width, height);
        var alone = new PageFrame(angle, cut, cut);
        if (format == null || unit <= 0) return alone;
        int w = (int)Math.Round(format.Width / unit), h = (int)Math.Round(format.Height / unit);
        if (Math.Abs((double)cut.Width / w - 1) > MostChange || Math.Abs((double)cut.Height / h - 1) > MostChange) return alone;

        int left = cut.Left - (w - cut.Width) / 2, top = cut.Top - (h - cut.Height) / 2;
        if (type == PageType.Picture)
        {
            // It reaches the edges: a strip of paper beside it, or losing a piece of it, is worse than another size
            if (Math.Abs(cut.Width - w) > w * 0.03 || Math.Abs(cut.Height - h) > h * 0.03) return alone;
        }
        else if (printed is { } box)
        {
            var text = PixelBox.Of(box, width, height).Within(cut);
            if (text.Width > w || text.Height > h) return alone;
            // Lines as long as those of the others go in the middle; short ones, as a title or a poem, stay where they are in the sheet
            if (text.Width * unit > format.PrintedWidth * 0.9) left = Math.Clamp(text.Left - (w - text.Width) / 2, left - w / 10, left + w / 10);
            top = cut.Top;
            var lower = format.PrintedTop / unit - (text.Top - cut.Top);
            if (Math.Abs(lower) < h * 0.05) top -= (int)Math.Round(lower); // else a chapter begins there
            left = Math.Clamp(left, text.Right - w, text.Left);
            top = Math.Clamp(top, text.Bottom - h, text.Top);
        }
        var window = new PixelBox(left, top, left + w, top + h);
        return new PageFrame(angle, cut.Within(window), window);
    }

    public bool IsWhole(int width, int height) => Angle == 0 && Window == Cut && Cut == new PixelBox(0, 0, width, height);

    public ScanImage Apply(ScanImage page) =>
        PageCut.Pad(PageCut.Apply(page, Angle, Cut), Cut.Left - Window.Left, Cut.Top - Window.Top, Window.Right - Cut.Right, Window.Bottom - Cut.Bottom);

    /// <param name="scale">Dots of the page for each of those the words are measured in.</param>
    public List<ScanWord> Move(IEnumerable<ScanWord> words, double scale, int width, int height)
    {
        var moved = PageCut.Words(words, scale, width, height, Angle, Cut);
        foreach (var word in moved) { word.X += Cut.Left - Window.Left; word.Y += Cut.Top - Window.Top; }
        return moved;
    }
}

internal sealed partial class OcrProject
{
    PageFormat _format;

    /// <summary>What is kept of a page of which only the edges that are not its own go; the box is of the page straight and with <paramref name="turns"/>.</summary>
    public static PageBox SheetOf(OcrPageSettings settings, PageShape shape, int turns) => settings.Crop?.At(turns) ?? (settings.Margins > 0 ? shape.Sheet : PageBox.Whole);

    /// <summary>The usual page of the document, for those that are made alike; null when no page of text is known.</summary>
    public PageFormat Format() => _format ?? UsualFormat();

    PageFormat UsualFormat()
    {
        var sizes = new List<PageFormat>();
        for (var i = 0; i < Pages.Count; i++)
        {
            if (Pages[i] is not { PartOf: null, Joined: null, Width: > 0, Type: PageType.Text or PageType.Mixed, Shape: { Printed: { } printed } shape } page) continue;
            var settings = SettingsOf(i);
            if (settings.Skip == true) continue;
            var (w, h) = page.ShapeTurns % 2 == 0 ? (page.Width, page.Height) : (page.Height, page.Width);
            var sheet = SheetOf(settings, shape, page.ShapeTurns);
            sizes.Add(new(sheet.Width * w, sheet.Height * h, printed.Width * w, Math.Max(0, printed.Top - sheet.Top) * h));
        }
        if (sizes.Count == 0) return null;
        double Usual(Func<PageFormat, double> of) => sizes.Select(of).Order().ElementAt(sizes.Count / 2);
        return new(Usual(s => s.Width), Usual(s => s.Height), Usual(s => s.PrintedWidth), Usual(s => s.PrintedTop));
    }
}
