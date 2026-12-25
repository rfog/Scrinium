using Avalonia.Threading;
using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;

namespace Anaquel.Mac;

/// <summary>«Leer manuscrito», as on Windows: the selected PDFs or images read by a model that sees pictures (<see cref="HandwritingReader"/>).</summary>
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _handwritingCts;

    private async Task ReadHandwritingAsync()
    {
        // While it runs, the same command cancels
        if (_handwritingCts is { } active) { active.Cancel(); _status.Text = "Cancelando la lectura…"; return; }

        static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);
        var files = GetSelectedCopyPaths().Where(File.Exists).Where(MacVisionOcrProvider.SupportsPath).ToArray();
        if (files.Length == 0) { _status.Text = "Selecciona los PDF o imágenes escritos a mano."; return; }

        using var cts = new CancellationTokenSource();
        _handwritingCts = cts;
        var created = new List<string>();
        var problems = new List<string>();
        try
        {
            var ai = ToAiSettings();
            var model = await Task.Run(() => HandwritingReader.ModelFor(ai, provider => _aiSecrets.Get(provider) ?? "", problems));
            if (model is null) { _status.Text = string.Join(" ", problems); return; }

            var documents = new List<(string File, int Pages)>();
            foreach (var file in files)
            {
                try
                {
                    if (!await CanReadManagedSourceAsync(file)) { problems.Add(Path.GetFileName(file) + ": lectura cloud no autorizada"); continue; }
                    if (!IsPdf(file)) { documents.Add((file, 1)); continue; }
                    var info = await Task.Run(() => PdfPages.Inspect(file));
                    if (info.NeedsPassword) problems.Add(Path.GetFileName(file) + ": está protegido con contraseña");
                    else documents.Add((file, info.PageCount));
                }
                catch (Exception ex) { problems.Add(Path.GetFileName(file) + ": " + ex.Message); }
            }
            if (documents.Count > 0 && model.IsCloud &&
                await new FallbackConfirmationDialog(HandwritingReader.CloudQuestion(model, documents.Count, documents.Sum(d => d.Pages)), "Sí, enviarlas").ShowDialog<bool?>(this) != true)
            {
                _status.Text = "No se ha enviado nada.";
                return;
            }

            using var renderer = new MacThumbnailRenderer(_dataDirectory);
            foreach (var (file, pages) in documents)
            {
                var name = Path.GetFileName(file);
                MacAppLog.Info($"Manuscrito: {file} ({pages} página(s)) con {model.Label}");
                var progress = new Progress<string>(message => { if (_handwritingCts is not null) _status.Text = $"Leyendo «{name}» con {model.Label}: {message}"; });
                try
                {
                    var hash = await Task.Run(() => HandwritingStore.HashOf(file), cts.Token);
                    var result = await HandwritingReader.ReadAsync(model, pages,
                        async (page, token) => await renderer.RenderPageAsync(file, IsPdf(file), page, HandwritingReader.PageSide, token)
                            ?? throw new InvalidOperationException("no se pudo dibujar la página " + page), progress, cts.Token);
                    if (result.PlainText.Length == 0) { problems.Add(name + ": no se ha leído nada"); continue; }

                    // A reading cut short does not take the place of a whole one
                    var store = ExtractionServices.Handwriting!;
                    if (result.Read == result.Total || store.TextFor(hash) is null) store.Write(hash, result.PlainText);

                    var title = Path.GetFileNameWithoutExtension(name);
                    var note = await Task.Run(() => HandwritingReader.Note(title, result, model, page => DocLinks.Url(Relations, file, page) ?? "", DateTime.Now));
                    var saved = SaveInboxNote(FileNames.Sanitize(title) + " - manuscrito", note);
                    Relate(Path.Combine(_inboxDirectory, saved), file, "manuscrito");
                    created.Add(saved);
                    if (result.Read < result.Total) problems.Add($"{name}: faltan {result.Total - result.Read} página(s) ({result.Problem})");
                    await RefreshIndexesForPathsAsync([file], reportStatus: false, ours: false);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    MacAppLog.Warn($"Manuscrito «{name}» falló: {ex.Message}");
                    problems.Add(name + ": " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { problems.Add("cancelado"); }
        finally { _handwritingCts = null; }

        _status.Text = (created.Count == 1 ? "Transcripción en el Inbox: " + created[0] : created.Count > 1 ? created.Count + " transcripciones en el Inbox" : "No se ha creado ninguna transcripción")
            + (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
    }
}
