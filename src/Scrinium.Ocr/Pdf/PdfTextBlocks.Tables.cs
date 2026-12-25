using System.Text.RegularExpressions;

namespace Scrinium.Search.Extraction;

/// <summary>
/// Tables and lists in columns (a name and its post, a title and its page). Their lines are one under another like those of a text, but each is an entry that goes with
/// what is beside it: every cell becomes a block of its own, that keeps its height. No rules are needed, only entries that begin together in several rows.
/// </summary>
internal static partial class PdfTextBlocks
{
    enum Begins { GoesOn, No, Unknown, Yes }

    sealed class Column
    {
        public PdfTextBlock Block;
        public double Right;           // how far its lines could have gone
        public bool Text;              // some of its lines go on in the next one
        public bool Prose;             // its lines end because the next word had no room
        public Begins[] Entries;       // whether each line begins one
    }

    sealed record Row(PdfTextLine Left, PdfTextLine Right);

    static bool Level(PdfTextLine a, PdfTextLine b) => Math.Abs(a.Baseline - b.Baseline) < Math.Min(a.Size, b.Size) * 0.35;

    /// <summary>One over the other in the same column, by any of its edges.</summary>
    static bool InColumn(PdfTextLine a, PdfTextLine b)
    {
        var near = Math.Min(a.Size, b.Size) * 0.7;
        return Math.Abs(a.Left - b.Left) < near || Math.Abs(a.Right - b.Right) < near || Math.Abs(a.Left + a.Right - b.Left - b.Right) < near;
    }

    static List<PdfTextBlock> Cells(List<PdfTextBlock> blocks)
    {
        var lines = blocks.SelectMany(b => b.Lines).OrderByDescending(l => l.Baseline).ThenBy(l => l.Left).ToList();
        // What each line has at its right, the nearest
        var next = new Dictionary<PdfTextLine, PdfTextLine>();
        for (var i = 0; i < lines.Count; i++)
            for (var k = i - 1; k >= 0 && lines[k].Baseline - lines[i].Baseline < 40; k--)
            {
                if (!Level(lines[i], lines[k])) continue;
                var (a, b) = lines[i].Left < lines[k].Left ? (lines[i], lines[k]) : (lines[k], lines[i]);
                if (b.Left > a.Right && (!next.TryGetValue(a, out var now) || b.Left < now.Left)) next[a] = b;
            }
        if (next.Count < 3) return blocks;

        var columns = new Dictionary<PdfTextLine, (Column Of, int At)>();
        foreach (var block in blocks)
        {
            var column = Look(block, lines, next);
            for (var i = 0; i < block.Lines.Count; i++) columns[block.Lines[i]] = (column, i);
        }

        // Few words in each line, and an entry beside every one of them: they are entries too
        foreach (var column in columns.Values.Select(c => c.Of).Distinct().Where(c => c.Prose && !c.Text && c.Block.Lines.Average(l => l.Letters) < 25).ToList())
            if (column.Block.Lines.All(l => lines.Any(o => o != l && Level(o, l) && !columns[o].Of.Prose && columns[o].Of.Entries[columns[o].At] == Begins.Yes)))
            {
                column.Prose = false;
                Array.Fill(column.Entries, Begins.Yes);
            }

        // Rows: two entries that begin together, over others that are in the same two columns
        var groups = new List<List<Row>>();
        foreach (var (left, right) in next.OrderByDescending(n => n.Key.Baseline))
        {
            var (a, i) = columns[left];
            var (b, k) = columns[right];
            if (Ratio(left.Size, right.Size) > 1.25) continue; // a title beside a text
            if (a.Prose && b.Prose || a.Entries[i] < (a.Prose ? Begins.Yes : Begins.Unknown) || b.Entries[k] < (b.Prose ? Begins.Yes : Begins.Unknown)) continue;
            var group = groups.LastOrDefault(g => g[^1].Left.Baseline - left.Baseline < left.Size * 12 && InColumn(g[^1].Left, left) && InColumn(g[^1].Right, right));
            if (group == null) groups.Add(group = new());
            group.Add(new Row(left, right));
        }
        var tables = groups.Where(g => g.Count >= 3).ToList();
        if (tables.Count == 0) return blocks;

        // A row whose beginning was not told by itself, but is in the same two columns
        foreach (var (left, right) in next)
        {
            Column a = columns[left].Of, b = columns[right].Of;
            if (a.Prose || b.Prose || Ratio(left.Size, right.Size) > 1.25) continue;
            tables.FirstOrDefault(g => g.Any(p => Math.Abs(p.Left.Baseline - left.Baseline) < left.Size * 12 && InColumn(p.Left, left) && InColumn(p.Right, right)))?.Add(new Row(left, right));
        }

        var members = tables.SelectMany(g => g).SelectMany(p => new[] { columns[p.Left].Of, columns[p.Right].Of }).ToHashSet();
        var result = blocks.Where(b => !members.Any(m => m.Block == b)).ToList();
        var inside = members.SelectMany(m => m.Block.Lines).ToList();
        foreach (var column in members)
        {
            Measure(column.Block);
            PdfTextBlock cell = null;
            for (var i = 0; i < column.Block.Lines.Count; i++)
            {
                var line = column.Block.Lines[i];
                if (cell == null || BeginsRow(column, i, inside, columns)) result.Add(cell = new PdfTextBlock { Cell = true });
                cell.Lines.Add(line);
            }
        }
        foreach (var cell in result.Where(b => b.Cell)) Settle(cell, columns[cell.Lines[0]].Of, inside, columns);
        return result;
    }

