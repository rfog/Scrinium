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
    private NotesBrowserWindow? _notesWindow;

    /// <summary>«Anotaciones de los PDF»: the annotations of every PDF of a folder, the Inbox or the bases in one searchable window (one at a time).</summary>
    private void OpenNotesBrowser()
    {
        if (_notesWindow is not null)
        {
            if (_notesWindow.WindowState == WindowState.Minimized) _notesWindow.WindowState = WindowState.Normal;
            _notesWindow.Activate();
            return;
        }

        var placeholders = new MacCloudPlaceholderDetector(_dataDirectory);
        _notesWindow = new NotesBrowserWindow(new NotesBrowserWindow.Callbacks(
            _dataDirectory,
            () => _currentFolderPath is { } folder && Directory.Exists(folder) ? folder : null,
            () => _inboxDirectory,
            () => _config.Bases.Select(definition => (definition.Name, definition.BaseRoot)).ToList(),
            CanCopyManagedSource,
            placeholders.Find,
            (path, page) => _ = PreviewPdfPathAsync(path, initialSearchQuery: null, page),
            path =>
            {
                MirrorGeneratedFile(path);
                RefreshTree();
                if (_currentFolderPath is { } current && IsWithinRoot(current, _inboxDirectory)) ShowCurrentFolder();
            },
            () => new List<string>(_config.NotesBases),
            chosen => { _config.NotesBases = chosen; SaveConfig(synchronizeSharedProfile: false); },
            () => _config.NotesSeenUntil,
            until => { _config.NotesSeenUntil = until; SaveConfig(synchronizeSharedProfile: false); },
            paths => Relations.IdsFor(paths)));
        _notesWindow.Closed += (_, _) => _notesWindow = null;
        _notesWindow.Show(this);
    }
}
