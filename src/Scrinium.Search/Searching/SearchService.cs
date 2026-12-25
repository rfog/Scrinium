using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Lucene.Net.Analysis.TokenAttributes;
using Lucene.Net.Index;
using Lucene.Net.Queries;
using Lucene.Net.QueryParsers.Classic;
using Lucene.Net.Search;
using Lucene.Net.Search.Highlight;

namespace Scrinium.Search.Searching;

public sealed class SearchService
{
    private sealed class CancellationCheckingCollector(ICollector inner, CancellationToken cancellationToken) : ICollector
    {
        public bool AcceptsDocsOutOfOrder => inner.AcceptsDocsOutOfOrder;
        public void SetScorer(Scorer scorer) => inner.SetScorer(scorer);
        public void SetNextReader(AtomicReaderContext context) => inner.SetNextReader(context);
        public void Collect(int doc)
        {
            cancellationToken.ThrowIfCancellationRequested();
            inner.Collect(doc);
        }
    }

    /// <param name="folderPrefix">Only documents under this folder of the base, relative to it ("A/sub"). Honoured when one index is searched.</param>
    /// <param name="onlyFiles">Only these files of the base (relative paths with "/"), together with <paramref name="onlyFolders"/>; takes the place of <paramref name="folderPrefix"/>. Honoured when one index is searched.</param>
    /// <param name="onlyFolders">Only what is under these folders of the base (relative paths with "/").</param>
    /// <param name="filter">Names alone, types, dates and the order; null = none of it.</param>
    public Task<SearchResult> SearchAsync(IReadOnlyList<SearchTarget> targets, string queryText, int maxHits, CancellationToken ct = default, string folderPrefix = null,
        IReadOnlyList<string> onlyFiles = null, IReadOnlyList<string> onlyFolders = null, SearchFilter filter = null) =>
        Task.Run(() => Search(targets, queryText, maxHits, folderPrefix, onlyFiles, onlyFolders, filter ?? new SearchFilter(), ct), ct);

    /// <summary>Reads ahead what the searches by name or date need, so the first one does not wait for it (ten seconds with 200,000 documents). Quick when it is already in memory.</summary>
    public static void ReadAhead(IReadOnlyList<SearchTarget> targets)
    {
        foreach (var target in targets)
        {
            if (IndexOpen.TryOpen(target.IndexDirectory) is not { } open) continue;
            using (open.Directory) using (open.Reader) IndexFileList.For(target.IndexDirectory, open.Reader);
        }
    }

    private static SearchResult Search(IReadOnlyList<SearchTarget> targets, string queryText, int maxHits, string folderPrefix, IReadOnlyList<string> onlyFiles, IReadOnlyList<string> onlyFolders, SearchFilter filter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(queryText) || targets.Count == 0)
        {
            return new SearchResult(Array.Empty<SearchHit>(), 0, Array.Empty<string>());
        }

        var opened = new List<(SearchTarget Target, DirectoryReader Reader, Lucene.Net.Store.Directory Directory)>();
        try
        {
            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                if (IndexOpen.TryOpen(target.IndexDirectory) is not { } open) continue;
                opened.Add((target, open.Reader, open.Directory));
            }

            if (opened.Count == 0)
            {
                return new SearchResult(Array.Empty<SearchHit>(), 0, Array.Empty<string>());
            }

            // A single MultiReader keeps term statistics global, so scores are comparable across indexes.
            using var multiReader = new MultiReader(opened.Select(o => (IndexReader)o.Reader).ToArray(), false);
            var searcher = new IndexSearcher(multiReader);
            using var analyzer = IndexSchema.CreateAnalyzer();

            ct.ThrowIfCancellationRequested();
            // In the names alone every document is a candidate, and the name is looked at afterwards (Pick)
            var names = filter.NamesOnly ? new NameQuery(queryText) : null;
            if (names is { IsEmpty: true }) return new SearchResult(Array.Empty<SearchHit>(), 0, Array.Empty<string>());
            var query = names != null ? new MatchAllDocsQuery() : Parse(queryText, analyzer);
            var prefix = (folderPrefix ?? "").Replace((char)92, (char)47).Trim((char)47);
            var chosenFiles = onlyFiles ?? Array.Empty<string>();
            var chosenFolders = onlyFolders ?? Array.Empty<string>();
            TopDocs Collect(Query candidate)
            {
                var scopedQuery = candidate;
                if ((chosenFiles.Count > 0 || chosenFolders.Count > 0) && targets.Count == 1)
                {
                    // The selection as a filter on pathkey (the upper-cased relative path): a terms filter has no limit on how many files, unlike a query with a clause each
                    var filter = new BooleanFilter();
                    if (chosenFiles.Count > 0)
                        filter.Add(new FilterClause(new TermsFilter(chosenFiles.Select(f => new Term(IndexSchema.PathKey, IndexSchema.MakeKey(f))).ToList()), Occur.SHOULD));
                    foreach (var folder in chosenFolders)
                        filter.Add(new FilterClause(new PrefixFilter(new Term(IndexSchema.PathKey, IndexSchema.MakeKey(folder.Replace((char)92, (char)47).Trim((char)47)) + "/")), Occur.SHOULD));
                    scopedQuery = new FilteredQuery(candidate, filter);
                }
                else if (prefix.Length > 0 && targets.Count == 1)
                {
                    // pathkey holds the upper-cased relative path, so the folder is a prefix of it (the "/" keeps "A" from matching "AB")
                    scopedQuery = new BooleanQuery
                    {
                        { candidate, Occur.MUST },
                        { new PrefixQuery(new Term(IndexSchema.PathKey, IndexSchema.MakeKey(prefix) + "/")), Occur.MUST },
                    };
                }
                if (filter.Extensions.Count > 0)
                    scopedQuery = new FilteredQuery(scopedQuery, new TermsFilter(filter.Extensions.Select(e => new Term(IndexSchema.Extension, e)).ToList()));
                if (filter.NeedsFileList) return Pick(searcher, scopedQuery, opened.Select(o => (o.Reader, IndexFileList.For(o.Target.IndexDirectory, o.Reader))).ToList(), filter, names, maxHits, ct);
                var collector = TopScoreDocCollector.Create(maxHits, true);
                searcher.Search(scopedQuery, new CancellationCheckingCollector(collector, ct));
                return collector.GetTopDocs();
            }

