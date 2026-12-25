using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel
{
    /// <summary>
    /// Every "database" (the inbox and each base) has its own Lucene index under the local profile. Finding, updating, searching and reading them is
    /// <see cref="IndexCatalog"/> in the core; what is here is which indexes this computer has (the Inbox and the bases of the configuration, with the options of
    /// this machine) and the shapes its callers already use.
    /// </summary>
    internal sealed class IndexService : IDocumentIndex
    {
        readonly IndexCatalog _catalog;
        readonly Config _config;

        public IndexCatalog Catalog => _catalog;
        public ExtractorRegistry Extractors => _catalog.Extractors;

        public IndexService(Config config)
        {
            _config = config;
            _catalog = new IndexCatalog(() => Definitions(_config), () => Effective(_config.IndexFolder),
                new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => Config.InboxPath)
            {
                Thumbnails = new ThumbnailMaker(new ThumbnailRenderer()),
                ThumbnailsAutomatic = () => _config.Thumbnails,
                Journal = new ChangeJournal(Config.Dir, () => MachineSettings.Current.SharedFolder, () => MachineSettings.Current.Roots, () => _config.Bases.Append(Config.InboxPath), _config.IsLocalBase),
            };
            OwnChanges.Journal = _catalog.Journal;
        }

        public static string DefaultStorageFolder => IndexCatalog.DefaultStorageFolder;

        /// <summary>The configured folder, or the default under the local profile when none is set.</summary>
        public static string Effective(string configured) => IndexCatalog.Effective(configured);

        public string StorageFolder => _catalog.StorageFolder;

        /// <summary>Only one indexing run at a time across every window: Lucene allows a single writer per index.</summary>
        public bool TryBeginUpdate() => _catalog.TryBeginUpdate();

        public void EndUpdate() => _catalog.EndUpdate();

        public IReadOnlyList<IndexDefinition> Definitions(Config config)
        {
            var list = new List<IndexDefinition> { new IndexDefinition { Name = "Inbox", BaseRoot = Config.InboxPath, PortableId = "{Inbox}", DownloadOnlineFiles = MachineSettings.Current.DownloadOnlineFiles, NamesFirst = MachineSettings.Current.NamesFirst } };
            foreach (var b in config.Bases) list.Add(DefinitionFor(b, config.BaseName(b)));
            return list;
        }

        /// <summary>
        /// The index of a base. Its folder name comes from the base's folder and portable form, so copying the index to another computer keeps it valid
        /// and renaming the base (<paramref name="name"/>, shown in searches) does not lose it.
        /// </summary>
        public static IndexDefinition DefinitionFor(string baseRoot, string name = null)
        {
            return new IndexDefinition
            {
                Name = BaseNaming.DisplayName(baseRoot, name),
                BaseRoot = baseRoot,
                PortableId = SharedConfig.MakePortable(baseRoot, MachineSettings.Current.Roots),
                DownloadOnlineFiles = MachineSettings.Current.DownloadOnlineFiles,
                NamesFirst = MachineSettings.Current.NamesFirst,
            };
        }

        public string DirectoryFor(IndexDefinition definition) => _catalog.DirectoryFor(definition);

        /// <summary>
        /// Deletes the index of a base that is being removed from the list (it can always be rebuilt). Returns the bytes freed, or -1 when it was
        /// not deleted (an update is running, or a file is locked): the message says why.
        /// </summary>
        public long DeleteIndexOf(string baseRoot, out string message) => _catalog.DeleteIndexOf(DefinitionFor(baseRoot), out message);

        public IndexMetadata MetadataFor(IndexDefinition definition) => _catalog.MetadataFor(definition);

        public Task<IndexUpdateResult> UpdateAsync(IndexDefinition definition, bool rebuild, IProgress<IndexProgress> progress, CancellationToken ct) =>
            _catalog.UpdateAsync(definition, rebuild, progress, ct);

        /// <summary>After files were moved or copied: refreshes only the folders involved, and only in indexes that already exist. Returns the names of the indexes updated.</summary>
        public Task<IndexUpdateResult> RereadAsync(IndexDefinition definition, IReadOnlyCollection<string> relativePaths, IProgress<IndexProgress> progress, CancellationToken ct) =>
            _catalog.RereadAsync(definition, relativePaths, progress, ct);

        public Task<List<string>> UpdateAfterTransferAsync(IReadOnlyList<KeyValuePair<string, string>> items, bool moved, bool ours = true) => _catalog.UpdateAfterTransferAsync(items, moved, ours);

        /// <summary>The thumbnail of a PDF or ePub for the icon view (see <see cref="IndexCatalog.GetThumbnailAsync"/>); none when they are turned off.</summary>
        public Task<byte[]> GetThumbnailAsync(string fullPath, bool make, CancellationToken ct) =>
            _config.Thumbnails ? _catalog.GetThumbnailAsync(fullPath, make, ct) : Task.FromResult<byte[]>(null);

        public Task<Scrinium.Core.ThumbnailPassResult> UpdateThumbnailsAsync(IndexDefinition definition, bool retryFailed, bool redoAll, IProgress<IndexProgress> progress, CancellationToken ct) =>
            _catalog.UpdateThumbnailsAsync(definition, retryFailed, redoAll, progress, ct);

        /// <summary>The text the index already holds for this file (instant), or null when it is not indexed or changed since.</summary>
        public string TryGetIndexedContent(string fullPath) => _catalog.TryGetIndexedContent(fullPath);

        /// <summary>Only indexes that have been built at least once can be searched.</summary>
        public List<SearchTarget> Targets(IEnumerable<IndexDefinition> definitions) => _catalog.Targets(definitions);

        /// <summary>Folders (other than where the files are now, and never the Inbox) that hold documents similar to <paramref name="sources"/>.</summary>
        public Task<IReadOnlyList<FolderSuggestion>> SuggestFoldersAsync(Config config, IReadOnlyList<string> sources) => _catalog.SuggestFoldersAsync(sources);

        /// <summary>The documents of the indexed bases (and the Inbox) most like <paramref name="source"/>, best first.</summary>
        public Task<IReadOnlyList<SimilarDocument>> SimilarDocumentsAsync(Config config, string source, int max) => _catalog.SimilarDocumentsAsync(source, max);

        public Task<SearchResult> SearchAsync(IReadOnlyList<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix = null,
            IReadOnlyList<string> onlyFiles = null, IReadOnlyList<string> onlyFolders = null) =>
            _catalog.SearchAsync(targets, query, max, ct, folderPrefix, onlyFiles, onlyFolders);

        Task<SearchResult> IDocumentIndex.SearchAsync(List<SearchTarget> targets, string query, int max, CancellationToken ct, string folderPrefix, IReadOnlyList<string> onlyFiles) =>
            SearchAsync(targets, query, max, ct, folderPrefix, onlyFiles);
    }
}
