using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Scrinium.Search.Extraction;

namespace Anaquel
{
    public partial class MainWindow : Window
    {
        // Only what the browser shows by itself: anything else it would download (a .csv did), so it goes through the text preview
        static readonly HashSet<string> Previewable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".txt", ".json", ".xml" };

        // What the preview may legitimately save from its own viewer («Guardar» of Edge's PDF viewer, «Guardar imagen como»)
        static readonly HashSet<string> SavableFromPreview = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg" };

        /// <summary>In the «extra text» list of Configuración › Búsqueda. The list is read here each time, so the preview does not wait for the restart the indexer needs.</summary>
        static bool IsCustomText(string extension) => ExtractionLimits.ExtraTextExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

        readonly Config _config = Config.Load();
        string _root;
        string _current = "";
        string _lastPreview;
        readonly InboxWatcher _watcher = new InboxWatcher(Config.InboxPath);
        // _catalog is created in the constructor: it needs this window's dispatcher

        public MainWindow()
        {
            SettingsWindow.ApplyLimits(_config.Search);
            Scrinium.Search.Extraction.LaminaText.Log = m => PlatformServices.Log.Warn(m);
            Scrinium.Search.Extraction.LaminaText.Enabled = MachineSettings.Load().LaminaPdfText;
            _ocr = new OcrService(() => _config.Ocr, OcrCache.Write);
            PdfViewerControl.Settings = () => _config.PdfAnnotations;
            Scrinium.Search.Extraction.ExtractionServices.Ocr = new OcrIndexText(_ocr, () => _config.Ocr); // the indexer asks it for the text of PDFs that have none
            Scrinium.Search.Extraction.ExtractionServices.Handwriting = new Scrinium.Search.Extraction.HandwritingStore(Path.Combine(Config.Dir, "Manuscritos"));
            MigrateStartupEntry();
            ThemeService.Apply(_config.Theme);
            InitializeComponent();
            ApplyPreviewBackground();
            _catalog = new FolderCatalog(Dispatcher) { RootName = r => FileOps.SamePath(r, Config.InboxPath) ? null : _config.BaseName(r) };
            _index = new IndexService(_config);
            Directory.CreateDirectory(Config.InboxPath);
            RestoreLayout();
            Closed += (_, __) => _watcher.Dispose();

            _watcher.Message += m => Dispatcher.BeginInvoke(new Action(() => Status.Text = m));
            ApplyWatch();

            InitFileList();

            Tree.SelectedItemChanged += (_, e) =>
            {
                // A row out of view has no item to write this back, and it would take the selection again when scrolled to
                if (e.OldValue is FolderNode old && !ReferenceEquals(old, e.NewValue)) old.IsSelected = false;
                OnTreeSelected(e.NewValue as FolderNode);
            };
            AddBase.Click += (_, __) => AddBaseFolder();
            RemoveBase.Click += (_, __) => RemoveSelectedBase();
            Up.Click += (_, __) =>
            {
                var d = Directory.GetParent(_current);
                if (d != null && IsInside(d.FullName, _root)) Navigate(d.FullName);
            };
            Loaded += async (_, __) =>
            {
                RefreshRoots();
                GoTo(Config.InboxPath); // start on the Inbox
                await Preview.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
                HookPreviewNavigation();
                ApplyPreviewBackground();
            };
            InitSearch();
            InitShortcuts();
            InitDragDrop();
            InitTray();
            NoticeWebMoved();
            InitFeedKeys();
            InitMatches();
            InitNameSearch();
            InitFolderSync();
            InitFeeds();
            InitDevonthink();
            InitViewRefresh();
            LogButton.Click += (_, __) => OpenLog();
            QuitButton.Click += (_, __) => QuitFromUser();
            RulesButton.Click += async (_, __) => await RunRulesAsync();
            RulesButton.PreviewMouseRightButtonUp += (_, e) => { ShowRulesMenu(); e.Handled = true; };
            InitLayoutToggle();
            InitAudioNote();
            ShortcutsButton.Click += (_, __) => ShortcutsHelpWindow.ShowSingle(this, _config);
            AudioButton.Click += (_, __) => OpenAudio();
            VerifyButton.Click += (_, __) => OpenVerify();
            PdfAnnotateButton.Click += (_, __) => OpenPdfAnnotation();
            NotesViewButton.Click += (_, __) => OpenNotesBrowser();
            InitSimilar();
            InitInlineAnnotation();
            InitFindInPreview();
            Title = "Scrinium " + AppVersion.Text; // the version in the title bar
            DuplicatesButton.Click += (_, __) => OpenDuplicates();
            PdfTextButton.Click += (_, __) => OpenPdfTexts();
            MacJunkButton.Click += (_, __) => OpenMacJunk();
            InitAppsButton();
            InitJobsButton();
            InitIndexDaily();
            AskButton.Click += (_, __) => OpenAsk();
            AskSelectionButton.Click += (_, __) => OpenAskSelection();
            InboxRailButton.Click += (_, __) => GoTo(Config.InboxPath);
            FeedsRailButton.Click += (_, __) => ShowFeedsRoot();
            InitDocumentActions();
            InitEditor();
            OcrButton.Click += (_, __) => RunOcr();
            OcrPdfButton.Click += async (_, __) => await RunOcrPdfAsync();
            HandwritingButton.Click += async (_, __) => await ReadHandwritingAsync();
            TranslateDocButton.Click += async (_, __) => await TranslateDocumentsAsync();
            WebCaptureButton.Click += (_, __) => OpenWebCapture();
            FavoriteButton.Click += (_, __) => ToggleFavorite(FeedPanel.Visibility == Visibility.Visible ? null : _current);
        }

