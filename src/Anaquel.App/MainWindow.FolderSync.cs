using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Scrinium.Core;
using Scrinium.Core.Platform;

namespace Anaquel
{
    /// <summary>Carpetas emparejadas: the service that keeps them in step while the app runs (FolderSyncService), and its window.</summary>
    public partial class MainWindow
    {
        FolderSyncService _folderSync;
        FolderPairsWindow _folderPairsWindow;
        int _folderSyncMaxDeletes = FolderSyncOptions.DefaultMaxDeletes;

        void InitFolderSync()
        {
            FolderPairsButton.Click += (_, __) => OpenFolderPairs();
            Closed += (_, __) => _folderSync?.Dispose();
            ConfigureFolderSync();
        }

        void ConfigureFolderSync()
        {
            var machine = MachineSettings.Load();
            _folderSyncMaxDeletes = FolderSyncOptions.ClampMaxDeletes(machine.FolderSyncMaxDeletes);
            _folderSync = _folderSync ?? CreateFolderSyncService();
            _folderSync.Configure(machine.FolderPairs, machine.FolderSyncMinutes);
        }

        FolderSyncService CreateFolderSyncService()
        {
            // Cloud placeholders (OneDrive, Synology Drive, Google Drive) are recognised by their attributes in FolderSync itself
            var service = new FolderSyncService(Config.Dir, () => new FolderSyncOptions { Trash = WindowsTrash.SendAsync, MaxDeletes = _folderSyncMaxDeletes }, PlatformServices.Log);
            service.Completed += result => Dispatcher.BeginInvoke(new Action(() => AfterFolderSync(result, false)));
            return service;
        }

        void AfterFolderSync(FolderSyncResult result, bool manual)
        {
            if (result.Busy) return;
            if (result.Aborted) { Status.Text = "Carpetas emparejadas «" + result.Pair.Title + "»: " + result.AbortReason; return; }
            if (!result.Changed && result.Problems.Count == 0) return;
            if (!manual) Status.Text = "Carpetas emparejadas «" + result.Pair.Title + "»: " + result.Summary + ".";
            if (result.Touched.Count > 0)
            {
                RefreshTreeFolders(result.Touched.Select(p => System.IO.Path.GetDirectoryName(p)).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                _ = IndexAfterTransferAsync(result.Touched.Select(p => new KeyValuePair<string, string>(p, p)).ToList(), false, ours: false); // the change came from outside: the pair only passes it on
            }
        }

        void OpenFolderPairs()
        {
            if (_folderPairsWindow != null) { _folderPairsWindow.Activate(); return; }
            _folderSync = _folderSync ?? CreateFolderSyncService();
            var machine = MachineSettings.Load();
            _folderPairsWindow = new FolderPairsWindow(machine.FolderPairs, machine.FolderSyncMinutes, FolderSyncOptions.ClampMaxDeletes(machine.FolderSyncMaxDeletes), _folderSync, SaveFolderPairs, r => AfterFolderSync(r, true)) { Owner = this };
            _folderPairsWindow.Closed += (_, __) => _folderPairsWindow = null;
            _folderPairsWindow.Show();
        }

        void SaveFolderPairs(List<FolderPair> pairs, int minutes, int maxDeletes)
        {
            var machine = MachineSettings.Load();
            var changed = minutes != machine.FolderSyncMinutes || maxDeletes != machine.FolderSyncMaxDeletes || pairs.Count != machine.FolderPairs.Count
                || pairs.Zip(machine.FolderPairs, (a, b) => JsonSerializer.Serialize(a) != JsonSerializer.Serialize(b)).Any(d => d);
            if (!changed) return;
            machine.FolderPairs = pairs;
            machine.FolderSyncMinutes = minutes;
            machine.FolderSyncMaxDeletes = maxDeletes;
            try { machine.Save(); }
            catch (Exception ex) { Status.Text = "No se pudieron guardar las carpetas emparejadas: " + ex.Message; return; }
            App.Info("Carpetas emparejadas: " + pairs.Count + " pareja(s), revisión cada " + minutes + " min, a mano si se borran más de " + maxDeletes + ": "
                + string.Join("; ", pairs.Select(p => p.Title + (p.Enabled ? "" : " (en pausa)") + " = " + p.Left + (p.OneWay ? " → " : " ↔ ") + p.Right)));
            ConfigureFolderSync();
        }
    }
}