    static readonly Regex Joins = new(@"^(?:and|or|of|for|et|ou|de|des|du|und|oder|von|e|ed|o|di|y|del)\b", RegexOptions.Compiled);

    static Column Look(PdfTextBlock block, List<PdfTextLine> all, Dictionary<PdfTextLine, PdfTextLine> next)
    {
        var lines = block.Lines;
        double left = lines.Min(l => l.Left), right = lines.Max(l => l.Right), size = lines[0].Size;
        // A comma at the end, or a small letter at the beginning when others have a capital: one text in several lines
        var wordy = lines.Count > 2 && lines.Average(l => l.Words.Count) >= 3.5;
        bool GoesOn(int i) => wordy && char.IsLower(lines[i].Text[0]) && !EndOfSentence.IsMatch(lines[i - 1].Text) ||  lines[i - 1].Text[^1] is ',' or '-' or '\u2010' or '\u2011' && lines[i - 1].Text.Any(char.IsLetter)
            || Joins.IsMatch(lines[i].Text) || char.IsLower(lines[i].Text[0]) && lines.Any(l => char.IsUpper(l.Text[0])) && right - left - (lines[i - 1].Right - lines[i - 1].Left) < (right - left) * 0.4;
        var text = Enumerable.Range(1, lines.Count - 1).Any(GoesOn);
        // Its column can go on in other blocks, up to where the next one begins
        var limit = lines.Where(next.ContainsKey).Select(l => next[l].Left).DefaultIfEmpty(right).Min();
        if (!text) foreach (var line in all)
            if (line.Right > right && line.Right < limit && Math.Abs(line.Left - left) < size * 0.5 && Ratio(line.Size, size) < 1.2 && line.Baseline < lines[0].Baseline + size * 12 && line.Baseline > lines[^1].Baseline - size * 12) right = line.Right;

        // Short entries with much paper after them: they did not end there for lack of room
        if (!text && lines.Average(l => l.Letters) < 25)
        {
            var end = lines.Any(next.ContainsKey) ? limit : all.Max(l => l.Right) + size * 3;
            if (end - right > size * 4) right = end - size * 1.5;
        }

        var downs = lines.Zip(lines.Skip(1), (a, b) => a.Baseline - b.Baseline).ToList();
        var least = downs.Count == 0 ? 0 : downs.Min();
        var column = new Column { Text = text, Block = block, Right = right, Entries = new Begins[lines.Count] };
        column.Entries[0] = Begins.Yes;
        int early = 0, full = 0;
        for (var i = 1; i < lines.Count; i++)
        {
            PdfTextLine before = lines[i - 1], line = lines[i];
            bool letters = line.Text.Any(char.IsLetter), lettersBefore = before.Text.Any(char.IsLetter);
            var room = right - left - (before.Right - before.Left);
            var fits = room > line.Words[0].Right - line.Words[0].Left + size * 0.8;
            if (GoesOn(i)) { full++; column.Entries[i] = Begins.GoesOn; }
            else if (fits || !letters && !lettersBefore) { early++; column.Entries[i] = Begins.Yes; }
            else if (line.Bullet || Item.IsMatch(line.Text) || downs[i - 1] > least * 1.2) { early++; column.Entries[i] = Begins.Yes; }
            else if (before.Words.Count == 1 && line.Words.Count == 1) column.Entries[i] = Begins.Unknown;
            else { full++; column.Entries[i] = Begins.No; }
        }
        column.Prose = lines.Count > 2 && full > 0 && early < (early + full) * 0.4;
        return column;
    }

