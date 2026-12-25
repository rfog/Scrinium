using System.Security.Cryptography.X509Certificates;
using System.Text;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Remote;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Searching;

namespace Scrinium.Server;

/// <summary>
/// The web interface over the core: searches the published indexes, reads and downloads files, receives files and notes into the Inbox and files the Inbox.
/// Never exposes a path. The indexes, the Inbox and the bases come from <see cref="ServerContext"/>.
/// </summary>
sealed partial class ServerBackend : IWebBackend
{
    const int PreviewChars = 2_000_000;
    readonly ServerContext _context;
    readonly DocumentJobs _jobs;
    readonly WebSettings _web;
    readonly X509Certificate2 _ca;
    List<(string Path, string Base)> _folderCache = new();
    DateTime _folderCacheAt = DateTime.MinValue;

    public ServerBackend(ServerContext context, X509Certificate2 ca)
    {
        _context = context;
        _jobs = new DocumentJobs(context);
        _web = context.Machine.Web ?? new WebSettings();
        _ca = ca;
    }

    IndexCatalog Catalog => _context.Catalog;

    public string PasswordHash => _context.PasswordHash;
    public bool AllowDownloads => _web.AllowDownloads;
    public string PdfViewerFolder { get; set; }
    public bool AllowUploads => _web.AllowUploads;
    public string UploadTokenHash => _context.UploadTokenHash;
    public long MaxUploadBytes => Math.Max(1, _web.MaxUploadMB) * 1024L * 1024L;
    public byte[] CaCertificate => _ca?.RawData;
    public bool AllowInbox => _web.AllowInbox;

    // ---- searching published indexes ----

    List<IndexDefinition> Published(string only = null)
    {
        var allowed = _web.PublishedIndexes ?? new List<string>();
        return Catalog.Definitions()
            .Where(d => BaseNaming.IsNamed(d, allowed))
            .Where(d => string.IsNullOrEmpty(only) || string.Equals(d.Name, only, StringComparison.OrdinalIgnoreCase))
            .Where(d => Directory.Exists(d.BaseRoot) && Directory.Exists(Catalog.DirectoryFor(d)))
            .ToList();
    }

    public IReadOnlyList<string> PublishedIndexes() => Published().Select(d => d.Name).ToList();

    readonly SearchService _search = new();

    public Task<WebSearchResult> SearchAsync(string query, string index, int max, CancellationToken ct) =>
        SearchAsync(query, new WebSearchFilter { Indexes = string.IsNullOrEmpty(index) ? new() : new() { index } }, max, ct);

