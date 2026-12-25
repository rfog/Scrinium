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
    private async Task ImportFilesToInboxAsync()
    {
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar copias al Inbox local",
            AllowMultiple = true,
        });
        var paths = MacStorageItemPaths.GetLocalPathsAndDispose(selected);
        if (paths.Length == 0) return;
        var result = await Task.Run(() => InboxImportService.CopyFilesWithReadPolicy(paths, _inboxDirectory, CanCopyManagedSource));
        RefreshTree();
        if (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory)) ShowCurrentFolder();
        if (result.Copied > 0) await RefreshIndexesForPathsAsync(new[] { _inboxDirectory });
        _status.Text = $"Importados {result.Copied} de {paths.Length} archivos al Inbox. Los originales no se modificaron." +
                       (result.Errors.Count > 0 ? " Errores: " + string.Join(" · ", result.Errors) : "");
    }

    private async Task ImportFoldersToInboxAsync()
    {
        var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Importar copias de carpetas al Inbox local",
            AllowMultiple = true,
        });
        var paths = MacStorageItemPaths.GetLocalPathsAndDispose(selected);
        if (paths.Length == 0) return;
        var result = await Task.Run(() => InboxImportService.CopyFoldersWithReadPolicy(paths, _inboxDirectory, CanCopyManagedSource));
        RefreshTree();
        if (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory)) ShowCurrentFolder();
        if (result.Copied > 0) await RefreshIndexesForPathsAsync(new[] { _inboxDirectory });
        _status.Text = $"Importadas {result.Copied} de {paths.Length} carpetas al Inbox. Los originales no se modificaron." +
                       (result.SkippedLinks > 0 ? $" Se omitieron {result.SkippedLinks} enlaces simbólicos." : "") +
                       (result.Errors.Count > 0 ? " Errores: " + string.Join(" · ", result.Errors) : "");
    }

    private string SaveInboxNote(string title, string contents)
        => SaveNote(title, contents, _inboxDirectory);

    private string SaveNote(string title, string contents, string outputDirectory, string? overwriteName = null)
    {
        var name = MarkdownNoteStore.Save(outputDirectory, title, contents, overwriteName);
        MirrorGeneratedFile(Path.Combine(outputDirectory, name));
        return name;
    }

    private async Task CopySelectedToInboxAsync()
    {
        var sources = GetSelectedCopyPaths();
        if (sources.Count == 0 || sources.Any(source =>
                (!File.Exists(source) && !Directory.Exists(source)) ||
                !_config.Bases.Any(baseDefinition => IsWithinRoot(source, baseDefinition.BaseRoot)))) return;

        var searchHits = (_items.ItemsSource as IEnumerable<SearchHit>)?.ToArray();
        var searchSelection = _items.SelectedIndex;

        try
        {
            var copiedItems = new List<(string Source, string Destination)>();
            var result = await Task.Run(() => InboxImportService.CopyToFolderWithReadPolicy(sources, _inboxDirectory, copiedItems, CanCopyManagedSource));
            PushCopyHistoryBatch(copiedItems);
            _status.Text = $"Copiados {result.Copied} de {sources.Count} elementos a Inbox. El original no se modificó." +
                (result.SkippedLinks > 0 ? $" Se omitieron {result.SkippedLinks} enlaces simbólicos." : "") +
                (result.Errors.Count > 0 ? " Errores: " + string.Join("; ", result.Errors) : "");
            RefreshTree();
            if (searchHits is not null)
            {
                _items.ItemsSource = searchHits;
                _location.Text = "Resultados de búsqueda";
                if (searchSelection >= 0 && searchSelection < searchHits.Length) _items.SelectedIndex = searchSelection;
            }
            else if (_currentFolderPath is not null) ShowCurrentFolder();
            if (result.Copied > 0) await RefreshIndexesForPathsAsync(new[] { _inboxDirectory });
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo copiar a Inbox: " + ex.Message;
        }
    }

    private async Task CreateInboxNoteAsync()
    {
        var note = await new InboxNoteDialog("Nueva nota", "", isNew: true).ShowDialog<InboxNote?>(this);
        if (note is null) return;
        try
        {
            var name = FileNames.Sanitize(note.Title);
            var destination = GetAvailableInboxPath(name + ".md", isDirectory: false);
            WriteInboxNoteAtomically(destination, note.Content);
            MirrorGeneratedFile(destination);
            _status.Text = $"Nota guardada en Inbox: {Path.GetFileName(destination)}.";
            if (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory)) ShowCurrentFolder();
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar la nota: " + ex.Message; }
    }

    private async Task CreateTextDocumentAsync(string extension)
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath) || !CanNavigateToFolder(_currentFolderPath, _currentDefinition))
        {
            _status.Text = "Abre primero una carpeta de una base o del Inbox.";
            return;
        }

        var kind = extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ? "Markdown" :
            extension.Equals(".html", StringComparison.OrdinalIgnoreCase) || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase) ? "HTML" : "texto";
        var requested = await new TextPromptDialog($"Nuevo documento {kind}", "Nombre del documento (sin extensión)", "Nuevo documento")
            .ShowDialog<string?>(this);
        if (requested is null) return;

        var folder = _currentFolderPath;
        var definition = _currentDefinition;
        var root = definition?.BaseRoot ?? _inboxDirectory;
        try
        {
            var path = TextDocumentStore.CreateEmpty(folder, requested, extension, root);
            await ShowCurrentFolderAsync();
            _items.SelectedItem = _items.Items.OfType<FileEntry>().FirstOrDefault(entry => PathsEqual(entry.FullPath, path));
            if (definition is not null) await RefreshIndexesAsync(new[] { definition });
            else await RefreshIndexesForPathsAsync(new[] { path });
            _status.Text = $"Documento creado: {Path.GetFileName(path)}. El archivo está vacío y listo para editar.";
        }
        catch (Exception ex) { _status.Text = "No se pudo crear el documento: " + ex.Message; }
    }

    /// <summary>«Nuevo ▸ Carpeta» (port of Anaquel 1.9.6): a folder in the folder in view (a base or the Inbox), then selected in the list.</summary>
    private async Task CreateFolderHereAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath) || !CanNavigateToFolder(_currentFolderPath, _currentDefinition))
        {
            _status.Text = "Abre primero una carpeta de una base o del Inbox.";
            return;
        }
        var requested = (await new TextPromptDialog("Nueva carpeta", "Nombre de la carpeta", "Nueva carpeta").ShowDialog<string?>(this))?.Trim();
        if (string.IsNullOrWhiteSpace(requested)) return;
        if (requested is "." or ".." || requested.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            requested.Contains(Path.DirectorySeparatorChar) || requested.Contains(Path.AltDirectorySeparatorChar))
        {
            _status.Text = "Escribe un nombre de carpeta válido, sin separadores de ruta.";
            return;
        }
        var folder = _currentFolderPath;
        var root = _currentDefinition?.BaseRoot ?? _inboxDirectory;
        if (ContainsDirectorySymlink(folder, root)) { _status.Text = "No se crean carpetas a través de enlaces simbólicos."; return; }
        var destination = Path.Combine(folder, requested);
        if (Directory.Exists(destination) || File.Exists(destination)) { _status.Text = $"Ya existe «{requested}» en esta carpeta."; return; }
        try
        {
            Directory.CreateDirectory(destination);
            RefreshTree();
            await ShowCurrentFolderAsync();
            _items.SelectedItem = _items.Items.OfType<FileEntry>().FirstOrDefault(entry => PathsEqual(entry.FullPath, destination));
            _status.Text = $"Carpeta creada: {requested}.";
        }
        catch (Exception ex) { _status.Text = "No se pudo crear la carpeta: " + ex.Message; }
    }

    private async Task CreateInboxFolderAsync()
    {
        var requestedName = await new TextPromptDialog("Nueva carpeta en Inbox", "Nombre de la carpeta", "Nueva carpeta")
            .ShowDialog<string?>(this);
        var name = requestedName?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
        {
            _status.Text = "Escribe un nombre de carpeta válido, sin separadores de ruta.";
            return;
        }

        try
        {
            var destination = GetAvailablePath(_inboxDirectory, name, isDirectory: true);
            Directory.CreateDirectory(destination);
            var inboxNode = _tree.Items.OfType<TreeViewItem>().FirstOrDefault(node =>
                node.Tag is FolderTag { Definition: null } tag &&
                PathsEqual(tag.Path, _inboxDirectory));
            if (inboxNode is not null)
            {
                PopulateChildren(inboxNode);
                var alreadyListed = inboxNode.Items.OfType<TreeViewItem>().Any(child =>
                    child.Tag is FolderTag folderTag &&
                    PathsEqual(folderTag.Path, destination));
                if (!alreadyListed)
                    inboxNode.Items.Add(CreateTreeItem(destination, Path.GetFileName(destination), definition: null));
            }
            if (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory)) ShowCurrentFolder();
            _status.Text = $"Carpeta creada en Inbox: {Path.GetFileName(destination)}.";
        }
        catch (Exception ex) { _status.Text = "No se pudo crear la carpeta en Inbox: " + ex.Message; }
    }

    private async Task EditInboxNoteAsync()
    {
        var path = GetSelectedFilePath();
        if (path is null || !IsWithinRoot(path, _inboxDirectory) || !File.Exists(path)) return;
        try
        {
            EnsureManagedSourceReadable(path);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("No se editan enlaces simbólicos desde el Inbox.");
            if (string.Equals(Path.GetExtension(path), ".rtf", StringComparison.OrdinalIgnoreCase))
            {
                var editor = MacRtfEditorService.Start(path);
                _status.Text = "El documento se abrió en TextEdit. La vista se actualizará cuando guardes, aunque TextEdit siga abierto.";
                _ = RefreshAfterNativeRtfEditAsync(editor, path);
                return;
            }
            if (!IsEditableInboxTextFile(path)) return;
            var original = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => InboxTextDocumentService.Read(path)));
            string? ValidateEncoding(string editedText)
            {
                try { _ = original.Encode(editedText); return null; }
                catch (System.Text.EncoderFallbackException) { return "Este texto contiene caracteres que la codificación original no puede guardar. Elimínalos o sustitúyelos para conservar el formato del archivo."; }
            }
            var note = await new InboxNoteDialog(Path.GetFileNameWithoutExtension(path), original.Text, isNew: false, validateContent: ValidateEncoding).ShowDialog<InboxNote?>(this);
            if (note is null) return;
            var saveAgainst = original;
            while (true)
            {
                try
                {
                    var snapshot = saveAgainst;
                    await Task.Run(() =>
                    {
                        EnsureManagedSourceReadable(path);
                        InboxTextDocumentService.Save(path, snapshot, note.Content);
                    });
                    MirrorGeneratedFile(path);
                    break;
                }
                catch (InboxTextConflictException)
                {
                    if (await new InboxTextConflictDialog(Path.GetFileName(path)).ShowDialog<bool>(this) != true)
                    {
                        var external = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => InboxTextDocumentService.Read(path)));
                        if (!string.IsNullOrWhiteSpace(_currentFolderPath) && IsWithinRoot(_currentFolderPath, _inboxDirectory))
                        {
                            await ShowCurrentFolderAsync();
                            var externalEntry = _items.Items.OfType<FileEntry>().FirstOrDefault(entry => PathsEqual(entry.FullPath, path));
                            if (externalEntry is not null)
                            {
                                _items.SelectedItem = externalEntry;
                                await ShowSelectedPreviewAsync();
                            }
                            else _preview.Text = external.Text;
                        }
                        else _preview.Text = external.Text;
                        _status.Text = "Se conservó la versión externa del archivo; no se reemplazó.";
                        return;
                    }
                    var latest = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => InboxTextDocumentService.Read(path)));
                    saveAgainst = original with { Fingerprint = latest.Fingerprint };
                }
                catch (Exception ex) when (InboxTextSaveRecoveryPolicy.ShouldRetainDraft(ex))
                {
                    MacAppLog.Warn($"Editor Inbox: no se pudo guardar {Path.GetFileName(path)}; se conserva el borrador: {ex.Message}");
                    var holders = ex is IOException
                        ? await MacOpenFileDiagnostics.FindHoldersAsync(path)
                        : Array.Empty<string>();
                    var saveError = holders.Count > 0
                        ? $"No se pudo guardar el archivo. Lo tienen abierto: {string.Join(", ", holders)}. El texto sigue disponible; cierra el fichero en esa app y vuelve a Guardar."
                        : "No se pudo guardar el archivo. El texto que editaste sigue disponible; corrige el problema y vuelve a Guardar.";
                    note = await new InboxNoteDialog(
                        Path.GetFileNameWithoutExtension(path),
                        note.Content,
                        isNew: false,
                        validateContent: ValidateEncoding,
                        saveError: saveError)
                        .ShowDialog<InboxNote?>(this);
                    if (note is null) return;
                }
            }
            if (!string.IsNullOrWhiteSpace(_currentFolderPath) && IsWithinRoot(_currentFolderPath, _inboxDirectory))
            {
                await ShowCurrentFolderAsync();
                var updatedEntry = _items.Items.OfType<FileEntry>().FirstOrDefault(entry => PathsEqual(entry.FullPath, path));
                if (updatedEntry is not null)
                {
                    _items.SelectedItem = updatedEntry;
                    await ShowSelectedPreviewAsync();
                }
            }
            else _preview.Text = note.Content;
            _status.Text = $"Documento actualizado: {Path.GetFileName(path)}.";
        }
        catch (Exception ex) { _status.Text = "No se pudo editar el documento: " + ex.Message; }
    }

    private async Task EditInboxOfficeAsync()
    {
        var path = GetSelectedFilePath();
        var validationError = InboxOfficeEditor.ValidatePath(path, _inboxDirectory);
        if (GetSelectedCopyPaths().Count != 1 || validationError is not null)
        {
            _status.Text = validationError ?? "Selecciona un único documento Office del Inbox.";
            return;
        }
        if (!OperatingSystem.IsMacOS()) { _status.Text = "La edición externa de Office requiere macOS."; return; }
        if (_externalOfficeEditCts is not null) { _status.Text = "Ya hay un documento abierto para edición."; return; }

        var cancellation = new CancellationTokenSource();
        _externalOfficeEditCts = cancellation;
        try
        {
            EnsureManagedSourceReadable(path!);
            var before = await InboxOfficeEditor.FingerprintAsync(path!, cancellation.Token);
            SetBusy(true, $"Editando {Path.GetFileName(path)} en la aplicación predeterminada. Cierra esa aplicación para volver a Anaquel.");
            EnsureManagedSourceReadable(path!);
            await InboxOfficeEditor.OpenAndWaitAsync(path!, cancellation.Token);
            var existsAfterEdit = File.Exists(path!);
            if (existsAfterEdit && InboxOfficeEditor.ValidatePath(path, _inboxDirectory) is { } postEditError)
            {
                if (_currentFolderPath is not null && PathsEqual(_currentFolderPath, Path.GetDirectoryName(path!)!) && IsWithinRoot(_currentFolderPath, _inboxDirectory))
                    await ShowCurrentFolderAsync();
                _status.Text = "La ruta del documento cambió durante la edición; no se volvió a leer: " + postEditError;
                return;
            }
            if (existsAfterEdit) EnsureManagedSourceReadable(path!);
            var after = existsAfterEdit ? await InboxOfficeEditor.FingerprintAsync(path!, cancellation.Token) : Array.Empty<byte>();
            var changed = !existsAfterEdit || !CryptographicOperations.FixedTimeEquals(before, after);
            if (changed)
            {
                if (existsAfterEdit) MirrorGeneratedFile(path!);
                else QueueIndexRefreshForPath(Path.GetDirectoryName(path!)!);
            }
            if (changed && _currentFolderPath is not null &&
                PathsEqual(_currentFolderPath, Path.GetDirectoryName(path!)!) && IsWithinRoot(_currentFolderPath, _inboxDirectory))
            {
                await ShowCurrentFolderAsync();
                var updated = _items.Items.OfType<FileEntry>().FirstOrDefault(entry => PathsEqual(entry.FullPath, path!));
                if (updated is not null)
                {
                    _items.SelectedItem = updated;
                    await ShowSelectedPreviewAsync();
                }
                else _preview.Text = "El documento ya no está en esta carpeta del Inbox.";
            }
            _status.Text = !existsAfterEdit
                ? $"El documento dejó de estar en el Inbox: {Path.GetFileName(path)}."
                : changed ? $"Documento del Inbox actualizado: {Path.GetFileName(path)}." : "El documento Office no ha cambiado.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _status.Text = "Se canceló la espera del editor externo; el documento puede seguir abierto.";
        }
        catch (Exception ex) { _status.Text = "No se pudo editar el documento Office: " + ex.Message; }
        finally
        {
            if (ReferenceEquals(_externalOfficeEditCts, cancellation)) _externalOfficeEditCts = null;
            cancellation.Dispose();
            SetBusy(false);
        }
    }

    private async Task RefreshAfterNativeRtfEditAsync(Process editor, string path)
    {
        using (editor)
        {
            try { await MacRtfEditorService.WatchEditsAsync(editor, path, () => RefreshNativeRtfPreviewOnUiAsync(path)); }
            catch (Exception ex) { Dispatcher.UIThread.Post(() => _status.Text = "No se pudo seguir la edición en TextEdit: " + ex.Message); return; }
        }
    }

    private Task RefreshNativeRtfPreviewOnUiAsync(string path)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try { await RefreshNativeRtfPreviewAsync(path); completion.TrySetResult(true); }
            catch (Exception ex)
            {
                _status.Text = "El RTF se guardó, pero no se pudo actualizar su vista: " + ex.Message;
                completion.TrySetResult(false);
            }
        });
        return completion.Task;
    }

    private async Task RefreshNativeRtfPreviewAsync(string path)
    {
        if (!IsWithinRoot(path, _inboxDirectory)) return;
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            _status.Text = "El RTF se convirtió en un enlace simbólico; no se leyó ni se copió.";
            return;
        }
        if (!File.Exists(path))
        {
            var parent = Path.GetDirectoryName(path);
            if (parent is not null && Directory.Exists(parent)) QueueIndexRefreshForPath(parent);
            return;
        }
        MirrorGeneratedFile(path);
        if (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory))
        {
            await ShowCurrentFolderAsync();
            var updated = _items.Items.OfType<FileEntry>().FirstOrDefault(entry => PathsEqual(entry.FullPath, path));
            if (updated is not null)
            {
                _items.SelectedItem = updated;
                await ShowSelectedPreviewAsync();
            }
        }
        _status.Text = "Vista previa RTF actualizada tras editar en TextEdit.";
    }

    private static void WriteInboxNoteAtomically(string destination, string content)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, content, new System.Text.UTF8Encoding(false));
            File.Move(temporary, destination, overwrite: File.Exists(destination));
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private string GetAvailableInboxPath(string name, bool isDirectory)
    {
        var destination = Path.Combine(_inboxDirectory, name);
        var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isDirectory ? "" : Path.GetExtension(name);
        for (var suffix = 2; File.Exists(destination) || Directory.Exists(destination); suffix++)
            destination = Path.Combine(_inboxDirectory, $"{stem} ({suffix}){extension}");
        return destination;
    }

    private static int CopyDirectoryToInbox(string source, string destination)
    {
        var skippedLinks = 0;
        Directory.CreateDirectory(destination);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    skippedLinks++;
                    continue;
                }

                var target = Path.Combine(destination, Path.GetFileName(entry));
                if ((attributes & FileAttributes.Directory) != 0)
                    skippedLinks += CopyDirectoryToInbox(entry, target);
                else
                    File.Copy(entry, target, overwrite: false);
            }
            return skippedLinks;
        }
        catch
        {
            Directory.Delete(destination, recursive: true);
            throw;
        }
    }
}
