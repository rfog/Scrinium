using System;
using Scrinium.Core.Platform;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Scrinium.Search.Indexing;
using System.Threading;
using System.Threading.Tasks;

namespace Scrinium.Core
{
    internal enum ChangeKind { Added, SizeChanged, DateChanged, Deleted }

    /// <summary>What is saved for one file: its size and its last write time (UTC ticks; 0 = not known, from the first format).</summary>
    internal struct FileState
    {
        public long Size;
        public long Ticks;
        public FileState(long size, long ticks) { Size = size; Ticks = ticks; }
    }

    /// <summary>One difference between a base on disk and the state saved the last time its changes were accepted.</summary>
    internal sealed class FileChange
    {
        public string BaseName { get; set; }
        public string BaseRoot { get; set; }

        /// <summary>Path relative to the base, with the system separator.</summary>
        public string Relative { get; set; }
        public ChangeKind Kind { get; set; }
        public FileState Old { get; set; }
        public FileState New { get; set; }

        public string KindText => Kind == ChangeKind.Added ? "Nuevo" : Kind == ChangeKind.SizeChanged ? "Tamaño cambiado"
            : Kind == ChangeKind.DateChanged ? "Fecha cambiada" : "Borrado";

        static string Date(long ticks) => new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm");

        public string Detail => Kind == ChangeKind.Added ? SizeFormat.Format(New.Size)
            : Kind == ChangeKind.SizeChanged ? SizeFormat.Format(Old.Size) + " → " + SizeFormat.Format(New.Size)
            : Kind == ChangeKind.DateChanged ? "mismo tamaño; " + Date(Old.Ticks) + " → " + Date(New.Ticks)
            : "era " + SizeFormat.Format(Old.Size);

        /// <summary>What the computer that rules has (<see cref="VerifyServer"/>); on that one it is not used.</summary>
        public MasterAnswer Master { get; set; }

        /// <summary><see cref="Detail"/> and, when Windows was asked, how it compares.</summary>
        public string DetailWithMaster => VerifyServer.Describe(Master, Detail);

        public ObservedChange Observed => new ObservedChange(Relative, Kind == ChangeKind.Deleted, New.Size, Kind == ChangeKind.Deleted ? Old.Ticks : New.Ticks);
    }

    internal sealed class VerifyResult
    {
        public List<FileChange> Changes = new List<FileChange>();

        /// <summary>Made from Scrinium, here or on another computer (the value), and already part of the saved state: they are not in <see cref="Changes"/>.</summary>
        public List<KeyValuePair<FileChange, string>> Own = new List<KeyValuePair<FileChange, string>>();

        /// <summary>«12 hechos con Scrinium (2 en MACMINI), ya anotados», or "".</summary>
        public string OwnText(string thisComputer) => Describe(Own.Select(o => o.Value).ToList(), thisComputer);

        internal static string Describe(IReadOnlyCollection<string> computers, string thisComputer)
        {
            if (computers.Count == 0) return "";
            var others = computers.Where(c => !string.Equals(c, thisComputer, StringComparison.OrdinalIgnoreCase)).GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Select(g => g.Count() + " en " + g.Key).ToList();
            return computers.Count + (computers.Count == 1 ? " hecho con Scrinium" : " hechos con Scrinium") + (others.Count > 0 ? " (" + string.Join(", ", others) + ")" : "") + (computers.Count == 1 ? ", ya anotado" : ", ya anotados");
        }

        /// <summary>True when the base had no saved state: this scan became it, so there is nothing to compare yet.</summary>
        public bool BaselineCreated;
        public int Files;
    }

    /// <summary>
    /// Where the saved state of each base lives: one text file per base in the local profile ({data}\verify\Name-hash.txt, one line per
    /// file: "relative path|size|last write ticks"; the first format had no ticks and is still read), never inside the base.
    /// Removing a base must delete its file (<see cref="Delete"/>).
    /// </summary>
    internal static class IntegrityStore
    {
        public static string Folder => Path.Combine(PlatformServices.Paths.DataDir, "verify");

