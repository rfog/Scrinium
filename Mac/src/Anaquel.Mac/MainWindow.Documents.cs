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

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private async Task CreatePdfFromSelectedDocumentsAsync()
    {
        var paths = SelectEligibleDocumentPaths(GetSelectedCopyPaths(), CanCreatePdfFromPath);
        if (paths.Length == 0) { _status.Text = "Selecciona uno o varios documentos o imágenes de una base configurada o del Inbox."; return; }
        var targets = GetSearchIndexDefinitions().Select(definition => new SearchTarget(definition.Name, GetIndexDirectory(definition), definition.BaseRoot)).ToArray();
        var created = new List<string>();
        var problems = new List<string>();
        try
        {
            SetBusy(true, "Preparando PDF de los documentos…");
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                { problems.Add(name + ": ya es PDF"); continue; }
                var target = targets.Where(candidate => IsWithinRoot(path, candidate.ResolvedBaseRoot))
                    .OrderByDescending(candidate => Path.GetFullPath(candidate.ResolvedBaseRoot).Length).FirstOrDefault();
                var definition = target is null ? null : GetSearchIndexDefinitions().FirstOrDefault(item => string.Equals(item.Name, target.IndexName, StringComparison.OrdinalIgnoreCase));
                var read = definition is null
                    ? (Content: (string?)null, MayReadSource: target is null)
                    : await ReadIndexedDocumentAsync(definition, path, CancellationToken.None);
                var temp = Path.Combine(_inboxDirectory, ".document-pdf-" + Guid.NewGuid().ToString("N") + ".pdf.tmp");
                try
                {
                    _status.Text = "Leyendo «" + name + "»…";
                    string? html = null;
                    string? body = null;
                    FeedEntry? article = null;
                    if (MarkdownView.IsMarkdown(path))
                    {
                        if (!read.MayReadSource) { problems.Add(name + ": archivo en la nube sin permiso de lectura; no se abrió"); continue; }
                        article = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => MarkdownArticle.FromFile(path)));
                    }
                    else if (MacImagePreviewService.SupportsPath(path))
                    {
                        if (!read.MayReadSource) { problems.Add(name + ": archivo en la nube sin permiso de lectura; no se abrió"); continue; }
                        body = await Task.Run(() => MacImagePreviewService.BuildPdfBodyWithReadPolicy(path,
                            Path.Combine(_dataDirectory, "Temp", "ImagePreview"), CanCopyManagedSource));
                    }
                    else if (Path.GetExtension(path) is var extension &&
                             (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                              extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!read.MayReadSource) { problems.Add(name + ": archivo en la nube sin permiso de lectura; no se abrió"); continue; }
                        html = await Task.Run(() => MacHtmlDocumentService.BuildPdfHtmlWithReadPolicy(path, CanCopyManagedSource));
                    }
                    else
                    {
                        var content = read.Content;
                        if (string.IsNullOrWhiteSpace(content) && read.MayReadSource && _extractors.TryGet(Path.GetExtension(path), out var extractor))
                            content = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => extractor.ExtractFile(path)));
                        if (string.IsNullOrWhiteSpace(content) && read.MayReadSource && IsTextFile(path) && new FileInfo(path).Length <= 2L * 1024 * 1024)
                            content = await ReadManagedSourceTextWithPolicyAsync(path);
                        if (string.IsNullOrWhiteSpace(content)) { problems.Add(name + ": no tiene texto indexado; si es un escaneo, ejecuta OCR primero"); continue; }
                        if (content.Length > 100_000) { problems.Add(name + ": supera el límite de 100 000 caracteres"); continue; }
                        body = "<article>" + string.Join("\n", content.Split('\n').Select(line => "<p>" + WebUtility.HtmlEncode(line) + "</p>")) + "</article>";
                    }
                    if (html is null)
                    {
                        var entry = article ?? new FeedEntry("document-" + Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(name),
                            "", File.GetLastWriteTime(path), "", body ?? string.Empty, "Documento");
                        html = ArticleHtmlBuilder.Build(entry,
                            "body{font:11pt/1.55 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a}article{max-width:760px;margin:0 auto}p{margin:.6em 0}figure{margin:0;text-align:center}img{max-width:100%;max-height:240mm;object-fit:contain}");
                    }
                    _status.Text = "Generando PDF de «" + name + "»…";
                    await _pdfRenderer.RenderAsync(html, temp, PdfProfile.Defaults()[0], CancellationToken.None);
                    var made = MoveInboxPdf(temp, FileNames.Sanitize(Path.GetFileNameWithoutExtension(name)));
                    created.Add(made);
                    Relate(made, path, "pdf");
                }
                catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
                finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
            }
            _status.Text = (created.Count > 0 ? created.Count + " PDF(s) guardados en el Inbox" : "No se creó ningún PDF") +
                (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }
        catch (Exception ex) { _status.Text = "No se pudieron crear los PDF: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task SummarizeSelectedDocumentsInWindowsAsync()
    {
        if (!HasAiModel("summary")) return;
        var roots = GetSearchIndexDefinitions();
        var candidates = GetSelectedCopyPaths().Where(File.Exists)
            .Where(path => roots.Any(definition => IsWithinRoot(path, definition.BaseRoot)))
            .Distinct(PathSemantics.Comparer).ToArray();
        var paths = candidates.Take(5).ToArray();
        if (paths.Length == 0)
        {
            _status.Text = "Selecciona uno o varios documentos de una base o del Inbox.";
            return;
        }
        if (candidates.Length > paths.Length)
            _status.Text = "Se resumen como máximo 5 documentos a la vez.";

        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                {
                    _status.Text = $"No se resume «{name}» porque es un enlace simbólico.";
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { _status.Text = $"No se pudo consultar «{name}»: {ex.Message}"; continue; }
            var target = roots.Where(definition => IsWithinRoot(path, definition.BaseRoot))
                .OrderByDescending(definition => Path.GetFullPath(definition.BaseRoot).Length).FirstOrDefault();
            if (target is null) continue;
            string? content = null;
            try
            {
                var read = await ReadIndexedDocumentAsync(target, path, CancellationToken.None);
                content = read.Content;
                if (string.IsNullOrWhiteSpace(content) && read.MayReadSource && _extractors.TryGet(Path.GetExtension(path), out var extractor))
                {
                    _status.Text = $"Leyendo «{name}»…";
                    content = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => extractor.ExtractFile(path)));
                }
                else if (string.IsNullOrWhiteSpace(content) && read.MayReadSource)
                {
                    _status.Text = $"No hay un extractor para «{Path.GetExtension(path)}».";
                    continue;
                }
                else if (string.IsNullOrWhiteSpace(content))
                {
                    _status.Text = $"«{name}» está solo en la nube y no hay texto guardado. Autoriza la lectura de esa base en sus ajustes.";
                    continue;
                }
            }
            catch (Exception ex)
            {
                MacAppLog.Warn($"No se pudo leer «{name}» para resumir: {ex.GetType().Name}.");
                _status.Text = $"No se pudo leer «{name}»: {ex.Message}";
                continue;
            }
            if (string.IsNullOrWhiteSpace(content))
            {
                _status.Text = $"«{name}» no tiene texto que resumir; si es un escaneo, ejecuta OCR primero.";
                continue;
            }

            var title = Path.GetFileNameWithoutExtension(name);
            var entryHtml = "<article>" + string.Join("\n", content.Split('\n')
                .Select(line => "<p>" + WebUtility.HtmlEncode(line) + "</p>")) + "</article>";
            var entry = new FeedEntry("document-" + Guid.NewGuid().ToString("N"), title, await OriginalLinkAsync(path),
                File.GetLastWriteTime(path), "", entryHtml, "Documento").WithOriginalUrl(DocumentSourceUrl.Find(path));
            string outputDirectory;
            try { outputDirectory = GetFeedSummaryDirectory(); }
            catch (Exception ex) { _status.Text = ex.Message; return; }
            var saveTitle = FileNames.Sanitize(title + " - resumen");
            var window = new FeedSummaryWindow(title,
                async cancellationToken =>
                {
                    var ai = await CreateAiClientAsync("summary");
                    var outcome = await FeedSummarizer.GenerateAsync(ai.Client, ai.Model, _config.AiSummaryPrompt,
                        ai.Temperature, _config.AiLanguage, entry, cancellationToken,
                        message => Dispatcher.UIThread.Post(() => _status.Text = $"«{name}»: {message}"));
                    return (outcome.Markdown, outcome.Status);
                },
                (markdown, overwriteName) =>
                {
                    var saved = SaveNote(saveTitle, markdown, outputDirectory, overwriteName);
                    Relate(Path.Combine(outputDirectory, saved), path, "resumen");
                    return saved;
                });
            window.Show(this);
            _status.Text = $"Resumiendo «{name}»; el resultado editable se guarda en la carpeta configurada al generarlo.";
        }
    }

    private async Task SummarizeSelectedDocumentsAsync()
    {
        if (_documentSummaryCts is { } active) { active.Cancel(); return; }
        if (!HasAiModel("summary")) return;
        var paths = GetSelectedCopyPaths().Where(File.Exists)
            .Where(path => GetSearchIndexDefinitions().Any(definition => IsWithinRoot(path, definition.BaseRoot)))
            .Take(5).ToArray();
        if (paths.Length == 0) { _status.Text = "Selecciona uno o varios documentos indexados con texto."; return; }
        var cts = new CancellationTokenSource();
        _documentSummaryCts = cts;
        _summarizeSelectionButton.Content = "Cancelar resumen";
        var created = new List<string>();
        var problems = new List<string>();
        try
        {
            SetBusy(true, "Preparando el resumen…");
            var ai = await CreateAiClientAsync("summary");
            var targets = GetSearchIndexDefinitions().Select(definition => new SearchTarget(definition.Name, GetIndexDirectory(definition), definition.BaseRoot)).ToArray();
            foreach (var path in paths)
            {
                cts.Token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                var target = targets.Where(candidate => IsWithinRoot(path, candidate.ResolvedBaseRoot))
                    .OrderByDescending(candidate => Path.GetFullPath(candidate.ResolvedBaseRoot).Length).FirstOrDefault();
                if (target is null) continue;
                try
                {
                    _status.Text = "Leyendo «" + name + "»…";
                    var definition = GetSearchIndexDefinitions().FirstOrDefault(item => string.Equals(item.Name, target.IndexName, StringComparison.OrdinalIgnoreCase));
                    var content = definition is null ? null : (await ReadIndexedDocumentAsync(definition, path, cts.Token)).Content;
                    if (string.IsNullOrWhiteSpace(content)) { problems.Add(name + ": no tiene texto indexado; si es un escaneo, ejecuta OCR primero"); continue; }
                    if (content.Length > 100_000) { problems.Add(name + ": supera el límite de 100 000 caracteres"); continue; }
                    var body = "<article>" + string.Join("\n", content.Split('\n').Select(line => "<p>" + WebUtility.HtmlEncode(line) + "</p>")) + "</article>";
                    var entry = new FeedEntry("document-" + Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(name),
                        await OriginalLinkAsync(path), File.GetLastWriteTime(path), "", body, "Documento").WithOriginalUrl(DocumentSourceUrl.Find(path));
                    var outcome = await FeedSummarizer.GenerateAsync(ai.Client, ai.Model, _config.AiSummaryPrompt,
                        ai.Temperature, _config.AiLanguage, entry, cts.Token,
                        message => Dispatcher.UIThread.Post(() => _status.Text = $"«{name}»: {message}"));
                    if (string.IsNullOrWhiteSpace(outcome.Markdown)) { problems.Add(name + ": " + outcome.Status); continue; }
                    var summary = SaveInboxNote(FileNames.Sanitize(Path.GetFileNameWithoutExtension(name)) + " - Resumen", outcome.Markdown);
                    created.Add(summary);
                    Relate(Path.Combine(_inboxDirectory, summary), path, "resumen");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
            }
            _status.Text = (created.Count > 0 ? created.Count + " resumen(es) guardados en el Inbox" : "No se creó ningún resumen") +
                (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }
        catch (OperationCanceledException) { _status.Text = $"Resumen cancelado; se guardaron {created.Count} archivo(s)."; }
        catch (Exception ex) { _status.Text = "No se pudo resumir la selección: " + ex.Message; }
        finally
        {
            cts.Dispose();
            _documentSummaryCts = null;
            _summarizeSelectionButton.Content = "Resumir selección";
            SetBusy(false);
        }
    }

    private async Task TranslateSelectedDocumentsAsync()
    {
        if (_documentTranslationCts is { } active) { active.Cancel(); return; }
        if (!HasAiModel("translate")) return;
        // html, text and Markdown are translated in their own format and need no index, and neither does a PDF with real text; the rest is laid out again as a PDF from the indexed text
        var paths = SelectEligibleDocumentPaths(GetSelectedCopyPaths(), path => File.Exists(path) &&
            (DocumentTranslator.KindOf(Path.GetExtension(path)) != DocumentKind.None || PdfTranslator.Handles(path) ||
             GetSearchIndexDefinitions().Any(definition => IsWithinRoot(path, definition.BaseRoot))));
        if (paths.Length == 0) { _status.Text = "Selecciona uno o varios documentos con texto (indexados, o PDF, html, txt y md)."; return; }
        var cts = new CancellationTokenSource();
        _documentTranslationCts = cts;
        _translateSelectionButton.Content = "Cancelar traducción";
        var created = new List<string>();
        var problems = new List<string>();
        try
        {
            SetBusy(true, "Preparando la traducción…");
            var ai = await CreateAiClientAsync("translate");
            var targets = GetSearchIndexDefinitions().Select(definition => new SearchTarget(definition.Name, GetIndexDirectory(definition), definition.BaseRoot)).ToArray();
            for (var i = 0; i < paths.Length; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var path = paths[i];
                var name = Path.GetFileName(path);
                var kind = DocumentTranslator.KindOf(Path.GetExtension(path));
                if (kind != DocumentKind.None)
                {
                    try
                    {
                        _status.Text = $"Leyendo «{name}» ({i + 1}/{paths.Length})…";
                        var same = await TranslateSameFormatAsync(path, kind, ai, _inboxDirectory, cts.Token,
                            message => Dispatcher.UIThread.Post(() => _status.Text = $"«{name}»: {message}"));
                        if (same.Path is null) { problems.Add(name + ": " + same.Problem); continue; }
                        created.Add(same.Path);
                        Relate(same.Path, path, "traducción");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
                    continue;
                }
                var target = targets.Where(candidate => IsWithinRoot(path, candidate.ResolvedBaseRoot))
                    .OrderByDescending(candidate => Path.GetFullPath(candidate.ResolvedBaseRoot).Length).FirstOrDefault();
                if (target is null && !PdfTranslator.Handles(path)) continue;
                try
                {
                    _status.Text = $"Leyendo «{name}» ({i + 1}/{paths.Length})…";
                    if (PdfTranslator.Handles(path))
                    {
                        var pdf = await TranslatePdfAsync(path, ai, _inboxDirectory, cts.Token, message => Dispatcher.UIThread.Post(() => _status.Text = $"«{name}»: {message}"));
                        if (pdf.Path is not null) { created.Add(pdf.Path); Relate(pdf.Path, path, "traducción"); continue; }
                        if (!pdf.NotRewritable || target is null) { problems.Add(name + ": " + pdf.Problem); continue; }
                    }
                    var definition = GetSearchIndexDefinitions().FirstOrDefault(item => string.Equals(item.Name, target!.IndexName, StringComparison.OrdinalIgnoreCase));
                    var content = definition is null ? null : (await ReadIndexedDocumentAsync(definition, path, cts.Token)).Content;
                    if (string.IsNullOrWhiteSpace(content)) { problems.Add(name + ": no tiene texto indexado; si es un escaneo, ejecuta OCR primero"); continue; }
                    var body = "<article>" + string.Join("\n", content.Split('\n').Select(line => "<p>" + WebUtility.HtmlEncode(line) + "</p>")) + "</article>";
                    var entry = new FeedEntry("document-" + Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(name),
                        "", File.GetLastWriteTime(path), "", body, "Documento");
                    var translation = await FeedTranslator.TranslateAsync(ai.Client, ai.Model, _config.AiTranslationPrompt,
                        ai.Temperature, entry, cts.Token, message => _status.Text = $"«{name}»: {message}",
                        MacAppLog.Info, FeedTranslator.ResumeFolder(_dataDirectory));
                    if (translation.Result is null) { problems.Add(name + ": " + translation.Status); continue; }
                    var html = ArticleHtmlBuilder.Build(translation.Result.Entry,
                        "body{font:11pt/1.55 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a}article{max-width:760px;margin:0 auto}p{margin:.6em 0}");
                    var temp = Path.Combine(_inboxDirectory, ".translation-" + Guid.NewGuid().ToString("N") + ".pdf.tmp");
                    try
                    {
                        _status.Text = $"Generando PDF traducido de «{name}»…";
                        await _pdfRenderer.RenderAsync(html, temp, PdfProfile.Defaults()[0], cts.Token);
                        var translated = MoveInboxPdf(temp, FileNames.Sanitize(Path.GetFileNameWithoutExtension(name)) + "_ES");
                        created.Add(translated);
                        Relate(translated, path, "traducción");
                    }
                    finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
            }
            _status.Text = (created.Count > 0 ? created.Count + " documento(s) traducido(s) en el Inbox" : "No se creó ningún documento") +
                (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
        }
        catch (OperationCanceledException) { _status.Text = $"Traducción cancelada; se generaron {created.Count} documento(s)."; }
        catch (Exception ex) { _status.Text = "No se pudo traducir la selección: " + ex.Message; }
        finally
        {
            cts.Dispose();
            _documentTranslationCts = null;
            _translateSelectionButton.Content = "Traducir selección";
            SetBusy(false);
        }
    }

    /// <summary>The PDF with its pages as they are and the text in Spanish. NotRewritable: a scan, a protected one…, whose text can still be translated apart.</summary>
    private async Task<(string? Path, string? Problem, bool NotRewritable)> TranslatePdfAsync(string file, AiClientSelection ai, string folder, CancellationToken ct, Action<string> progress)
    {
        var name = Path.GetFileName(file);
        MacAppLog.Info($"Traducir documento «{name}» (PDF con su formato) con {ai.Client.DisplayName} ({ai.Model})");
        var started = System.Diagnostics.Stopwatch.StartNew();
        Directory.CreateDirectory(folder);
        var target = UniqueIn(folder, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + "_ES", ".pdf");
        var outcome = await PdfTranslator.TranslateAsync(ai.Client, ai.Model, _config.AiTranslationPrompt, ai.Temperature, file, target, ct,
            progress, MacAppLog.Info, FeedTranslator.ResumeFolder(_dataDirectory));
        if (!outcome.Done) return (null, outcome.Status, outcome.NotRewritable);
        MirrorGeneratedFile(target);
        MacAppLog.Info($"Traducir documento «{name}»: {outcome.Status} → {target} ({started.Elapsed.TotalSeconds:0} s)");
        return (target, null, false);
    }

    /// <summary>
    /// One html, text or Markdown file translated to Spanish in its own format (port of Anaquel 2.4.0): «Nombre_ES.ext» in <paramref name="folder"/>, mirrored
    /// like every generated file. Path is null when there is nothing to translate or the model gave nothing usable, with the reason in Problem.
    /// </summary>
    private async Task<(string? Path, string? Problem)> TranslateSameFormatAsync(string file, DocumentKind kind, AiClientSelection ai, string folder,
        CancellationToken ct, Action<string> progress)
    {
        var name = Path.GetFileName(file);
        MacAppLog.Info($"Traducir documento «{name}» (mismo formato) con {ai.Client.DisplayName} ({ai.Model})");
        var started = System.Diagnostics.Stopwatch.StartNew();
        var content = await Task.Run(() => TextFileIo.Read(file), ct);
        var outcome = await DocumentTranslator.TranslateAsync(ai.Client, ai.Model, _config.AiTranslationPrompt, ai.Temperature, kind, content.Text, ct,
            progress, MacAppLog.Info, FeedTranslator.ResumeFolder(_dataDirectory));
        if (outcome.Text is null) return (null, outcome.Status);

        Directory.CreateDirectory(folder);
        var target = UniqueIn(folder, FileNames.Sanitize(Path.GetFileNameWithoutExtension(file)) + "_ES", Path.GetExtension(file));
        await Task.Run(() => TextFileIo.Write(target, outcome.Text, content.Bom, content.NewLine), ct);
        MirrorGeneratedFile(target);
        MacAppLog.Info($"Traducir documento «{name}»: {outcome.Status} → {target} ({started.Elapsed.TotalSeconds:0} s)");
        return (target, null);
    }
}
