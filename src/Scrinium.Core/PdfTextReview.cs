using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lucene.Net.Index;
using Scrinium.Feeds;
using Scrinium.Search.Indexing;

namespace Scrinium.Core
{
    internal enum PdfTextKind
    {
        /// <summary>No text, neither in the PDF nor from the OCR of Scrinium.</summary>
        NoText,

        /// <summary>It looks badly recognised.</summary>
        Doubtful,

        /// <summary>Every letter comes several times («llaa»), as some PDFs draw them to look bold: the PDF is fine, it was read badly.</summary>
        Repeated,

        /// <summary>The PDF has no text of its own: it is found because Scrinium keeps its OCR, but no other program can.</summary>
        OnlyInIndex,
    }

    /// <summary>A PDF whose text is missing or looks badly recognised.</summary>
    internal sealed class PdfTextSuspect
    {
        public string IndexName { get; set; } = "";
        public string BaseRoot { get; set; } = "";

        /// <summary>With "/" separators, as the index has it.</summary>
        public string RelativePath { get; set; } = "";
        public long Size { get; set; }
        public long ModifiedTicks { get; set; }
        public long TextLength { get; set; }
        public PdfTextKind Kind { get; set; }
        public TextScore Score { get; set; } = new TextScore();
        public bool Accepted { get; set; }
        public string FullPath => Path.Combine(BaseRoot, RelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    internal sealed class PdfTextReviewResult
    {
        public List<PdfTextSuspect> Suspects { get; } = new List<PdfTextSuspect>();
        public int Pdfs { get; set; }

        /// <summary>PDFs the index knows by name only: nothing can be said of their text yet.</summary>
        public int Pending { get; set; }
    }

    /// <summary>
    /// Finds the PDFs with no text or with a doubtful one from the text the indexes already store, so no file is opened (nor downloaded). What was read is
    /// remembered by path, size, date and length of the text.
    /// </summary>
    internal static class PdfTextReview
    {
        const int CacheVersion = 1;

        /// <summary>Fewer characters than this in the whole document is no text: a stamp or a page number over the scans (the OCR rule uses the same).</summary>
        public const int NoTextLength = 200;

        /// <summary>Share of doubtful pieces from which a document is listed.</summary>
        public const double DoubtfulShare = 0.20;

        /// <summary>
        /// Under this share of common words in every language a text is noise however well its words are formed: some PDFs show their letters but carry others
        /// («Xqd fdvd»), so nothing in them can be found. Invoices and lists are too short to say.
        /// </summary>
        public const double TooFewCommon = 0.05;
        const int EnoughWords = 300;

        static readonly HashSet<string> ContentOnly = new HashSet<string>(StringComparer.Ordinal) { IndexSchema.Content };

        /// <summary>Whether the indexed text of this length is the OCR Scrinium keeps for that version of the file (path, size, date, SHA-256, length); each system has its own store.</summary>
        public delegate bool OwnOcr(string fullPath, long size, long ticks, string hash, long textLength);

        /// <summary>The path is the first field stored and the text the last (<see cref="FolderIndexer"/>): going on would unpack the whole text of every file.</summary>
        sealed class MetaVisitor : StoredFieldVisitor
        {
            public string Path, Size, Ticks, Hash, TextLength;
            public bool IsPdf => Path != null && Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

            public override Status NeedsField(FieldInfo field) => Path != null && !IsPdf || TextLength != null || field.Name == IndexSchema.Content ? Status.STOP
                : field.Name == IndexSchema.Path || field.Name == IndexSchema.Size || field.Name == IndexSchema.ModifiedTicks || field.Name == IndexSchema.Hash || field.Name == IndexSchema.TextLength ? Status.YES : Status.NO;

            public override void StringField(FieldInfo field, string value)
            {
                if (field.Name == IndexSchema.Path) Path = value;
                else if (field.Name == IndexSchema.Size) Size = value;
                else if (field.Name == IndexSchema.ModifiedTicks) Ticks = value;
                else if (field.Name == IndexSchema.Hash) Hash = value;
                else TextLength = value;
            }
        }

        struct Cached { public long Size, Ticks, Length; public TextScore Score; }

        public static PdfTextReviewResult Find(IReadOnlyList<NearDuplicateSource> sources, string cacheFile, OwnOcr ownOcr, Action<int, int> progress, CancellationToken ct)
        {
            var result = new PdfTextReviewResult();
            var cache = LoadCache(cacheFile);
            var changed = false;
            try
            {
                var open = new List<(NearDuplicateSource Source, DirectoryReader Reader, Lucene.Net.Store.Directory Directory)>();
                try
                {
                    foreach (var source in sources)
                    {
                        if (!Directory.Exists(source.IndexDirectory)) continue;
                        var directory = Lucene.Net.Store.FSDirectory.Open(source.IndexDirectory);
                        if (DirectoryReader.IndexExists(directory)) open.Add((source, DirectoryReader.Open(directory), directory));
                        else directory.Dispose();
                    }
                    int total = open.Sum(o => o.Reader.NumDocs), done = 0, read = 0;
                    var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
                    progress?.Invoke(0, total);
                    foreach (var (source, reader, _) in open)
                    {
                        var live = MultiFields.GetLiveDocs(reader);
                        var accepted = PdfTextAccepted.Load(source.BaseRoot);
                        Parallel.For(0, reader.MaxDoc, options, id =>
                        {
                            if (live != null && !live.Get(id)) return;
                            var count = Interlocked.Increment(ref done);
                            if (count % 100 == 0) progress?.Invoke(count, total);

                            var meta = new MetaVisitor();
                            reader.Document(id, meta);
                            if (!meta.IsPdf) return;
                            var path = meta.Path;
                            var length = Number(meta.TextLength, -1);
                            lock (result)
                            {
                                result.Pdfs++;
                                if (length == FolderIndexer.PendingTextLength) { result.Pending++; return; }
                            }
                            var size = Number(meta.Size, 0);
                            var ticks = Number(meta.Ticks, 0);

                            var key = (source.BaseRoot + "|" + path).ToUpperInvariant();
                            TextScore score = null;
                            if (length >= 0 && length < NoTextLength) score = new TextScore();
                            else lock (cache) if (cache.TryGetValue(key, out var cached) && cached.Size == size && cached.Ticks == ticks && cached.Length == length) score = cached.Score;
                            if (score == null)
                            {
                                score = TextScore.Of(reader.Document(id, ContentOnly).Get(IndexSchema.Content) ?? "");
                                lock (cache)
                                {
                                    cache[key] = new Cached { Size = size, Ticks = ticks, Length = length, Score = score };
                                    changed = true;
                                    if (++read % 5000 == 0) { SaveCache(cacheFile, cache); changed = false; } // what was read survives a crash or a closed window
                                }
                            }

                            var kind = Judge(length, score);
                            if (kind != PdfTextKind.NoText && ownOcr != null && ownOcr(new PdfTextSuspect { BaseRoot = source.BaseRoot, RelativePath = path }.FullPath, size, ticks, meta.Hash, length)) kind = PdfTextKind.OnlyInIndex;
                            if (kind == null) return;
                            var suspect = new PdfTextSuspect
                            {
                                IndexName = source.Name, BaseRoot = source.BaseRoot, RelativePath = path, Size = size, ModifiedTicks = ticks, TextLength = length,
                                Kind = kind.Value, Score = score, Accepted = accepted.Contains(path, size, ticks),
                            };
                            lock (result) result.Suspects.Add(suspect);
                        });
                    }
                    progress?.Invoke(total, total);
                }
                finally { foreach (var (_, reader, directory) in open) { reader.Dispose(); directory.Dispose(); } }
            }
            finally { if (changed) SaveCache(cacheFile, cache); }

            // The worst first; those without text, by folder, since they usually come in series
            result.Suspects.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind)
                : a.Kind == PdfTextKind.Doubtful && a.Score.WellFormed != b.Score.WellFormed ? a.Score.WellFormed.CompareTo(b.Score.WellFormed)
                : string.Compare(a.FullPath + "|" + a.IndexName, b.FullPath + "|" + b.IndexName, StringComparison.CurrentCultureIgnoreCase));
            return result;
        }

