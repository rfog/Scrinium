namespace Anaquel.Mac;

/// <summary>Extended page selection semantics for the PDF organizer, matching the WPF organizer.</summary>
internal static class PdfPageSelectionPolicy
{
    public static IReadOnlyList<int> Initial(int pageCount)
    {
        if (pageCount < 0) throw new ArgumentOutOfRangeException(nameof(pageCount));
        return Array.Empty<int>();
    }

    public static IReadOnlyList<int> AllPages(int pageCount) =>
        Enumerable.Range(1, Math.Max(0, pageCount)).ToArray();

    public static IReadOnlyList<int> ApplyClick(IEnumerable<int> selectedPages, int anchor, int page, int pageCount,
        bool toggle, bool extend)
    {
        if (pageCount <= 0 || page < 1 || page > pageCount)
            return selectedPages.Where(candidate => candidate >= 1 && candidate <= pageCount).Distinct().Order().ToArray();

        var selected = new HashSet<int>(selectedPages.Where(candidate => candidate >= 1 && candidate <= pageCount));
        if (extend)
        {
            if (!toggle) selected.Clear();
            var first = anchor >= 1 && anchor <= pageCount ? anchor : page;
            for (var number = Math.Min(first, page); number <= Math.Max(first, page); number++) selected.Add(number);
        }
        else if (toggle)
        {
            if (!selected.Add(page)) selected.Remove(page);
        }
        else
        {
            selected.Clear();
            selected.Add(page);
        }
        return selected.Order().ToArray();
    }
}
