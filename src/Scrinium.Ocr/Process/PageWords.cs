using System.Text;
using System.Text.RegularExpressions;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>A word of the text, wherever its letters are.</summary>
/// <param name="Text">Whole, also when it was cut at the end of a line.</param>
/// <param name="Word">Where it is in <see cref="PageReading.Words"/>, that on the Mac are whole lines.</param>
/// <param name="Start">In the text of that one.</param>
/// <param name="Rest">Where it goes on, always at the beginning; -1 = it is not cut.</param>
/// <param name="Hyphen">It is cut with its hyphen.</param>
internal readonly record struct TextToken(string Text, int Word, int Start, int Length, int Rest, int RestLength, bool Hyphen);

/// <summary>The words of the text that is read in a page.</summary>
internal static partial class PageWords
{
    [GeneratedRegex(@"[\p{L}\p{N}]([\p{L}\p{N}\p{M}'’]*[\p{L}\p{N}\p{M}])?")]
    private static partial Regex Token();

    /// <summary>What a word cut at the end of a line ends with. The last ones are how it is sometimes read.</summary>
    public static bool IsHyphen(char c) => c is '-' or '\u2010' or '\u2011' or '\u00AD' or '¬';

    /// <summary>The first and the last word of each line, in the order they were read.</summary>
    public static List<(int First, int Last)> LinesOf(PageReading reading)
    {
        var words = reading.Words;
        var starts = reading.LineStarts;
        if (starts == null)
        {
            // It goes down, or back to the left
            starts = new();
            for (var i = 0; i < words.Count; i++)
                if (i == 0 || words[i].Y > words[i - 1].Y + words[i - 1].Height * 0.8 || words[i].X < words[i - 1].X) starts.Add(i);
        }
        return starts.Where(s => s < words.Count).Select((s, i) => (s, (i + 1 < starts.Count ? Math.Min(starts[i + 1], words.Count) : words.Count) - 1)).Where(l => l.Item2 >= l.s).ToList();
    }

    /// <summary>The same row: it goes on at the right of the other, as when a wide gap was taken for two lines.</summary>
    public static bool Beside(ScanWord left, ScanWord right) =>
        Math.Min(left.Y + left.Height, right.Y + right.Height) - Math.Max(left.Y, right.Y) > Math.Min(left.Height, right.Height) * 0.5 && right.X >= left.X + left.Width * 0.5;

    /// <param name="isWord">Whether one is in a dictionary: the hyphen of a cut word is often not seen.</param>
    public static List<TextToken> TokensOf(PageReading reading, Func<string, bool> isWord = null)
    {
        var tokens = new List<TextToken>();
        var words = reading.Words;
        var lines = LinesOf(reading);
        var taken = -1; // the word whose beginning was the end of the one before
        for (var at = 0; at < lines.Count; at++)
        {
            var (first, last) = lines[at];
            for (var i = first; i <= last; i++)
            {
                var found = Token().Matches(words[i].Text ?? "");
                for (var m = 0; m < found.Count; m++)
                {
                    var match = found[m];
                    if (taken == i && m == 0) { taken = -1; continue; }
                    var token = new TextToken(match.Value, i, match.Index, match.Length, -1, 0, false);
                    if (i == last && m == found.Count - 1 && at + 1 < lines.Count && char.IsLetter(match.Value[^1]) && !Beside(words[last], words[lines[at + 1].First]))
                    {
                        var after = words[i].Text[(match.Index + match.Length)..].Trim();
                        var next = lines[at + 1].First;
                        var rest = Token().Match(words[next].Text ?? "");
                        // With nothing before it, save what is read of a stain
                        if (rest.Success && rest.Index == 0 && char.IsLetter(rest.Value[0]) && (char.IsLower(rest.Value[0]) || !match.Value.Any(char.IsLower) && match.Value.Length > 1))
                        {
                            var whole = match.Value + rest.Value;
                            var hyphen = after.Length == 1 && IsHyphen(after[0]);
                            if (hyphen || after.Length == 0 && isWord != null && isWord(whole) && !(isWord(match.Value) && isWord(rest.Value)))
                            {
                                token = token with { Text = whole, Rest = next, RestLength = rest.Length, Hyphen = hyphen };
                                taken = next;
                            }
                        }
                    }
                    tokens.Add(token);
                }
            }
        }
        return tokens;
    }

    /// <summary>The words there are in something written by hand.</summary>
    public static IEnumerable<string> Split(string text) => Token().Matches(text).Select(m => m.Value);

