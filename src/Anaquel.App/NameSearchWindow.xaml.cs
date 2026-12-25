using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Scrinium.Search;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel
{
    /// <summary>A base (or the Inbox) the name search can look in.</summary>
    internal sealed class NameScope : System.ComponentModel.INotifyPropertyChanged
    {
        bool _selected;
        public IndexDefinition Definition { get; set; }
        public bool HasIndex { get; set; }
        public string Label => Definition.Name + (HasIndex ? "" : "  (sin índice)");
        public string Info => HasIndex ? Definition.BaseRoot : "Sin índice: créalo desde «Índices…» para poder buscar aquí";
        public bool Selected
        {
            get => _selected;
            set { if (_selected == value) return; _selected = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Selected))); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class NameHit
    {
        public string BaseName { get; set; }
        public string BaseRoot { get; set; }
        public string Relative { get; set; }
        public string FullPath => Path.Combine(BaseRoot, Relative.Replace('/', Path.DirectorySeparatorChar));
        public string Name => Path.GetFileName(Relative);
        public string Folder => (Path.GetDirectoryName(Relative.Replace('/', Path.DirectorySeparatorChar)) ?? "");
        public override string ToString() => Name;
    }

    /// <summary>Find files by name across the bases: type part of the name, see the matches at once, open one or select it in the main window.</summary>
    internal sealed partial class NameSearchWindow : Window
    {
        const int MaxResults = 2000;

        readonly Config _config;
        readonly IndexService _index;
        readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        CancellationTokenSource _cts;

        /// <summary>The file chosen when the window closes (null when there is none).</summary>
        public string ChosenPath { get; private set; }

        public NameSearchWindow(Config config, IndexService index)
        {
            InitializeComponent();
            _config = config;
            _index = index;

            var scopes = index.Definitions(config).Select(d => new NameScope { Definition = d, HasIndex = index.MetadataFor(d) != null }).ToList();
            foreach (var s in scopes) s.Selected = s.HasIndex;
            BasesList.ItemsSource = scopes;
            foreach (var s in scopes) s.PropertyChanged += (_, __) => Restart();

            AllBasesButton.Click += (_, __) => { foreach (var s in scopes.Where(s => s.HasIndex)) s.Selected = true; };
            NoBasesButton.Click += (_, __) => { foreach (var s in scopes) s.Selected = false; };
            QueryBox.TextChanged += (_, __) => Restart();
            _debounce.Tick += async (_, __) => { _debounce.Stop(); await SearchAsync(); };
            ResultsList.MouseDoubleClick += (_, __) => OpenSelected();
            OpenButton.Click += (_, __) => OpenSelected();
            RevealButton.Click += (_, __) => RevealSelected();
            CloseButton.Click += (_, __) => Close(); // a window shown without ShowDialog is not closed by IsCancel
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            ResultsList.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } };
            QueryBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Down && ResultsList.Items.Count > 0) { ResultsList.Focus(); if (ResultsList.SelectedIndex < 0) ResultsList.SelectedIndex = 0; e.Handled = true; }
                else if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
            };
            Closing += (_, __) => { _cts?.Cancel(); ChosenPath = (ResultsList.SelectedItem as NameHit)?.FullPath; };
            Loaded += (_, __) => QueryBox.Focus();
            // Read ahead while the user types: the first time a large index takes seconds
            foreach (var s in scopes.Where(s => s.HasIndex)) _ = IndexPathCache.Load(index.DirectoryFor(s.Definition), Stamp(s.Definition));
            StatusText.Text = "Escribe parte del nombre.";
        }

        DateTimeOffset Stamp(IndexDefinition definition) => _index.MetadataFor(definition)?.LastUpdatedUtc ?? DateTimeOffset.MinValue;

        void Restart() { _debounce.Stop(); _debounce.Start(); }

        async Task SearchAsync()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            var words = TermMatcher.Normalize(QueryBox.Text).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var scopes = BasesList.Items.Cast<NameScope>().Where(s => s.Selected && s.HasIndex).ToList();
            if (words.Length == 0) { ResultsList.ItemsSource = null; StatusText.Text = "Escribe parte del nombre."; return; }
            if (scopes.Count == 0) { ResultsList.ItemsSource = null; StatusText.Text = "Marca al menos una base."; return; }

            StatusText.Text = "Buscando…";
            try
            {
                var started = Stopwatch.StartNew();
                var (hits, total) = await Task.Run(() =>
                {
                    var byName = new List<NameHit>();
                    var byPath = new List<NameHit>();
                    var count = 0;
                    foreach (var scope in scopes)
                    {
                        var entry = IndexPathCache.Get(_index.DirectoryFor(scope.Definition), Stamp(scope.Definition), ct);
                        var paths = entry.Paths;
                        var folded = entry.Folded;
                        for (var i = 0; i < paths.Length; i++)
                        {
                            if (i % 4096 == 0) ct.ThrowIfCancellationRequested();
                            var all = true;
                            foreach (var w in words) if (folded[i].IndexOf(w, StringComparison.Ordinal) < 0) { all = false; break; }
                            if (!all) continue;
                            count++;
                            if (byName.Count + byPath.Count >= MaxResults * 2) continue;
                            var hit = new NameHit { BaseName = scope.Definition.Name, BaseRoot = scope.Definition.BaseRoot, Relative = paths[i] };
                            // The name itself first: "informe" in the file name beats "informe" in a folder name
                            var name = TermMatcher.Normalize(Path.GetFileName(paths[i]));
                            (words.All(w => name.Contains(w)) ? byName : byPath).Add(hit);
                        }
                    }
                    var ordered = byName.OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(h => h.Relative, StringComparer.CurrentCultureIgnoreCase)
                        .Concat(byPath.OrderBy(h => h.Relative, StringComparer.CurrentCultureIgnoreCase)).Take(MaxResults).ToList();
                    return (ordered, count);
                }, ct);
                if (ct.IsCancellationRequested) return;

                ResultsList.ItemsSource = hits;
                if (hits.Count > 0) ResultsList.SelectedIndex = 0;
                StatusText.Text = total == 0 ? "Sin resultados." : (total > hits.Count ? hits.Count + " de " + total + " (afina la búsqueda)" : total + " resultado(s)") + " · " + started.ElapsedMilliseconds + " ms";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Log("NameSearch", ex);
                StatusText.Text = "Error al buscar: " + ex.Message;
            }
        }

        void OpenSelected()
        {
            if (!(ResultsList.SelectedItem is NameHit hit)) return;
            if (!File.Exists(hit.FullPath)) { StatusText.Text = "El fichero ya no existe (el índice puede estar desactualizado): " + hit.FullPath; return; }
            try { Process.Start(new ProcessStartInfo(hit.FullPath) { UseShellExecute = true }); } // a file only in the cloud is downloaded by opening it
            catch (Exception ex) { StatusText.Text = "No se pudo abrir: " + ex.Message; }
        }

        /// <summary>The folder of the selected file in the Explorer, with the file selected; the folder alone when the file is gone.</summary>
        void RevealSelected()
        {
            if (!(ResultsList.SelectedItem is NameHit hit)) { StatusText.Text = "Selecciona un fichero de la lista."; return; }
            var path = Path.GetFullPath(hit.FullPath);
            var folder = Path.GetDirectoryName(path);
            var exists = File.Exists(path);
            if (!exists && !Directory.Exists(folder)) { StatusText.Text = "La carpeta ya no existe (el índice puede estar desactualizado): " + folder; return; }
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", exists ? "/select,\"" + path + "\"" : "\"" + folder + "\"") { UseShellExecute = true });
                if (!exists) StatusText.Text = "El fichero ya no existe (el índice puede estar desactualizado); se ha abierto su carpeta.";
            }
            catch (Exception ex) { StatusText.Text = "No se pudo abrir la carpeta: " + ex.Message; }
        }
    }
}
