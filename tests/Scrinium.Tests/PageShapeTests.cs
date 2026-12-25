using Xunit;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Tests;

public class PageShapeTests
{
    const int W = 900, H = 1300;
    static readonly PixelBox All = new(0, 0, W, H);

    /// <summary>A page of «words» of several «letters»; the lines go from x 130 to about 770 and from y 150 to 1150.</summary>
    static ScanImage Page(Action<Action<int, int, int, int, byte>> more = null, int first = 150, int right = 760)
    {
        var rgb = Enumerable.Repeat((byte)225, W * H * 3).ToArray();
        void Fill(int x0, int y0, int x1, int y1, byte v) { for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) for (var k = 0; k < 3; k++) rgb[(y * W + x) * 3 + k] = v; }
        for (var y = first; y < 1150; y += 26) for (var x = 130; x < right; x += x % 5 == 0 ? 11 : 18) Fill(x, y, x + 7, y + 12, 30);
        more?.Invoke(Fill);
        return new ScanImage { Rgb = rgb, Width = W, Height = H };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1.2)]
    [InlineData(-3.5)]
    public void ALeaningPageIsPutStraight(double lean)
    {
        var leaning = PageCut.Apply(Page(), lean, All);
        var angle = PageShape.Measure(leaning).Angle;
        Assert.InRange(angle + lean, -0.1, 0.1);
        if (lean == 0) Assert.Equal(0, angle);
    }

    [Fact]
    public void WithoutLinesNothingIsTurned()
    {
        var random = new Random(3);
        var drawing = new ScanImage { Rgb = Enumerable.Repeat((byte)230, W * H * 3).ToArray(), Width = W, Height = H };
        for (var n = 0; n < 300; n++)
        {
            int x0 = random.Next(100, 780), y0 = random.Next(100, 1180);
            for (var y = y0; y < y0 + 9; y++) for (var x = x0; x < x0 + 9; x++) for (var k = 0; k < 3; k++) drawing.Rgb[(y * W + x) * 3 + k] = 40;
        }
        Assert.Equal(0, PageShape.Measure(drawing).Angle);
    }

    /// <summary>The black of the scanner at the right and a white strip on top go; the margins and the page number, near the edge, stay.</summary>
    [Fact]
    public void OnlyWhatIsNotOfThePageIsCut()
    {
        var shape = PageShape.Measure(Page(fill => { fill(860, 0, W, H, 12); fill(0, 0, W, 26, 255); fill(440, 1235, 448, 1249, 30); }));
        Assert.InRange(shape.Sheet.Right, 0.945, 0.957);
        Assert.InRange(shape.Sheet.Top, 0.018, 0.026);
        Assert.Equal((0, 1), (shape.Sheet.Left, shape.Sheet.Bottom));
        Assert.InRange(shape.Printed.Value.Left, 0.14, 0.146);
        Assert.InRange(shape.Printed.Value.Bottom, 0.955, 0.965);
    }

    /// <summary>The black of the scanner that goes round a corner is one stain as large as the page, and is still not of it.</summary>
    [Fact]
    public void ABlackCornerIsCut()
    {
        var sheet = PageShape.Measure(Page(fill => { fill(860, 0, W, H, 12); fill(0, 1260, W, H, 12); })).Sheet;
        Assert.InRange(sheet.Right, 0.945, 0.957);
        Assert.InRange(sheet.Bottom, 0.96, 0.971);
    }

    /// <summary>A page photographed on something dark, that is seen all around it.</summary>
    [Theory]
    [InlineData(12, 0)]
    [InlineData(40, 0)]
    [InlineData(60, 0)]
    [InlineData(60, 1.5)]
    [InlineData(100, 0)]
    public void ABlackFrameIsCut(int wide, double lean)
    {
        var page = PageCut.Apply(Page(fill => { fill(0, 0, wide, H, 12); fill(W - wide, 0, W, H, 12); fill(0, 0, W, wide, 12); fill(0, H - wide, W, H, 12); }), lean, All);
        var sheet = PageShape.Measure(page).Sheet;
        double x = (double)wide / W, y = (double)wide / H;
        Assert.InRange(sheet.Left, x - 0.002, x + 0.012); Assert.InRange(1 - sheet.Right, x - 0.002, x + 0.012);
        Assert.InRange(sheet.Top, y - 0.002, y + 0.012); Assert.InRange(1 - sheet.Bottom, y - 0.002, y + 0.012);
    }

    /// <summary>When it leans less than a dot in all its length, a sliver of it is left apart, as thin as a dot, that is not a letter.</summary>
    [Fact]
    public void ASliverBesideTheBlackIsNotALetter()
    {
        var sheet = PageShape.Measure(Page(fill => { fill(W - 60, 0, W, H, 12); fill(W - 62, 1080, W - 61, 1100, 12); })).Sheet;
        Assert.InRange(1 - sheet.Right, 60.0 / W, 60.0 / W + 0.012);
    }

    /// <summary>A photograph that fills the page, with a sky that gets darker towards the top; and the same with the black of the scanner above.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    public void ASkyIsNotAnEdge(int black)
    {
        var rgb = new byte[W * H * 3];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var light = y < black ? 0 : Math.Min(1, 0.35 + y / 400.0);
                var i = (y * W + x) * 3;
                (rgb[i], rgb[i + 1], rgb[i + 2]) = ((byte)(60 * light), (byte)(90 * light), (byte)(160 * light));
            }
        var sheet = PageShape.Measure(new ScanImage { Rgb = rgb, Width = W, Height = H }).Sheet;
        Assert.InRange(sheet.Top, (double)black / H, black == 0 ? 0 : (double)black / H + 0.012);
        Assert.Equal((0, 1, 1), (sheet.Left, sheet.Right, sheet.Bottom));
    }

    /// <summary>Further in than the black there is only the picture, and the paper is known by the rest of the side.</summary>
    [Fact]
    public void TheBlackUnderAPictureIsCut()
    {
        var sheet = PageShape.Measure(Page(fill => { fill(200, 850, 660, 1180, 120); fill(0, H - 60, W, H, 12); })).Sheet;
        Assert.InRange(1 - sheet.Bottom, 60.0 / H - 0.002, 60.0 / H + 0.012);
    }

    /// <summary>A line printed around the page is of the page.</summary>
    [Fact]
    public void AFramePrintedOnThePaperStays()
    {
        var shape = PageShape.Measure(Page(fill => { fill(50, 50, 54, H - 50, 30); fill(W - 54, 50, W - 50, H - 50, 30); fill(50, 50, W - 50, 54, 30); fill(50, H - 54, W - 50, H - 50, 30); }));
        Assert.Equal(PageBox.Whole, shape.Sheet);
        Assert.InRange(shape.Printed.Value.Left, 0.05, 0.06);
    }

    /// <summary>Its white margins are paper, although the picture beside them is much darker.</summary>
    [Fact]
    public void AMarginBesideAPictureIsNotAnEdge() =>
        Assert.Equal(PageBox.Whole, PageShape.Measure(Page(fill => fill(70, 200, 830, 800, 110))).Sheet);

    [Fact]
    public void TheWordsGoWithThePicture()
    {
        const double Lean = -2;
        var leaning = PageCut.Apply(Page(fill => fill(300, 60, 340, 80, 30)), Lean, All);
        // Where the lone word ended, as an OCR that read the picture at half its size would say
        int x0 = W, y0 = H, x1 = 0, y1 = 0;
        for (var y = 40; y < 125; y++) for (var x = 250; x < 400; x++) if (leaning.Rgb[(y * W + x) * 3] < 120) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x + 1); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y + 1); }
        var word = new ScanWord { Text = "a", X = x0 / 2.0, Y = y0 / 2.0, Width = (x1 - x0) / 2.0, Height = (y1 - y0) / 2.0 };
        var frame = new PageFrame(-Lean, new(100, 40, 800, 1200), new(80, 10, 820, 1210));
        var moved = Assert.Single(frame.Move(new[] { word, new ScanWord { Text = "fuera", X = 5, Y = 5, Width = 10, Height = 5 } }, 2, W, H));
        Assert.InRange(moved.X, 217, 223); Assert.InRange(moved.Y, 47, 53);
        Assert.InRange(moved.Width, 37, 43); Assert.InRange(moved.Height, 17, 23);
        var made = frame.Apply(leaning);
        Assert.Equal((740, 1200), (made.Width, made.Height));
        Assert.InRange(made.Rgb[(60 * 740 + 240) * 3], 0, 60);
        Assert.InRange(made.Rgb[(3 * 740 + 3) * 3], 220, 230); // the paper added goes on as that of the page
    }

    static OcrProjectPage Known(PageType type, PageBox sheet, PageBox? printed, double width = 5, double height = 8, int turns = 0) =>
        new() { FoundType = type, Width = width, Height = height, ShapeTurns = turns, FoundTurns = turns, Shape = new PageShape { Sheet = sheet, Printed = printed } };

    [Fact]
    public void ThePagesAreMadeAlike()
    {
        var text = new PageBox(0.1, 0.1, 0.9, 0.9);
        var project = new OcrProject(false, new[]
        {
            Known(PageType.Text, PageBox.Whole, text), Known(PageType.Text, PageBox.Whole, text), Known(PageType.Text, new(0, 0, 0.9, 1), new(0.02, 0.12, 0.82, 0.92)),
            Known(PageType.Text, PageBox.Whole, text, 8, 5, 1) /* lying */, Known(PageType.Picture, PageBox.Whole, null, 11, 8),
        }, new() { Margins = 2 });
        var format = project.Format();
        Assert.Equal((5, 8), (format.Width, format.Height));

        PageFrame Of(int page, PageBox sheet, PageBox? printed, PageType type, int w = 500, int h = 800) => PageFrame.Of(w, h, 0, sheet, printed, type, format, 5.0 / 500);
        var moved = Of(2, new(0, 0, 0.9, 1), new(0.02, 0.12, 0.82, 0.92), PageType.Text).Window;
        Assert.Equal((500, 800), (moved.Width, moved.Height));
        Assert.InRange(10 - moved.Left, 49, 51); // its text is where that of the others is
        Assert.InRange(96 - moved.Top, 79, 81);
        // The beginning of a chapter stays lower
        Assert.Equal(0, Of(0, PageBox.Whole, new(0.1, 0.35, 0.9, 0.9), PageType.Text).Window.Top);
        // Another size is another size, and nothing printed is lost
        Assert.Equal(1100, Of(4, PageBox.Whole, null, PageType.Picture, 1100).Window.Width);
        var wide = Of(0, PageBox.Whole, new(0, 0, 1, 1), PageType.Text, 560).Window;
        Assert.Equal(560, wide.Width);
    }

    [Fact]
    public void ACropTurnsWithThePage()
    {
        var crop = new PageCrop(new(0.1, 0.2, 0.7, 0.9), 1);
        Assert.Equal(crop.Box, crop.At(1));
        var once = crop.At(2);
        Assert.Equal((0.1, 0.1, 0.8, 0.7), (Math.Round(once.Left, 6), Math.Round(once.Top, 6), Math.Round(once.Right, 6), Math.Round(once.Bottom, 6)));
        Assert.Equal(crop.At(1), crop.At(5));
    }
}
