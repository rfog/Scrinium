using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.VisualBasic.FileIO;
using Scrinium.Core;
using Scrinium.Search.Indexing;

namespace Anaquel
{
    /// <summary>A base (or the Inbox) that can be searched for macOS leftovers. Unlike duplicates, this reads the disk, so it needs no index.</summary>
    internal sealed class MacJunkScopeItem
    {
        public string Name { get; set; }
        public string Root { get; set; }
        public override string ToString() => Name;
    }

    /// <summary>Lists what macOS leaves behind in the bases (see <see cref="MacJunkFinder"/>) and sends what the user chooses to the Recycle Bin.</summary>
    internal sealed partial class MacJunkWindow : Window
    {
        readonly Action<List<KeyValuePair<string, string>>> _deleted;
        readonly List<MacJunkItem> _items = new List<MacJunkItem>();
        CancellationTokenSource _searching;

        public MacJunkWindow(Config config, IndexService index, Action<List<KeyValuePair<string, string>>> deleted)
        {
            InitializeComponent();
            _deleted = deleted;

            IntroText.Text = "Busca los ficheros que deja macOS en las carpetas que también usas desde un Mac: ._*, .DS_Store, __MACOSX y parecidos. " +
                             "Solo sale seleccionado lo que no se echará de menos; lo demás se muestra con una nota por si quieres quitarlo tú. " + MacJunkFinder.SyncWarning;

            var scopes = index.Definitions(config).Select(d => new MacJunkScopeItem { Name = d.Name, Root = d.BaseRoot }).Where(s => Directory.Exists(s.Root)).ToList();
            ScopeList.ItemsSource = scopes;
            ScopeList.SelectAll();

            SearchButton.Click += async (_, __) => { if (_searching != null) _searching.Cancel(); else await SearchAsync(); };
            SelectRecommendedButton.Click += (_, __) => SelectRecommended();
            TrashButton.Click += async (_, __) => await TrashSelectedAsync();
            RevealButton.Click += (_, __) =>
            {
                if (JunkList.SelectedItem is MacJunkItem item && (File.Exists(item.FullPath) || Directory.Exists(item.FullPath))) Process.Start("explorer.exe", "/select,\"" + item.FullPath + "\"");
            };
            Closed += (_, __) => _searching?.Cancel();
            StatusText.Text = "Elige dónde buscar y pulsa «Buscar basura».";
        }

        async Task SearchAsync()
        {
            var scopes = ScopeList.SelectedItems.Cast<MacJunkScopeItem>().Select(s => new MacJunkScope(s.Name, s.Root)).ToList();
            if (scopes.Count == 0) { StatusText.Text = "Elige al menos una base."; return; }

            _searching = new CancellationTokenSource();
            var token = _searching.Token;
            SearchLabel.Text = "Cancelar";
            TrashButton.IsEnabled = SelectRecommendedButton.IsEnabled = false;
            StatusText.Text = "Recorriendo las carpetas…";
            var progress = new Progress<int>(folders => StatusText.Text = "Recorriendo las carpetas… " + folders + " leídas");
            var started = Stopwatch.StartNew();
            try
            {
                var result = await Task.Run(() => MacJunkFinder.Scan(scopes, null, null, progress, token), token);
                _items.Clear();
                _items.AddRange(result.Items.OrderBy(i => i.Recommended ? 0 : 1).ThenBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase));
                JunkList.ItemsSource = null;
                JunkList.ItemsSource = _items;
                SelectRecommended();
                StatusText.Text = Summary() + " (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)" +
                                  (result.ForeignDotUnderscore > 0 ? " · " + result.ForeignDotUnderscore + " fichero(s) «._» no son de macOS y no se tocan." : "") +
                                  (result.Problems.Count > 0 ? " · " + result.Problems.Count + " carpeta(s) sin leer: " + result.Problems[0] : "");
                AppLog.Info("Basura de macOS: " + StatusText.Text);
                foreach (var problem in result.Problems) AppLog.Warn("Basura de macOS: sin leer " + problem);
            }
            catch (OperationCanceledException) { StatusText.Text = "Búsqueda cancelada."; }
            catch (Exception ex)
            {
                AppLog.Error("Basura de macOS", ex);
                StatusText.Text = "Error al buscar: " + ex.Message;
            }
            finally
            {
                _searching.Dispose();
                _searching = null;
                SearchLabel.Text = "Buscar basura";
                TrashButton.IsEnabled = SelectRecommendedButton.IsEnabled = true;
            }
        }

