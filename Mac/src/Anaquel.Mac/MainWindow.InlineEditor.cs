using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal enum UnsavedEditChoice { Save, Discard, Cancel }

/// <summary>Leaving a document with changes in the preview editor: save, discard, or stay (only when staying is possible).</summary>
internal sealed class UnsavedEditDialog : Window
{
    public UnsavedEditDialog(string fileName, bool canStay, string discardLabel = "Descartar")
    {
        Title = "Cambios sin guardar";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = $"«{fileName}» tiene cambios sin guardar. ¿Quieres guardarlos?", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var discard = new Button { Content = discardLabel };
        discard.Click += (_, _) => Close(UnsavedEditChoice.Discard);
        buttons.Children.Add(discard);
        var stay = new Button { Content = "Cancelar", IsVisible = canStay };
        stay.Click += (_, _) => Close(UnsavedEditChoice.Cancel);
        buttons.Children.Add(stay);
        var save = new Button { Content = "Guardar" };
        save.Click += (_, _) => Close(UnsavedEditChoice.Save);
        buttons.Children.Add(save);
        if (canStay) MacDialogLayout.MarkButtons(stay, save);
        else { save.IsDefault = true; save.Classes.Add("accent"); }
        panel.Children.Add(buttons);
        Content = panel;
    }
}

/// <summary>
/// Editing a text or Markdown file of the Inbox inside the preview, as Scrinium for Windows does: a «Lectura / Edición» bar, Guardar (⌘S),
/// Descartar and a mark while there are unsaved changes. The file keeps its encoding and line endings (InboxTextDocumentService), a change
/// made outside since it was opened is asked about, and leaving the document with changes asks first. RTF still goes to TextEdit.
/// </summary>
internal sealed partial class MainWindow
{
    private const long InlineEditorMaximumBytes = 5L * 1024 * 1024;