        static bool IsInside(string path, string root) => FileOps.IsSameOrInside(path, root);

        void RestoreLayout()
        {
            TreeCol.Width = new GridLength(Math.Max(120, _config.TreeWidth));
            ListCol.Width = new GridLength(Math.Max(250, _config.ListWidth));
            RestoreVerticalLayout();
            var w = _config.Window;
            if (w == null || w.Width < 400 || w.Height < 250) return;
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            // Ignore a saved position that is now off every monitor (e.g. an unplugged screen)
            if (!new Rect(w.Left, w.Top, w.Width, w.Height).IntersectsWith(screen)) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = w.Left; Top = w.Top; Width = w.Width; Height = w.Height;
            if (w.Maximized) WindowState = WindowState.Maximized;
        }

        void SaveLayout()
        {
            try
            {
                CaptureView();
                FlushPdfPosition();
                var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                _config.Window = new WindowSettings { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height, Maximized = WindowState == WindowState.Maximized };
                _config.TreeWidth = TreeCol.ActualWidth;
                RememberPaneSizes();
                _config.Save();
            }
            catch (Exception ex) { App.Log("SaveLayout", ex); }
        }

        void ChooseWatchFolder()
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Carpeta cuyo contenido se moverá al inbox" };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            var p = dlg.SelectedPath.TrimEnd(Path.DirectorySeparatorChar);
            var error = InboxWatcher.Validate(p, Config.InboxPath);
            if (error != null) { MessageBox.Show(this, error, "Carpeta monitorizada"); return; }
            _config.WatchFolder = p;
            _config.Save();
            ApplyWatch();
        }

        void ApplyWatch()
        {
            if (string.IsNullOrEmpty(_config.WatchFolder)) { _watcher.Stop(); WatchInfo.Text = "Sin carpeta monitorizada"; }
            else
            {
                _watcher.Start(_config.WatchFolder);
                WatchInfo.Text = _watcher.WatchFolder == null ? "Monitor no disponible: " + _config.WatchFolder : "Monitorizando: " + _config.WatchFolder;
            }
            ApplyRuleWatcher();
        }

        void Navigate(string path)
        {
            _navTarget = path;
            var navigating = _list.NavigateAsync(path);
        }

        void RefreshRoots()
        {
            var nodes = new List<FolderNode> { new FolderNode(Config.InboxPath, "Inbox") };
            var devonthink = CreateDevonthinkTreeNode(); // right under the Inbox, as on the Mac
            if (devonthink != null) nodes.Add(devonthink);
            _favoritesNode = FolderNode.CreateFavoritesRoot(_config.FavoriteFolders);
            nodes.Add(_favoritesNode);
            _savedNode = FolderNode.CreateSavedRoot(_config.SavedSearches);
            nodes.Add(_savedNode);
            nodes.AddRange(CreateBaseNodes());
            nodes.Add(FolderNode.CreateFeedRoot(_config.FeedSources)); // RSS as one more database
            Tree.ItemsSource = nodes;
            _catalog.Refresh(Roots()); // the move/copy/go dialog lists every folder of every base
        }

        void OnTreeSelected(FolderNode node)
        {
            if (node == null) return;
            if (node.IsFavoritesRoot || node.IsSavedRoot) return;
            if (node.IsGroup) { OnGroupSelected(node); return; }
            if (_annotating && (node.Saved != null || node.IsVirtual))
            {
                // Search results and feeds drive the preview pane, which the annotation viewer is covering: settle the PDF first
                LeaveAnnotatingThen(() => OnTreeSelected(node));
                return;
            }
            if (IsEditing && (node.Saved != null || node.IsVirtual))
            {
                // Search results and feeds drive the preview pane, which the editor is covering: settle the edit first
                LeaveEditorThen(() => OnTreeSelected(node));
                return;
            }
            if (node.IsDevonthinkNode) { OnDevonthinkNodeSelected(node); return; }
            if (node.Saved != null) { DevonthinkPanel.Visibility = Visibility.Collapsed; RunSavedSearch(node.Saved); return; }
            if (node.IsVirtual) { OnFeedNodeSelected(node); return; }
            if (FeedPanel.Visibility == Visibility.Visible || InDevonthink) ShowFolder(); // coming back from a feed or DEVONthink to a real folder
            _root = RootForNode(node);
            if (!FileOps.SamePath(node.FullPath, _navTarget)) Navigate(node.FullPath); // GoTo may already be heading there
        }

        void AddBaseFolder() => AddBaseFolder(SelectedGroup?.Name);

        /// <param name="group">The group it goes into; null = the root.</param>
        void AddBaseFolder(string group)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Elige la carpeta de la nueva base" };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            var p = dlg.SelectedPath.TrimEnd(Path.DirectorySeparatorChar);
            if (_config.Bases.Any(b => FileOps.SamePath(b, p))) { Status.Text = "Esa carpeta ya es una base."; return; }
            var answer = NewBaseWindow.Ask(this, p, sharing: !string.IsNullOrWhiteSpace(MachineSettings.Current.SharedFolder));
            if (answer == null) return;
            _config.Bases.Add(p);
            if (answer.Value.Local) _config.LocalBases.Add(new LocalBase { Path = p });
            _config.RenameBase(p, answer.Value.Name);
            if (group != null) BaseGrouping.Put(_config.BaseGroups, p, group);
            AppLog.Info("Base añadida" + (answer.Value.Local ? " (solo en este equipo)" : "") + ": " + p + " como «" + _config.BaseName(p) + "»");
            _config.Save();
            RefreshRoots();
        }

        void RemoveSelectedBase()
        {
            // With a group selected, the base being browsed is another thing: it must not be the one that goes
            if (SelectedGroup is { } group) { if (ConfirmRemoveGroup(group)) RemoveGroup(group); return; }
            var b = _config.Bases.FirstOrDefault(x => FileOps.SamePath(x, _root));
            if (b == null) { Status.Text = "Selecciona una carpeta dentro de una base (el inbox no se puede quitar)."; return; }
            TakeOutBase(b);
            _config.Save();
            RefreshRoots();
            Status.Text = DropIndexOf(b);
        }

        /// <summary>Takes a base out of the list; the caller saves and draws the tree again, and then drops its index (<see cref="DropIndexOf"/>).</summary>
        void TakeOutBase(string b)
        {
            _config.RemoveBase(b);
            AppLog.Info("Base quitada de la lista: " + b);
            if (FileOps.SamePath(b, _root)) _root = null;
            try { if (IntegrityStore.Delete(b)) AppLog.Info("Estado de verificación borrado: " + IntegrityStore.FileFor(b)); }
            catch (Exception ex) { AppLog.Warn("No se pudo borrar el estado de verificación de " + b, ex); }
        }

        /// <summary>The base is gone from the list, so its index is useless: drop it too (rebuilding it later is just an update). Returns what to tell the user.</summary>
        string DropIndexOf(string b)
        {
            var freed = _index.DeleteIndexOf(b, out var problem);
            return freed > 0 ? "Base quitada y su índice borrado (" + IndexStorage.FormatSize(freed) + " liberados)."
                        : freed < 0 ? "Base quitada, pero no se pudo borrar su índice: " + problem + ". Se puede borrar a mano en la carpeta de índices."
                        : "Base quitada.";
        }

        /// <summary>Gives a base a name of its own (empty = its folder's). Only how it is shown changes: the folder and its index stay as they are.</summary>
        void RenameBase(string root)
        {
            var name = PromptWindow.Ask(this, "Cambiar el nombre de la base", "Nombre (vacío = el de la carpeta, «" + BaseNaming.FolderName(root) + "»)", _config.BaseName(root));
            if (name == null) return;
            var before = _config.BaseName(root);
            _config.RenameBase(root, name);
            if (_config.BaseName(root) == before) return;
            AppLog.Info("Base renombrada: «" + before + "» → «" + _config.BaseName(root) + "» (" + root + ")");
            SaveConfigQuietly();
            RefreshRoots();
            UpdateUnreadSuffixes();
            SelectInTree(root);
            Status.Text = "La base se llama ahora «" + _config.BaseName(root) + "».";
        }

        /// <summary>A base of this computer only, or shared with the others again (only the list of bases changes: the folder and its index stay).</summary>
        void ToggleBaseLocal(string root)
        {
            var local = !_config.IsLocalBase(root);
            _config.SetBaseLocal(root, local);
            AppLog.Info((local ? "Base solo en este equipo: " : "Base compartida otra vez: ") + root);
            SaveConfigQuietly();
            RefreshRoots();
            UpdateUnreadSuffixes();
            SelectInTree(root);
            var sharing = !string.IsNullOrWhiteSpace(MachineSettings.Current.SharedFolder);
            Status.Text = local ? "«" + _config.BaseName(root) + "» es ahora solo de este equipo" + (sharing ? ": los demás equipos dejarán de verla." : ".")
                                : "«" + _config.BaseName(root) + "» se comparte otra vez" + (sharing ? " con los demás equipos." : " (cuando se sincronice la configuración).");
        }

        /// <summary>EPUB, Office, HTML, RTF, ZIP…: the text the index holds, as plain reading (no layout), like DeskPanel.</summary>
        async void ShowTextPreview(string file, ITextExtractor extractor)
        {
            var token = _previewToken = Guid.NewGuid().ToString();
            Preview.CoreWebView2.NavigateToString(Message("Cargando…"));
            try
            {
                var page = await Task.Run(() => BuildTextPreview(file, Path.GetFileName(file), null, extractor));
                if (token == _previewToken && file == _lastPreview) Preview.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
            }
            catch (Exception ex)
            {
                App.Log("ShowTextPreview " + file, ex);
                if (token == _previewToken) Preview.CoreWebView2.NavigateToString(Message("No se pudo leer el documento: " + ex.Message));
            }
        }

        /// <summary>The browser tried to save a local file instead of showing it. Nothing is written: the file in view gets its text, or the usual message.</summary>
        void OnPreviewDownloadBlocked(string uri)
        {
            AppLog.Info("Vista previa: descarga bloqueada de " + uri);
            var file = _lastPreview;
            if (file == null || Preview.CoreWebView2 == null || !string.Equals(new Uri(file).AbsoluteUri, uri, StringComparison.OrdinalIgnoreCase)) return;
            if (_index.Extractors.TryGet(Path.GetExtension(file), out var extractor)) ShowTextPreview(file, extractor);
            else Preview.CoreWebView2.NavigateToString(NoPreview(file));
        }

        static string NoPreview(string file) =>
            "<p style='font-family:Segoe UI;color:#666'>Sin vista previa para " + System.Net.WebUtility.HtmlEncode(Path.GetFileName(file)) + "</p>";

        void UpdatePreview()
        {
            if (IsEditing) { SelectionChangedWhileEditing(); return; }
            if (_annotating) { SelectionChangedWhileAnnotating(); return; }
            if (ResultsPanel.Visibility == Visibility.Visible || FeedPanel.Visibility == Visibility.Visible || InDevonthink) { FlushPdfPosition(); RefreshSimilar(null); UpdateEditBar(null); UpdatePdfBar(null); return; } // search results and feed entries drive the preview
            string file = null;
            try
            {
                var sel = _list.SelectedPaths;
                if (sel.Count == 1 && File.Exists(sel[0])) file = sel[0];
            }
            catch { }
            if (file == _lastPreview) return;
            FlushPdfPosition(); // leaving an Inbox PDF: where it stopped is stored
            _lastPreview = file;
            RefreshSimilar(file);
            UpdateEditBar(file);
            UpdatePdfBar(file);
            if (Preview.CoreWebView2 == null) return;
            if (file != null && string.Equals(Path.GetExtension(file), ".md", StringComparison.OrdinalIgnoreCase))
                ShowMarkdownPreview(file);
            else if (file != null && IsHtmlFile(file))
                ShowHtmlPreview(file);
            else if (file != null && PdfPositions.IsInboxPdf(file))
                ShowInboxPdf(file);
            else if (file != null && IsEpub(file))
                ShowEpubPreview(file);
            else if (file != null && IsCustomText(Path.GetExtension(file)))
                ShowTextPreview(file, new PlainTextExtractor());
            else if (file != null && Previewable.Contains(Path.GetExtension(file)))
                Preview.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
            else if (file != null && _index.Extractors.TryGet(Path.GetExtension(file), out var extractor))
                ShowTextPreview(file, extractor);
            else
                Preview.CoreWebView2.NavigateToString(file == null ? "" : NoPreview(file));
        }
    }
}
