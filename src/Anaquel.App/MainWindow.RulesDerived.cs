using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Feeds;

namespace Anaquel
{
    /// <summary>
    /// The rule actions that make a new document from a file and leave the file alone: <b>OCR a PDF</b>, <b>Resumir</b>, <b>Traducir (mismo formato)</b> and <b>Transcribir</b>.
    /// They are slow (recognition, language model, Whisper), so the rules only queue them and they run afterwards, one at a time, in the background, reporting in the status bar.
    /// Each result is related to the file it came from (<see cref="DocRelations"/>).
    /// </summary>
    public partial class MainWindow
    {
        readonly DeriveJobRunner _deriveRunner = new DeriveJobRunner();

        /// <summary>Makes the documents the rules queued, one at a time (see <see cref="DeriveJobRunner"/>); the documents themselves are made on the UI thread, as they always were.</summary>
        async Task RunDerivedJobsAsync(List<DeriveJob> jobs)
        {
            var batch = await _deriveRunner.RunAsync(jobs,
                (job, folder, progress) => Dispatcher.InvokeAsync(() =>
                    job.Action == "Ocr" ? DeriveOcrAsync(job, progress)
                    : job.Action == "Summarize" ? DeriveSummaryAsync(job, progress)
                    : job.Action == "Transcribe" ? DeriveTranscriptionAsync(job, progress)
                    : DeriveTranslationAsync(job, progress)).Task.Unwrap(),
                message => Dispatcher.BeginInvoke(new Action(() => Status.Text = message)),
                (job, path) =>
                {
                    _arrivals?.MarkHandled(new[] { path }); // what the rules produce is not a new arrival: it must not start another round on itself
                    CacheMirror.Copy(_config.CacheFolder, path, false);
                    DocRelations.Add(path, job.Path, DeriveJobRunner.RelationKind(job.Action));
                });

            if (batch.Created.Count > 0)
            {
                _ = IndexAfterTransferAsync(batch.Created.ConvertAll(f => new KeyValuePair<string, string>(f, f)), false);
                RefreshTreeFolders(batch.Created.Select(System.IO.Path.GetDirectoryName).Distinct().ToArray());
                _ = _list.RefreshAsync();
            }
            Status.Text = batch.Summary;
        }

        string DeriveFolder(DeriveJob job)
        {
            var folder = job.Folder ?? System.IO.Path.GetDirectoryName(job.Path);
            Directory.CreateDirectory(folder);
            return folder;
        }

        async Task<DeriveResult> DeriveOcrAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            if (!(OcrService.IsPdf(file) || OcrService.IsImage(file))) return new DeriveResult { Skipped = "no es un PDF ni una imagen" };
            if (!OcrService.Languages().Any(l => l.Installed)) throw new InvalidOperationException("Windows no tiene ningún idioma de OCR instalado (Configuración › OCR)");

            // A PDF that already has its text gains nothing from being recognised again
            if (OcrService.IsPdf(file))
            {
                var existing = await Task.Run(() => ReadDocumentText(file));
                if (existing != null && existing.Trim().Length > 200) return new DeriveResult { Skipped = "ya tiene texto" };
            }

            var target = FileOps.UniquePath(System.IO.Path.Combine(DeriveFolder(job), Scrinium.Search.FileNames.Sanitize(System.IO.Path.GetFileNameWithoutExtension(file)) + " - OCR.pdf"), false);
            var outcome = await _ocr.MakeSearchablePdfAsync(file, target, progress, CancellationToken.None);
            if (outcome.Text.Length == 0) { try { File.Delete(target); } catch (IOException) { } return new DeriveResult { Skipped = "no se reconoció texto" }; }
            return new DeriveResult { Path = target };
        }

