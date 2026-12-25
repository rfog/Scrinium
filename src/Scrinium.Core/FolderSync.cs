using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scrinium.Core;

/// <summary>Two folders kept with the same files («Carpetas emparejadas»). Per computer: both paths are this computer's.</summary>
public sealed class FolderPair
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";

    /// <summary>Only what changes in <see cref="Left"/> goes to <see cref="Right"/>; what is changed or added in Right stays there and never comes back.</summary>
    public bool OneWay { get; set; }

    public bool Enabled { get; set; } = true;

    [JsonIgnore]
    public string Title => !string.IsNullOrWhiteSpace(Name) ? Name : Path.GetFileName(Left.TrimEnd('/', '\\')) + (OneWay ? " → " : " ↔ ") + Path.GetFileName(Right.TrimEnd('/', '\\'));

    public FolderPair Clone() => (FolderPair)MemberwiseClone();
}

public sealed class FolderSyncOptions
{
    /// <summary>Sends a file or an empty folder to the trash; throws if it cannot. Without it nothing is deleted (the deletion is reported as a problem).</summary>
    public Func<string, Task> Trash { get; set; }

    /// <summary>Files of the scan that are placeholders of a cloud client (only in the cloud): never read, never copied, never deleted on the other side.</summary>
    public Func<IReadOnlyList<FileInfo>, IReadOnlySet<string>> OnlineOnly { get; set; }

    /// <summary>Deletions allowed in one pass unless chosen otherwise on each computer (<c>FolderSyncMaxDeletes</c> of machine.json).</summary>
    public const int DefaultMaxDeletes = 25;

    /// <summary>The highest value the setting accepts.</summary>
    public const int MaxDeletesLimit = 100000;

    /// <summary>A value read from a setting, within 0 (every deletion is asked) and <see cref="MaxDeletesLimit"/>.</summary>
    public static int ClampMaxDeletes(int value) => Math.Min(Math.Max(value, 0), MaxDeletesLimit);

    /// <summary>More deletions than this in one pass stop it (an unmounted disk or a mistaken mass deletion should not spread).</summary>
    public int MaxDeletes { get; set; } = DefaultMaxDeletes;

    /// <summary>A file changed less than this ago may still be being written: it waits for the next pass.</summary>
    public TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The user saw the number of deletions and accepted them.</summary>
    public bool AllowManyDeletes { get; set; }

    /// <summary>Works out what would be done without touching anything.</summary>
    public bool DryRun { get; set; }

    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
}

public sealed class FolderSyncResult
{
    public FolderSyncResult(FolderPair pair) => Pair = pair;

    public FolderPair Pair { get; }

    /// <summary>When the pass started (local time).</summary>
    public DateTime When { get; } = DateTime.Now;
    public bool FirstSync { get; set; }

    /// <summary>Nothing was changed: <see cref="AbortReason"/> says why.</summary>
    public bool Aborted { get; set; }
    public string AbortReason { get; set; }

    /// <summary>Stopped only because of the number of deletions: running it again with <see cref="FolderSyncOptions.AllowManyDeletes"/> goes ahead.</summary>
    public bool NeedsDeleteConfirmation { get; set; }

    /// <summary>Another pass of this pair was running (this process or another).</summary>
    public bool Busy { get; set; }

    /// <summary>Something was left for later (being written, appeared during the pass): another pass soon will take it.</summary>
    public bool Retry { get; set; }

    public int ToLeft { get; set; }
    public int ToRight { get; set; }
    public int Deleted { get; set; }
    public int Conflicts { get; set; }
    public int FoldersCreated { get; set; }

    /// <summary>Planned deletions (also when the pass stopped because of them).</summary>
    public int PlannedDeletes { get; set; }

    /// <summary>One line per change, for the log: «A → B: sub/x.pdf».</summary>
    public List<string> Changes { get; } = new();
    public List<string> Problems { get; } = new();

    /// <summary>Full paths written, created or removed on either side (to refresh the indexes).</summary>
    public List<string> Touched { get; } = new();

    public bool Changed => ToLeft + ToRight + Deleted + Conflicts + FoldersCreated > 0;

