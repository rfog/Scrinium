namespace Anaquel.Mac;

internal static class MacTreeRootOrder
{
    /// <param name="devonthink">DEVONthink's branch, right under the Inbox; null when it is switched off.</param>
    internal static IReadOnlyList<T> Arrange<T>(T inbox, T favorites, T savedSearches, IEnumerable<T> bases, T feeds, T? devonthink = null)
        where T : class
    {
        var roots = new List<T> { inbox };
        if (devonthink is not null) roots.Add(devonthink);
        roots.Add(favorites);
        roots.Add(savedSearches);
        roots.AddRange(bases);
        roots.Add(feeds);
        return roots;
    }
}
