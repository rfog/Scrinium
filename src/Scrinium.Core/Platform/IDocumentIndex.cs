using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Searching;

namespace Scrinium.Core;

/// <summary>The part of an app's index service that «preguntar a los documentos» and the AI tasks need: search over the indexes and the text each file has there.</summary>
public interface IDocumentIndex
{
    ExtractorRegistry Extractors { get; }
    List<SearchTarget> Targets(IEnumerable<IndexDefinition> scope);
    /// <param name="onlyFiles">Only these files (relative to the base, with "/"); honoured with one target.</param>
    Task<SearchResult> SearchAsync(List<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix = null, IReadOnlyList<string> onlyFiles = null);

    /// <summary>The text the index holds for a file, or null (not indexed, or only by name so far).</summary>
    string TryGetIndexedContent(string fullPath);
}
