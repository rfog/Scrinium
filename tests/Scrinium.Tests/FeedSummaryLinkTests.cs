using Scrinium.Feeds;
using Xunit;

public sealed class FeedSummaryLinkTests
{
    const string Link = "scrinium://doc/11111111-2222-3333-4444-555555555555";
    const string Page = "https://example.com/articulo";

    static FeedEntry WithLink(string link) => new FeedEntry("id", "Informe", link, null, "", "<p>x</p>", "Documento");

    static string Footer(string document) => document.Substring(document.LastIndexOf("Texto.", StringComparison.Ordinal));

    [Theory]
    [InlineData("# Informe\n\n**URL:** " + Link + "\n\nTexto.")] // copied by the model, from a prompt saved before the links went to the end
    [InlineData("# Informe\n\n**URL:** \n\nTexto.")] // left empty by the model
    [InlineData("# Informe\n\nTexto.")]
    public void ADocumentLinkGoesAtTheEndAndIsClickable(string summary)
    {
        var document = FeedSummaryPrompt.BuildDocument(summary, WithLink(Link), "Prueba", "modelo");
        Assert.Contains("# Informe" + "\n\nTexto.", document.Replace("\r", ""));
        Assert.Contains("**Documento:** <" + Link + ">", Footer(document));
        Assert.DoesNotContain("**URL:**", document);
        Assert.Contains("url: " + Link + Environment.NewLine, document); // the header stays a plain value
        Assert.Contains("href=\"" + Link + "\"", MarkdownView.ToPage(document, "Informe"));
    }

    [Fact]
    public void ASavedArticleEndsWithBothLinks()
    {
        var document = FeedSummaryPrompt.BuildDocument("# Informe\n\n**URL:** " + Link + "\n\nTexto.", WithLink(Link).WithOriginalUrl(Page), "Prueba", "modelo");
        var end = Footer(document);
        Assert.True(end.IndexOf("**Documento:** <" + Link + ">", StringComparison.Ordinal) < end.IndexOf("**URL:** " + Page, StringComparison.Ordinal));
        Assert.True(end.IndexOf("**URL:** " + Page, StringComparison.Ordinal) < end.IndexOf("Resumen generado", StringComparison.Ordinal));
        Assert.Contains("url: " + Page + Environment.NewLine, document);
        Assert.Contains("documento: " + Link + Environment.NewLine, document);
        var page = MarkdownView.ToPage(document, "Informe");
        Assert.Contains("href=\"" + Link + "\"", page);
        Assert.Contains("href=\"" + Page + "\"", page);
    }

    [Theory]
    [InlineData("[el original](" + Link + ")")]
    [InlineData("<" + Link + ">")]
    public void ALinkTheModelAlreadyMadeIsLeftAlone(string written)
    {
        var document = FeedSummaryPrompt.BuildDocument("# Informe\n\n" + written, WithLink(Link), "Prueba", "modelo");
        Assert.Contains(written, document);
        Assert.DoesNotContain("<<", document);
        Assert.Contains("href=\"" + Link + "\"", MarkdownView.ToPage(document, "Informe"));
    }

    [Fact]
    public void AFeedArticleEndsWithItsAddress()
    {
        var document = FeedSummaryPrompt.BuildDocument("# T\n\n**URL:** " + Page + "\n\nTexto.", WithLink(Page), "Prueba", "modelo");
        Assert.Contains("**URL:** " + Page, Footer(document));
        Assert.DoesNotContain("<" + Page, document);
        Assert.DoesNotContain("**Documento:**", document);
    }

    [Fact]
    public void TheModelIsNotAskedForTheLinks() => Assert.DoesNotContain("{url}", FeedSummaryPrompt.Default);

    [Fact]
    public void AnEntryKeepsItsPageWhenItsContentChanges() =>
        Assert.Equal(Page, WithLink(Link).WithOriginalUrl(Page).WithContent("<p>y</p>").WithTitleAndContent("Otro", "<p>z</p>").OriginalUrl);
}
