using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Scrinium.Core.Platform;
using Scrinium.Search.Indexing;

namespace Scrinium.Core
{
    /// <summary>What «Verificar ficheros» asks about one difference: Size and Ticks are those of the file now; <see cref="Deleted"/> = it is gone, and Ticks is the date it had.</summary>
    internal readonly record struct ObservedChange(string Relative, bool Deleted, long Size, long Ticks);

    /// <summary>
    /// The changes made from Scrinium in the bases, so that «Verificar ficheros» only reports what others did. Each program of each computer writes only its own
    /// files (a shared file written by several makes conflicts in the sync client) and reads everybody's: they travel in the shared folder, with the paths in
    /// portable form. What is written is what the file was left like (size and date) and not just its name: if something else changes it later, it no longer fits
    /// and is reported.
    /// </summary>
    internal sealed class ChangeJournal
    {
        public const string SharedFolderName = "cambios";
        const string PrivatePrefix = "local~"; // paths the other computers cannot place, or must not see: never copied to the shared folder
        const string UsedFile = "usados.txt";
        const int KeepMonths = 6;

        static readonly long Tolerance = TimeSpan.FromSeconds(2).Ticks; // sync clients and some disks round the date
        static readonly long DeletionReuse = TimeSpan.FromDays(1).Ticks;

        readonly string _folder;
        readonly string _who;
        readonly Func<string> _sharedFolder;
        readonly Func<IDictionary<string, string>> _roots;
        readonly Func<IEnumerable<string>> _bases;
        readonly Func<string, bool> _isLocalBase;
        readonly object _gate = new object();