    /// <summary>All that was read, a line in each line.</summary>
    public static string TextOf(PageReading reading) => string.Join("\n", LinesOf(reading).Select(l => string.Join(" ", Enumerable.Range(l.First, l.Last - l.First + 1).Select(i => reading.Words[i].Text))));

    /// <summary>Where the letters of a word are, in the dots of the page that was read: one place, or two when it is cut.</summary>
    public static IEnumerable<PageBox> BoxesOf(PageReading reading, TextToken token)
    {
        yield return BoxOf(reading.Words[token.Word], token.Start, token.Length);
        if (token.Rest >= 0) yield return BoxOf(reading.Words[token.Rest], 0, token.RestLength);
    }

    /// <summary>Of a line that was read whole it is only known more or less.</summary>
    static PageBox BoxOf(ScanWord word, int start, int length)
    {
        var all = Math.Max(1, word.Text.Length);
        if (!word.Text.Contains(' ')) (start, length) = (0, all);
        return new PageBox(word.X + word.Width * start / all, word.Y, word.X + word.Width * (start + length) / all, word.Y + word.Height);
    }

    /// <summary>Writes another word in the place of one.</summary>
    /// <param name="text">Empty = there was nothing written there.</param>
    public static void Replace(PageReading reading, TextToken token, string text)
    {
        var word = reading.Words[token.Word];
        if (token.Rest < 0) { word.Text = word.Text.Remove(token.Start, token.Length).Insert(token.Start, text); return; }
        var rest = reading.Words[token.Rest];
        var second = rest.Text[..token.RestLength];
        // Cut where it was
        var cut = text.EndsWith(second, StringComparison.Ordinal) ? text.Length - second.Length : Math.Min(token.Length, text.Length);
        // With nothing left in one of the lines there is no hyphen either
        if ((cut == 0 || cut == text.Length) && token.Hyphen) word.Text = word.Text.Remove(token.Start + token.Length, 1);
        word.Text = word.Text.Remove(token.Start, token.Length).Insert(token.Start, text[..cut]);
        rest.Text = text[cut..] + rest.Text[token.RestLength..];
    }
}

/// <summary>
/// What is known of the words of the document. Windows does not say how sure it is of what it reads: a word is doubtful when it is not in the dictionaries
/// and is not repeated along the document either, as the names of the characters are.
/// </summary>
internal sealed partial class TextCheck
{
    /// <summary>From these times on, a word that is not in the dictionaries is one of the document.</summary>
    const int Usual = 3;

    readonly ISpelling _spelling;
    readonly Dictionary<string, bool> _known = new();
    readonly object _lock = new();

    /// <summary>Two-letter keys. A novel in Spanish has names and phrases in the others.</summary>
    public IReadOnlyList<string> Languages { get; }

    /// <summary>There is a dictionary of one of them at least.</summary>
    public bool Works { get; private set; }

    public TextCheck(ISpelling spelling, IReadOnlyList<string> languages)
    {
        (_spelling, Languages) = (spelling, languages);
        Works = spelling != null && languages.Any(l => spelling.Unknown(l, new[] { "a" }) != null);
    }

    public bool IsWord(string word) { lock (_lock) { Learn(new[] { word }); return _known[word]; } }

    /// <summary>All at once is a lot faster than one by one.</summary>
    void Learn(IEnumerable<string> words)
    {
        var left = words.Where(w => !_known.ContainsKey(w)).ToHashSet();
        if (left.Count == 0) return;
        var asked = left.ToList();
        // The checkers let pass whatever is all in capitals
        var small = asked.Where(w => w.Length > 1 && !w.Any(char.IsLower) && w.Any(char.IsUpper)).ToDictionary(w => w, w => w[0] + w[1..].ToLowerInvariant());
        left = left.Select(w => small.GetValueOrDefault(w, w)).ToHashSet();
        foreach (var language in Languages)
        {
            if (left.Count == 0) break;
            if (_spelling?.Unknown(language, left) is { } unknown) left = unknown.ToHashSet();
        }
        foreach (var word in asked) _known[word] = Works && !left.Contains(small.GetValueOrDefault(word, word));
    }

    // ---- What is misread always in the same way ----

