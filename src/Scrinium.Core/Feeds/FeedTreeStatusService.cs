using Scrinium.Feeds;

namespace Scrinium.Core;

public sealed record FeedTreeUnreadSnapshot(IReadOnlyDictionary<string, int?> CountsByUrl, int TotalUnread);

public static class FeedTreeStatusService
{
    public static void RetainConfiguredSources(
        IDictionary<string, IReadOnlyList<FeedEntry>> cachedEntries,
        IEnumerable<FeedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(cachedEntries);
        ArgumentNullException.ThrowIfNull(sources);
        var configuredUrls = sources.Select(source => source.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var staleUrl in cachedEntries.Keys.Where(url => !configuredUrls.Contains(url)).ToArray())
            cachedEntries.Remove(staleUrl);
    }

    public static FeedTreeUnreadSnapshot CalculateUnreadCounts(
        IReadOnlyList<FeedSource> sources,
        IReadOnlyDictionary<string, IReadOnlyList<FeedEntry>> cachedEntries,
        Func<string, bool> isRead)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(cachedEntries);
        ArgumentNullException.ThrowIfNull(isRead);
        var counts = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        foreach (var source in sources)
        {
            if (!cachedEntries.TryGetValue(source.Url, out var entries))
            {
                counts[source.Url] = null;
                continue;
            }
            var unread = entries.Count(entry => !isRead(entry.Id));
            counts[source.Url] = unread;
            total += unread;
        }
        return new FeedTreeUnreadSnapshot(counts, total);
    }

    public static FeedTreeUnreadSnapshot CalculateUnreadCountsByEntry(
        IReadOnlyList<FeedSource> sources,
        IReadOnlyDictionary<string, IReadOnlyList<FeedEntry>> cachedEntries,
        Func<FeedEntry, bool> isRead)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(cachedEntries);
        ArgumentNullException.ThrowIfNull(isRead);
        var counts = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        foreach (var source in sources)
        {
            if (!cachedEntries.TryGetValue(source.Url, out var entries))
            {
                counts[source.Url] = null;
                continue;
            }
            var unread = entries.Count(entry => !isRead(entry));
            counts[source.Url] = unread;
            total += unread;
        }
        return new FeedTreeUnreadSnapshot(counts, total);
    }
}
