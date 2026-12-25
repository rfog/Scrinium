using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>A line of the index of the document.</summary>
/// <param name="Page">From 0.</param>
/// <param name="Level">0, or 1 when it is inside the one before of level 0.</param>
internal readonly record struct ChapterFound(int Page, string Title, int Level);

/// <summary>
/// Finds where the chapters begin by what is read in the pages: lines that say so («Capítulo 3», «Prólogo»), larger than the text, or alone in capitals in the middle of the line.
/// It only proposes: whoever looks at the list removes what is wrong.
/// </summary>
internal static partial class ChapterFinder
{
    sealed class Line
    {
        public string Text;
        public double Left, Top, Right, Bottom;

        /// <summary>1 = as the text.</summary>
        public double Tall;
        public double Middle => (Left + Right) / 2;
        public double Width => Right - Left;
    }

    [GeneratedRegex(@"^\W*((cap.tulo|parte|libro|secci[oó]n|chapter|part|book|section)\s+(\d{1,3}|[ivxlc]{1,7}|primer[oa]?|segund[oa]|tercer[oa]?|cuart[oa]|quint[oa]|sext[oa]|s[eé]ptim[oa]|octav[oa]|noven[oa]|d[eé]cim[oa]|un[oa]|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|one|two|three|four|five|six|seven|eight|nine|ten|first|second|third)\b|(primera|segunda|tercera|cuarta|quinta|sexta)\s+parte\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^\W*(pr[oó]logo|ep[ií]logo|prefacio|introducci[oó]n|presentaci[oó]n|agradecimientos|ap[eé]ndices?|anexos?|bibliograf[ií]a|glosario|[ií]ndice( general| onom[aá]stico| anal[ií]tico| de \w+)?|conclusi[oó]n(es)?|dedicatoria|nota (del|de la) \w+|notas|cronolog[ií]a|preface|foreword|introduction|prologue|epilogue|acknowledge?ments|appendix|appendices|bibliography|glossary|contents|table of contents|index|afterword|conclusions?)\W*(\s[ivxlc\d]{1,4}\W*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    [GeneratedRegex(@"^\W*(parte|libro|part|book)\s|^\W*\w+\s+parte\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OfParts();

    [GeneratedRegex(@"^(\W*[Cc][Aa][Pp])[^ ]{1,3}[Uu][Ll][Oo] ")]
    private static partial Regex MisreadChapter();

    [GeneratedRegex(@"^\d{1,3}\. ")]
    private static partial Regex OnlyLeading();

    [GeneratedRegex(@"^\W*([IVXL]{1,7}|\d{1,3})\W*$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyNumber();

    /// <param name="pages">In the order of the document, each with what was read of it.</param>
    public static List<ChapterFound> Find(IReadOnlyList<(int Page, PageReading Reading)> pages)
    {
        const int MostLetters = 90, LeastWords = 40;
        var read = pages.Where(p => p.Reading is { PixelWidth: > 0, Words.Count: > 0 }).ToList();
        // All in fractions of the width of the page, because each one is read at its own size
        var heights = read.SelectMany(p => p.Reading.Words.Select(w => (Kind: KindOf(w), Height: w.Height / p.Reading.PixelWidth))).ToLookup(w => w.Kind, w => w.Height);
        var usual = Median(heights.SelectMany(g => g));
        if (usual <= 0) return new();
        var kinds = Enumerable.Range(0, 4).Select(k => heights[k].Any() ? Median(heights[k]) : usual).ToArray();
        var lined = read.ConvertAll(p => (p.Page, Lines: LinesOf(p.Reading, kinds), p.Reading.WordCount));

        // The same words at the top of page after page are the header: of the book when they are all along it, or of the chapter, that began in the first of them
        var headers = lined.SelectMany(p => p.Lines.Take(2).Where(l => Letters(l.Text) >= 3).Select(l => (Key: Key(l.Text), p.Page))).GroupBy(h => h.Key, h => h.Page).Where(g => g.Distinct().Count() >= 3)
            .ToDictionary(g => g.Key, g => g.Max() - g.Min() > (pages[^1].Page - pages[0].Page) * 0.4 ? -1 : g.Min());

        var found = new List<(int Page, string Title)>();
        foreach (var (page, all, words) in lined)
        {
            var lines = all.Where((l, i) => i > 1 || !headers.TryGetValue(Key(l.Text), out var began) || began == page).ToList();
            // A list of the chapters says all of them
            var said = lines.Count(l => Numbered().IsMatch(l.Text) || Named().IsMatch(l.Text));
            var text = lines.Where(l => Letters(l.Text) >= 25).ToList();
            double left = Median(text.Select(l => l.Left)), right = Median(text.Select(l => l.Right)), step = StepOf(text, usual);
            var starts = lines.FindIndex(l => Letters(l.Text) > 0);

            bool Alone(int i)
            {
                double above = i == 0 ? double.MaxValue : lines[i].Top - lines[i - 1].Bottom, below = i == lines.Count - 1 ? double.MaxValue : lines[i + 1].Top - lines[i].Bottom;
                return below > step * 0.9 && above > step * 0.9;
            }
            bool Centred(Line l) => right > left && Math.Abs(l.Middle - (left + right) / 2) < (right - left) * 0.08 && l.Width < (right - left) * 0.75;
            bool Large(Line l) => l.Tall > (Letters(l.Text) > 45 ? 1.5 : 1.25);
            bool Capitals(Line l) => Letters(l.Text) >= 4 && !l.Text.Any(char.IsLower);
            bool Heading(int i) => Letters(lines[i].Text) is >= 3 and <= MostLetters && !char.IsLower(lines[i].Text.First(char.IsLetter)) && (Large(lines[i]) || Capitals(lines[i]) && Centred(lines[i]));

            // A few short lines at the top and the text well below: where a chapter begins, whatever its letters are like
            var body = lines.FindIndex(l => l.Width > (right - left) * 0.8 && Letters(l.Text) >= 20);
            var sunk = right > left && starts >= 0 && body > starts && body - starts <= 4 && lines.Count - body >= 5 && Enumerable.Range(starts, body - starts).All(i => lines[i].Width < (right - left) * 0.75)
                && Enumerable.Range(starts, body - starts).Max(i => lines[i + 1].Top - lines[i].Bottom) > step * 5;

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var letters = Letters(line.Text);
                bool says = letters <= MostLetters && (Numbered().IsMatch(line.Text) && (letters <= 30 || Large(line)) || Named().IsMatch(line.Text)) && (Large(line) || Capitals(line) || Centred(line) || i == starts || Alone(i));
                // Without saying so it has to be the beginning of a page of text: in a cover all is large
                var looks = !says && words >= LeastWords && text.Count >= 5 && (sunk && i == starts && letters is >= 3 and <= MostLetters && !char.IsLower(line.Text.First(char.IsLetter)) && line.Text[^1] is not ('.' or ',' or ';' or ':' or '-') || Heading(i) && (Large(line) || Above(lines, i) > step * 0.9));
                var number = !says && !looks && words >= LeastWords && text.Count >= 5 && OnlyNumber().IsMatch(line.Text) && line.Bottom < lines[^1].Bottom * 0.7
                    && Centred(line) && (Large(line) || line.Text.Any(char.IsLetter) && Alone(i));
                if (!says && !looks && !number) continue;
                if (said >= 4) { if (Named().IsMatch(line.Text)) found.Add((page, Clean(line.Text))); break; }
                // A heading of several lines, or the name after the number
                var title = Clean(line.Text);
                var last = i;
                while (last + 1 < lines.Count && (Heading(last + 1) || Capitals(line) && Capitals(lines[last + 1])) && !Numbered().IsMatch(lines[last + 1].Text) && lines[last + 1].Top - lines[last].Bottom < usual * (last == i ? 7 : 4) && Letters(title) < MostLetters)
                {
                    var goes = last == i && (says && Numbered().IsMatch(line.Text) || number);
                    var broken = lines[last].Text.EndsWith('-');
                    title = (goes ? title.TrimEnd('.', ':') + ". " : broken ? title : title + " ") + Clean(lines[++last].Text);
                }
                // The number may be under or beside its name
                if (looks && last + 1 < lines.Count && OnlyNumber().IsMatch(lines[last + 1].Text) && Large(lines[last + 1])) title = Clean(lines[last + 1].Text) + ". " + title;
                if (number || says || Reads(title)) found.Add((page, title));
                break;
            }
        }

        var kept = new List<(int Page, string Title)>();
        foreach (var one in found) 
        {
            // «Capítulo VI» and «Capítulo VII» are nearly the same
            var numbered = Numbered().IsMatch(one.Title);
            if (!kept.Any(k => numbered ? Key(k.Title) == Key(one.Title) : Alike(Key(k.Title), Key(one.Title)))) kept.Add(one);
        }
        var inPart = false;
        return kept.ConvertAll(f =>
        {
            var part = OfParts().IsMatch(f.Title);
            if (part || Named().IsMatch(f.Title)) { inPart = part; return new ChapterFound(f.Page, f.Title, 0); }
            return new ChapterFound(f.Page, f.Title, inPart ? 1 : 0);
        });
    }

    static double Above(List<Line> lines, int i) => i == 0 ? double.MaxValue : lines[i].Top - lines[i - 1].Bottom;

    /// <summary>What was read, in lines from top to bottom; all in fractions of the width of the page.</summary>
    static List<Line> LinesOf(PageReading reading, double[] kinds)
    {
        double width = reading.PixelWidth;
        double SizeOf(ScanWord word) => word.Height / width / kinds[KindOf(word)];
        var lines = new List<List<ScanWord>>();
        foreach (var word in reading.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Y + w.Height / 2))
        {
            var middle = word.Y + word.Height / 2;
            // Beside one of the last ones, by the height of both
            var line = lines.AsEnumerable().Reverse().Take(4).FirstOrDefault(l => l.Any(o => middle > o.Y && middle < o.Y + o.Height || o.Y + o.Height / 2 is var m && m > word.Y && m < word.Y + word.Height)
                && !l.Any(o => Math.Min(o.X + o.Width, word.X + word.Width) - Math.Max(o.X, word.X) > Math.Min(o.Width, word.Width) * 0.5));
            if (line == null) lines.Add(line = new());
            line.Add(word);
        }
        return lines.Select(l =>
        {
            l.Sort((a, b) => a.X.CompareTo(b.X));
            // The number of the chapter, much larger, at the right of its name
            var number = l.Count > 1 && OnlyNumber().IsMatch(l[^1].Text) && SizeOf(l[^1]) > Median(l.SkipLast(1).Select(SizeOf)) * 1.8 ? l[^1] : null;
            if (number != null) l.RemoveAt(l.Count - 1);
            return new Line
            {
                Text = (number == null ? "" : number.Text + ". ") + Said(string.Join(" ", l.Select(w => w.Text))), Left = l[0].X / width, Right = l.Max(w => w.X + w.Width) / width, Top = l.Min(w => w.Y) / width, Bottom = l.Max(w => w.Y + w.Height) / width,
                Tall = (number == null ? Median(l.Select(SizeOf)) : SizeOf(number)),
            };
        }).OrderBy(l => l.Top).ToList();
    }

    /// <summary>The accent of a capital is what is read worst: «CAPfTULO».</summary>
    static string Said(string line) => MisreadChapter().Replace(line, m => m.Groups[1].Value + (char.IsUpper(m.Groups[1].Value[^1]) ? "ÍTULO" : "ítulo") + " ");

    /// <summary>A word is as tall as its letters are, «página» twice as «casa», in a proportion that each typeface has: it is compared with the words of the document that are like it.</summary>
    internal static int KindOf(ScanWord word) =>
        (word.Text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhkltijáéíóúñü¿?¡!()".Contains(c)) ? 1 : 0) + (word.Text.Any(c => "gjpqy¿¡(),;".Contains(c)) ? 2 : 0);

    /// <summary>The usual gap between a line and the next one.</summary>
    static double StepOf(List<Line> text, double usual) => Math.Max(usual * 0.5, Median(text.Zip(text.Skip(1), (a, b) => b.Top - a.Bottom).Where(g => g > 0)));

    static double Median(IEnumerable<double> values) { var all = values.Order().ToList(); return all.Count == 0 ? 0 : all[all.Count / 2]; }
    static int Letters(string text) => text.Count(char.IsLetter);
    static string Clean(string text) => Regex.Replace(text, @"\s+", " ").Trim(' ', '-', '—', '–', '·', '•', '_', '*', '|', '~', ',', ';');

    /// <summary>Not what comes out of reading a stain or a drawing: nearly all letters, and some word with its capitals where they go.</summary>
    static bool Reads(string title) =>
        Letters(title) >= OnlyLeading().Replace(title, "").Count(c => !char.IsWhiteSpace(c) && !"¿?¡!«»\"'“”.,:-–—()".Contains(c)) * 0.75
        && Regex.Split(title, @"\P{L}+").Any(w => Regex.IsMatch(w, @"^(\p{L}?\p{Ll}{2,}|\p{Lu}{3,})$") && w.Any(c => "aeiouáéíóúAEIOUÁÉÍÓÚ".Contains(c)));

    /// <summary>The same title, although a letter or two were read otherwise; or the end of one that also has its number.</summary>
    internal static bool Alike(string earlier, string later)
    {
        if (earlier == later) return true;
        if (later.Length < 8 || earlier.Length < later.Length - 2) return false;
        var end = earlier[^Math.Min(earlier.Length, later.Length)..];
        var row = Enumerable.Range(0, end.Length + 1).ToArray();
        for (var i = 1; i <= later.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= end.Length; j++) (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (later[i - 1] == end[j - 1] ? 0 : 1)));
        }
        return row[^1] <= later.Length / 8;
    }

    /// <summary>Without its marks.</summary>
    internal static string Key(string title)
    {
        var only = string.Concat(title.Normalize(NormalizationForm.FormD).Where(c => char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        return only.Length == 0 ? title : only;
    }
}
