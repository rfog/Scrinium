using Scrinium.Search.Scan;
using Xunit;

/// <summary>Made-up pages like those of the scans it was measured with: 340 pages of two novels, an essay and two magazines.</summary>
public sealed class PageClassifierTests
{
    const int W = 600, H = 900;
    readonly byte[] _rgb = new byte[W * H * 3];
    readonly List<ScanWord> _words = new();

    void Fill(int x0, int y0, int w, int h, Func<int, int, (int R, int G, int B)> colour)
    {
        for (var y = y0; y < y0 + h; y++)
            for (var x = x0; x < x0 + w; x++)
            {
                var (r, g, b) = colour(x, y);
                var i = (y * W + x) * 3;
                _rgb[i] = (byte)r; _rgb[i + 1] = (byte)g; _rgb[i + 2] = (byte)b;
            }
    }

    /// <summary>Yellow paper, darker towards the spine and with the black edge of the scanner.</summary>
    void Paper()
    {
        Fill(0, 0, W, H, (x, y) => { var shade = 240 - Math.Max(0, x - 450) / 3 - y / 30; return (shade, shade - 12, shade - 45 - x / 20); });
        Fill(0, 0, 14, H, (_, _) => (15, 15, 15));
    }

    void Lines(int from, int to, bool read = true)
    {
        for (var y = from; y < to; y += 22)
            for (var x = 60; x < 520; x += 58)
            {
                Fill(x, y, 48, 11, (px, py) => (px / 3 + py / 4) % 2 == 0 ? (40, 38, 35) : (225, 212, 180));
                if (read) _words.Add(new ScanWord { Text = "palabra", X = x, Y = y, Width = 48, Height = 11 });
            }
    }

    static (int, int, int) Photo(int x, int y) => (60 + x * 7 % 130, 50 + (x + y) * 5 % 120, 40 + y * 3 % 110);

    PageType Type() => PageClassifier.Classify(new ScanImage { Rgb = _rgb, Width = W, Height = H }, _words, W);

    [Fact] public void BadlyLitPaperIsBlank() { Paper(); Assert.Equal(PageType.Blank, Type()); }
    [Fact] public void LettersOnBadlyLitPaperAreText() { Paper(); Lines(60, 820); Assert.Equal(PageType.Text, Type()); }

    [Fact]
    public void ASingleWordIsText()
    {
        Paper();
        Fill(200, 300, 180, 40, (x, _) => x / 8 % 2 == 0 ? (20, 20, 20) : (230, 220, 190));
        _words.Add(new ScanWord { Text = "JulioVerne", X = 200, Y = 300, Width = 180, Height = 40 });
        Assert.Equal(PageType.Text, Type());
    }

    [Fact] public void APictureAmongTheTextIsMixed() { Paper(); Lines(60, 400); Fill(120, 450, 340, 260, Photo); Lines(740, 830); Assert.Equal(PageType.Mixed, Type()); }
    [Fact] public void AnEngravingWithItsCaptionIsAPicture() { Paper(); Fill(80, 100, 420, 620, Photo); Lines(760, 770); Assert.Equal(PageType.Picture, Type()); }
    [Fact] public void APhotographThatFillsThePageIsAPictureAlsoWithSomeTextOnIt() { Fill(0, 0, W, H, Photo); Lines(60, 160); Assert.Equal(PageType.Picture, Type()); }
    [Fact] public void ADarkCoverIsAPicture() { Fill(0, 0, W, H, (_, _) => (15, 10, 90)); Assert.Equal(PageType.Picture, Type()); }

    /// <summary>What was read is what tells letters from drawings, and it may have been read on a larger drawing.</summary>
    [Fact]
    public void TheWordsAreOfTheirOwnSize()
    {
        Paper(); Lines(60, 820);
        foreach (var word in _words) { word.X *= 3; word.Y *= 3; word.Width *= 3; word.Height *= 3; }
        Assert.Equal(PageType.Text, PageClassifier.Classify(new ScanImage { Rgb = _rgb, Width = W, Height = H }, _words, W * 3));
    }
}
