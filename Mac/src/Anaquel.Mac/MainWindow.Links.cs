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

    /// <summary>
    /// «Copiar enlace al documento» (port of Anaquel 1.14.0): <c>scrinium://doc/&lt;uuid&gt;</c>, the same links as Anaquel for Windows. The UUID is the
    /// document's id in <see cref="DocRelationStore"/>, which follows the file when it is moved or renamed, so a link written in a note keeps working.
    /// </summary>
    private async Task CopyDocLinkAsync(bool markdown)
    {
        var selection = GetSelectedCopyPaths();
        if (selection.Count != 1 || !File.Exists(selection[0])) { _status.Text = "Selecciona un solo fichero para copiar su enlace."; return; }
        var path = selection[0];
        var ids = await Task.Run(() => Relations.IdsFor(new[] { path }));
        if (!ids.TryGetValue(path, out var id)) { _status.Text = "No se pudo crear el enlace de este documento."; return; }
        var url = ComposeDocLink(id, 0);
        var text = markdown ? $"[{Path.GetFileNameWithoutExtension(path)}]({url})" : url;
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        _status.Text = "Enlace copiado: " + text;
    }

    /// <summary>The link a summary carries to the file it was made from: it follows the file when it is moved, which a path would not. Empty when the file cannot have one.</summary>
    private Task<string> OriginalLinkAsync(string path) => Task.Run(() => DocLinks.Url(Relations, path) ?? "");

    internal static string ComposeDocLink(string id, int page) => DocLinks.Compose(id, page);

    internal static bool TryParseDocLink(string? url, out string id, out int page) => DocLinks.TryParse(url, out id, out page);

    /// <summary>Opens a link that macOS handed to Anaquel: a PDF at its page in the PDF view, anything else selected in its folder.</summary>
    internal async Task OpenDocLinkAsync(string url)
    {
        BringToFront();
        if (!TryParseDocLink(url, out var id, out var page)) { _status.Text = "El enlace no es un enlace de Scrinium válido: " + url; return; }
        var path = await Task.Run(() => Relations.PathOfId(id));
        if (path is null)
        {
            _status.Text = "El documento enlazado ya no existe, o está en una carpeta que este Mac no tiene definida.";
            return;
        }
        MacAppLog.Info($"Enlace abierto: {url} → {path}");
        if (page > 1 && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) await PreviewPdfPathAsync(path, initialSearchQuery: null, page);
        else RevealIndexedFile(path);
    }
}
