using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal static class PdfPreviewSearchQuery
{
    public static string? FromSearchHit(SearchHit? hit, IReadOnlyList<string> terms)
    {
        if (hit is null || !string.Equals(Path.GetExtension(hit.FullPath), ".pdf", StringComparison.OrdinalIgnoreCase))
            return null;

        var query = string.Join(" ", terms.Where(term => !string.IsNullOrWhiteSpace(term)).Select(term => term.Trim()));
        return query.Length == 0 ? null : query;
    }
}
