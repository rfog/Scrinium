using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    public partial class MainWindow
    {
        /// <summary>Whether the old «archive by date» rule is set up (a folder that exists), which goes last for what no rule handled.</summary>
        bool ArchiveAvailable() => !string.IsNullOrWhiteSpace(_config.Rules.ArchiveFolder) && Directory.Exists(_config.Rules.ArchiveFolder);

        /// <summary>
        /// Right click on «Ejecutar reglas»: the rules listed, to run just one on the selection (the left click still runs all the active ones).
        /// </summary>
        void ShowRulesMenu()
        {
            var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = RulesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var all = new System.Windows.Controls.MenuItem { Header = "Todas las reglas activas" };
            all.Click += async (_, __) => await RunRulesAsync();
            menu.Items.Add(all);
            menu.Items.Add(new System.Windows.Controls.Separator());

            foreach (var rule in _config.Rules.Items)
            {
                var captured = rule;
                var item = new System.Windows.Controls.MenuItem { Header = (string.IsNullOrWhiteSpace(rule.Name) ? "(sin nombre)" : rule.Name) + (rule.Enabled ? "" : "  (desactivada)") };
                var problem = RuleEngine.Problem(rule);
                if (problem != null) { item.IsEnabled = false; item.ToolTip = problem; }
                else item.Click += async (_, __) => await RunRulesAsync(captured);
                menu.Items.Add(item);
            }

            if (ArchiveAvailable())
            {
                // Only the selection: with nothing selected it would empty the whole Inbox (or folder), which is never the intention
                var selected = SelectedPaths().Count(File.Exists);
                var archive = new System.Windows.Controls.MenuItem
                {
                    Header = selected > 0 ? "Archivar por fecha (" + selected + " seleccionados)" : "Archivar por fecha (selecciona antes los ficheros)",
                    IsEnabled = selected > 0,
                };
                archive.Click += async (_, __) => await RunRulesAsync(null, true);
                menu.Items.Add(archive);
            }
            if (menu.Items.Count == 2)
                menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "No hay reglas: créalas en Configuración › Reglas", IsEnabled = false });
            menu.IsOpen = true;
        }

        List<AutoRule> EnabledRules(bool autoOnly) => autoOnly && !MachineSettings.Current.RunInboxRules ? new List<AutoRule>() : _config.Rules.Items.Where(r => r.Enabled && (!autoOnly || r.AutoRun) && RuleEngine.Problem(r) == null).ToList();

        /// <summary>The text of a file for the "content contains" condition: from the index when it is current, otherwise extracted now.</summary>
        string RuleContent(string path)
        {
            try { return _index.TryGetIndexedContent(path) ?? ReadDocumentText(path); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Runs the rules on each file (see <see cref="RuleRunner"/>), with this computer's aliases, the content of the index and the app's own folders protected.
        /// With <paramref name="archive"/> the old «archive by date» goes last. Works on any thread; the caller refreshes the screen and the indexes.
        /// </summary>
        RuleOutcome ApplyRules(IEnumerable<string> files, List<AutoRule> rules, bool archive)
        {
            var options = new RuleRunnerOptions
            {
                Roots = MachineSettings.Current.Roots,
                InboxRoot = Config.InboxPath,
                Content = RuleContent,
                BlockedRoots = new[] { Config.Dir }.Concat(string.IsNullOrWhiteSpace(_config.IndexFolder) ? new string[0] : new[] { _config.IndexFolder }).ToList(),
            };
            if (archive) { options.ArchiveFolder = _config.Rules.ArchiveFolder; options.ArchiveSubfolder = _config.Rules.ArchiveSubfolder; }
            return RuleRunner.Apply(files, rules, options);
        }

        /// <summary>Updates the screen, the undo list and the indexes after rules changed files.</summary>
        void FinishRules(RuleOutcome outcome, string label)
        {
            RefreshTreeFolders(outcome.Folders.Concat(new[] { _config.Rules.ArchiveFolder }).ToArray());
            RefreshResultsAvailability();
            if (outcome.Moved.Count > 0)
            {
                PushUndo(new UndoEntry { Copy = false, DestinationLabel = label, Items = outcome.Moved.ToList() });
                _ = IndexAfterTransferAsync(outcome.Moved.ToList(), true);
            }
            if (outcome.Copied.Count > 0)
            {
                PushUndo(new UndoEntry { Copy = true, DestinationLabel = label, Items = outcome.Copied.ToList() });
                _ = IndexAfterTransferAsync(outcome.Copied.ToList(), false);
            }
            if (outcome.Renamed.Count > 0) _ = IndexAfterTransferAsync(outcome.Renamed.ToList(), true); // a rename is not undoable with «Deshacer»
            if (outcome.Derive.Count > 0) { var derived = RunDerivedJobsAsync(outcome.Derive.ToList()); }
        }

        /// <summary>Runs the active rules on the selection; with <paramref name="only"/>, just that rule (even if it is switched off), or just the archive-by-date one.</summary>
        async Task RunRulesAsync(AutoRule only = null, bool archiveOnly = false)
        {
            var single = only != null || archiveOnly;
            var rules = only != null ? new List<AutoRule> { only } : archiveOnly ? new List<AutoRule>() : EnabledRules(false);
            var archive = only == null && ArchiveAvailable();
            var problems = single ? new List<string>() : _config.Rules.Items.Where(r => r.Enabled).Select(RuleEngine.Problem).Where(p => p != null).ToList();
            if (only != null && RuleEngine.Problem(only) != null) { Status.Text = RuleEngine.Problem(only); return; }
            if (rules.Count == 0 && !archive)
            {
                Status.Text = problems.Count > 0 ? problems[0] : "No hay ninguna regla activa: créalas en Configuración › Reglas.";
                OpenSettings("rules");
                return;
            }

            var selected = SelectedPaths();
            if (selected.Count == 0)
            {
                Status.Text = archiveOnly ? "Selecciona primero los ficheros que quieres archivar por fecha." : "Selecciona primero los ficheros a los que aplicar las reglas.";
                App.Info("Reglas: no se ejecutan, no hay ficheros seleccionados");
                return;
            }

            Status.Text = "Aplicando las reglas a " + selected.Count + " elemento(s)…";
            var outcome = await Task.Run(() => ApplyRules(selected, rules, archive));

            var message = outcome.Applied + " cambio(s) hechos" + (outcome.Skipped > 0 ? ", " + outcome.Skipped + " sin regla que aplicar" : "");
            if (outcome.Errors.Count > 0) message += " — " + outcome.Errors.Count + " con error: " + outcome.Errors[0];
            if (problems.Count > 0) message += " — regla ignorada: " + problems[0];
            Status.Text = message;
            App.Info("Reglas: " + message);
            FinishRules(outcome, outcome.FirstRule ?? "reglas");
        }
    }
}