    public string Summary
    {
        get
        {
            if (Busy) return "ya se estaba sincronizando";
            if (Aborted) return AbortReason;
            var parts = new List<string>();
            if (ToRight > 0) parts.Add(ToRight + (Pair.OneWay ? " copiados" : " hacia B"));
            if (ToLeft > 0) parts.Add(ToLeft + " hacia A");
            if (Deleted > 0) parts.Add(Deleted + " a la Papelera");
            if (Conflicts > 0) parts.Add(Conflicts + (Conflicts == 1 ? " conflicto" : " conflictos"));
            if (FoldersCreated > 0) parts.Add(FoldersCreated + (FoldersCreated == 1 ? " carpeta creada" : " carpetas creadas"));
            var text = parts.Count == 0 ? "sin cambios" : string.Join(", ", parts);
            if (Problems.Count > 0) text += " · " + Problems.Count + (Problems.Count == 1 ? " problema" : " problemas");
            return text;
        }
    }
}

/// <summary>
/// Two-way (or one-way) synchronization of two local folders, for few files and few changes: both sides are walked entirely on each pass and compared with
/// how they were left by the previous one (<c>{datos}/folder-sync/{id}.json</c>), which tells «created here» from «deleted there». Never deletes for good
/// (trash), never overwrites a version changed on both sides (the older is kept as «nombre (conflicto fecha).ext»), and stops before spreading a mass deletion.
/// </summary>
public static class FolderSync
{
    public const string StateFolderName = "folder-sync";
    const string TempPrefix = ".scrinium-sync-";
    static readonly long Tolerance = TimeSpan.FromSeconds(2).Ticks; // FAT, exFAT and some SMB servers keep times in 2 s steps
    const long CompareLimit = 512L * 1024 * 1024;

