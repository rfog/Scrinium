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
    private async Task OpenWebCaptureAsync()
    {
        var dialog = new WebCaptureDialog(CaptureWebPageAsync);
        if (await dialog.ShowDialog<string?>(this) is { } saved) _status.Text = saved;
    }

    private async Task<string> CaptureWebPageAsync(string url, bool savePdf, bool saveMarkdown, CancellationToken cancellationToken)
    {
        SetBusy(true, "Descargando y preparando la página…");
        var staged = new List<string>();
        var published = new List<string>();
        try
        {
            var article = await new FullArticleFetcher(_feedHttp).FetchPageAsync(url, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var title = string.IsNullOrWhiteSpace(article.Title) ? new Uri(url).Host : article.Title.Trim();
            var entry = new FeedEntry("capture-" + Guid.NewGuid().ToString("N"), title, url,
                article.Published, article.Author, article.Html, article.SiteName);
            var baseName = ArticleHtmlBuilder.SuggestFileName(entry);
            var stem = FileNames.Sanitize(baseName);
            var suffix = 1;
            while (new[] { ".pdf", ".md" }.Where(ext => ext == ".pdf" ? savePdf : saveMarkdown)
                .Any(ext =>
                {
                    var candidate = Path.Combine(_inboxDirectory, stem + (suffix == 1 ? "" : $" ({suffix})") + ext);
                    return File.Exists(candidate) || Directory.Exists(candidate);
                })) suffix++;
            stem += suffix == 1 ? "" : $" ({suffix})";

            string? pdfStage = null;
            string? markdownStage = null;
            if (savePdf)
            {
                pdfStage = Path.Combine(_inboxDirectory, ".capture-" + Guid.NewGuid().ToString("N") + ".pdf.tmp");
                staged.Add(pdfStage);
                var css = "body{font:11pt/1.55 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a}article{max-width:760px;margin:0 auto}h1{font-size:22pt;line-height:1.2}img{max-width:100%;height:auto}pre{white-space:pre-wrap;overflow-wrap:anywhere}a{color:#174ea6;overflow-wrap:anywhere}blockquote{border-left:3px solid #bbb;padding-left:1em;color:#555}" + GetFeedStylesCss();
                var html = ArticleHtmlBuilder.Build(entry, css, ArticleHtmlBuilder.PreviewPolicy);
                await _pdfRenderer.RenderAsync(html, pdfStage, GetFeedPdfProfile(), cancellationToken);
            }
            if (saveMarkdown)
            {
                markdownStage = Path.Combine(_inboxDirectory, ".capture-" + Guid.NewGuid().ToString("N") + ".md.tmp");
                staged.Add(markdownStage);
                var markdown = await MarkdownExport.FromArticleAsync(article, url, _feedHttp, cancellationToken);
                await File.WriteAllTextAsync(markdownStage, markdown, new System.Text.UTF8Encoding(false), cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (pdfStage is not null)
            {
                var destination = Path.Combine(_inboxDirectory, stem + ".pdf");
                File.Move(pdfStage, destination);
                published.Add(destination);
            }
            if (markdownStage is not null)
            {
                var destination = Path.Combine(_inboxDirectory, stem + ".md");
                File.Move(markdownStage, destination);
                published.Add(destination);
            }
            foreach (var output in published) MirrorGeneratedFile(output);
            RefreshTree();
            SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
            var result = "Guardado en Inbox: " + string.Join(" y ", published.Select(Path.GetFileName)) + ".";
            _status.Text = result;
            return result;
        }
        catch (Exception ex)
        {
            foreach (var path in published) try { File.Delete(path); } catch (IOException) { }
            _status.Text = ex is OperationCanceledException
                ? "Captura de página cancelada."
                : "No se pudo capturar la página: " + ex.Message;
            throw;
        }
        finally
        {
            foreach (var path in staged) try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
            SetBusy(false);
        }
    }
}