    /// <summary>
    /// Puts right what can only be one thing: «iNo» is «¡No», «estÓmago» «estómago», «eI» «el» and «ffsicas» «físicas». Only when what was read is not a word and what comes out is one.
    /// </summary>
    /// <returns>How many.</returns>
    public int Mend(PageReading reading)
    {
        if (!Works || reading.Words.Count == 0) return 0;
        lock (_lock)
        {
            var spanish = reading.Language == "es";
            var mended = 0;
            // Twice: in the first one the words cut without a hyphen are not known yet
            Learn(PageWords.TokensOf(reading).Select(t => t.Text));
            foreach (var token in PageWords.TokensOf(reading).Where(t => t.Text.Length > 1 && !Known(t.Text)).Reverse())
            {
                var text = reading.Words[token.Word].Text;
                if (token.Rest < 0 && token.Start + token.Length < text.Length && PageWords.IsHyphen(text[token.Start + token.Length])) continue; // half a word
                var before = token.Start > 0 ? text[token.Start - 1] : ' ';
                if (Better(token.Text, spanish, before, () => Shouts(reading, token)) is not { } better) continue;
                PageWords.Replace(reading, token, better);
                mended++;
            }
            if (spanish) mended += MendSpanish(reading);
            if (mended > 0) reading.Text = PageWords.TextOf(reading);
            return mended;
        }
    }

    [GeneratedRegex(@"^(de|del|por|y|e|o|a|u|en|mil|km|kg|cm|mm|m|el|la|al|hasta|entre|x|h|min|horas?|años?)$")]
    private static partial Regex AfterNumber();

    /// <summary>What goes before a number that is not followed by what it counts.</summary>
    [GeneratedRegex(@"^(p[aá]g(ina)?|cap[ií]tulo|n[uú]mero|siglo|tomo|volumen|libro|parte|d[ií]a|artículo|figura|nota|n|núm|pp?|l[ao]s|un[ao]s|otr[ao]s|est[ao]s|es[ao]s|son|eran|ley)$", RegexOptions.IgnoreCase)]
    private static partial Regex BeforeNumber();

    /// <summary>What is not a plural name although it ends as one.</summary>
    [GeneratedRegex(@"(mos|[ií]s|[áé]is)$|^(más|menos|demás|lejos|has|es|estás|sabes|puedes|quieres|tienes|dices|crees|haces|ves|jamás|antes|después)$")]
    private static partial Regex NotPlural();

