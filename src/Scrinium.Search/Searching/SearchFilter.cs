namespace Scrinium.Search.Searching;

public enum SearchOrder { Relevance, Newest, Name }

/// <summary>What else a search asks for, besides the words. Nothing set = every document, the most relevant first.</summary>
public sealed record SearchFilter
{
    /// <summary>The words are looked for in the file names alone, anywhere in them ("actura" finds «Factura.pdf»); «"two words"» go together and «-word» leaves out.</summary>
    public bool NamesOnly { get; init; }

    /// <summary>Only these types (".pdf", lower case); empty = any.</summary>
    public IReadOnlyCollection<string> Extensions { get; init; } = Array.Empty<string>();

    /// <summary>Only files modified since (UTC).</summary>
    public DateTime? ModifiedSince { get; init; }
    public SearchOrder Order { get; init; }

    /// <summary>Whether it needs what the words' index does not know (names whole, dates).</summary>
    internal bool NeedsFileList => NamesOnly || ModifiedSince != null || Order != SearchOrder.Relevance;
}

/// <summary>The words of a search in the file names: all of them, in any order, without minding case or accents.</summary>
internal sealed class NameQuery
{
    private readonly List<string> _wanted = new(), _unwanted = new();

    public NameQuery(string text)
    {
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text ?? "", "(-?)(?:\"([^\"]*)\"?|([^\\s\"]+))"))
        {
            var word = TermMatcher.Normalize(match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value).Trim();
            if (word.Length > 0) (match.Groups[1].Length > 0 ? _unwanted : _wanted).Add(word);
        }
    }

    public bool IsEmpty => _wanted.Count == 0;

    public bool Matches(string foldedName)
    {
        foreach (var word in _wanted) if (!foldedName.Contains(word, StringComparison.Ordinal)) return false;
        foreach (var word in _unwanted) if (foldedName.Contains(word, StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>Lower is better: a name that starts with the first word, then one where it starts a word.</summary>
    public int Rank(string foldedName)
    {
        var at = foldedName.IndexOf(_wanted[0], StringComparison.Ordinal);
        return at == 0 ? 0 : at > 0 && !char.IsLetterOrDigit(foldedName[at - 1]) ? 1 : 2;
    }
}