            var resultQuery = query;
            var topDocs = Collect(query);
            if (topDocs.TotalHits == 0 && names == null && BuildFilenameFragmentFallback(queryText, analyzer) is { } filenameFallback)
            {
                var filenameHits = Collect(filenameFallback);
                if (filenameHits.TotalHits > 0)
                {
                    resultQuery = filenameFallback;
                    topDocs = filenameHits;
                }
            }
            ct.ThrowIfCancellationRequested();

            var terms = ExtractTerms(resultQuery, multiReader);
            var scorer = new QueryScorer(resultQuery, IndexSchema.Content);
            var highlighter = new Highlighter(
                new SimpleHTMLFormatter(SearchHit.HighlightStart.ToString(), SearchHit.HighlightEnd.ToString()), scorer)
            {
                TextFragmenter = new SimpleSpanFragmenter(scorer, 180),

                // The default (50 KB) misses matches deep inside long PDFs, producing hits with empty snippets.
                MaxDocCharsToAnalyze = ExtractionLimits.HighlightChars,
            };

            // Doc ids in a MultiReader are the sub-readers' ids offset by the preceding sub-readers' MaxDoc.
            var bases = new int[opened.Count];
            for (int i = 1; i < opened.Count; i++)
            {
                bases[i] = bases[i - 1] + opened[i - 1].Reader.MaxDoc;
            }

            var hits = new List<SearchHit>(topDocs.ScoreDocs.Length);
            foreach (var scoreDoc in topDocs.ScoreDocs)
            {
                ct.ThrowIfCancellationRequested();
                var owner = Array.FindLastIndex(bases, b => b <= scoreDoc.Doc);
                var target = opened[owner].Target;
                var doc = searcher.Doc(scoreDoc.Doc);
                var relative = doc.Get(IndexSchema.Path) ?? "";
                var content = doc.Get(IndexSchema.Content) ?? "";

                hits.Add(new SearchHit(
                    target.IndexName,
                    relative,
                    Path.GetFullPath(Path.Combine(target.ResolvedBaseRoot, relative.Replace('/', Path.DirectorySeparatorChar))),
                    doc.Get(IndexSchema.Extension) ?? Path.GetExtension(relative),
                    scoreDoc.Score,
                    names != null ? "" : BuildSnippet(highlighter, analyzer, content)) { ModifiedTicks = long.TryParse(doc.Get(IndexSchema.ModifiedTicks), out var ticks) ? ticks : 0 });
            }

