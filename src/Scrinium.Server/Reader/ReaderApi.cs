using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using Scrinium.Core;
using Scrinium.Feeds;
using Scrinium.Remote;

namespace Scrinium.Server.Reader;

/// <summary>The web's view of the reader: everything under /api/v1/reader. The session and the anti-forgery header are checked before it gets here.</summary>
sealed class ReaderApi
{
    const string Base = "/api/v1/reader";
    const int MinimumTextToSummarize = 200; // FeedSummarizer's limit
    const int ListedWork = 60;

    readonly ReaderService _reader;
    readonly string _markdownCss;
    readonly ServerContext _context;

    public ReaderApi(ServerContext context, string markdownCss)
    {
        _context = context;
        _reader = context.Reader;
        _markdownCss = markdownCss;
    }

    public async Task<HttpResponse> HandleAsync(HttpRequest request)
    {
        var path = request.Path.Length >= Base.Length ? request.Path.Substring(Base.Length) : "";
        try
        {
            if (request.Method == "GET")
                return path switch
                {
                    "/state" => State(),
                    "/entries" => Entries(request),
                    "/article" => Article(request),
                    "/frame" => Frame(request),
                    "/export" => Export(),
                    "/work" => WorkList(),
                    _ => HttpResponse.Error(404, "No encontrado."),
                };
            if (request.Method != "POST") return HttpResponse.Error(405, "Método no permitido.");
            if (path == "/import") return Import(request);

            using var body = JsonDocument.Parse(string.IsNullOrEmpty(request.Body) ? "{}" : request.Body);
            var json = body.RootElement;
            switch (path)
            {
                case "/read":
                    _reader.Store.MarkRead(Ids(json), Flag(json, "read", true));
                    return Ok();
                case "/read-all":
                    return HttpResponse.Json(new { marked = _reader.Store.MarkAllRead(Query(Text(json, "view"), Text(json, "feed"), Text(json, "folder")), Number(json, "upTo") ?? long.MaxValue) });
                case "/save-html":
                    return SaveHtml(json);
                case "/favorite":
                    if (Number(json, "id") is not long favorite) return HttpResponse.Error(400, "Falta el artículo.");
                    _reader.Store.SetFavorite(favorite, Flag(json, "on", true));
                    return Ok();
                case "/css":
                    return SetCss(json);
                case "/view":
                    if (Number(json, "id") is not long viewed) return HttpResponse.Error(400, "Falta el artículo.");
                    _reader.Store.SetShowTranslated(viewed, Flag(json, "translated", true));
                    return Ok();
                case "/work":
                    if (!CanWork) return HttpResponse.Error(403, "Este trabajo escribe en el Inbox: está desactivado en este servidor.");
                    if (Number(json, "id") is not long asked) return HttpResponse.Error(400, "Falta el artículo.");
                    _reader.Work.Add(asked, Text(json, "kind"));
                    return Ok();
                case "/work/retry":
                    if (Number(json, "id") is not long retried) return HttpResponse.Error(400, "Falta el trabajo.");
                    _reader.Store.RetryWork(retried);
                    _reader.Work.Wake();
                    return Ok();
                case "/work/forget":
                    if (Number(json, "id") is not long forgotten) return HttpResponse.Error(400, "Falta el trabajo.");
                    _reader.Store.ForgetWork(forgotten);
                    return Ok();
                case "/work/forget-all":
                    return HttpResponse.Json(new { count = _reader.Store.ForgetAllWork() });
                case "/full":
                    if (Number(json, "id") is not long article) return HttpResponse.Error(400, "Falta el artículo.");
                    await _reader.FullArticleAsync(article, Flag(json, "full", true), CancellationToken.None).ConfigureAwait(false);
                    return Ok();
                case "/full-auto":
                    if (Number(json, "id") is not long opened || _reader.Store.Entry(opened) is not { } wanted) return HttpResponse.Error(400, "Falta el artículo.");
                    return HttpResponse.Json(new { full = ReaderService.WantsFull(wanted) && await _reader.AutoFullAsync(opened, wanted.Title, wanted.Link, CancellationToken.None).ConfigureAwait(false) });
                case "/cleanup":
                    if (Number(json, "months") is not long months || months < 1 || months > ReaderService.MaxKeepMonths) return HttpResponse.Error(400, "Di cuántos meses conservar: de 1 a " + ReaderService.MaxKeepMonths + ".");
                    return HttpResponse.Json(Flag(json, "preview", false) ? new { count = _reader.CountOld((int)months) } : new { count = _reader.DeleteOld((int)months) });
                case "/settings":
                    var pageFormat = Text(json, "pdfProfile");
                    if (pageFormat.Length > 0)
                    {
                        if (!_reader.Profiles().Any(p => p.Name == pageFormat)) return HttpResponse.Error(400, "Ese formato de página no existe.");
                        _reader.Store.SetSetting("pdf-profile", pageFormat);
                    }
                    if (json.TryGetProperty("hours", out _))
                    {
                        if (Number(json, "hours") is not long hours || hours < 1 || hours > ReaderService.MaxHours) return HttpResponse.Error(400, "La frecuencia va de 1 a " + ReaderService.MaxHours + " horas.");
                        _reader.Hours = (int)hours;
                    }
                    if (json.TryGetProperty("keepMonths", out _))
                    {
                        if (Number(json, "keepMonths") is not long keep || keep < 0 || keep > ReaderService.MaxKeepMonths) return HttpResponse.Error(400, "Los meses van de 0 a " + ReaderService.MaxKeepMonths + ".");
                        _reader.KeepMonths = (int)keep;
                    }
                    return Ok();
                case "/refresh":
                    _reader.Store.BringForward(Number(json, "feed"), 0);
                    _reader.Wake();
                    return Ok();
                case "/feed/add":
                    return AddFeed(json);
                case "/feed/edit":
                    return EditFeed(json);
                case "/feed/options":
                    return FeedOptions(json);
                case "/feed/delete":
                    if (Number(json, "id") is not long deleted) return HttpResponse.Error(400, "Falta el feed.");
                    _reader.Store.DeleteFeed(deleted);
                    return Ok();
                case "/folder/rename":
                    if (Number(json, "id") is not long renamed || Text(json, "name").Trim().Length == 0) return HttpResponse.Error(400, "Falta el nombre.");
                    return _reader.Store.RenameFolder(renamed, Text(json, "name")) ? Ok() : HttpResponse.Error(400, "Ya hay una carpeta con ese nombre.");
                case "/folder/delete":
                    if (Number(json, "id") is not long folder) return HttpResponse.Error(400, "Falta la carpeta.");
                    _reader.Store.DeleteFolder(folder);
                    return Ok();
            }
            return HttpResponse.Error(404, "No encontrado.");
        }
        catch (JsonException) { return HttpResponse.Error(400, "Petición no válida."); }
        catch (InvalidOperationException ex) { return HttpResponse.Error(400, ex.Message); }
        catch (HttpRequestException ex) { return HttpResponse.Error(502, "No se pudo descargar el artículo: " + ex.Message); }
        catch (TaskCanceledException) { return HttpResponse.Error(504, "La página del artículo tarda demasiado en responder."); }
    }

