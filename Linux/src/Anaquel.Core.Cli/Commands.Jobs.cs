using System.Text.Json;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Anaquel.Core.Cli
{
    /// <summary>pdftoppm of poppler, as the OCR of the core's jobs expects it.</summary>
    internal sealed class LinuxPdfRasterizer : IPdfRasterizer
    {
        public bool IsAvailable => ExternalTools.Find("pdftoppm") != null;
        public string Needs => "pdftoppm de poppler";

        public async Task<List<string>> RenderAsync(string pdf, string folder, int dpi, int maxPages, CancellationToken ct)
        {
            var args = new List<string> { "-r", dpi.ToString(), "-gray", "-png" };
            if (maxPages > 0) { args.Add("-l"); args.Add(maxPages.ToString()); }
            args.Add(pdf); args.Add(Path.Combine(folder, "p"));
            var raster = await ExternalTools.RunAsync(ExternalTools.Find("pdftoppm") ?? "pdftoppm", args, TimeSpan.FromMinutes(10), ct);
            if (!raster.Ok) throw new InvalidOperationException("pdftoppm: " + ((raster.Error ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "falló"));
            return Directory.GetFiles(folder, "p-*.png").OrderBy(f => f, StringComparer.Ordinal).ToList();
        }
    }

    internal static partial class Commands
    {
        /// <summary>What the core's document jobs need of this program: its settings, keys, index catalog and Tesseract.</summary>
        sealed class LinuxJobEnvironment : IJobEnvironment
        {
            readonly Env _env;
            readonly Options _options;
            readonly SecretStore _secrets;

            public LinuxJobEnvironment(Env env, Options options)
            {
                _env = env;
                _options = options;
                _secrets = new SecretStore(env);
                var extractors = LinuxExtractors.Create();
                Catalog = new IndexCatalog(() => env.AllDefinitions(), () => env.StoreDir, new FolderIndexer(extractors), extractors, () => env.InboxPath) { Journal = env.Journal };
                Relations = new DocRelationStore(() => env.InboxPath, () => env.Machine.SharedFolder, () => env.Machine.Roots, env.DataDir);
            }

            public JobService Jobs { get; } = new JobService();
            public string DataDir => _env.DataDir;
            public string InboxPath => _env.InboxPath;
            public DocRelationStore Relations { get; }
            public IndexCatalog Catalog { get; }

            // Same section and names as the core's settings. Nobody can answer a question in the middle of a job, so a task's model falls back on its own
            public Scrinium.Core.AiSettings Ai()
            {
                var ai = new Scrinium.Core.AiSettings();
                var file = Path.Combine(_env.DataDir, "config.json");
                if (File.Exists(file))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.TryGetProperty("Ai", out var section))
                        ai = JsonSerializer.Deserialize<Scrinium.Core.AiSettings>(section.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? ai;
                }
                ai.AskBeforeFallback = false;
                return ai;
            }

            public Scrinium.Core.AudioSettings Audio()
            {
                var audio = AudioSettings.Load(_env);
                return new Scrinium.Core.AudioSettings
                {
                    Language = audio.Language, WhisperModelFile = audio.WhisperModelFile, ToolsFolder = audio.ToolsFolder,
                    Summarize = audio.Summarize, SummaryPrompt = audio.SummaryPrompt,
                };
            }

            public string SummaryPrompt => null;
            public string TranslationPrompt => null;

            public IReadOnlyList<string> OcrLanguageKeys
            {
                get
                {
                    var ocr = LoadOcrConfig(_env);
                    if (ocr.Active.Count > 0) return ocr.Active;
                    var keys = new List<string>();
                    if (ocr.Spanish) keys.Add("es");
                    if (ocr.English) keys.Add("en");
                    if (ocr.French) keys.Add("fr");
                    return keys;
                }
            }

            public int OcrMaxPages => LoadOcrConfig(_env).MaxPages;

            public string Secret(string provider) => _secrets.GetAsync(SecretStore.NameFor(provider), CancellationToken.None).GetAwaiter().GetResult();

            public IEnumerable<string> CalibrePaths() => new[] { "/opt/calibre/ebook-convert" };

            public IOcrEngine Ocr { get; } = new Scrinium.Core.TesseractOcr(new LinuxPdfRasterizer());

            public IReadOnlyList<IndexDefinition> AskScope() => Selected(_env, _options, onlyWithIndex: true);

            public string Origin => "Linux";
        }

        // ---- job ----

        /// <summary>«job kinds»: what this computer can do. «job KIND FICHERO|URL|PREGUNTA…»: runs one core job until it ends; Ctrl+C cancels it.</summary>
        public static async Task<int> JobAsync(Env env, Options o, CancellationToken ct)
        {
            var kind = o.Words.FirstOrDefault();
            if (kind == null) { Console.Error.WriteLine("Uso: job kinds | job summarize|translate|ocr|transcribe|epub FICHERO | job capture URL | job ask PREGUNTA…"); return 2; }

            var environment = new LinuxJobEnvironment(env, o);
            var jobs = new DocumentJobs(environment);
            if (kind == "kinds")
            {
                Console.WriteLine(o.Has("json") ? JsonSerializer.Serialize(jobs.JobKinds) : string.Join("\n", jobs.JobKinds));
                return 0;
            }

            var rest = o.Words.Skip(1).ToList();
            JobInfo job;
            try
            {
                job = kind switch
                {
                    "capture" => jobs.Start(kind, null, rest.FirstOrDefault()),
                    "ask" => jobs.Start(kind, null, null, string.Join(" ", rest)),
                    _ => jobs.Start(kind, rest.Count > 0 ? Path.GetFullPath(rest[0]) : null, null),
                };
            }
            catch (Exception ex) when (ex is InvalidOperationException or UriFormatException) { Console.Error.WriteLine(ex.Message); return 2; }

            using var cancelling = ct.Register(() => environment.Jobs.Cancel(job.Id));
            var version = -1;
            var said = "";
            while (true)
            {
                job = await environment.Jobs.WaitForChangeAsync(job.Id, version, TimeSpan.FromSeconds(15), CancellationToken.None);
                version = job.Version;
                if (!string.IsNullOrEmpty(job.Message) && job.Message != said && !job.Finish) Console.Error.WriteLine(said = job.Message);
                if (job.Finish) break;
            }

            if (o.Has("json")) Console.WriteLine(JsonSerializer.Serialize(job));
            else if (job.State == JobStates.Done) Console.WriteLine(string.IsNullOrEmpty(job.Result) ? job.Message : job.Result);
            else Console.Error.WriteLine(job.State == JobStates.Cancelled ? "Cancelado." : job.Error);
            return job.State == JobStates.Done ? 0 : 1;
        }
    }
}
