using System.Text;
using Scrinium.Search.Extraction;
using Xunit;

public sealed class DocumentSourceUrlTests : IDisposable
{
    const string Url = "https://example.com/articulo?a=1";
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-source-" + Guid.NewGuid().ToString("N"));

    public DocumentSourceUrlTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    string Save(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    // One page with «shown» at the height y (from the bottom of an 800-point page) and, when given, a web link over it
    string Pdf(string shown, int y, string link)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >>" + (link == null ? "" : " /Annots [6 0 R]") + " >>",
            null,
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var content = "BT /F1 8 Tf 20 " + y + " Td (" + shown + ") Tj ET";
        objects[3] = "<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream";
        if (link != null) objects.Add("<< /Type /Annot /Subtype /Link /Rect [10 " + (y - 4) + " 590 " + (y + 12) + "] /A << /S /URI /URI (" + link + ") >> >>");

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(offset.ToString("D10")).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(pdf.ToString()));
        return path;
    }

    [Fact]
    public void APdfGivesTheLinkUnderItsTitle() => Assert.Equal(Url, DocumentSourceUrl.Find(Pdf(Url, 650, Url)));

    [Fact]
    public void AnAddressCutOnThePageStillGivesTheWholeLink() => Assert.Equal(Url, DocumentSourceUrl.Find(Pdf("https://example.com/art", 650, Url)));

    [Fact]
    public void WithoutThatLinkThePageHeaderIsUsed() => Assert.Equal(Url, DocumentSourceUrl.Find(Pdf(Url, 780, null)));

    [Theory]
    [InlineData("pulsa aqui", 650, Url)] // a link that does not show its address
    [InlineData(Url, 100, Url)] // a link of the text, low on the page
    [InlineData("Un documento cualquiera", 650, null)]
    [InlineData("https://example.com/cortada...", 300, null)] // an address in the text, without a link
    public void OtherPdfsHaveNone(string shown, int y, string link) => Assert.Equal("", DocumentSourceUrl.Find(Pdf(shown, y, link)));

    [Fact]
    public void ADamagedPdfHasNone() => Assert.Equal("", DocumentSourceUrl.Find(Save("roto.pdf", "esto no es un pdf")));

    [Fact]
    public void AMissingFileHasNone() => Assert.Equal("", DocumentSourceUrl.Find(Path.Combine(_root, "no-existe.pdf")));

    [Fact]
    public void AnArticleSavedAsHtmlGivesItsLink()
    {
        var html = Scrinium.Feeds.ArticleHtmlBuilder.Build(new Scrinium.Feeds.FeedEntry("id", "T", Url, null, "", "<p>x</p>", "Feed"), "");
        Assert.Equal(Url, DocumentSourceUrl.Find(Save("a.html", html)));
        Assert.Equal("", DocumentSourceUrl.Find(Save("b.html", "<html><body><a href=\"" + Url + "\">x</a></body></html>")));
    }

    [Fact]
    public void AMarkdownCaptureGivesItsHeaderUrl()
    {
        Assert.Equal(Url, DocumentSourceUrl.Find(Save("a.md", "---\ntitulo: T\nurl: " + Url + "\n---\n\nTexto")));
        Assert.Equal("", DocumentSourceUrl.Find(Save("b.md", "---\nurl: scrinium://doc/x\n---\n\nTexto")));
        Assert.Equal("", DocumentSourceUrl.Find(Save("c.md", "url: " + Url + "\n\nTexto")));
    }

    [Fact]
    public void OtherKindsHaveNone() => Assert.Equal("", DocumentSourceUrl.Find(Save("a.txt", Url)));
}
