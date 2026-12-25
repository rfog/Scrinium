namespace Scrinium.Server.Reader;

/// <summary>What a person types, as an FTS5 expression: every word (or what begins with it), «"a phrase"», «-without» and «OR». Never the text as it comes: FTS5 has a syntax of its own.</summary>
static class ReaderSearch
{
    public const int MaxLength = 200;

    /// <summary>Null when there is no word to look for.</summary>
    public static string Expression(string text)
    {
        var groups = new List<List<string>> { new() };
        var without = new List<string>();
        foreach (var (term, phrase, minus) in Terms(text ?? ""))
        {
            if (!phrase && term == "OR") { if (groups[^1].Count > 0) groups.Add(new()); continue; }
            var words = string.Join(" ", System.Text.RegularExpressions.Regex.Matches(term, @"[\p{L}\p{M}\p{N}]+").Select(m => m.Value));
            if (words.Length == 0) continue;
            // Two letters as they are: anything beginning with «a» would be everything
            var quoted = "\"" + words + "\"" + (!phrase && words.Length > 2 ? "*" : "");
            if (minus) without.Add(quoted); else groups[^1].Add(quoted);
        }
        var found = groups.Where(g => g.Count > 0).Select(g => "(" + string.Join(" AND ", g) + ")").ToList();
        if (found.Count == 0) return null;
        var expression = "(" + string.Join(" OR ", found) + ")";
        return without.Count == 0 ? expression : expression + " NOT (" + string.Join(" OR ", without) + ")";
    }

    static IEnumerable<(string Term, bool Phrase, bool Minus)> Terms(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            var minus = text[i] == '-';
            if (minus) i++;
            if (i >= text.Length) yield break;
            var phrase = text[i] is '"' or '«' or '“' or '”';
            if (phrase) i++;
            var start = i;
            while (i < text.Length && (phrase ? text[i] is not ('"' or '»' or '“' or '”') : !char.IsWhiteSpace(text[i]))) i++;
            yield return (text[start..i], phrase, minus);
            if (phrase && i < text.Length) i++;
        }
    }
}
