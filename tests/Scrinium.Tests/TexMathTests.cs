using Scrinium.Feeds;
using Xunit;

public sealed class TexMathTests
{
    [Fact]
    public void AnInlineFormulaBecomesMathMl()
    {
        var html = TexMath.Render("<p>Hay \\( 2^{7825} \\) formas &amp; más.</p>");
        Assert.Contains("<math", html);
        Assert.Contains("<msup>", html);
        Assert.Contains("7825", html);
        Assert.DoesNotContain("\\(", html.Replace("\\( ", "\\(").Split("<annotation")[0]);
        Assert.Contains("Hay ", html);
        Assert.Contains("formas &amp; más.", html);
        Assert.DoesNotContain("display=\"block\"", html);
    }

    [Fact]
    public void ADisplayFormulaIsABlock() => Assert.Contains("display=\"block\"", TexMath.Render("<p>\\[ \\frac{a}{b} \\]</p>"));

    [Theory]
    [InlineData("$$ x^2 $$")]
    [InlineData("\\begin{equation} x^2 \\end{equation}")]
    [InlineData("\\begin{align*} x &= 2 \\\\ y &= 3 \\end{align*}")]
    public void TheOtherFormsAreBlocksToo(string written) => Assert.Contains("display=\"block\"", TexMath.Render("<p>" + written + "</p>"));

    [Fact]
    public void WordPressLineBreaksAndDashesInsideAFormulaAreUndone()
    {
        var html = TexMath.Render("<p>\\[<br />\n  V &#8211; A + C = 2<br />\n\\]</p>");
        Assert.Contains("<math", html);
        Assert.DoesNotContain("<br", html);
        Assert.Contains("−", html); // an en dash in the source is a minus sign, not text
    }

    [Fact]
    public void LineBreaksOutsideAFormulaStay()
    {
        var html = TexMath.Render("<p>uno<br>dos \\(x\\)<br>tres</p>");
        Assert.Contains("uno<br>dos ", html);
        Assert.Contains("<br>tres", html);
    }

    [Theory]
    [InlineData("<pre>\\(x\\)</pre>")]
    [InlineData("<p><code>\\(x\\)</code></p>")]
    [InlineData("<p>\\(x sin cerrar</p>")]
    [InlineData("<p>Cuesta 5 $ o 10 $.</p>")]
    public void WhatIsNotAFormulaIsLeftAlone(string html) => Assert.DoesNotContain("<math", TexMath.Render(html));

    [Fact]
    public void AFormulaItCannotReadStaysAsWritten()
    {
        var html = TexMath.Render("<p>\\( \\noexiste{x} \\) y \\( y \\)</p>");
        Assert.Contains("\\noexiste{x}", html);
        Assert.Contains("<math", html); // the other one still comes out
    }

    [Fact]
    public void AFormulaCannotBringLinksOrScripts()
    {
        var html = TexMath.Render("<p>\\( \\href{javascript:alert(1)}{x} \\) \\( &lt;script&gt;alert(1)&lt;/script&gt; \\)</p>");
        Assert.DoesNotContain("href=", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void AnArticleWithoutFormulasComesBackAsItWas()
    {
        const string html = "<P>Sin  fórmulas<BR>";
        Assert.Same(html, TexMath.Render(html));
    }

    [Fact]
    public void TheyStillComeOutAfterTheCleaningOfThirdPartyHtml()
    {
        var clean = FullArticleFetcher.Sanitize("<p>\\[<br />\n V &#8211; A = 2<br />\n\\]</p>", "https://example.com/");
        Assert.Contains("<math", ArticleHtmlBuilder.Build(new FeedEntry("id", "T", "", null, "", clean, "Feed"), ""));
    }

    [Fact]
    public void TheArticlePageShowsThem()
    {
        var page = ArticleHtmlBuilder.Build(new FeedEntry("id", "T", "https://example.com/a", null, "", "<p>\\( x^2 \\)</p>", "Feed"), "");
        Assert.Contains("<math", page);
    }

    [Theory]
    [InlineData("# T\n\nLa suma \\( a_1 + b_1 \\) y \\( c_1 \\).")]
    [InlineData("# T\n\nLa suma $a_1 + b_1$ y $c_1$.")]
    public void ASummaryNoteShowsThemAndMarkdownDoesNotBreakThem(string markdown)
    {
        var page = MarkdownView.ToPage(markdown, "T");
        Assert.Contains("<math", page);
        Assert.Contains("<msub>", page);
        Assert.DoesNotContain("<em>", page.Split("<annotation")[0]); // the underscores are subscripts, not emphasis
    }

    [Fact]
    public void ADisplayFormulaInANoteIsABlock() =>
        Assert.Contains("display=\"block\"", MarkdownView.ToPage("Texto\n\n\\[ x_1 + y_1 \\]\n\nMás", "T"));

    [Fact]
    public void TheModelIsAskedForLatex() => Assert.Contains("LaTeX", FeedSummaryPrompt.Default);

    [Fact]
    public void TheTranslatorIsToldToKeepThem() => Assert.Contains("fórmulas", FeedTranslationPrompt.SystemMessage);
}
