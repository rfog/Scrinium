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
    /// <summary>The selected PDFs (in the list or among the results) that still exist.</summary>
    private List<string> SelectedPdfPaths() => GetSelectedCopyPaths()
        .Where(path => File.Exists(path) && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
        .Distinct(PathComparer()).ToList();

    /// <summary>
    /// «Anotaciones del PDF ▸ a Markdown» (port of Anaquel 1.9.6): the annotations of each selected PDF as «Nombre - notas.md» in the Inbox, with the text
    /// each highlight, underline or strike-out covers. The original is only read.
    /// </summary>
    private async Task ExtractPdfNotesToMarkdownAsync()
    {
        var pdfs = SelectedPdfPaths();
        if (pdfs.Count == 0) { _status.Text = "Selecciona uno o más PDF."; return; }
        var created = new List<string>();
        var problems = new List<string>();
        foreach (var pdf in pdfs)
        {
            var name = Path.GetFileName(pdf);
            if (!await CanReadManagedSourceAsync(pdf)) { problems.Add(name + ": la base no autoriza leerlo"); continue; }
            _status.Text = $"Leyendo las anotaciones de «{name}»…";
            try
            {
                var notes = await Task.Run(() => PdfAnnotations.Read(pdf));
                if (notes.Count == 0) { problems.Add(name + ": no tiene anotaciones"); continue; }
                var target = await Task.Run(() => WriteInboxFile(Path.GetFileNameWithoutExtension(pdf) + " - notas.md", staging =>
                    File.WriteAllText(staging, PdfAnnotations.ToMarkdown(name, notes), new System.Text.UTF8Encoding(false))));
                created.Add(target);
                Relate(target, pdf, "notas");
                MacAppLog.Info($"Anotaciones de «{name}»: {notes.Count} → {target}");
            }
            catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
        }
        FinishPdfNotes(created, problems, "nota(s) en Markdown");
    }

    /// <summary>«Anotaciones del PDF ▸ Páginas anotadas a un PDF»: only the pages with annotations, whole, as «Nombre - notas.pdf» in the Inbox.</summary>
    private async Task ExtractAnnotatedPagesAsync()
    {
        var pdfs = SelectedPdfPaths();
        if (pdfs.Count == 0) { _status.Text = "Selecciona uno o más PDF."; return; }
        var created = new List<string>();
        var problems = new List<string>();
        foreach (var pdf in pdfs)
        {
            var name = Path.GetFileName(pdf);
            if (!await CanReadManagedSourceAsync(pdf)) { problems.Add(name + ": la base no autoriza leerlo"); continue; }
            _status.Text = $"Buscando las páginas con anotaciones de «{name}»…";
            try
            {
                var pages = await Task.Run(() => PdfAnnotations.PagesWithAnnotations(pdf));
                if (pages.Count == 0) { problems.Add(name + ": no tiene anotaciones"); continue; }
                var target = await Task.Run(() => WriteInboxFile(Path.GetFileNameWithoutExtension(pdf) + " - notas.pdf", staging =>
                    MacPdfPageService.Extract(pdf, pages, staging, null, CanCopyManagedSource)));
                created.Add(target);
                Relate(target, pdf, "notas");
                MacAppLog.Info($"Páginas con anotaciones de «{name}»: {PdfPages.DescribePages(pages)} → {target}");
            }
            catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
        }
        FinishPdfNotes(created, problems, "PDF con las páginas anotadas");
    }

    /// <summary>Builds the file under a temporary name in the Inbox, then renames it in, so a sync client never sees it half written. The name is made unique.</summary>
    private string WriteInboxFile(string name, Action<string> write)
    {
        Directory.CreateDirectory(_inboxDirectory);
        var target = GetAvailableInboxPath(FileNames.Sanitize(name), isDirectory: false);
        var staging = Path.Combine(_inboxDirectory, "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            write(staging);
            File.Move(staging, target);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
        return target;
    }

    private void FinishPdfNotes(List<string> created, List<string> problems, string what)
    {
        foreach (var file in created) MirrorGeneratedFile(file);
        if (created.Count > 0)
        {
            RefreshTree();
            if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
        }
        _status.Text = (created.Count > 0 ? $"{created.Count} {what} en el Inbox" : "No se creó nada") +
                       (problems.Count > 0 ? " — " + string.Join("; ", problems) : ".");
    }
}
