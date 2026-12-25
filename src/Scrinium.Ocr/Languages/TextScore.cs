using System.Globalization;
using Scrinium.Feeds;

namespace Scrinium.Core
{
    /// <summary>
    /// How much a text looks like something a person wrote, without dictionaries. It only points at suspects: formulas, tables and adverts score low with a
    /// perfect OCR.
    /// </summary>
    internal sealed class TextScore
    {
        /// <summary>A good text has 97-100 % of well-formed words; a piece under this share is doubtful.</summary>
        public const double DoubtfulPiece = 0.85;

        const int PieceWords = 300;

        public int Words { get; set; }

        /// <summary>Share of the words made only of letters, or only of digits, but for the punctuation around them.</summary>
        public double WellFormed { get; set; }

        /// <summary>Share of common words of <see cref="Language"/>. Only to compare two texts of the same page: it goes from 0.13 (a correct index) to 0.45 (a novel).</summary>
        public double Common { get; set; }
        public string Language { get; set; } = "";

        /// <summary>Most letters come two or more times in a row.</summary>
        public bool Repeated { get; set; }

        /// <summary>Not written in Latin letters (Russian, Japanese…): there are no common words to count.</summary>
        public bool OtherScript { get; set; }

        /// <summary>Share of the pieces of 300 words that are doubtful: a bad chapter in a good book would not show in the average.</summary>
        public double Doubtful { get; set; }

        /// <summary>To compare two texts of the same page.</summary>
        public double Total => WellFormed + Common;

        public static TextScore Of(string text)
        {
            var score = new TextScore();
            if (string.IsNullOrWhiteSpace(text)) return score;

            int good = 0, pieces = 0, doubtful = 0, pieceWords = 0, pieceGood = 0;
            for (var i = 0; i < text.Length;)
            {
                if (char.IsWhiteSpace(text[i])) { i++; continue; }
                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                var token = text.AsSpan(start, i - start);
                if (token.Length == 1 || IsFormula(token)) continue; // a lone letter or sign says nothing
                score.Words++;
                pieceWords++;
                if (IsWellFormed(token)) { good++; pieceGood++; }
                if (pieceWords < PieceWords) continue;
                pieces++;
                if (pieceGood < pieceWords * DoubtfulPiece) doubtful++;
                pieceWords = pieceGood = 0;
            }
            if (score.Words == 0) return score;
            // The tail counts as a piece of its own only when it says something, or when it is all there is
            if (pieceWords >= PieceWords / 3 || pieces == 0)
            {
                pieces++;
                if (pieceGood < pieceWords * DoubtfulPiece) doubtful++;
            }
            score.WellFormed = (double)good / score.Words;
            score.Doubtful = (double)doubtful / pieces;

            var sample = text.Length <= 60000 ? text : text.Substring(0, 20000) + " " + text.Substring(text.Length / 2, 20000) + " " + text.Substring(text.Length - 20000);
            (score.Language, score.Common) = LanguageGuess.Best(sample);
            score.Repeated = AreLettersRepeated(sample);
            score.OtherScript = score.Common < 0.1 && LanguageGuess.OtherScript(sample);
            return score;
        }

        /// <summary>In any language about 3 % of the letters repeat the previous one; here nearly all of them have a twin.</summary>
        static bool AreLettersRepeated(string text)
        {
            int letters = 0, twins = 0;
            for (var i = 0; i < text.Length;)
            {
                var start = i;
                while (i < text.Length && text[i] == text[start]) i++;
                if (!char.IsLetter(text[start])) continue;
                letters += i - start;
                if (i - start > 1) twins += i - start;
            }
            return letters >= 40 && twins > letters * 0.6;
        }

        /// <summary>Signs of formulas and of program code: the tokens that have them say nothing of the OCR.</summary>
        static bool IsFormula(ReadOnlySpan<char> token)
        {
            var letters = 0;
            var brackets = false;
            foreach (var c in token)
            {
                if ("=+<>±×·√^_\\{}|*".IndexOf(c) >= 0 || c >= '\u0370' && c <= '\u03FF' || c >= '\u2190' && c <= '\u22FF' || char.IsSurrogate(c)) return true;
                if (char.IsLetter(c)) letters++;
                else if ("()[]".IndexOf(c) >= 0) brackets = true;
            }
            return brackets && letters < 4; // f(x), (a,b), [12]
        }

        internal static bool IsWellFormed(ReadOnlySpan<char> token)
        {
            int a = 0, b = token.Length;
            while (a < b && IsMark(token[a])) a++;
            while (b > a && IsMark(token[b - 1])) b--;
            if (a == b) return false;
            var core = token.Slice(a, b - a);
            if (core.Contains("://", StringComparison.Ordinal) || core.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || core.IndexOf('@') > 0) return true;

            // Words joined by the punctuation between them («¡No!...¿Qué?», «casa,perro»), not a letter read as a comma in the middle of one («ci;udad»)
            for (var i = 1; i < core.Length; i++)
            {
                if (!IsMark(core[i]) || InsideWord.IndexOf(core[i]) >= 0) continue;
                var end = i;
                while (IsMark(core[end])) end++;
                var sure = end - i > 1 || "…?!—".IndexOf(core[i]) >= 0;
                if (sure || i >= 3 && core.Length - end >= 3) return IsWellFormed(core.Slice(0, i)) && IsWellFormed(core.Slice(end));
            }
            if (char.IsDigit(core[0]))
            {
                foreach (var c in core) if (!char.IsDigit(c) && ".,:/%-–".IndexOf(c) < 0) return IsOrdinal(core);
                return true;
            }
            foreach (var c in core)
                if (!char.IsLetter(c) && InsideWord.IndexOf(c) < 0 && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) return false;
            return true;
        }

        const string InsideWord = "'’-‐\u00AD–/.";

        static bool IsMark(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

        /// <summary>1st, 2ª, 1960s, 35mm: figures with a few letters behind.</summary>
        static bool IsOrdinal(ReadOnlySpan<char> core)
        {
            var i = 0;
            while (i < core.Length && char.IsDigit(core[i])) i++;
            if (core.Length - i > 3) return false;
            for (; i < core.Length; i++) if (!char.IsLetter(core[i])) return false;
            return true;
        }
    }
}
