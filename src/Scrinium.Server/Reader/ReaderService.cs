using System.Globalization;
using System.Net;
using System.Xml;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;

namespace Scrinium.Server.Reader;

/// <summary>
/// The feed reader of the server: it keeps the subscriptions, brings the feeds on its own every so often whether anybody is looking or not, and answers what the web asks. Addresses of feeds
/// may carry private tokens: the log names feeds by their title and never writes an address.
/// </summary>
sealed class ReaderService
{
    public const string IdPrefix = "reader:";
    public const int DefaultHours = 1;
    public const int MaxHours = 168;
    public const int MaxKeepMonths = 120;

    // A new subscription brings whatever its feed holds, sometimes years: only the last days come in unread
    const int UnreadDaysOnImport = 7;
    const int DormantDays = 90;
    const int ConcurrentHosts = 6;
    static readonly TimeSpan GapBetweenRequestsToAHost = TimeSpan.FromSeconds(2);
    static readonly TimeSpan MaxWait = TimeSpan.FromHours(24);
    static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    static readonly TimeSpan FullRetryWait = TimeSpan.FromHours(1);
    static readonly TimeSpan CleanupEvery = TimeSpan.FromDays(1);

    readonly ServerContext _context;
    readonly Lazy<ReaderStore> _store;
    readonly FeedReader _reader;
    readonly SemaphoreSlim _wake = new(0);
    readonly SemaphoreSlim _fullWake = new(0);
    int _refreshing;
    long _lastRefresh;
    long _lastCleanup;

    // The address comes from a third party's feed: the server must not reach the local network on its behalf
    internal Func<string, CancellationToken, Task<string>> FetchArticle = (link, ct) => new FullArticleFetcher(SafeWeb.Client).FetchAsync(link, ct);

