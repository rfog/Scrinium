using Scrinium.Core;
using Scrinium.Feeds;
using Xunit;

public sealed class OcrLanguageNameTests
{
    [Fact]
    public void EveryLanguageOfTheOcrCanBeToldByItsCommonWords()
    {
        foreach (var (_, name) in OcrLanguages.Known) Assert.True(LanguageGuess.Supports(name), name);
        const string text = "The library had been closed for many years when they found the letters behind the shelves";
        Assert.True(LanguageGuess.Score(text, "Inglés") > LanguageGuess.Score(text, "Español"));
        Assert.Equal(LanguageGuess.Score(text, "inglés"), LanguageGuess.Score(text, "Inglés"));
    }
}
