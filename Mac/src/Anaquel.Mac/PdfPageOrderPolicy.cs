namespace Anaquel.Mac;

/// <summary>
/// The order of the pages in the organizer view (port of Anaquel 1.12.0–1.12.1): it can be rearranged, and pages left out, before a new PDF is
/// written in that order. The original PDF is never changed by this. Pages are 1-based numbers of the original; those added from other PDFs have higher
/// ones (PdfPageTable).
/// </summary>
internal static class PdfPageOrderPolicy
{
    /// <summary>Each selected page swaps with its neighbour (−1 towards the start, +1 towards the end); moving the leading ones first keeps a block together.</summary>
    public static List<int> MoveBy(IReadOnlyList<int> order, IReadOnlyCollection<int> selected, int delta)
    {
        var result = order.ToList();
        var moving = delta < 0
            ? result.Where(selected.Contains).ToList()
            : result.Where(selected.Contains).Reverse().ToList();
        foreach (var page in moving)
        {
            var index = result.IndexOf(page);
            var target = index + Math.Sign(delta);
            if (target < 0 || target >= result.Count || selected.Contains(result[target])) continue;
            (result[index], result[target]) = (result[target], result[index]);
        }
        return result;
    }

    /// <summary>
    /// The dragged pages (kept in their view order) go to <paramref name="insertAt"/>, a position in the current order (0 = before the first page,
    /// <c>order.Count</c> = after the last). Removing them first shifts that position by the number of them that sat before it.
    /// </summary>
    public static List<int> MoveTo(IReadOnlyList<int> order, IReadOnlyCollection<int> dragged, int insertAt)
    {
        var result = order.ToList();
        var moving = result.Where(dragged.Contains).ToList();
        if (moving.Count == 0) return result;
        insertAt = Math.Clamp(insertAt, 0, result.Count);
        insertAt -= result.Take(insertAt).Count(dragged.Contains);
        result.RemoveAll(dragged.Contains);
        result.InsertRange(Math.Clamp(insertAt, 0, result.Count), moving);
        return result;
    }

    /// <summary>The added pages take the place of the replaced ones: where the first of them was.</summary>
    public static List<int> Replace(IReadOnlyList<int> order, IReadOnlyCollection<int> replaced, IReadOnlyList<int> added)
    {
        var at = order.TakeWhile(page => !replaced.Contains(page)).Count();
        var result = order.Where(page => !replaced.Contains(page)).ToList();
        result.InsertRange(at, added);
        return result;
    }

    /// <summary>A click in the view: plain picks one page, ⌘ adds or removes one, ⇧ selects the run between the anchor and the page in the view's order.</summary>
    public static IReadOnlyList<int> ApplyClick(IEnumerable<int> selectedPages, int anchor, int page, IReadOnlyList<int> order, bool toggle, bool extend)
    {
        var selected = new HashSet<int>(selectedPages.Where(order.Contains));
        if (!order.Contains(page)) return selected.ToArray();
        if (extend)
        {
            if (!toggle) selected.Clear();
            var from = order.Contains(anchor) ? order.ToList().IndexOf(anchor) : order.ToList().IndexOf(page);
            var to = order.ToList().IndexOf(page);
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) selected.Add(order[i]);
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
        return selected.ToArray();
    }

    /// <summary>The view no longer matches the original: pages moved or left out.</summary>
    public static bool IsChanged(IReadOnlyList<int> order, int pageCount) => !order.SequenceEqual(Enumerable.Range(1, pageCount));
}