        string Summary()
        {
            if (_items.Count == 0) return "No hay basura de macOS en las carpetas elegidas.";
            var recommended = _items.Where(i => i.Recommended).ToList();
            return _items.Count + " elemento(s), " + SizeFormat.Format(_items.Sum(i => i.Size)) + "; recomendados " + recommended.Count + " (" + SizeFormat.Format(recommended.Sum(i => i.Size)) + ").";
        }

        void SelectRecommended()
        {
            JunkList.SelectedItems.Clear();
            foreach (var item in _items.Where(i => i.Recommended)) JunkList.SelectedItems.Add(item);
        }

        async Task TrashSelectedAsync()
        {
            var chosen = JunkList.SelectedItems.Cast<MacJunkItem>().ToList();
            if (chosen.Count == 0) { StatusText.Text = "Selecciona primero lo que quieres enviar a la Papelera."; return; }

            var message = "Se enviarán " + chosen.Count + " elemento(s) (" + SizeFormat.Format(chosen.Sum(i => i.Size)) + ") a la Papelera de reciclaje.";
            var reviewed = chosen.Count(i => !i.Recommended);
            if (reviewed > 0) message += "\n\n" + reviewed + " de ellos no son de los recomendados: pueden contener datos que no se pueden recrear. Mira su nota.";
            var noBin = chosen.Count(i => !HasRecycleBin(i.FullPath));
            if (noBin > 0) message += "\n\nATENCIÓN: " + noBin + " están en una unidad de red o extraíble, donde Windows no tiene Papelera: se borrarán del todo.";
            message += "\n\n" + MacJunkFinder.SyncWarning + "\n\n¿Continuar?";
            if (MessageBox.Show(this, message, "Basura de macOS", MessageBoxButton.OKCancel, noBin > 0 || reviewed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK) return;

            SearchButton.IsEnabled = TrashButton.IsEnabled = SelectRecommendedButton.IsEnabled = false;
            StatusText.Text = "Enviando a la Papelera…";
            var result = await Task.Run(() => MacJunkFinder.TrashAsync(chosen, item =>
            {
                if (item.IsFolder) FileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else FileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                return Task.FromResult(HasRecycleBin(item.FullPath));
            }));
            SearchButton.IsEnabled = TrashButton.IsEnabled = SelectRecommendedButton.IsEnabled = true;

            foreach (var item in result.Removed) _items.Remove(item);
            JunkList.ItemsSource = null;
            JunkList.ItemsSource = _items;
            _deleted(result.Removed.Select(i => new KeyValuePair<string, string>(i.FullPath, i.FullPath)).ToList());
            StatusText.Text = result.Removed.Count + " elemento(s) quitados (" + SizeFormat.Format(result.FreedBytes) + "). " + Summary() +
                              (result.Problems.Count > 0 ? " · " + result.Problems.Count + " omitido(s): " + result.Problems[0] : "");
        }

        /// <summary>Windows only keeps a Recycle Bin on fixed disks: elsewhere the same call deletes for good, without saying so.</summary>
        static bool HasRecycleBin(string path)
        {
            try
            {
                var root = Path.GetPathRoot(path);
                return !string.IsNullOrEmpty(root) && !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType == DriveType.Fixed;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException) { return false; }
        }
    }
}
