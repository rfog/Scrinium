using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MaterialDesignThemes.Wpf;
using Scrinium.Core;
using Scrinium.Search.Indexing;

namespace Anaquel
{
    /// <summary>A PDF in the list, and the pages read again when it was checked.</summary>
    internal sealed class PdfTextItem : INotifyPropertyChanged
    {
        List<PdfPageTexts> _pages;
        string _problem;

        public PdfTextItem(PdfTextSuspect source) { Source = source; }

        public PdfTextSuspect Source { get; }
        public string Name => Path.GetFileName(Source.RelativePath);
        public string BaseName => Source.IndexName;
        public string Folder => Path.GetDirectoryName(Source.RelativePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        public string SizeText => IndexStorage.FormatSize(Source.Size);
        public string KindText => (Source.Kind == PdfTextKind.NoText ? "Sin texto" : Source.Kind == PdfTextKind.Doubtful ? "Dudoso" : Source.Kind == PdfTextKind.Repeated ? "Letras repetidas" : "Solo Scrinium")
            + (Source.Accepted ? " ✓" : "");
        public string GoodText => Source.Score.Words == 0 ? "" : (Source.Score.WellFormed * 100).ToString("0") + " %";
        public string VerdictText => _problem != null ? "No se pudo leer" : _pages == null ? "" : PdfTextComparison.Describe(PdfTextComparison.Of(_pages));

        public List<PdfPageTexts> Pages { get => _pages; set { _pages = value; _problem = null; Changed(nameof(VerdictText)); } }
        public string Problem { get => _problem; set { _problem = value; Changed(nameof(VerdictText)); } }
        public void AcceptedChanged() => Changed(nameof(KindText));

        public event PropertyChangedEventHandler PropertyChanged;
        void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        public override string ToString() => Name;
    }

    /// <summary>
    /// «Texto de los PDF»: lists the PDFs of the indexes with no text or a badly recognised one, reads some of their pages again and shows both texts beside the
    /// page. Those where ours is better can be replaced, keeping the original (see PdfTextsWindow.Originals.cs).
    /// </summary>
    internal sealed partial class PdfTextsWindow : Window
    {
        const int PagesToCheck = 5;

        readonly Config _config;
        readonly IndexService _index;
        readonly OcrService _ocr;
        List<PdfTextItem> _items = new List<PdfTextItem>();
        CancellationTokenSource _running;
        bool _checking;
        bool _rereading;
        PdfTextItem _shown;
        int _page;

        static string CacheFile => Path.Combine(Config.Dir, "pdftext-cache.bin");

        /// <param name="changed">A PDF was replaced or recovered.</param>
        /// <param name="isOpen">Whether a PDF is being annotated: saving it there would undo the replacement.</param>
        public PdfTextsWindow(Config config, IndexService index, OcrService ocr, Action<string> changed, Func<string, bool> isOpen)
        {
            InitializeComponent();
            _config = config;
            _index = index;
            _ocr = ocr;
            _changed = changed;
            _isOpen = isOpen;
            InitOriginals();

            var scopes = _index.Definitions(_config).Select(d => new ScopeItem { Definition = d, HasIndex = _index.MetadataFor(d) != null }).ToList();
            ScopeList.ItemsSource = scopes;
            foreach (var scope in scopes.Where(s => s.HasIndex)) ScopeList.SelectedItems.Add(scope);

            SearchButton.Click += async (_, __) => { if (_running != null) _running.Cancel(); else await SearchAsync(); };
            CheckButton.Click += async (_, __) => { if (_running != null) _running.Cancel(); else await CheckAsync(); };
            RereadButton.Click += async (_, __) => { if (_running != null) _running.Cancel(); else await RereadAsync(); };
            AcceptButton.Click += (_, __) => ToggleAccepted();
            OpenButton.Click += (_, __) => OpenSelected();
            RevealButton.Click += (_, __) => { if (Selected is PdfTextItem item && File.Exists(item.Source.FullPath)) Process.Start("explorer.exe", "/select,\"" + item.Source.FullPath + "\""); };
            PdfList.MouseDoubleClick += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is PdfTextItem) OpenSelected(); };
            PdfList.SelectionChanged += (_, __) => { if (Selected != _shown) ShowPages(Selected, 0); UpdateButtons(); };
            KindBox.SelectionChanged += (_, __) => Rebuild();
            AcceptedBox.Click += (_, __) => Rebuild();
            PreviousPage.Click += (_, __) => ShowPages(_shown, _page - 1);
            NextPage.Click += (_, __) => ShowPages(_shown, _page + 1);
            Closed += (_, __) => _running?.Cancel();

