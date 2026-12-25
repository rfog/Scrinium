using Xunit;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Tests;

public class PaperLightTests
{
    const int W = 600, H = 800;

    /// <summary>A photographed page at 100 dpi: a light that falls towards a corner and turns yellow, a white strip on top, a black one at the left, and lines of «letters».</summary>
    static byte[] Photographed(Action<Action<int, int, int, int, (int, int, int)>> more = null)
    {
        var rgb = new byte[W * H * 3];
        void Fill(int x0, int y0, int x1, int y1, (int R, int G, int B) c)
        {
            for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) { var i = (y * W + x) * 3; rgb[i] = (byte)c.R; rgb[i + 1] = (byte)c.G; rgb[i + 2] = (byte)c.B; }
        }
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var far = (x / (double)W + y / (double)H) / 2; var i = (y * W + x) * 3;
                rgb[i] = (byte)(225 - 60 * far); rgb[i + 1] = (byte)(225 - 70 * far); rgb[i + 2] = (byte)(230 - 110 * far);
            }
        for (var line = 100; line < 700; line += 20) for (var x = 80; x < 500; x += 9) Fill(x, line, x + 3, line + 9, (40, 38, 36));
        Fill(0, 0, W, 14, (255, 255, 255));
        Fill(0, 14, 9, H, (15, 15, 15));
        more?.Invoke(Fill);
        return rgb;
    }

    static (int R, int G, int B) At(byte[] rgb, int x, int y) { var i = (y * W + x) * 3; return (rgb[i], rgb[i + 1], rgb[i + 2]); }

    [Fact]
    public void ThePaperIsTheSameEverywhereAndTheInkStays()
    {
        var even = PaperLight.Apply(Photographed(), W, H, 100, PaperLight.Even);
        var corners = new[] { (40, 40), (560, 40), (40, 760), (560, 760), (300, 6), (3, 400) }.Select(p => At(even, p.Item1, p.Item2)).ToList();
        foreach (var part in new Func<(int R, int G, int B), int>[] { c => c.R, c => c.G, c => c.B }) Assert.InRange(corners.Max(part) - corners.Min(part), 0, 8);
        Assert.InRange(At(even, 81, 304).R, 0, 70);
    }

    [Fact]
    public void WhitePaperIsWhite()
    {
        // What shows through from the other side, a pencil, and a speck
        var white = PaperLight.Apply(Photographed(fill => { fill(200, 730, 230, 740, (178, 172, 150)); fill(300, 730, 330, 733, (110, 108, 100)); fill(400, 750, 402, 752, (60, 60, 60)); }), W, H, 100, PaperLight.White, clean: true);
        foreach (var (x, y) in new[] { (40, 40), (560, 760), (300, 6), (3, 400), (215, 735), (401, 751) }) Assert.Equal((255, 255, 255), At(white, x, y));
        Assert.InRange(At(white, 315, 731).R, 0, 190);
        Assert.InRange(At(white, 81, 304).R, 0, 80);
    }

    [Fact]
    public void APhotographOnThePageKeepsItsLightParts()
    {
        var white = PaperLight.Apply(Photographed(fill => { fill(150, 200, 450, 500, (90, 60, 50)); fill(250, 300, 350, 400, (150, 170, 120)); }), W, H, 100, PaperLight.White);
        var (r, g, b) = At(white, 300, 350);
        Assert.True(g > r && r > b && g < 245, $"{r},{g},{b}");
        Assert.InRange(At(white, 200, 250).R, 80, 150);
    }

    [Fact]
    public void WithoutPaperNothingIsDone()
    {
        var cover = new byte[W * H * 3];
        for (var i = 0; i < W * H; i++) { cover[i * 3] = (byte)(i % W / 4); cover[i * 3 + 1] = 30; cover[i * 3 + 2] = (byte)(i / W / 5); }
        Assert.Same(cover, PaperLight.Apply(cover, W, H, 100, PaperLight.White));
        Assert.Null(PaperLight.Colour(cover, W, H));
        var page = Photographed();
        Assert.Same(page, PaperLight.Apply(page, W, H, 100, PaperLight.AsItIs));
    }

    /// <summary>A cover laid open: a blue back and a cream front. Each is right as it is, and evened as one sheet both took the colour in between.</summary>
    [Fact]
    public void TwoPapersAtOnceStayAsTheyAre()
    {
        var cover = new byte[W * H * 3];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                // The spine goes from one to the other little by little
                var t = Math.Clamp((x - 200) / 200.0, 0, 1); var i = (y * W + x) * 3;
                cover[i] = (byte)(150 + 80 * t); cover[i + 1] = (byte)(190 + 20 * t); cover[i + 2] = (byte)(225 - 55 * t);
            }
        Assert.Same(cover, PaperLight.Apply(cover, W, H, 100, PaperLight.White));
    }

    [Fact]
    public void ABluePaperIsNotWhitened()
    {
        var cover = new byte[W * H * 3];
        for (var i = 0; i < W * H; i++) { cover[i * 3] = 202; cover[i * 3 + 1] = 220; cover[i * 3 + 2] = 219; }
        var (r, _, b) = At(PaperLight.Apply(cover, W, H, 100, PaperLight.White), 300, 400);
        Assert.InRange(r, 195, 210); Assert.InRange(b, 212, 226);
    }

    /// <summary>With yellow paper the whole page counted as coloured; once white, only the drawing says so.</summary>
    [Theory]
    [InlineData(178, 128, 126, false)]
    [InlineData(60, 57, 52, true)]
    public void ADullDrawingOnWhitePaperKeepsItsColour(byte red, byte green, byte blue, bool gray)
    {
        var rgb = Enumerable.Repeat((byte)255, W * H * 3).ToArray();
        for (var y = 200; y < 600; y++) for (var x = 100 + y % 40; x < 500; x += 40) for (var k = 0; k < 4; k++) { var i = (y * W + x + k) * 3; (rgb[i], rgb[i + 1], rgb[i + 2]) = (red, green, blue); }
        var options = MrcOptions.From(1, 1, true); options.FaintStrokes = true;
        Assert.Equal(gray, MrcBuilder.Build(rgb, W, H, 100, options, None).Gray);
    }

    /// <summary>The pages of a book take one colour; another paper, as the inside of the covers, keeps its own.</summary>
    [Fact]
    public void ThePagesShareTheColourOfTheirPaper()
    {
        static OcrProjectPage Page(params double[] colour) => new() { PaperColour = colour.Length == 0 ? null : colour };
        var project = new OcrProject(false, new[] { Page(210, 215, 220), Page(220, 215, 205), Page(215, 214, 212), Page(120, 160, 200), Page(), Page(202, 220, 219) }, new());
        Assert.Equal(project.PaperOf(0), project.PaperOf(1));
        Assert.Equal(project.PaperOf(0), project.PaperOf(2));
        Assert.Null(project.PaperOf(3));
        Assert.Null(project.PaperOf(4));
        Assert.Null(project.PaperOf(5)); // near in lightness, but blue
        var before = project.PaperOf(0);
        project.KeepUsual(true);
        for (var i = 1; i < 6; i++) project.Pages[i].PaperColour = new double[] { 230, 225, 215 };
        Assert.Equal(before, project.PaperOf(0));
        project.KeepUsual(false);
        Assert.NotEqual(before, project.PaperOf(0));
    }

    /// <summary>A pencil line fainter than any letter, and a wide stroke that the scanner sharpened: dark edges and a lighter middle.</summary>
    [Fact]
    public void FaintStrokesAreDrawnOnlyOnEvenPaper()
    {
        const int W = 300, H = 400;
        var rgb = Enumerable.Repeat((byte)255, W * H * 3).ToArray();
        void Fill(int x0, int y0, int x1, int y1, byte v) { for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) for (var k = 0; k < 3; k++) rgb[(y * W + x) * 3 + k] = v; }
        for (var y = 30; y < 200; y += 20) for (var x = 30; x < 270; x += 12) Fill(x, y, x + 3, y + 10, 20);
        double Ink(bool faint)
        {
            var options = MrcOptions.From(1, 1, true); options.FaintStrokes = faint;
            return double.Parse(MrcBuilder.Build(rgb, W, H, 300, options, None).Info.Split("mask=")[1].Split('%')[0], System.Globalization.CultureInfo.InvariantCulture);
        }
        var letters = Ink(true);
        Assert.Equal(letters, Ink(false));
        Fill(30, 250, 270, 252, 180);
        Assert.Equal(letters, Ink(false));
        Assert.True(Ink(true) > letters);
        Fill(30, 250, 270, 252, 255);
        Fill(100, 300, 109, 380, 110); Fill(102, 300, 107, 380, 185);
        // Without them it comes out hollow
        Assert.True(Ink(true) > Ink(false), $"{Ink(true)} > {Ink(false)}");
    }

    static byte[] None(byte[] rgb, int width, int height, bool gray, int quality) => new byte[1];
}
