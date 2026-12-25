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
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private void UpdateOcrToggleLabel()
    {
        _ocrToggleButton.Content = _ocrProvider.Enabled ? "OCR Vision: Activado" : "OCR Vision: Desactivado";
        _ocrToggleButton.Classes.Set(MacIcons.OnClass, _ocrProvider.Enabled);
    }

    private void ToggleOcr()
    {
        _ocrProvider.Enabled = !_ocrProvider.Enabled;
        _config.OcrEnabled = _ocrProvider.Enabled;
        SaveConfig();
        UpdateOcrToggleLabel();
        _status.Text = _ocrProvider.Enabled ? "OCR Vision activado para la indexación." : "OCR Vision desactivado para la indexación.";
    }

    private async Task ConfigureOcrAsync()
    {
        var selection = await new MacOcrSettingsDialog(MacOcrLanguages.Effective(_config.OcrActive, _config.OcrSpanish, _config.OcrEnglish, _config.OcrFrench), _config.OcrMaxPages,
                _config.OcrRenderWidth, _config.ScanThickness, _config.ScanBackground, _config.ScanRemoveSpecks)
            .ShowDialog<MacOcrSettingsSelection?>(this);
        if (selection is null) return;
        _config.OcrActive = selection.Active.ToList();
        _config.OcrSpanish = selection.Active.Contains("es");
        _config.OcrEnglish = selection.Active.Contains("en");
        _config.OcrFrench = selection.Active.Contains("fr");
        _config.OcrMaxPages = selection.MaxPages;
        _config.OcrRenderWidth = selection.RenderWidth;
        _config.ScanThickness = selection.ScanThickness;
        _config.ScanBackground = selection.ScanBackground;
        _config.ScanRemoveSpecks = selection.ScanRemoveSpecks;
        _ocrProvider.Spanish = _config.OcrSpanish;
        _ocrProvider.English = _config.OcrEnglish;
        _ocrProvider.French = _config.OcrFrench;
        _ocrProvider.Active = selection.Active;
        _ocrProvider.MaxPages = selection.MaxPages;
        _ocrProvider.RenderWidth = selection.RenderWidth;
        _ocrProvider.ScanThickness = selection.ScanThickness;
        _ocrProvider.ScanBackground = selection.ScanBackground;
        _ocrProvider.ScanRemoveSpecks = selection.ScanRemoveSpecks;
        SaveConfig();
        _status.Text = $"Ajustes OCR guardados: {string.Join(", ", selection.Active.Select(key => MacOcrLanguages.NameOf(key).ToLowerInvariant()))}; " +
            (selection.MaxPages == 0 ? "todas las páginas" : $"máximo {selection.MaxPages} páginas por PDF") + ". Los índices existentes conservan sus resultados; usa «Reconstruir índice» para aplicar la configuración al contenido ya indexado.";
    }

    /// <summary>Preparing an OCR (the questions before it enters the queue): a second click meanwhile would ask everything twice.</summary>
    private bool _preparingOcr;

    /// <param name="language">A language chosen by hand («OCR en un idioma concreto»); null = the active ones.</param>
    private async Task RecognizeSelectedTextAsync(string? language = null)
    {
        var files = GetSelectedCopyPaths().Where(File.Exists).Where(MacVisionOcrProvider.SupportsPath).ToArray();
        if (files.Length == 0 || _preparingOcr) return;
        _preparingOcr = true;
        var problems = new List<string>();
        var queued = 0;
        try
        {
            foreach (var file in files)
            {
                try
                {
                    var (ready, password) = await AskForOcrAsync(file, problems);
                    if (!ready) continue;
                    var alone = files.Length == 1;
                    string text = "";
                    var pages = 0;
                    var title = $"Leer el texto de «{Path.GetFileName(file)}»";
                    if (EnqueueOcr("texto|" + file, "ocr-text", title, job =>
                        {
                            using var forced = language is null ? null : _ocrProvider.ForceLanguage(language);
                            job.Report("Reconociendo el texto…");
                            var document = _ocrProvider.RecognizeDetailedNow(file, password, job.Cancellation);
                            job.Cancellation.ThrowIfCancellationRequested();
                            text = string.Join(Environment.NewLine + Environment.NewLine,
                                document.Pages.Select(page => page.Text).Where(value => !string.IsNullOrWhiteSpace(value)));
                            pages = document.Pages.Count;
                            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("no se reconoció texto.");
                            return alone ? "texto listo para revisar" : Path.GetFileName(SaveRecognizedOcrText(file, text));
                        }, info =>
                        {
                            // The OCR cache has now the text of a source whose index entry had none: its words are searchable at once
                            _ = RefreshIndexesForPathsAsync(new[] { file }, reportStatus: false, ours: false);
                            if (!alone) { MirrorGeneratedFile(Path.Combine(_inboxDirectory, info.Result)); ShowNewInInbox(); return; }
                            // It may have waited behind others: it opens without taking the keyboard from what is being done now
                            new MacOcrResultWindow(file, pages, text, corrected =>
                            {
                                var saved = SaveRecognizedOcrText(file, corrected);
                                MirrorGeneratedFile(saved);
                                ShowNewInInbox();
                                _status.Text = $"Texto OCR revisado y guardado en Inbox: {Path.GetFileName(saved)}.";
                                return saved;
                            }) { ShowActivated = false }.Show(this);
                        })) queued++;
                    else problems.Add(Path.GetFileName(file) + ": ya está en la cola");
                }
                catch (Exception ex) { problems.Add(Path.GetFileName(file) + ": " + ex.Message); }
            }
        }
        finally { _preparingOcr = false; }
        ReportQueued(queued, problems);
    }

    /// <summary>Whether the file may be read (cloud) and the password of a protected PDF: what only the person can answer, before it enters the queue.</summary>
    private async Task<(bool Ready, string? Password)> AskForOcrAsync(string file, List<string> problems)
    {
        if (!await CanReadManagedSourceAsync(file)) { problems.Add(Path.GetFileName(file) + ": lectura cloud no autorizada"); return (false, null); }
        if (!string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase)) return (true, null);
        var (info, password, cancelled) = await InspectPdfWithPasswordAsync(file);
        if (cancelled) { problems.Add(Path.GetFileName(file) + ": sin contraseña"); return (false, null); }
        if (info.NeedsPassword) { problems.Add(Path.GetFileName(file) + ": contraseña incorrecta"); return (false, null); }
        return (true, password);
    }

    private readonly HashSet<string> _queuedOcr = new(StringComparer.Ordinal);

    /// <summary>One more job in the queue shared with «En segundo plano»; false when the same one is already waiting or running.</summary>
    /// <param name="done">In the window's thread, only when it ended well.</param>
    private bool EnqueueOcr(string key, string kind, string title, Func<JobContext, string> work, Action<JobInfo> done)
    {
        if (!_queuedOcr.Add(key)) return false;
        Directory.CreateDirectory(_inboxDirectory);
        var job = _backgroundJobs.Enqueue(kind, title, context => Task.FromResult(work(context)));
        MacAppLog.Info("En la cola: " + title);
        _ = FollowBackgroundJobAsync(job.Id, title, job.Version, info =>
        {
            _queuedOcr.Remove(key);
            if (info.State == JobStates.Done) done(info);
        });
        return true;
    }

    private void ReportQueued(int queued, List<string> problems)
    {
        var waiting = _backgroundJobs.Pending;
        var text = queued == 0 ? "No se añadió nada a la cola." : queued == 1 && waiting <= 1 ? "OCR en marcha; puedes seguir con otra cosa."
            : $"{(queued == 1 ? "OCR añadido" : queued + " OCR añadidos")} a la cola ({waiting} en total). Se ven y se cancelan en Trabajos.";
        _status.Text = text + (problems.Count > 0 ? " " + string.Join("; ", problems) : "");
    }

    // Not RefreshTree: a job ends while the person is busy with something else, and it closes the open branches and forgets «Atrás»
    private void ShowNewInInbox()
    {
        if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
    }

    private string SaveRecognizedOcrText(string sourcePath, string text)
    {
        Directory.CreateDirectory(_inboxDirectory);
        var name = FileNames.Sanitize(Path.GetFileNameWithoutExtension(sourcePath) + " - OCR") + ".txt";
        var destination = GetAvailableInboxPath(name, isDirectory: false);
        File.WriteAllText(destination, text, new System.Text.UTF8Encoding(true));
        Relate(destination, sourcePath, "ocr");
        return destination;
    }

    /// <param name="language">A language chosen by hand («OCR en un idioma concreto»); null = the active ones.</param>
    private async Task CreateSearchablePdfAsync(string? language = null)
    {
        var selected = GetSelectedCopyPaths();
        if (ShouldUseCurrentFolderForOcrPdf(_items.ItemsSource is IEnumerable<FileEntry>, selected.Count,
            _currentFolderPath, path => CanNavigateToFolder(path, _currentDefinition)) && _currentFolderPath is { } currentFolder)
            selected = new[] { currentFolder };
        if (selected.Count == 0 || _preparingOcr) return;
        _preparingOcr = true;
        var problems = new List<string>();
        var queued = 0;
        try
        {
            if (selected.Count == 1 && Directory.Exists(selected[0]))
            {
                if (await QueueScanFolderAsync(selected[0], language) is not { } added) return;
                if (added) queued++; else problems.Add(Path.GetFileName(selected[0]) + ": ya está en la cola");
            }
            else
            {
                var ready = new List<(string File, string? Password)>();
                foreach (var file in selected.Where(File.Exists).Where(MacVisionOcrProvider.SupportsPath))
                {
                    try { if (await AskForOcrAsync(file, problems) is (true, var password)) ready.Add((file, password)); }
                    catch (Exception ex) { problems.Add(Path.GetFileName(file) + ": " + ex.Message); }
                }

                // Asked once, before anything enters the queue
                _status.Text = "OCR a PDF: mirando si son páginas escaneadas…";
                var scanned = await Task.Run(() => ready.Select(item => item.File).Where(file =>
                    string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase) && Scrinium.Search.Scan.ScannedPdf.OnlyScannedPages(file)).ToArray());
                MacScanOptions? scanOptions = null;
                if (scanned.Length > 0)
                {
                    scanOptions = await new MacScanOptionsDialog((scanned.Length == 1 ? $"«{Path.GetFileName(scanned[0])}» es un PDF de páginas escaneadas." : $"{scanned.Length} PDF son de páginas escaneadas.")
                        + " Se creará una copia con texto buscable y sus páginas comprimidas.",
                        _config.ScanThickness, _config.ScanBackground, _config.ScanRemoveSpecks).ShowDialog<MacScanOptions?>(this);
                    if (scanOptions is null) { _status.Text = "OCR a PDF cancelado."; return; }
                }
                foreach (var (file, password) in ready)
                {
                    if (EnqueueOcrPdf(file, file, Path.GetFileNameWithoutExtension(file), $"OCR a PDF de «{Path.GetFileName(file)}»", language, (target, job) =>
                        {
                            var written = _ocrProvider.MakeSearchablePdfAsync(new[] { file }, target, password, scanOptions, false, message => job.Report(message), job.Cancellation).GetAwaiter().GetResult();
                            return written.NotCompressed is { } why && string.Equals(Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase) ? $" (sin comprimir: {why})" : "";
                        })) queued++;
                    else problems.Add(Path.GetFileName(file) + ": ya está en la cola");
                }
            }
        }
        catch (Exception ex) { _status.Text = "No se pudo preparar el PDF con texto: " + ex.Message; return; }
        finally { _preparingOcr = false; }
        ReportQueued(queued, problems);
    }

    /// <summary>A folder of scanned pages, as one PDF. Null when it was given up (and the status bar says why); false when it is already in the queue.</summary>
    private async Task<bool?> QueueScanFolderAsync(string folder, string? language)
    {
        var analysis = ImageFolder.Analyze(folder, MacVisionOcrProvider.ImageExtensions);
        if (!analysis.LooksScanned)
        {
            _status.Text = $"«{Path.GetFileName(folder)}» no parece una carpeta de páginas escaneadas ({analysis.Images.Count} imágenes de {analysis.Images.Count + analysis.Others} archivos; hacen falta al menos 2 imágenes y un 90 %).";
            return null;
        }
        foreach (var image in analysis.Images)
        {
            if (await CanReadManagedSourceAsync(image)) continue;
            _status.Text = "OCR a PDF cancelado: al menos una imagen está solo en la nube o no se pudo verificar. Autoriza la lectura de esa base antes de continuar.";
            return null;
        }
        var scanOptions = await new MacScanOptionsDialog($"«{Path.GetFileName(folder)}»: {analysis.Images.Count} imágenes. Se creará una copia PDF con texto buscable.",
            _config.ScanThickness, _config.ScanBackground, _config.ScanRemoveSpecks).ShowDialog<MacScanOptions?>(this);
        if (scanOptions is null) { _status.Text = "OCR a PDF cancelado."; return null; }
        return EnqueueOcrPdf(folder, folder, Path.GetFileName(folder), $"OCR a PDF de la carpeta «{Path.GetFileName(folder)}»", language, (target, job) =>
        {
            var written = _ocrProvider.MakeSearchablePdfAsync(analysis.Images, target, null, scanOptions, true, message => job.Report(message), job.Cancellation).GetAwaiter().GetResult();
            return written.Unreadable > 0 ? $" (se omitieron {written.Unreadable} imágenes ilegibles)" : "";
        });
    }

    /// <param name="write">Makes the PDF at the path it is given and returns what to add to the name of the result, or empty.</param>
    private bool EnqueueOcrPdf(string key, string source, string name, string title, string? language, Func<string, JobContext, string> write)
    {
        var target = "";
        return EnqueueOcr("pdf|" + key, "ocr", title, job =>
        {
            using var forced = language is null ? null : _ocrProvider.ForceLanguage(language);
            if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("el original ya no está donde estaba.");
            job.Report("Reconociendo el texto…");
            var path = GetAvailableInboxPath(FileNames.Sanitize(name + " - OCR") + ".pdf", isDirectory: false);
            var note = write(path, job);
            target = path;
            return Path.GetFileName(path) + note;
        }, _ =>
        {
            MirrorGeneratedFile(target);
            Relate(target, source, "ocr");
        });
    }
}
