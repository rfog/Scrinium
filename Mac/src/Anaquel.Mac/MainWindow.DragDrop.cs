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
    private void PrepareInternalDrag(PointerPressedEventArgs e, Control relativeTo, IReadOnlyList<string> paths)
    {
        ClearInternalDrag();
        if (!e.GetCurrentPoint(relativeTo).Properties.IsLeftButtonPressed || paths.Count == 0 ||
            paths.Any(path => !CanTransferPath(path))) return;
        _dragStart = e.GetPosition(relativeTo);
        _dragPaths = paths.ToArray();
        _dragPress = e;
    }

    private async Task TryStartInternalDragAsync(PointerEventArgs e, Control relativeTo)
    {
        if (_dragPress is not { } press || !e.GetCurrentPoint(relativeTo).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(relativeTo);
        if (Math.Abs(point.X - _dragStart.X) < 8 && Math.Abs(point.Y - _dragStart.Y) < 8) return;
        var paths = _dragPaths;
        ClearInternalDrag();
        _internalDropHandledDuringDrag = false;
        // AppKit refuses a drag whose items put nothing on the pasteboard, and the in-process
        // format puts nothing there: it rides on the first file item instead of its own.
        var data = new DataTransfer();
        var storageItems = new List<IStorageItem>();
        try
        {
            foreach (var path in paths)
            {
                var transferItem = new DataTransferItem();
                if (data.Items.Count == 0) transferItem.Set(InternalPathFormat, paths);
                try
                {
                    var fullPath = Path.GetFullPath(path);
                    IStorageItem? item = Directory.Exists(fullPath)
                        ? await StorageProvider.TryGetFolderFromPathAsync(new Uri(fullPath))
                        : File.Exists(fullPath)
                            ? await StorageProvider.TryGetFileFromPathAsync(new Uri(fullPath))
                            : null;
                    if (item is not null)
                    {
                        storageItems.Add(item);
                        transferItem.SetFile(item);
                    }
                    else transferItem.SetText(path);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("No se pudo preparar el elemento para arrastrar a Finder: " + ex.Message);
                    transferItem.SetText(path);
                }
                data.Add(transferItem);
            }
            var effect = await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy | DragDropEffects.Move);
            if (effect != DragDropEffects.None && !_internalDropHandledDuringDrag &&
                paths.Any(path => !File.Exists(path) && !Directory.Exists(path)))
            {
                // Finder moved them out of the base.
                RefreshTree();
                if (_items.ItemsSource is IEnumerable<FileEntry>) ShowCurrentFolder();
            }
        }
        finally
        {
            ClearDropFeedback();
            foreach (var item in storageItems) item.Dispose();
            _internalDropHandledDuringDrag = false;
        }
    }

    /// <summary>Marks the folder row or tree node a drop would land in; null clears the mark.</summary>
    private void SetDropHighlight(Control? target)
    {
        if (ReferenceEquals(_dropHighlight, target)) return;
        _dropHighlight?.Classes.Remove("aq-drop");
        _dropHighlight = target;
        target?.Classes.Add("aq-drop");
    }

    private void ClearDropFeedback()
    {
        SetDropHighlight(null);
        _dragHoverNode = null;
        _dragExpandTimer?.Stop();
    }

    private void HighlightListDropRow(object? source, bool valid)
    {
        var row = (source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        SetDropHighlight(valid && row?.DataContext is FileEntry { IsDirectory: true } ? row : null);
    }

    /// <summary>Marks the node under a drag and opens it when the drag rests on it, as Finder does.</summary>
    private void TrackTreeDragHover(TreeViewItem node, bool valid)
    {
        SetDropHighlight(valid ? node : null);
        if (ReferenceEquals(_dragHoverNode, node)) return;
        _dragHoverNode = node;
        _dragExpandTimer?.Stop();
        if (node.IsExpanded || node.Items.Count == 0) return;
        if (_dragExpandTimer is null)
        {
            _dragExpandTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _dragExpandTimer.Tick += (_, _) =>
            {
                _dragExpandTimer.Stop();
                if (_dragHoverNode is { IsExpanded: false } hovered) hovered.IsExpanded = true;
            };
        }
        _dragExpandTimer.Start();
    }

    /// <summary>Scrolls the list or the tree while a drag sits near its top or bottom edge.</summary>
    private static void AutoScrollDuringDrag(Control host, DragEventArgs e)
    {
        if (host.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } viewer) return;
        const double edge = 28, step = 20;
        var y = e.GetPosition(viewer).Y;
        var max = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        if (y < edge) viewer.Offset = new Avalonia.Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y - step));
        else if (y > viewer.Bounds.Height - edge) viewer.Offset = new Avalonia.Vector(viewer.Offset.X, Math.Min(max, viewer.Offset.Y + step));
    }

    private void AttachDragFeedback(Control host)
    {
        host.AddHandler(DragDrop.DragOverEvent, (_, e) => AutoScrollDuringDrag(host, e), RoutingStrategies.Bubble, handledEventsToo: true);
        host.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearDropFeedback(), RoutingStrategies.Bubble, handledEventsToo: true);
        host.AddHandler(DragDrop.DropEvent, (_, _) => ClearDropFeedback(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void ClearInternalDrag()
    {
        _dragPress = null;
        _dragPaths = Array.Empty<string>();
    }

    private bool CanDropInternalPaths(IReadOnlyList<string> sources, string target)
    {
        if (!Directory.Exists(target) || sources.Count == 0 || sources.Any(source => !CanTransferPath(source))) return false;
        if (!(_config.Bases.Any(baseDefinition => IsWithinRoot(target, baseDefinition.BaseRoot)) || IsWithinRoot(target, _inboxDirectory))) return false;
        if (new DirectoryInfo(target).LinkTarget is not null || ContainsDirectorySymlink(target, Path.GetPathRoot(Path.GetFullPath(target))!)) return false;
        if (sources.Any(source => (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)) return false;
        if (sources.Any(source => Directory.Exists(source) && IsWithinRoot(target, source))) return false;
        if (sources.Any(source => PathsEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source)) ?? "", target))) return false;
        return true;
    }

    private string? ResolveListDropTarget(object? source)
    {
        var row = (source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        var entry = row?.DataContext as FileEntry;
        return ResolveListDropTargetPath(entry?.IsDirectory == true, entry?.FullPath, _currentFolderPath);
    }

    internal static string? ResolveListDropTargetPath(bool rowIsDirectory, string? rowPath, string? currentFolder) =>
        rowIsDirectory ? rowPath : currentFolder;

    private bool CanAcceptExternalDrop(string target) => ExternalDropPolicy.CanAcceptFinderFiles(target,
        _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray());

    internal enum DropPayloadKind { None, InternalPaths, NativeFiles }

    internal static DropPayloadKind ClassifyDropPayload(IReadOnlyList<string>? internalPaths, bool hasNativeFiles) =>
        internalPaths is { Count: > 0 } ? DropPayloadKind.InternalPaths :
        hasNativeFiles ? DropPayloadKind.NativeFiles : DropPayloadKind.None;

    private async Task HandleTreeDropAsync(string target, DragEventArgs e)
    {
        e.Handled = true;
        var internalPaths = e.DataTransfer.TryGetValue(InternalPathFormat);
        var payloadKind = ClassifyDropPayload(internalPaths, DataTransferExtensions.Contains(e.DataTransfer, DataFormat.File));
        if (payloadKind == DropPayloadKind.InternalPaths && internalPaths is { Count: > 0 })
        {
            var move = !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            if (!CanDropInternalPaths(internalPaths, target)) { e.DragEffects = DragDropEffects.None; return; }
            _internalDropHandledDuringDrag = true;
            e.DragEffects = move ? DragDropEffects.Move : DragDropEffects.Copy;
            await TransferPathsToFolderAsync(internalPaths, target, move);
            return;
        }

        if (payloadKind != DropPayloadKind.NativeFiles || !CanAcceptExternalDrop(target))
        { e.DragEffects = DragDropEffects.None; return; }
        e.DragEffects = DragDropEffects.Copy;
        if (e.DataTransfer.TryGetFiles() is not { } items) return;
        var paths = MacStorageItemPaths.GetLocalPathsAndDispose(items);
        var copiedItems = new List<(string Source, string Destination)>();
        var result = await Task.Run(() => InboxImportService.CopyToFolderWithReadPolicy(paths, target, copiedItems, CanCopyManagedSource));
        PushCopyHistoryBatch(copiedItems);
        RefreshTree();
        if (_currentFolderPath is not null) ShowCurrentFolder();
        if (result.Copied > 0)
            await RefreshIndexesForPathsAsync(new[] { target });
        _status.Text = $"Copiados {result.Copied} de {paths.Length} elementos a la carpeta soltada." +
            (result.SkippedLinks > 0 ? $" Se omitieron {result.SkippedLinks} enlaces." : "") +
            (result.Errors.Count > 0 ? " Errores: " + string.Join(" · ", result.Errors) : "");
    }
}
