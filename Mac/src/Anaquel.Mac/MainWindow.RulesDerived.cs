using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Security;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;
using Scrinium.Audio;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    /// <summary>
    /// The rule actions that make a new document from a file and leave the file alone (port of Anaquel 1.11.0 and 1.24.6): <b>OCR a PDF</b>, <b>Resumir</b>,
    /// <b>Traducir (mismo formato)</b> and <b>Transcribir</b>. They are slow (recognition, language model, Whisper), so the rules only queue them and they run here afterwards, one at a time, in
    /// the background, reporting in the status bar. Each result goes next to the original (or to the rule's folder), is related to it and indexed, and is
    /// marked as handled so the Inbox rules do not process it again.
    /// </summary>
    private async Task RunDerivedJobsAsync(IReadOnlyList<DeriveJob> jobs)
    {
        if (jobs.Count == 0) return;
        var batch = await _deriveRunner.RunAsync(jobs,
            // The documents are made on the UI thread, as they always were: the AI clients may ask a question in a window
            (job, folder, progress) => Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var (path, skipped) = job.Action switch
                {
                    "Ocr" => await DeriveOcrAsync(job.Path, folder),
                    "Summarize" => await DeriveSummaryAsync(job.Path, folder),
                    "Transcribe" => await DeriveTranscriptionAsync(job.Path, folder),
                    _ => await DeriveTranslationAsync(job.Path, folder),
                };
                return new DeriveResult { Path = path, Skipped = skipped };
            }),
            message => Dispatcher.UIThread.Post(() => _status.Text = message),
            (job, path) =>
            {
                _arrivals?.MarkHandled(new[] { path }); // what the rules produce is not a new arrival: it must not start another round on itself
                Dispatcher.UIThread.Post(() => MirrorGeneratedFile(path));
                Relate(path, job.Path, DeriveJobRunner.RelationKind(job.Action));
            });
        if (batch.Created.Count > 0)
        {
            RefreshTree();
            ShowCurrentFolder();
        }
        _status.Text = batch.Summary;
    }

    private static string UniqueIn(string folder, string stem, string extension)
    {
        var target = Path.Combine(folder, stem + extension);
        for (var copy = 2; File.Exists(target) || Directory.Exists(target); copy++) target = Path.Combine(folder, $"{stem} ({copy}){extension}");
        return target;
    }

    private async Task<(string? Path, string Skipped)> DeriveOcrAsync(string file, string folder)
    {
        if (!MacVisionOcrProvider.SupportsPath(file)) return (null, "no es un PDF ni una imagen");
        var isPdf = string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase);
        // A PDF that already has its text gains nothing from being recognised again
        if (isPdf && (await ExtractSuggestionTextAsync(file)).Trim().Length > 200) return (null, "ya tiene texto");
        var target = UniqueIn(folder, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file) + " - OCR"), ".pdf");
        var written = await Task.Run(() => _ocrProvider.MakeSearchablePdfAsync(new[] { file }, target, null, null, false, null, CancellationToken.None));
        if (string.IsNullOrWhiteSpace(written.Text)) { File.Delete(target); return (null, "no se reconoció texto"); }
        return (target, "");
    }

    private async Task<(string? Path, string Skipped)> DeriveSummaryAsync(string file, string folder)
    {
        var text = await ExtractSuggestionTextAsync(file);
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 200) return (null, "no tiene texto suficiente para resumir");
        if (text.Length > 100_000) return (null, "supera el límite de 100 000 caracteres");
        var ai = await CreateAiClientAsync("summary");
        var entry = DocumentEntry(file, text, await OriginalLinkAsync(file));
        var outcome = await FeedSummarizer.GenerateAsync(ai.Client, ai.Model, _config.AiSummaryPrompt, ai.Temperature, _config.AiLanguage, entry,
            CancellationToken.None, message => Dispatcher.UIThread.Post(() => _status.Text = $"«{Path.GetFileName(file)}»: {message}"));
        if (string.IsNullOrWhiteSpace(outcome.Markdown)) return (null, outcome.Status);
        var saved = SaveNote(FileNames.Sanitize(Path.GetFileNameWithoutExtension(file) + " - resumen"), outcome.Markdown, folder);
        return (Path.Combine(folder, saved), "");
    }

    /// <summary>Audio a rule can transcribe: phone voice memos (m4a, WhatsApp's opus/ogg, Android's amr/3gp), recordings and the sound of a video.</summary>
    private static readonly HashSet<string> TranscribableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".m4a", ".mp3", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wma", ".webm", ".caf", ".amr", ".3gp", ".m4b", ".mp4", ".mov", ".mkv",
    };

    /// <summary>
    /// The audio's words as «nombre.md» (Whisper, in this Mac), related to it as its transcription (Anaquel 1.24.6). Any format ffmpeg reads is turned
    /// into the 16 kHz mono WAV Whisper wants, in a temporary folder. With «resumir las notas» in the audio settings, the AI's summary goes first.
    /// </summary>
    private async Task<(string? Path, string Skipped)> DeriveTranscriptionAsync(string file, string folder)
    {
        if (!TranscribableExtensions.Contains(Path.GetExtension(file))) return (null, "no es un audio");
        // An audio note transcribes itself when it is saved; a rule over the Inbox would see it arrive too
        if (_transcribing.Contains(file)) return (null, "ya se está transcribiendo");
        if (Relations.DerivativesOf(file).Any(item => item.Kind == "transcripción")) return (null, "ya tiene su transcripción");
        var settings = _config.Audio;
        var tools = AudioTools.Locate(_dataDirectory, settings.ToolsFolder, settings.WhisperModelFile);
        if (!tools.ModelExists) throw new InvalidOperationException("falta el modelo de Whisper (Configurar audio…)");
        if (string.IsNullOrEmpty(tools.Ffmpeg)) throw new InvalidOperationException("falta ffmpeg (Configurar audio…)");

        var work = Path.Combine(_dataDirectory, "Temp", "transcribir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        _transcribing.Add(file);
        try
        {
            _status.Text = $"Preparando «{Path.GetFileName(file)}» para transcribir…";
            var seconds = await ProcessRunner.ProbeDurationAsync(tools.Ffmpeg, file, CancellationToken.None);
            var wav16 = Path.Combine(work, "audio16.wav");
            var exit = await ProcessRunner.RunAsync(tools.Ffmpeg,
                new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", file, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 },
                line => MacAppLog.Info("Transcripción, ffmpeg: " + line), CancellationToken.None);
            if (exit != 0 || !File.Exists(wav16)) return (null, $"ffmpeg no pudo leer el audio (código {exit})");
            var note = await WriteTranscriptionAsync(file, wav16, seconds, folder, "Transcripción — " + Path.GetFileNameWithoutExtension(file),
                "regla de transcripción", settings.SummarizeNotes);
            return note is null ? (null, "no tiene palabras que transcribir") : (note, "");
        }
        finally
        {
            _transcribing.Remove(file);
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<(string? Path, string Skipped)> DeriveTranslationAsync(string file, string folder)
    {
        var kind = DocumentTranslator.KindOf(Path.GetExtension(file));
        if (kind != DocumentKind.None)
        {
            var same = await TranslateSameFormatAsync(file, kind, await CreateAiClientAsync("translate"), folder, CancellationToken.None,
                message => Dispatcher.UIThread.Post(() => _status.Text = $"«{Path.GetFileName(file)}»: {message}"));
            return same.Path is null ? (null, same.Problem ?? "no se tradujo") : (same.Path, "");
        }
        var ai = await CreateAiClientAsync("translate");
        if (PdfTranslator.Handles(file))
        {
            var pdf = await TranslatePdfAsync(file, ai, folder, CancellationToken.None, message => Dispatcher.UIThread.Post(() => _status.Text = $"«{Path.GetFileName(file)}»: {message}"));
            if (!pdf.NotRewritable) return pdf.Path is null ? (null, pdf.Problem ?? "no se tradujo") : (pdf.Path, "");
        }
        var text = await ExtractSuggestionTextAsync(file);
        if (string.IsNullOrWhiteSpace(text)) return (null, "no tiene texto; si es un escaneo, aplica OCR antes");
        var translation = await FeedTranslator.TranslateAsync(ai.Client, ai.Model, _config.AiTranslationPrompt, ai.Temperature, DocumentEntry(file, text),
            CancellationToken.None, message => Dispatcher.UIThread.Post(() => _status.Text = $"«{Path.GetFileName(file)}»: {message}"), MacAppLog.Info, FeedTranslator.ResumeFolder(_dataDirectory));
        if (translation.Result is null) return (null, translation.Status);
        var html = ArticleHtmlBuilder.Build(translation.Result.Entry,
            "body{font:11pt/1.55 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a}article{max-width:760px;margin:0 auto}p{margin:.6em 0}");
        var temp = Path.Combine(folder, ".translation-" + Guid.NewGuid().ToString("N") + ".pdf.tmp");
        try
        {
            await _pdfRenderer.RenderAsync(html, temp, PdfProfile.Defaults()[0], CancellationToken.None);
            return (Path.Combine(folder, MovePdfToFolder(temp, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + "_ES", folder)), "");
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    /// <summary>A document as an «article», which is what the summary and translation of the feeds work on.</summary>
    private static FeedEntry DocumentEntry(string file, string text, string link = "")
    {
        var body = "<article>" + string.Join("\n", text.Split('\n').Select(line => "<p>" + WebUtility.HtmlEncode(line) + "</p>")) + "</article>";
        return new FeedEntry("document-" + Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(file), link, File.GetLastWriteTime(file), "", body, "Documento").WithOriginalUrl(link.Length > 0 ? DocumentSourceUrl.Find(file) : "");
    }
}
