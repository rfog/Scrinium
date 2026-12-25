using System.Text.Json;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;

namespace Scrinium.Server;

/// <summary>
/// What a server needs of a Scrinium installation: its data folder, this computer's machine.json (shared folder, path aliases, the web settings), the bases of the
/// shared profile, and the index catalog. Everything else is the core's. The Inbox and the index store default to folders inside the data folder and can be set with
/// «InboxFolder» and «IndexFolder» in machine.json.
/// </summary>
sealed class ServerContext : IJobEnvironment
{
    public string DataDir { get; }
    public MachineSettings Machine { get; }
    public IndexCatalog Catalog { get; }
    public DocRelationStore Relations { get; }
    public ReadingPositionStore Positions { get; }
    public JobService Jobs { get; } = new();
    public ArticleStyles Styles { get; }
    public Reader.ReaderService Reader { get; }
    public Podcasts.PodcastService Podcasts { get; }
    public Semantic.SemanticService Semantic { get; }
    ISemanticSearch IJobEnvironment.Semantic => Semantic;
    readonly SharedConfigStore _shared = new();

    public ServerContext(string dataDir)
    {
        DataDir = dataDir;
        Styles = new ArticleStyles(this);
        Reader = new Reader.ReaderService(this);
        Podcasts = new Podcasts.PodcastService(this);
        Semantic = new Semantic.SemanticService(this);
        Directory.CreateDirectory(dataDir);
        Machine = MachineSettings.Load(dataDir);
        LaminaText.Log = m => PlatformServices.Log.Warn(m);
        LaminaText.Enabled = Machine.LaminaPdfText;
        Catalog = new IndexCatalog(() => Definitions(), () => string.IsNullOrWhiteSpace(Extra("IndexFolder")) ? Path.Combine(dataDir, "Indexes") : Path.GetFullPath(Extra("IndexFolder")),
            new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => InboxPath);
        // The desktop app on this computer writes the indexes and the server only reads them (D13)
        Catalog.ReadOnly = Machine.Extra != null && Machine.Extra.TryGetValue("IndexReadOnly", out var readOnly) && readOnly.ValueKind == JsonValueKind.True;
        Catalog.Journal = new ChangeJournal(dataDir, () => Machine.SharedFolder, () => Machine.Roots, () => Bases().Append(InboxPath), root => (Machine.LocalBases ?? new List<LocalBase>()).Any(b => BaseNaming.SamePath(b.Path, root)));
        OwnChanges.Journal = Catalog.Journal;
        // Where a service finds Tesseract and the like when the system's PATH does not have them (the person's PATH is not the service's)
        foreach (var folder in new[] { Path.Combine(dataDir, "tools"), Path.Combine(dataDir, "tools", "Tesseract-OCR"), Extra("ToolsFolder"),
                                       OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR") : "" })
            if (!string.IsNullOrWhiteSpace(folder) && !ExternalTools.ExtraFolders.Contains(folder)) ExternalTools.ExtraFolders.Add(folder);
        Relations = new DocRelationStore(() => InboxPath, () => Machine.SharedFolder, () => Machine.Roots, dataDir);
        Positions = new ReadingPositionStore(() => InboxPath, () => Machine.SharedFolder, dataDir);
    }

    string Extra(string key) =>
        Machine.Extra != null && Machine.Extra.TryGetValue(key, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : "";

    /// <summary>Where the desktop app of this computer keeps what «Verificar ficheros» has accepted; "" = the app has not said.</summary>
    public string VerifyFolder => Extra("VerifyFolder");

    /// <summary>A block of machine.json this version knows nothing else about (settings of a server that shares no profile), or null.</summary>
    public T ExtraObject<T>(string key) where T : class
    {
        if (Machine.Extra == null || !Machine.Extra.TryGetValue(key, out var element) || element.ValueKind != JsonValueKind.Object) return null;
        try { return element.Deserialize<T>(); } catch (JsonException) { return null; }
    }

    public string InboxPath
    {
        get
        {
            var configured = Extra("InboxFolder");
            return string.IsNullOrWhiteSpace(configured) ? Path.Combine(DataDir, "Inbox") : Path.GetFullPath(configured);
        }
    }

    /// <summary>The shared profile with this computer's paths, or null when it does not share one.</summary>
    public SharedSettings Shared() => _shared.Read(Machine);

    /// <summary>Bases: the shared profile's, or the «Bases» list of machine.json when settings are not shared; then those of this computer only («LocalBases»).</summary>
    public List<string> Bases()
    {
        var list = SharedBases();
        foreach (var local in Machine.LocalBases ?? new List<LocalBase>())
            if (!list.Any(b => BaseNaming.SamePath(b, local.Path))) list.Add(local.Path);
        return list;
    }

    List<string> SharedBases()
    {
        var shared = Shared();
        if (shared != null) return shared.Bases.Where(b => !string.IsNullOrWhiteSpace(b)).ToList();
        if (Machine.Extra != null && Machine.Extra.TryGetValue("Bases", out var element) && element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => PathAlias.Resolve(e.GetString(), Machine.Roots)).ToList();
        return new List<string>();
    }

    /// <summary>The names chosen for the bases: the shared profile's, or «BaseNames» of machine.json (with this computer's paths) when settings are not shared.</summary>
    Dictionary<string, string> SharedBaseNames()
    {
        var shared = Shared();
        if (shared != null) return shared.BaseNames;
        var names = ExtraObject<Dictionary<string, string>>("BaseNames") ?? new Dictionary<string, string>();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in names) result[PathAlias.Resolve(pair.Key, Machine.Roots)] = pair.Value;
        return result;
    }

    public IReadOnlyList<IndexDefinition> Definitions()
    {
        var list = new List<IndexDefinition>
        {
            new() { Name = "Inbox", BaseRoot = InboxPath, PortableId = "{Inbox}", DownloadOnlineFiles = Machine.DownloadOnlineFiles, NamesFirst = Machine.NamesFirst },
        };
        var names = SharedBaseNames();
        foreach (var root in Bases())
        {
            list.Add(new IndexDefinition
            {
                Name = BaseNaming.DisplayName(root, BaseNaming.NameOf(root, names, Machine.LocalBases)), BaseRoot = root, PortableId = PathAlias.MakePortable(root, Machine.Roots),
                DownloadOnlineFiles = Machine.DownloadOnlineFiles, NamesFirst = Machine.NamesFirst,
            });
        }
        return list;
    }

    public AiSettings Ai() => ServerAi.Settings(this);

    /// <summary>The shared profile's audio settings, else the «Audio» block of machine.json (a server with no shared folder), else the defaults.</summary>
    public AudioSettings Audio()
    {
        var audio = Shared()?.Audio ?? ExtraObject<AudioSettings>("Audio") ?? new AudioSettings();
        // The shared profile never carries the tools folder (it is per computer): «ToolsFolder» of machine.json points at the app's, to find Whisper and ffmpeg without a second copy
        if (string.IsNullOrWhiteSpace(audio.ToolsFolder)) audio.ToolsFolder = Extra("ToolsFolder");
        return audio;
    }

    /// <summary>
    /// Nobody watches the server, so what it does by itself (summaries, translations, the reader's queue, a model that falls back to the default) never gets a cloud key:
    /// only the local model's token. A cloud key is for <see cref="OnlineSecret"/> alone, and reaches those jobs only through <see cref="CloudFallback"/>, which the user turns on.
    /// </summary>
    public string Secret(string provider) => provider == Scrinium.Ai.LlmClientFactory.Gemini || provider == Scrinium.Ai.LlmClientFactory.Claude ? null : OnlineSecret(provider);

    /// <summary>The real key: for the question someone at the web page marked «Usar el modelo online», and for <see cref="CloudFallback"/>.</summary>
    public string OnlineSecret(string provider) => PlatformServices.Secrets.Get(ServerAi.SecretFor(provider));

    /// <summary>
    /// «CloudFallback» of machine.json (Configuración › Servidor of the app, off by default): when LM Studio does not answer, what the server does by itself goes to the cloud
    /// model of <see cref="OnlineSecret"/> instead of failing or waiting. For when the computer that serves LM Studio is away.
    /// </summary>
    public bool CloudFallback => Machine.Extra != null && Machine.Extra.TryGetValue(ServerConfig.CloudFallbackKey, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>The cloud fallback is on and there is a key to use it with.</summary>
    public bool CloudFallbackReady => CloudFallback && AiClientFactory.OnlineProvider(Ai(), OnlineSecret) != null;
    public string SummaryPrompt => Shared()?.SummaryPrompt;
    public string TranslationPrompt => Shared()?.TranslationPrompt;
    public IReadOnlyList<string> OcrLanguageKeys => Shared()?.Ocr?.ActiveKeys().ToList() ?? new List<string>();
    public int OcrMaxPages => Shared()?.Ocr?.MaxPages ?? 0;
    public IOcrEngine Ocr { get; } = new TesseractOcr(new ServerPdfRasterizer());
    public string Origin => "servidor";

    /// <summary>What the server makes for the Inbox also goes to the cache folder of the shared profile, as in the apps.</summary>
    public void Created(string path) => CacheCopy.Copy(Shared()?.CacheFolder, path, false);
    public bool HasFeeds => Reader.HasFeeds;
    public FeedEntry FindFeedEntry(string id) => Scrinium.Server.Reader.ReaderService.IsReaderId(id) ? Reader.Entry(id) : null;

    /// <summary>The published indexes (and the Inbox when the web may sort it): what a question from the web may read.</summary>
    public IReadOnlyList<IndexDefinition> AskScope()
    {
        var web = Machine.Web ?? new WebSettings();
        var published = new HashSet<string>(web.PublishedIndexes ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        return Definitions().Where(d => d.PortableId == "{Inbox}" ? web.AllowInbox : BaseNaming.IsNamed(d, published)).ToList();
    }

    /// <summary>Where Calibre's converter may be besides the PATH: «Calibre» in machine.json, or the usual places of each system.</summary>
    public IEnumerable<string> CalibrePaths()
    {
        if (Machine.Extra != null && Machine.Extra.TryGetValue("Calibre", out var element) && element.ValueKind == JsonValueKind.String)
            yield return element.GetString();
        yield return "/Applications/calibre.app/Contents/MacOS/ebook-convert";
        yield return @"C:\Program Files\Calibre2\ebook-convert.exe";
        yield return "/usr/bin/ebook-convert";
    }

    public string PasswordFile => Path.Combine(DataDir, "web-password");
    public string TokenFile => Path.Combine(DataDir, "web-upload-token");

    public string PasswordHash => File.Exists(PasswordFile) ? File.ReadAllText(PasswordFile).Trim() : "";
    public string UploadTokenHash => File.Exists(TokenFile) ? File.ReadAllText(TokenFile).Trim() : "";

    public void WritePrivate(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

sealed class ServerAi
{
    public static AiSettings Settings(ServerContext context)
    {
        return context.ExtraObject<AiSettings>("Ai") ?? new AiSettings();
    }

    /// <summary>The key of a provider, as the apps name them in their secret stores.</summary>
    public static string SecretFor(string provider) => provider switch
    {
        Scrinium.Ai.LlmClientFactory.Gemini => "gemini-key",
        Scrinium.Ai.LlmClientFactory.Claude => "claude-key",
        _ => "lmstudio-token",
    };
}