        /// <param name="bases">The folders of this computer that can be verified, the bases and the Inbox: nothing outside them is written down.</param>
        /// <param name="isLocalBase">The bases of this computer only, whose names never go to the shared folder.</param>
        /// <param name="computer">Only for tests; this computer's name by default.</param>
        public ChangeJournal(string dataDir, Func<string> sharedFolder, Func<IDictionary<string, string>> roots, Func<IEnumerable<string>> bases, Func<string, bool> isLocalBase, string computer = null)
        {
            _folder = Path.Combine(dataDir, "verify", "cambios");
            _sharedFolder = sharedFolder;
            _roots = roots;
            _bases = bases;
            _isLocalBase = isLocalBase;
            // The app and the server of one computer have different data folders, and each is a writer
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToUpperInvariant()))).Substring(0, 6);
            Computer = Scrinium.Search.FileNames.Sanitize(computer ?? Environment.MachineName, 40).Replace('~', '-');
            _who = Computer + "~" + id;
        }

        public string Computer { get; }

        string Shared => _sharedFolder() is { Length: > 0 } folder && Directory.Exists(folder) ? Path.Combine(folder, SharedFolderName) : null;

        /// <summary>Never throws: not writing a change down must not spoil the operation that made it.</summary>
        /// <param name="items">From and to; the same path twice = the file was made, changed or, if it is not there any more, deleted.</param>
        /// <param name="moved">True when what was at «from» went to «to»; false for a copy.</param>
        public void Note(IEnumerable<KeyValuePair<string, string>> items, bool moved)
        {
            try
            {
                var now = DateTime.UtcNow.Ticks;
                var bases = _bases().Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => (Root: b, Local: _isLocalBase(b))).ToList();
                var roots = _roots();
                var open = new List<string>();
                var hidden = new List<string>();

                void Write(string path, bool deleted, long size, long ticks)
                {
                    var homes = bases.Where(b => FileOps.IsSameOrInside(path, b.Root)).ToList();
                    if (homes.Count == 0) return;
                    var key = KeyOf(path, roots);
                    if (key.IndexOfAny(new[] { '\n', '\r' }) >= 0) return;
                    // The bar at the end tells a whole line from one the sync client brought halfway
                    var line = now.ToString(CultureInfo.InvariantCulture) + (deleted ? "|D|" : "|W|") + size.ToString(CultureInfo.InvariantCulture) + "|" + ticks.ToString(CultureInfo.InvariantCulture) + "|" + key + "|";
                    (key[0] != '{' || homes.All(b => b.Local) ? hidden : open).Add(line);
                }
                void WriteFile(FileInfo file) { if (file.Exists) Write(file.FullName, false, file.Length, file.LastWriteTimeUtc.Ticks); }

                foreach (var item in items)
                {
                    var same = string.Equals(item.Key, item.Value, StringComparison.Ordinal);
                    if (moved && !same && !string.IsNullOrEmpty(item.Key) && !File.Exists(item.Key) && !Directory.Exists(item.Key)) Write(item.Key, true, 0, 0);
                    if (File.Exists(item.Value)) WriteFile(new FileInfo(item.Value));
                    else if (!Directory.Exists(item.Value)) Write(item.Value, true, 0, 0);
                    // A folder named alone says «something in here»: not enough to answer for all that it holds
                    else if (!same)
                        foreach (var file in new DirectoryInfo(item.Value).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                            WriteFile(file);
                }
                if (open.Count + hidden.Count == 0) return;

                lock (_gate)
                {
                    Append(MonthFile(""), open);
                    Append(MonthFile(PrivatePrefix), hidden);
                }
                Publish();
            }
            catch (Exception ex) { PlatformServices.Log.Warn("No se pudieron anotar los cambios hechos con Scrinium", ex); }
        }

        string MonthFile(string prefix) => Path.Combine(_folder, prefix + _who + "~" + DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".txt");

        static void Append(string path, List<string> lines)
        {
            if (lines.Count == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            for (var attempt = 1; ; attempt++)
            {
                // Several runs of the Linux command can write at once
                try { File.AppendAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false)); return; }
                catch (IOException) when (attempt < 10) { Thread.Sleep(50 * attempt); }
            }
        }

        /// <summary>Brings the shared folder up to date with what this program wrote, also while that folder was out of reach; and forgets what is old.</summary>
        public void Publish()
        {
            try
            {
                lock (_gate)
                {
                    if (!Directory.Exists(_folder)) return;
                    var oldest = DateTime.UtcNow.AddMonths(-KeepMonths).ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    bool IsOld(string file) => string.CompareOrdinal(Path.GetFileNameWithoutExtension(file).Split('~').Last(), oldest) < 0;
                    foreach (var file in Directory.GetFiles(_folder, "*~????-??.txt")) if (IsOld(file)) File.Delete(file);

                    var shared = Shared;
                    if (shared == null) return;
                    Directory.CreateDirectory(shared);
                    foreach (var file in Directory.GetFiles(shared, _who + "~????-??.txt")) if (IsOld(file)) File.Delete(file);
                    foreach (var file in Directory.GetFiles(_folder, _who + "~????-??.txt"))
                    {
                        var target = Path.Combine(shared, Path.GetFileName(file));
                        if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length) continue;
                        var staging = Path.Combine(shared, "~" + Guid.NewGuid().ToString("N") + ".tmp");
                        try { File.Copy(file, staging); Scrinium.Feeds.SyncedFile.WhenFree(() => { File.Move(staging, target, true); return true; }); }
                        finally { if (File.Exists(staging)) File.Delete(staging); }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("Los cambios hechos con Scrinium no se pudieron dejar en la carpeta compartida; se intentará otra vez", ex); }
        }

        // macOS gives some names with the accents apart
        static string KeyOf(string path, IDictionary<string, string> roots) => PathAlias.MakePortableForOthers(path, roots).Replace('\\', '/').TrimEnd('/').Normalize(NormalizationForm.FormC);

        sealed class Entry { public string Who; public long When, Size, Ticks; public string Id; }

        /// <summary>Which of these differences were made from Scrinium, and on which computer.</summary>
        public Dictionary<string, string> Explain(string baseRoot, IReadOnlyCollection<ObservedChange> changes)
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            if (changes.Count == 0) return found;
            Publish();

            var root = KeyOf(baseRoot, _roots());
            var writes = new Dictionary<string, List<Entry>>(IndexSchema.PathComparer);
            var deletions = new Dictionary<string, List<Entry>>(IndexSchema.PathComparer);
            foreach (var file in Files())
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith(PrivatePrefix, StringComparison.Ordinal)) name = name.Substring(PrivatePrefix.Length);
                var who = name.Split('~')[0];
                try
                {
                    using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
                    while (reader.ReadLine() is { } line)
                    {
                        var parts = line.Split('|', 5);
                        if (parts.Length < 5 || !parts[4].EndsWith("|", StringComparison.Ordinal) || !long.TryParse(parts[0], out var when) || !long.TryParse(parts[2], out var size) || !long.TryParse(parts[3], out var ticks)) continue;
                        var key = parts[4].Substring(0, parts[4].Length - 1);
                        var deleted = parts[1] == "D";
                        // A deletion above the base counts too: the folder that held it all went away
                        if (!Inside(key, root) && !(deleted && Inside(root, key))) continue;
                        var table = deleted ? deletions : writes;
                        if (!table.TryGetValue(key, out var list)) table[key] = list = new List<Entry>();
                        list.Add(new Entry { Who = who, When = when, Size = size, Ticks = ticks, Id = name.Split('~')[0] + "/" + when + "/" + key + "/" + root });
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo leer " + file, ex); }
            }
            if (writes.Count + deletions.Count == 0) return found;

            var used = LoadUsed();
            var now = DateTime.UtcNow.Ticks;
            var newlyUsed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var change in changes)
            {
                var key = root + "/" + change.Relative.Replace('\\', '/').Normalize(NormalizationForm.FormC);
                writes.TryGetValue(key, out var written);
                if (!change.Deleted)
                {
                    var match = written?.LastOrDefault(w => w.Size == change.Size && Math.Abs(w.Ticks - change.Ticks) <= Tolerance);
                    if (match != null) found[change.Relative] = match.Who;
                    continue;
                }

                // The file or any folder above it. Not a deletion older than the file itself, nor one that already explained another: that name was used again
                var lastWrite = written == null ? 0 : written.Max(w => w.When);
                for (var at = key; at.Length > 0; at = at.LastIndexOf('/') is var cut && cut > 0 ? at.Substring(0, cut) : "")
                {
                    if (!deletions.TryGetValue(at, out var gone)) continue;
                    var match = gone.LastOrDefault(d => d.When >= lastWrite && d.When + Tolerance >= change.Ticks && (!used.TryGetValue(d.Id, out var first) || now - first < DeletionReuse));
                    if (match == null) continue;
                    found[change.Relative] = match.Who;
                    if (!used.ContainsKey(match.Id)) newlyUsed.Add(match.Id);
                    break;
                }
            }
            if (newlyUsed.Count > 0)
                lock (_gate) Append(Path.Combine(_folder, UsedFile), newlyUsed.Select(id => now.ToString(CultureInfo.InvariantCulture) + "|" + id).ToList());
            return found;
        }

        static bool Inside(string key, string folder) => key.Length == folder.Length ? string.Equals(key, folder, IndexSchema.PathComparison)
            : key.Length > folder.Length && key[folder.Length] == '/' && key.StartsWith(folder, IndexSchema.PathComparison);

        IEnumerable<string> Files()
        {
            var own = Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*~????-??.txt") : Array.Empty<string>();
            var shared = Shared;
            // The conflict copies of a sync client carry something after the month, so they are left out
            var others = shared != null && Directory.Exists(shared) ? Directory.GetFiles(shared, "*~????-??.txt").Where(f => !Path.GetFileName(f).StartsWith(_who + "~", StringComparison.Ordinal)) : Enumerable.Empty<string>();
            return own.Concat(others).OrderBy(f => Path.GetFileName(f).Split('~').Last(), StringComparer.Ordinal).ToList();
        }

        Dictionary<string, long> LoadUsed()
        {
            var used = new Dictionary<string, long>(StringComparer.Ordinal);
            var path = Path.Combine(_folder, UsedFile);
            if (!File.Exists(path)) return used;
            var oldest = DateTime.UtcNow.AddMonths(-KeepMonths - 1).Ticks;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                var cut = line.IndexOf('|');
                if (cut > 0 && long.TryParse(line.Substring(0, cut), out var first) && first >= oldest) used.TryAdd(line.Substring(cut + 1), first);
            }
            return used;
        }
    }
}

namespace Scrinium.Core
{
    /// <summary>The journal of this program, for the code that changes files without passing through <see cref="Indexing.IndexCatalog.UpdateAfterTransferAsync"/>.</summary>
    internal static class OwnChanges
    {
        public static ChangeJournal Journal { get; set; }

        /// <summary>Made, changed or, if it is not there any more, deleted.</summary>
        public static void Changed(string path) => Journal?.Note(new[] { new System.Collections.Generic.KeyValuePair<string, string>(path, path) }, false);

        public static void Moved(string from, string to) => Journal?.Note(new[] { new System.Collections.Generic.KeyValuePair<string, string>(from, to) }, true);
    }
}