    static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", "Icon\r" };
    static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp", ".part", ".partial", ".crdownload", ".download", ".swp", ".lock" };
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>What is wrong with a pair, or null. <paramref name="others"/> are the other pairs of this computer.</summary>
    public static string Problem(FolderPair pair, IEnumerable<FolderPair> others, string dataDir = null)
    {
        if (string.IsNullOrWhiteSpace(pair.Left) || string.IsNullOrWhiteSpace(pair.Right)) return "Elige las dos carpetas.";
        if (!Path.IsPathRooted(pair.Left) || !Path.IsPathRooted(pair.Right)) return "Las dos carpetas deben ser rutas completas.";
        var left = Normalize(pair.Left);
        var right = Normalize(pair.Right);
        if (!Directory.Exists(left)) return "No existe la carpeta A: " + left;
        if (!Directory.Exists(right)) return "No existe la carpeta B: " + right;
        if (Overlap(left, right)) return "Las dos carpetas no pueden ser la misma ni estar una dentro de la otra.";
        if (!string.IsNullOrWhiteSpace(dataDir) && (Overlap(left, dataDir) || Overlap(right, dataDir))) return "Una carpeta no puede contener ni estar dentro de la carpeta de datos de Scrinium.";
        foreach (var other in others ?? Enumerable.Empty<FolderPair>())
        {
            if (other == null || other.Id == pair.Id) continue;
            foreach (var mine in new[] { left, right })
                foreach (var theirs in new[] { other.Left, other.Right }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize))
                    if (Overlap(mine, theirs))
                        return "«" + mine + "» ya forma parte de la pareja «" + other.Title + "» (o está dentro o contiene una de sus carpetas): una carpeta solo puede estar en una pareja.";
        }
        return null;
    }

    static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    static bool Overlap(string a, string b) => PathSemantics.IsWithinRoot(a, b) || PathSemantics.IsWithinRoot(b, a);

    public static string StateFile(string dataDir, FolderPair pair) => Path.Combine(dataDir, StateFolderName, pair.Id + ".json");

    /// <summary>Forgets what a pair was synced like (when it is removed): the next pass of a pair with the same id would be a first one.</summary>
    public static void ForgetState(string dataDir, FolderPair pair)
    {
        try { File.Delete(StateFile(dataDir, pair)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static DateTime? LastSync(string dataDir, FolderPair pair)
    {
        var state = LoadState(dataDir, pair);
        return state?.SavedUtc;
    }

    // ------------------------------------------------------------------ model

    sealed class Entry
    {
        public long Size { get; set; }
        public long Left { get; set; }
        public long Right { get; set; }
    }

    sealed class State
    {
        public string Left { get; set; } = "";
        public string Right { get; set; } = "";
        public bool OneWay { get; set; }
        public DateTime SavedUtc { get; set; }
        public Dictionary<string, Entry> Files { get; set; } = new();
        public List<string> Folders { get; set; } = new();
    }

    sealed record Item(string Full, long Size, long Ticks);

    sealed class Side
    {
        public string Root;
        public Dictionary<string, Item> Files;
        public HashSet<string> Folders;
        public HashSet<string> Skipped;
    }

    static State LoadState(string dataDir, FolderPair pair)
    {
        var file = StateFile(dataDir, pair);
        try { return File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file)) : null; }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }

    static void SaveState(string dataDir, FolderPair pair, State state)
    {
        var file = StateFile(dataDir, pair);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
        File.Move(tmp, file, overwrite: true);
    }

    // ------------------------------------------------------------------ pass

    public static async Task<FolderSyncResult> RunAsync(FolderPair pair, string dataDir, FolderSyncOptions options, CancellationToken ct = default)
    {
        options ??= new FolderSyncOptions();
        var result = new FolderSyncResult(pair);
        var left = Normalize(pair.Left);
        var right = Normalize(pair.Right);
        // An unmounted disk or a share that is not there must never look like «everything was deleted»
        if (!Directory.Exists(left)) return Abort(result, "La carpeta A no está disponible: " + left);
        if (!Directory.Exists(right)) return Abort(result, "La carpeta B no está disponible: " + right);
        if (Overlap(left, right)) return Abort(result, "Las dos carpetas no pueden ser la misma ni estar una dentro de la otra.");

        Directory.CreateDirectory(Path.Combine(dataDir, StateFolderName));
        FileStream lockFile;
        try { lockFile = new FileStream(Path.Combine(dataDir, StateFolderName, pair.Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { result.Busy = true; return result; }
        using (lockFile)
        {
            var state = LoadState(dataDir, pair);
            // Another pair of folders under the same id (the user changed a path): what was recorded says nothing about these
            if (state != null && (!PathSemantics.PathsEqual(state.Left, left) || !PathSemantics.PathsEqual(state.Right, right))) state = null;
            result.FirstSync = state == null;
            var ignoreCase = PathSemantics.ComparisonForPath(left) == StringComparison.OrdinalIgnoreCase
                || PathSemantics.ComparisonForPath(right) == StringComparison.OrdinalIgnoreCase;
            var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var recorded = new Dictionary<string, Entry>(state?.Files ?? new Dictionary<string, Entry>(), comparer);
            var recordedFolders = new HashSet<string>(state?.Folders ?? new List<string>(), comparer);

            var now = options.UtcNow();
            var a = await Task.Run(() => Scan(left, comparer, options, now, result, ct), ct);
            var b = await Task.Run(() => Scan(right, comparer, options, now, result, ct), ct);
            ct.ThrowIfCancellationRequested();

            var plan = Plan(pair, a, b, recorded, comparer);
            result.PlannedDeletes = plan.Count(p => p.Kind == Kind.Delete);
            if (result.PlannedDeletes > 0 && recorded.Count >= 3 && !options.AllowManyDeletes)
            {
                // A side that looks emptied is more likely an unmounted disk or a mistake than a wish
                if (a.Files.Count == 0 && a.Skipped.Count == 0) return Abort(result, "La carpeta A está vacía y antes tenía " + recorded.Count + " ficheros: no se borra nada en B. Si es lo que querías, sincroniza a mano y acepta.", deletes: true);
                if (b.Files.Count == 0 && b.Skipped.Count == 0) return Abort(result, "La carpeta B está vacía y antes tenía " + recorded.Count + " ficheros: no se borra nada en A. Si es lo que querías, sincroniza a mano y acepta.", deletes: true);
            }
            var deleteLimit = Math.Max(options.MaxDeletes, 0);
            if (!options.AllowManyDeletes && result.PlannedDeletes > 0
                && (result.PlannedDeletes > deleteLimit || (recorded.Count >= 10 && result.PlannedDeletes * 2 > recorded.Count)))
                return Abort(result, "Habría que enviar " + result.PlannedDeletes + " ficheros a la Papelera de " + recorded.Count
                    + (result.PlannedDeletes > deleteLimit ? " (el límite es " + deleteLimit + ")" : " (más de la mitad)")
                    + ": no se ha hecho nada. Sincroniza a mano para revisarlo y aceptarlo.", deletes: true);

            if (options.DryRun)
            {
                foreach (var step in plan) result.Changes.Add(Describe(step, pair));
                return result;
            }

            var next = new Dictionary<string, Entry>(recorded, comparer);
            foreach (var step in plan)
            {
                ct.ThrowIfCancellationRequested();
                try { await ApplyAsync(step, pair, a, b, next, options, result, now); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
                {
                    result.Problems.Add(step.Rel + ": " + ex.Message);
                }
            }

            var folders = await SyncFoldersAsync(pair, a, b, recordedFolders, comparer, options, result);

            var saved = new State
            {
                Left = left,
                Right = right,
                OneWay = pair.OneWay,
                SavedUtc = DateTime.UtcNow,
                Files = next.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value),
                Folders = folders.OrderBy(f => f, StringComparer.Ordinal).ToList(),
            };
            SaveState(dataDir, pair, saved);
            return result;
        }
    }

    static FolderSyncResult Abort(FolderSyncResult result, string reason, bool deletes = false)
    {
        result.Aborted = true;
        result.AbortReason = reason;
        result.NeedsDeleteConfirmation = deletes;
        return result;
    }

    // ------------------------------------------------------------------ scan

    static bool SkipName(string name, bool folder)
    {
        if (name.Length == 0 || name[0] == '.' || name[0] == '~' || name[0] == '$') return true;
        if (SkippedNames.Contains(name)) return true;
        if (folder) return MacJunkFinder.SkippedFolders.Contains(name) || name.StartsWith("@", StringComparison.Ordinal) || name.StartsWith("#", StringComparison.Ordinal);
        return IsHalfMade(name);
    }

    /// <summary>A file still being downloaded or written, by its name.</summary>
    internal static bool IsHalfMade(string name) => TempExtensions.Contains(Path.GetExtension(name)) || HalfMade.IsMatch(name);

    /// <summary>«X.pdf.{32 hex digits}.tmp.rebuilt.pdf»: work in progress of other versions of Scrinium, whose real extension hides the .tmp.</summary>
    static readonly System.Text.RegularExpressions.Regex HalfMade = new(@"\.[0-9a-f]{32}\.tmp(\.|$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static Side Scan(string root, StringComparer comparer, FolderSyncOptions options, DateTime now, FolderSyncResult result, CancellationToken ct)
    {
        var side = new Side { Root = root, Files = new(comparer), Folders = new(comparer), Skipped = new(comparer) };
        var infos = new List<(string Rel, FileInfo Info)>();
        var clash = new HashSet<string>(comparer);
        var pending = new Stack<(DirectoryInfo Dir, string Rel)>();
        pending.Push((new DirectoryInfo(root), ""));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, rel) = pending.Pop();
            FileSystemInfo[] children;
            try { children = dir.GetFileSystemInfos(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // What could not be read is unknown, not deleted: nothing under it may be deleted on the other side
                result.Problems.Add("No se pudo leer " + dir.FullName + ": " + ex.Message);
                side.Skipped.Add(rel.Length == 0 ? "/" : rel);
                continue;
            }
            foreach (var child in children)
            {
                var childRel = rel.Length == 0 ? child.Name : rel + "/" + child.Name;
                var isFolder = child is DirectoryInfo;
                if (SkipName(child.Name, isFolder)) continue;
                FileAttributes attributes;
                try { attributes = child.Attributes; } catch (IOException) { continue; }
                if ((attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 && OperatingSystem.IsWindows()) continue;
                if ((attributes & FileAttributes.ReparsePoint) != 0 || child.LinkTarget != null)
                {
                    // Links are not followed nor copied: the same file would end up twice, or a folder inside itself; a cloud placeholder on Windows is
                    // also a reparse point, and is kept as «unknown»
                    if (!isFolder && (attributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0) side.Skipped.Add(childRel);
                    continue;
                }
                if (isFolder)
                {
                    if (MacJunkFinder.PackageExtensions.Contains(Path.GetExtension(child.Name)))
                    {
                        // One document on a Mac (an app, a DEVONthink or Photos library): copying its insides file by file can break it
                        side.Skipped.Add(childRel);
                        continue;
                    }
                    if (!side.Folders.Add(childRel)) { clash.Add(childRel); continue; }
                    pending.Push(((DirectoryInfo)child, childRel));
                    continue;
                }
                var file = (FileInfo)child;
                if ((attributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0) { side.Skipped.Add(childRel); continue; }
                if (side.Files.ContainsKey(childRel) || clash.Contains(childRel)) { clash.Add(childRel); continue; }
                var ticks = file.LastWriteTimeUtc.Ticks;
                side.Files[childRel] = new Item(file.FullName, file.Length, ticks);
                infos.Add((childRel, file));
            }
        }
        foreach (var rel in clash)
        {
            // Two names that only differ in case: on a disk that ignores case only one of them can exist
            side.Files.Remove(rel);
            side.Skipped.Add(rel);
            result.Problems.Add(rel + ": hay dos nombres que solo se distinguen por mayúsculas en " + root + "; no se sincroniza.");
        }
        if (options.OnlineOnly != null && infos.Count > 0)
        {
            IReadOnlySet<string> online;
            try { online = options.OnlineOnly(infos.Select(i => i.Info).ToList()); }
            catch (Exception ex) { result.Problems.Add("No se pudo saber qué ficheros de " + root + " están solo en la nube: " + ex.Message); online = null; }
            if (online != null)
                foreach (var (rel, info) in infos)
                    if (online.Contains(info.FullName)) { side.Files.Remove(rel); side.Skipped.Add(rel); }
        }
        foreach (var (rel, item) in side.Files.ToList())
        {
            if (now.Ticks - item.Ticks < options.Settle.Ticks && item.Ticks <= now.Ticks + Tolerance)
            {
                side.Files.Remove(rel);
                side.Skipped.Add(rel);
                result.Retry = true;
            }
        }
        return side;
    }

    /// <summary>Whether <paramref name="rel"/> is, or is under, something of the side that could not be looked at.</summary>
    static bool IsSkipped(Side side, string rel)
    {
        if (side.Skipped.Count == 0) return false;
        if (side.Skipped.Contains("/") || side.Skipped.Contains(rel)) return true;
        var at = rel.LastIndexOf('/');
        while (at > 0)
        {
            rel = rel[..at];
            if (side.Skipped.Contains(rel)) return true;
            at = rel.LastIndexOf('/');
        }
        return false;
    }

    // ------------------------------------------------------------------ decide

    enum Kind { CopyToRight, CopyToLeft, Delete, Conflict, Record, Forget }

    sealed record Step(Kind Kind, string Rel, bool OnLeft = false, bool LeftWins = false);

    static bool Same(Item item, long size, long ticks) => item.Size == size && Math.Abs(item.Ticks - ticks) <= Tolerance;

    static List<Step> Plan(FolderPair pair, Side a, Side b, Dictionary<string, Entry> recorded, StringComparer comparer)
    {
        var plan = new List<Step>();
        var names = new HashSet<string>(a.Files.Keys, comparer);
        names.UnionWith(b.Files.Keys);
        names.UnionWith(recorded.Keys);
        foreach (var rel in names.OrderBy(n => n, StringComparer.Ordinal))
        {
            if (IsSkipped(a, rel) || IsSkipped(b, rel)) continue; // unknown on one side: what was recorded stays as it was
            a.Files.TryGetValue(rel, out var l);
            b.Files.TryGetValue(rel, out var r);
            recorded.TryGetValue(rel, out var s);
            if (s == null)
            {
                if (l != null && r != null)
                {
                    if (Same(l, r.Size, r.Ticks) || SameContent(l, r)) plan.Add(new Step(Kind.Record, rel));
                    else plan.Add(new Step(Kind.Conflict, rel, LeftWins: pair.OneWay || l.Ticks >= r.Ticks));
                }
                else if (l != null) plan.Add(new Step(Kind.CopyToRight, rel));
                else if (r != null && !pair.OneWay) plan.Add(new Step(Kind.CopyToLeft, rel));
                continue;
            }
            var leftSame = l != null && Same(l, s.Size, s.Left);
            var rightSame = r != null && Same(r, s.Size, s.Right);
            if (l != null && r != null)
            {
                if (leftSame && rightSame) continue;
                if (!leftSame && rightSame) plan.Add(new Step(Kind.CopyToRight, rel));
                else if (leftSame && !rightSame) { if (!pair.OneWay) plan.Add(new Step(Kind.CopyToLeft, rel)); }
                else if (SameContent(l, r)) plan.Add(new Step(Kind.Record, rel));
                else plan.Add(new Step(Kind.Conflict, rel, LeftWins: pair.OneWay || l.Ticks >= r.Ticks));
            }
            else if (l != null)
            {
                // Gone from B
                if (pair.OneWay) plan.Add(new Step(Kind.CopyToRight, rel)); // B is a copy of A: it comes back
                else if (leftSame) plan.Add(new Step(Kind.Delete, rel, OnLeft: true));
                else plan.Add(new Step(Kind.CopyToRight, rel)); // changed here and deleted there: the change wins
            }
            else if (r != null)
            {
                // Gone from A
                if (rightSame) plan.Add(new Step(Kind.Delete, rel, OnLeft: false));
                else if (pair.OneWay) plan.Add(new Step(Kind.Forget, rel)); // B's own version now: left alone
                else plan.Add(new Step(Kind.CopyToLeft, rel));
            }
            else plan.Add(new Step(Kind.Forget, rel));
        }
        return plan;
    }

    static bool SameContent(Item l, Item r)
    {
        if (l.Size != r.Size || l.Size > CompareLimit) return false;
        try
        {
            using var x = new FileStream(l.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var y = new FileStream(r.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var bx = new byte[1 << 16];
            var by = new byte[1 << 16];
            while (true)
            {
                var nx = x.ReadAtLeast(bx, bx.Length, throwOnEndOfStream: false);
                var ny = y.ReadAtLeast(by, by.Length, throwOnEndOfStream: false);
                if (nx != ny || !bx.AsSpan(0, nx).SequenceEqual(by.AsSpan(0, ny))) return false;
                if (nx == 0) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static string Describe(Step step, FolderPair pair) => step.Kind switch
    {
        Kind.CopyToRight => "A → B: " + step.Rel,
        Kind.CopyToLeft => "B → A: " + step.Rel,
        Kind.Delete => "Papelera (" + (step.OnLeft ? "A" : "B") + "): " + step.Rel,
        Kind.Conflict => "Conflicto: " + step.Rel + " (gana " + (step.LeftWins ? "A" : "B") + ")",
        Kind.Record => "Iguales: " + step.Rel,
        _ => "Olvidado: " + step.Rel,
    };

    // ------------------------------------------------------------------ act

    static string Full(Side side, string rel) => Path.Combine(side.Root, rel.Replace('/', Path.DirectorySeparatorChar));

    static Item Stat(string full)
    {
        var info = new FileInfo(full);
        return info.Exists ? new Item(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks) : null;
    }

    static async Task ApplyAsync(Step step, FolderPair pair, Side a, Side b, Dictionary<string, Entry> next, FolderSyncOptions options, FolderSyncResult result, DateTime now)
    {
        var rel = step.Rel;
        a.Files.TryGetValue(rel, out var l);
        b.Files.TryGetValue(rel, out var r);
        switch (step.Kind)
        {
            case Kind.Record:
                next[rel] = new Entry { Size = l.Size, Left = l.Ticks, Right = r.Ticks };
                break;
            case Kind.Forget:
                next.Remove(rel);
                break;
            case Kind.CopyToRight:
            case Kind.CopyToLeft:
            {
                var toRight = step.Kind == Kind.CopyToRight;
                var source = toRight ? l : r;
                var target = toRight ? b : a;
                var written = Copy(source, Full(target, rel), toRight ? r : l, result);
                if (written == null) return;
                next[rel] = toRight ? new Entry { Size = source.Size, Left = source.Ticks, Right = written.Ticks } : new Entry { Size = source.Size, Left = written.Ticks, Right = source.Ticks };
                if (toRight) result.ToRight++; else result.ToLeft++;
                result.Changes.Add(Describe(step, pair));
                result.Touched.Add(written.Full);
                break;
            }
            case Kind.Delete:
            {
                var side = step.OnLeft ? a : b;
                var item = step.OnLeft ? l : r;
                var now2 = Stat(item.Full);
                if (now2 == null) { next.Remove(rel); return; }
                if (!Same(now2, item.Size, item.Ticks)) { result.Retry = true; return; } // changed during the pass: next one decides
                if (options.Trash == null) { result.Problems.Add(rel + ": no hay Papelera en este sistema; no se borra en " + (step.OnLeft ? "A" : "B") + "."); return; }
                await options.Trash(item.Full);
                next.Remove(rel);
                result.Deleted++;
                result.Changes.Add(Describe(step, pair));
                result.Touched.Add(item.Full);
                break;
            }
            case Kind.Conflict:
            {
                // The loser is renamed where it is and both versions end up on both sides (on a one-way pair, B's version stays only in B)
                var winner = step.LeftWins ? l : r;
                var loser = step.LeftWins ? r : l;
                var loserSide = step.LeftWins ? b : a;
                var winnerSide = step.LeftWins ? a : b;
                var nowLoser = Stat(loser.Full);
                if (nowLoser == null || !Same(nowLoser, loser.Size, loser.Ticks)) { result.Retry = true; return; }
                var conflictRel = ConflictName(rel, a, b, now);
                var conflictFull = Full(loserSide, conflictRel);
                File.Move(loser.Full, conflictFull);
                var movedLoser = Stat(conflictFull);
                var written = Copy(winner, Full(loserSide, rel), null, result);
                if (written != null)
                    next[rel] = step.LeftWins ? new Entry { Size = winner.Size, Left = winner.Ticks, Right = written.Ticks } : new Entry { Size = winner.Size, Left = written.Ticks, Right = winner.Ticks };
                else next.Remove(rel);
                result.Touched.Add(Full(loserSide, rel));
                result.Touched.Add(conflictFull);
                if (!(pair.OneWay && step.LeftWins) && movedLoser != null)
                {
                    var copied = Copy(movedLoser, Full(winnerSide, conflictRel), null, result);
                    if (copied != null)
                    {
                        next[conflictRel] = step.LeftWins ? new Entry { Size = movedLoser.Size, Left = copied.Ticks, Right = movedLoser.Ticks } : new Entry { Size = movedLoser.Size, Left = movedLoser.Ticks, Right = copied.Ticks };
                        result.Touched.Add(copied.Full);
                    }
                }
                result.Conflicts++;
                result.Changes.Add("Conflicto: " + rel + " cambió en los dos lados; gana " + (step.LeftWins ? "A" : "B") + " y la otra versión queda como «" + Path.GetFileName(conflictRel) + "»");
                break;
            }
        }
    }

    static string ConflictName(string rel, Side a, Side b, DateTime now)
    {
        var folder = rel.Contains('/') ? rel[..rel.LastIndexOf('/')] + "/" : "";
        var name = Path.GetFileNameWithoutExtension(rel);
        var extension = Path.GetExtension(rel);
        var stamp = now.ToLocalTime().ToString("yyyy-MM-dd HHmm");
        for (var n = 1; ; n++)
        {
            var candidate = folder + name + " (conflicto " + stamp + (n > 1 ? " " + n : "") + ")" + extension;
            if (!File.Exists(Full(a, candidate)) && !File.Exists(Full(b, candidate))) return candidate;
        }
    }

    /// <summary>Copies through a temporary file next to the target and renames it over; null when it was left for later (something changed meanwhile).</summary>
    static Item Copy(Item source, string target, Item expectedTarget, FolderSyncResult result)
    {
        var before = Stat(source.Full);
        if (before == null || !Same(before, source.Size, source.Ticks)) { result.Retry = true; return null; }
        var current = Stat(target);
        if (expectedTarget == null ? current != null : current == null || !Same(current, expectedTarget.Size, expectedTarget.Ticks))
        {
            // Changed (or appeared) on the target side after it was read: overwriting it would lose that change
            result.Retry = true;
            return null;
        }
        var folder = Path.GetDirectoryName(target);
        if (File.Exists(folder)) throw new IOException("en el otro lado hay un fichero con el nombre de su carpeta.");
        Directory.CreateDirectory(folder);
        var tmp = Path.Combine(folder, TempPrefix + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source.Full, tmp);
            File.SetLastWriteTimeUtc(tmp, new DateTime(source.Ticks, DateTimeKind.Utc));
            var after = Stat(source.Full);
            if (after == null || !Same(after, source.Size, source.Ticks)) { result.Retry = true; return null; }
            File.Move(tmp, target, overwrite: true);
            tmp = null;
        }
        finally
        {
            if (tmp != null) try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return Stat(target);
    }

    // ------------------------------------------------------------------ folders

    static async Task<HashSet<string>> SyncFoldersAsync(FolderPair pair, Side a, Side b, HashSet<string> recorded, StringComparer comparer, FolderSyncOptions options, FolderSyncResult result)
    {
        var all = new HashSet<string>(a.Folders, comparer);
        all.UnionWith(b.Folders);
        all.UnionWith(recorded);
        var kept = new HashSet<string>(comparer);
        // Deepest first, so a parent left empty by removing its subfolders can go too
        foreach (var rel in all.OrderByDescending(f => f.Count(c => c == '/')).ThenBy(f => f, StringComparer.Ordinal))
        {
            if (IsSkipped(a, rel) || IsSkipped(b, rel)) { if (recorded.Contains(rel)) kept.Add(rel); continue; }
            var inLeft = Directory.Exists(Full(a, rel));
            var inRight = Directory.Exists(Full(b, rel));
            if (inLeft && inRight) { kept.Add(rel); continue; }
            if (!inLeft && !inRight) continue;
            var was = recorded.Contains(rel);
            var present = inLeft ? a : b;
            if (was && (inRight || !pair.OneWay) && IsEmpty(Full(present, rel)))
            {
                // Deleted on the other side and nothing left in it here
                if (options.Trash == null) { kept.Add(rel); continue; }
                try
                {
                    await options.Trash(Full(present, rel));
                    result.Deleted++;
                    result.Changes.Add("Papelera (" + (inLeft ? "A" : "B") + "): " + rel + "/");
                    result.Touched.Add(Full(present, rel));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
                {
                    result.Problems.Add(rel + "/: " + ex.Message);
                    kept.Add(rel);
                }
                continue;
            }
            if (inRight && pair.OneWay) continue; // a folder of B's own
            var missing = inLeft ? b : a;
            try
            {
                Directory.CreateDirectory(Full(missing, rel));
                result.FoldersCreated++;
                result.Changes.Add((inLeft ? "A → B: " : "B → A: ") + rel + "/");
                kept.Add(rel);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Problems.Add(rel + "/: " + ex.Message); }
        }
        return kept;
    }

    static bool IsEmpty(string folder)
    {
        try { return !Directory.EnumerateFileSystemEntries(folder).Any(e => !IgnorableLeftover(Path.GetFileName(e))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // What the system drops in a folder on its own: a folder holding only this is empty for the user
    static bool IgnorableLeftover(string name) => name is ".DS_Store" or "desktop.ini" or "Thumbs.db" or ".localized";
}
