using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using System.Windows;

namespace Anaquel
{
    /// <summary>"OCR" button: recognise the text of the selected scanned PDFs and images; the text is kept and, for PDFs, indexed.</summary>
    public partial class MainWindow
    {
        readonly OcrService _ocr;

        /// <summary>The installed languages, each with «Reconocer el texto» and «OCR a PDF», for a document whose language is known and not among the active ones.</summary>
        void FillOcrLanguageMenu()
        {
            _ocrLanguageItem.Items.Clear();
            var installed = OcrService.Languages().Where(l => l.Installed).ToList();
            if (installed.Count == 0)
            {
                _ocrLanguageItem.Items.Add(new MenuItem { Header = "No hay idiomas de OCR instalados (Configuración › OCR)", IsEnabled = false });
                return;
            }

            foreach (var language in installed)
            {
                var key = language.Key;
                var item = new MenuItem { Header = language.Title };
                item.Items.Add(Entry("Reconocer el texto (OCR)", () => RunOcr(key), PackIconKind.TextRecognition));
                item.Items.Add(Entry("OCR a PDF", () => { var task = RunOcrPdfAsync(key); }, PackIconKind.FileSearchOutline));
                _ocrLanguageItem.Items.Add(item);
            }
        }

        /// <param name="language">Two-letter key of a language chosen by hand («OCR en un idioma concreto»); null = the active languages.</param>
        void RunOcr(string language = null)
        {
            var files = SelectedFiles().Where(f => OcrService.IsPdf(f) || OcrService.IsImage(f)).ToList();
            if (files.Count == 0) { Status.Text = "Selecciona PDFs o imágenes (png, jpg, tif, bmp, gif) para reconocer su texto."; return; }
            if (!EnsureOcrLanguage()) return;

            var queued = 0;
            var problems = new List<string>();
            foreach (var file in files)
            {
                OcrOutcome outcome = null;
                if (EnqueueOcr("texto|" + file, "ocr-text", "Leer el texto de «" + Path.GetFileName(file) + "»", async job =>
                    {
                        outcome = await _ocr.RecognizeAsync(file, new Progress<string>(m => job.Report(m)), job.Cancellation, language).ConfigureAwait(false);
                        return files.Count == 1 ? "texto listo para revisar" : "";
                    }, _ =>
                    {
                        // The text is cached now: index the file again so a PDF becomes searchable by its content
                        if (OcrService.IsPdf(file)) { var task = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(file, file) }, false, ours: false); }
                        if (files.Count == 1) ShowOcrResult(file, outcome);
                    })) queued++;
                else problems.Add(Path.GetFileName(file) + ": ya está en la cola");
            }
            ReportQueued(queued, problems);
        }

        readonly HashSet<string> _queuedOcr = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>One more job in the queue shared with «En segundo plano»; false when the same one is already waiting or running.</summary>
        /// <param name="done">In the window's thread, only when it ended well.</param>
        bool EnqueueOcr(string key, string kind, string title, Func<Scrinium.Core.JobContext, Task<string>> work, Action<Scrinium.Core.JobInfo> done)
        {
            if (!_queuedOcr.Add(key)) return false;
            Directory.CreateDirectory(Config.InboxPath);
            var job = _backgroundJobs.Enqueue(kind, title, work);
            AppLog.Info("En la cola: " + title);
            _ = FollowBackgroundJobAsync(job.Id, title, job.Version, info =>
            {
                _queuedOcr.Remove(key);
                if (info.State == Scrinium.Core.JobStates.Done) done(info);
            });
            return true;
        }

        void ReportQueued(int queued, List<string> problems)
        {
            var waiting = _backgroundJobs.Pending;
            var text = queued == 0 ? "No se añadió nada a la cola." : queued == 1 && waiting <= 1 ? "OCR en marcha; puedes seguir con otra cosa."
                : (queued == 1 ? "OCR añadido" : queued + " OCR añadidos") + " a la cola (" + waiting + " en total). Se ven y se cancelan en Trabajos.";
            Status.Text = text + (problems.Count > 0 ? " " + string.Join("; ", problems) : "");
        }

        void ShowOcrResult(string file, OcrOutcome outcome)
        {
            if (outcome.Text.Length == 0) { Status.Text = "OCR de «" + Path.GetFileName(file) + "»: no se reconoció texto."; return; }
            new OcrResultWindow(file, outcome, text => SaveOcrText(file, text)) { Owner = this, ShowActivated = false }.Show(); // it may have waited behind others: the keyboard stays where the person is
        }

        /// <summary>The recognised text as a .txt in the Inbox, next to the other documents.</summary>
        string SaveOcrText(string file, string text)
        {
            Directory.CreateDirectory(Config.InboxPath);
            var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Scrinium.Search.FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + " - OCR.txt"), false);
            File.WriteAllText(target, text, new System.Text.UTF8Encoding(true));
            CacheMirror.Copy(_config.CacheFolder, target, false);
            OwnChanges.Changed(target);
            AppLog.Info("OCR: texto guardado en " + target);
            DocRelations.Add(target, file, "ocr");
            return target;
        }
    }
}
