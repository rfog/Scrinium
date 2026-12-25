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
    /// <summary>A replaced PDF whose original is kept.</summary>
    internal sealed class OriginalItem
    {
        public OriginalItem(OriginalFile source) { Source = source; }
        public OriginalFile Source { get; }
        public string Name => Source.Path.Length == 0 ? Source.File : Path.GetFileName(Source.Path);
        public string Folder => Source.Path.Length == 0 ? "(no se sabe dónde estaba)" : Path.GetDirectoryName(Source.Path);
        public string DateText => Source.Replaced.ToString("g");
        public string SizeText => IndexStorage.FormatSize(Source.Size);
        public string Note => Source.Note;
        public override string ToString() => Name;
    }

    /// <summary>Replacing a PDF by a copy with our text, and going back to the one it had.</summary>
    internal sealed partial class PdfTextsWindow
    {
        static readonly OriginalsStore Originals = new OriginalsStore(Path.Combine(Config.Dir, "Originales"));

        /// <summary>Files moved by the program: their originals must know where to go back.</summary>
        public static void OriginalsMoved(IEnumerable<KeyValuePair<string, string>> items) => Originals.Moved(items);

        readonly Action<string> _changed;
        readonly Func<string, bool> _isOpen;
        bool _replacing;

        bool ShowingOriginals => (string)((System.Windows.Controls.ComboBoxItem)KindBox.SelectedItem).Tag == "Replaced";
        List<OriginalItem> ChosenOriginals => OriginalsList.SelectedItems.Cast<OriginalItem>().ToList();

        static bool CanReplace(PdfTextItem item) => item.Problem == null && item.Pages != null && PdfTextComparison.Of(item.Pages) == PdfTextVerdict.OursBetter;

        void InitOriginals()
        {
            ReplaceButton.Click += async (_, __) => { if (_running != null) _running.Cancel(); else await ReplaceAsync(); };
            OriginalsList.SelectionChanged += (_, __) => UpdateButtons();
            OpenOriginalButton.Click += (_, __) => { if (OriginalsList.SelectedItem is OriginalItem item) OpenFile(Originals.FullPath(item.Source)); };
            OpenCurrentButton.Click += (_, __) => { if (OriginalsList.SelectedItem is OriginalItem item) OpenFile(item.Source.Path); };
            RecoverButton.Click += async (_, __) => await RecoverAsync();
            DeleteOriginalButton.Click += (_, __) => DeleteOriginals();
        }

        void OpenFile(string path)
        {
            if (!File.Exists(path)) { StatusText.Text = "Ya no está en su sitio: " + path; return; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Warn("Texto de los PDF: no se pudo abrir " + path, ex); StatusText.Text = "No se pudo abrir: " + ex.Message; }
        }

        void ShowOriginals()
        {
            try
            {
                var items = Originals.List().Select(f => new OriginalItem(f)).ToList();
                OriginalsList.ItemsSource = items;
                KindHelp.Text = items.Count == 0 ? "No hay ninguno" : Count(items.Count, "original guardado, ocupa ", "originales guardados, ocupan ") + IndexStorage.FormatSize(items.Sum(i => i.Source.Size));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                AppLog.Error("Originales", ex);
                KindHelp.Text = "No se puede leer la carpeta de originales: " + ex.Message;
            }
            KindHelp.ToolTip = Originals.Folder;
        }

        async Task ReplaceAsync()
        {
            var chosen = PdfList.SelectedItems.Cast<PdfTextItem>().Where(CanReplace).ToList();
            if (chosen.Count == 0) return;
            var size = IndexStorage.FormatSize(chosen.Sum(i => i.Source.Size));
            if (MessageBox.Show(this, (chosen.Count == 1 ? "«" + chosen[0].Name + "» se cambiará por una copia igual, pero con nuestro texto." : chosen.Count + " PDF se cambiarán por copias iguales, pero con nuestro texto.")
                    + "\n\nSe leen todas las páginas, así que puede tardar. " + (chosen.Count == 1 ? "El original se guarda" : "Los originales se guardan") + " (" + size + ") y podrás recuperarlo"
                    + (chosen.Count == 1 ? "" : "s") + " en «Reemplazados».\n\n¿Continuar?", "Reemplazar PDF", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;

            var source = _running = new CancellationTokenSource();
            _replacing = true;
            SetRunning(false);
            Progress.Maximum = chosen.Count;
            Progress.Value = 0;
            var progress = new Progress<string>(m => { if (_running == source) StatusText.Text = (chosen.Count > 1 ? "(" + ((int)Progress.Value + 1) + " de " + chosen.Count + ") " : "") + m; });
            var done = new List<string>();
            var problems = new List<string>();
            var stopped = false;
            try
            {
                foreach (var item in chosen)
                {
                    try
                    {
                        done.Add(await ReplaceOneAsync(item, progress, source.Token));
                        _items.Remove(item);
                        _changed(item.Source.FullPath);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Texto de los PDF: no se reemplazó " + item.Source.FullPath, ex);
                        problems.Add(item.Name + ": " + ex.Message);
                    }
                    Progress.Value++;
                }
            }
            catch (OperationCanceledException) { stopped = true; }
            finally
            {
                _running = null;
                _replacing = false;
                SetRunning(false);
            }
            Rebuild();
            StatusText.Text = (stopped ? "Detenido. " : "") + (done.Count == 1 ? chosen[0].Name + " reemplazado: " + done[0] + ". " : done.Count > 1 ? done.Count + " PDF reemplazados. " : "")
                + (problems.Count > 0 ? (problems.Count == 1 ? "Sin cambiar, " : problems.Count + " sin cambiar: ") + string.Join(" · ", problems) : "");
            StatusText.ToolTip = StatusText.Text;
        }

        async Task<string> ReplaceOneAsync(PdfTextItem item, IProgress<string> progress, CancellationToken ct)
        {
            var path = item.Source.FullPath;
            if (!File.Exists(path)) throw new FileNotFoundException("ya no está en su sitio");
            if (_isOpen(path)) throw new InvalidOperationException("está abierto para anotar; ciérralo antes");
            // Beside the target, so that taking its place is one step; the name is one that sync clients and the Inbox leave alone
            var fresh = Path.Combine(Path.GetDirectoryName(path), "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var layer = await Task.Run(() => _ocr.MakeNewTextLayerAsync(path, fresh, progress, ct), ct);
                ct.ThrowIfCancellationRequested();
                if (_isOpen(path)) throw new InvalidOperationException("está abierto para anotar; ciérralo antes");
                string Of(TextScore s) => s.Words == 0 ? "sin texto" : (s.WellFormed * 100).ToString("0") + " % bien, " + Count(s.Words, "palabra", "palabras");
                var note = Count(layer.Changed, "página", "páginas") + " de " + layer.Pages + "; antes " + Of(layer.Before) + "; ahora " + Of(layer.After);
                var kept = await Task.Run(() => { Scrinium.Search.Extraction.ExtractionServices.Handwriting?.Carry(path, fresh); return Originals.Replace(path, fresh, layer.SourceHash, note); });
                AppLog.Info("Texto de los PDF: reemplazado " + path + " (" + note + "); el original, en " + Originals.FullPath(kept));
                AcceptNew(item);
                return note;
            }
            finally { if (File.Exists(fresh)) File.Delete(fresh); }
        }

        /// <summary>Our text can be doubtful too (formulas, tables), but there is nothing better to offer: it does not come back to the list.</summary>
        static void AcceptNew(PdfTextItem item)
        {
            try
            {
                var info = new FileInfo(item.Source.FullPath);
                var accepted = PdfTextAccepted.Load(item.Source.BaseRoot);
                accepted.Set(new PdfTextSuspect { IndexName = item.Source.IndexName, BaseRoot = item.Source.BaseRoot, RelativePath = item.Source.RelativePath, Size = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks }, true);
                accepted.Save();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AppLog.Warn("Texto de los PDF: aceptar el reemplazado", ex); }
        }

        async Task RecoverAsync()
        {
            var chosen = ChosenOriginals.Where(i => i.Source.Path.Length > 0).ToList();
            if (chosen.Count == 0 || _running != null) return;
            _running = new CancellationTokenSource();
            _replacing = true;
            SetRunning(false);
            int done = 0;
            var problems = new List<string>();
            try
            {
                StatusText.Text = "Mirando si han cambiado…";
                var changed = await Task.Run(() => chosen.Where(i => OriginalsStore.StateOf(i.Source) == OriginalState.Changed).ToList());
                var text = (chosen.Count == 1 ? "«" + chosen[0].Name + "» volverá a ser el original" : chosen.Count + " PDF volverán a ser los originales") + " y el que hay ahora irá a la Papelera.";
                if (changed.Count > 0)
                    text += "\n\nATENCIÓN: " + (changed.Count == 1 ? "«" + changed[0].Name + "» se ha cambiado" : changed.Count + " se han cambiado") + " después de reemplazarlo. Lo añadido desde entonces (notas, subrayados) no está en el original.";
                if (MessageBox.Show(this, text + "\n\n¿Continuar?", "Recuperar el anterior", MessageBoxButton.OKCancel) != MessageBoxResult.OK) { StatusText.Text = ""; return; }

                foreach (var item in chosen)
                {
                    try
                    {
                        if (_isOpen(item.Source.Path)) throw new InvalidOperationException("está abierto para anotar; ciérralo antes");
                        string left = null;
                        await Task.Run(() => Originals.Recover(item.Source, aside =>
                        {
                            try { FileSystem.DeleteFile(aside, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); }
                            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException) { left = aside; AppLog.Warn("Originales: no fue a la Papelera " + aside, ex); }
                        }));
                        done++;
                        AppLog.Info("Texto de los PDF: recuperado el original de " + item.Source.Path);
                        if (left != null) problems.Add("el que había queda al lado, como «" + Path.GetFileName(left) + "»");
                        _changed(item.Source.Path);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Texto de los PDF: no se recuperó " + item.Source.Path, ex);
                        problems.Add(item.Name + ": " + ex.Message);
                    }
                }
                StatusText.Text = (done > 0 ? Count(done, "PDF recuperado. ", "PDF recuperados. ") : "") + string.Join(" · ", problems);
            }
            finally
            {
                _running = null;
                _replacing = false;
                SetRunning(false);
                Rebuild();
            }
        }

        void DeleteOriginals()
        {
            var chosen = ChosenOriginals;
            if (chosen.Count == 0) return;
            var size = IndexStorage.FormatSize(chosen.Sum(i => i.Source.Size));
            if (MessageBox.Show(this, (chosen.Count == 1 ? "El original de «" + chosen[0].Name + "» se borrará" : chosen.Count + " originales se borrarán") + " para siempre (" + size
                    + "), sin pasar por la Papelera. Los PDF que hay ahora en tus carpetas no se tocan.\n\n¿Eliminar definitivamente?", "Eliminar originales", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            try
            {
                Originals.Delete(chosen.Select(i => i.Source));
                AppLog.Info("Originales: eliminados " + string.Join("; ", chosen.Select(i => i.Source.File)));
                StatusText.Text = Count(chosen.Count, "original eliminado", "originales eliminados") + ": " + size + " libres.";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AppLog.Error("Originales: eliminar", ex); StatusText.Text = "No se pudo eliminar: " + ex.Message; }
            Rebuild();
        }
    }
}
