using Avalonia.Threading;
using Scrinium.Core;
using Scrinium.Core.Platform;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private FolderSyncService? _folderSync;
    private MacCloudPlaceholderDetector? _folderSyncPlaceholders;

    /// <summary>Starts watching the pairs of machine.json (at start and after they change).</summary>
    private void ConfigureFolderSync(bool startSoon = true)
    {
        _folderSync ??= CreateFolderSyncService();
        _folderSync.Configure(_machineSettings.FolderPairs, _machineSettings.FolderSyncMinutes, startSoon);
    }

    private FolderSyncService CreateFolderSyncService()
    {
        var service = new FolderSyncService(_dataDirectory, () => new FolderSyncOptions
        {
            Trash = InboxTrashService.TrashAnyAsync,
            MaxDeletes = FolderSyncOptions.ClampMaxDeletes(_machineSettings.FolderSyncMaxDeletes),
            // Reading a placeholder of iCloud, Synology Drive or Google Drive downloads it: those are left for when they are local
            OnlineOnly = files =>
            {
                _folderSyncPlaceholders ??= new MacCloudPlaceholderDetector(_dataDirectory);
                return _folderSyncPlaceholders.Find(files, CancellationToken.None);
            },
        }, PlatformServices.Log);
        service.Completed += result => Dispatcher.UIThread.Post(() => _ = AfterFolderSyncAsync(result, manual: false));
        return service;
    }

    private async Task AfterFolderSyncAsync(FolderSyncResult result, bool manual)
    {
        if (result.Busy) return;
        if (result.Aborted)
        {
            _status.Text = "Carpetas emparejadas «" + result.Pair.Title + "»: " + result.AbortReason;
            return;
        }
        if (!result.Changed && result.Problems.Count == 0) return;
        if (!manual) _status.Text = "Carpetas emparejadas «" + result.Pair.Title + "»: " + result.Summary + ".";
        if (result.Touched.Count > 0) await RefreshIndexesForPathsAsync(result.Touched, reportStatus: false, ours: false);
    }

    private async Task OpenFolderPairsWindowAsync()
    {
        _folderSync ??= CreateFolderSyncService();
        await new FolderPairsWindow(_dataDirectory, _machineSettings.FolderPairs, _machineSettings.FolderSyncMinutes,
            FolderSyncOptions.ClampMaxDeletes(_machineSettings.FolderSyncMaxDeletes), _folderSync, SaveFolderPairs,
            result => _ = AfterFolderSyncAsync(result, manual: true)).ShowDialog(this);
    }

    private void SaveFolderPairs(List<FolderPair> pairs, int minutes, int maxDeletes)
    {
        var changed = minutes != _machineSettings.FolderSyncMinutes || maxDeletes != _machineSettings.FolderSyncMaxDeletes
            || pairs.Count != _machineSettings.FolderPairs.Count
            || pairs.Zip(_machineSettings.FolderPairs).Any(p => System.Text.Json.JsonSerializer.Serialize(p.First) != System.Text.Json.JsonSerializer.Serialize(p.Second));
        if (!changed) return;
        _machineSettings.FolderPairs = pairs;
        _machineSettings.FolderSyncMinutes = minutes;
        _machineSettings.FolderSyncMaxDeletes = maxDeletes;
        try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
        catch (Exception ex) { _status.Text = "No se pudieron guardar las carpetas emparejadas: " + ex.Message; return; }
        MacAppLog.Info("Carpetas emparejadas: " + pairs.Count + " pareja(s), revisión cada " + minutes + " min, a mano si se borran más de " + maxDeletes + ": "
            + string.Join("; ", pairs.Select(p => p.Title + (p.Enabled ? "" : " (en pausa)") + " = " + p.Left + (p.OneWay ? " → " : " ↔ ") + p.Right)));
        ConfigureFolderSync();
    }
}
