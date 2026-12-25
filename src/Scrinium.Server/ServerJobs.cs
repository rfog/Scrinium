using Scrinium.Core;
using Scrinium.Remote;

namespace Scrinium.Server;

/// <summary>The web's view of the jobs: the document jobs of the core (<see cref="DocumentJobs"/>) shown as <see cref="WebJob"/>s.</summary>
sealed partial class ServerBackend : IJobBackend, IReaderBackend, IPodcastBackend, ISemanticBackend
{
    public Task<HttpResponse> HandleReaderAsync(HttpRequest request) => new Reader.ReaderApi(_context, MarkdownCss()).HandleAsync(request);

    // The audio of a video is written to the server's folder: the same permission as the work that writes to the Inbox
    public Task<HttpResponse> HandlePodcastsAsync(HttpRequest request) => new Podcasts.PodcastApi(_context, AllowInbox).HandleAsync(request);

    /// <summary>
    /// What goes into the index of meaning of «Preguntar», and how it is going. Every base of the server is offered (not only the published ones: what is asked is answered with
    /// excerpts, and the files themselves only open from a published base). A base must be indexed: its text is the one its index holds.
    /// </summary>
    public Task<HttpResponse> HandleSemanticAsync(HttpRequest request)
    {
        if (request.Path == Core.Projects.MeaningQuestion.Path) return SearchByMeaningAsync(request);
        var semantic = _context.Semantic;
        if (request.Method == "GET")
        {
            return Task.FromResult(HttpResponse.Json(new { status = semantic.Status(), available = semantic.Plan(), reader = _context.Reader.HasFeeds }));
        }
        if (request.Method != "POST" || !request.Path.EndsWith("/settings", StringComparison.Ordinal)) return Task.FromResult(HttpResponse.Error(405, "Método no permitido."));
        try
        {
            using var body = System.Text.Json.JsonDocument.Parse(string.IsNullOrEmpty(request.Body) ? "{}" : request.Body);
            var json = body.RootElement;
            var known = new HashSet<string>(_context.Catalog.Definitions().Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
            if (json.TryGetProperty("bases", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var chosen = list.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()).Where(known.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (semantic.Refuse(chosen) is { } why) return Task.FromResult(HttpResponse.Error(400, why));
                semantic.Bases = chosen;
            }
            if (json.TryGetProperty("inbox", out var inbox) && inbox.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False) semantic.Inbox = inbox.GetBoolean();
            if (json.TryGetProperty("reader", out var reader) && reader.ValueKind == System.Text.Json.JsonValueKind.String) semantic.Reader = reader.GetString();
            semantic.Changed();
            return Task.FromResult(HttpResponse.Json(new { status = semantic.Status() }));
        }
        catch (System.Text.Json.JsonException) { return Task.FromResult(HttpResponse.Error(400, "Petición mal formada.")); }
    }

    /// <summary>
    /// The «Documentalista» of the apps looks here by meaning. It gives passages of any base, as «Preguntar» does, so it needs the same permission; the paths go as {Alias}/rest
    /// and the app only shows those it has.
    /// </summary>
    async Task<HttpResponse> SearchByMeaningAsync(HttpRequest request)
    {
        if (request.Method != "POST") return HttpResponse.Error(405, "Método no permitido.");
        if (!AllowInbox) return HttpResponse.Error(403, "el servidor tiene desactivado el Inbox desde la web, y sin él no da fragmentos de los documentos.");
        Core.Projects.MeaningQuestion question;
        try { question = System.Text.Json.JsonSerializer.Deserialize<Core.Projects.MeaningQuestion>(request.Body ?? "", Core.Projects.MeaningQuestion.Json); }
        catch (System.Text.Json.JsonException) { return HttpResponse.Error(400, "Petición mal formada."); }
        if (question?.Queries == null || question.Bases == null || question.Without == null || question.Queries.Count is 0 or > Core.Projects.MeaningQuestion.MaxQueries ||
            question.Only?.Count > Core.Projects.MeaningQuestion.MaxOnly || question.Queries.Any(q => string.IsNullOrWhiteSpace(q) || q.Length > Core.Projects.MeaningQuestion.MaxQueryChars)) return HttpResponse.Error(400, "Petición mal formada.");

        var semantic = _context.Semantic;
        var answer = new Core.Projects.MeaningAnswer { Ready = semantic.Ready };
        if (!answer.Ready) return HttpResponse.Json(answer);
        var places = new Core.Projects.ProjectPlaces(_context.Machine.Roots, _context.InboxPath);
        var bases = new HashSet<string>(semantic.Bases, StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in _context.Catalog.Definitions())
        {
            if (!(definition.PortableId == "{Inbox}" ? semantic.Inbox : bases.Contains(definition.Name))) continue;
            foreach (var name in question.Bases.Where(b => places.Contains(new[] { b }, definition.BaseRoot))) { indexes.Add(definition.Name); answer.Covered.Add(name); }
        }
        var without = question.Without.Select(places.Resolve).Where(p => p != null).ToList();
        var files = without.ToHashSet(Search.Indexing.IndexSchema.PathComparer);
        var folders = without.Where(Directory.Exists).ToList();
        var only = question.Only?.Select(places.Resolve).Where(p => p != null).ToHashSet(Search.Indexing.IndexSchema.PathComparer);
        try
        {
            var found = await semantic.SearchDocumentsAsync(question.Queries, Math.Clamp(question.Max, 1, Core.Projects.MeaningQuestion.MaxDocuments),
                s => s.Kind == "file" && s.FullPath != null && indexes.Contains(s.IndexName) && only?.Contains(s.FullPath) != false && !files.Contains(s.FullPath) && !folders.Any(f => FileOps.IsSameOrInside(s.FullPath, f)), CancellationToken.None);
            answer.Found = found.Select(list => list.Select(h => new Core.Projects.MeaningHit { Path = places.Name(h.Source.FullPath), Text = h.Text, Score = h.Score }).ToList()).ToList();
            return HttpResponse.Json(answer);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Data.Sqlite.SqliteException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            Core.Platform.PlatformServices.Log.Warn("Documentalista: falló la búsqueda por significado", ex);
            return HttpResponse.Error(500, "el servidor no ha podido buscar por significado: " + ex.Message);
        }
    }

    public IReadOnlyList<string> JobKinds => _jobs.JobKinds;

    public WebJob Start(string kind, string filePath, string url, string question = null, string entryId = null, bool online = false) => ToWeb(_jobs.Start(kind, filePath, url, question, entryId, online));
    public string OnlineAskModel => _jobs.OnlineAskModel;
    public IReadOnlyList<WebJob> Jobs() => _context.Jobs.List().Select(ToWeb).ToList();
    public WebJob Job(string id) => _context.Jobs.Get(id) is { } job ? ToWeb(job) : null;
    public bool Cancel(string id) => _context.Jobs.Cancel(id);

    public async Task<WebJob> WaitForChangeAsync(string id, int sinceVersion, TimeSpan timeout, CancellationToken ct) =>
        await _context.Jobs.WaitForChangeAsync(id, sinceVersion, timeout, ct).ConfigureAwait(false) is { } job ? ToWeb(job) : null;

    static WebJob ToWeb(JobInfo job) => new()
    {
        Id = job.Id, Kind = job.Kind, Title = job.Title, State = job.State, Message = job.Message, Percent = job.Percent,
        Created = job.Created, Finished = job.Finished, Result = job.Result, Error = job.Error, Version = job.Version,
        Links = job.Links?.Select(l => new WebJobLink { Number = l.Number, Name = l.Name, Kind = l.Kind, Index = l.Index, Relative = l.Relative, Inbox = l.Inbox, Extension = l.Extension, EntryId = l.EntryId }).ToList(),
    };
}