        async Task<DeriveResult> DeriveSummaryAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            var text = await Task.Run(() => ReadDocumentText(file));
            if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 200) return new DeriveResult { Skipped = "no tiene texto suficiente para resumir" };

            var problems = new List<string>();
            var created = AiSetup.Create(_config, _secrets, problems, AiTasks.Summary);
            if (created.Client == null || problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));

            var entry = DocumentEntry(file, text);
            var outcome = await FeedSummarizer.GenerateAsync(created.Client, created.Model, _config.SummaryPrompt, _config.Ai.Temperature, _config.Ai.Language,
                entry, CancellationToken.None, message => progress.Report(message));
            if (outcome.Markdown == null) return new DeriveResult { Skipped = outcome.Status };

            var saved = FeedSummaryStore.Save(_config, entry, outcome.Markdown, System.IO.Path.GetFileNameWithoutExtension(file) + " - resumen", null, DeriveFolder(job));
            return new DeriveResult { Path = saved };
        }

        /// <summary>Audio a rule can transcribe: phone voice memos (m4a, WhatsApp's opus/ogg, Android's amr/3gp), recordings and the sound of a video.</summary>
        static readonly HashSet<string> TranscribableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".m4a", ".mp3", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wma", ".webm", ".caf", ".amr", ".3gp", ".m4b", ".mp4", ".mov", ".mkv",
        };

        /// <summary>
        /// The audio's words as «nombre.md» (Whisper, in this computer), related to it as its transcription. Any format ffmpeg reads is turned into the 16 kHz
        /// mono WAV Whisper wants, in a temporary folder. With «… y poner también un resumen» of Configuración › Audio, the AI's summary goes first, as in the notes.
        /// </summary>
        async Task<DeriveResult> DeriveTranscriptionAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            if (!TranscribableExtensions.Contains(System.IO.Path.GetExtension(file))) return new DeriveResult { Skipped = "no es un audio" };
            // An audio note transcribes itself when it is saved; a rule over the Inbox would see it arrive too
            if (_transcribing.Contains(file)) return new DeriveResult { Skipped = "ya se está transcribiendo" };
            if (DocRelations.DerivativesOf(file).Any(d => d.Value == "transcripción")) return new DeriveResult { Skipped = "ya tiene su transcripción" };

            var audio = _config.Audio;
            var tools = Scrinium.Audio.AudioTools.Locate(Config.Dir, audio.ToolsFolder, audio.WhisperModelFile);
            if (!tools.ModelExists) throw new InvalidOperationException("falta el modelo de Whisper (Configuración › Audio › Descargar herramientas)");
            if (tools.Ffmpeg == null) throw new InvalidOperationException("falta ffmpeg (Configuración › Audio › Descargar herramientas)");

            var work = System.IO.Path.Combine(Config.Dir, "temp", "transcribir-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            _transcribing.Add(file);
            try
            {
                progress.Report("Preparando «" + System.IO.Path.GetFileName(file) + "» para transcribir…");
                var seconds = await Scrinium.Audio.ProcessRunner.ProbeDurationAsync(tools.Ffmpeg, file, CancellationToken.None);
                var wav16 = System.IO.Path.Combine(work, "audio16.wav");
                var exit = await Scrinium.Audio.ProcessRunner.RunAsync(tools.Ffmpeg,
                    new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-y", "-i", file, "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav16 },
                    line => AppLog.Info("Transcripción, ffmpeg: " + line), CancellationToken.None);
                if (exit != 0 || !File.Exists(wav16)) return new DeriveResult { Skipped = "ffmpeg no pudo leer el audio (código " + exit + ")" };

                var md = await WriteTranscriptionAsync(file, wav16, seconds, DeriveFolder(job), "Transcripción — " + System.IO.Path.GetFileNameWithoutExtension(file), audio.SummarizeNotes, progress);
                return md != null ? new DeriveResult { Path = md } : new DeriveResult { Skipped = "no tiene palabras que transcribir" };
            }
            finally
            {
                _transcribing.Remove(file);
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        async Task<DeriveResult> DeriveTranslationAsync(DeriveJob job, IProgress<string> progress)
        {
            var file = job.Path;
            var problems = new List<string>();
            var created = AiSetup.Create(_config, _secrets, problems, AiTasks.Translate);
            if (created.Client == null || problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));

            var profile = _feeds.CurrentProfile;
            var css = await _feeds.LoadCssAsync(profile, _cssOverride);
            var translation = await TranslateFileAsync(file, created.Client, created.Model, css, profile, DeriveFolder(job), CancellationToken.None, message => progress.Report(message));
            return translation.Path != null ? new DeriveResult { Path = translation.Path } : new DeriveResult { Skipped = translation.Problem };
        }
    }
}
