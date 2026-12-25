using Xunit;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Tests;

public class ChapterTests
{
    /// <summary>A page 1000 wide of lines of text; each heading goes at its height, with letters as tall as it says.</summary>
    static PageReading Page(int from, params (string Text, int Top, int Tall)[] headings)
    {
        var words = new List<ScanWord>();
        for (var y = from; y < 1500; y += 40)
            for (var x = 100; x < 860; x += 80) words.Add(new() { Text = "palabra", X = x, Y = y, Width = 70, Height = 20 });
        foreach (var (text, top, tall) in headings)
        {
            var parts = text.Split(' ');
            var wide = parts.Sum(p => p.Length * tall * 0.7) + (parts.Length - 1) * tall * 0.5;
            var x = 480 - wide / 2;
            foreach (var part in parts) { words.Add(new() { Text = part, X = x, Y = top, Width = part.Length * tall * 0.7, Height = tall }); x += part.Length * tall * 0.7 + tall * 0.5; }
        }
        return new() { PixelWidth = 1000, Words = words, WordCount = words.Count };
    }

    static IEnumerable<string> Found(params PageReading[] pages) =>
        ChapterFinder.Find(pages.Select((p, i) => (i, p)).ToList()).Select(f => $"{f.Page}{new string('>', f.Level)} {f.Title}");

    [Fact]
    public void ChaptersAreFoundByWhatTheySayOrHowTheyLook() => Assert.Equal(new[]
    {
        "0 Prólogo", "1 PRIMERA PARTE", "2> CAPÍTULO VI. LA GOLETA NEGRA", "4> CAPÍTULO VII. EN EL MAR", "6> El regreso", "8 ÍNDICE",
    }, Found(
        Page(400, ("Prólogo", 200, 20)), Page(1480, ("PRIMERA PARTE", 600, 30)), Page(500, ("CAPfTULO VI", 200, 20), ("LA GOLETA NEGRA", 260, 20)), Page(100),
        Page(900, ("CAPÍTULO VII", 700, 20), ("EN EL MAR", 760, 20)), Page(100), Page(400, ("El regreso", 200, 34)), Page(100),
        // The contents say all of them again
        Page(1400, ("ÍNDICE", 100, 20), ("CAPÍTULO VI", 200, 20), ("CAPÍTULO VII", 260, 20), ("CAPÍTULO VIII", 320, 20), ("CAPÍTULO IX", 380, 20))));

    [Fact]
    public void TheHeaderOfThePagesIsNotAChapter() =>
        Assert.Equal(new[] { "2 LA TORMENTA" }, Found(Enumerable.Range(0, 9).Select(i => i == 2 ? Page(400, ("LA TORMENTA", 200, 34)) : Page(200, (i % 2 == 0 ? "JULIO VERNE" : "SIN ARRIBA NI ABAJO", 100, 20))).ToArray()));

    /// <summary>On the Mac each box goes around a whole line, and in a page that leans it is much taller than the letters.</summary>
    [Fact]
    public void ALeaningPageIsNotFullOfHeadings()
    {
        const double Lean = 2.2;
        PageReading Lines(double lean, params ScanWord[] first)
        {
            var slope = Math.Sin(lean * Math.PI / 180);
            var words = first.Concat(Enumerable.Range(0, 20).Select(i => new ScanWord { Text = "Una línea de texto que va de lado a lado de la página", X = 100, Y = 300 + i * 40, Width = 760, Height = 20 })).ToList();
            foreach (var word in words) { var more = word.Width * slope; word.Y -= more / 2; word.Height += more; }
            return new() { PixelWidth = 1000, Words = words, WordCount = 200 };
        }
        ScanWord Title() => new() { Text = "El regreso", X = 380, Y = 200, Width = 200, Height = 34 };
        var pages = new[] { Lines(0), Lines(0), Lines(Lean), Lines(Lean, Title()), Lines(0) };
        Assert.Contains(ChapterFinder.Find(pages.Select((p, i) => (i, p)).ToList()), f => f.Page == 2);
        Assert.Equal(new[] { "3 El regreso" }, Found(pages.Select((p, i) => p.Level(i is 2 or 3 ? Lean : 0)).ToArray()));
    }

    [Fact]
    public void WithNothingReadThereIsNothing() => Assert.Empty(Found(new PageReading(), null));

    [Theory]
    [InlineData("Rochet, Arantxa - Jaulas de aire", "Jaulas de aire", "Rochet, Arantxa")]
    [InlineData("62 - Sin arriba ni abajo - OCR", "Sin arriba ni abajo", "")]
    [InlineData("Escaneo", "Escaneo", "")]
    public void TheNameSaysTitleAndAuthor(string name, string title, string author) => Assert.Equal((title, author), PdfLabels.FromName(name));
}
