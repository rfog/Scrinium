namespace Scrinium.Feeds;

public sealed class FeedEntry
{
    public FeedEntry(string id, string title, string link, DateTimeOffset? published, string author, string contentHtml, string sourceName)
        : this(id, title, link, published, author, contentHtml, sourceName, null)
    {
    }

    private FeedEntry(string id, string title, string link, DateTimeOffset? published, string author, string contentHtml, string sourceName, string? legacyId)
    {
        Id = id;
        Title = title;
        Link = link;
        Published = published;
        Author = author;
        ContentHtml = contentHtml;
        SourceName = sourceName;
        LegacyId = legacyId;
    }

    public string Id { get; }
    public string Title { get; }
    public string Link { get; }
    public DateTimeOffset? Published { get; }
    public string Author { get; }
    public string ContentHtml { get; }
    public string SourceName { get; }
    /// <summary>Unscoped feed identifier used to read existing saved-state marks after source-scoped IDs were introduced.</summary>
    public string? LegacyId { get; }
    /// <summary>The web page a saved document came from, when <see cref="Link"/> points to the document itself.</summary>
    public string? OriginalUrl { get; private set; }

    internal FeedEntry WithScopedId(string id) => new FeedEntry(id, Title, Link, Published, Author, ContentHtml, SourceName, LegacyId ?? Id);

    /// <summary>The same entry with other content (the full article instead of the feed's summary).</summary>
    public FeedEntry WithContent(string contentHtml) => new FeedEntry(Id, Title, Link, Published, Author, contentHtml, SourceName, LegacyId) { OriginalUrl = OriginalUrl };

    public FeedEntry WithTitleAndContent(string title, string contentHtml) => new FeedEntry(Id, title, Link, Published, Author, contentHtml, SourceName, LegacyId) { OriginalUrl = OriginalUrl };

    public FeedEntry WithLink(string link) => new FeedEntry(Id, Title, link, Published, Author, ContentHtml, SourceName, LegacyId) { OriginalUrl = OriginalUrl };

    public FeedEntry WithOriginalUrl(string? url) => new FeedEntry(Id, Title, Link, Published, Author, ContentHtml, SourceName, LegacyId) { OriginalUrl = url };
}

public sealed class FeedSource
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>A feed as a document: its own title, and its entries.</summary>
public sealed class ParsedFeed
{
    public ParsedFeed(string? title, IReadOnlyList<FeedEntry> entries) { Title = title; Entries = entries; }
    public string? Title { get; }
    public IReadOnlyList<FeedEntry> Entries { get; }
}

/// <summary>What one reading of a feed gave: new content, nothing new (304), or a request to come back later (429, 503).</summary>
public sealed class FeedFetch
{
    public bool NotModified { get; init; }
    public bool Throttled { get; init; }
    public TimeSpan? RetryAfter { get; init; }
    public string? Title { get; init; }
    public IReadOnlyList<FeedEntry> Entries { get; init; } = Array.Empty<FeedEntry>();
    public string? ETag { get; init; }
    public string? LastModified { get; init; }
}