        /// <summary>What is wrong with a text, or null when it looks right.</summary>
        internal static PdfTextKind? Judge(long length, TextScore score)
        {
            if (length >= 0 && length < NoTextLength || score.Words == 0) return PdfTextKind.NoText;
            if (score.Repeated) return PdfTextKind.Repeated;
            if (score.Doubtful > DoubtfulShare || score.Words >= EnoughWords && score.Common < TooFewCommon && !score.OtherScript) return PdfTextKind.Doubtful;
            return null;
        }

        static long Number(string text, long missing) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : missing;

        static Dictionary<string, Cached> LoadCache(string file)
        {
            var map = new Dictionary<string, Cached>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(file)) return map;
                using (var reader = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
                {
                    if (reader.ReadInt32() != CacheVersion) return map;
                    for (var n = reader.ReadInt32(); n > 0; n--)
                        map[reader.ReadString()] = new Cached
                        {
                            Size = reader.ReadInt64(), Ticks = reader.ReadInt64(), Length = reader.ReadInt64(),
                            Score = new TextScore { Words = reader.ReadInt32(), WellFormed = reader.ReadDouble(), Common = reader.ReadDouble(), Language = reader.ReadString(), Doubtful = reader.ReadDouble(), OtherScript = reader.ReadBoolean(), Repeated = reader.ReadBoolean() },
                        };
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException) { map.Clear(); } // it is rebuilt
            return map;
        }

