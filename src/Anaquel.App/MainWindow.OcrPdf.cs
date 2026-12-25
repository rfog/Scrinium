using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>"OCR a PDF" button: a searchable copy (original look + invisible text) of each selected scanned PDF or image, in the Inbox.</summary>
    public partial class MainWindow
    {
        bool _preparingOcr; // looking at the files and asking, before they enter the queue

        /// <param name="language">Two-letter key of a language chosen by hand («OCR en un idioma concreto»); null = the active languages.</param>
        async Task RunOcrPdfAsync(string language = null)
        {
            if (_preparingOcr) return;
            var selected = SelectedPaths();
            var files = selected.Where(File.Exists).Where(f => OcrService.IsPdf(f) || OcrService.IsImage(f)).ToList();

            // Nothing picked (or one folder picked): a folder that is almost all page images is a scanner dump, and becomes ONE PDF
            if (files.Count == 0)
            {
                var folder = selected.Count == 1 && Directory.Exists(selected[0]) ? selected[0]
                    : selected.Count == 0 && ResultsPanel.Visibility != Visibility.Visible && ListHost.Visibility == Visibility.Visible && Directory.Exists(_current) ? _current : null;
                if (folder != null) { RunOcrFolderPdf(folder, language); return; }
                Status.Text = "Selecciona PDFs escaneados o imágenes (png, jpg, tif, bmp, gif) para crear su PDF con texto, o sitúate en una carpeta de páginas escaneadas para crear un único PDF con todas.";
                return;
            }

            if (!EnsureOcrLanguage()) return;

            (int Thickness, int Background)? scan = null;
            _preparingOcr = true;
            try
            {
                // Asked once, before anything enters the queue
                Status.Text = "OCR a PDF: mirando si son páginas escaneadas…";
                var scanned = await Task.Run(() => files.Where(f => OcrService.IsPdf(f) && Scrinium.Search.Scan.ScannedPdf.OnlyScannedPages(f)).ToList());
                if (scanned.Count > 0)
                {
                    scan = ScanOptionsWindow.Ask(this, "OCR a PDF", (scanned.Count == 1 ? "«" + Path.GetFileName(scanned[0]) + "» es un PDF de páginas escaneadas." : scanned.Count + " PDF son de páginas escaneadas.")
                        + " Se creará una copia con texto y sus páginas comprimidas.", _config.Ocr.ScanThickness, _config.Ocr.ScanBackground);
                    if (scan == null) { Status.Text = "OCR a PDF cancelado."; return; }
                }
            }
            finally { _preparingOcr = false; }

            var queued = 0;
            var problems = new List<string>();
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (EnqueueOcrPdf(file, Path.GetFileNameWithoutExtension(file), "OCR a PDF de «" + name + "»", async (target, job) =>
                    {
                        var outcome = await _ocr.MakeSearchablePdfAsync(file, target, new Progress<string>(m => job.Report(m)), job.Cancellation, language, scan?.Thickness, scan?.Background).ConfigureAwait(false);
                        if (outcome.Text.Length > 0) return outcome.NotCompressed.Length > 0 ? " (sin comprimir: " + outcome.NotCompressed + ")" : "";
                        File.Delete(target);
                        throw new InvalidOperationException("no se reconoció texto.");
                    })) queued++;
                else problems.Add(name + ": ya está en la cola");
            }
            ReportQueued(queued, problems);
        }

        /// <param name="write">Makes the PDF at the path it is given and returns what to add to the name of the result, or empty.</param>
        bool EnqueueOcrPdf(string source, string name, string title, Func<string, Scrinium.Core.JobContext, Task<string>> write)
        {
            string created = null;
            return EnqueueOcr("pdf|" + source, "ocr", title, async job =>
            {
                if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("el original ya no está donde estaba.");
                var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Scrinium.Search.FileNames.Sanitize(name) + " - OCR.pdf"), false);
                var note = await write(target, job).ConfigureAwait(false);
                created = target;
                return Path.GetFileName(target) + note;
            }, _ =>
            {
                CacheMirror.Copy(_config.CacheFolder, created, false);
                DocRelations.Add(created, source, "ocr");
                var task = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(created, created) }, false);
            });
        }

        bool EnsureOcrLanguage()
        {
            if (OcrService.Languages().Any(l => l.Installed)) return true;
            Status.Text = "Windows no tiene ningún idioma de OCR instalado: Configuración › OCR explica cómo añadirlos.";
            OpenSettings("ocr");
            return false;
        }

        /// <summary>All the page images of a folder (natural name order, sideways pages turned upright) as one searchable PDF in the Inbox.</summary>
        void RunOcrFolderPdf(string folder, string language = null)
        {
            Scrinium.Search.Extraction.ImageFolder.Analysis analysis;
            try { analysis = Scrinium.Search.Extraction.ImageFolder.Analyze(folder); }
            catch (Exception ex) { Status.Text = "No se pudo leer la carpeta: " + ex.Message; return; }

            var folderName = Path.GetFileName(folder.TrimEnd((char)92, (char)47));
            if (!analysis.LooksScanned)
            {
                Status.Text = "«" + folderName + "» no parece una carpeta de páginas escaneadas (" + (int)Math.Round(analysis.Share * 100) + " % de imágenes; hace falta al menos "
                    + (int)Math.Round(Scrinium.Search.Extraction.ImageFolder.MinimumShare * 100) + " %). Selecciona los ficheros que quieras convertir.";
                return;
            }
            if (!EnsureOcrLanguage()) return;

            // The usual values of Configurar › OCR come preselected: Enter alone goes on, Escape gives up
            var ocr = _config.Ocr;
            var chosen = ScanOptionsWindow.Ask(this, "OCR a PDF de la carpeta", "«" + folderName + "»: " + analysis.Images.Count + " imágenes en un solo PDF con texto.", ocr.ScanThickness, ocr.ScanBackground);
            if (chosen == null) { Status.Text = "OCR de la carpeta cancelado."; return; }

            var added = EnqueueOcrPdf(folder, folderName.Length > 0 ? folderName : "Escaneo", "OCR a PDF de la carpeta «" + folderName + "»", async (target, job) =>
            {
                var outcome = await _ocr.MakeSearchablePdfFromImagesAsync(analysis.Images, target, new Progress<string>(m => job.Report(m)), job.Cancellation,
                    chosen.Value.Thickness, chosen.Value.Background, language).ConfigureAwait(false);
                var notes = new List<string>();
                if (outcome.Rotated > 0) notes.Add(outcome.Rotated + " página(s) enderezada(s)");
                if (outcome.Unreadable > 0) notes.Add(outcome.Unreadable + " imagen(es) ilegible(s) omitida(s)");
                if (analysis.Others > 0) notes.Add(analysis.Others + " fichero(s) que no son imágenes, sin incluir");
                return notes.Count > 0 ? " (" + string.Join("; ", notes) + ")" : "";
            });
            ReportQueued(added ? 1 : 0, added ? new List<string>() : new List<string> { folderName + ": ya está en la cola" });
        }
    }
}