    /// <summary>What is a word by itself, and is only seen to be wrong beside the others: «EI» for «El», «10» for «lo», «a1» for «al», and the exclamation marks read as letters that are alone or at the end of a word.</summary>
    int MendSpanish(PageReading reading)
    {
        var mended = 0;
        var tokens = PageWords.TokensOf(reading);
        string Next(int i) => i + 1 < tokens.Count ? tokens[i + 1].Text : "";
        bool IsNumber(int i)
        {
            // «10 de mayo», «los 10 primeros», «10 metros»
            var next = Next(i);
            if (next.Length < 2 || !char.IsLower(next[0]) || AfterNumber().IsMatch(next)) return true;
            if (i > 0 && tokens[i - 1].Text is "no" or "se" or "te" or "me" or "nos" or "porque") return false;
            if (next[^1] == 's' && !NotPlural().IsMatch(next) || i == 0) return true;
            var before = tokens[i - 1];
            var text = reading.Words[before.Word].Text;
            var glued = before.Start + before.Length < text.Length ? text[before.Start + before.Length] : ' ';
            return !char.IsLetter(before.Text[^1]) || before.Text.Length > 1 && !before.Text.Any(char.IsLower) || glued is '.' or ':' || BeforeNumber().IsMatch(before.Text) && next is not ("que" or "más" or "menos" or "mismo");
        }
        // From the end, so that the places of the ones before are still good
        for (var i = tokens.Count - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.Rest >= 0) continue;
            var better = token.Text switch
            {
                "iE1" or "iEI" or "iEl" => "¡El",
                "E1" => "El",
                "EI" when Next(i) is { Length: > 1 } next && next.Any(char.IsLower) => "El",
                "aI" or "a1" => "al",
                "deI" or "de1" => "del",
                "10" when !IsNumber(i) => "lo",
                "i" when Next(i) is { Length: > 0 } next && char.IsUpper(next[0]) => "¡",
                { Length: > 2 } word when word[0] == 'j' && char.IsUpper(word[1]) && word[2..].All(char.IsLower) && Known(word[1..]) => "¡" + word[1..],
                "I" or "l" when IsShouting(reading, tokens, i) => "!",
                { Length: > 3 } word when word[^1] is 'l' or 'I' && !Known(word) && Known(word[..^1]) && IsShouting(reading, tokens, i) => word[..^1] + "!",
                _ => null,
            };
            if (better == null) continue;
            PageWords.Replace(reading, token, better);
            mended++;
        }
        return mended;
    }

    /// <summary>An exclamation mark was opened a little before and is still open.</summary>
    static bool IsShouting(PageReading reading, List<TextToken> tokens, int at)
    {
        for (var i = tokens[at].Word; i > Math.Max(-1, tokens[at].Word - 25); i--)
        {
            var text = i == tokens[at].Word ? reading.Words[i].Text[..tokens[at].Start] : reading.Words[i].Text;
            int opened = text.LastIndexOf('¡'), closed = text.LastIndexOf('!');
            if (closed >= 0 && closed > opened) return false;
            if (opened >= 0) return true;
        }
        return false;
    }

    bool Known(string word) { Learn(new[] { word }); return _known[word]; }

    /// <summary>There is an exclamation mark further on, before another one is opened.</summary>
    static bool Shouts(PageReading reading, TextToken token)
    {
        for (var i = token.Word; i < Math.Min(reading.Words.Count, token.Word + 15); i++)
        {
            var text = i == token.Word ? reading.Words[i].Text[(token.Start + token.Length)..] : reading.Words[i].Text;
            int closed = text.IndexOf('!'), opened = text.IndexOf('¡');
            if (closed >= 0 && (opened < 0 || closed < opened)) return true;
            if (opened >= 0) return false;
        }
        return false;
    }

    string Better(string word, bool spanish, char before, Func<bool> shouts)
    {
        // An exclamation mark is a thin letter
        for (var from = spanish ? 2 : 0; from > 0; from--)
        {
            if (from >= word.Length || word[..from].Any(c => c is not ('i' or 'l' or '1' or 'I'))) continue;
            var rest = word[from..];
            // Before a small letter it would be too easy to take the beginning of a word for it
            if (char.IsUpper(rest[0]) ? rest.Length < 2 && rest is not ("A" or "Y" or "O") : rest.Length < 2 || word[..from].Any(c => c != 'i') || before is not (' ' or '—' or '-' or '«' or '"' or '(') || !shouts()) continue;
            if (word[..from] == "I" && !rest.Any(char.IsLower)) continue; // «III»
            var mended = Known(rest) ? rest : Alike(rest).FirstOrDefault(Known);
            if (mended == null && word[0] == 'i' && char.IsUpper(rest[0]) && rest.Length > 3 && rest[1..].All(char.IsLower)) mended = rest; // «iMaston»
            if (mended != null) return new string('¡', from) + mended;
        }
        // The accent of a capital is what is read worst
        return Alike(word).FirstOrDefault(Known);
    }

    static IEnumerable<string> Alike(string word)
    {
        if (word.Length < 3) { if (word.Contains('I')) yield return word.Replace('I', 'l'); yield break; }
        if (word[0] == 'i' && word.All(char.IsLower)) yield return "l" + word[1..];
        bool lower = word.Any(char.IsLower), upper = word.Any(char.IsUpper);
        var mostly = word.Count(char.IsUpper) > word.Count(char.IsLower) && word.Length > 3;
        if (word.Any(char.IsDigit) && lower && word.Count(char.IsDigit) <= 2) yield return Digits(word);
        if (!lower || !upper) { if (lower && word.Contains('f')) foreach (var other in WithoutF(word, 'í')) yield return other; yield break; }
        if (mostly)
        {
            yield return word.Replace("fi", "Í").Replace('f', 'Í').ToUpperInvariant();
            yield return word.Replace('l', 'I').ToUpperInvariant();
            yield break;
        }
        yield return word.Replace('I', 'l');
        var inner = word[0] + word[1..].ToLowerInvariant();
        if (inner != word) { yield return inner; yield return word.ToLowerInvariant(); }
        yield return (word[0] + word[1..].Replace('I', 'l').ToLowerInvariant());
    }

    static string Digits(string word) => string.Concat(word.Select((c, i) => c switch { '0' => 'o', '1' => 'l', '5' => 's', '6' => 'ó', _ => c }));

    /// <summary>«ffsicas», «dfa»: the letter í, in the place of each f.</summary>
    static IEnumerable<string> WithoutF(string word, char other)
    {
        for (var i = 1; i < word.Length; i++) if (word[i] == 'f') yield return word[..i] + other + word[(i + 1)..];
    }

    // ---- What may be wrong ----

    /// <summary>The doubtful words of each page, in the order they are read.</summary>
    /// <param name="accepted">Those somebody said that are right.</param>
    public Dictionary<int, List<TextToken>> Doubts(IReadOnlyList<(int Page, PageReading Reading)> pages, IReadOnlySet<string> accepted)
    {
        lock (_lock)
        {
            if (Works) Learn(pages.SelectMany(p => PageWords.TokensOf(p.Reading)).Select(t => t.Text));
            var tokens = pages.Select(p => (p.Page, p.Reading, Tokens: PageWords.TokensOf(p.Reading, Works ? Known : null))).ToList();
            if (Works) Learn(tokens.SelectMany(p => p.Tokens).Select(t => t.Text));
            _times = tokens.SelectMany(p => p.Tokens).GroupBy(t => t.Text, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            return tokens.ToDictionary(p => p.Page, p => p.Tokens.Where((t, i) => !accepted.Contains(t.Text) && Doubtful(p.Reading, t, i == 0, i == p.Tokens.Count - 1)).ToList());
        }
    }

    Dictionary<string, int> _times = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those of a page, with the words of the document that were known in the last <see cref="Doubts"/>.</summary>
    public List<TextToken> DoubtsIn(PageReading reading, IReadOnlySet<string> accepted)
    {
        lock (_lock)
        {
            if (Works) Learn(PageWords.TokensOf(reading).Select(t => t.Text));
            var tokens = PageWords.TokensOf(reading, Works ? Known : null);
            if (Works) Learn(tokens.Select(t => t.Text));
            return tokens.Where((t, i) => !accepted.Contains(t.Text) && Doubtful(reading, t, i == 0, i == tokens.Count - 1)).ToList();
        }
    }

    /// <summary>What it may be, the likeliest first.</summary>
    public List<string> Suggest(string language, string word)
    {
        const int Most = 6;
        lock (_lock)
        {
            if (!Works || word.Length < 2) return new();
            var said = Alike(word).Where(Known).Concat(Languages.Contains(language) ? _spelling.Suggest(language, word) : Array.Empty<string>()).Where(s => s != word && !s.Any(char.IsDigit));
            // The dictionary answers in small letters
            if (word.Length > 2 && !word.Any(char.IsLower)) said = said.Select(s => s.ToUpperInvariant());
            return said.Distinct().Take(Most).ToList();
        }
    }

    bool Doubtful(PageReading reading, TextToken token, bool first, bool last)
    {
        var times = _times.GetValueOrDefault(token.Text);
        var word = token.Text;
        if (Odd(word)) return true;
        if (word.Length == 1 || !word.Any(char.IsLetter) || word.Any(char.IsDigit) || times >= Usual) return false;
        if (!Works || _known[word] || _known.GetValueOrDefault(word.ToLowerInvariant())) return false;
        if (Roman().IsMatch(word)) return false;
        // Half a word, that goes on in the next page or comes from the one before
        if (first && char.IsLower(word[0])) return false;
        if (last && reading.Words[token.Word].Text is { } text && token.Rest < 0 && token.Start + token.Length < text.Length && PageWords.IsHyphen(text[token.Start + token.Length])) return false;
        if (reading.Language == "es" && SpanishWord(word)) return false;
        // Each side of an apostrophe
        var parts = word.Split('\'', '’');
        return parts.Length == 1 || !parts.Where(p => p.Length > 1).All(Known);
    }

    /// <summary>What a dictionary of today does not have: «tratábase», «hízosele», and the capitals without their accent, as they were printed.</summary>
    bool SpanishWord(string word)
    {
        var at = "AEIOU".IndexOf(word[0]);
        if (at >= 0 && Known("ÁÉÍÓÚ"[at] + word[1..])) return true;
        var verb = word;
        for (var i = 0; i < 2; i++)
        {
            var ending = new[] { "nos", "les", "los", "las", "se", "le", "lo", "la", "me", "te", "os" }.FirstOrDefault(e => verb.Length > e.Length + 2 && verb.EndsWith(e, StringComparison.Ordinal));
            if (ending == null) return false;
            verb = verb[..^ending.Length];
            if (Known(verb) || Known(WithoutAccents(verb))) return true;
        }
        return false;
    }

    static string WithoutAccents(string word) => string.Concat(word.Select(c => "áéíóú".IndexOf(c) is >= 0 and var i ? "aeiou"[i] : c));

    [GeneratedRegex(@"^[IVXLCDM]+$")]
    private static partial Regex Roman();

    /// <summary>No word is like that in any language: capitals inside, or digits among the letters.</summary>
    static bool Odd(string word)
    {
        if (word.Length < 3) return false;
        var letters = word.Count(char.IsLetter);
        var digits = word.Count(char.IsDigit);
        if (digits > 0 && letters > 1 && word.SkipWhile(char.IsDigit).SkipWhile(char.IsLetter).Any(char.IsDigit) && word.Any(char.IsLower)) return true;
        return digits == 0 && word.Any(char.IsLower) && char.IsLower(word[0]) && word.Skip(1).Any(char.IsUpper);
    }
}
