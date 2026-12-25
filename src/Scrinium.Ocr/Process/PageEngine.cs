using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>The part of the OCR each system brings: drawing the pages and reading them. Everything else is in <see cref="OcrProcess"/>.</summary>
internal interface IPageEngine
{
    /// <summary>Who draws the pages, for the messages.</summary>
    string Name { get; }
    IScanCodec Jpeg { get; }

    /// <summary>The two-letter keys that can be read here.</summary>
    IReadOnlyList<string> Installed();

    /// <summary>The dictionaries there are; null = none.</summary>
    ISpelling Spelling => null;

    /// <summary>How many pages can be read at the same time, also of one source. One where the system does not allow more: Vision leaves pages out.</summary>
    int AtOnce => 1;

    /// <summary>A PDF or an image, which is a document of one page.</summary>
    Task<IPageSource> OpenAsync(string path, CancellationToken ct);
}

/// <summary>An open document. Pages count from 0.</summary>
internal interface IPageSource : IDisposable
{
    int PageCount { get; }

    /// <summary>Width of the page as it is displayed; 0 = an image.</summary>
    double WidthInches(int page);

    /// <summary>The page as it is displayed.</summary>
    /// <param name="width">In pixels; 0 = the one the OCR reads at. An image is always given whole, or with its longest side of these pixels at least if the system reduces it.</param>
    Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct);

    /// <summary>The page was read before, by another source of the same document, and what the system drew was no good (<see cref="PageReading.Redrawn"/>): from now on it is drawn in the other way.</summary>
    void DrawOtherwise(int page) { }

    /// <summary>Draws the page and reads it.</summary>
    Task<ReadPage> ReadAsync(int page, int width, ReadRequest request, CancellationToken ct);
}

/// <summary>The pixels of a page.</summary>
internal abstract class PagePicture : IDisposable
{
    public abstract int Width { get; }
    public abstract int Height { get; }

    /// <summary>What an image says of itself; 0 = nothing. That of a page of a PDF is known by who asks for it.</summary>
    public double Dpi { get; protected set; }

    /// <summary>Same way up as the dots of the image file (it may be smaller), so the file itself can take its place.</summary>
    public bool AsStored { get; protected set; } = true;

    /// <param name="turns">Quarter turns clockwise.</param>
    /// <param name="maxSide">The longest side is reduced to this when it is longer.</param>
    public abstract ScanImage Turned(int turns, int maxSide);

    public virtual void Dispose() { }
}

internal sealed class ReadRequest
{
    /// <summary>Two-letter keys; more than one, the page says which it is in.</summary>
    public IReadOnlyList<string> Languages;

    /// <summary>Quarter turns clockwise; null = found out by reading.</summary>
    public int? Turns;

    /// <summary>What the last well-read page was like: tried first, as the pages of a document usually are all the same.</summary>
    public string LikelyLanguage;
    public int LikelyTurns;

    /// <summary>How many pages it is made of, and how many of them side by side: its letters are as small as in one, so it is read with more dots.</summary>
    public int Pages = 1, Across = 1;
}

internal sealed class ReadPage : IDisposable
{
    public PageReading Reading;

    /// <summary>The page as displayed, at the width asked for; null when the system reads without handing it over, and it has to be drawn apart.</summary>
    public PagePicture Picture;
    public void Dispose() => Picture?.Dispose();
}

/// <summary>What was read in a page.</summary>
internal sealed class PageReading
{
    public string Text = "";

    /// <summary>In pixels of the page once turned, <see cref="PixelWidth"/> wide. Words on Windows, lines on the Mac.</summary>
    public List<ScanWord> Words = new();

    /// <summary>The first word of each line, as places in <see cref="Words"/>; null = not known.</summary>
    public List<int> LineStarts;
    public int WordCount;
    public int PixelWidth;

    /// <summary>Quarter turns clockwise the page as displayed needs to read upright.</summary>
    public int Turns;

    public string Language = "";
    public string LanguageName = "";

    /// <summary>It really reads as its language, so the next pages are likely to be like it.</summary>
    public bool Confident;

    /// <summary>The system does not draw it well and it was read in LaminaPDF's drawing, which blurs the letters of some scans.</summary>
    public bool Redrawn;