    /// <summary>Whether a line begins a cell: by itself, or because what is beside it does.</summary>
    static bool BeginsRow(Column column, int at, List<PdfTextLine> inside, Dictionary<PdfTextLine, (Column Of, int At)> columns)
    {
        var own = column.Entries[at];
        if (column.Prose && own != Begins.Yes || own == Begins.GoesOn) return false;
        var line = column.Block.Lines[at];
        // Without anything beside it, a line goes with the one over it, but in a list with gaps
        bool Accompanied(PdfTextLine one) => inside.Any(l => l != one && Level(l, one) && Ratio(l.Size, one.Size) < 1.25);
        if (own == Begins.Yes) return Accompanied(line) || Item.IsMatch(line.Text) || column.Block.Lines.Count(Accompanied) >= column.Block.Lines.Count * 0.6;
        var beside = inside.Where(l => l != line && Level(l, line)).Select(l => columns[l].Of.Entries[columns[l].At]).ToList();
        // Two cells of one word each, over another two: nothing says it, but they would hardly go on together
        return beside.Contains(Begins.Yes) || own == Begins.Unknown && beside.Count > 0 && beside.TrueForAll(b => b >= Begins.Unknown);
    }

    /// <summary>How the text of a cell is set, as its column says, and the room it has.</summary>
    static void Settle(PdfTextBlock cell, Column column, List<PdfTextLine> inside, Dictionary<PdfTextLine, (Column Of, int At)> columns)
    {
        PdfTextLine first = cell.Lines[0], last = cell.Lines[^1];
        // The column, though its lines are in several blocks: they are too far apart, or look different
        var mates = inside.Where(l => InColumn(l, first) && Math.Abs(l.Baseline - first.Baseline) < first.Size * 30).ToList();
        var near = first.Size * 0.6;
        int Share(Func<PdfTextLine, double> of) => mates.Count(l => Math.Abs(of(l) - of(first)) < near);
        int left = Share(l => l.Left), right = Share(l => l.Right), center = Share(l => (l.Left + l.Right) / 2);
        // At the left unless it is clear: some lines of any list end together by chance
        cell.CellAlign = left * 1.5 >= Math.Max(right, center) ? PdfAlign.Left : right >= center ? PdfAlign.Right : PdfAlign.Center;

        // Only those that keep the same edge, and up to where another table begins
        Func<PdfTextLine, double> edge = cell.CellAlign switch { PdfAlign.Left => l => l.Left, PdfAlign.Right => l => l.Right, _ => l => (l.Left + l.Right) / 2 };
        mates = mates.Where(l => Math.Abs(edge(l) - edge(first)) < first.Size * 0.7).OrderByDescending(l => l.Baseline).ToList();
        int own = mates.IndexOf(first), top = own, end = own;
        while (top > 0 && mates[top - 1].Baseline - mates[top].Baseline < first.Size * 6) top--;
        while (end + 1 < mates.Count && mates[end].Baseline - mates[end + 1].Baseline < first.Size * 6) end++;
        mates = mates.GetRange(top, end - top + 1);

        var from = Math.Min(cell.Lines.Min(l => l.Left), mates.Min(l => l.Left));
        var to = Math.Max(cell.Lines.Max(l => l.Right), mates.Max(l => l.Right));
        // The rest of its row says how low it can go; and what is beside, at any height of the table, how far
        var under = mates.Where(l => l.Baseline < last.Baseline - last.Size * 0.5).Select(l => l.Baseline).DefaultIfEmpty(double.MinValue).Max();
        cell.Floor = inside.Where(l => l.Baseline <= last.Baseline && l.Baseline > under + last.Size && l.Baseline > first.Baseline - first.Size * 12 && SameRow(l)).Select(l => l.Baseline).DefaultIfEmpty(last.Baseline).Min();
        cell.CellLeft = from;
        cell.CellRight = to;
        // Where a cell of the column needed a second line, the column goes no further
        cell.Narrow = mates.Any(l => !BeginsRow(columns[l].Of, columns[l].At, inside, columns));

        bool SameRow(PdfTextLine line)
        {
            var (of, at) = columns[line];
            while (at > 0 && !BeginsRow(of, at, inside, columns)) at--;
            return Level(of.Block.Lines[at], first);
        }
    }
}
