using System.Diagnostics;
using Avalonia.Platform.Storage;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>The text as a book for an e-reader.</summary>
internal sealed partial class MainWindow
{
    async Task ExportEpubAsync()
    {
        if (_process is not { } process || _work != null) return;
        if (Enumerable.Range(0, _items.Count).All(i => process.Project.SettingsOf(i).Skip == true)) { await MessageWindow.AskAsync(this, "Has dejado fuera todas las páginas."); return; }
        var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar a ePub", SuggestedFileName = DocumentName(), DefaultExtension = "epub", ShowOverwritePrompt = true,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(_archivePath ?? _files[0]))),
            FileTypeChoices = new[] { new FilePickerFileType("ePub") { Patterns = new[] { "*.epub" }, AppleUniformTypeIdentifiers = new[] { "org.idpf.epub-container" }, MimeTypes = new[] { "application/epub+zip" } } },
        });
        if (picked?.TryGetLocalPath() is not { } target) return;
        StopView();
        await DoAsync("Exportando a ePub…", async ct =>
        {
            var progress = new Progress<PageStep>(step => { if (_work != null) Advance("Exportando la página " + (step.Page + 1), step.Page, step.Total); });
            var watch = Stopwatch.StartNew();
            var (title, author) = PdfLabels.FromName(DocumentName());
            var made = await Task.Run(() => process.WriteEpubAsync(target, title, author, progress, ct), ct);
            (_written, _unsaved) = (target, true); // what was read meanwhile
            foreach (var item in _items) ShowRead(item);
            var size = new FileInfo(target).Length;
            OcrLog.Info($"Exportado «{Path.GetFileName(target)}»: {Count(made.Pages)}, {made.Chapters} capítulos, {made.Pictures} imágenes, {made.Unreadable} sin leer, {size} bytes, {watch.Elapsed.TotalSeconds:0.0} s");
            var parts = new List<string> { "Exportado: " + Count(made.Pages) };
            if (made.Chapters > 0) parts.Add(made.Chapters + (made.Chapters == 1 ? " capítulo" : " capítulos"));
            if (made.Pictures > 0) parts.Add(made.Pictures + (made.Pictures == 1 ? " imagen" : " imágenes"));
            if (made.Unreadable > 0) parts.Add(made.Unreadable + " fuera por no poder leerse");
            return string.Join(", ", parts) + ", " + Size(size) + ".";
        }, "No se pudo exportar a ePub");
        RefreshView();
    }
}