        /// <summary>
        /// Held while a state is read, changed and written: the server of this computer also writes it, for the other computers (<see cref="VerifyMaster"/>).
        /// Between programs, so it is a file and not a lock.
        /// </summary>
        public static IDisposable Lock(string folder = null)
        {
            folder ??= Folder;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, ".bloqueo");
            for (var attempt = 1; ; attempt++)
            {
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) when (attempt < 150) { Thread.Sleep(100); }
            }
        }

        /// <param name="folder">Null = this program's; the server passes the desktop app's.</param>
        public static string FileFor(string baseRoot, string folder = null)
        {
            var leaf = Path.GetFileName(baseRoot.TrimEnd((char)92, (char)47));
            using (var sha = SHA1.Create())
            {
                var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(baseRoot.ToUpperInvariant())), 0, 4).Replace("-", "");
                return Path.Combine(folder ?? Folder, Scrinium.Search.FileNames.Sanitize(leaf.Length > 0 ? leaf : "base", 60) + "-" + hash + ".txt");
            }
        }

        public static bool Exists(string baseRoot) => File.Exists(FileFor(baseRoot));

        // Files whose copies are wanted (versions of an article, say): the duplicate finder leaves them alone. A text file beside the verify
        // state, one relative path per line with "/" separators, so verifying a base never rewrites it.
        static string AllowedFileFor(string baseRoot) => Path.ChangeExtension(FileFor(baseRoot), ".permitidos.txt");

        public static HashSet<string> LoadAllowed(string baseRoot)
        {
            var path = AllowedFileFor(baseRoot);
            var allowed = new HashSet<string>(IndexSchema.PathComparer);
            if (File.Exists(path))
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8)) if (line.Trim().Length > 0) allowed.Add(line.Trim());
            return allowed;
        }

        public static void SaveAllowed(string baseRoot, HashSet<string> allowed)
        {
            Directory.CreateDirectory(Folder);
            var path = AllowedFileFor(baseRoot);
            if (allowed.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
            var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(staging, allowed.OrderBy(p => p, StringComparer.OrdinalIgnoreCase), new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(staging, path);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        /// <summary>The saved state, or null when the base has never been verified.</summary>
        public static Dictionary<string, FileState> Load(string baseRoot) => LoadFile(FileFor(baseRoot));

        internal static Dictionary<string, FileState> LoadFile(string path)
        {
            if (!File.Exists(path)) return null;

            var state = new Dictionary<string, FileState>(IndexSchema.PathComparer);
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                var last = line.LastIndexOf('|');
                if (last <= 0) continue;
                var middle = line.LastIndexOf('|', last - 1);
                if (middle > 0 && long.TryParse(line.Substring(middle + 1, last - middle - 1), out var size) && long.TryParse(line.Substring(last + 1), out var ticks))
                    state[line.Substring(0, middle)] = new FileState(size, ticks); // a duplicate (a damaged file) keeps the last one
                else if (long.TryParse(line.Substring(last + 1), out var oldSize))
                    state[line.Substring(0, last)] = new FileState(oldSize, 0); // first format: size only
            }
            return state;
        }

        public static void Save(string baseRoot, Dictionary<string, FileState> state) => SaveFile(FileFor(baseRoot), state);

        internal static void SaveFile(string path, Dictionary<string, FileState> state)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp"; // temp + rename: a crash never leaves half a state
            try
            {
                File.WriteAllLines(staging, state.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => kv.Key + "|" + kv.Value.Size + "|" + kv.Value.Ticks), new UTF8Encoding(false));
                File.Move(staging, path, true);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        /// <summary>Removes the saved state of a base that is no longer in the list.</summary>
        public static bool Delete(string baseRoot)
        {
            var allowed = AllowedFileFor(baseRoot);
            if (File.Exists(allowed)) File.Delete(allowed);
            var texts = PdfTextAccepted.FileFor(baseRoot);
            if (File.Exists(texts)) File.Delete(texts);
            var path = FileFor(baseRoot);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    /// <summary>Scans a base and compares it with its saved state (like VerificaFicheros of DeskPanel, plus the last write time).</summary>
    internal static class FileVerifier
    {
        // Same rule as DeskPanel, plus "~": the temporary names of atomic writes
        static bool IsIgnored(string name) => name.StartsWith(".") || name.StartsWith("$") || name.StartsWith("~");

        const int FanOutFolders = 64; // independent subtrees wanted before the walkers start in parallel

        /// <summary>
        /// Walks the base. Opening folders is what costs (a base can have more folders than files), so the first levels are read
        /// one by one until there are enough independent subtrees, and then each subtree is walked on its own thread.
        /// </summary>
        public static Dictionary<string, FileState> Scan(string root, IProgress<string> progress, CancellationToken ct)
        {
            var files = new ConcurrentDictionary<string, FileState>(IndexSchema.PathComparer);
            var prefix = root.TrimEnd((char)92, (char)47).Length + 1;
            var counter = 0;

            // 1. Breadth-first over the top levels: their files are taken here, their subfolders become the frontier
            var frontier = new List<string> { root };
            for (var depth = 0; depth < 4 && frontier.Count > 0 && frontier.Count < FanOutFolders; depth++)
            {
                var next = new List<string>();
                foreach (var folder in frontier)
                {
                    ct.ThrowIfCancellationRequested();
                    ReadFolder(folder, prefix, files, next, ct);
                }
                frontier = next;
                progress?.Report("Recorriendo… " + files.Count + " ficheros");
            }

            // 2. Every remaining subtree on its own thread
            var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Math.Min(8, Environment.ProcessorCount)) };
            try
            {
                Parallel.ForEach(frontier, options, top =>
                {
                    var pending = new Stack<string>();
                    pending.Push(top);
                    var children = new List<string>();
                    while (pending.Count > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var current = pending.Pop();
                        children.Clear();
                        ReadFolder(current, prefix, files, children, ct);
                        foreach (var child in children) pending.Push(child);
                        if (Interlocked.Increment(ref counter) % 500 == 0) progress?.Report("Recorriendo… " + files.Count + " ficheros");
                    }
                });
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
            {
                throw new OperationCanceledException(ct);
            }

            return new Dictionary<string, FileState>(files, IndexSchema.PathComparer);
        }

        /// <summary>Lists one folder: its files go to <paramref name="files"/>, its subfolders to <paramref name="subfolders"/>.</summary>
        static void ReadFolder(string folder, int prefix, ConcurrentDictionary<string, FileState> files, List<string> subfolders, CancellationToken ct)
        {
            try
            {
                var directory = new DirectoryInfo(folder);
                foreach (var file in directory.EnumerateFiles())
                    if (!IsIgnored(file.Name)) files[file.FullName.Substring(prefix)] = new FileState(file.Length, file.LastWriteTimeUtc.Ticks);
                foreach (var sub in directory.EnumerateDirectories())
                    if (!IsIgnored(sub.Name)) subfolders.Add(sub.FullName);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                PlatformServices.Log.Warn("Verificación: no se pudo leer la carpeta " + folder + ": " + ex.Message);
            }
        }

        /// <param name="journal">Knows which changes were made from Scrinium: they pass to the saved state instead of being reported. Null = everything is reported.</param>
        public static VerifyResult Verify(string baseName, string baseRoot, IProgress<string> progress, CancellationToken ct, ChangeJournal journal = null)
        {
            var result = new VerifyResult();
            var current = Scan(baseRoot, progress, ct);
            result.Files = current.Count;

            using var held = IntegrityStore.Lock(); // not while walking the base, which can take minutes
            var saved = IntegrityStore.Load(baseRoot);
            if (saved == null)
            {
                IntegrityStore.Save(baseRoot, current);
                result.BaselineCreated = true;
                return result;
            }

            var upgraded = false;
            foreach (var pair in current)
            {
                if (!saved.TryGetValue(pair.Key, out var old))
                    result.Changes.Add(new FileChange { BaseName = baseName, BaseRoot = baseRoot, Relative = pair.Key, Kind = ChangeKind.Added, New = pair.Value });
                else if (old.Size != pair.Value.Size)
                    result.Changes.Add(new FileChange { BaseName = baseName, BaseRoot = baseRoot, Relative = pair.Key, Kind = ChangeKind.SizeChanged, Old = old, New = pair.Value });
                else if (old.Ticks == 0)
                {
                    // Saved by the first format (size only): same size, so nothing changed; learn the date for next time
                    saved[pair.Key] = pair.Value;
                    upgraded = true;
                }
                else if (old.Ticks != pair.Value.Ticks)
                    result.Changes.Add(new FileChange { BaseName = baseName, BaseRoot = baseRoot, Relative = pair.Key, Kind = ChangeKind.DateChanged, Old = old, New = pair.Value });
            }
            foreach (var pair in saved)
                if (!current.ContainsKey(pair.Key))
                    result.Changes.Add(new FileChange { BaseName = baseName, BaseRoot = baseRoot, Relative = pair.Key, Kind = ChangeKind.Deleted, Old = pair.Value });

            if (journal != null && result.Changes.Count > 0)
            {
                var explained = journal.Explain(baseRoot, result.Changes.Select(c => c.Observed).ToList());
                if (explained.Count > 0)
                {
                    result.Own = result.Changes.Where(c => explained.ContainsKey(c.Relative)).Select(c => new KeyValuePair<FileChange, string>(c, explained[c.Relative])).ToList();
                    result.Changes.RemoveAll(c => explained.ContainsKey(c.Relative));
                    Apply(saved, result.Own.Select(o => o.Key));
                    upgraded = true;
                }
            }

            if (upgraded) IntegrityStore.Save(baseRoot, saved);

            result.Changes.Sort((a, b) => string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>Accepts changes of one base: the saved state follows what was seen, so they stop being reported.</summary>
        public static void Accept(string baseRoot, IEnumerable<FileChange> changes)
        {
            using var held = IntegrityStore.Lock();
            var state = IntegrityStore.Load(baseRoot) ?? new Dictionary<string, FileState>(IndexSchema.PathComparer);
            Apply(state, changes);
            IntegrityStore.Save(baseRoot, state);
        }

        static void Apply(Dictionary<string, FileState> state, IEnumerable<FileChange> changes)
        {
            foreach (var change in changes)
            {
                if (change.Kind == ChangeKind.Deleted) state.Remove(change.Relative);
                else state[change.Relative] = change.New;
            }
        }
    }
}