            return new SearchResult(hits, topDocs.TotalHits, terms);
        }
        finally
        {
            foreach (var (_, reader, directory) in opened)
            {
                reader.Dispose();
                directory.Dispose();
            }
        }
    }

    private sealed class AllCollector(CancellationToken cancellationToken) : ICollector
    {
        private Scorer _scorer;
        private int _base;
        public readonly List<ScoreDoc> Docs = new();
        public bool AcceptsDocsOutOfOrder => true;
        public void SetScorer(Scorer scorer) => _scorer = scorer;
        public void SetNextReader(AtomicReaderContext context) => _base = context.DocBase;
        public void Collect(int doc)
        {
            if (Docs.Count % 1024 == 0) cancellationToken.ThrowIfCancellationRequested();
            Docs.Add(new ScoreDoc(_base + doc, _scorer.GetScore()));
        }
    }

    /// <summary>The best of everything that matches, by what only the file list knows: the name, the date and the order.</summary>
    private static TopDocs Pick(IndexSearcher searcher, Query query, List<(DirectoryReader Reader, IndexFileList Files)> indexes, SearchFilter filter, NameQuery names, int maxHits, CancellationToken ct)
    {
        var collector = new AllCollector(ct);
        searcher.Search(query, collector);
        var since = filter.ModifiedSince?.Ticks ?? long.MinValue;
        var kept = new List<(ScoreDoc Doc, string Name, long Ticks, int Rank)>();
        foreach (var found in collector.Docs)
        {
            int index = 0, doc = found.Doc;
            while (doc >= indexes[index].Reader.MaxDoc) doc -= indexes[index++].Reader.MaxDoc;
            var files = indexes[index].Files;
            var name = files.Names[doc];
            if (name == null || files.Ticks[doc] < since || names != null && !names.Matches(name)) continue;
            kept.Add((found, name, files.Ticks[doc], names?.Rank(name) ?? 0));
        }
        var ordered = filter.Order switch
        {
            SearchOrder.Newest => kept.OrderByDescending(k => k.Ticks).ThenBy(k => k.Name, StringComparer.CurrentCulture),
            SearchOrder.Name => kept.OrderBy(k => k.Name, StringComparer.CurrentCulture),
            _ => names != null ? kept.OrderBy(k => k.Rank).ThenBy(k => k.Name, StringComparer.CurrentCulture) : kept.OrderByDescending(k => k.Doc.Score),
        };
        return new TopDocs(kept.Count, ordered.ThenBy(k => k.Doc.Doc).Take(maxHits).Select(k => k.Doc).ToArray(), 1);
    }

    /// <summary>
    /// If normal token search has no result, let a plain-text query match fragments of filename tokens too.
    /// This covers common names such as "report.pdf" and CamelCase while leaving query syntax and normal AND search unchanged.
    /// </summary>
    private static Query? BuildFilenameFragmentFallback(string queryText, Lucene.Net.Analysis.Analyzer analyzer)
    {
        if (queryText.Length > 256 || queryText.Any(c => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c))) return null;

        var terms = new List<string>();
        using (var stream = analyzer.GetTokenStream(IndexSchema.Content, new StringReader(queryText)))
        {
            var termAttribute = stream.GetAttribute<ICharTermAttribute>();
            stream.Reset();
            while (stream.IncrementToken()) terms.Add(termAttribute.ToString());
            stream.End();
        }
        if (terms.Count is 0 or > 8 || terms.Any(term => term.Length < 2)) return null;

        var allTerms = new BooleanQuery();
        foreach (var term in terms)
        {
            var alternatives = new BooleanQuery
            {
                { new TermQuery(new Term(IndexSchema.Content, term)), Occur.SHOULD },
                { new TermQuery(new Term(IndexSchema.Name, term)), Occur.SHOULD },
                { new WildcardQuery(new Term(IndexSchema.Name, "*" + term + "*")), Occur.SHOULD },
            };
            allTerms.Add(alternatives, Occur.MUST);
        }
        return allTerms;
    }

    private static Query Parse(string queryText, Lucene.Net.Analysis.Analyzer analyzer)
    {
        // The extension is stored as an untokenized ".pdf", which the query analyzer would turn into "pdf" and never match.
        // Names keep their extension in their last token ("factura.pdf"), so ext:pdf is answered by a name pattern.
        queryText = System.Text.RegularExpressions.Regex.Replace(queryText, @"(?<![\w:])ext:\.?([A-Za-z0-9]+)", m => "name:*." + m.Groups[1].Value.ToLowerInvariant());

        var parser = new MultiFieldQueryParser(IndexSchema.MatchVersion, new[] { IndexSchema.Content, IndexSchema.Name }, analyzer)
        {
            // AND matches desktop-search expectations: adding a word narrows the results instead of widening them.
            DefaultOperator = QueryParserBase.AND_OPERATOR,
            AllowLeadingWildcard = true,
        };

        try
        {
            return parser.Parse(queryText);
        }
        catch (ParseException)
        {
            // Unbalanced quotes or stray operators are common when typing; fall back to a literal search.
            return parser.Parse(QueryParserBase.Escape(queryText));
        }
    }

    private static IReadOnlyList<string> ExtractTerms(Query query, IndexReader reader)
    {
        var terms = new HashSet<Term>();
        try
        {
            // Wildcards and prefixes only expose concrete terms after rewriting against the reader.
            query.Rewrite(reader).ExtractTerms(terms);
        }
        catch (NotSupportedException)
        {
            return Array.Empty<string>();
        }

        return terms
            .Where(t => t.Field == IndexSchema.Content)
            .Select(t => t.Text)
            .Distinct(StringComparer.Ordinal)
            .Take(50)
            .ToList();
    }

    private static string BuildSnippet(Highlighter highlighter, Lucene.Net.Analysis.Analyzer analyzer, string content)
    {
        if (content.Length == 0)
        {
            return "";
        }

        try
        {
            using var stream = analyzer.GetTokenStream(IndexSchema.Content, new StringReader(content));
            var fragment = highlighter.GetBestFragments(stream, content, 3, " … ");
            if (!string.IsNullOrWhiteSpace(fragment))
            {
                return Collapse(fragment);
            }
        }
        catch (InvalidTokenOffsetsException)
        {
            // Falls through to a plain prefix; a missing highlight is better than dropping the hit.
        }

        return Collapse(content.Length > 300 ? content[..300] + "…" : content);
    }

    private static string Collapse(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
