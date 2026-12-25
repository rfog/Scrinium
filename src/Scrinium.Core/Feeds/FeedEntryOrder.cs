using Scrinium.Feeds;

namespace Scrinium.Core;

public static class FeedEntryOrder
{
    /// <summary>Returns an upper-bound insertion point, preserving existing order for equal publication dates.</summary>
    public static int FindInsertionIndex<T>(IReadOnlyList<T> current, Func<T, FeedEntry> getEntry,
        FeedEntry candidate, bool oldestFirst)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(getEntry);
        ArgumentNullException.ThrowIfNull(candidate);
        var low = 0;
        var high = current.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (Compare(getEntry(current[middle]), candidate, oldestFirst) <= 0) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    public static int Compare(FeedEntry left, FeedEntry right, bool oldestFirst)
    {
        if (left.Published is null) return right.Published is null ? 0 : 1;
        if (right.Published is null) return -1;
        var result = left.Published.Value.CompareTo(right.Published.Value);
        return oldestFirst ? result : -result;
    }
}