    private readonly TextBox _inlineEditor = new()
    {
        AcceptsReturn = true,
        AcceptsTab = true,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        FontFamily = "Menlo, monospace",
        BorderThickness = new Avalonia.Thickness(0),
    };
    private readonly Button _readModeButton = new() { Content = "Lectura" };
    private readonly Button _editModeButton = new() { Content = "Edición" };
    private readonly Button _saveEditButton = new() { Content = "Guardar", IsEnabled = false };
    private readonly Button _discardEditButton = new() { Content = "Descartar", IsEnabled = false };
    private readonly TextBlock _editDirtyMark = new() { Text = "● sin guardar", IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
    private StackPanel? _editBar;

    private string? _editorPath;
    private InboxTextDocument? _editorOriginal;
    private bool _editorDirty;
    private bool _settingEditorText;
    private bool _askingToLeaveEditor;

    /// <summary>The bar over the preview; shown only for a text file of the Inbox.</summary>
    private Control BuildInlineEditBar()
    {
        _readModeButton.Click += async (_, _) => await LeaveInlineEditorAsync();
        _editModeButton.Click += async (_, _) => await EnterInlineEditorAsync();
        _saveEditButton.Click += async (_, _) => await SaveInlineEditorAsync();
        _discardEditButton.Click += async (_, _) => await DiscardInlineEditorAsync();
        ToolTip.SetTip(_readModeButton, "Ver el documento (los Markdown, con formato)");
        ToolTip.SetTip(_editModeButton, "Editar el texto aquí mismo");
        ToolTip.SetTip(_saveEditButton, "Guardar los cambios (⌘S)");
        ToolTip.SetTip(_discardEditButton, "Volver al texto guardado");
        // Avalonia raises TextChanged after the text is set, not inside the assignment: «unsaved» is decided by comparing with the saved text
        _inlineEditor.TextChanged += (_, _) =>
        {
            if (_editorPath is null || _editorOriginal is null) return;
            var dirty = !string.Equals(SameLineEnds(_inlineEditor.Text), SameLineEnds(_editorOriginal.Text), StringComparison.Ordinal);
            if (dirty != _editorDirty) SetEditorDirty(dirty);
        };
        _inlineEditor.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Meta)
            {
                e.Handled = true;
                await SaveInlineEditorAsync();
            }
        };
        _editBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Avalonia.Thickness(0, 0, 0, 6), IsVisible = false };
        _editBar.Children.Add(_readModeButton);
        _editBar.Children.Add(_editModeButton);
        _editBar.Children.Add(new Border { Width = 10 });
        _editBar.Children.Add(_saveEditButton);
        _editBar.Children.Add(_discardEditButton);
        _editBar.Children.Add(_editDirtyMark);
        UpdateEditModeButtons();
        return _editBar;
    }

    private bool IsInlineEditing => _editorPath is not null;

    /// <summary>The pencil button and «Editar texto del Inbox…»: RTF in TextEdit, as before; text, Markdown and HTML source here, in the preview.</summary>
    private async Task EditSelectedInboxTextAsync()
    {
        var path = GetSelectedFilePath();
        if (path is not null && CanEditInline(path)) await EnterInlineEditorAsync();
        else await EditInboxNoteAsync();
    }

    /// <summary>A text or Markdown file of the Inbox (not RTF: TextEdit edits it), small enough to edit here.</summary>
    private bool CanEditInline(string? path) =>
        path is not null && IsEditableInboxTextFile(path) && IsWithinRoot(path, _inboxDirectory) && File.Exists(path) &&
        new FileInfo(path).Length <= InlineEditorMaximumBytes && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    /// <summary>After the preview of the selection is chosen: show the bar for an editable file.</summary>
    private void UpdateInlineEditBar()
    {
        if (_editBar is null) return;
        var path = GetSelectedCopyPaths().Count == 1 ? GetSelectedFilePath() : null;
        _editBar.IsVisible = IsInlineEditing || CanEditInline(path);
        UpdateEditModeButtons();
    }

    private void UpdateEditModeButtons()
    {
        SetModeButton(_readModeButton, !IsInlineEditing);
        SetModeButton(_editModeButton, IsInlineEditing);
        _saveEditButton.IsEnabled = IsInlineEditing && _editorDirty;
        _discardEditButton.IsEnabled = IsInlineEditing && _editorDirty;
        _editDirtyMark.IsVisible = IsInlineEditing && _editorDirty;
    }

    private static void SetModeButton(Button button, bool active)
    {
        if (active) { if (!button.Classes.Contains("accent")) button.Classes.Add("accent"); }
        else button.Classes.Remove("accent");
    }

    private void SetEditorDirty(bool dirty)
    {
        _editorDirty = dirty;
        UpdateEditModeButtons();
    }

    private static string SameLineEnds(string? text) => (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    private void SetEditorText(string text)
    {
        _settingEditorText = true;
        try { _inlineEditor.Text = text; }
        finally { _settingEditorText = false; }
    }

    private async Task EnterInlineEditorAsync()
    {
        if (IsInlineEditing) return;
        var path = GetSelectedCopyPaths().Count == 1 ? GetSelectedFilePath() : null;
        if (!CanEditInline(path)) { _status.Text = "Solo se editan aquí ficheros de texto o Markdown del Inbox de hasta 5 MB."; return; }
        try
        {
            EnsureManagedSourceReadable(path!);
            var document = await Task.Run(() => ReadManagedSourceWithPolicy(path!, () => InboxTextDocumentService.Read(path!)));
            FlushMarkdownPosition();
            _editorPath = path;
            _editorOriginal = document;
            SetEditorText(document.Text);
            _editorDirty = false;
            _previewHost.Content = _inlineEditor;
            UpdateInlineEditBar();
            _inlineEditor.CaretIndex = 0;
            Dispatcher.UIThread.Post(() => _inlineEditor.Focus(), DispatcherPriority.Background);
            MacAppLog.Info("Editor del Inbox: edición de " + Path.GetFileName(path));
            _status.Text = $"Editando «{Path.GetFileName(path)}». ⌘S guarda; «Lectura» vuelve a la vista.";
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el documento para editar: " + ex.Message; }
    }

    /// <summary>«Lectura»: back to the normal preview, asking first if there are changes.</summary>
    private async Task LeaveInlineEditorAsync()
    {
        if (!IsInlineEditing) return;
        if (!await ConfirmLeaveInlineEditorAsync(canStay: true)) return;
        CloseInlineEditor();
        await ShowSelectedPreviewAsync();
    }

    private async Task DiscardInlineEditorAsync()
    {
        if (!IsInlineEditing || _editorOriginal is null) return;
        SetEditorText(_editorOriginal.Text);
        SetEditorDirty(false);
        _status.Text = "Cambios descartados.";
        await Task.CompletedTask;
    }

    private void CloseInlineEditor()
    {
        _editorPath = null;
        _editorOriginal = null;
        _editorDirty = false;
        SetEditorText("");
        if (ReferenceEquals(_previewHost.Content, _inlineEditor)) _previewHost.Content = _preview;
        UpdateInlineEditBar();
    }

    /// <summary>True when the editor can be left: no changes, saved, or discarded. False to stay (only offered when staying is possible).</summary>
    private async Task<bool> ConfirmLeaveInlineEditorAsync(bool canStay)
    {
        if (!IsInlineEditing || !_editorDirty) return true;
        _askingToLeaveEditor = true;
        try
        {
            var choice = await new UnsavedEditDialog(Path.GetFileName(_editorPath!), canStay).ShowDialog<UnsavedEditChoice?>(this) ??
                         (canStay ? UnsavedEditChoice.Cancel : UnsavedEditChoice.Save);
            if (choice == UnsavedEditChoice.Cancel) return false;
            if (choice == UnsavedEditChoice.Discard) return true;
            return await SaveInlineEditorAsync() || !canStay;
        }
        finally { _askingToLeaveEditor = false; }
    }

    /// <summary>
    /// Called first by <see cref="ShowSelectedPreviewAsync"/>. True when the preview must not change: the edited file is still the one
    /// selected (the folder watcher lists the folder again after a save), or the user chose to stay with the changes.
    /// </summary>
    private async Task<bool> KeepInlineEditorForSelectionAsync()
    {
        if (!IsInlineEditing || _askingToLeaveEditor) return IsInlineEditing && _askingToLeaveEditor;
        var selected = GetSelectedCopyPaths().Count == 1 ? GetSelectedFilePath() : null;
        if (selected is not null && PathsEqual(selected, _editorPath!)) return true;
        // A reload of the same folder empties the list for a moment: wait for the selection to come back
        if (_items.SelectedItem is null && _listedFolderPath is not null && _currentFolderPath is not null &&
            PathsEqual(_listedFolderPath, _currentFolderPath) && File.Exists(_editorPath!)) return true;
        var entry = _items.Items.OfType<FileEntry>().FirstOrDefault(candidate => PathsEqual(candidate.FullPath, _editorPath!));
        if (!await ConfirmLeaveInlineEditorAsync(canStay: entry is not null))
        {
            _items.SelectedItem = entry; // stay on the edited file; its SelectionChanged finds it is the edited one
            return true;
        }
        CloseInlineEditor();
        return false;
    }

    /// <summary>Saves the editor; true when it is saved (or there was nothing to save).</summary>
    private async Task<bool> SaveInlineEditorAsync()
    {
        if (!IsInlineEditing || _editorOriginal is null) return true;
        if (!_editorDirty) return true;
        var path = _editorPath!;
        var text = _inlineEditor.Text ?? "";
        try { _ = _editorOriginal.Encode(text); }
        catch (System.Text.EncoderFallbackException)
        {
            _status.Text = "El texto tiene caracteres que la codificación del fichero no puede guardar. Quítalos o sustitúyelos.";
            return false;
        }
        var saveAgainst = _editorOriginal;
        while (true)
        {
            try
            {
                var snapshot = saveAgainst;
                await Task.Run(() =>
                {
                    EnsureManagedSourceReadable(path);
                    InboxTextDocumentService.Save(path, snapshot, text);
                });
                break;
            }
            catch (InboxTextConflictException)
            {
                if (await new InboxTextConflictDialog(Path.GetFileName(path)).ShowDialog<bool>(this) != true)
                {
                    _status.Text = "El fichero cambió fuera de Scrinium: se conserva esa versión y tus cambios siguen en el editor sin guardar.";
                    return false;
                }
                var latest = await Task.Run(() => ReadManagedSourceWithPolicy(path, () => InboxTextDocumentService.Read(path)));
                saveAgainst = _editorOriginal with { Fingerprint = latest.Fingerprint };
            }
            catch (Exception ex) when (InboxTextSaveRecoveryPolicy.ShouldRetainDraft(ex))
            {
                MacAppLog.Warn($"Editor del Inbox: no se pudo guardar {Path.GetFileName(path)}; el texto sigue en el editor: {ex.Message}");
                var holders = ex is IOException ? await MacOpenFileDiagnostics.FindHoldersAsync(path) : Array.Empty<string>();
                _status.Text = holders.Count > 0
                    ? $"No se pudo guardar: lo tienen abierto {string.Join(", ", holders)}. El texto sigue en el editor."
                    : "No se pudo guardar: " + ex.Message + ". El texto sigue en el editor.";
                return false;
            }
        }
        try { _editorOriginal = await Task.Run(() => InboxTextDocumentService.Read(path)); }
        catch { _editorOriginal = saveAgainst with { Text = text }; }
        SetEditorDirty(false);
        // Not mirrored to the cache folder (as in Windows): it can be an import folder, and every ⌘S would leave another copy there
        _ = RefreshIndexesForPathsAsync(new[] { path });
        MacAppLog.Info("Editor del Inbox: guardado " + Path.GetFileName(path));
        _status.Text = $"Guardado «{Path.GetFileName(path)}».";
        return true;
    }

    /// <summary>When the window goes away with unsaved changes (quitting, logging out), the text goes to {datos}/recovery instead of being lost.</summary>
    private void SaveInlineEditorDraftOnExit()
    {
        if (!IsInlineEditing || !_editorDirty) return;
        try
        {
            var folder = Path.Combine(_dataDirectory, "recovery");
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(_editorPath)} {DateTime.Now:yyyy-MM-dd HH.mm.ss}{Path.GetExtension(_editorPath)}");
            File.WriteAllText(target, _inlineEditor.Text ?? "");
            MacAppLog.Warn("Editor del Inbox: la app se cerró con cambios sin guardar; el texto quedó en " + target);
        }
        catch (Exception ex) { MacAppLog.Warn("Editor del Inbox: no se pudo guardar el borrador al salir: " + ex.Message); }
    }
}