    bool CanWork => _context.Machine.Web?.AllowInbox == true;

    static HttpResponse Ok() => HttpResponse.Json(new { ok = true });
    static string Text(JsonElement json, string key) => json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    static bool Flag(JsonElement json, string key, bool fallback) => json.TryGetProperty(key, out var value) ? value.ValueKind == JsonValueKind.True : fallback;
    static long? Number(JsonElement json, string key) => json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
    static IEnumerable<long> Ids(JsonElement json) => json.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array
        ? ids.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt64()).Take(1000).ToList() : new List<long>();
    static long? ParseLong(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    static ReaderQuery Query(string view, string feed, string folder) => new()
    {
        View = view is "favorites" or "all" ? view : "unread", FeedId = ParseLong(feed), FolderId = ParseLong(folder),
    };

    HttpResponse State()
    {
        var store = _reader.Store;
        var feeds = store.Feeds();
        var (unread, favorites) = store.Counts();
        object Feed(ReaderFeed f) => new
        {
            id = f.Id, title = f.Title.Length > 0 ? f.Title : "(sin título)", unread = f.Unread, error = f.Error, folderId = f.FolderId,
            lastSuccess = ReaderService.When(f.LastSuccess), lastCheck = ReaderService.When(f.LastCheck), newest = ReaderService.When(f.NewestAt), alwaysFull = f.AlwaysFull, css = f.Css, paused = f.Paused,
        };
        var folders = store.Folders().Select(d =>
        {
            var inside = feeds.Where(f => f.FolderId == d.Id).ToList();
            return new { id = d.Id, name = d.Name, unread = inside.Sum(f => f.Unread), feeds = inside.Select(Feed).ToList() };
        }).ToList();
        return HttpResponse.Json(new
        {
            unread, favorites, folders, loose = feeds.Where(f => f.FolderId == null).Select(Feed).ToList(),
            feedCount = feeds.Count, failing = feeds.Count(f => f.Error.Length > 0 && !f.Paused), hours = _reader.Hours, refreshing = _reader.Refreshing,
            lastRefresh = ReaderService.When(_reader.LastRefresh > 0 ? _reader.LastRefresh : feeds.Select(f => f.LastCheck).Max()),
            css = _context.Styles.CssChoices(),
            canWork = CanWork, canPdf = CanWork && _reader.Work.BrowserPath() != null, activeWork = store.ActiveWorkCount(), aiWaiting = _reader.Work.AiWaiting,
            pdfProfile = _reader.Profile().Name, pdfProfiles = _reader.Profiles().Select(p => p.Name).ToList(),
            keepMonths = _reader.KeepMonths, articles = store.EntryCount(), databaseBytes = DatabaseBytes(),
        });
    }

    // With its journal: what was written lately may still be there
    long DatabaseBytes() => new[] { "reader.db", "reader.db-wal" }.Select(name => new FileInfo(Path.Combine(_context.DataDir, name))).Where(file => file.Exists).Sum(file => file.Length);

    static object Item(ReaderEntry e) => new
    {
        id = e.Id, feedId = e.FeedId, feed = e.FeedTitle, title = e.Title, published = ReaderService.When(e.Published), read = e.Read, favorite = e.Favorite, sortAt = e.SortAt,
    };

    HttpResponse Entries(HttpRequest request)
    {
        var query = Query(request.Q("view"), request.Q("feed"), request.Q("folder"));
        query.Max = int.TryParse(request.Q("max"), out var max) ? Math.Clamp(max, 1, 500) : 100;
        var after = request.Q("after").Split(':');
        if (after.Length == 2 && ParseLong(after[0]) is long at && ParseLong(after[1]) is long id) query.After = (at, id);
        var typed = request.Q("q").Trim();
        if (typed.Length > 0) return Search(query, typed);
        var (entries, total) = _reader.Store.Entries(query);
        return HttpResponse.Json(new { total, entries = entries.Select(Item).ToList() });
    }

    // By words, over everything the reader keeps (the whole article, a video's words, the summary and the translation too), the newest first
    HttpResponse Search(ReaderQuery query, string typed)
    {
        if (typed.Length > ReaderSearch.MaxLength) return HttpResponse.Error(400, "La búsqueda es demasiado larga.");
        query.View = "all";
        query.Match = ReaderSearch.Expression(typed);
        if (query.Match == null) return HttpResponse.Json(new { total = 0, entries = Array.Empty<object>(), preparing = 0 });
        var preparing = _reader.Store.IndexForSearch(100); // what has just arrived or has just been transcribed is found at once
        var (entries, total) = _reader.Store.Entries(query);
        var snippets = _reader.Store.SearchSnippets(query.Match, entries.Select(e => e.Id));
        return HttpResponse.Json(new
        {
            total, preparing,
            entries = entries.Select(e => new
            {
                id = e.Id, feedId = e.FeedId, feed = e.FeedTitle, title = e.Title, published = ReaderService.When(e.Published), read = e.Read, favorite = e.Favorite, sortAt = e.SortAt,
                video = IsVideo(e), snippet = snippets.GetValueOrDefault(e.Id, ""),
            }).ToList(),
        });
    }

    HttpResponse Article(HttpRequest request)
    {
        if (!ReaderService.TryReadId(request.Q("id"), out var id) || _reader.Store.Entry(id) is not { } entry) return HttpResponse.Error(404, "El artículo ya no está.");
        var text = FeedSummaryPrompt.ToPlainText(entry.FullContent ?? entry.Content).Length;
        var video = IsVideo(entry);
        return HttpResponse.Json(new
        {
            id = entry.Id, feedId = entry.FeedId, feedCss = entry.FeedCss, alwaysFull = entry.AlwaysFull, wantFull = ReaderService.WantsFull(entry), jobId = ReaderService.IdPrefix + entry.Id.ToString(CultureInfo.InvariantCulture), title = entry.Title, feed = entry.FeedTitle, author = entry.Author,
            link = entry.Link, published = ReaderService.When(entry.Published), read = entry.Read, favorite = entry.Favorite, css = entry.Css, full = entry.FullContent != null,
            video, videoId = video ? Scrinium.Audio.YouTubeMedia.VideoId(entry.Link) : null, transcribed = video && entry.FullContent != null, canFull = !video && !string.IsNullOrEmpty(entry.Link), enoughText = text >= MinimumTextToSummarize, hasText = text > 0,
            hasSummary = entry.Summary != null, hasTranslation = entry.Translation != null, showTranslated = entry.ShowTranslated && entry.Translation != null,
            work = _reader.Store.WorkOf(entry.Id).Select(WorkView).ToList(),
        });
    }

    // A video has no page text worth downloading, and a summary of its description would pass for a summary of the video
    internal static bool IsVideo(ReaderEntry entry) => entry.FeedUrl.Contains("youtube.com/feeds/", StringComparison.OrdinalIgnoreCase);

    static object WorkView(WorkItem w) => new { id = w.Id, entryId = w.EntryId, title = w.EntryTitle, kind = w.Kind, state = w.State, error = w.Error, result = w.Result, attempts = w.Attempts };

    HttpResponse WorkList() => HttpResponse.Json(new { aiWaiting = _reader.Work.AiWaiting, active = _reader.Store.ActiveWorkCount(), items = _reader.Store.Works(ListedWork).Select(WorkView).ToList() });

    HttpResponse Frame(HttpRequest request)
    {
        if (!ReaderService.TryReadId(request.Q("id"), out var id) || _reader.Store.Entry(id) is not { } stored) return HttpResponse.Error(404, "El artículo ya no está.");
        var entry = ReaderService.ToFeedEntry(stored, stored.ShowTranslated);
        string html = null;
        if (request.Q("summary") == "1")
        {
            if (stored.Summary == null) return HttpResponse.Error(404, "Este artículo no tiene resumen.");
            html = MarkdownView.ToPage(stored.Summary, "Resumen de «" + stored.Title + "»", (string.IsNullOrWhiteSpace(_markdownCss) ? MarkdownView.DefaultCss : _markdownCss) + ArticleStyles.ColumnCss + ArticleStyles.WebScaleCss + ArticleStyles.DarkCss);
        }
        // Cleaned, framed without scripts and under a policy of images and styles only: three layers for third-party HTML
        html ??= ArticleHtmlBuilder.Build(entry.WithContent(FullArticleFetcher.Sanitize(entry.ContentHtml ?? "", entry.Link ?? "")), _context.Styles.ArticleCss(stored.EffectiveCss), null);
        var frame = new HttpResponse { ContentType = "text/html; charset=utf-8", Body = Encoding.UTF8.GetBytes(html) };
        frame.Headers["Content-Security-Policy"] = "default-src 'none'; img-src * data: blob:; style-src 'unsafe-inline'; font-src *; media-src *; frame-ancestors 'self'";
        return frame;
    }

    /// <summary>
    /// The article as it is being read (translated or not, full or not, with its style) as an HTML page in the Inbox, as «Favorito» does in the apps: quick,
    /// so it is done here and not queued like a PDF. Its address goes under the title, so a summary of it later finds where it came from.
    /// </summary>
    HttpResponse SaveHtml(JsonElement json)
    {
        if (!CanWork) return HttpResponse.Error(403, "Guardar escribe en el Inbox: está desactivado en este servidor.");
        if (Number(json, "id") is not long id || _reader.Store.Entry(id) is not { } stored) return HttpResponse.Error(404, "El artículo ya no está.");
        var translated = stored.ShowTranslated && stored.Translation != null;
        var entry = ReaderService.ToFeedEntry(stored, translated);
        var html = ArticleHtmlBuilder.Build(entry.WithContent(FullArticleFetcher.Sanitize(entry.ContentHtml ?? "", entry.Link ?? "")), _context.Styles.ArticleCss(stored.EffectiveCss), null);
        var name = Scrinium.Search.FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(entry));
        if (name.Length > ReaderWork.MaxFileNameChars) name = name.Substring(0, ReaderWork.MaxFileNameChars).TrimEnd();
        Directory.CreateDirectory(_context.InboxPath);
        // Written aside and moved in one step: the Inbox is often a synced folder, and its rules must not see half a page (a «~» name is skipped)
        var staging = Path.Combine(_context.InboxPath, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(staging, html, new UTF8Encoding(false));
        var target = FileOps.UniquePath(Path.Combine(_context.InboxPath, name + (translated ? "_ES" : "") + ".html"), false);
        File.Move(staging, target);
        _context.Created(target);
        _ = Task.Run(async () =>
        {
            try { await _context.Catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(target, target) }, false).ConfigureAwait(false); }
            catch (Exception ex) { Scrinium.Core.Platform.PlatformServices.Log.Warn("Índice tras crear " + target, ex); }
        });
        Scrinium.Core.Platform.PlatformServices.Log.Info("Lector: «" + stored.Title + "» guardado como HTML en el Inbox: " + Path.GetFileName(target));
        return HttpResponse.Json(new { file = Path.GetFileName(target) });
    }

    HttpResponse SetCss(JsonElement json)
    {
        if (Number(json, "id") is not long id) return HttpResponse.Error(400, "Falta el artículo.");
        var css = Text(json, "css");
        if (css.Length > 0 && !_context.Styles.CssChoices().Contains(css, StringComparer.OrdinalIgnoreCase)) return HttpResponse.Error(400, "Ese estilo no existe.");
        _reader.Store.SetCss(id, css);
        return Ok();
    }

    HttpResponse FeedOptions(JsonElement json)
    {
        if (Number(json, "id") is not long id || _reader.Store.Feed(id) == null) return HttpResponse.Error(400, "Ese feed ya no está.");
        var css = json.TryGetProperty("css", out _) ? Text(json, "css") : null;
        if (!string.IsNullOrEmpty(css) && !_context.Styles.CssChoices().Contains(css, StringComparer.OrdinalIgnoreCase)) return HttpResponse.Error(400, "Ese estilo no existe.");
        _reader.Store.SetFeedOptions(id, json.TryGetProperty("alwaysFull", out _) ? Flag(json, "alwaysFull", false) : null, css);
        if (json.TryGetProperty("paused", out _))
        {
            _reader.Store.SetFeedPaused(id, Flag(json, "paused", false));
            _reader.Wake();
        }
        _reader.WakeFull();
        return Ok();
    }

    HttpResponse Import(HttpRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Body)) return HttpResponse.Error(400, "No llega ningún OPML (o es demasiado grande).");
        IReadOnlyList<OpmlFeed> feeds;
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(request.Body));
            feeds = OpmlFile.Read(stream);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException) { return HttpResponse.Error(400, "El archivo no es un OPML válido."); }
        if (feeds.Count == 0) return HttpResponse.Error(400, "El OPML no tiene ningún feed.");
        var result = _reader.Import(feeds);
        return HttpResponse.Json(new { added = result.Added, already = result.AlreadyThere, folders = result.Folders });
    }

    HttpResponse Export()
    {
        var response = new HttpResponse { ContentType = "text/x-opml; charset=utf-8", Body = Encoding.UTF8.GetBytes(_reader.Export()) };
        response.Headers["Content-Disposition"] = "attachment; filename=\"Scrinium feeds " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".opml\"";
        return response;
    }

    HttpResponse AddFeed(JsonElement json)
    {
        var url = Text(json, "url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return HttpResponse.Error(400, "La dirección tiene que ser http o https.");
        var id = _reader.Store.AddFeed(url, Text(json, "title").Trim(), "", _reader.Store.FolderId(Text(json, "folder")), 0);
        if (id == null) return HttpResponse.Error(400, "Ese feed ya está en la lista.");
        _reader.Wake();
        return HttpResponse.Json(new { id });
    }

    HttpResponse EditFeed(JsonElement json)
    {
        if (Number(json, "id") is not long id || _reader.Store.Feed(id) == null) return HttpResponse.Error(400, "Ese feed ya no está.");
        var title = Text(json, "title").Trim();
        if (title.Length == 0) return HttpResponse.Error(400, "Falta el nombre.");
        _reader.Store.EditFeed(id, title, _reader.Store.FolderId(Text(json, "folder")));
        return Ok();
    }
}
