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
    private async Task UndoLastMoveAsync()
    {
        if (_undoInProgress || _moveHistory.Count == 0) return;
        _undoInProgress = true;
        _undoTransferButton.IsEnabled = false;
        _status.Text = "Deshaciendo última operación…";
        try { await UndoLastMoveCoreAsync(); }
        finally
        {
            _undoInProgress = false;
            _undoTransferButton.IsEnabled = _moveHistory.Count > 0;
        }
    }

    private async Task UndoLastMoveCoreAsync()
    {
        if (_moveHistory.Count == 0) return;
        var searchHits = (_items.ItemsSource as IEnumerable<SearchHit>)?.ToArray();
        var searchSelection = _items.SelectedIndex;
        var historyEntry = _moveHistory.Peek();
        var remaining = new List<TransferHistoryItem>();
        var touched = new List<string>();
        var restored = 0;
        var problems = new List<string>();
        var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray();
        foreach (var item in historyEntry.Items.Reverse())
        {
            try
            {
                if (historyEntry.IsCopy)
                {
                    if (!IsManagedDataPath(item.Destination) || (!File.Exists(item.Destination) && !Directory.Exists(item.Destination)))
                        throw new FileNotFoundException("La copia ya no está en su destino.", item.Destination);
                    await InboxTrashService.TrashManagedPathsAsync(new[] { item.Destination }, roots);
                }
                else
                {
                    if (!_config.Bases.Any(definition => IsWithinRoot(item.Source, definition.BaseRoot)) && !IsWithinRoot(item.Source, _inboxDirectory))
                        throw new IOException("La carpeta de origen ya no pertenece a una base configurada ni al Inbox.");
                    if (File.Exists(item.Source) || Directory.Exists(item.Source))
                        throw new IOException("Ya existe un elemento en la ruta original; no se sobrescribirá.");
                    if (!Directory.Exists(item.Destination) && !File.Exists(item.Destination))
                        throw new FileNotFoundException("El elemento movido ya no está en su destino.", item.Destination);
                    var sourceParent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.Source));
                    if (string.IsNullOrWhiteSpace(sourceParent) || !Directory.Exists(sourceParent))
                        throw new DirectoryNotFoundException("La carpeta de origen ya no está disponible.");
                    var restoredPath = await Task.Run(() => ManagedFileTransferService.MoveToPathWithReadPolicy(
                        item.Destination, item.Source, CanCopyManagedSource));
                    if (!PathsEqual(restoredPath, item.Source))
                        throw new IOException("El elemento se restauró con un nombre distinto y requiere revisión.");
                    touched.Add(item.Source);
                    NoteChanges(new[] { (item.Destination, item.Source) }, moved: true);
                }
                touched.Add(item.Destination);
                restored++;
            }
            catch (Exception ex)
            {
                remaining.Add(item);
                problems.Add(Path.GetFileName(item.Destination) + ": " + ex.Message);
            }
        }

        _moveHistory.Pop();
        if (remaining.Count > 0)
            _moveHistory.Push(historyEntry with { Items = remaining.AsEnumerable().Reverse().ToArray() });
        PersistMoveHistory();
        _undoTransferButton.IsEnabled = _moveHistory.Count > 0;
        await RefreshIndexesForPathsAsync(touched);
        RefreshTree();
        if (searchHits is not null)
        {
            _items.ItemsSource = searchHits;
            _location.Text = "Resultados de búsqueda";
            if (searchSelection >= 0 && searchSelection < searchHits.Length) _items.SelectedIndex = searchSelection;
        }
        var operation = historyEntry.IsCopy ? "copia" : "movimiento";
        _status.Text = restored == 0
            ? $"No se pudo deshacer la {operation}." + (problems.Count > 0 ? " " + problems[0] : "")
            : $"Deshecha la {operation}: {restored} de {historyEntry.Items.Count} elementos." +
              (problems.Count > 0 ? $" {problems.Count} con problema(s): {problems[0]}" : "");
    }

    private static List<TransferHistoryEntry> BuildRestorableTransferHistory(
        IReadOnlyList<PendingMove> pendingMoves, IReadOnlyList<bool> restorable)
    {
        if (pendingMoves.Count != restorable.Count) throw new ArgumentException("El estado de restauración no coincide con el historial.");
        var result = new List<TransferHistoryEntry>();
        for (var i = 0; i < pendingMoves.Count;)
        {
            var record = pendingMoves[i];
            var end = i + 1;
            if (!string.IsNullOrWhiteSpace(record.BatchId))
                while (end < pendingMoves.Count && string.Equals(pendingMoves[end].BatchId, record.BatchId, StringComparison.Ordinal) &&
                       pendingMoves[end].IsCopy == record.IsCopy) end++;
            var items = new List<TransferHistoryItem>();
            for (var itemIndex = i; itemIndex < end; itemIndex++)
                if (restorable[itemIndex])
                    items.Add(new TransferHistoryItem(pendingMoves[itemIndex].Source, pendingMoves[itemIndex].Destination));
            if (items.Count > 0)
                result.Add(new TransferHistoryEntry(
                    string.IsNullOrWhiteSpace(record.BatchId) ? Guid.NewGuid().ToString("N") : record.BatchId,
                    record.IsCopy, items));
            i = end;
        }
        return result;
    }

    private static bool IsChainedPendingMove(PendingMove current, PendingMove newer, bool newerIsRestorable) =>
        !current.IsCopy && !newer.IsCopy && newerIsRestorable && PathsEqual(current.Destination, newer.Source);

    private bool CanRestoreMove(string source, string destination) =>
        (File.Exists(destination) || Directory.Exists(destination)) &&
        !File.Exists(source) && !Directory.Exists(source) &&
        (_config.Bases.Any(definition => IsWithinRoot(source, definition.BaseRoot)) || IsWithinRoot(source, _inboxDirectory));

    private bool CanRestoreCopy(string destination)
    {
        if (!IsManagedDataPath(destination)) return false;
        try
        {
            var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray();
            return InboxTrashService.PrepareManagedTrashPaths(new[] { destination }, roots).Count == 1;
        }
        catch { return false; }
    }

    private void PushMoveHistoryBatch(IEnumerable<(string Source, string Destination)> moves)
    {
        moves = moves.ToList();
        NoteChanges(moves, moved: true);
        var items = moves.Where(move => IsManagedDataPath(move.Source) && IsManagedDataPath(move.Destination))
            .Select(move => new TransferHistoryItem(move.Source, move.Destination)).ToArray();
        if (items.Length == 0) return;
        PushTransferHistoryEntry(new TransferHistoryEntry(Guid.NewGuid().ToString("N"), IsCopy: false, items));
        _undoTransferButton.IsEnabled = true;
        PersistMoveHistory();
    }

    private void PushCopyHistoryBatch(IEnumerable<(string Source, string Destination)> copies)
    {
        copies = copies.ToList();
        NoteChanges(copies, moved: false);
        var items = new List<TransferHistoryItem>();
        foreach (var copy in copies)
        {
            if (!IsManagedDataPath(copy.Destination)) continue;
            var source = CopyHistorySourcePath(copy.Source, IsManagedDataPath);
            if (source.Length > 0 && PathsEqual(source, copy.Destination)) continue;
            items.Add(new TransferHistoryItem(source, copy.Destination));
        }
        if (items.Count == 0) return;
        PushTransferHistoryEntry(new TransferHistoryEntry(Guid.NewGuid().ToString("N"), IsCopy: true, items));
        _undoTransferButton.IsEnabled = true;
        PersistMoveHistory();
    }

    private void PushTransferHistoryEntry(TransferHistoryEntry entry)
    {
        _moveHistory.Push(entry);
        if (_moveHistory.Count <= MaxUndoOperations) return;
        var retained = KeepRecentHistory(_moveHistory, MaxUndoOperations).Reverse().ToArray();
        _moveHistory.Clear();
        foreach (var item in retained) _moveHistory.Push(item);
    }

    internal static IReadOnlyList<T> KeepRecentHistory<T>(IEnumerable<T> newestFirst, int maximum) =>
        newestFirst.Take(Math.Max(0, maximum)).ToArray();

    internal static string CopyHistorySourcePath(string source, Func<string, bool> isManaged) =>
        !string.IsNullOrWhiteSpace(source) && isManaged(source) ? Path.GetFullPath(source) : string.Empty;

    private void PersistMoveHistory()
    {
        _config.PendingMoves = _moveHistory
            .SelectMany(move => move.Items.Select(item => new PendingMove
            {
                Source = item.Source,
                Destination = item.Destination,
                IsCopy = move.IsCopy,
                BatchId = move.BatchId,
            }))
            .ToList();
        SaveConfig(synchronizeSharedProfile: false);
    }
}
