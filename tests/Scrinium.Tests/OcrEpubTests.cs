using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Scrinium.Ocr;
using Scrinium.Search.Scan;
using Xunit;

namespace Scrinium.Tests;

public sealed class OcrEpubTests
{
    const double Letter = 14, High = 24, Left = 100, Right = 900;

    /// <summary>A page of 1000 dots, each line in its place.</summary>
    static PageReading Page(bool wholeLines, params (double X, double Y, string Text)[] lines)
    {
        var reading = new PageReading { PixelWidth = 1000, Language = "es", Confident = true, LineStarts = new() };
        foreach (var (left, y, text) in lines)
        {
            reading.LineStarts.Add(reading.Words.Count);
            var x = left;
            foreach (var word in wholeLines ? new[] { text } : text.Split(' '))
            {
                reading.Words.Add(new ScanWord { Text = word, X = x, Y = y, Width = word.Length * Letter, Height = High });
                x += (word.Length + 1) * Letter;
            }
        }
        reading.Text = string.Join("\n", lines.Select(l => l.Text));
        reading.WordCount = lines.Sum(l => l.Text.Split(' ').Length);
        return reading;
    }

    /// <summary>Lines one under the other; one that begins with «&gt;» is indented.</summary>
    static PageReading Body(bool wholeLines, string header, string number, params string[] lines) =>
        Page(wholeLines, lines.Select((l, i) => (l[0] == '>' ? Left + 40 : Left, 200 + i * 36.0, l.TrimStart('>'))).Prepend((400.0, 80.0, header)).Append((490.0, 1300.0, number)).ToArray());

