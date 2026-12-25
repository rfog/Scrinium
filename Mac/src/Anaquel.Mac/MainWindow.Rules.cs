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
    private async Task ConfigureAutoRulesAsync()
    {
        var dialog = new MacAutoRulesDialog(_config.AutoRules, _machineSettings.Roots, _machineSettings.RunInboxRules);
        var result = await dialog.ShowDialog<List<AutoRule>?>(this);
        if (result is null) return;
        _config.AutoRules = result;
        SaveConfig();
        _machineSettings.RunInboxRules = dialog.RunInboxRules;
        try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "No se pudo guardar el ajuste de este Mac: " + ex.Message; return; }
        ConfigureInboxRuleWatcher(); // a rule marked «al llegar» must start (or stop) watching now, not at the next launch
        _status.Text = $"Guardadas {result.Count} regla(s) generales.";
    }

    /// <param name="only">Just this rule (also when it is switched off), from the right-click menu of «Aplicar reglas…» (Anaquel 1.14.0); null = all active ones.</param>
    private async Task RunAutoRulesAsync(AutoRule? only = null)
    {
        var selected = GetSelectedCopyPaths().Where(File.Exists).ToArray();
        if (selected.Length == 0) { _status.Text = "Selecciona archivos de una base o el Inbox para aplicar las reglas generales."; return; }
        if (only is null && !_config.AutoRules.Any(rule => rule.Enabled)) { _status.Text = "Configura primero las reglas automáticas."; await ConfigureAutoRulesAsync(); return; }
        var rules = only is null ? _config.AutoRules : new List<AutoRule> { CloneEnabled(only) };
        var output = await Task.Run(() => ApplyRules(selected, rules));
        PushMoveHistoryBatch(output.Moves);
        PushCopyHistoryBatch(output.Copies);
        if (output.TouchedPaths.Count > 0) await RefreshIndexesForPathsAsync(output.TouchedPaths);
        RefreshTree();
        ShowCurrentFolder();
        _status.Text = (only is null ? "Reglas generales" : $"Regla «{only.Name}»") + $": {output.Applied} operación(es), {output.Skipped} sin coincidencia" +
            (output.Errors.Count > 0 ? $"; {output.Errors.Count} error(es): {output.Errors[0]}" : ". Deshacer restaura movimientos/renombres y retira las copias guardadas en bases o Inbox.") +
            (output.Jobs.Count > 0 ? $" {output.Jobs.Count} documento(s) por crear en segundo plano." : "");
        if (output.Jobs.Count > 0) _ = RunDerivedJobsAsync(output.Jobs);
    }

    /// <summary>What a batch of rules did, in the shapes the history and the indexer of this window take.</summary>
    private sealed record RuleBatch(int Applied, int Skipped, List<string> Errors, List<DeriveJob> Jobs, List<string> TouchedPaths,
        List<(string Source, string Destination)> Moves, List<(string Source, string Destination)> Copies);

    /// <summary>The rules on these files (see <see cref="RuleRunner"/>), with this Mac's protections: only the bases and the Inbox, no symbolic links, never into the app's own folders, no copying of online-only files.</summary>
    private RuleBatch ApplyRules(IEnumerable<string> paths, IReadOnlyList<AutoRule> rules)
    {
        var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).Distinct(PathComparer()).ToArray();
        var options = new RuleRunnerOptions
        {
            Roots = _machineSettings.Roots, Content = ReadInboxRuleContent, ManagedRoots = roots, BlockedRoots = new[] { _dataDirectory, _indexDirectory }, InboxRoot = _inboxDirectory,
            RefuseLinks = true, CanReadSource = CanCopyManagedSource,
            MoveFile = (source, target) => ManagedFileTransferService.MoveToPathWithReadPolicy(source, target, CanCopyManagedSource),
        };
        var ran = RuleRunner.Apply(paths, rules, options);
        return new RuleBatch(ran.Applied, ran.Skipped, ran.Errors, ran.Derive, ran.Touched.ToList(),
            ran.Moved.Concat(ran.Renamed).Select(pair => (Source: pair.Key, Destination: pair.Value)).ToList(),
            ran.Copied.Select(pair => (Source: pair.Key, Destination: pair.Value)).ToList());
    }

    private async Task ConfigureArchiveByDateAsync()
    {
        var result = await new ArchiveByDateSettingsDialog(_config.ArchiveFolder, _config.ArchiveSubfolder,
            _config.Bases.Select(definition => definition.BaseRoot)).ShowDialog<ArchiveByDateSettings?>(this);
        if (result is null) return;
        var issue = MacArchiveByDateService.Validate(result.Folder, result.Subfolder,
            _config.Bases.Select(definition => definition.BaseRoot));
        if (issue is not null) { _status.Text = issue; return; }
        _config.ArchiveFolder = result.Folder;
        _config.ArchiveSubfolder = result.Subfolder;
        SaveConfig();
        _status.Text = string.IsNullOrWhiteSpace(result.Folder)
            ? "Archivo por fecha desactivado."
            : $"Archivo por fecha configurado en {result.Folder}/{result.Subfolder}/año/mes.";
    }

    private async Task ArchiveSelectedByDateAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.ArchiveFolder))
        {
            _status.Text = "Configura primero la carpeta de archivo por fecha.";
            await ConfigureArchiveByDateAsync();
            return;
        }
        var selected = GetSelectedCopyPaths().Where(File.Exists).ToArray();
        if (selected.Length == 0) { _status.Text = "Selecciona uno o más archivos de una base para archivarlos por fecha."; return; }
        var validation = MacArchiveByDateService.Validate(_config.ArchiveFolder, _config.ArchiveSubfolder,
            _config.Bases.Select(definition => definition.BaseRoot));
        if (validation is not null) { _status.Text = "Archivo por fecha desactivado: " + validation; return; }

        var roots = _config.Bases.Select(definition => definition.BaseRoot).ToArray();
        var outcome = await Task.Run(() => MacArchiveByDateService.ApplyWithReadPolicy(selected, _config.ArchiveFolder,
            _config.ArchiveSubfolder, roots, CanCopyManagedSource, inboxRoot: _inboxDirectory));
        PushMoveHistoryBatch(outcome.Moves);
        if (outcome.Moves.Count > 0)
        {
            await RefreshIndexesForPathsAsync(outcome.Moves.SelectMany(move => new[] { move.Source, move.Destination }));
            RefreshTree();
            ShowCurrentFolder();
        }
        if (outcome.Moves.Count == 0 && outcome.Errors.Count == 0)
        {
            _status.Text = $"Archivo por fecha: no se ha movido nada ({outcome.Skipped} omitido(s): fuera de las bases y del Inbox, enlaces o ya en su carpeta de año y mes).";
            return;
        }
        _status.Text = $"Archivo por fecha: {outcome.Moves.Count} movido(s), {outcome.Skipped} omitido(s)" +
            (outcome.Errors.Count > 0 ? $"; {outcome.Errors.Count} error(es): {outcome.Errors[0]}" : ". Deshacer movimiento restaura los archivos.");
    }

    private string? ReadInboxRuleContent(string path)
    {
        try
        {
            var definition = GetSearchIndexDefinitions().Where(item => IsWithinRoot(path, item.BaseRoot))
                .OrderByDescending(item => Path.GetFullPath(item.BaseRoot).Length).FirstOrDefault();
            if (definition is not null)
            {
                var read = ReadIndexedDocumentAsync(definition, path, CancellationToken.None).GetAwaiter().GetResult();
                if (!string.IsNullOrWhiteSpace(read.Content)) return read.Content;
                if (!read.MayReadSource) return null;
            }
            if (_extractors.TryGet(Path.GetExtension(path), out var extractor))
                return ReadManagedSourceWithPolicy(path, () => extractor.ExtractFile(path));
        }
        catch (Exception ex) { Debug.WriteLine($"No se pudo extraer el texto para la regla de Inbox: {ex.Message}"); }
        return null;
    }

    private void ConfigureInboxFolderWatcher()
    {
        var error = MacInboxFolderWatcher.Validate(_config.WatchFolder, _inboxDirectory, _dataDirectory, _indexDirectory,
            _config.Bases.Select(definition => definition.BaseRoot));
        if (error is not null)
        {
            _inboxFolderWatcher?.Dispose();
            _inboxFolderWatcher = null;
            _status.Text = "Carpeta vigilada desactivada: " + error;
            return;
        }
        if (_inboxFolderWatcher is not null && PathsEqual(_inboxFolderWatcher.WatchFolder ?? "", _config.WatchFolder ?? "")) return;
        _inboxFolderWatcher?.Dispose();
        _inboxFolderWatcher = new MacInboxFolderWatcher(_inboxDirectory, _dataDirectory, _indexDirectory,
            _config.Bases.Select(definition => definition.BaseRoot), forceCopyFallback: false,
            canReadSource: CanCopyManagedSource);
        _inboxFolderWatcher.EntryMoved += QueueIndexRefreshForPath;
        _inboxFolderWatcher.Message += message => Dispatcher.UIThread.Post(() =>
        {
            if (!string.IsNullOrWhiteSpace(message)) _status.Text = message;
            if (_currentFolderPath is not null && PathsEqual(_currentFolderPath, _inboxDirectory)) ShowCurrentFolder();
        });
        _inboxFolderWatcher.Start(_config.WatchFolder);
        if (_inboxFolderWatcher.WatchFolder is not null) _status.Text = "Vigilando archivos terminados de: " + _inboxFolderWatcher.WatchFolder;
    }

    private AutoRule[] EnabledArrivalRules() => !_machineSettings.RunInboxRules ? Array.Empty<AutoRule>() : _config.AutoRules.Where(rule => rule.Enabled && rule.AutoRun && RuleEngine.Problem(rule) is null).ToArray();

    /// <summary>Watches the Inbox for new files while some rule is marked «al llegar» (see <see cref="InboxArrivals"/>); what is there already is never touched.</summary>
    private void ConfigureInboxRuleWatcher()
    {
        _arrivals ??= new InboxArrivals(batch => Dispatcher.UIThread.InvokeAsync(() => ProcessArrivalsAsync(batch)));
        var rules = EnabledArrivalRules();
        _arrivals.Start(_inboxDirectory, watch: rules.Length > 0);
        if (rules.Length > 0) MacAppLog.Info("Reglas automáticas activas: " + string.Join(", ", rules.Select(rule => rule.Name)));
    }

    /// <summary>Applies the «al llegar» rules to files that arrived in the Inbox and have stopped changing.</summary>
    private async Task ProcessArrivalsAsync(IReadOnlyList<string> ready)
    {
        try
        {
            var rules = EnabledArrivalRules();
            if (rules.Length == 0) return;
            var outcome = await Task.Run(() => ApplyRules(ready, rules));
            PushMoveHistoryBatch(outcome.Moves);
            PushCopyHistoryBatch(outcome.Copies);
            _arrivals?.MarkHandled(outcome.TouchedPaths); // results are never processed again
            if (outcome.TouchedPaths.Count > 0) await RefreshIndexesForPathsAsync(outcome.TouchedPaths.Distinct(PathComparer()).ToArray(), reportStatus: false);
            if (outcome.Jobs.Count > 0) _ = RunDerivedJobsAsync(outcome.Jobs);
            if (outcome.Applied == 0 && outcome.Errors.Count == 0) return;
            _status.Text = $"Reglas automáticas: {outcome.Applied} operación(es)" + (outcome.Errors.Count > 0 ? $"; error: {outcome.Errors[0]}" : "");
            if (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory)) ShowCurrentFolder();
        }
        catch (Exception ex) { MacAppLog.Warn("Error al procesar las reglas automáticas del Inbox: " + ex.Message); }
    }

    private static AutoRule CloneEnabled(AutoRule rule)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<AutoRule>(System.Text.Json.JsonSerializer.Serialize(rule)) ?? rule;
        copy.Enabled = true;
        return copy;
    }

    /// <summary>The right-click menu of «Aplicar reglas…»: all active rules, one rule by name (switched-off ones too, marked so) or archive by date.</summary>
    private void FillRulesMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        var all = new MenuItem { Header = "Todas las reglas activas" };
        all.Click += async (_, _) => await RunAutoRulesAsync();
        menu.Items.Add(all);
        if (_config.AutoRules.Count > 0) menu.Items.Add(new Separator());
        foreach (var rule in _config.AutoRules)
        {
            var item = new MenuItem { Header = (string.IsNullOrWhiteSpace(rule.Name) ? "(sin nombre)" : rule.Name) + (rule.Enabled ? "" : " (desactivada)") };
            item.Click += async (_, _) => await RunAutoRulesAsync(rule);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var archive = new MenuItem { Header = "Archivar por fecha" };
        archive.Click += async (_, _) => await ArchiveSelectedByDateAsync();
        menu.Items.Add(archive);
    }
}
