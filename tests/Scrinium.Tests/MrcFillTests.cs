using System.Globalization;
using Scrinium.Search.Scan;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>What is neither paper nor lettering on a page of text: until 3.21.5 the background was cleared of it and the mask did not draw it either.</summary>
public class MrcFillTests
{
    const int W = 1240, H = 1754; // A4 at 150 dpi

    static byte[] Page(Action<Action<int, int, int, int, Func<int, int, (int, int, int)>>> more)
    {
        var rgb = new byte[W * H * 3];
        void Fill(int x0, int y0, int w, int h, Func<int, int, (int, int, int)> colour)
        {
            for (var y = y0; y < y0 + h; y++)
                for (var x = x0; x < x0 + w; x++)
                {
                    var (r, g, b) = colour(x, y);
                    var i = (y * W + x) * 3;
                    rgb[i] = (byte)r; rgb[i + 1] = (byte)g; rgb[i + 2] = (byte)b;
                }
        }
        Fill(0, 0, W, H, (_, _) => (245, 240, 225));
        for (var line = 0; line < 40; line++)
            for (var stroke = 0; stroke < 100; stroke++) Fill(120 + stroke * 10, 300 + line * 25, 3, 12, (_, _) => (15, 15, 15));
        more(Fill);
        return rgb;
    }

    static MrcPage Build(byte[] rgb, int blackness = 0) => MrcBuilder.Build(rgb, W, H, 150, MrcOptions.From(1, 1, true, blackness), (rgb, _, _, _, _) => rgb);

    static double Mask(MrcPage page) => double.Parse(page.Info.Split("mask=")[1].Split('%')[0], CultureInfo.InvariantCulture);

    static (int R, int G, int B) At(byte[] layer, int width, int height, int x, int y)
    {
        var i = (y * height / H * width + x * width / W) * 3;
        return (layer[i], layer[i + 1], layer[i + 2]);
    }

    [Fact]
    public void AnEvenBandOfColourIsDrawnByTheMask()
    {
        var plain = Build(Page(_ => { }));
        var page = Build(Page(fill => fill(120, 150, 300, 60, (_, _) => (30, 80, 180))));
        Assert.Equal(PageKind.Text, page.Kind);
        Assert.InRange(Mask(page) - Mask(plain), 0.7, 0.95); // the band is 0.83 % of the sheet
        var (r, _, b) = At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 270, 180);
        Assert.True(b > 150 && r < 60, $"{r}, {b}");
        // and the lettering keeps its own colour
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 600, 800).B, 0, 40);
    }

    [Fact]
    public void AGreyBoxDoesNotComeOutBlack()
    {
        var page = Build(Page(fill => fill(120, 1400, 300, 60, (_, _) => (140, 140, 140))));
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 270, 1430).G, 125, 155);
    }

    /// <summary>Grey lettering over the usual one, a red heading and a grey box.</summary>
    static byte[] Inks() => Page(fill =>
    {
        for (var line = 0; line < 40; line++)
            for (var stroke = 0; stroke < 100; stroke++) fill(120 + stroke * 10, 300 + line * 25, 3, 12, (_, _) => (70, 66, 60));
        for (var stroke = 0; stroke < 40; stroke++) fill(120 + stroke * 10, 150, 4, 40, (_, _) => (190, 30, 30));
        for (var stroke = 0; stroke < 20; stroke++) fill(700 + stroke * 10, 150, 4, 40, (_, _) => (152, 149, 114));
        fill(120, 1450, 300, 60, (_, _) => (140, 140, 140));
    });

    [Theory]
    [InlineData(0, 55, 80)]
    [InlineData(1, 25, 42)]
    [InlineData(2, 0, 3)]
    public void OnlyTheGreyLetteringGetsDarker(int blackness, int from, int to)
    {
        var page = Build(Inks(), blackness);
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 600, 800).G, from, to);
        var red = At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 300, 170);
        Assert.True(red.R > 170 && red.G < 50, $"{red}");
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 800, 170).G, 140, 158); // dull gold
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 270, 1480).G, 125, 155);
        Assert.Equal(Build(Inks()).Mask, page.Mask); // the strokes are the same
        Assert.Equal(Build(Inks()).Background, page.Background);
    }

    [Theory]
    [InlineData(152, 149, 114)] // a gold caption, too dull to count as a clear colour
    [InlineData(150, 150, 150)]
    public void LightLetteringKeepsItsColour(int r, int g, int b)
    {
        var page = Build(Page(fill => { for (var stroke = 0; stroke < 40; stroke++) fill(120 + stroke * 10, 150, 4, 40, (_, _) => (r, g, b)); }));
        var found = At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 300, 170);
        Assert.True(Math.Abs(found.R - r) < 8 && Math.Abs(found.G - g) < 8 && Math.Abs(found.B - b) < 8, $"{found}");
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 600, 800).G, 0, 25);
    }

    [Fact]
    public void BrownishInkOfOldPaperGetsBlackToo()
    {
        var page = Build(Page(fill => { for (var stroke = 0; stroke < 40; stroke++) fill(120 + stroke * 10, 150, 4, 40, (_, _) => (80, 62, 50)); }), 2);
        Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, 300, 170).R, 0, 3);
    }

    [Fact]
    public void TheSoftEdgesOfBlackLetteringDoNotCount()
    {
        // Every stroke with a grey edge, as a scanner leaves it
        var page = Build(Page(fill => { for (var line = 0; line < 40; line++) for (var stroke = 0; stroke < 100; stroke++) fill(123 + stroke * 10, 300 + line * 25, 1, 12, (_, _) => (110, 108, 102)); }));
        for (var y = 310; y < 1200; y += 40)
            for (var x = 130; x < 1000; x += 40) Assert.InRange(At(page.Foreground, page.ForegroundWidth, page.ForegroundHeight, x, y).G, 0, 30);
    }

    [Fact]
    public void ASmallPictureStaysInTheBackground()
    {
        var page = Build(Page(fill => fill(120, 1400, 180, 120, (x, _) => (120 + (x - 120) / 2, 110, 210 - (x - 120) / 2))));
        Assert.Equal(PageKind.Mixed, page.Kind);
        var (r, g, b) = At(page.Background, page.BackgroundWidth, page.BackgroundHeight, 210, 1460);
        Assert.True(Math.Abs(r - 165) < 15 && Math.Abs(g - 110) < 15 && Math.Abs(b - 165) < 15, $"{r}, {g}, {b}");
    }

    [Fact]
    public void TheGreyShadowAtTheEdgeOfTheSheetStillGoes()
    {
        var plain = Build(Page(_ => { }));
        var page = Build(Page(fill => fill(0, 0, 12, H, (_, _) => (120, 120, 120))));
        Assert.InRange(Mask(page) - Mask(plain), 0, 0.5); // it is 0.97 % of the sheet
        Assert.True(At(page.Background, page.BackgroundWidth, page.BackgroundHeight, 5, 900).G > 200);
    }
}
