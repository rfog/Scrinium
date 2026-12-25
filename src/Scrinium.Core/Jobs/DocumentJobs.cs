using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Audio;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;

namespace Scrinium.Core;

/// <summary>What the document jobs need of the program that runs them (the server today, a desktop app tomorrow).</summary>
internal interface IJobEnvironment
{
    JobService Jobs { get; }
    string DataDir { get; }
    string InboxPath { get; }
    DocRelationStore Relations { get; }
    IndexCatalog Catalog { get; }

    AiSettings Ai();
    AudioSettings Audio();

    /// <summary>The prompts the user set for summaries and translations (null or empty: the defaults).</summary>
    string SummaryPrompt { get; }
    string TranslationPrompt { get; }

    /// <summary>The OCR languages wanted (keys like «es», «en»; empty: the engine's default) and the page limit of a PDF (0: all).</summary>
    IReadOnlyList<string> OcrLanguageKeys { get; }
    int OcrMaxPages { get; }

    /// <summary>The key (or token) of an AI provider, or null.</summary>
    string Secret(string provider);

    /// <summary>The key for a question the user sent to the cloud on purpose. The same one, unless the program keeps its cloud keys for that alone (the server).</summary>
    string OnlineSecret(string provider) => Secret(provider);

    /// <summary>
    /// Whether the jobs that run on LM Studio may go to the cloud model (<see cref="OnlineSecret"/>) when it does not answer. Only the server asks: it is opt-in there
    /// («CloudFallback» in machine.json), because by default what it does by itself never spends on a paid model.
    /// </summary>
    bool CloudFallback => false;

    /// <summary>A document a job made, once it is in the Inbox, related and indexed (the app refreshes its view, mirrors the file…).</summary>
    void Created(string path) { }

    /// <summary>Where Calibre's converter may be besides the PATH.</summary>
    IEnumerable<string> CalibrePaths();

    /// <summary>The OCR this system offers (never null: <see cref="IOcrEngine.IsAvailable"/> says whether it works).</summary>
    IOcrEngine Ocr { get; }

    /// <summary>The indexes a question to the documents may look in.</summary>
    IReadOnlyList<IndexDefinition> AskScope();

    /// <summary>Search by meaning, when this program has it (the server); null elsewhere.</summary>
    ISemanticSearch Semantic => null;

    /// <summary>The entry of a feed by its id, or null (also when this program has no feeds). The jobs on an article need it.</summary>
    FeedEntry FindFeedEntry(string id) => null;

    /// <summary>Whether this program has feeds, so the jobs on an article are offered.</summary>
    bool HasFeeds => false;

    /// <summary>What the transcriptions say they come from ("servidor", "Mac"…).</summary>
    string Origin { get; }
}

/// <summary>
/// The slow work on documents, as jobs of the core's <see cref="JobService"/>: summary, translation (same format), OCR, transcription, ePub and web capture. Each one makes a
/// document in the Inbox, related to what it comes from and indexed. What depends on the system comes through <see cref="IJobEnvironment"/>.
/// </summary>
internal sealed class DocumentJobs
{
    readonly IJobEnvironment _env;
    IOcrEngine Ocr => _env.Ocr;

    public DocumentJobs(IJobEnvironment env) { _env = env; }

    public IReadOnlyList<string> JobKinds
    {
        get
        {
            var kinds = new List<string> { "summarize", "translate" };
            if (Ocr.IsAvailable) kinds.Add("ocr");
            if (AudioToolsOrNull() != null) kinds.Add("transcribe");
            if (CalibreConverter.Find(_env.CalibrePaths()) != null) kinds.Add("epub");
            kinds.Add("capture");
            kinds.Add("ask");
            if (_env.HasFeeds) { kinds.Add("feed-summary"); kinds.Add("feed-translate"); }
            return kinds;
        }
    }

    AudioSettings AudioConfig => _env.Audio() ?? new AudioSettings();

    /// <summary>ffmpeg and the Whisper model, or null when either is missing (the kind is not offered then).</summary>
    AudioTools AudioToolsOrNull()
    {
        var settings = AudioConfig;
        var tools = AudioTools.Locate(_env.DataDir, settings.ToolsFolder, settings.WhisperModelFile);
        return tools.ModelExists && !string.IsNullOrEmpty(tools.Ffmpeg) ? tools : null;
    }

