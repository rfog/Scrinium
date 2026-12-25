using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Core.Cli;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

// Stand-ins, named like the Windows app's classes, so AskService.cs and AiTasks.cs can be linked unchanged.
namespace Anaquel
{
    /// <summary>The part of the app's IndexService that AskService uses, over the indexes this core knows.</summary>
    internal sealed class IndexService : IDocumentIndex
    {
        readonly Env _env;
        readonly List<IndexDefinition> _definitions;
        readonly SearchService _search = new SearchService();

        public ExtractorRegistry Extractors { get; } = LinuxExtractors.Create();

        public IndexService(Env env, List<IndexDefinition> definitions) { _env = env; _definitions = definitions; }

        public List<SearchTarget> Targets(IEnumerable<IndexDefinition> scope) =>
            scope.Select(d => new SearchTarget(d.Name, _env.DirectoryFor(d), d.BaseRoot)).ToList();

        public Task<SearchResult> SearchAsync(List<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix = null, IReadOnlyList<string> onlyFiles = null) =>
            _search.SearchAsync(targets, query, max, ct, folderPrefix, onlyFiles);

        /// <summary>The text the index holds for a file, or null (not indexed, or only by name so far).</summary>
        public string TryGetIndexedContent(string fullPath)
        {
            var definition = _definitions
                .Where(d => fullPath.StartsWith(Path.GetFullPath(d.BaseRoot).TrimEnd('/') + "/", StringComparison.Ordinal))
                .OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
            return definition == null ? null : IndexContentReader.TryGetContent(_env.DirectoryFor(definition), definition.BaseRoot, fullPath);
        }
    }
}
