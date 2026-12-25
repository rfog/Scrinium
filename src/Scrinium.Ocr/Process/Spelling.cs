namespace Scrinium.Ocr;

/// <summary>The dictionaries of the system.</summary>
internal interface ISpelling
{
    /// <summary>Those that are not in the dictionary of that language (two-letter key); null = there is none.</summary>
    IReadOnlyCollection<string> Unknown(string language, IReadOnlyCollection<string> words);

    /// <summary>The words it may be instead, the likeliest first.</summary>
    IReadOnlyList<string> Suggest(string language, string word);
}