    public JobInfo Start(string kind, string filePath, string url, string question = null, string entryId = null, bool online = false)
    {
        switch (kind)
        {
            case "summarize":
                if (filePath == null) throw new InvalidOperationException("Elige el documento que resumir.");
                return _env.Jobs.Enqueue(kind, "Resumir «" + Path.GetFileName(filePath) + "»", ctx => SummarizeAsync(filePath, ctx));
            case "translate":
                if (filePath == null) throw new InvalidOperationException("Elige el documento que traducir.");
                if (DocumentTranslator.KindOf(Path.GetExtension(filePath)) == DocumentKind.None && !PdfTranslator.Handles(filePath))
                    throw new InvalidOperationException("Se traduce PDF, HTML, texto y Markdown; otros formatos todavía no.");
                return _env.Jobs.Enqueue(kind, "Traducir «" + Path.GetFileName(filePath) + "»", ctx => TranslateAsync(filePath, ctx));
            case "ocr":
                if (filePath == null) throw new InvalidOperationException("Elige el documento al que aplicar OCR.");
                if (!Ocr.IsAvailable) throw new InvalidOperationException("El OCR no está disponible en este equipo.");
                if (!Ocr.CanRead(filePath)) throw new InvalidOperationException("El OCR lee imágenes y PDF (los PDF necesitan " + Ocr.PdfNeeds + ").");
                return _env.Jobs.Enqueue(kind, "OCR de «" + Path.GetFileName(filePath) + "»", ctx => OcrAsync(filePath, ctx));
            case "transcribe":
                if (filePath == null) throw new InvalidOperationException("Elige el audio que transcribir.");
                if (!AudioFileTypes.IsTranscribable(filePath)) throw new InvalidOperationException("No es un audio que se pueda transcribir.");
                if (AudioToolsOrNull() == null) throw new InvalidOperationException("Faltan ffmpeg o el modelo de Whisper en este equipo.");
                return _env.Jobs.Enqueue(kind, "Transcribir «" + Path.GetFileName(filePath) + "»", ctx => TranscribeAsync(filePath, AudioConfig.Summarize, ctx));
            case "epub":
                if (filePath == null) throw new InvalidOperationException("Elige el documento que convertir.");
                if (CalibreConverter.Find(_env.CalibrePaths()) == null) throw new InvalidOperationException("Calibre no está instalado en este equipo (hace falta ebook-convert).");
                if (!CalibreConverter.CanConvert(filePath)) throw new InvalidOperationException("Calibre no convierte este tipo de fichero a ePub.");
                return _env.Jobs.Enqueue(kind, "Convertir «" + Path.GetFileName(filePath) + "» a ePub", ctx => EpubAsync(filePath, ctx));
            case "ask":
                if (string.IsNullOrWhiteSpace(question)) throw new InvalidOperationException("Escribe la pregunta.");
                if (question.Length > 2000) throw new InvalidOperationException("La pregunta es demasiado larga.");
                if (filePath != null) return _env.Jobs.Enqueue(kind, "Preguntar a «" + Path.GetFileName(filePath) + "»", ctx => AskFileAsync(filePath, question.Trim(), online, ctx));
                return _env.Jobs.Enqueue(kind, "Preguntar", ctx => AskAsync(question.Trim(), ctx));
            case "feed-summary":
            case "feed-translate":
            {
                var entry = string.IsNullOrEmpty(entryId) ? null : _env.FindFeedEntry(entryId);
                if (entry == null) throw new InvalidOperationException("El artículo ya no está en el feed.");
                var title = (kind == "feed-summary" ? "Resumir «" : "Traducir «") + entry.Title + "»";
                return _env.Jobs.Enqueue(kind, title, ctx => kind == "feed-summary" ? FeedSummaryAsync(entry, ctx) : FeedTranslateAsync(entry, ctx));
            }
            case "capture":
                if (string.IsNullOrEmpty(url)) throw new InvalidOperationException("Indica la dirección de la página.");
                return _env.Jobs.Enqueue(kind, "Capturar " + new Uri(url).Host, ctx => CaptureAsync(url, ctx));
            default:
                throw new InvalidOperationException("Tipo de trabajo desconocido.");
        }
    }

    // ---- summarize ----

    async Task<string> SummarizeAsync(string file, JobContext job)
    {
        job.Report("Leyendo el texto…");
        var text = await Task.Run(() => _env.Catalog.TryGetIndexedContent(file) is { Length: > 0 } indexed ? indexed : ExtractText(file, job.Cancellation), job.Cancellation).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 200) throw new InvalidOperationException("No tiene texto suficiente para resumir.");
        if (text.Length > 100_000) throw new InvalidOperationException("Supera el límite de 100 000 caracteres.");

        var ai = _env.Ai();
        var problems = new List<string>();
        var (client, model) = await ClientAsync(ai, problems, AiTasks.Summary, job.Cancellation).ConfigureAwait(false);
        if (client == null) throw new InvalidOperationException(string.Join(" ", problems));

