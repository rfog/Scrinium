using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Scrinium.Search.Extraction;

namespace Anaquel
{
    /// <summary>«Leer manuscrito»: the selected PDFs or images, written by hand, read by a model that sees pictures. A note in the Inbox, and the document is found by what it says.</summary>
    public partial class MainWindow
    {
        CancellationTokenSource _handwritingCts;

        async Task ReadHandwritingAsync()
        {
            // While it runs, the same button cancels
            if (_handwritingCts != null) { _handwritingCts.Cancel(); return; }

            var files = SelectedFiles().Where(f => OcrService.IsPdf(f) || OcrService.IsImage(f)).ToList();
            if (files.Count == 0) { Status.Text = "Selecciona los PDF o imágenes (png, jpg, tif, bmp, gif) escritos a mano."; return; }

            var problems = new List<string>();
            var model = HandwritingReader.ModelFor(_config.Ai, provider => _secrets.Get(AiSetup.SecretFor(provider)), problems);
            if (model == null) { Status.Text = string.Join(" ", problems); OpenSettings("ai"); return; }

            _handwritingCts = new CancellationTokenSource();
            var ct = _handwritingCts.Token;
            var tip = HandwritingButton.ToolTip;
            HandwritingButton.ToolTip = "Cancelar la lectura en curso";
            var created = new List<string>();
            try
            {
                var documents = new List<KeyValuePair<string, int>>();
                foreach (var file in files)
                {
                    try { documents.Add(new KeyValuePair<string, int>(file, OcrService.IsPdf(file) ? await ThumbnailRenderer.PageCountAsync(file, ct) : 1)); }
                    catch (Exception ex) when (!(ex is OperationCanceledException)) { problems.Add(Path.GetFileName(file) + ": " + ex.Message); }
                }
                if (documents.Count > 0 && model.IsCloud &&
                    MessageBox.Show(this, HandwritingReader.CloudQuestion(model, documents.Count, documents.Sum(d => d.Value)), "Leer manuscrito", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    Status.Text = "No se ha enviado nada.";
                    return;
                }

                foreach (var document in documents)
                {
                    var file = document.Key;
                    var name = Path.GetFileName(file);
                    AppLog.Info("Manuscrito: " + file + " (" + document.Value + " página(s)) con " + model.Label);
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    var progress = new Progress<string>(m => { if (_handwritingCts != null) Status.Text = "Leyendo «" + name + "» con " + model.Label + ": " + m; });
                    try
                    {
                        var hash = await Task.Run(() => HandwritingStore.HashOf(file), ct);
                        var result = await HandwritingReader.ReadAsync(model, document.Value, (page, token) => DrawPageAsync(file, page, token), progress, ct);
                        if (result.PlainText.Length == 0) { problems.Add(name + ": no se ha leído nada"); continue; }

                        // A reading cut short does not take the place of a whole one
                        if (result.Read == result.Total || ExtractionServices.Handwriting.TextFor(hash) == null) ExtractionServices.Handwriting.Write(hash, result.PlainText);
                        created.Add(SaveHandwritingNote(file, result, model));
                        if (result.Read < result.Total) problems.Add(name + ": faltan " + (result.Total - result.Read) + " página(s) (" + result.Problem + ")");
                        AppLog.Info("Manuscrito «" + name + "»: " + result.Read + " de " + result.Total + " página(s), " + result.Doubts + " duda(s) (" + started.Elapsed.TotalSeconds.ToString("0") + " s)");
                        _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(file, file) }, false, ours: false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Manuscrito «" + name + "» falló: " + ex.Message);
                        problems.Add(name + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { AppLog.Warn("Manuscrito: cancelado"); problems.Add("cancelado"); }
            finally
            {
                _handwritingCts.Dispose();
                _handwritingCts = null;
                HandwritingButton.ToolTip = tip;
            }

            Status.Text = (created.Count == 1 ? "Transcripción en el Inbox: " + Path.GetFileName(created[0]) : created.Count > 1 ? created.Count + " transcripciones en el Inbox" : "No se ha creado ninguna transcripción")
                + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }

        static async Task<byte[]> DrawPageAsync(string file, int page, CancellationToken ct)
        {
            var picture = OcrService.IsPdf(file)
                ? await ThumbnailRenderer.RenderPdfPageAsync(file, page - 1, HandwritingReader.PageSide, ct).ConfigureAwait(false)
                : await Task.Run(() => new ThumbnailRenderer().ShrinkImage(File.ReadAllBytes(file), HandwritingReader.PageSide), ct).ConfigureAwait(false);
            return picture ?? throw new InvalidOperationException("no se pudo dibujar la página " + page);
        }

        string SaveHandwritingNote(string file, HandwritingResult result, HandwritingModel model)
        {
            Directory.CreateDirectory(Config.InboxPath);
            var title = Path.GetFileNameWithoutExtension(file);
            var target = FileOps.UniquePath(Path.Combine(Config.InboxPath, Scrinium.Search.FileNames.Sanitize(title) + " - manuscrito.md"), false);
            File.WriteAllText(target, HandwritingReader.Note(title, result, model, page => DocLinks.Url(file, page), DateTime.Now), new System.Text.UTF8Encoding(false));
            CacheMirror.Copy(_config.CacheFolder, target, false);
            DocRelations.Add(target, file, "manuscrito");
            OwnChanges.Changed(target);
            AppLog.Info("Manuscrito: transcripción guardada en " + target);
            return target;
        }
    }
}
