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
    private async Task ConfigurePdfAnnotationSettingsAsync()
    {
        var selection = await new MacPdfAnnotationSettingsDialog(_config.PdfAnnotations)
            .ShowDialog<MacPdfAnnotationSettingsSelection?>(this);
        if (selection is null) return;
        var previous = _config.PdfAnnotations.Copy();
        _config.PdfAnnotations = new MacPdfAnnotationSettings
        {
            HighlightColor = selection.HighlightColor,
            HighlightColors = selection.HighlightColors,
            NoteTextColor = selection.NoteTextColor,
            NoteFontSize = selection.NoteFontSize,
            InkColor = selection.InkColor,
            InkThickness = selection.InkThickness,
        };
        var error = _config.PdfAnnotations.Validate();
        if (error is not null) { _config.PdfAnnotations = previous; _status.Text = error; return; }
        try { SaveConfig(); _status.Text = "Preferencias de anotación PDF guardadas."; }
        catch (Exception ex) { _config.PdfAnnotations = previous; _status.Text = "No se pudieron guardar las preferencias PDF: " + ex.Message; }
    }

    private async Task OpenPdfAnnotationAsync()
    {
        var path = GetSelectedCopyPaths().FirstOrDefault(candidate =>
            string.Equals(Path.GetExtension(candidate), ".pdf", StringComparison.OrdinalIgnoreCase));
        if (path is null)
        {
            var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "PDF a anotar",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } } },
            });
            path = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault();
            if (path is null) return;
        }
        await PreviewPdfPathAsync(path, initialSearchQuery: null);
    }

    private async Task CombineSelectedPdfsAsync()
    {
        var paths = GetSelectedCopyPaths().Where(File.Exists)
            .Where(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            .Distinct(PathComparer()).ToArray();
        if (paths.Length < 2)
        {
            _status.Text = "Selecciona al menos dos archivos PDF.";
            return;
        }
        var chosen = await new MergePdfDialog(paths, Path.GetFileNameWithoutExtension(paths[0]) + " (unido)").ShowDialog<MergePdfChoice?>(this);
        if (chosen is null) return;
        paths = chosen.Paths.ToArray();

        SetBusy(true, "Comprobando los PDF seleccionados…");
        try
        {
            var sources = new List<PdfPageSource>();
            var encrypted = false;
            var signedFiles = new List<string>();
            foreach (var path in paths)
            {
                var (info, password, cancelled) = await InspectPdfWithPasswordAsync(path);
                if (cancelled) return;
                if (info.NeedsPassword)
                {
                    _status.Text = $"No se pudo abrir «{Path.GetFileName(path)}» con esa contraseña. No se creó el PDF combinado.";
                    return;
                }
                if (info.PageCount < 1)
                {
                    _status.Text = $"«{Path.GetFileName(path)}» no contiene páginas. No se creó el PDF combinado.";
                    return;
                }
                encrypted |= info.IsEncrypted;
                if (info.Signed) signedFiles.Add(Path.GetFileName(path));
                sources.Add(new PdfPageSource(path, password ?? ""));
            }

            if (signedFiles.Count > 0)
            {
                var confirm = new Window
                {
                    Title = "PDF con firma digital",
                    Width = 500,
                    SizeToContent = SizeToContent.Height,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                };
                var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(20) };
                panel.Children.Add(new TextBlock
                {
                    Text = "Combinar páginas no conserva la validez de las firmas digitales de estos originales:\n\n" +
                           string.Join("\n", signedFiles) + "\n\nLos originales no se modificarán.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                });
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
                var cancel = new Button { Content = "Cancelar" };
                var continueWithCopies = new Button { Content = "Combinar copias" };
                cancel.Click += (_, _) => confirm.Close(false);
                continueWithCopies.Click += (_, _) => confirm.Close(true);
                buttons.Children.Add(cancel);
                buttons.Children.Add(continueWithCopies);
                panel.Children.Add(buttons);
                confirm.Content = panel;
                if (await confirm.ShowDialog<bool>(this) != true) return;
            }

            string? outputPassword = null;
            if (encrypted)
            {
                outputPassword = await new PasswordPromptDialog("PDF combinado", "Al menos un documento está protegido. Escribe una contraseña para proteger el PDF combinado. Solo se usará durante esta operación y no se guardará.", confirm: true)
                    .ShowDialog<string?>(this);
                if (string.IsNullOrEmpty(outputPassword)) return;
            }

            var destination = GetAvailableInboxPath(FileNames.Sanitize(chosen.Name) + ".pdf", isDirectory: false);
            var written = await Task.Run(() => MacPdfPageService.Combine(sources, destination, outputPassword, CanCopyManagedSource));
            MirrorGeneratedFile(destination);
            foreach (var source in paths) Relate(destination, source, "unido");
            RefreshTree();
            if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
            _status.Text = $"PDF unido en el Inbox: {Path.GetFileName(destination)} ({written} páginas de {paths.Length} archivos). Los originales se conservaron.";
        }
        catch (Exception ex) { _status.Text = "No se pudieron combinar los PDF: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private readonly Dictionary<string, PdfPageOrganizerWindow> _pageOrganizers = new(StringComparer.OrdinalIgnoreCase);

    private async Task OpenSelectedPdfOrganizerAsync()
    {
        var source = GetSelectedFilePath();
        if (source is null || !string.Equals(Path.GetExtension(source), ".pdf", StringComparison.OrdinalIgnoreCase)) return;
        if (_pageOrganizers.TryGetValue(source, out var open)) { open.Activate(); return; }
        try
        {
            var (info, password, cancelled) = await InspectPdfWithPasswordAsync(source);
            if (cancelled) return;
            if (info.NeedsPassword || info.PageCount < 1)
            {
                _status.Text = info.NeedsPassword ? "La contraseña no es correcta. El PDF no se modificó." : "El PDF no contiene páginas.";
                return;
            }
            if (info.Signed || info.ReadOnly)
            {
                var warning = new Window
                {
                    Title = info.Signed ? "PDF con firma digital" : "PDF de solo lectura",
                    Width = 500,
                    SizeToContent = SizeToContent.Height,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                };
                var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(20) };
                panel.Children.Add(new TextBlock
                {
                    Text = info.Signed
                        ? "El PDF tiene una firma digital. Girar páginas en el original la invalidaría; solo se podrá guardar una copia. La copia puede no conservar una firma válida."
                        : "El PDF es de solo lectura. Las páginas giradas o extraídas se guardarán como copia en el Inbox; el original se conservará.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                });
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
                var cancelButton = new Button { Content = "Cancelar" };
                var continueButton = new Button { Content = "Continuar con la copia" };
                cancelButton.Click += (_, _) => warning.Close(false);
                continueButton.Click += (_, _) => warning.Close(true);
                buttons.Children.Add(cancelButton);
                buttons.Children.Add(continueButton);
                panel.Children.Add(buttons);
                warning.Content = panel;
                if (await warning.ShowDialog<bool>(this) != true) return;
            }

            if (_pageOrganizers.TryGetValue(source, out open)) { open.Activate(); return; }
            var organizer = _pageOrganizers[source] = new PdfPageOrganizerWindow(source, info.PageCount, _ocrProvider,
                path => MacPdfPageService.Inspect(path, null, CanCopyManagedSource), password);
            var closed = new TaskCompletionSource();
            organizer.Closed += (_, _) => { _pageOrganizers.Remove(source); closed.TrySetResult(); };
            organizer.Show(this);
            await closed.Task;
            if (organizer.Request is not { } request) return;
            var pages = request.Pages;
            if (request.Action == PdfPageOrganizerAction.Arrange)
            {
                var arranged = GetAvailableInboxPath(Path.GetFileNameWithoutExtension(source) + (request.HasAddedPages ? " (modificado).pdf" : " (reordenado).pdf"), isDirectory: false);
                var written = await Task.Run(() => MacPdfPageService.Assemble(source, request.Picks!, arranged, password, CanCopyManagedSource));
                MirrorGeneratedFile(arranged);
                Relate(arranged, source, request.HasAddedPages ? "modificado" : "reordenado");
                RefreshTree();
                if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
                _status.Text = $"PDF nuevo en el Inbox: {Path.GetFileName(arranged)} ({written} páginas). El PDF original se conservó.";
                return;
            }
            if (request.Action == PdfPageOrganizerAction.Extract)
            {
                var description = PdfPages.DescribePages(pages);
                var destination = GetAvailableInboxPath(Path.GetFileNameWithoutExtension(source) + " - páginas " + description + ".pdf", isDirectory: false);
                var written = await Task.Run(() => MacPdfPageService.Extract(source, pages, destination, password, CanCopyManagedSource));
                MirrorGeneratedFile(destination);
                RefreshTree();
                if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
                _status.Text = $"Extraídas {written} páginas a Inbox: {Path.GetFileName(destination)}. El PDF original se conservó.";
                return;
            }

            var degrees = request.Action switch
            {
                PdfPageOrganizerAction.RotateLeft => -90,
                PdfPageOrganizerAction.RotateRight => 90,
                _ => 180,
            };
            var label = degrees switch { -90 => "90° a la izquierda", 90 => "90° a la derecha", _ => "180°" };
            var destinationChoice = info.Signed || info.ReadOnly
                ? PdfRotationDestination.InboxCopy
                : await new PdfRotationDestinationDialog(source).ShowDialog<PdfRotationDestination?>(this);
            if (destinationChoice is null) return;
            if (destinationChoice == PdfRotationDestination.ReplaceOriginal)
            {
                await Task.Run(() => MacPdfPageService.RotateAndReplace(source, pages, degrees, password, CanCopyManagedSource));
                await RefreshIndexesForPathsAsync(new[] { source });
                RefreshTree();
                if (_items.ItemsSource is IEnumerable<SearchHit>) await SearchAsync();
                else ShowCurrentFolder();
                _status.Text = $"Páginas giradas {label} en el PDF original: {Path.GetFileName(source)}. Índices actualizados.";
                return;
            }
            var target = GetAvailableInboxPath(Path.GetFileNameWithoutExtension(source) + " - girado " + PdfPages.DescribePages(pages) + ".pdf", isDirectory: false);
            await Task.Run(() => MacPdfPageService.Rotate(source, pages, degrees, password, target, CanCopyManagedSource));
            MirrorGeneratedFile(target);
            RefreshTree();
            if (_currentFolderPath is { } active && IsWithinRoot(active, _inboxDirectory)) ShowCurrentFolder();
            _status.Text = $"Páginas giradas {label} y guardadas en Inbox: {Path.GetFileName(target)}. El PDF original se conservó.";
        }
        catch (Exception ex) { _status.Text = "No se pudieron organizar las páginas PDF: " + ex.Message; }
    }

    private async Task<(PdfPagesInfo Info, string? Password, bool Cancelled)> InspectPdfWithPasswordAsync(string path)
    {
        if (!await CanReadManagedSourceAsync(path))
            throw new UnauthorizedAccessException("La política de lectura cloud bloqueó el acceso al PDF original.");
        var info = await Task.Run(() => MacPdfPageService.Inspect(path, null, CanCopyManagedSource));
        if (!info.NeedsPassword) return (info, null, false);
        var password = await new PasswordPromptDialog(Path.GetFileName(path)).ShowDialog<string?>(this);
        if (string.IsNullOrEmpty(password)) return (info, null, true);
        info = await Task.Run(() => MacPdfPageService.Inspect(path, password, CanCopyManagedSource));
        return (info, password, false);
    }
}