    /// <summary>These are not the words that were read, but those of an earlier OCR the page had.</summary>
    public bool FromBefore;

    /// <summary>Those were looked for, and there are none.</summary>
    public bool NothingBefore;

    /// <summary>
    /// The same with each box as tall as its letters. The one around something that leans is taller, and much more on the Mac, where it goes around a whole line:
    /// at 2 degrees a line of text looks twice as large, like a heading.
    /// </summary>
    /// <param name="lean">Degrees, to either side.</param>
    public PageReading Level(double lean)
    {
        if (lean == 0) return this;
        var tilt = Math.Abs(Math.Sin(lean * Math.PI / 180));
        var level = (PageReading)MemberwiseClone();
        level.Words = Words.ConvertAll(w =>
        {
            var tall = w.Width > w.Height ? Math.Max(w.Height * 0.4, w.Height - w.Width * tilt) : w.Height;
            return new ScanWord { Text = w.Text, X = w.X, Y = w.Y + (w.Height - tall) / 2, Width = w.Width, Height = tall };
        });
        return level;
    }

    /// <summary>How many words were put right by hand.</summary>
    public int Corrected;

    /// <summary>The settings it was read with, to know when it has to be read again.</summary>
    public string AskedLanguage;
    public int? AskedTurns;

    /// <summary>The page is blank and is turned another way: the few stains taken for words are nowhere in it.</summary>
    public PageReading WithoutText() => new() { PixelWidth = PixelWidth, Turns = Turns, Language = Language, LanguageName = LanguageName, Redrawn = Redrawn, AskedLanguage = AskedLanguage, AskedTurns = AskedTurns };
}

/// <summary>Pixels in memory.</summary>
internal sealed class RgbPicture : PagePicture
{
    readonly ScanImage _image;

    public RgbPicture(ScanImage image, bool asStored = true) { _image = image; Dpi = image.Dpi; AsStored = asStored; }

    public override int Width => _image.Width;
    public override int Height => _image.Height;

    public override ScanImage Turned(int turns, int maxSide)
    {
        var from = Reduced(_image, maxSide);
        turns = ((turns % 4) + 4) % 4;
        if (turns == 0) return from;
        int w = from.Width, h = from.Height, tw = turns == 2 ? w : h, th = turns == 2 ? h : w;
        var rgb = new byte[from.Rgb.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (tx, ty) = turns switch { 1 => (h - 1 - y, x), 2 => (w - 1 - x, h - 1 - y), _ => (y, w - 1 - x) };
                int i = (y * w + x) * 3, o = (ty * tw + tx) * 3;
                rgb[o] = from.Rgb[i]; rgb[o + 1] = from.Rgb[i + 1]; rgb[o + 2] = from.Rgb[i + 2];
            }
        return new ScanImage { Rgb = rgb, Width = tw, Height = th, Dpi = from.Dpi };
    }

    /// <summary>Each dot is the average of those it takes the place of.</summary>
    static ScanImage Reduced(ScanImage image, int maxSide)
    {
        var longest = Math.Max(image.Width, image.Height);
        if (longest <= maxSide) return image;
        int w = Math.Max(1, (int)Math.Round(image.Width * (double)maxSide / longest)), h = Math.Max(1, (int)Math.Round(image.Height * (double)maxSide / longest));
        var rgb = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            int y0 = (int)((long)y * image.Height / h), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * image.Height / h));
            for (var x = 0; x < w; x++)
            {
                int x0 = (int)((long)x * image.Width / w), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * image.Width / w));
                int r = 0, g = 0, b = 0, n = (y1 - y0) * (x1 - x0);
                for (var yy = y0; yy < y1; yy++)
                    for (var xx = x0; xx < x1; xx++) { var i = (yy * image.Width + xx) * 3; r += image.Rgb[i]; g += image.Rgb[i + 1]; b += image.Rgb[i + 2]; }
                var o = (y * w + x) * 3;
                rgb[o] = (byte)(r / n); rgb[o + 1] = (byte)(g / n); rgb[o + 2] = (byte)(b / n);
            }
        }
        return new ScanImage { Rgb = rgb, Width = w, Height = h, Dpi = image.Dpi * w / image.Width };
    }
}