        static void SaveCache(string file, Dictionary<string, Cached> map)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var writer = new BinaryWriter(File.Create(temp), Encoding.UTF8))
                {
                    writer.Write(CacheVersion);
                    writer.Write(map.Count);
                    foreach (var pair in map)
                    {
                        writer.Write(pair.Key);
                        writer.Write(pair.Value.Size); writer.Write(pair.Value.Ticks); writer.Write(pair.Value.Length);
                        var s = pair.Value.Score;
                        writer.Write(s.Words); writer.Write(s.WellFormed); writer.Write(s.Common); writer.Write(s.Language); writer.Write(s.Doubtful); writer.Write(s.OtherScript); writer.Write(s.Repeated);
                    }
                }
                File.Move(temp, file, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { /* a cache that cannot be written only costs time next time */ }
        }
    }

    /// <summary>The PDFs of a base whose text the user said is fine as it is. One that changes afterwards is looked at again.</summary>
    internal sealed class PdfTextAccepted
    {
        readonly Dictionary<string, FileState> _files;
        readonly string _file;

        PdfTextAccepted(string file, Dictionary<string, FileState> files) { _file = file; _files = files; }

        // Beside the verify state, so removing a base takes it along
        internal static string FileFor(string baseRoot) => Path.ChangeExtension(IntegrityStore.FileFor(baseRoot), ".textos.txt");

        public static PdfTextAccepted Load(string baseRoot)
        {
            var file = FileFor(baseRoot);
            return new PdfTextAccepted(file, IntegrityStore.LoadFile(file) ?? new Dictionary<string, FileState>(IndexSchema.PathComparer));
        }

        public bool Contains(string relative, long size, long ticks) => _files.TryGetValue(relative, out var state) && state.Size == size && state.Ticks == ticks;

        public void Set(PdfTextSuspect file, bool accepted)
        {
            if (accepted) _files[file.RelativePath] = new FileState(file.Size, file.ModifiedTicks);
            else _files.Remove(file.RelativePath);
        }

        public void Save() => IntegrityStore.SaveFile(_file, _files);
    }
}
