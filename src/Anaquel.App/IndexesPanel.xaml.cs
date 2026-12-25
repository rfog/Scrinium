using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Anaquel
{
    internal sealed class IndexRow : INotifyPropertyChanged
    {
        string _documents = "—", _updated = "nunca", _status = "";
        public IndexDefinition Definition { get; }
        public string Name => Definition.Name;
        public string Folder => Definition.BaseRoot;
        public string Documents { get => _documents; set => Set(ref _documents, value, nameof(Documents)); }
        public string Updated { get => _updated; set => Set(ref _updated, value, nameof(Updated)); }
        public string Status { get => _status; set => Set(ref _status, value, nameof(Status)); }
        public event PropertyChangedEventHandler PropertyChanged;

        public IndexRow(IndexDefinition definition) { Definition = definition; }

        void Set(ref string field, string value, string name)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>List of indexes with update / rebuild. Shared by the standalone Indexes window and the settings tab.</summary>
    internal sealed partial class IndexesPanel : UserControl
    {
        Config _config;
        IndexService _service;
        readonly List<IndexRow> _rows = new List<IndexRow>();
        CancellationTokenSource _cts;

        public bool IsRunning { get; private set; }

        public IndexesPanel()
        {
            InitializeComponent();
        }

        public void Initialize(Config config, IndexService service)
        {
            _config = config;
            _service = service;
            Rows.ItemsSource = _rows;
            Reload();

            UpdateSelected.Click += async (_, __) => await Run(SelectedOrAll(), false);
            UpdateAll.Click += async (_, __) => await Run(_rows.ToList(), false);
            Rebuild.Click += async (_, __) =>
            {
                var rows = Rows.SelectedItems.Cast<IndexRow>().ToList();
                if (rows.Count == 0) { Phase.Text = "Selecciona al menos un índice para reconstruir."; return; }
                if (MessageBox.Show(Window.GetWindow(this), "Se borrarán y volverán a crear " + rows.Count + " índice(s). ¿Continuar?", "Reconstruir", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                await Run(rows, true);
            };
            Thumbnails.Click += async (_, __) => await RunThumbnails(SelectedOrAll(), false);
            RedoThumbnails.Click += async (_, __) =>
            {
                var rows = Rows.SelectedItems.Cast<IndexRow>().ToList();
                if (rows.Count == 0) { Phase.Text = "Selecciona al menos un índice para rehacer sus miniaturas."; return; }
                if (MessageBox.Show(Window.GetWindow(this), "Se borrarán y volverán a hacer las miniaturas de " + rows.Count + " índice(s). En una base grande puede tardar horas. ¿Continuar?", "Rehacer miniaturas", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                await RunThumbnails(rows, true);
            };
            Cancel.Click += (_, __) => RequestCancel();
        }

        public void RequestCancel()
        {
            _cts?.Cancel();
            Cancel.IsEnabled = false;
            Phase.Text = "Pausando… (se guarda lo hecho)";
        }

        /// <summary>Picks up bases added or removed since the panel was created.</summary>
        public void Reload()
        {
            _rows.Clear();
            foreach (var d in _service.Definitions(_config))
            {
                var row = new IndexRow(d);
                var meta = _service.MetadataFor(d);
                if (meta != null)
                {
                    row.Documents = meta.DocumentCount.ToString();
                    row.Updated = meta.LastUpdatedUtc.ToLocalTime().ToString("g");
                }
                _rows.Add(row);
            }
            Rows.Items.Refresh();
        }

        List<IndexRow> SelectedOrAll()
        {
            var selected = Rows.SelectedItems.Cast<IndexRow>().ToList();
            return selected.Count > 0 ? selected : _rows.ToList();
        }

        void SetBusy(bool busy)
        {
            IsRunning = busy;
            UpdateSelected.IsEnabled = UpdateAll.IsEnabled = Rebuild.IsEnabled = Thumbnails.IsEnabled = RedoThumbnails.IsEnabled = !busy;
            Cancel.IsEnabled = busy;
        }

        void Append(string line) { Log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + line + "\n"); Log.ScrollToEnd(); }

        /// <summary>«Completar miniaturas» (what is missing, failed or gone) and «Rehacer miniaturas» (all of them again), one index after another, with the same pause.</summary>
        async Task RunThumbnails(List<IndexRow> rows, bool redo)
        {
            if (IsRunning || rows.Count == 0) return;
            if (!_service.TryBeginUpdate()) { Phase.Text = "Ya hay una actualización en curso en otra ventana."; return; }
            SetBusy(true);
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            try
            {
                foreach (var row in rows)
                {
                    if (_service.MetadataFor(row.Definition) == null) { Append("Miniaturas de " + row.Name + ": sin índice todavía (créalo primero)"); continue; }
                    row.Status = "Miniaturas…";
                    Append((redo ? "Rehaciendo las miniaturas de " : "Completando las miniaturas de ") + row.Name);
                    var progress = new Progress<IndexProgress>(p =>
                    {
                        Bar.Value = p.Total > 0 ? (double)p.Processed / p.Total : 0;
                        Phase.Text = row.Name + ": " + p.Phase + (p.Total > 0 ? " " + p.Processed + "/" + p.Total : "") + (p.CurrentFile != null ? " — " + p.CurrentFile : "");
                    });
                    try
                    {
                        var result = await _service.UpdateThumbnailsAsync(row.Definition, true, redo, progress, ct);
                        row.Status = result == null ? "" : result.Failed == 0 ? "Listo" : "Con avisos";
                        if (result != null) Append("  " + result);
                        if (result != null) foreach (var f in result.Failures.Take(5)) Append("  sin miniatura: " + f);
                        if (result != null && result.Failures.Count > 5) Append("  … y " + (result.Failures.Count - 5) + " más (en el registro)");
                    }
                    catch (OperationCanceledException)
                    {
                        row.Status = "En pausa";
                        Append("  en pausa: las hechas quedan guardadas");
                        break;
                    }
                    catch (Exception ex)
                    {
                        row.Status = "Error";
                        Append("  error: " + ex.Message);
                        App.Log("IndexesPanel.RunThumbnails " + row.Name, ex);
                    }
                }
            }
            finally
            {
                Bar.Value = 0;
                Phase.Text = ct.IsCancellationRequested ? "En pausa: las miniaturas hechas están guardadas; «Completar miniaturas» sigue." : "Terminado.";
                _cts.Dispose();
                _cts = null;
                SetBusy(false);
                _service.EndUpdate();
            }
        }

        async Task Run(List<IndexRow> rows, bool rebuild)
        {
            if (IsRunning || rows.Count == 0) return;
            // Two panels can exist (window and settings tab); only one writer may touch the indexes at a time
            if (!_service.TryBeginUpdate()) { Phase.Text = "Ya hay una actualización en curso en otra ventana."; return; }

            SetBusy(true);
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var n = 0;
            try
            {
                foreach (var row in rows)
                {
                    n++;
                    row.Status = "Indexando…";
                    Append((rebuild ? "Reconstruyendo " : "Actualizando ") + row.Name + " (" + n + "/" + rows.Count + ")");
                    var progress = new Progress<IndexProgress>(p =>
                    {
                        Bar.Value = p.Total > 0 ? (double)p.Processed / p.Total : 0;
                        Phase.Text = row.Name + ": " + p.Phase + (p.Total > 0 ? " " + p.Processed + "/" + p.Total : "") +
                                     (p.CurrentFile != null ? " — " + p.CurrentFile : "");
                    });
                    try
                    {
                        var result = await _service.UpdateAsync(row.Definition, rebuild, progress, ct);
                        var meta = _service.MetadataFor(row.Definition);
                        row.Documents = meta?.DocumentCount.ToString() ?? "—";
                        row.Updated = meta?.LastUpdatedUtc.ToLocalTime().ToString("g") ?? "nunca";
                        row.Status = result.Failures.Count == 0 ? "Listo" : "Con avisos";
                        Append("  " + result);
                        foreach (var f in result.Failures.Take(5)) Append("  aviso: " + f);
                        if (result.Failures.Count > 5) Append("  … y " + (result.Failures.Count - 5) + " avisos más");
                    }
                    catch (OperationCanceledException)
                    {
                        row.Status = "En pausa";
                        Append("  en pausa: lo hecho queda guardado");
                        break;
                    }
                    catch (Exception ex)
                    {
                        row.Status = "Error";
                        Append("  error: " + ex.Message);
                        App.Log("IndexesPanel.Run " + row.Name, ex);
                    }
                }
            }
            finally
            {
                Bar.Value = 0;
                Phase.Text = ct.IsCancellationRequested ? "En pausa: lo hecho está guardado; la próxima actualización continúa." : "Terminado.";
                _cts.Dispose();
                _cts = null;
                SetBusy(false);
                _service.EndUpdate();
            }
        }
    }
}
