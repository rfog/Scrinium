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
    private static readonly string[] CalibreBooks = { ".epub", ".mobi", ".azw", ".azw3", ".kepub", ".fb2" };

    /// <summary>The viewer of an installed Calibre (in /Applications or ~/Applications), or null.</summary>
    private static string? CalibreViewer()
    {
        foreach (var folder in new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") })
        {
            var viewer = Path.Combine(folder, "calibre.app", "Contents", "MacOS", "ebook-viewer");
            if (File.Exists(viewer)) return viewer;
        }
        return null;
    }

    /// <summary>
    /// «Abrir con el lector de Calibre» (port of Anaquel 1.10.0): each selected book (at most five) in Calibre's own viewer, which remembers where the
    /// reading stopped. Without Calibre the entry is off and says why.
    /// </summary>
    private void OpenWithCalibre()
    {
        var viewer = CalibreViewer();
        if (viewer is null) { _status.Text = "No se encuentra Calibre en /Applications ni en ~/Applications."; return; }
        var books = GetSelectedCopyPaths().Where(path => File.Exists(path) && CalibreBooks.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Take(5).ToList();
        if (books.Count == 0) { _status.Text = "Selecciona uno o varios libros (ePub, MOBI, AZW, FB2…)."; return; }
        foreach (var book in books)
        {
            try { Process.Start(new ProcessStartInfo(viewer) { ArgumentList = { book }, UseShellExecute = false }); }
            catch (Exception ex) { _status.Text = "No se pudo abrir el lector de Calibre: " + ex.Message; return; }
        }
        _status.Text = books.Count == 1 ? $"Abierto en el lector de Calibre: {Path.GetFileName(books[0])}." : $"{books.Count} libros abiertos en el lector de Calibre.";
    }

    private async Task ConfigureMarkdownCssAsync()
    {
        var css = await new MarkdownCssDialog(_config.MarkdownCss).ShowDialog<string?>(this);
        if (css is null) return;
        _config.MarkdownCss = css.Length == 0 ? null : css;
        SaveConfig(synchronizeSharedProfile: false);
        _status.Text = _config.MarkdownCss is null ? "Los Markdown usan el estilo de serie." : "Estilo de los Markdown guardado.";
        if (_items.SelectedItem is FileEntry { IsDirectory: false } entry && IsMarkdownFile(entry.FullPath)) _ = ShowSelectedPreviewAsync();
    }
}
