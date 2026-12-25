using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anaquel.Mac;

internal enum IntegrityChangeKind { Added, SizeChanged, DateChanged, ContentChanged, Deleted }

internal sealed record IntegrityFileState(long Size, long ModifiedUtcTicks, string? Sha256 = null);

internal sealed record IntegrityChange(string BaseName, string BaseRoot, string RelativePath,
    IntegrityChangeKind Kind, IntegrityFileState? Previous, IntegrityFileState? Current)
{
    public string KindText => Kind switch
    {
        IntegrityChangeKind.Added => "Nuevo",
        IntegrityChangeKind.SizeChanged => "Tamaño cambiado",
        IntegrityChangeKind.DateChanged => "Fecha cambiada",
        IntegrityChangeKind.ContentChanged => "Contenido cambiado",
        _ => "Borrado",
    };

    /// <summary>What Windows has (<see cref="VerifyServer"/>); Unknown when it was not asked.</summary>
    public MasterAnswer Master { get; init; }

    public string DetailWithMaster => VerifyServer.Describe(Master, Detail);

    /// <summary>For the journal and for the server: neither answers for <see cref="IntegrityChangeKind.ContentChanged"/>.</summary>
    public ObservedChange Observed => new(RelativePath, Kind == IntegrityChangeKind.Deleted, Current?.Size ?? 0, (Current ?? Previous)!.ModifiedUtcTicks);

    public string Detail => Kind switch
    {
        IntegrityChangeKind.Added => FormatSize(Current?.Size ?? 0),
        IntegrityChangeKind.SizeChanged => $"{FormatSize(Previous?.Size ?? 0)} → {FormatSize(Current?.Size ?? 0)}",
        IntegrityChangeKind.DateChanged => "Mismo tamaño; fecha modificada",
        IntegrityChangeKind.ContentChanged => "Mismo tamaño y fecha; SHA-256 distinto",
        _ => $"Antes: {FormatSize(Previous?.Size ?? 0)}",
    };

    public string FullPath => Path.Combine(BaseRoot, RelativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string FormatSize(long size) => size < 1024 ? $"{size} B" : size < 1024 * 1024
        ? $"{size / 1024.0:0.#} KB" : size < 1024L * 1024 * 1024
            ? $"{size / 1048576.0:0.#} MB" : $"{size / 1073741824.0:0.##} GB";
}

internal sealed class IntegrityVerifyResult
{
    public required string BaseName { get; init; }
    public required string BaseRoot { get; init; }
    public int FilesScanned { get; init; }
    public int UnreadableFiles { get; init; }
    public bool BaselineCreated { get; init; }
    public bool RequiresHashBaselineRefresh { get; init; }
    public IReadOnlyList<IntegrityChange> Changes { get; init; } = Array.Empty<IntegrityChange>();

    /// <summary>Made from Scrinium, here or on another computer (the value), and already accepted: they are not in <see cref="Changes"/>.</summary>
    public IReadOnlyList<KeyValuePair<IntegrityChange, string>> Own { get; init; } = Array.Empty<KeyValuePair<IntegrityChange, string>>();

    public string OwnText(string? thisComputer) => VerifyResult.Describe(Own.Select(item => item.Value).ToList(), thisComputer);
}

internal sealed record IntegrityRebaselineResult(int FilesScanned, int UnreadableFiles, bool RequiresHashBaselineRefresh);

/// <summary>Read-only scan of user folders. The accepted baseline is stored under ScriniumMac's own data directory.</summary>
internal sealed class IntegrityService
{
    private readonly string _stateDirectory;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly ChangeJournal? _journal;

    public IntegrityService(string appDataDirectory, ChangeJournal? journal = null)
    {
        _stateDirectory = Path.Combine(appDataDirectory, "Integrity");
        _journal = journal;
    }

    public string StateFileFor(string root)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var name = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(name)) name = "base";
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) name = name.ToUpperInvariant();
        var safeName = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var identity = OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() ? normalized.ToUpperInvariant() : normalized;
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).Substring(0, 16);
        return Path.Combine(_stateDirectory, safeName + "-" + digest + ".json");
    }

    /// <summary>Removes the saved state of a base that is no longer in the list.</summary>
    public void DeleteState(string root)
    {
        foreach (var file in new[] { StateFileFor(root), LegacyStateFileFor(root) }) if (File.Exists(file)) File.Delete(file);
    }

    private string LegacyStateFileFor(string root)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var name = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(name)) name = "base";
        var safeName = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).Substring(0, 16);
        return Path.Combine(_stateDirectory, safeName + "-" + digest + ".json");
    }

    public async Task<IntegrityVerifyResult> VerifyAsync(string baseName, string root, IProgress<string>? progress, CancellationToken ct,
        Func<string, bool>? canReadSource = null)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("La carpeta ya no está disponible: " + root);
        RejectSymbolicLinkRoot(root);

        var scan = await Task.Run(() => Scan(root, progress, ct, canReadSource), ct).ConfigureAwait(false);
        var current = scan.Files;
        var statePath = StateFileFor(root);
        Dictionary<string, IntegrityFileState> previous;
        if (!File.Exists(statePath))
        {
            var legacyStatePath = LegacyStateFileFor(root);
            if (PathsEqual(legacyStatePath, statePath) || !File.Exists(legacyStatePath))
            {
                await SaveAsync(statePath, current, ct).ConfigureAwait(false);
                return new IntegrityVerifyResult
                {
                    BaseName = baseName, BaseRoot = root, FilesScanned = current.Count,
                    UnreadableFiles = scan.UnreadablePaths.Count, BaselineCreated = true,
                    RequiresHashBaselineRefresh = scan.UnreadablePaths.Count > 0,
                };
            }

            Dictionary<string, IntegrityFileState> legacy;
            await using (var input = File.OpenRead(legacyStatePath))
                legacy = await JsonSerializer.DeserializeAsync<Dictionary<string, IntegrityFileState>>(input, JsonOptions, ct).ConfigureAwait(false)
                         ?? new Dictionary<string, IntegrityFileState>(StringComparer.Ordinal);
            previous = legacy.Comparer == PathComparer ? legacy : new Dictionary<string, IntegrityFileState>(legacy, PathComparer);
            await SaveAsync(statePath, previous, ct).ConfigureAwait(false);
            File.Delete(legacyStatePath);
        }
        else
        {
            await using var input = File.OpenRead(statePath);
            previous = await JsonSerializer.DeserializeAsync<Dictionary<string, IntegrityFileState>>(input, JsonOptions, ct).ConfigureAwait(false)
                       ?? new Dictionary<string, IntegrityFileState>(StringComparer.Ordinal);
            if (previous.Comparer != PathComparer) previous = new Dictionary<string, IntegrityFileState>(previous, PathComparer);
        }

        foreach (var relative in scan.UnreadablePaths)
        {
            if (previous.TryGetValue(relative, out var previousState) && current.TryGetValue(relative, out var observed) &&
                previousState.Size == observed.Size && previousState.ModifiedUtcTicks == observed.ModifiedUtcTicks)
                current[relative] = previousState;
        }

        var changes = new List<IntegrityChange>();
        foreach (var pair in current)
        {
            ct.ThrowIfCancellationRequested();
            if (!previous.TryGetValue(pair.Key, out var old))
                changes.Add(new IntegrityChange(baseName, root, pair.Key, IntegrityChangeKind.Added, null, pair.Value));
            else if (old.Size != pair.Value.Size)
                changes.Add(new IntegrityChange(baseName, root, pair.Key, IntegrityChangeKind.SizeChanged, old, pair.Value));
            else if (old.ModifiedUtcTicks != pair.Value.ModifiedUtcTicks)
                changes.Add(new IntegrityChange(baseName, root, pair.Key, IntegrityChangeKind.DateChanged, old, pair.Value));
            else if (!string.IsNullOrEmpty(old.Sha256) && !string.Equals(old.Sha256, pair.Value.Sha256, StringComparison.Ordinal))
                changes.Add(new IntegrityChange(baseName, root, pair.Key, IntegrityChangeKind.ContentChanged, old, pair.Value));
        }
        foreach (var pair in previous)
        {
            ct.ThrowIfCancellationRequested();
            if (!current.ContainsKey(pair.Key))
                changes.Add(new IntegrityChange(baseName, root, pair.Key, IntegrityChangeKind.Deleted, pair.Value, null));
        }
        changes.Sort((left, right) => StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));

        // Made from Scrinium, on this Mac or on another computer. Never a file whose content changed while its size and date did not: that is what nobody does on purpose
        IReadOnlyList<KeyValuePair<IntegrityChange, string>> own = Array.Empty<KeyValuePair<IntegrityChange, string>>();
        if (_journal is not null && changes.Count > 0)
        {
            var explained = await Task.Run(() => _journal.Explain(root, changes.Where(change => change.Kind != IntegrityChangeKind.ContentChanged)
                .Select(change => change.Observed).ToList()), ct).ConfigureAwait(false);
            if (explained.Count > 0)
            {
                own = changes.Where(change => explained.ContainsKey(change.RelativePath)).Select(change => new KeyValuePair<IntegrityChange, string>(change, explained[change.RelativePath])).ToList();
                await AcceptAsync(root, own.Select(item => item.Key), ct).ConfigureAwait(false);
                changes.RemoveAll(change => explained.ContainsKey(change.RelativePath));
                foreach (var item in own.Take(300)) MacAppLog.Info("Verificar cambios: con Scrinium en " + item.Value + ", " + item.Key.KindText + ": " + item.Key.RelativePath);
            }
        }
        return new IntegrityVerifyResult
        {
            BaseName = baseName,
            BaseRoot = root,
            FilesScanned = current.Count,
            UnreadableFiles = scan.UnreadablePaths.Count,
            Changes = changes,
            Own = own,
            RequiresHashBaselineRefresh = previous.Values.Any(state => string.IsNullOrEmpty(state.Sha256)),
        };
    }

    /// <summary>
    /// What Windows has already accepted is accepted here without a word; the rest comes back marked with how it compares. A file whose content changed while its size
    /// and date did not is never asked about: those are all the server compares.
    /// </summary>
    public async Task<(IReadOnlyList<IntegrityChange> Changes, int Accepted)> CompareAsync(VerifyServer server, IDictionary<string, string> roots, IntegrityVerifyResult result, CancellationToken ct)
    {
        var asked = result.Changes.Where(change => change.Kind != IntegrityChangeKind.ContentChanged).Select(change => change.Observed).ToList();
        if (asked.Count == 0) return (result.Changes, 0);
        var answers = await Task.Run(() => server.CheckAsync(result.BaseRoot, roots, asked, ct), ct).ConfigureAwait(false);
        var marked = result.Changes.Select(change => change.Kind != IntegrityChangeKind.ContentChanged && answers.TryGetValue(change.RelativePath, out var answer) ? change with { Master = answer } : change).ToList();
        var accepted = marked.Where(change => change.Master == MasterAnswer.Accepted).ToList();
        if (accepted.Count == 0) return (marked, 0);
        await AcceptAsync(result.BaseRoot, accepted, ct).ConfigureAwait(false);
        foreach (var change in accepted.Take(300)) MacAppLog.Info("Verificar cambios: ya aceptado en Windows, " + change.KindText + ": " + change.RelativePath);
        return (marked.Where(change => change.Master != MasterAnswer.Accepted).ToList(), accepted.Count);
    }

    public async Task<IntegrityRebaselineResult> RebaselineAsync(string root, IProgress<string>? progress, CancellationToken ct,
        Func<string, bool>? canReadSource = null)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("La carpeta ya no está disponible: " + root);
        RejectSymbolicLinkRoot(root);
        var scan = await Task.Run(() => Scan(root, progress, ct, canReadSource), ct).ConfigureAwait(false);
        var statePath = StateFileFor(root);
        if (File.Exists(statePath))
        {
            await using var input = File.OpenRead(statePath);
            var previous = await JsonSerializer.DeserializeAsync<Dictionary<string, IntegrityFileState>>(input, JsonOptions, ct).ConfigureAwait(false)
                           ?? new Dictionary<string, IntegrityFileState>(PathComparer);
            if (previous.Comparer != PathComparer) previous = new Dictionary<string, IntegrityFileState>(previous, PathComparer);
            foreach (var relative in scan.UnreadablePaths)
                if (previous.TryGetValue(relative, out var previousState)) scan.Files[relative] = previousState;
        }
        await SaveAsync(statePath, scan.Files, ct).ConfigureAwait(false);
        return new IntegrityRebaselineResult(scan.Files.Count, scan.UnreadablePaths.Count,
            scan.Files.Values.Any(state => string.IsNullOrEmpty(state.Sha256)));
    }

    public async Task<bool> AcceptAsync(string root, IEnumerable<IntegrityChange> changes, CancellationToken ct)
    {
        var path = StateFileFor(root);
        Dictionary<string, IntegrityFileState> current;
        if (File.Exists(path))
        {
            await using var input = File.OpenRead(path);
            current = await JsonSerializer.DeserializeAsync<Dictionary<string, IntegrityFileState>>(input, JsonOptions, ct).ConfigureAwait(false)
                      ?? new Dictionary<string, IntegrityFileState>(PathComparer);
            if (current.Comparer != PathComparer) current = new Dictionary<string, IntegrityFileState>(current, PathComparer);
        }
        else current = new Dictionary<string, IntegrityFileState>(PathComparer);

        foreach (var change in changes.Where(item => PathsEqual(item.BaseRoot, root)))
        {
            ct.ThrowIfCancellationRequested();
            if (change.Kind == IntegrityChangeKind.Deleted) current.Remove(change.RelativePath);
            else if (change.Current is not null) current[change.RelativePath] = change.Current;
        }
        await SaveAsync(path, current, ct).ConfigureAwait(false);
        return current.Values.Any(state => string.IsNullOrEmpty(state.Sha256));
    }

    private sealed record ScanResult(Dictionary<string, IntegrityFileState> Files, HashSet<string> UnreadablePaths);

    private static ScanResult Scan(string root, IProgress<string>? progress, CancellationToken ct, Func<string, bool>? canReadSource)
    {
        const int fanOutFolders = 64;
        var files = new ConcurrentDictionary<string, IntegrityFileState>(PathComparer);
        var unreadablePaths = new ConcurrentDictionary<string, byte>(PathComparer);
        var progressGate = new object();
        var cloudPolicyGate = new object();
        var visited = 0;

        void Report(string message)
        {
            if (progress is null) return;
            lock (progressGate) progress.Report(message);
        }

        void ReadFolder(string folder, List<string> subfolders, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(entry);
                    if (string.IsNullOrEmpty(name) || IsIgnored(name)) continue;
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(entry); }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        throw new IOException("No se pudo leer un elemento de «" + folder + "». No se guardó ni aceptó una línea base parcial.", ex);
                    }
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        subfolders.Add(entry);
                        continue;
                    }

                    try
                    {
                        var info = new FileInfo(entry);
                        var size = info.Length;
                        var modifiedTicks = info.LastWriteTimeUtc.Ticks;
                        var relative = PathSemantics.IsWithinRoot(info.FullName, root)
                            ? PathSemantics.GetRelativePathWithinRoot(root, info.FullName)
                            : info.Name;
                        var key = relative.Replace(Path.DirectorySeparatorChar, '/');
                        bool canRead;
                        if (canReadSource is null) canRead = true;
                        else lock (cloudPolicyGate) canRead = canReadSource(entry);
                        if (!canRead)
                        {
                            files[key] = new IntegrityFileState(size, modifiedTicks);
                            unreadablePaths[key] = 0;
                        }
                        else
                        {
                            var sha256 = HashFile(entry, token);
                            info.Refresh();
                            if (info.Length != size || info.LastWriteTimeUtc.Ticks != modifiedTicks)
                                throw new IOException("El archivo cambió mientras se calculaba su hash.");
                            files[key] = new IntegrityFileState(size, modifiedTicks, sha256);
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        throw new IOException("No se pudo leer «" + entry + "». No se guardó ni aceptó una línea base parcial.", ex);
                    }
                    var count = Interlocked.Increment(ref visited);
                    if (count % 1000 == 0) Report($"Leyendo {count:N0} archivos…");
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                throw new IOException("No se pudo completar el análisis porque no se pudo leer «" + folder + "». No se guardó ni aceptó una línea base parcial.", ex);
            }
        }

        var frontier = new List<string> { root };
        for (var depth = 0; depth < 4 && frontier.Count > 0 && frontier.Count < fanOutFolders; depth++)
        {
            ct.ThrowIfCancellationRequested();
            var next = new List<string>();
            foreach (var folder in frontier) ReadFolder(folder, next, ct);
            frontier = next;
            Report($"Recorriendo… {files.Count:N0} archivos");
        }

        using var scanCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = scanCancellation.Token,
            MaxDegreeOfParallelism = Math.Max(2, Math.Min(8, Environment.ProcessorCount)),
        };
        Exception? scanFailure = null;
        try
        {
            Parallel.ForEach(frontier, parallelOptions, topFolder =>
            {
                var pending = new Stack<string>();
                pending.Push(topFolder);
                var subfolders = new List<string>();
                while (pending.Count > 0)
                {
                    scanCancellation.Token.ThrowIfCancellationRequested();
                    var folder = pending.Pop();
                    subfolders.Clear();
                    try { ReadFolder(folder, subfolders, scanCancellation.Token); }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref scanFailure, ex, null);
                        scanCancellation.Cancel();
                        throw;
                    }
                    foreach (var subfolder in subfolders) pending.Push(subfolder);
                }
            });
        }
        catch (AggregateException ex)
        {
            var failures = ex.Flatten().InnerExceptions;
            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);
            var failure = scanFailure ?? failures.FirstOrDefault(item => item is not OperationCanceledException) ?? ex;
            if (failure is IOException io) throw io;
            throw new IOException("No se pudo completar el análisis. No se guardó ni aceptó una línea base parcial.", failure);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && scanFailure is not null)
        {
            if (scanFailure is IOException io) throw io;
            throw new IOException("No se pudo completar el análisis. No se guardó ni aceptó una línea base parcial.", scanFailure);
        }

        ct.ThrowIfCancellationRequested();
        Report($"Lectura completada: {files.Count:N0} archivos.");
        return new ScanResult(new Dictionary<string, IntegrityFileState>(files, PathComparer),
            new HashSet<string>(unreadablePaths.Keys, PathComparer));
    }

    private static bool IsIgnored(string name) => name.StartsWith('.') || name.StartsWith('$') || name.StartsWith('~');

    private static bool PathsEqual(string first, string second) => PathSemantics.PathsEqual(first, second);

    private static StringComparer PathComparer => PathSemantics.Comparer;

    private static string HashFile(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void RejectSymbolicLinkRoot(string root)
    {
        var info = new DirectoryInfo(root);
        if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("No se analizará una carpeta raíz que sea un enlace simbólico: " + root);
    }

    private static async Task SaveAsync(string path, Dictionary<string, IntegrityFileState> state, CancellationToken ct)
    {
        MacConfigStore.EnsurePrivateDirectory(Path.GetDirectoryName(path)!);
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (OperatingSystem.IsMacOS())
                    File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await JsonSerializer.SerializeAsync(output, state, JsonOptions, ct).ConfigureAwait(false);
            }
            File.Move(staging, path, overwrite: true);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
}