            StatusText.Text = "Elige dónde buscar y pulsa «Buscar». La primera vez tarda unos minutos; después solo se miran los PDF nuevos o cambiados.";
            ShowPages(null, 0);
            Rebuild();
        }

        PdfTextItem Selected => PdfList.SelectedItem as PdfTextItem;

        static string Count(int n, string one, string many) => n.ToString("N0") + " " + (n == 1 ? one : many);

        // ---- The list ----

        async Task SearchAsync()
        {
            var sources = ScopeList.SelectedItems.Cast<ScopeItem>().Where(s => s.HasIndex)
                .Select(s => new NearDuplicateSource { Name = s.Name, BaseRoot = s.Definition.BaseRoot, IndexDirectory = _index.DirectoryFor(s.Definition) }).ToList();
            if (sources.Count == 0) { StatusText.Text = "Elige al menos un índice (los que no tienen índice no se pueden usar)."; return; }

            var source = _running = new CancellationTokenSource();
            SetRunning(false);
            var started = Stopwatch.StartNew();
            StatusText.Text = "Mirando el texto de los PDF…";
            try
            {
                var result = await Task.Run(() => PdfTextReview.Find(sources, CacheFile, OcrCache.IsIndexedText, (done, total) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_running != source) return; // a late report must not overwrite the summary
                    Progress.Maximum = Math.Max(1, total);
                    Progress.Value = done;
                    StatusText.Text = "Mirando el texto de los PDF: " + done.ToString("N0") + " de " + total.ToString("N0") + " documentos";
                })), source.Token));

                var known = _items.Where(i => i.Pages != null).ToDictionary(i => i.Source.FullPath, StringComparer.OrdinalIgnoreCase);
                _items = result.Suspects.Select(s => new PdfTextItem(s)
                {
                    Pages = known.TryGetValue(s.FullPath, out var old) && old.Source.Size == s.Size && old.Source.ModifiedTicks == s.ModifiedTicks ? old.Pages : null,
                }).ToList();
                Rebuild();
                string Of(PdfTextKind kind) => result.Suspects.Count(s => s.Kind == kind && !s.Accepted).ToString("N0");
                StatusText.Text = result.Pdfs.ToString("N0") + " PDF: " + Of(PdfTextKind.NoText) + " sin texto, " + Of(PdfTextKind.Doubtful) + " con texto dudoso, "
                    + Of(PdfTextKind.OnlyInIndex) + " que solo lee Scrinium, " + Of(PdfTextKind.Repeated) + " con letras repetidas"
                    + (result.Pending > 0 ? "; " + result.Pending.ToString("N0") + " aún sin indexar" : "") + " (" + started.Elapsed.TotalSeconds.ToString("0") + " s)";
                AppLog.Info("Texto de los PDF: " + StatusText.Text);
            }
            catch (OperationCanceledException) { StatusText.Text = "Búsqueda detenida. Lo mirado queda guardado: vuelve a buscar para continuar donde se quedó."; }
            catch (Exception ex)
            {
                AppLog.Error("Texto de los PDF", ex);
                StatusText.Text = "Error al buscar: " + ex.Message;
            }
            finally
            {
                _running = null;
                SetRunning(false);
            }
        }

        void Rebuild()
        {
            var originals = ShowingOriginals;
            PdfList.Visibility = PdfBar.Visibility = AcceptedBox.Visibility = originals ? Visibility.Collapsed : Visibility.Visible;
            OriginalsList.Visibility = OriginalsBar.Visibility = originals ? Visibility.Visible : Visibility.Collapsed;
            if (originals) { ShowOriginals(); ShowPages(null, 0); UpdateButtons(); return; }
            var kinds = ((string)((ComboBoxItem)KindBox.SelectedItem).Tag).Split(',').Select(Enum.Parse<PdfTextKind>).ToList();
            KindHelp.Text = kinds[0] == PdfTextKind.OnlyInIndex ? "Los encuentras en Scrinium, pero no con otros programas"
                : kinds[0] == PdfTextKind.Repeated ? "Scrinium los leyó mal: pulsa «Leer de nuevo»"
                : kinds.Contains(PdfTextKind.Doubtful) ? "Las fórmulas, las tablas y los anuncios también salen como dudosos" : "";
            KindHelp.ToolTip = KindHelp.Text;
            var selected = Selected;
            var shown = _items.Where(i => kinds.Contains(i.Source.Kind) && (AcceptedBox.IsChecked == true || !i.Source.Accepted)).ToList();
            PdfList.ItemsSource = shown;
            if (selected != null && shown.Contains(selected)) PdfList.SelectedItem = selected;
            UpdateButtons();
        }

        void SetRunning(bool checking, bool rereading = false)
        {
            var running = _running != null;
            ReplaceText.Text = _replacing ? "Parar" : "Reemplazar…";
            KindBox.IsEnabled = !running;
            _checking = running && checking;
            _rereading = running && rereading;
            var searching = running && !checking && !rereading && !_replacing;
            SearchText.Text = searching ? "Parar" : "Buscar";
            RereadText.Text = _rereading ? "Parar" : "Leer de nuevo";
            SearchIcon.Kind = searching ? PackIconKind.StopCircleOutline : PackIconKind.TextSearch;
            CheckText.Text = _checking ? "Parar" : "Comprobar";
            CheckIcon.Kind = _checking ? PackIconKind.StopCircleOutline : PackIconKind.Compare;
            Progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            ScopeList.IsEnabled = !running;
            SearchButton.IsEnabled = !running || searching;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            var chosen = PdfList.SelectedItems.Cast<PdfTextItem>().ToList();
            CheckButton.IsEnabled = _checking || _running == null && chosen.Any(i => i.Source.Kind != PdfTextKind.Repeated);
            RereadButton.IsEnabled = _rereading || _running == null && chosen.Any(i => i.Source.Kind == PdfTextKind.Repeated);
            ReplaceButton.IsEnabled = _replacing || _running == null && chosen.Any(CanReplace);
            var kept = ChosenOriginals;
            OpenOriginalButton.IsEnabled = kept.Count == 1;
            OpenCurrentButton.IsEnabled = kept.Count == 1 && kept[0].Source.Path.Length > 0;
            RecoverButton.IsEnabled = _running == null && kept.Any(i => i.Source.Path.Length > 0);
            DeleteOriginalButton.IsEnabled = _running == null && kept.Count > 0;
            AcceptButton.IsEnabled = _running == null && chosen.Count > 0;
            AcceptText.Text = chosen.Count > 0 && chosen.All(i => i.Source.Accepted) ? "Quitar el aceptado" : "Aceptar";
            OpenButton.IsEnabled = RevealButton.IsEnabled = chosen.Count == 1;
        }

        void OpenSelected()
        {
            if (!(Selected is PdfTextItem item) || !File.Exists(item.Source.FullPath)) return;
            try { Process.Start(new ProcessStartInfo(item.Source.FullPath) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Warn("Texto de los PDF: no se pudo abrir " + item.Source.FullPath, ex); StatusText.Text = "No se pudo abrir: " + ex.Message; }
        }

        void ToggleAccepted()
        {
            var chosen = PdfList.SelectedItems.Cast<PdfTextItem>().ToList();
            var accept = !chosen.All(i => i.Source.Accepted);
            try
            {
                foreach (var group in chosen.GroupBy(i => i.Source.BaseRoot, StringComparer.OrdinalIgnoreCase))
                {
                    var accepted = PdfTextAccepted.Load(group.Key);
                    foreach (var item in group) accepted.Set(item.Source, accept);
                    accepted.Save();
                    foreach (var item in group) { item.Source.Accepted = accept; item.AcceptedChanged(); }
                }
                StatusText.Text = accept ? Count(chosen.Count, "PDF aceptado: no volverá a salir mientras no cambie.", "PDF aceptados: no volverán a salir mientras no cambien.")
                                         : Count(chosen.Count, "PDF vuelve a la lista.", "PDF vuelven a la lista.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                AppLog.Error("Texto de los PDF: aceptar", ex);
                StatusText.Text = "No se pudo guardar: " + ex.Message;
            }
            Rebuild();
        }

        // ---- The comparison ----

        static bool IsOnline(string path) => ((int)File.GetAttributes(path) & (0x1000 | 0x40000 | 0x400000)) != 0; // offline, recall on open, recall on data access

        bool MayDownload(List<PdfTextItem> chosen)
        {
            var online = chosen.Where(i => File.Exists(i.Source.FullPath) && IsOnline(i.Source.FullPath)).ToList();
            return online.Count == 0 || MessageBox.Show(this, (online.Count == 1 ? "Un PDF está" : online.Count + " PDF están") + " solo en la nube. Para leer" + (online.Count == 1 ? "lo" : "los")
                    + " hay que descargar " + IndexStorage.FormatSize(online.Sum(i => i.Source.Size)) + ".\n\n¿Continuar?", "Texto de los PDF", MessageBoxButton.OKCancel) == MessageBoxResult.OK;
        }

        /// <summary>Reads again the PDFs whose letters were stored several times; then the list is made anew.</summary>
        async Task RereadAsync()
        {
            var chosen = PdfList.SelectedItems.Cast<PdfTextItem>().Where(i => i.Source.Kind == PdfTextKind.Repeated).ToList();
            if (chosen.Count == 0 || !MayDownload(chosen)) return;
            if (!_index.TryBeginUpdate()) { StatusText.Text = "Hay una actualización de índices en curso: espera a que termine."; return; }

            var source = _running = new CancellationTokenSource();
            SetRunning(false, rereading: true);
            Progress.Maximum = chosen.Count;
            Progress.Value = 0;
            var progress = new Progress<IndexProgress>(p =>
            {
                if (_running != source) return;
                Progress.Value = Math.Max(Progress.Value, p.Processed);
                StatusText.Text = "Leyendo de nuevo: " + Progress.Value.ToString("0") + " de " + chosen.Count;
            });
            int read = 0, failed = 0;
            var problem = "";
            try
            {
                // One file can be in two bases, and each index has its own copy of the text
                foreach (var group in chosen.GroupBy(i => i.Source.BaseRoot, StringComparer.OrdinalIgnoreCase))
                {
                    var definition = _index.Definitions(_config).First(d => string.Equals(d.BaseRoot, group.Key, StringComparison.OrdinalIgnoreCase));
                    var result = await _index.RereadAsync(definition, group.Select(i => i.Source.RelativePath).ToList(), progress, source.Token);
                    read += result.Updated;
                    failed += result.Failures.Count;
                }
            }
            catch (OperationCanceledException) { problem = "Lectura detenida; lo leído queda guardado. "; }
            catch (Exception ex) { AppLog.Error("Texto de los PDF: leer de nuevo", ex); problem = "Error: " + ex.Message + " "; }
            finally
            {
                _index.EndUpdate();
                _running = null;
                SetRunning(false);
            }
            if (!IsLoaded) return; // the window was closed meanwhile
            await SearchAsync();
            StatusText.Text = problem + Count(read, "PDF leído de nuevo", "PDF leídos de nuevo") + (failed > 0 ? "; " + failed + " no se pudieron leer (mira el registro)" : "") + ". " + StatusText.Text;
        }

        async Task CheckAsync()
        {
            var chosen = PdfList.SelectedItems.Cast<PdfTextItem>().Where(i => i.Source.Kind != PdfTextKind.Repeated).ToList();
            if (chosen.Count == 0) return;
            if (!MayDownload(chosen)) return;

            var source = _running = new CancellationTokenSource();
            SetRunning(true);
            Progress.Maximum = chosen.Count;
            Progress.Value = 0;
            var progress = new Progress<string>(m => { if (_running == source) StatusText.Text = m; });
            var done = 0;
            try
            {
                foreach (var item in chosen)
                {
                    try
                    {
                        if (!File.Exists(item.Source.FullPath)) throw new FileNotFoundException("ya no está en su sitio");
                        item.Pages = await Task.Run(() => _ocr.ComparePagesAsync(item.Source.FullPath, PagesToCheck, progress, source.Token), source.Token);
                        AppLog.Info("Texto de los PDF: " + item.Source.FullPath + ": " + item.VerdictText);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        item.Problem = ex.Message;
                        AppLog.Warn("Texto de los PDF: no se pudo comprobar " + item.Source.FullPath, ex);
                    }
                    Progress.Value = ++done;
                    if (item == Selected) ShowPages(item, 0);
                }
                StatusText.Text = chosen.Count == 1 ? chosen[0].Name + ": " + chosen[0].VerdictText.ToLowerInvariant() + (chosen[0].Problem == null ? "" : " (" + chosen[0].Problem + ")")
                    : done + " PDF comprobados. " + string.Join(" · ", chosen.GroupBy(i => i.VerdictText).OrderByDescending(g => g.Count()).Select(g => g.Key + ": " + g.Count()));
            }
            catch (OperationCanceledException) { StatusText.Text = "Comprobación detenida: " + done + " de " + chosen.Count + "."; }
            finally
            {
                _running = null;
                SetRunning(false);
            }
        }

        void ShowPages(PdfTextItem item, int page)
        {
            _shown = item;
            var pages = item?.Problem == null ? item?.Pages : null;
            var any = pages != null && pages.Count > 0;
            Comparison.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            NoComparison.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            NoComparison.Text = item?.Problem != null ? "No se pudo leer este PDF: " + item.Problem
                : item?.Source.Kind == PdfTextKind.Repeated ? "Este PDF dibuja cada letra varias veces y Scrinium las guardó todas («llaa»), así que no se encuentra al buscar.\nEl PDF está bien: no necesita OCR. Pulsa «Leer de nuevo» para guardar bien su texto."
                : ShowingOriginals ? "Abre el original y el actual para compararlos. «Recuperar el anterior» deja el PDF como estaba.\nLos originales no se borran solos: elimínalos cuando estés conforme con los nuevos."
                : "Selecciona un PDF y pulsa «Comprobar» para ver aquí la página, el texto que tiene y el nuestro.";
            PagePicture.Source = null;
            if (!any) return;

            _page = Math.Max(0, Math.Min(page, pages.Count - 1));
            var shown = pages[_page];
            PreviousPage.IsEnabled = _page > 0;
            NextPage.IsEnabled = _page < pages.Count - 1;
            PageText.Text = "Página " + shown.Page + " (" + (_page + 1) + " de " + pages.Count + " comprobadas): "
                + (shown.Verdict == null ? "casi sin texto, no cuenta" : PdfTextComparison.Describe(shown.Verdict.Value).ToLowerInvariant()) + ". En conjunto: " + item.VerdictText.ToLowerInvariant() + ".";
            CurrentTitle.Text = Title("El texto del PDF", shown.Current);
            OursTitle.Text = Title("Nuestro OCR", shown.Ours);
            CurrentText.Text = shown.Current.Trim().Length == 0 ? "(no tiene)" : shown.Current;
            OursText.Text = shown.Ours.Trim().Length == 0 ? "(no se lee nada)" : shown.Ours;
            CurrentText.ScrollToHome();
            OursText.ScrollToHome();

            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.StreamSource = new MemoryStream(shown.Picture);
            picture.EndInit();
            PagePicture.Source = picture;
        }

        static string Title(string title, string text)
        {
            var score = TextScore.Of(text);
            return title + (score.Words == 0 ? "" : " · " + Count(score.Words, "palabra", "palabras") + ", " + (score.WellFormed * 100).ToString("0") + " % bien");
        }
    }
}