    public ReaderService(ServerContext context)
    {
        _context = context;
        _store = new Lazy<ReaderStore>(() => new ReaderStore(Path.Combine(context.DataDir, "reader.db")));
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; Scrinium feed reader)");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.8, */*;q=0.5");
        _reader = new FeedReader(http);
        Work = new ReaderWork(context, this);
    }

    public ReaderWork Work { get; }
    public bool HasDatabase => _store.IsValueCreated || File.Exists(Path.Combine(_context.DataDir, "reader.db"));

    public ReaderStore Store => _store.Value;
    public bool HasFeeds => HasDatabase && Store.FeedCount() > 0;
    public bool Refreshing => Volatile.Read(ref _refreshing) != 0;
    public long LastRefresh => Interlocked.Read(ref _lastRefresh);
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static bool IsReaderId(string id) => id != null && id.StartsWith(IdPrefix, StringComparison.Ordinal);

    public static bool TryReadId(string text, out long id)
    {
        id = 0;
        if (string.IsNullOrEmpty(text)) return false;
        if (text.StartsWith(IdPrefix, StringComparison.Ordinal)) text = text.Substring(IdPrefix.Length);
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    // ---- settings ----

    public int Hours
    {
        get => int.TryParse(Store.Setting("refresh-hours"), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) && hours >= 1 ? Math.Min(hours, MaxHours) : DefaultHours;
        set
        {
            var hours = Math.Clamp(value, 1, MaxHours);
            Store.SetSetting("refresh-hours", hours.ToString(CultureInfo.InvariantCulture));
            Store.CapNextCheck(Now + (long)TimeSpan.FromHours(hours).TotalMilliseconds);
        }
    }

    /// <summary>How long read articles are kept, in months; 0 for as long as they are not deleted by hand.</summary>
    public int KeepMonths
    {
        get => int.TryParse(Store.Setting("keep-months"), NumberStyles.None, CultureInfo.InvariantCulture, out var months) ? Math.Clamp(months, 0, MaxKeepMonths) : 0;
        set => Store.SetSetting("keep-months", Math.Clamp(value, 0, MaxKeepMonths).ToString(CultureInfo.InvariantCulture));
    }

    public IReadOnlyList<PdfProfile> Profiles() => PdfProfile.Defaults();

    /// <summary>The page format of the PDFs.</summary>
    public PdfProfile Profile() => Profiles().FirstOrDefault(p => p.Name == Store.Setting("pdf-profile")) ?? Profiles()[0];

    // ---- what a job or the web reads ----

    /// <summary>An article as the summary and the translation take it: the whole article when it was downloaded.</summary>
    public FeedEntry Entry(string id) => TryReadId(id, out var number) && Store.Entry(number) is { } entry ? ToFeedEntry(entry) : null;

    public static FeedEntry ToFeedEntry(ReaderEntry entry, bool translated = false)
    {
        var useTranslation = translated && entry.Translation != null;
        return new FeedEntry(IdPrefix + entry.Id.ToString(CultureInfo.InvariantCulture), useTranslation && !string.IsNullOrEmpty(entry.TranslationTitle) ? entry.TranslationTitle : entry.Title, entry.Link,
            entry.Published is long at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null, entry.Author, useTranslation ? entry.Translation : entry.FullContent ?? entry.Content, entry.FeedTitle);
    }

    public async Task FullArticleAsync(long id, bool full, CancellationToken ct)
    {
        var entry = Store.Entry(id) ?? throw new InvalidOperationException("El artículo ya no está.");
        if (!full) { Store.SetFullContent(id, null); Store.StopAutoFull(id); return; }
        if (entry.FullContent != null) return;
        if (string.IsNullOrEmpty(entry.Link)) throw new InvalidOperationException("Este artículo no tiene dirección.");
        var html = await FetchArticle(entry.Link, ct).ConfigureAwait(false);
        Store.SetFullContent(id, html);
    }

    /// <summary>Whether this article should be downloaded on its own, now that it is being read.</summary>
    public static bool WantsFull(ReaderEntry entry) =>
        entry.AlwaysFull && entry.FullContent == null && entry.Translation == null && entry.FullTries < ReaderStore.MaxFullTries && !string.IsNullOrEmpty(entry.Link) && !ReaderApi.IsVideo(entry);

    /// <summary>Downloads an article of a feed that wants them whole. A failure leaves it with what the feed brings, and is counted so a page that never answers is not tried for ever.</summary>
    public async Task<bool> AutoFullAsync(long id, string title, string link, CancellationToken ct)
    {
        try
        {
            var html = await FetchArticle(link, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(html)) throw new InvalidDataException("La página no trae texto.");
            return Store.SaveAutoFull(id, html);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Store.AutoFullFailed(id, Now + (long)FullRetryWait.TotalMilliseconds);
            PlatformServices.Log.Warn("Lector: no se pudo bajar entero «" + title + "»: " + Describe(ex));
            return false;
        }
    }

    /// <summary>One article of the feeds that want them whole; false when none is waiting.</summary>
    internal async Task<bool> RunNextAutoFullAsync(CancellationToken ct)
    {
        if (Store.NextAutoFull(Now) is not { } next) return false;
        await AutoFullAsync(next.Id, next.Title, next.Link, ct).ConfigureAwait(false);
        return true;
    }

    public void WakeFull()
    {
        if (_fullWake.CurrentCount == 0) _fullWake.Release();
    }

    async Task AutoFullLaneAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                while (HasDatabase && await RunNextAutoFullAsync(ct).ConfigureAwait(false)) await Task.Delay(GapBetweenRequestsToAHost, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Lector: falló la bajada de artículos completos", ex); }
            try { await _fullWake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    // ---- the clean-up ----

    static long MonthsAgo(int months) => DateTimeOffset.UtcNow.AddMonths(-months).ToUnixTimeMilliseconds();

    public int CountOld(int months) => Store.CountRemovable(MonthsAgo(months));

    /// <summary>Asked for by hand: the disk also gets the space back.</summary>
    public int DeleteOld(int months)
    {
        var deleted = Store.DeleteRemovable(MonthsAgo(months));
        PlatformServices.Log.Info("Lector: borrados " + deleted + " artículos leídos de más de " + months + " meses");
        if (deleted > 0)
        {
            try { Store.Compact(); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) { PlatformServices.Log.Warn("Lector: no se pudo compactar la base de datos", ex); }
        }
        return deleted;
    }

    /// <summary>With a period set, once a day. It does not compact: the file reuses the space, and the next articles fill it.</summary>
    internal int CleanUpIfDue()
    {
        var months = KeepMonths;
        if (months == 0 || Now - Interlocked.Read(ref _lastCleanup) < (long)CleanupEvery.TotalMilliseconds) return 0;
        Interlocked.Exchange(ref _lastCleanup, Now);
        var deleted = Store.DeleteRemovable(MonthsAgo(months));
        if (deleted > 0) PlatformServices.Log.Info("Lector: limpieza: borrados " + deleted + " artículos leídos de más de " + months + " meses");
        return deleted;
    }

    // ---- subscriptions ----

    public sealed record ImportResult(int Added, int AlreadyThere, int Folders);

    /// <summary>Adds what is not there yet; nothing is removed or moved. A feed that appears twice stays in the first folder it is seen in.</summary>
    public ImportResult Import(IReadOnlyList<OpmlFeed> feeds)
    {
        var foldersBefore = Store.Folders().Count;
        int added = 0, already = 0;
        foreach (var feed in feeds)
        {
            if (Store.AddFeed(feed.Url, feed.Title, feed.HtmlUrl, Store.FolderId(feed.Folder), Now) != null) added++;
            else already++;
        }
        PlatformServices.Log.Info("Lector: importado un OPML con " + feeds.Count + " feeds (" + added + " nuevos)");
        Wake();
        return new ImportResult(added, already, Store.Folders().Count - foldersBefore);
    }

    public string Export()
    {
        var feeds = Store.Feeds().Select(f => new OpmlFeed { Title = f.Title.Length > 0 ? f.Title : f.Url, Url = f.Url, HtmlUrl = f.HtmlUrl, Folder = f.FolderName });
        return OpmlFile.Write(feeds, "Feeds de Scrinium");
    }

    public void Wake()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    // ---- bringing the feeds ----

    public Task RunAsync(CancellationToken ct) => Task.WhenAll(PollAsync(ct), AutoFullLaneAsync(ct), SearchLaneAsync(ct), Work.RunAsync(ct));

    // The search by words is kept up to date apart: the first time goes through everything there is, a hundred at a time so the web and the feeds can write in between
    async Task SearchLaneAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                while (HasDatabase && await Task.Run(() => Store.IndexForSearch(100), ct).ConfigureAwait(false) > 0) await Task.Delay(200, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Lector: falló la preparación de la búsqueda", ex); }
            try { await Task.Delay(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    async Task PollAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (HasDatabase)
                {
                    await RefreshDueAsync(ct).ConfigureAwait(false);
                    CleanUpIfDue();
                    WakeFull();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Lector: falló la actualización", ex); }
            try { await _wake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Reads the feeds whose turn has come, one at a time per site and a few sites at once: many of them live on the same host (Feedburner, Blogger, Reddit), which rate-limits.</summary>
    public async Task RefreshDueAsync(CancellationToken ct)
    {
        var due = Store.DueFeeds(Now);
        if (due.Count == 0) return;
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return;
        try
        {
            var added = 0;
            var hours = Hours;
            using var slots = new SemaphoreSlim(ConcurrentHosts);
            var hosts = due.GroupBy(f => Uri.TryCreate(f.Url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : "");
            await Task.WhenAll(hosts.Select(async group =>
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var first = true;
                    foreach (var feed in group)
                    {
                        if (!first) await Task.Delay(GapBetweenRequestsToAHost, ct).ConfigureAwait(false);
                        first = false;
                        Interlocked.Add(ref added, await ReadOneAsync(feed, hours, ct).ConfigureAwait(false));
                    }
                }
                finally { slots.Release(); }
            })).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastRefresh, Now);
            PlatformServices.Log.Info("Lector: " + due.Count + " feeds leídos, " + added + " artículos nuevos");
        }
        finally { Volatile.Write(ref _refreshing, 0); }
    }

    async Task<int> ReadOneAsync(ReaderFeed feed, int hours, CancellationToken ct)
    {
        var now = Now;
        var name = feed.Title.Length > 0 ? feed.Title : "(sin título)";
        try
        {
            var fetch = await _reader.FetchAsync(feed.Url, name, feed.ETag, feed.LastModified, ct).ConfigureAwait(false);
            if (fetch.NotModified) { Store.FeedUnchanged(feed.Id, now, NextCheck(feed, hours, now)); return 0; }
            if (fetch.Throttled)
            {
                var count = feed.FailCount + 1;
                var wait = fetch.RetryAfter is { } asked && asked > TimeSpan.Zero ? Min(asked, MaxWait) : Backoff(hours, count);
                Store.FeedFailed(feed.Id, "El sitio pide esperar; se volverá a intentar.", count, now, now + (long)Jitter(wait).TotalMilliseconds);
                return 0;
            }
            var readBefore = feed.LastSuccess == null ? now - (long)TimeSpan.FromDays(UnreadDaysOnImport).TotalMilliseconds : (long?)null;
            return Store.SaveFetch(feed, fetch, now, NextCheck(feed, hours, now), readBefore);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or XmlException or TaskCanceledException or InvalidOperationException or IOException or UriFormatException)
        {
            var count = feed.FailCount + 1;
            var message = Describe(ex);
            Store.FeedFailed(feed.Id, message, count, now, now + (long)Jitter(Backoff(hours, count)).TotalMilliseconds);
            PlatformServices.Log.Warn("Lector: «" + name + "»: " + message);
            return 0;
        }
    }

    // HttpClient's messages may quote the address, which may carry a token: only what we say ourselves reaches the log and the page
    static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } code } => "El sitio respondió " + (int)code + ".",
        HttpRequestException => "No se pudo conectar con el sitio.",
        TaskCanceledException => "El sitio tarda demasiado en responder.",
        XmlException => "Lo que devuelve no es un feed válido.",
        InvalidDataException => ex.Message,
        _ => "No se pudo leer el feed.",
    };

    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    static TimeSpan Backoff(int hours, int failures) => Min(TimeSpan.FromHours(hours * Math.Pow(2, Math.Min(failures, 8))), MaxWait);

    // So feeds imported together do not all come due in the same minute for ever
    static TimeSpan Jitter(TimeSpan wait) => wait * (0.9 + Random.Shared.NextDouble() * 0.2);

    // A feed quiet for months is read once a day at most, whatever the period
    static long NextCheck(ReaderFeed feed, int hours, long now)
    {
        var dormant = feed.NewestAt is long newest && now - newest > (long)TimeSpan.FromDays(DormantDays).TotalMilliseconds;
        var wait = TimeSpan.FromHours(dormant ? Math.Max(hours, 24) : hours);
        return now + (long)Jitter(wait).TotalMilliseconds;
    }

    public static string When(long? at) => at is long value ? DateTimeOffset.FromUnixTimeMilliseconds(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
}