        var body = "<article>" + string.Join("\n", text.Split('\n').Select(line => "<p>" + WebUtility.HtmlEncode(line) + "</p>")) + "</article>";
        var entry = new FeedEntry("document-" + Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(file), DocLinks.Url(_env.Relations, file) ?? "", File.GetLastWriteTime(file), "", body, "Documento").WithOriginalUrl(DocumentSourceUrl.Find(file));
        var outcome = await FeedSummarizer.GenerateAsync(client, model, _env.SummaryPrompt, ai.Temperature, ai.Language, entry, job.Cancellation, m => job.Report(m)).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(outcome.Markdown)) throw new InvalidOperationException(outcome.Status);

        var saved = await SaveMarkdownAsync(FileNames.Sanitize(Path.GetFileNameWithoutExtension(file) + " - resumen"), outcome.Markdown).ConfigureAwait(false);
        _env.Relations.Add(saved, file, "resumen");
        return Path.GetFileName(saved);
    }

    // ---- translate (the same format) ----

    async Task<string> TranslateAsync(string file, JobContext job)
    {
        var kind = DocumentTranslator.KindOf(Path.GetExtension(file));
        var ai = _env.Ai();
        var problems = new List<string>();
        var (client, model) = await ClientAsync(ai, problems, AiTasks.Translate, job.Cancellation).ConfigureAwait(false);
        if (client == null) throw new InvalidOperationException(string.Join(" ", problems));

        var target = FileOps.UniquePath(Path.Combine(_env.InboxPath, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + "_ES" + Path.GetExtension(file)), false);
        Directory.CreateDirectory(_env.InboxPath);
        if (PdfTranslator.Handles(file))
        {
            var pdf = await PdfTranslator.TranslateAsync(client, model, _env.TranslationPrompt, ai.Temperature, file, target, job.Cancellation,
                m => job.Report(m), PlatformServices.Log.Info, FeedTranslator.ResumeFolder(_env.DataDir)).ConfigureAwait(false);
            if (!pdf.Done) throw new InvalidOperationException(pdf.NotRewritable ? "No se puede traducir conservando sus páginas: " + pdf.Status + "." : pdf.Status);
            await AfterCreatedAsync(target, file, "traducción").ConfigureAwait(false);
            job.Report(pdf.Status);
            return Path.GetFileName(target);
        }

        job.Report("Leyendo el documento…");
        var content = await Task.Run(() => TextFileIo.Read(file), job.Cancellation).ConfigureAwait(false);
        var outcome = await DocumentTranslator.TranslateAsync(client, model, _env.TranslationPrompt, ai.Temperature, kind, content.Text, job.Cancellation,
            m => job.Report(m), PlatformServices.Log.Info, FeedTranslator.ResumeFolder(_env.DataDir)).ConfigureAwait(false);
        if (outcome.Text == null) throw new InvalidOperationException(outcome.Status);

        await Task.Run(() => TextFileIo.Write(target, outcome.Text, content.Bom, content.NewLine), job.Cancellation).ConfigureAwait(false);
        await AfterCreatedAsync(target, file, "traducción").ConfigureAwait(false);
        job.Report(outcome.Status);
        return Path.GetFileName(target);
    }

    // ---- OCR (Tesseract) ----

    async Task<string> OcrAsync(string file, JobContext job)
    {
        // A PDF that already has its text gains nothing from being recognised again
        if (string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase) &&
            (_env.Catalog.TryGetIndexedContent(file) ?? "").Trim().Length > 200) throw new InvalidOperationException("Ya tiene texto.");
        var inbox = _env.InboxPath;
        Directory.CreateDirectory(inbox);
        var target = FileOps.UniquePath(Path.Combine(inbox, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file) + " - OCR") + ".pdf"), false);
        var pages = await Ocr.MakeSearchablePdfAsync(file, target, _env.OcrLanguageKeys, _env.OcrMaxPages, job.Cancellation, m => job.Report(m)).ConfigureAwait(false);
        await AfterCreatedAsync(target, file, "ocr").ConfigureAwait(false);
        job.Report(pages + (pages == 1 ? " página reconocida." : " páginas reconocidas."));
        return Path.GetFileName(target);
    }

    // ---- transcribe (ffmpeg + Whisper) ----

    /// <summary>
    /// Queues the transcription of a voice note that has just arrived, as the desktop's microphone button does with its own: when «transcribir» the notes is on and the
    /// tools are here. Null when it does not apply.
    /// </summary>
    public JobInfo StartVoiceNote(string file)
    {
        if (!AudioConfig.TranscribeNotes || !AudioFileTypes.IsTranscribable(file)) return null;
        if (AudioToolsOrNull() == null)
        {
            PlatformServices.Log.Warn("«" + Path.GetFileName(file) + "» se queda sin transcribir: faltan ffmpeg o el modelo de Whisper.");
            return null;
        }
        return _env.Jobs.Enqueue("transcribe", "Transcribir «" + Path.GetFileName(file) + "»", ctx => TranscribeAsync(file, AudioConfig.SummarizeNotes, ctx));
    }

    readonly HashSet<string> _transcribing = new(StringComparer.OrdinalIgnoreCase);

    async Task<string> TranscribeAsync(string file, bool summarize, JobContext job)
    {
        var tools = AudioToolsOrNull() ?? throw new InvalidOperationException("Faltan ffmpeg o el modelo de Whisper en este equipo.");
        lock (_transcribing) { if (!_transcribing.Add(file)) throw new InvalidOperationException("Ya se está transcribiendo."); }
        var work = Path.Combine(PlatformServices.Paths.TempDir, "transcribir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            if (_env.Relations.DerivativesOf(file).Any(d => d.Kind == "transcripción")) throw new InvalidOperationException("Ya tiene su transcripción.");
            var settings = AudioConfig;
            job.Report("Preparando el audio…");
            var seconds = await ProcessRunner.ProbeDurationAsync(tools.Ffmpeg, file, job.Cancellation).ConfigureAwait(false);
            var wav16 = Path.Combine(work, "audio16.wav");
            var exit = await ProcessRunner.RunAsync(tools.Ffmpeg,
                new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", file, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 },
                line => PlatformServices.Log.Info("Transcripción, ffmpeg: " + line), job.Cancellation).ConfigureAwait(false);
            if (exit != 0 || !File.Exists(wav16)) throw new InvalidOperationException("ffmpeg no pudo leer el audio (código " + exit + ").");

            CppRuntime.EnsureUsable(line => PlatformServices.Log.Info(line));
            job.Report("Transcribiendo…");
            var name = Path.GetFileName(file);
            var transcript = await WhisperTranscriber.TranscribeAsync(tools.ModelPath, wav16, settings.Language, seconds,
                progress => job.Report("Transcribiendo…", (int)(progress * 100)),
                line => PlatformServices.Log.Info("Transcripción de «" + name + "»: " + line), job.Cancellation, settings.UseWhisperGpu).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(transcript)) throw new InvalidOperationException("No tiene palabras que transcribir.");

            string summary = null;
            if (summarize)
            {
                try
                {
                    job.Report("Resumiendo…");
                    var ai = _env.Ai();
                    var problems = new List<string>();
                    var (client, model) = await ClientAsync(ai, problems, AiTasks.Summary, job.Cancellation).ConfigureAwait(false);
                    if (client != null)
                        summary = await SummaryService.SummarizeAsync(client, model, ai.Temperature, transcript, settings.Language, settings.SummaryPrompt,
                            line => PlatformServices.Log.Info("Transcripción de «" + name + "»: " + line), job.Cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { PlatformServices.Log.Warn("Transcripción de «" + name + "»: no se pudo resumir: " + ex.Message); }
            }

            var markdown = TranscriptionDocument.Build(name, _env.Origin, File.GetCreationTime(file), seconds, Path.GetFileName(tools.ModelPath),
                "Transcripción — " + Path.GetFileNameWithoutExtension(file), transcript, summary);
            var saved = await SaveMarkdownAsync(FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)), markdown).ConfigureAwait(false);
            _env.Relations.Add(saved, file, "transcripción");
            return Path.GetFileName(saved);
        }
        finally
        {
            lock (_transcribing) _transcribing.Remove(file);
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- the text of a YouTube video (yt-dlp, then the author's subtitles or Whisper) ----

    /// <summary>
    /// The words of a video, in paragraphs, and where they come from. The author's subtitles in the language of the video when it has them; otherwise its audio through Whisper, listening for
    /// the language YouTube gives (or guessing it). Nothing is summarized here: that is asked apart.
    /// </summary>
    public async Task<VideoText> TranscribeVideoAsync(string videoId, JobContext job)
    {
        var settings = AudioConfig;
        var tools = AudioTools.Locate(_env.DataDir, settings.ToolsFolder, settings.WhisperModelFile);
        if (string.IsNullOrEmpty(tools.YtDlp)) throw new InvalidOperationException("Falta yt-dlp en este equipo (en la carpeta de herramientas de audio o en el PATH).");
        void Log(string line) => PlatformServices.Log.Info("Vídeo " + videoId + ": " + line);
        var work = Path.Combine(PlatformServices.Paths.TempDir, "video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            job.Report("Leyendo el vídeo…");
            var info = await YouTubeMedia.InfoAsync(tools.YtDlp, videoId, Log, job.Cancellation).ConfigureAwait(false);
            var track = YouTubeMedia.ChooseSubtitles(info);
            if (track != null)
            {
                job.Report("Bajando los subtítulos…");
                var subtitles = await YouTubeMedia.SubtitlesAsync(tools.YtDlp, videoId, track, work, Log, job.Cancellation).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(subtitles)) return new VideoText(subtitles, "los subtítulos del vídeo (" + track + ")");
            }

            if (!tools.ModelExists || string.IsNullOrEmpty(tools.Ffmpeg)) throw new InvalidOperationException("El vídeo no trae subtítulos de su autor y faltan ffmpeg o el modelo de Whisper para escucharlo.");
            job.Report("Bajando el audio…");
            var audio = await YouTubeMedia.AudioAsync(tools.YtDlp, videoId, work, Log, job.Cancellation).ConfigureAwait(false);
            job.Report("Preparando el audio…");
            var seconds = info.DurationSeconds > 0 ? info.DurationSeconds : await ProcessRunner.ProbeDurationAsync(tools.Ffmpeg, audio, job.Cancellation).ConfigureAwait(false);
            var wav16 = Path.Combine(work, "audio16.wav");
            var exit = await ProcessRunner.RunAsync(tools.Ffmpeg,
                new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", audio, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 }, Log, job.Cancellation).ConfigureAwait(false);
            if (exit != 0 || !File.Exists(wav16)) throw new InvalidOperationException("ffmpeg no pudo leer el audio del vídeo (código " + exit + ").");
            try { File.Delete(audio); } catch (IOException) { } // the wav is what is needed now, and a long video weighs

            CppRuntime.EnsureUsable(Log);
            job.Report("Transcribiendo…");
            var language = YouTubeMedia.WhisperLanguage(info.Language) ?? "auto";
            var transcript = await WhisperTranscriber.TranscribeAsync(tools.ModelPath, wav16, language, seconds,
                progress => job.Report("Transcribiendo…", (int)(progress * 100)), Log, job.Cancellation, settings.UseWhisperGpu).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(transcript)) throw new InvalidOperationException("El vídeo no tiene palabras que transcribir.");
            return new VideoText(transcript, "Whisper (" + Path.GetFileNameWithoutExtension(tools.ModelPath) + ")");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- the text of a podcast's episode ----

    /// <summary>ffmpeg and the Whisper model are here: an episode's audio can be listened to.</summary>
    public bool CanTranscribe => AudioToolsOrNull() != null;

    const long MaxEpisodeBytes = 2L << 30;

    /// <summary>
    /// The words of an episode, as a note in the Inbox; returns its name. The audio comes from where the podcast publishes it (only public addresses) and is not kept. A video's goes the way
    /// of the videos, with its author's subtitles first. The address of the audio never goes into the note: a paid feed's carries a private token.
    /// </summary>
    public async Task<string> TranscribeEpisodeAsync(EpisodeAudio episode, JobContext job)
    {
        string text, source;
        var seconds = episode.Duration;
        if (episode.VideoId != null)
        {
            var video = await TranscribeVideoAsync(episode.VideoId, job).ConfigureAwait(false);
            (text, source) = (video.Text, video.Source);
        }
        else
        {
            var settings = AudioConfig;
            var tools = AudioToolsOrNull() ?? throw new InvalidOperationException("Faltan ffmpeg o el modelo de Whisper en este equipo.");
            if (!Uri.TryCreate(episode.AudioUrl, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
                throw new InvalidOperationException("El episodio no tiene una dirección de audio válida.");
            void Log(string line) => PlatformServices.Log.Info("Transcripción de «" + episode.Title + "»: " + line);
            var work = Path.Combine(PlatformServices.Paths.TempDir, "episodio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                job.Report("Bajando el audio…");
                var audio = Path.Combine(work, "audio");
                await DownloadEpisodeAsync(address, audio, job).ConfigureAwait(false);
                job.Report("Preparando el audio…");
                var measured = await ProcessRunner.ProbeDurationAsync(tools.Ffmpeg, audio, job.Cancellation).ConfigureAwait(false);
                if (measured > 0) seconds = measured; // what the feed says may not count the adverts put in when it is downloaded
                var wav16 = Path.Combine(work, "audio16.wav");
                var exit = await ProcessRunner.RunAsync(tools.Ffmpeg,
                    new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", audio, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 }, Log, job.Cancellation).ConfigureAwait(false);
                if (exit != 0 || !File.Exists(wav16)) throw new InvalidOperationException("ffmpeg no pudo leer el audio (código " + exit + ").");
                try { File.Delete(audio); } catch (IOException) { }

                CppRuntime.EnsureUsable(Log);
                job.Report("Transcribiendo…");
                text = await WhisperTranscriber.TranscribeAsync(tools.ModelPath, wav16, EpisodeNote.WhisperLanguage(episode.Title + ". " + episode.Description), seconds,
                    progress => job.Report("Transcribiendo…", (int)(progress * 100)), Log, job.Cancellation, settings.UseWhisperGpu).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("No tiene palabras que transcribir.");
                source = "Whisper (" + Path.GetFileNameWithoutExtension(tools.ModelPath) + ")";
            }
            finally
            {
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        job.Cancellation.ThrowIfCancellationRequested();
        var saved = await SaveMarkdownAsync(EpisodeNote.FileStem(episode), EpisodeNote.Build(episode, text, source, seconds)).ConfigureAwait(false);
        return Path.GetFileName(saved);
    }

    static async Task DownloadEpisodeAsync(Uri address, string target, JobContext job)
    {
        using var answer = await SafeWeb.Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, job.Cancellation).ConfigureAwait(false);
        if (!answer.IsSuccessStatusCode)
        {
            var message = "La web del podcast respondió con el error " + (int)answer.StatusCode + ".";
            if ((int)answer.StatusCode is 401 or 403 or 404 or 410) throw new InvalidOperationException(message); // trying again will not help
            throw new IOException(message);
        }
        var length = answer.Content.Headers.ContentLength ?? 0;
        if (length > MaxEpisodeBytes) throw new InvalidOperationException("El audio es demasiado grande.");
        await using var from = await answer.Content.ReadAsStreamAsync(job.Cancellation).ConfigureAwait(false);
        await using var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long done = 0;
        // The client's time limit only counts until the headers: a connection that stops sending would wait for ever
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation);
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            int read;
            try { read = await from.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!job.Cancellation.IsCancellationRequested) { throw new IOException("La web del podcast dejó de enviar el audio."); }
            if (read == 0) break;
            await to.WriteAsync(buffer.AsMemory(0, read), job.Cancellation).ConfigureAwait(false);
            done += read;
            if (done > MaxEpisodeBytes) throw new InvalidOperationException("El audio es demasiado grande.");
        }
        if (length > 0 && done < length) throw new IOException("El audio del podcast llegó cortado.");
    }

    /// <summary>The audio of a video, to listen to like a podcast: what yt-dlp says about it and an .m4a moved to <paramref name="target"/>.</summary>
    public async Task<VideoInfo> DownloadVideoAudioAsync(string videoId, string target, JobContext job)
    {
        var settings = AudioConfig;
        var tools = AudioTools.Locate(_env.DataDir, settings.ToolsFolder, settings.WhisperModelFile);
        if (string.IsNullOrEmpty(tools.YtDlp)) throw new InvalidOperationException("Falta yt-dlp en este equipo (en la carpeta de herramientas de audio o en el PATH).");
        void Log(string line) => PlatformServices.Log.Info("Vídeo " + videoId + ": " + line);
        var work = Path.Combine(PlatformServices.Paths.TempDir, "video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            job.Report("Leyendo el vídeo…");
            var info = await YouTubeMedia.InfoAsync(tools.YtDlp, videoId, Log, job.Cancellation).ConfigureAwait(false);
            job.Report("Bajando el audio…");
            var audio = await YouTubeMedia.ListenableAudioAsync(tools.YtDlp, tools.Ffmpeg, videoId, work, Log, job.Cancellation).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(audio, target, true);
            return info;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- epub (Calibre) ----

    async Task<string> EpubAsync(string file, JobContext job)
    {
        var converter = CalibreConverter.Find(_env.CalibrePaths()) ?? throw new InvalidOperationException("Calibre no está instalado en este equipo.");
        var inbox = _env.InboxPath;
        Directory.CreateDirectory(inbox);
        var target = FileOps.UniquePath(Path.Combine(inbox, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + ".epub"), false);
        var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            await CalibreConverter.ConvertAsync(converter, file, temp, Path.GetFileNameWithoutExtension(file), job.Cancellation, m => job.Report(m)).ConfigureAwait(false);
            File.Move(temp, target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        await AfterCreatedAsync(target, file, "epub").ConfigureAwait(false);
        return Path.GetFileName(target);
    }

    /// <summary>A document the server made: related to what it comes from, and indexed.</summary>
    async Task AfterCreatedAsync(string created, string origin, string relation)
    {
        _env.Relations.Add(created, origin, relation);
        try { await _env.Catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(created, created) }, false).ConfigureAwait(false); }
        catch (Exception ex) { PlatformServices.Log.Warn("Índice tras crear " + created, ex); }
        PlatformServices.Log.Info("Trabajo: creado " + created);
        _env.Created(created);
    }

    // ---- articles of the feeds: the result is the summary (Markdown) or the translated article (HTML), not a file ----

    async Task<string> FeedSummaryAsync(FeedEntry entry, JobContext job) => await SummarizeEntryAsync(entry, job).ConfigureAwait(false);

    /// <summary>The summary of an article as Markdown, saved in the Inbox too.</summary>
    public async Task<string> SummarizeEntryAsync(FeedEntry entry, JobContext job)
    {
        var ai = _env.Ai();
        var problems = new List<string>();
        var (client, model) = await ClientAsync(ai, problems, AiTasks.Summary, job.Cancellation).ConfigureAwait(false);
        if (client == null) throw new InvalidOperationException(string.Join(" ", problems));
        var outcome = await FeedSummarizer.GenerateAsync(client, model, _env.SummaryPrompt, ai.Temperature, ai.Language, entry, job.Cancellation, m => job.Report(m)).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(outcome.Markdown)) throw new InvalidOperationException(outcome.Status);
        // Into the Inbox, as the apps do: the job's result only lives until the service restarts
        await SaveMarkdownAsync(FileNames.Sanitize(entry.Title + " - resumen"), outcome.Markdown).ConfigureAwait(false);
        return outcome.Markdown;
    }

    async Task<string> FeedTranslateAsync(FeedEntry entry, JobContext job) => (await TranslateEntryAsync(entry, job).ConfigureAwait(false)).ContentHtml;

    /// <summary>The article in Spanish: its title and its HTML, with the note that says it was translated.</summary>
    public async Task<FeedEntry> TranslateEntryAsync(FeedEntry entry, JobContext job)
    {
        var ai = _env.Ai();
        var problems = new List<string>();
        var (client, model) = await ClientAsync(ai, problems, AiTasks.Translate, job.Cancellation).ConfigureAwait(false);
        if (client == null) throw new InvalidOperationException(string.Join(" ", problems));
        var outcome = await FeedTranslator.TranslateAsync(client, model, _env.TranslationPrompt, ai.Temperature, entry, job.Cancellation, m => job.Report(m), PlatformServices.Log.Info, FeedTranslator.ResumeFolder(_env.DataDir)).ConfigureAwait(false);
        if (outcome.Result == null) throw new InvalidOperationException(outcome.Status);
        return outcome.Result.Entry;
    }

    // ---- ask your documents ----

    /// <summary>Answers a question from the passages of the indexed documents (the core's <see cref="AskService"/>); the answer is the job's result, with the documents it cites.</summary>
    async Task<string> AskAsync(string question, JobContext job)
    {
        var ai = _env.Ai();
        var problems = new List<string>();
        var (client, model) = await ClientAsync(ai, problems, AiTasks.Ask, job.Cancellation).ConfigureAwait(false);
        if (client == null) throw new InvalidOperationException(string.Join(" ", problems));

        var scope = _env.AskScope();
        var budget = Math.Max(2000, Math.Min(client.MaxInputChars - 3500, 18000));

        // By meaning too, where there is an index of it (the server): it finds what the words of the question do not say
        IReadOnlyList<SemanticPassage> bySense = null;
        if (_env.Semantic is { Ready: true } semantic)
        {
            job.Report("Buscando por el significado…");
            try
            {
                bySense = await semantic.SearchAsync(question, SemanticCandidates, job.Cancellation).ConfigureAwait(false);
                // Every passage has some similarity: only those close to the best one are about the question
                if (bySense.Count > 0) { var best = bySense.Max(p => p.Score); bySense = bySense.Where(p => p.Score >= best - SemanticMargin).ToList(); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { PlatformServices.Log.Warn("Preguntar: falló la búsqueda por significado; solo por palabras: " + ex.Message); }
        }
        var context = await AskService.BuildAsync(_env.Catalog, scope, question, budget, string.IsNullOrWhiteSpace(ai.Language) ? "español" : ai.Language, client, model,
            m => job.Report(m), job.Cancellation, null, bySense).ConfigureAwait(false);
        if (context.Sources.Count == 0)
            throw new InvalidOperationException(context.DocumentsFound == 0 ? "No encontré documentos relacionados con la pregunta." : "Los documentos que encontré no tienen texto con que responder.");

        job.Report("Consultando a " + client.DisplayName + " con " + context.Sources.Count + (context.Sources.Count == 1 ? " documento…" : " documentos…"));
        var answer = await client.CompleteAsync(context.System, context.Prompt, model, Math.Min(ai.Temperature, 0.3), job.Cancellation).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException("El modelo no respondió.");
        job.Links = context.Sources.Select(SourceLink).Where(l => l != null).ToList();
        var sources = string.Join("\n", context.Sources.Select(source => "- " + source.Label));
        return answer.Trim() + "\n\n**Documentos:**\n" + sources;
    }

    const int SemanticCandidates = 40;

    // multilingual-e5 gives every pair of texts 0.7 or more. Measured on 20/11/2026: the passage that answers scores 0.83–0.89 and the unrelated ones (other notes, videos of
    // the reader) stay 0.04 to 0.13 below the best; with 0.05 a recipe came along with a question about a rental deposit
    const double SemanticMargin = 0.04;

    /// <summary>How a client opens a source: an article by its number; a file by its index and its path inside it (the web turns those into an id of its own).</summary>
    JobLink SourceLink(AskSource source)
    {
        if (source.EntryId is long entry) return new JobLink { Number = source.Number, Name = source.Name, Kind = "article", EntryId = entry };
        if (string.IsNullOrEmpty(source.FullPath)) return null;
        var definition = _env.Catalog.Definitions().FirstOrDefault(d => string.Equals(d.Name, source.IndexName, StringComparison.OrdinalIgnoreCase))
                         ?? _env.Catalog.Definitions().FirstOrDefault(d => PathSemantics.IsWithinRoot(source.FullPath, Path.GetFullPath(d.BaseRoot)));
        if (definition == null) return null;
        var inbox = definition.PortableId == "{Inbox}";
        var root = inbox ? _env.InboxPath : definition.BaseRoot;
        var relative = Path.GetRelativePath(root, source.FullPath).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal)) return null;
        return new JobLink { Number = source.Number, Name = source.Name, Kind = "file", Index = definition.Name, Relative = relative, Inbox = inbox, Extension = Path.GetExtension(source.FullPath) };
    }

    /// <summary>"Gemini · model" of the cloud model a question about a document may go to, or null when this program has no cloud key.</summary>
    public string OnlineAskModel => AiClientFactory.OnlineLabel(_env.Ai(), provider => _env.OnlineSecret(provider));

    /// <summary>
    /// Answers a question about one document, with no search (the core's <see cref="AskService.BuildForFilesAsync"/>): the whole text when it fits in the model's
    /// budget, its best passages otherwise. <paramref name="online"/> sends it to the cloud model instead of the task's: the user asked for it for this question.
    /// </summary>
    async Task<string> AskFileAsync(string file, string question, bool online, JobContext job)
    {
        var ai = _env.Ai();
        var problems = new List<string>();
        var (client, model) = online
            ? AiClientFactory.CreateOnline(ai, provider => _env.OnlineSecret(provider), problems)
            : await ClientAsync(ai, problems, AiTasks.Ask, job.Cancellation).ConfigureAwait(false);
        if (client == null) throw new InvalidOperationException(string.Join(" ", problems));

        // A local model keeps the budget of a normal question; a cloud one takes all it admits, which is why it is asked for a long document
        var budget = Math.Max(2000, online ? client.MaxInputChars - 3500 : Math.Min(client.MaxInputChars - 3500, 18000));
        var context = await AskService.BuildForFilesAsync(_env.Catalog, new[] { file }, question, budget, string.IsNullOrWhiteSpace(ai.Language) ? "español" : ai.Language, client, model,
            m => job.Report(m), job.Cancellation).ConfigureAwait(false);
        if (context.Sources.Count == 0) throw new InvalidOperationException("El documento no tiene texto con que responder (si es un escaneado, pásale antes el OCR).");

        PlatformServices.Log.Info("Preguntar a «" + Path.GetFileName(file) + "»: " + client.DisplayName + " · " + model + (online ? " (online, pedido)" : ""));
        job.Report("Consultando a " + client.DisplayName + "…");
        var answer = await client.CompleteAsync(context.System, context.Prompt, model, Math.Min(ai.Temperature, 0.3), job.Cancellation).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException("El modelo no respondió.");
        return answer.Trim() + "\n\n— " + client.DisplayName + " · " + Scrinium.Ai.LlmModels.Used(client, model);
    }

    /// <summary>
    /// The client of a task. With <see cref="IJobEnvironment.CloudFallback"/> and a cloud key, a task on LM Studio goes to the cloud model when LM Studio does not answer now, and
    /// has it behind otherwise, in case it stops answering halfway.
    /// </summary>
    async Task<(ILlmClient Client, string Model)> ClientAsync(AiSettings ai, List<string> problems, string task, CancellationToken ct)
    {
        var (client, model) = AiClientFactory.Create(ai, provider => _env.Secret(provider), problems, task, null);
        if (!_env.CloudFallback || !AiClientFactory.UsesLocalModel(ai, task)) return (client, model);
        var cloudProblems = new List<string>();
        var (cloud, cloudModel) = AiClientFactory.CreateOnline(ai, provider => _env.OnlineSecret(provider), cloudProblems);
        if (cloud == null)
        {
            PlatformServices.Log.Warn("IA: el respaldo en la nube está activado, pero no se puede usar: " + string.Join(" ", cloudProblems));
            return (client, model);
        }
        if (client == null || !await AiClientFactory.LocalModelAnswersAsync(ai, task, ct).ConfigureAwait(false))
        {
            PlatformServices.Log.Warn("IA: LM Studio no responde; «" + task + "» usa el modelo online de respaldo (" + cloud.DisplayName + " · " + cloudModel + ")");
            problems.Clear();
            return (cloud, cloudModel);
        }
        return (new FallbackLlmClient(client, model, cloud, cloudModel, null, "el modelo online de respaldo"), model);
    }

    // ---- capture ----

    async Task<string> CaptureAsync(string url, JobContext job)
    {
        job.Report("Descargando la página…");
        var article = await new FullArticleFetcher(SafeWeb.Client).FetchPageAsync(url, job.Cancellation).ConfigureAwait(false);
        job.Report("Guardando la nota con sus imágenes…");
        var markdown = await MarkdownExport.FromArticleAsync(article, url, SafeWeb.Client, job.Cancellation).ConfigureAwait(false);
        var title = string.IsNullOrWhiteSpace(article.Title) ? new Uri(url).Host : article.Title;
        var saved = await SaveMarkdownAsync(FileNames.Sanitize(title.Length > 120 ? title[..120] : title), markdown).ConfigureAwait(false);
        return Path.GetFileName(saved);
    }

    async Task<string> SaveMarkdownAsync(string stem, string markdown)
    {
        var inbox = _env.InboxPath;
        Directory.CreateDirectory(inbox);
        var target = FileOps.UniquePath(Path.Combine(inbox, (stem.Length > 0 ? stem : "Nota " + DateTime.Now.ToString("yyyy-MM-dd HH.mm")) + ".md"), false);
        var temp = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temp, markdown, new UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(temp, target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        try { await _env.Catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(target, target) }, false).ConfigureAwait(false); }
        catch (Exception ex) { PlatformServices.Log.Warn("Índice tras crear " + target, ex); }
        PlatformServices.Log.Info("Trabajo: creado " + target);
        _env.Created(target);
        return target;
    }

    string ExtractText(string full, CancellationToken ct) =>
        _env.Catalog.Extractors.TryGet(Path.GetExtension(full), out var extractor) ? extractor.ExtractFile(full, ct) ?? "" : "";
}

/// <summary>The words of a video and where they came from («los subtítulos del vídeo (en)», «Whisper (ggml-large-v3-turbo)»).</summary>
public sealed record VideoText(string Text, string Source);
