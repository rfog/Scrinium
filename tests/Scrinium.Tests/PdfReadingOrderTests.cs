using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Scrinium.Search.Extraction;
using Xunit;

namespace Scrinium.Tests;

/// <summary>The words of a PDF come out as they are read, so a phrase can be found.</summary>
public class PdfReadingOrderTests
{
    static readonly string[] Lines =
    {
        "La biblioteca municipal abrió sus puertas una mañana", "de otoño cuando los primeros lectores esperaban en",
        "la plaza y el archivero había ordenado durante meses", "los periódicos antiguos y las cartas de los vecinos"
    };

    [Fact]
    public void WordsEachAtItsOwnHeightKeepTheOrderOfTheLine()
    {
        var jitter = new[] { 0, 1.7, -1.2, 0.8, 2.1, -0.6, 1.1 };
        var text = Read((gfx, font) =>
        {
            for (var l = 0; l < Lines.Length; l++)
            {
                double x = 40;
                var words = Lines[l].Split(' ');
                for (var w = 0; w < words.Length; w++)
                {
                    gfx.DrawString(words[w] + " ", font, XBrushes.Black, x, 80 + l * 16 + jitter[(w * 3 + l) % jitter.Length]);
                    x += gfx.MeasureString(words[w] + "n", font).Width;
                }
            }
        });
        Assert.Equal(string.Join(" ", Lines), text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)] // the lines of a column are not level with those of the other
    public void OneColumnIsReadAfterTheOther(double shift)
    {
        var text = Read((gfx, font) =>
        {
            for (var l = 0; l < Lines.Length; l++) gfx.DrawString(Lines[l], font, XBrushes.Black, 30, 80 + l * 14);
            for (var l = 0; l < Lines.Length; l++) gfx.DrawString(Lines[l].ToUpperInvariant(), font, XBrushes.Black, 320, 80 + shift + l * 14);
        });
        Assert.Equal(string.Join(" ", Lines) + " " + string.Join(" ", Lines).ToUpperInvariant(), text);
    }

    [Fact]
    public void APageWrittenInAnyOrderIsReadByItsLines()
    {
        var text = Read((gfx, font) =>
        {
            var pieces = new List<(string Word, double X, double Y)>();
            for (var l = 0; l < Lines.Length; l++)
            {
                double x = 40;
                foreach (var word in Lines[l].Split(' '))
                {
                    pieces.Add((word, x, 80 + l * 16));
                    x += gfx.MeasureString(word + "n", font).Width;
                }
            }
            for (var start = 6; start >= 0; start--)
                for (var i = start; i < pieces.Count; i += 7) gfx.DrawString(pieces[i].Word, font, XBrushes.Black, pieces[i].X, pieces[i].Y);
        });
        Assert.Equal(string.Join(" ", Lines), text);
    }

    static string Read(Action<XGraphics, XFont> draw)
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        (page.Width, page.Height) = (XUnit.FromPoint(600), XUnit.FromPoint(800));
        using (var gfx = XGraphics.FromPdfPage(page)) draw(gfx, new XFont("Arial", 10));
        using var stream = new MemoryStream();
        document.Save(stream, false);
        stream.Position = 0;
        return string.Join(" ", new PdfTextExtractor().Extract(stream, "orden.pdf").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
    }
}
