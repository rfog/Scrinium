using Scrinium.Ocr;
using Scrinium.Search.Scan;
using Scrinium.Ocr.App;
using Xunit;

/// <summary>What the window of the OCR application shows and changes, without the window.</summary>
public sealed class OcrAppTests
{
    static readonly IReadOnlyList<PageChoice> Choices = PageChoice.All(new[] { ("es", "Español"), ("en", "Inglés") });
    static PageChoice Named(string title) => Choices.Single(c => c.Title == title);

    [Fact]
    public void ADocumentWithNothingChosenShowsWhatIsUsual() =>
        Assert.Equal(new[] { "Detectar", "Detectar", "Automática", "Normal", "Como el original", "Como el original", "Dejar como está", "Como están", "Normal", "Quitar", "Reconocer", "Incluir" }, Choices.Select(c => c.OfDocument(new()).Label));

    [Fact]
    public void PagesFollowTheOthersOfTheirTypeWhenSomethingWasChosenForThem()
    {
        var pages = new[] { new OcrProjectPage { FoundType = PageType.Text }, new OcrProjectPage { FoundType = PageType.Mixed } };
        var project = new OcrProject(false, pages, new());
        var thickness = Named("Grosor de la letra");
        Assert.Equal("Como el documento (normal)", thickness.ForPages(project, new[] { 0 })[0].Label);
        project.OfType(PageType.Text).Thickness = 2;
        Assert.Equal("Como las de texto (gruesa)", thickness.ForPages(project, new[] { 0 })[0].Label);
        Assert.Equal("Como el documento (normal)", thickness.ForPages(project, new[] { 1 })[0].Label);
        Assert.Equal("Como las de su tipo", thickness.ForPages(project, new[] { 0, 1 })[0].Label);
    }

    [Theory]
    [InlineData(85, false, "comprimida un 85 %")]
    [InlineData(85, true, "comprimida un 85 %, si el PDF entero ahorra espacio")]
    [InlineData(-4, false, "comprimida, pero sin ahorrar espacio")]
    [InlineData(null, false, "comprimida")]
    public void ThePageSaysHowMuchItIsCompressed(int? saved, bool ifWorthIt, string said) => Assert.Equal(said, PageChoice.Compressed(saved, ifWorthIt));

    [Fact]
    public void EveryOptionIsShownAsItWasChosen()
    {
        foreach (var choice in Choices)
            foreach (var option in choice.Options)
            {
                var document = new OcrPageSettings();
                choice.Set(document, option);
                Assert.Same(option, choice.OfDocument(document));
                foreach (var ofPage in choice.ForPages(document))
                {
                    var own = new OcrPageSettings();
                    choice.Set(own, ofPage);
                    Assert.Equal(ofPage, choice.OfPages(choice.ForPages(document), new[] { own }));
                    Assert.Equal(ofPage.Value != null, PageChoice.IsOwn(own));
                }
            }
    }

    [Fact]
    public void PagesFollowTheDocumentUntilTheyDiffer()
    {
        var thickness = Named("Grosor de la letra");
        var document = new OcrPageSettings { Thickness = 2 };
        var options = thickness.ForPages(document);
        Assert.Equal("Como el documento (gruesa)", options[0].Label);
        var pages = new[] { new OcrPageSettings(), new OcrPageSettings() };
        Assert.Same(options[0], thickness.OfPages(options, pages));
        thickness.Set(pages[1], options.Single(o => o.Label == "Fina"));
        Assert.Null(thickness.OfPages(options, pages));
    }

    [Theory]
    [InlineData(new[] { 7, 0, 1, 2 }, "1-3, 8")]
    [InlineData(new[] { 4 }, "5")]
    [InlineData(new int[0], "")]
    public void PagesAreDescribedAsTheyAreWritten(int[] pages, string expected)
    {
        Assert.Equal(expected, PageChoice.Describe(pages));
        if (pages.Length > 0) Assert.Equal(pages.Order(), OcrProject.ParsePages(expected, 10));
    }
}
