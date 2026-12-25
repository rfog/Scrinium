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
    private void QueueIndexRefreshForPath(string path)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            _pendingGeneratedIndexPaths.Add(path);
            if (_generatedIndexRefreshTimer is null)
            {
                _generatedIndexRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                _generatedIndexRefreshTimer.Tick += async (_, _) =>
                {
                    _generatedIndexRefreshTimer.Stop();
                    var paths = _pendingGeneratedIndexPaths.ToArray();
                    _pendingGeneratedIndexPaths.Clear();
                    try { await RefreshIndexesForPathsAsync(paths, reportStatus: false); }
                    catch (Exception ex) { Debug.WriteLine("No se pudo actualizar el índice de archivos generados: " + ex.Message); }
                };
            }
            _generatedIndexRefreshTimer.Stop();
            _generatedIndexRefreshTimer.Start();
        });
    }

    private async Task UpdateIndexAsync(bool rebuild = false)
    {
        if (_updateIndexCts is { } active)
        {
            active.Cancel();
            _status.Text = rebuild ? "Cancelando reconstrucción…" : "Cancelando actualización del índice…";
            return;
        }
        if (_currentDefinition is not { } definition || !Directory.Exists(definition.BaseRoot)) return;
        if (!await _indexUpdateLock.WaitAsync(0)) { _status.Text = "Ya hay otra actualización de índices en curso."; return; }
        var cancellation = new CancellationTokenSource();
        _updateIndexCts = cancellation;
        _updateIndexButton.Content = "Cancelar actualización";
        _rebuildIndexButton.IsEnabled = false;
        try
        {
            SetBusy(true, rebuild ? "Reconstruyendo el índice local…" : "Leyendo la carpeta e indexando en ~/.Scrinium…");
            var progress = new Progress<IndexProgress>(p => _status.Text = p.Total > 0
                ? $"{p.Phase}: {p.Processed}/{p.Total} — {p.CurrentFile}"
                : p.Phase);
            var result = await Catalog.UpdateAsync(definition, rebuild, progress, cancellation.Token);
            var cloudStatus = result.OnlineKept + result.OnlineDownloaded > 0
                ? $" Nube: {result.OnlineKept} archivo(s) omitido(s) sin lectura, {result.OnlineDownloaded} autorizado(s) para leer."
                : "";
            _status.Text = (rebuild ? "Índice reconstruido: " : "Índice actualizado: ") +
                $"{result.Added} nuevos, {result.Updated} modificados, {result.Unchanged} sin cambios y {result.Ocr} reconocidos por OCR.{cloudStatus} El contenido de origen no se modificó.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _status.Text = rebuild
                ? "Reconstrucción cancelada; se conserva el índice anterior."
                : "Actualización cancelada; los cambios incrementales ya guardados se conservan.";
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo actualizar el índice: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_updateIndexCts, cancellation))
            {
                _updateIndexCts = null;
                _updateIndexButton.Content = "Actualizar índice";
                _rebuildIndexButton.IsEnabled = _currentDefinition is not null;
            }
            cancellation.Dispose();
            SetBusy(false);
            _indexUpdateLock.Release();
        }
    }

    private async Task RebuildSelectedIndexAsync()
    {
        if (_currentDefinition is not { } definition || !Directory.Exists(definition.BaseRoot))
        {
            _status.Text = "Selecciona una base para reconstruir su índice.";
            return;
        }
        if (await new IndexRebuildConfirmationDialog(definition.Name).ShowDialog<bool>(this) != true) return;
        await UpdateIndexAsync(rebuild: true);
    }

    private async Task OpenIndexesManagerAsync()
    {
        var definitions = GetSearchIndexDefinitions();
        var window = new IndexesManagerWindow(definitions, GetIndexDirectory,
            (definition, rebuild, progress, token) => Catalog.UpdateAsync(definition, rebuild, progress, token), _indexUpdateLock,
            (definition, redo, progress, token) => Catalog.UpdateThumbnailsAsync(definition, true, redo, progress, token)!);
        await window.ShowDialog<bool>(this);
    }

    private async Task UpdateAllIndexesAsync()
    {
        if (_updateAllIndexesCts is { } active) { active.Cancel(); _status.Text = "Pausando actualización de índices…"; return; }
        var definitions = GetSearchIndexDefinitions().Where(definition => Directory.Exists(definition.BaseRoot) &&
            IndexMetadata.TryLoad(GetIndexDirectory(definition)) is not null).ToArray();
        if (definitions.Length == 0) { _status.Text = "No hay índices que actualizar. Crea el primero desde «Actualizar índice»."; return; }
        if (!await _indexUpdateLock.WaitAsync(0)) { _status.Text = "Ya hay otra actualización de índices en curso."; return; }
        var cts = new CancellationTokenSource();
        _updateAllIndexesCts = cts;
        _updateAllIndexesButton.Content = "Pausar índices";
        var done = 0; var failed = 0; var changed = 0;
        try
        {
            SetBusy(true, $"Actualizando {definitions.Length} índices… (pulsa «Actualizar todos» para pausar)");
            for (var i = 0; i < definitions.Length; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var definition = definitions[i];
                var label = $"Índice «{definition.Name}» ({i + 1}/{definitions.Length})";
                var progress = new Progress<IndexProgress>(p => _status.Text = p.Total > 0
                    ? $"{label}: {p.Phase} {p.Processed}/{p.Total} — {p.CurrentFile}"
                    : $"{label}: {p.Phase}");
                try
                {
                    var result = await Catalog.UpdateAsync(definition, false, progress, cts.Token);
                    changed += result.Added + result.Updated + result.Removed;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failed++; _status.Text = $"Falló «{definition.Name}»: {ex.Message}"; }
                done++;
            }
            _status.Text = $"{done} índice(s) actualizados, {changed} cambios" + (failed > 0 ? $", {failed} con errores" : ".");
        }
        catch (OperationCanceledException)
        {
            _status.Text = $"Actualización pausada ({done} de {definitions.Length} terminados). El trabajo completado se conservó.";
        }
        finally
        {
            cts.Dispose();
            _updateAllIndexesCts = null;
            _updateAllIndexesButton.Content = "Actualizar todos";
            SetBusy(false);
            _indexUpdateLock.Release();
        }
    }

    private async Task ConfigureSelectedIndexAsync()
    {
        if (_currentDefinition is not { } definition) return;
        // Searches hand over a copy of the Inbox's definition: what is written on it would be lost
        if (string.Equals(definition.PortableId, "{Inbox}", StringComparison.OrdinalIgnoreCase)) { await ConfigureInboxIndexAsync(); return; }
        var settings = await new IndexSettingsDialog(definition, IsLocalBase(definition.BaseRoot)).ShowDialog<IndexSettings?>(this);
        if (settings is null) return;
        definition.Name = settings.Name;
        if (settings.LocalOnly != IsLocalBase(definition.BaseRoot)) SetBaseLocal(definition, settings.LocalOnly);
        definition.Recursive = settings.Recursive;
        definition.NamesFirst = settings.NamesFirst;
        definition.VerifyContentHashes = settings.VerifyContentHashes;
        definition.SkipCloudPlaceholders = true;
        definition.DownloadOnlineFiles = settings.DownloadOnlineFiles;
        definition.TreatAsCloudManaged = settings.TreatAsCloudManaged;
        definition.IncludedFolders = settings.IncludedFolders;
        definition.Extensions = settings.Extensions;
        SaveConfig();
        _location.Text = _currentFolderPath ?? definition.BaseRoot;
        if (FindBaseTreeNode(definition) is { } rootNode) rootNode.Header = definition.Name;
        _status.Text = $"Opciones del índice «{definition.Name}» guardadas" + (IsLocalBase(definition.BaseRoot) ? " (base solo de este Mac)" : "") +
            ". Se aplicarán al actualizar; la carpeta solo se lee.";
    }

    private async Task ConfigureInboxIndexAsync()
    {
        var settings = await new IndexSettingsDialog(CreateInboxIndexDefinition()).ShowDialog<IndexSettings?>(this);
        if (settings is null) return;
        var previous = _config.InboxIndex;
        _config.InboxIndex = new IndexDefinition
        {
            Name = "Inbox",
            PortableId = "{Inbox}",
            Recursive = settings.Recursive,
            NamesFirst = settings.NamesFirst,
            VerifyContentHashes = settings.VerifyContentHashes,
            SkipCloudPlaceholders = true,
            DownloadOnlineFiles = settings.DownloadOnlineFiles,
            TreatAsCloudManaged = settings.TreatAsCloudManaged,
            IncludedFolders = settings.IncludedFolders,
            Extensions = settings.Extensions,
        };
        try
        {
            if (_configLoadError is not null) throw new InvalidDataException(_configLoadError);
            SaveConfig(synchronizeSharedProfile: false); // nothing of this is shared
        }
        catch (Exception ex)
        {
            _config.InboxIndex = previous;
            _status.Text = "No se pudieron guardar las opciones del índice del Inbox: " + ex.Message;
            return;
        }
        MacAppLog.Info("Opciones del índice del Inbox guardadas (leer archivos de nube: " + (settings.DownloadOnlineFiles ? "sí" : "no") + ").");
        _status.Text = "Opciones del índice del Inbox guardadas en este Mac. Se aplicarán al actualizar su índice.";
    }

    private TreeViewItem? FindBaseTreeNode(IndexDefinition definition) => TopTreeNodes()
        .FirstOrDefault(node => node.Tag is FolderTag tag && ReferenceEquals(tag.Definition, definition));

    private async Task RefreshIndexesAsync(IEnumerable<IndexDefinition> definitions, bool reportStatus = true)
    {
        foreach (var definition in definitions.Distinct())
        {
            if (!Directory.Exists(definition.BaseRoot)) continue;
            await _indexUpdateLock.WaitAsync();
            try
            {
                var result = await Catalog.UpdateAsync(definition, false, null, CancellationToken.None);
                if (reportStatus)
                    _status.Text = $"Índice «{definition.Name}» actualizado tras la transferencia: {result.Removed} eliminados, {result.Added} nuevos, {result.Updated} modificados.";
            }
            catch (Exception ex)
            {
                if (reportStatus) _status.Text = $"La transferencia se completó, pero no se pudo actualizar «{definition.Name}»: {ex.Message}";
                else Debug.WriteLine($"No se pudo actualizar «{definition.Name}» tras generar contenido: {ex.Message}");
            }
            finally { _indexUpdateLock.Release(); }
        }
    }

    /// <summary>After files appeared, moved or went: refreshes only the folders involved, and only in indexes that already exist (see <see cref="IndexCatalog.UpdateAfterTransferAsync"/>).</summary>
    /// <param name="ours">False when Scrinium did not change the files themselves: «Verificar cambios» must still report them if someone else did.</param>
    private async Task RefreshIndexesForPathsAsync(IEnumerable<string> paths, bool reportStatus = true, bool ours = true)
    {
        var items = paths.Distinct(PathComparer()).Select(path => new KeyValuePair<string, string>(path, path)).ToList();
        if (items.Count == 0) return;
        var updated = await Catalog.UpdateAfterTransferAsync(items, moved: false, ours);
        if (reportStatus && updated.Count > 0) _status.Text = "Índice(s) actualizado(s) tras la transferencia: " + string.Join(", ", updated) + ".";
    }
}