    public async Task<WebSearchResult> SearchAsync(string query, WebSearchFilter filter, int max, CancellationToken ct)
    {
        var targets = Catalog.Targets(Published().Where(d => filter.Indexes.Count == 0 || filter.Indexes.Contains(d.Name, StringComparer.OrdinalIgnoreCase)).ToList());
        var result = new WebSearchResult();
        if (targets.Count == 0) return result;
        var found = await _search.SearchAsync(targets, query, max, ct, filter.Folder, filter: new SearchFilter
        {
            NamesOnly = filter.NamesOnly,
            Extensions = filter.Extensions,
            ModifiedSince = filter.Days > 0 ? DateTime.UtcNow.AddDays(-filter.Days) : null,
            Order = filter.Order switch { "date" => SearchOrder.Newest, "name" => SearchOrder.Name, _ => SearchOrder.Relevance },
        }).ConfigureAwait(false);
        result.Total = found.TotalHits;
        foreach (var hit in found.Hits)
        {
            var folder = Path.GetDirectoryName(hit.RelativePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
            result.Hits.Add(new WebHit { Id = hit.RelativePath, Name = hit.FileName, Folder = folder, Index = hit.IndexName, Extension = hit.Extension, Snippet = hit.Snippet,
                Modified = hit.ModifiedTicks > 0 ? new DateTime(hit.ModifiedTicks, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy") : "" });
        }
        return result;
    }

    int _readingAhead;

    /// <summary>The page asks for the saved searches when it opens: the moment to read the names and the dates, in the background.</summary>
    void ReadAhead(IReadOnlyList<IndexDefinition> published)
    {
        if (Interlocked.Exchange(ref _readingAhead, 1) == 1) return;
        var targets = Catalog.Targets(published.ToList());
        _ = Task.Run(() =>
        {
            try { SearchService.ReadAhead(targets); }
            catch (Exception ex) { PlatformServices.Log.Warn("No se pudieron leer por adelantado los nombres de los índices", ex); } // the search will read them
            finally { Volatile.Write(ref _readingAhead, 0); }
        });
    }

    public IReadOnlyList<WebSavedSearch> SavedSearches()
    {
        var list = new List<WebSavedSearch>();
        var published = Published();
        ReadAhead(published);
        var shared = _context.Shared();
        foreach (var saved in shared?.SavedSearches ?? new List<SavedSearch>())
        {
            if (string.IsNullOrWhiteSpace(saved.Query)) continue;
            var item = new WebSavedSearch { Name = string.IsNullOrWhiteSpace(saved.Name) ? saved.Query : saved.Name, Query = saved.Query };
            // The app keeps both as full paths, and a folder alone is enough to know its base
            var place = string.IsNullOrWhiteSpace(saved.Folder) ? saved.Base : saved.Folder;
            if (!string.IsNullOrWhiteSpace(place))
            {
                var definition = published.Where(d => PathSemantics.PathsEqual(place, d.BaseRoot) || PathSemantics.IsWithinRoot(place, d.BaseRoot)).OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
                if (definition == null) continue; // of a base that is not published: its name is not told either
                item.Index = definition.Name;
                var relative = Path.GetRelativePath(definition.BaseRoot, place).Replace('\\', '/');
                item.Folder = relative == "." ? "" : relative;
            }
            else if (!string.IsNullOrWhiteSpace(saved.Group))
            {
                var group = BaseGrouping.Named(shared.BaseGroups, saved.Group);
                item.Indexes = published.Where(d => group != null && group.Bases.Any(b => PathSemantics.PathsEqual(b, d.BaseRoot))).Select(d => d.Name).ToList();
                if (item.Indexes.Count == 0) continue; // the group is gone, or none of its bases is published: searching everything would be another search
                item.Group = group.Name;
            }
            list.Add(item);
        }
        return list;
    }

    public async Task<WebPreview> PreviewAsync(string index, string relativePath, string query, CancellationToken ct)
    {
        var definition = Published(index).FirstOrDefault();
        var full = ResolveFile(index, relativePath);
        if (definition == null || full == null || !File.Exists(full)) return null;

        var text = await Task.Run(() => Catalog.TryGetIndexedContent(full) is { Length: > 0 } indexed ? indexed : ExtractText(full, ct), ct).ConfigureAwait(false) ?? "";
        var truncated = text.Length > PreviewChars;
        if (truncated) text = text[..PreviewChars];

        var matches = new List<int>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var terms = (await Catalog.SearchAsync(Catalog.Targets(new[] { definition }), query, 1, ct).ConfigureAwait(false)).HighlightTerms;
            foreach (var (offset, length) in TermMatcher.FindAll(text, terms)) { matches.Add(offset); matches.Add(length); }
        }
        return new WebPreview { Name = Path.GetFileName(full), Text = text, Matches = matches.ToArray(), Truncated = truncated };
    }

    string ExtractText(string full, CancellationToken ct) =>
        Catalog.Extractors.TryGet(Path.GetExtension(full), out var extractor) ? extractor.ExtractFile(full, ct) ?? "" : "";

    /// <summary>The file inside a published base, or null. A link that leads out of the base is refused, and so is the base itself.</summary>
    public string ResolveFile(string index, string relativePath)
    {
        var definition = Published(index).FirstOrDefault();
        if (definition == null || string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)) return null;
        var parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or "..")) return null;

        var root = Path.GetFullPath(definition.BaseRoot).TrimEnd(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        if (PathSemantics.PathsEqual(full, root) || !PathSemantics.IsWithinRoot(full, root)) return null;
        return LeavesRootThroughLink(root, full) ? null : full;
    }

    static bool LeavesRootThroughLink(string root, string full)
    {
        try
        {
            var current = root;
            foreach (var part in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.LinkTarget == null) continue;
                var resolved = info.ResolveLinkTarget(true);
                if (resolved == null) return true;
                var target = Path.GetFullPath(resolved.FullName);
                if (!PathSemantics.IsWithinRoot(target, root)) return true;
                current = target;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    // ---- receiving files and notes ----

    // Programs that would run when opened somewhere: the Inbox is shared with computers of every kind
    static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        ".app", ".command", ".tool", ".sh", ".zsh", ".bash", ".pkg", ".mpkg", ".dmg", ".terminal", ".workflow", ".scpt", ".applescript", ".scptd",
        ".exe", ".bat", ".cmd", ".com", ".scr", ".msi", ".msp", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".lnk", ".hta",
        ".jar", ".reg", ".dll", ".cpl", ".pif", ".appx", ".msix", ".url", ".webloc", ".inetloc", ".desktop", ".run", ".appimage", ".bin",
    };

    static string ExtensionFor(string contentType) => (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "application/pdf" => ".pdf", "image/jpeg" => ".jpg", "image/png" => ".png", "image/heic" => ".heic", "image/gif" => ".gif",
        "image/webp" => ".webp", "text/plain" => ".txt", "text/markdown" => ".md", "text/html" => ".html", "application/zip" => ".zip",
        "audio/mpeg" => ".mp3", "audio/mp4" or "audio/x-m4a" => ".m4a", "audio/wav" or "audio/x-wav" => ".wav",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
        _ => "",
    };

    public async Task<string> SaveUploadAsync(string name, Stream body, long length, string contentType)
    {
        var leaf = Path.GetFileName((name ?? "").Replace('\\', '/'));
        var extension = new string(Path.GetExtension(leaf).Where(c => char.IsLetterOrDigit(c) || c == '.').ToArray());
        if (extension.Length > 12) extension = "";
        if (extension.Length == 0) extension = ExtensionFor(contentType);
        if (Blocked.Contains(extension)) throw new InvalidOperationException("No se aceptan ficheros de tipo " + extension + ".");
        var stem = FileNames.Sanitize(Path.GetFileNameWithoutExtension(leaf)).TrimStart('.', '~');
        if (stem.Length == 0) stem = "Archivo " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
        if (stem.Length > 150) stem = stem[..150].TrimEnd();

        var inbox = _context.InboxPath;
        Directory.CreateDirectory(inbox);
        var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp"); // the Inbox watcher ignores ~ files until they are renamed
        long total = 0;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buffer)) > 0) { await file.WriteAsync(buffer.AsMemory(0, read)); total += read; }
            }
            if (total != length) throw new InvalidOperationException("La subida se cortó antes de terminar.");
            var target = FileOps.UniquePath(Path.Combine(inbox, stem + extension), false);
            File.Move(temp, target);
            OwnChanges.Changed(target);
            PlatformServices.Log.Info("Recibido por la web: " + Path.GetFileName(target) + " (" + SizeFormat.Format(total) + ")");
            TranscribeVoiceNote(target);
            return Path.GetFileName(target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>How the web page names what its microphone records (app.js, voiceSave).</summary>
    const string VoiceNotePrefix = "Nota de voz ";

    /// <summary>A note recorded in the page gets its text without any rule; other audio that is uploaded does not. The note is already safe, so nothing here may fail the upload.</summary>
    void TranscribeVoiceNote(string file)
    {
        if (!Path.GetFileName(file).StartsWith(VoiceNotePrefix, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            // An automatic «Transcribir» rule of the desktop app would do it too, at the same time: it is left to the rule
            var rules = _context.Shared()?.Rules ?? _context.ExtraObject<RulesSettings>("Rules");
            if (rules?.Items?.Any(r => r.Enabled && r.AutoRun && r.Action == "Transcribe" && RuleEngine.Problem(r) == null && RuleEngine.Matches(r, file, _ => null)) == true) return;
            _jobs.StartVoiceNote(file);
        }
        catch (Exception ex) { PlatformServices.Log.Warn("No se pudo transcribir «" + Path.GetFileName(file) + "»", ex); }
    }

    public async Task<string> SaveNoteAsync(string title, string url, string text, string capture)
    {
        if (url.Length > 0 && capture.Length > 0)
            throw new InvalidOperationException("La captura de páginas todavía no está disponible en el servidor: guarda la dirección como nota.");
        if (text.Length == 0 && url.Length == 0) throw new InvalidOperationException("No hay nada que guardar: faltan el texto o la dirección.");

        var heading = title.Length > 0 ? title : url.Length > 0 ? new Uri(url).Host : "";
        var first = text.Length > 0 ? text.TrimStart() : heading;
        if (first.StartsWith('#')) first = first.Split('\n')[0].TrimStart('#', ' ');
        first = first.Replace("\r", " ").Replace("\n", " ").Trim();
        var words = FileNames.Sanitize(first.Length > 60 ? first[..60] : first).Trim().TrimStart('.', '~');
        var inbox = _context.InboxPath;
        Directory.CreateDirectory(inbox);
        var target = FileOps.UniquePath(Path.Combine(inbox, "Nota - " + (words.Length > 0 ? words + " - " : "") + DateTime.Now.ToString("yyyy-MM-dd HH.mm") + ".md"), false);

        var md = new StringBuilder();
        md.Append("---\n").Append("capturado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append('\n');
        if (url.Length > 0 || title.Length > 0)
            md.Append("origen: ").Append((title + (title.Length > 0 && url.Length > 0 ? " — " : "") + url).Replace("\r", " ").Replace("\n", " ")).Append('\n');
        md.Append("---\n\n").Append(text.Length > 0 ? text : "[" + heading + "](" + url + ")").Append('\n');

        var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temp, md.ToString(), new UTF8Encoding(false));
            File.Move(temp, target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        OwnChanges.Changed(target);
        PlatformServices.Log.Info("Nota recibida por la web: " + Path.GetFileName(target));
        return "Nota guardada: " + Path.GetFileName(target);
    }

    // ---- filing the Inbox ----

    // By name too: a sync client or another system may not keep the attribute of desktop.ini and Thumbs.db
    static bool Listed(FileInfo f) =>
        !f.Name.StartsWith('~') && !f.Name.StartsWith('.') && !new[] { ".tmp", ".part", ".crdownload", ".partial" }.Contains(f.Extension.ToLowerInvariant()) &&
        !new[] { "desktop.ini", "thumbs.db" }.Contains(f.Name.ToLowerInvariant()) &&
        (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;

    public IReadOnlyList<WebInboxItem> InboxItems()
    {
        var inbox = _context.InboxPath;
        if (!AllowInbox || !Directory.Exists(inbox)) return new List<WebInboxItem>();
        return new DirectoryInfo(inbox).EnumerateFiles().Where(Listed).OrderByDescending(f => f.LastWriteTimeUtc).Take(500)
            .Select(f => new WebInboxItem { Id = f.Name, Name = f.Name, Extension = f.Extension.ToLowerInvariant(), Size = f.Length, Modified = f.LastWriteTime.ToString("dd/MM/yyyy HH:mm") })
            .ToList();
    }

    public string ResolveInboxFile(string name)
    {
        if (!AllowInbox || string.IsNullOrEmpty(name) || name != Path.GetFileName(name)) return null;
        var full = Path.Combine(_context.InboxPath, name);
        return File.Exists(full) && Listed(new FileInfo(full)) ? full : null;
    }

    string InboxFileOrThrow(string name) => ResolveInboxFile(name) ?? throw new InvalidOperationException("«" + name + "» ya no está en el Inbox.");

    public async Task<WebPreview> InboxPreviewAsync(string name, CancellationToken ct)
    {
        var full = ResolveInboxFile(name);
        if (full == null) return null;
        var text = await Task.Run(() => ExtractText(full, ct), ct).ConfigureAwait(false);
        var truncated = text.Length > PreviewChars;
        if (truncated) text = text[..PreviewChars];
        return new WebPreview { Name = Path.GetFileName(full), Text = text, Matches = Array.Empty<int>(), Truncated = truncated };
    }

    /// <summary>The style the app copied to machine.json; null = the built-in one.</summary>
    string MarkdownCss()
    {
        var extra = _context.Machine.Extra;
        return extra != null && extra.TryGetValue("MarkdownCss", out var css) && css.ValueKind == System.Text.Json.JsonValueKind.String ? css.GetString() : null;
    }

    public async Task<string> InboxMarkdownPageAsync(string name, CancellationToken ct)
    {
        var full = ResolveInboxFile(name);
        if (full == null || !Scrinium.Feeds.MarkdownView.IsMarkdown(full)) return null;
        var text = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
        return Scrinium.Feeds.MarkdownView.ToPage(Scrinium.Feeds.MarkdownImages.Shorten(text, PreviewChars), Path.GetFileName(full), (string.IsNullOrWhiteSpace(MarkdownCss()) ? Scrinium.Feeds.MarkdownView.DefaultCss : MarkdownCss()) + ArticleStyles.WebScaleCss + ArticleStyles.DarkCss, contents: true);
    }

    IndexDefinition OwnerOf(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        return Catalog.Definitions().Where(d => d.PortableId != "{Inbox}")
            .Where(d => PathSemantics.IsWithinRoot(full, Path.GetFullPath(d.BaseRoot).TrimEnd(Path.DirectorySeparatorChar)) || PathSemantics.PathsEqual(full, Path.GetFullPath(d.BaseRoot)))
            .OrderByDescending(d => d.BaseRoot.Length).FirstOrDefault();
    }

    WebFolder FolderFor(string path, string kind, string reason)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return null;
        var owner = OwnerOf(path);
        if (owner == null) return null;
        var root = Path.GetFullPath(owner.BaseRoot).TrimEnd(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var relative = full.Length > root.Length ? Path.GetRelativePath(root, full).Replace(Path.DirectorySeparatorChar, '/') : "";
        var parent = Path.GetDirectoryName(relative.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        return new WebFolder
        {
            Base = owner.Name, Relative = relative, Name = relative.Length == 0 ? owner.Name : Path.GetFileName(full),
            Where = owner.Name + (parent.Length > 0 ? " › " + parent.Replace(Path.DirectorySeparatorChar, '›') : ""), Kind = kind, Reason = reason,
        };
    }

    string ResolveDestination(string baseName, string relative)
    {
        var owner = Catalog.Definitions().FirstOrDefault(d => d.PortableId != "{Inbox}" && BaseNaming.IsNamed(d, new[] { baseName }));
        if (owner == null) return null;
        var root = Path.GetFullPath(owner.BaseRoot).TrimEnd(Path.DirectorySeparatorChar);
        var parts = (relative ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or "..")) return null;
        var full = parts.Length == 0 ? root : Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        return (PathSemantics.PathsEqual(full, root) || PathSemantics.IsWithinRoot(full, root)) && Directory.Exists(full) && !LeavesRootThroughLink(root, full) ? full : null;
    }

    public async Task<IReadOnlyList<WebFolder>> SuggestDestinationsAsync(string name)
    {
        var file = InboxFileOrThrow(name);
        var result = new List<WebFolder>();
        void Add(WebFolder folder)
        {
            if (folder != null && !result.Any(r => r.Base == folder.Base && string.Equals(r.Relative, folder.Relative, StringComparison.OrdinalIgnoreCase))) result.Add(folder);
        }

        try
        {
            var task = Catalog.SuggestFoldersAsync(new[] { file });
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) == task)
                foreach (var s in task.Result)
                    Add(FolderFor(s.Folder, "parecido", "≈ " + s.Count + (s.Count == 1 ? " parecido" : " parecidos") + (s.Examples.Count > 0 ? ": " + string.Join(", ", s.Examples) : "")));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { PlatformServices.Log.Warn("Sugerencias de carpeta", ex); }

        foreach (var favorite in _context.Shared()?.FavoriteFolders ?? new List<string>()) Add(FolderFor(favorite, "favorita", ""));
        return result;
    }

    List<(string Path, string Base)> AllFolders()
    {
        if (DateTime.UtcNow - _folderCacheAt < TimeSpan.FromMinutes(1)) return _folderCache;
        var list = new List<(string, string)>();
        foreach (var definition in Catalog.Definitions().Where(d => d.PortableId != "{Inbox}" && Directory.Exists(d.BaseRoot)))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint, MaxRecursionDepth = 8 };
            try { foreach (var dir in Directory.EnumerateDirectories(definition.BaseRoot, "*", options)) list.Add((dir, definition.Name)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _folderCache = list;
        _folderCacheAt = DateTime.UtcNow;
        return list;
    }

    public IReadOnlyList<WebFolder> FindDestinations(string text)
    {
        var tokens = TermMatcher.Normalize(text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!AllowInbox || tokens.Length == 0) return new List<WebFolder>();
        var first = tokens[0];
        return AllFolders()
            .Select(e => new { e.Path, Key = TermMatcher.Normalize(e.Path), Leaf = TermMatcher.Normalize(Path.GetFileName(e.Path)) })
            .Where(e => tokens.All(t => e.Key.Contains(t)))
            .OrderBy(e => e.Leaf.StartsWith(first, StringComparison.Ordinal) ? 0 : e.Leaf.Contains(first) ? 1 : 2).ThenBy(e => e.Path.Length)
            .Select(e => FolderFor(e.Path, "", "")).Where(f => f != null).Take(30).ToList();
    }

    public async Task<string> MoveFromInboxAsync(string name, string baseName, string relativeFolder)
    {
        var file = InboxFileOrThrow(name);
        var folder = ResolveDestination(baseName, relativeFolder) ?? throw new InvalidOperationException("Esa carpeta ya no existe o no está en una base.");
        string target;
        try { target = FileOps.Move(file, folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("No se pudo mover: " + ex.Message); }
        await AfterChangeAsync(file, target, moved: true).ConfigureAwait(false);
        PlatformServices.Log.Info("Inbox → " + target);
        return "«" + name + "» movido a " + baseName + (string.IsNullOrEmpty(relativeFolder) ? "" : " › " + relativeFolder.Replace('/', '›'));
    }

    public async Task<string> RenameInInboxAsync(string name, string newNameWithoutExtension)
    {
        var file = InboxFileOrThrow(name);
        var clean = (newNameWithoutExtension ?? "").Trim().TrimEnd('.');
        if (clean.Length == 0) throw new InvalidOperationException("Escribe el nombre nuevo.");
        if (clean.Length > 200) throw new InvalidOperationException("El nombre es demasiado largo.");
        if (clean.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0) throw new InvalidOperationException("El nombre no puede llevar / ni \\");
        var target = Path.Combine(Path.GetDirectoryName(file), clean + Path.GetExtension(file)); // the extension stays: it says what the file is
        if (string.Equals(target, file, StringComparison.Ordinal)) throw new InvalidOperationException("El nombre no ha cambiado.");
        if (File.Exists(target)) throw new InvalidOperationException("Ya hay un «" + Path.GetFileName(target) + "» en el Inbox.");
        File.Move(file, target);
        await AfterChangeAsync(file, target, moved: true).ConfigureAwait(false);
        return "«" + name + "» ahora se llama «" + Path.GetFileName(target) + "»";
    }

    public async Task<string> RecycleFromInboxAsync(string name)
    {
        var file = InboxFileOrThrow(name);
        if (PlatformServices.RecycleBin?.Send(file) != true) throw new InvalidOperationException("No se pudo mandar a la papelera.");
        await AfterChangeAsync(file, file, moved: false).ConfigureAwait(false);
        return "«" + name + "» a la papelera";
    }

    /// <summary>
    /// The archive-by-date rule of the profile (Configuración › Reglas in the apps): its folder and subfolder, with this computer's paths. Null when there is none, or when it
    /// would file outside the bases (the same check the apps make).
    /// </summary>
    (string Folder, string Subfolder)? ArchiveSetting()
    {
        var shared = _context.Shared();
        var rules = shared?.Rules ?? _context.ExtraObject<RulesSettings>("Rules");
        if (rules == null || string.IsNullOrWhiteSpace(rules.ArchiveFolder)) return null;
        var folder = shared != null ? rules.ArchiveFolder : PathAlias.Resolve(rules.ArchiveFolder, _context.Machine.Roots); // the shared profile comes resolved
        if (RuleRunner.ArchiveProblem(folder, rules.ArchiveSubfolder, _context.Bases()) != null) return null;
        return (folder, rules.ArchiveSubfolder);
    }

    public string ArchiveByDateTarget => ArchiveSetting() is { } rule ? Path.Combine(RuleRunner.ArchiveRoot(rule.Folder, rule.Subfolder), "año", "mes") : null;

    public async Task<string> ArchiveFromInboxByDateAsync(string name)
    {
        var file = InboxFileOrThrow(name);
        var rule = ArchiveSetting() ?? throw new InvalidOperationException("No hay regla de archivar por fecha (Configuración › Reglas en Scrinium) o archivaría fuera de las bases.");
        var destination = RuleRunner.ArchiveDestination(rule.Folder, rule.Subfolder, file);
        Directory.CreateDirectory(destination);
        var target = FileOps.UniquePath(Path.Combine(destination, Path.GetFileName(file)), false);
        File.Move(file, target);
        await AfterChangeAsync(file, target, moved: true).ConfigureAwait(false);
        PlatformServices.Log.Info("Archivar por fecha desde la web: " + file + " → " + target);
        return "«" + name + "» archivado en " + Path.GetFileName(Path.GetDirectoryName(destination)) + "/" + Path.GetFileName(destination);
    }

    /// <summary>The relations, the reading positions and the index follow the file.</summary>
    async Task AfterChangeAsync(string from, string to, bool moved)
    {
        _context.Relations.Moved(new[] { (from, to) });
        _context.Positions.Moved(new[] { (from, to) });
        try { await Catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(from, to) }, moved).ConfigureAwait(false); }
        catch (Exception ex) { PlatformServices.Log.Warn("Índices tras mover", ex); }
    }
}
