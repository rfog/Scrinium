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
    /// «Documentos relacionados» of the context menu (port of Anaquel 1.11.0): from a summary, an OCR copy, a translation or the notes of a PDF, «Ir al
    /// original»; from the original, each document made from it (<see cref="DocRelationStore"/>). Shown only for a single selected file that takes part.
    /// </summary>
    private void FillRelatedMenu(MenuItem menu, IReadOnlyList<string> selection)
    {
        menu.Items.Clear();
        menu.IsVisible = false;
        if (selection.Count != 1 || !File.Exists(selection[0])) return;
        var path = selection[0];
        List<(string? Path, string Kind)> origins;
        List<(string Path, string Kind)> derivatives;
        try
        {
            origins = Relations.OriginsOf(path);
            derivatives = Relations.DerivativesOf(path);
        }
        catch (Exception ex) { MacAppLog.Warn("Relaciones: " + ex.Message); return; }
        if (origins.Count == 0 && derivatives.Count == 0) return;

        foreach (var (origin, kind) in origins)
        {
            var item = new MenuItem
            {
                Header = origin is null ? $"Original ({kind}): ya no está" : $"Ir al original ({kind}): {Path.GetFileName(origin)}",
                IsEnabled = origin is not null,
            };
            if (origin is not null) item.Click += (_, _) => RevealIndexedFile(origin);
            menu.Items.Add(item);
        }
        if (origins.Count > 0 && derivatives.Count > 0) menu.Items.Add(new Separator());
        foreach (var (derived, kind) in derivatives)
        {
            var item = new MenuItem { Header = $"Derivado ({kind}): {Path.GetFileName(derived)}" };
            item.Click += (_, _) => RevealIndexedFile(derived);
            menu.Items.Add(item);
        }
        menu.IsVisible = true;
    }

    /// <summary>
    /// «Limpiar datos huérfanos…» (port of Anaquel 1.15.0): reading positions of PDFs no longer in the Inbox (and those over the 100 kept), and relations
    /// whose derived document is gone. Counts first, asks, then cleans; documents under an alias this Mac lacks are never judged gone (the files are shared).
    /// </summary>
    private async Task CleanOrphanDataAsync()
    {
        _status.Text = "Contando datos huérfanos…";
        int positions;
        (int Ids, int Links) relations;
        try
        {
            positions = await Task.Run(() => PdfPositions.CleanOrphans(apply: false));
            relations = await Task.Run(() => Relations.CleanOrphans(apply: false));
        }
        catch (Exception ex) { _status.Text = "No se pudieron revisar los datos: " + ex.Message; return; }
        if (positions == 0 && relations.Ids == 0 && relations.Links == 0)
        {
            _status.Text = "No hay datos huérfanos: todas las posiciones de lectura y relaciones apuntan a documentos que existen.";
            return;
        }
        var message = $"Se quitarán {positions} posición(es) de lectura de PDF que ya no están en el Inbox, " +
                      $"{relations.Links} relación(es) de documentos derivados que ya no existen y {relations.Ids} identificador(es) sin uso. " +
                      "Las relaciones cuyo original falta pero cuyo derivado sigue se conservan. ¿Continuar?";
        if (await new OrphanCleanupDialog(message).ShowDialog<bool>(this) != true) { _status.Text = "Limpieza cancelada."; return; }
        try
        {
            var removedPositions = await Task.Run(() => PdfPositions.CleanOrphans(apply: true));
            var removedRelations = await Task.Run(() => Relations.CleanOrphans(apply: true));
            _status.Text = $"Datos huérfanos limpiados: {removedPositions} posición(es), {removedRelations.Links} relación(es) y {removedRelations.Ids} identificador(es).";
            MacAppLog.Info("Limpieza de datos huérfanos: " + _status.Text);
        }
        catch (Exception ex) { _status.Text = "No se pudo completar la limpieza: " + ex.Message; }
    }

    private sealed class OrphanCleanupDialog : Window
    {
        public OrphanCleanupDialog(string message)
        {
            Title = "Limpiar datos huérfanos";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(20) };
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
            var cancel = new Button { Content = "Cancelar" };
            var clean = new Button { Content = "Limpiar" };
            cancel.Click += (_, _) => Close(false);
            clean.Click += (_, _) => Close(true);
            buttons.Children.Add(cancel);
            buttons.Children.Add(clean);
            panel.Children.Add(buttons);
            Content = panel;
        }
    }
}
