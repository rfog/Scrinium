using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>A base in the list: its short name and its full path.</summary>
    internal sealed class BaseItem
    {
        public BaseItem(string path, string name)
        {
            Path = path;
            Name = name;
        }

        public string Path { get; }
        public string Name { get; }
    }

    /// <summary>Verify one base or all of them against their saved state, list the changes and accept them (all or the selected ones).</summary>
    internal sealed partial class VerifyWindow : Window
    {
        readonly Config _config;
        readonly ObservableCollection<FileChange> _changes = new ObservableCollection<FileChange>();
        CancellationTokenSource _cts;

        public bool IsBusy => _cts != null;

        public VerifyWindow(Config config)
        {
            InitializeComponent();
            _config = config;
            ChangesList.ItemsSource = _changes;

            FillBases(null);

            VerifyButton.Click += async (_, __) => await RunAsync(BasesList.SelectedItems.Cast<BaseItem>().Select(b => b.Path).Where(Directory.Exists).ToList(), true);
            VerifyAllButton.Click += async (_, __) => await RunAsync(Places().Select(b => b.Path).Where(Directory.Exists).ToList(), false);
            CancelButton.Click += (_, __) => { _cts?.Cancel(); CancelButton.IsEnabled = false; };
            AcceptSelectedButton.Click += async (_, __) => await AcceptAsync(ChangesList.SelectedItems.Cast<FileChange>().ToList());
            AcceptAllButton.Click += async (_, __) => await AcceptAsync(_changes.ToList());
            Closing += (_, e) =>
            {
                if (!IsBusy) return;
                if (MessageBox.Show(this, "Hay una verificación en curso. ¿Cancelarla y cerrar?", "Verificar ficheros", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                _cts?.Cancel();
            };
            Activated += (_, __) => { if (!IsBusy) RefreshBases(); };
            Update();
        }

        /// <summary>What can be verified: the Inbox and the bases.</summary>
        List<BaseItem> Places() => new[] { new BaseItem(Config.InboxPath, "Inbox") }.Concat(_config.Bases.Where(b => !FileOps.SamePath(b, Config.InboxPath)).Select(b => new BaseItem(b, _config.BaseName(b)))).ToList();

        string NameOf(string root) => Places().FirstOrDefault(b => FileOps.SamePath(b.Path, root))?.Name ?? _config.BaseName(root);

        /// <summary>A base added or removed in the main window shows up here without reopening it.</summary>
        void FillBases(HashSet<string> keep)
        {
            BasesList.ItemsSource = Places();
            if (keep == null) { if (BasesList.Items.Count > 0) BasesList.SelectedIndex = 0; return; }
            foreach (BaseItem item in BasesList.Items) if (keep.Contains(item.Path)) BasesList.SelectedItems.Add(item);
        }

        void RefreshBases()
        {
            FillBases(new HashSet<string>(BasesList.SelectedItems.Cast<BaseItem>().Select(b => b.Path), StringComparer.OrdinalIgnoreCase));
            // Changes of a base that was removed no longer mean anything
            var places = Places();
            foreach (var orphan in _changes.Where(c => !places.Any(b => FileOps.SamePath(b.Path, c.BaseRoot))).ToList()) _changes.Remove(orphan);
            Update();
        }

        void SetBusy(bool busy)
        {
            foreach (var control in new System.Windows.Controls.Control[] { BasesList, VerifyButton, VerifyAllButton, AcceptSelectedButton, AcceptAllButton }) control.IsEnabled = !busy;
            CancelButton.IsEnabled = busy;
            if (!busy) Update();
        }

        void Update()
        {
            VerifyButton.IsEnabled = VerifyAllButton.IsEnabled = !IsBusy;
            AcceptSelectedButton.IsEnabled = AcceptAllButton.IsEnabled = _changes.Count > 0 && !IsBusy;
        }

        async Task RunAsync(List<string> roots, bool fromSelection)
        {
            if (roots.Count == 0) { StatusText.Text = fromSelection ? "Selecciona primero una o más bases." : "No hay ninguna base que verificar."; return; }

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            SetBusy(true);
            var progress = new Progress<string>(m => StatusText.Text = m);
            var summary = new List<string>();
            var server = OpenServer();
            try
            {
                var n = 0;
                foreach (var root in roots)
                {
                    n++;
                    var name = NameOf(root);
                    StatusText.Text = "Verificando «" + name + "» (" + n + "/" + roots.Count + ")…";
                    AppLog.Info("Verificar ficheros: «" + name + "» " + root);
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    var result = await Task.Run(() => FileVerifier.Verify(name, root, progress, ct, OwnChanges.Journal), ct);
                    var known = await AskServerAsync(server, root, result, ct);

                    // Fresh result for this base replaces what was listed for it
                    foreach (var old in _changes.Where(c => FileOps.SamePath(c.BaseRoot, root)).ToList()) _changes.Remove(old);
                    foreach (var change in result.Changes) _changes.Add(change);

                    if (result.BaselineCreated)
                    {
                        AppLog.Info("Verificar ficheros «" + name + "»: primera vez, estado guardado con " + result.Files + " ficheros");
                        summary.Add(name + ": estado inicial guardado (" + result.Files + " ficheros)");
                    }
                    else
                    {
                        var added = result.Changes.Count(c => c.Kind == ChangeKind.Added);
                        var changed = result.Changes.Count(c => c.Kind == ChangeKind.SizeChanged || c.Kind == ChangeKind.DateChanged);
                        var deleted = result.Changes.Count(c => c.Kind == ChangeKind.Deleted);
                        AppLog.Info("Verificar ficheros «" + name + "»: " + result.Files + " ficheros, " + added + " nuevos, " + changed + " cambiados (tamaño o fecha), " + deleted + " borrados (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                        foreach (var change in result.Changes.Take(300)) AppLog.Info("  " + change.KindText + ": " + Path.Combine(root, change.Relative));
                        var own = result.OwnText(OwnChanges.Journal?.Computer);
                        if (own.Length > 0)
                        {
                            AppLog.Info("Verificar ficheros «" + name + "»: " + own);
                            foreach (var change in result.Own.Take(300)) AppLog.Info("  Con Scrinium en " + change.Value + ", " + change.Key.KindText + ": " + Path.Combine(root, change.Key.Relative));
                        }
                        summary.Add(name + ": " + (result.Changes.Count == 0 ? own.Length > 0 ? "sin cambios de fuera" : "sin cambios" : added + " nuevos, " + changed + " cambiados (tamaño o fecha), " + deleted + " borrados") + (own.Length > 0 ? "; " + own : "") + (known > 0 ? "; " + known + (known == 1 ? " ya aceptado en el servidor" : " ya aceptados en el servidor") : ""));
                    }
                }
                if (server?.Problem != null) summary.Add("No se ha podido comparar con el servidor: " + server.Problem);
                StatusText.Text = string.Join(" · ", summary);
            }
            catch (OperationCanceledException)
            {
                AppLog.Warn("Verificar ficheros: cancelado");
                StatusText.Text = "Verificación cancelada.";
            }
            catch (Exception ex)
            {
                AppLog.Error("Verificar ficheros", ex);
                StatusText.Text = "Error al verificar: " + ex.Message;
            }
            finally
            {
                server?.Dispose();
                _cts.Dispose();
                _cts = null;
                SetBusy(false);
            }
        }

        /// <summary>The server of the computer that rules, when this one is another; null = there is none to ask.</summary>
        static VerifyServer OpenServer() => ServerLink.Find() != null ? null : VerifyServer.For(MachineSettings.Current.VerifyServer, () => new SecretStore().Get(VerifyServer.PasswordSecret));

        /// <summary>What was accepted there is accepted here without a word; the rest is marked with how it compares. Returns how many were accepted.</summary>
        static async Task<int> AskServerAsync(VerifyServer server, string root, VerifyResult result, CancellationToken ct)
        {
            if (server == null || result.Changes.Count == 0) return 0;
            var answers = await Task.Run(() => server.CheckAsync(root, MachineSettings.Current.Roots, result.Changes.Select(c => c.Observed), ct), ct);
            foreach (var change in result.Changes) if (answers.TryGetValue(change.Relative, out var answer)) change.Master = answer;
            var accepted = result.Changes.Where(c => c.Master == MasterAnswer.Accepted).ToList();
            if (accepted.Count == 0) return 0;
            await Task.Run(() => FileVerifier.Accept(root, accepted), ct);
            result.Changes.RemoveAll(c => c.Master == MasterAnswer.Accepted);
            AppLog.Info("Verificar ficheros: " + accepted.Count + " ya aceptados en el servidor, " + root);
            foreach (var change in accepted.Take(300)) AppLog.Info("  Aceptado en el servidor, " + change.KindText + ": " + change.Relative);
            return accepted.Count;
        }

        async Task AcceptAsync(List<FileChange> chosen)
        {
            if (chosen.Count == 0) { StatusText.Text = "Selecciona primero los cambios a aceptar."; return; }
            SetBusy(true);
            var server = OpenServer();
            try
            {
                await Task.Run(async () =>
                {
                    foreach (var group in chosen.GroupBy(c => c.BaseRoot, StringComparer.OrdinalIgnoreCase))
                    {
                        FileVerifier.Accept(group.Key, group);
                        AppLog.Info("Verificar ficheros «" + NameOf(group.Key) + "»: " + group.Count() + " cambio(s) aceptados");
                        if (server != null) await server.AcceptAsync(group.Key, MachineSettings.Current.Roots, group.Where(c => c.Master == MasterAnswer.Same).Select(c => c.Observed), CancellationToken.None);
                    }
                });
                foreach (var change in chosen) _changes.Remove(change);
                StatusText.Text = chosen.Count + " cambio(s) aceptados; ya forman parte del estado guardado."
                    + (server?.Problem != null ? " No se ha podido avisar al servidor: " + server.Problem : "");
            }
            catch (Exception ex)
            {
                AppLog.Error("Verificar ficheros: aceptar", ex);
                StatusText.Text = "No se pudieron guardar los cambios: " + ex.Message;
            }
            finally { server?.Dispose(); SetBusy(false); }
        }
    }
}