    static List<EpubBlock> Blocks(IEnumerable<PageReading> pages, params EpubChapter[] chapters) =>
        EpubText.Of(pages.Select((p, i) => new EpubSource(i, p, PageType.Text, 1.4, Array.Empty<PageBox>(), PageBox.Whole)).ToList(), chapters, null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the Mac gives whole lines
    public void TheLinesBecomeParagraphsAlsoFromAPageToTheNext(bool wholeLines)
    {
        var full = "el viento soplaba con fuerza sobre la cubierta del barco y"; // 57 letters, the whole width
        var blocks = Blocks(new[]
        {
            Body(wholeLines, "LA ISLA", "11", ">" + full[3..], full, "ya no quedaba nadie.", ">—¿Quién va? —dijo el capitán.", ">Nadie respondió, y " + full[..35], full, full, "se quedó en su cama-"),
            Body(wholeLines, "LA ISLA", "12", "rote toda la noche.", ">" + full[3..], full, full, "fin.", ">Otro párrafo.", ">Y " + full[..52], full, full),
            Body(wholeLines, "LA ISLA", "13", "terminó así.", ">" + full[3..], full, full, "fin.", ">Otro párrafo.", ">Y " + full[..52], full, "acabó."),
        });
        var text = blocks.Select(b => b.Text).ToList();
        Assert.All(blocks, b => Assert.Equal(EpubPiece.Paragraph, b.Kind));
        Assert.DoesNotContain(text, t => t.Contains("LA ISLA") || t.Contains("11") || t.Contains("12"));
        Assert.EndsWith("ya no quedaba nadie.", text[0]);
        Assert.Equal("—¿Quién va? —dijo el capitán.", text[1]);
        Assert.EndsWith("se quedó en su camarote toda la noche.", text[2]);
        Assert.Contains(text, t => t.EndsWith("barco y terminó así."));
        Assert.Equal(9, text.Count);
    }

    [Fact]
    public void TheTitleOfAChapterIsNotRepeatedInTheText()
    {
        var page = Page(false, (420, 200, "CAPÍTULO II"), (380, 260, "EL NAUFRAGIO"), (Left, 400, "Era de noche y nadie esperaba que el mar se levantase así"), (Left, 436, "contra el barco."));
        var blocks = Blocks(new[] { page }, new EpubChapter(0, "CAPÍTULO II. EL NAUFRAGIO", "Capítulo ll. El naufragio", 0));
        Assert.Equal(new[] { EpubPiece.Chapter, EpubPiece.Paragraph }, blocks.Select(b => b.Kind));
        Assert.Equal("Capítulo II. El naufragio", blocks[0].Text);
        Assert.StartsWith("Era de noche", blocks[1].Text);
    }

    [Fact]
    public void EachColumnIsReadAfterTheOther()
    {
        var lines = new List<(double, double, string)>();
        for (var i = 0; i < 6; i++) { lines.Add((100, 200 + i * 36, "uno dos tres cuatro cinco")); lines.Add((520, 200 + i * 36, "seis siete ocho nueve diez")); }
        var text = string.Join(" ", Blocks(new[] { Page(false, lines.ToArray()) }).Select(b => b.Text));
        Assert.DoesNotContain("cinco seis siete ocho nueve diez uno", text);
        Assert.Contains("cinco uno dos tres", text);
        Assert.True(text.LastIndexOf("uno dos") < text.IndexOf("seis siete"));
    }

    [Fact]
    public void ThePictureGoesWhereItIsInThePage()
    {
        var page = Page(false, (Left, 100, "Esto va antes de la fotografía."), (Left, 1100, "Y esto va después de ella, en una línea que llega al borde"), (Left, 1136, "de la página."));
        var source = new EpubSource(0, page, PageType.Mixed, 1.4, new[] { new PageBox(0.2, 0.2, 0.8, 0.6) }, PageBox.Whole);
        Assert.Equal(new[] { "Esto va antes de la fotografía.", "", "Y esto va después de ella, en una línea que llega al borde de la página." }, EpubText.Of(new[] { source }, Array.Empty<EpubChapter>(), null).Select(b => b.Text));
    }

    [Fact]
    public void APictureOfTheStraightPageIsFoundInTheLeaningOne()
    {
        const int Wide = 1000, Tall = 1400;
        var cut = new PixelBox(60, 80, 950, 1330);
        var word = new Scrinium.Search.Scan.ScanWord { Text = "x", X = 700, Y = 1000, Width = 20, Height = 20 };
        var there = Scrinium.Search.Scan.PageCut.Words(new[] { word }, 1, Wide, Tall, 3, cut).Single();
        double x = (there.X + there.Width / 2) / cut.Width, y = (there.Y + there.Height / 2) / cut.Height;
        var back = OcrProcess.AsRead(new(x - 0.1, y - 0.1, x + 0.1, y + 0.1), new(3, cut, cut), Wide, Tall);
        Assert.Equal(710, (back.Left + back.Right) / 2 * Wide, 3);
        Assert.Equal(1010, (back.Top + back.Bottom) / 2 * Tall, 3);
        Assert.Equal(0.2 * cut.Width / Wide, back.Width, 6);
    }

    [Fact]
    public void TheBookIsAValidEpub()
    {
        var picture = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(picture, new byte[] { 1, 2, 3 });
            var photo = new EpubBlock { Kind = EpubPiece.Picture };
            var book = new EpubBook
            {
                Title = "Uno & <dos>", Author = "A \"B\"", Cover = (picture, 10, 20), Pictures = { [photo] = (picture, 10, 20) },
                Blocks = { new() { Kind = EpubPiece.Paragraph, Text = "Antes\u0001 de \U0001F600 < todo" }, new() { Kind = EpubPiece.Chapter, Text = "Parte I" }, new() { Kind = EpubPiece.Chapter, Text = "Uno", Level = 1 }, photo, new() { Kind = EpubPiece.Centred, Text = "a\nb" }, new() { Kind = EpubPiece.Chapter, Text = "Dos", Level = 1 }, new() { Kind = EpubPiece.Chapter, Text = "Parte II" } },
            };
            using var stream = new MemoryStream();
            EpubWriter.Write(stream, book);
            Assert.Equal("mimetypeapplication/epub+zip", Encoding.ASCII.GetString(stream.ToArray(), 30, 28)); // the first, not compressed and with nothing in between
            using var zip = new ZipArchive(stream);
            foreach (var entry in zip.Entries.Where(e => Path.GetExtension(e.Name) is ".xhtml" or ".opf" or ".ncx" or ".xml")) using (var s = entry.Open()) XDocument.Load(s);
            XDocument opf, nav; using (var s = zip.GetEntry("OEBPS/book.opf").Open()) opf = XDocument.Load(s); using (var s = zip.GetEntry("OEBPS/nav.xhtml").Open()) nav = XDocument.Load(s);
            var listed = opf.Descendants().Where(e => e.Name.LocalName == "item").Select(e => "OEBPS/" + e.Attribute("href").Value).ToHashSet();
            Assert.True(listed.SetEquals(zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("OEBPS/") && n != "OEBPS/book.opf")));
            var top = nav.Descendants().First(e => e.Name.LocalName == "ol");
            Assert.Equal(new[] { "Parte I", "Parte II" }, top.Elements().Select(li => li.Elements().First().Value));
            Assert.Equal(2, top.Elements().First().Descendants().Count(e => e.Name.LocalName == "li"));
        }
        finally { File.Delete(picture); }
    }
}
