using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Scrinium.Core;
using Scrinium.Ocr;
using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>The window: the pages on the left, the one being looked at in the middle and its settings on the right. The work is done by <see cref="OcrProcess"/>.</summary>
internal sealed partial class MainWindow : Window
{
    readonly AppSettings _settings = AppSettings.Load();
    readonly IPageEngine _engine;
    readonly List<(string Key, string Name)> _languages;
    readonly IReadOnlyList<PageChoice> _choices;

    OcrProcess _process;
    List<PageItem> _items = new();
    IReadOnlyList<string> _files = Array.Empty<string>();

    /// <summary>The compressed file the images came out of, and where it is; null when they are files of the user.</summary>
    ImageArchive _archive;
    string _archivePath;

    bool _closing;

    /// <summary>The document was started to be prepared.</summary>
    bool _begun;

    /// <summary>What is being done with the whole document; null = nothing.</summary>
    CancellationTokenSource _work;
    string _written;

    public MainWindow()
    {
        InitializeComponent();
        Title = AppInfo.Name;
        using (var icon = AssetLoader.Open(new Uri($"avares://{AppInfo.Name}/Assets/app.png"))) Icon = new WindowIcon(icon);
        using (var icon = AssetLoader.Open(new Uri($"avares://{AppInfo.Name}/Assets/app.png"))) WelcomeIcon.Source = new Avalonia.Media.Imaging.Bitmap(icon);
        if (_settings.Width >= MinWidth && _settings.Height >= MinHeight) (Width, Height) = (_settings.Width, _settings.Height);
        if (_settings.Maximised) WindowState = WindowState.Maximized;

        _engine = SystemEngine.Create();
        _languages = PageChoice.Languages(_engine.Installed());
        _choices = PageChoice.All(_languages);
        var active = OcrLanguages.Normalize(_settings.Languages ?? new() { "es", "en", "fr" }).Where(key => _languages.Any(l => l.Key == key)).ToList();
        if (active.Count == 0) active = _languages.Take(1).Select(l => l.Key).ToList();
        _settings.Languages = active;

        OpenFilesItem.Click += async (_, _) => await AskFilesAsync();
        OpenFolderItem.Click += async (_, _) => await AskFolderAsync();
        PrepareButton.Click += async (_, _) => await PrepareAllAsync();
        GuessBox.IsChecked = _settings.GuessBlanks;
        GuessBox.IsCheckedChanged += (_, _) => OnGuessBox();
        SaveButton.Click += async (_, _) => await SaveAsync();
        EpubItem.Click += async (_, _) => await ExportEpubAsync();
        CancelButton.Click += (_, _) => { _work?.Cancel(); StatusText.Text = "Cancelando…"; CancelButton.IsEnabled = false; };
        OpenResultButton.Click += (_, _) => Launch(_written);
        ShowResultButton.Click += (_, _) => Launch(Path.GetDirectoryName(_written));
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = _work == null && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        InitializePages();
        InitializeChoices();
        InitializeView();
        InitializeWords();
        InitializeTurns();
        InitializeJoin();
        InitializeSplit();
        InitializeLabels();
        InitializeKept();
        ShowState();
        _ = Task.Run(ImageArchive.RemoveOld);
        if (_languages.Count == 0) Say("No hay ningún idioma de reconocimiento instalado en Windows. " + SystemEngine.MoreLanguages);
    }

    // ---- Opening ----

    async Task AskFilesAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir un PDF, varias imágenes o un fichero comprimido con ellas", AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("PDF, imágenes y comprimidos")
            {
                Patterns = SystemEngine.Images.Prepend(".pdf").Concat(ImageArchive.Extensions).Select(e => "*" + e).ToList(), // and no Apple types: macOS does not know that a .cbz or a .cb7 is an archive
            } },
        });
        await OpenAsync(picked.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList());
    }

    async Task AskFolderAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Abrir una carpeta de imágenes" });
        await OpenAsync(picked.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList());
    }

    async void OnDrop(object sender, DragEventArgs e)
    {
        if (_work != null) return;
        var paths = (e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>()).Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
        await OpenAsync(paths);
    }

    /// <summary>What another program sends while this one is open (Scrinium or Finder, on the Mac). In the middle of something it cannot be taken, and that has to be said.</summary>
    public async Task ReceiveAsync(IReadOnlyList<string> paths)
    {
        if (_work == null && OwnedWindows.Count == 0) { await OpenAsync(paths); return; }
        var what = paths.Count == 1 ? "«" + Path.GetFileName(paths[0].TrimEnd('/')) + "»" : "lo que has enviado";
        await MessageWindow.AskAsync(this, "No se ha abierto " + what + ": hay algo a medias con el documento de ahora. Termínalo o cancélalo, y vuelve a enviarlo.");
    }

    public async Task OpenAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || _work != null) return;
        if (!await KeepAsync("Abrir el otro")) return;
        List<string> files;
        try { files = FilesOf(paths); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await MessageWindow.AskAsync(this, "No se pudo abrir: " + ex.Message); return; }
        if (paths.Count == 1 && ImageArchive.Is(paths[0]) && File.Exists(paths[0])) { await OpenArchiveAsync(paths[0]); return; }
        if (files.Count == 0) { await MessageWindow.AskAsync(this, "Ahí no hay ningún PDF ni imágenes que se puedan leer."); return; }
        if (files.Count > 1 && files.Any(IsPdf)) { await MessageWindow.AskAsync(this, "Se abre un PDF, o varias imágenes, pero no las dos cosas ni varios PDF a la vez."); return; }

        await DoAsync("Abriendo «" + Path.GetFileName(files[0]) + "»…", ct => OpenFilesAsync(files, null, null, ct), "No se pudo abrir");
    }

    async Task OpenArchiveAsync(string path)
    {
        var name = Path.GetFileName(path);
        await DoAsync("Descomprimiendo «" + name + "»…", async ct =>
        {
            var archive = await ImageArchive.OpenAsync(path, SystemEngine.Images, ct);
            try
            {
                if (archive.Images.Count == 0) throw new InvalidDataException("dentro no hay imágenes que se puedan leer.");
                return await OpenFilesAsync(archive.Images, archive, path, ct);
            }
            catch { if (_archive != archive) archive.Dispose(); throw; }
        }, "No se pudo abrir «" + name + "»");
    }

    async Task<string> OpenFilesAsync(IReadOnlyList<string> files, ImageArchive archive, string archivePath, CancellationToken ct)
    {
        var opened = await Task.Run(() => OcrProcess.OpenAsync(_engine, files, _settings.ForOcr(), ct, checkWords: true));
        opened.Project.Document.Blackness = Math.Clamp(_settings.Blackness, 0, 2); // Scrinium has no such setting, nor the next ones
        opened.Project.Document.Paper = Math.Clamp(_settings.Paper, 0, 2);
        opened.Project.Document.Straighten = _settings.Straighten;
        opened.Project.Document.Margins = Math.Clamp(_settings.Margins, 0, 2);
        var work = WorkPath(files);
        SavedWork recovered;
        (opened, recovered) = await RecoverAsync(opened, work, () => OcrProcess.OpenAsync(_engine, files, _settings.ForOcr(), ct, checkWords: true), ct);
        Forget();
        (_process, _files, _unsaved, _keptAt) = (opened, files, false, work);
        (_archive, _archivePath) = (archive, archivePath);
        await opened.FindDoubtsAsync(ct);
        ShowLanguages();
        FindLabels(opened.Project, recovered != null);
        OcrLog.Info($"Abierto «{Path.GetFileName(files[0])}»: {(opened.Project.IsPdf ? "PDF" : "imágenes")}, {Count(opened.Project.Pages.Count)}");
        ShowPages(recovered);
        return recovered == null ? Count(opened.Project.Pages.Count)
            : $"{Count(_items.Count(i => !i.Gone))}. Recuperado lo que hiciste el {recovered.Saved.ToLocalTime():d 'de' MMMM 'a las' H:mm}. Para empezar de cero, en «Datos del PDF».";
    }

    static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>A folder is its images; several images go in the order of their names.</summary>
    static List<string> FilesOf(IReadOnlyList<string> paths)
    {
        var files = paths.SelectMany(p => Directory.Exists(p) ? ImageFolder.Analyze(p, SystemEngine.Images).Images : (IEnumerable<string>)new[] { p })
            .Where(p => IsPdf(p) || SystemEngine.Images.Contains(Path.GetExtension(p).ToLowerInvariant())).Distinct().ToList();
        files.Sort((a, b) => ImageFolder.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
        return files;
    }

    /// <summary>Leaves the document that was open.</summary>
    void Forget()
    {
        StopView();
        var (old, archive) = (_process, _archive);
        (_archive, _archivePath) = (null, null);
        _process = null;
        _written = null;
        // Something of it may still be being drawn: it is closed when that ends
        if (old != null) _ = CloseWhenIdleAsync(old, archive);
    }

    static async Task CloseWhenIdleAsync(OcrProcess process, ImageArchive archive)
    {
        try { await process.CloseAsync().ConfigureAwait(false); }
        catch (Exception ex) { OcrLog.Warn("No se pudo cerrar el documento anterior", ex); }
        archive?.Dispose();
    }

    // ---- The whole document ----

    /// <summary>Reads every page with its settings, which also tells its turn and its type. What was done stays when it is stopped, and it goes on from there.</summary>
    async Task PrepareAllAsync()
    {
        if (_process is not { } process || _work != null) return;
        var pending = Enumerable.Range(0, _items.Count).Where(process.NeedsPreparing).ToList();
        if (pending.Count == 0) return;
        _begun = true;
        await DoAsync("Preparando el documento…", async ct =>
        {
            // A few each time, so that the page being looked at does not wait for all of them
            var done = 0;
            foreach (var pages in pending.Chunk(process.AtOnce))
            {
                Advance(pages.Length == 1 ? "Leyendo la página " + (pages[0] + 1) : $"Leyendo las páginas {pages[0] + 1} a {pages[^1] + 1}", done, pending.Count);
                try { await Task.Run(() => process.PrepareAsync(pages, ct), ct); }
                finally { foreach (var page in pages) if (!process.NeedsPreparing(page)) ShowRead(_items[page]); } // stopped halfway, some were read
                if (pages.Contains(_current)) RefreshView();
                done += pages.Length;
                _unsaved = true;
            }
            await Task.Run(() => process.FindDoubtsAsync(ct), ct);
            Guess(process);
            ShowChoices(); // it says how many pages of the type there are
            var said = Prepared(process.Project);
            OcrLog.Info(said);
            return said;
        }, "No se pudo preparar el documento");
    }

    /// <summary>What was turned has to be known for all the pages before looking at the blank ones.</summary>
    void Guess(OcrProcess process)
    {
        process.Project.GuessTurnsOfBlanks(_settings.GuessBlanks && process.Project.IsPrepared);
        foreach (var item in _items) item.Refresh(process.Project);
    }

    void OnGuessBox()
    {
        _settings.GuessBlanks = GuessBox.IsChecked == true;
        if (_process is not { } process || _work != null) return;
        var before = Enumerable.Range(0, _items.Count).Select(process.Project.TurnsOf).ToList();
        Guess(process);
        if (_reviewing) CountTurns();
        var changed = Enumerable.Range(0, _items.Count).Count(i => process.Project.TurnsOf(i) != before[i]);
        if (!process.Project.IsPrepared) return;
        Say(changed == 0 ? "No hay páginas en blanco que girar." : (changed == 1 ? "1 página en blanco " : changed + " páginas en blanco ") + (_settings.GuessBlanks ? "girada" : "devuelta") + (changed == 1 ? "" : "s") + (_settings.GuessBlanks ? " como la mayoría." : " a su posición original."));
        if (changed > 0 && !_reviewing) RefreshView();
    }

    static string Prepared(OcrProject project)
    {
        var kinds = new[] { (PageType.Text, "de texto"), (PageType.Mixed, "mixtas"), (PageType.Picture, "de imagen"), (PageType.Blank, "en blanco") }
            .Select(k => (Many: project.Pages.Count(p => p.PartOf == null && p.Type == k.Item1), Name: k.Item2)).Where(k => k.Many > 0).Select(k => k.Many + " " + (k.Many == 1 && k.Name == "mixtas" ? "mixta" : k.Name)).ToList();
        int turned = Enumerable.Range(0, project.Pages.Count).Count(project.TurnedByItself), bad = project.Pages.Count(p => p.PartOf == null && p.Problem != null);
        return "Documento preparado: " + string.Join(", ", kinds) + "." + (bad == 0 ? "" : $" {Count(bad)} sin poder leer.")
            + (project.Pages.Count(p => p.ReadBadly) is > 0 and var doubtful ? $" {Count(doubtful)} con texto dudoso." : "")
            + (turned == 0 ? "" : $" El programa ha girado {turned}: compruébal{(turned == 1 ? "a" : "as")} en «Páginas».");
    }

    /// <summary>What depends on how much of the document is prepared.</summary>
    void ShowPrepared()
    {
        bool ready = _process != null && _work == null && _languages.Count > 0;
        var pending = _process == null ? 0 : Enumerable.Range(0, _items.Count).Count(_process.NeedsPreparing);
        var prepared = _process?.Project.IsPrepared == true;
        PrepareButton.IsEnabled = ready && pending > 0;
        PrepareButton.Content = _process != null && pending == 0 ? "Preparado" : prepared ? $"Volver a leer ({pending})" : _begun ? "Seguir preparando" : "Preparar";
        PagesView.IsEnabled = _work == null && prepared;
        DocumentView.IsEnabled = _process != null && (_work == null || !_reviewing);
        TypeScope.IsEnabled = prepared;
        if (!prepared && _scope == Scope.Type) DocumentScope.IsChecked = true;
        ShowFilter();
        ShowIndex();
    }

    async Task SaveAsync()
    {
        if (_process is not { } process || _work != null) return;
        if (Enumerable.Range(0, _items.Count).All(i => process.Project.SettingsOf(i).Skip == true)) { await MessageWindow.AskAsync(this, "Has dejado fuera todas las páginas."); return; }
        var folder = Path.GetDirectoryName(Path.GetFullPath(_archivePath ?? _files[0]));
        var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Guardar el PDF nuevo", SuggestedFileName = DocumentName() + " - OCR", DefaultExtension = "pdf", ShowOverwritePrompt = true,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(folder), FileTypeChoices = new[] { new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" }, AppleUniformTypeIdentifiers = new[] { "com.adobe.pdf" }, MimeTypes = new[] { "application/pdf" } } },
        });
        if (picked?.TryGetLocalPath() is not { } target) return;
        await WriteAsync(process, target);
    }

    async Task WriteAsync(OcrProcess process, string target)
    {
        StopView();
        await DoAsync("Guardando…", async ct =>
        {
            var progress = new Progress<PageStep>(step => { if (_work != null) Advance("Preparando la página " + (step.Page + 1), step.Page, step.Total); });
            var watch = Stopwatch.StartNew();
            var made = await Task.Run(() => process.WriteAsync(target, progress, ct), ct);
            (_written, _unsaved) = (target, true); // what was read meanwhile
            foreach (var item in _items) ShowRead(item);
            long before = _files.Sum(f => new FileInfo(f).Length), after = new FileInfo(target).Length;
            OcrLog.Info($"Guardado «{Path.GetFileName(target)}»: {Count(made.Pages)}, {made.Layers} comprimidas, {made.Turned} giradas, {made.Unreadable} sin leer, {before} → {after} bytes, {watch.Elapsed.TotalSeconds:0.0} s");
            return Summary(made, before, after);
        }, "No se pudo guardar el PDF");
        RefreshView();
    }

    static string Summary(WrittenPdf made, long before, long after)
    {
        var parts = new List<string> { "Guardado: " + Count(made.Pages) };
        if (made.Layers == made.Pages) parts.Add(made.Pages == 1 ? "comprimida" : "todas comprimidas");
        else if (made.Layers > 0) parts.Add(made.Layers + (made.Layers == 1 ? " comprimida" : " comprimidas"));
        else parts.Add("sin comprimir" + (string.IsNullOrEmpty(made.NotCompressed) ? "" : " (" + made.NotCompressed + ")"));
        if (made.Turned > 0) parts.Add(made.Turned + (made.Turned == 1 ? " girada" : " giradas"));
        if (made.Unreadable > 0) parts.Add(made.Unreadable + " fuera por no poder leerse");
        parts.Add($"de {Size(before)} a {Size(after)}");
        return string.Join(", ", parts) + ".";
    }

    /// <summary>Does something with the document, one thing at a time, with its progress and its button to stop it.</summary>
    /// <param name="work">Returns what to say when it ends.</param>
    async Task DoAsync(string doing, Func<CancellationToken, Task<string>> work, string failed)
    {
        using var source = _work = new CancellationTokenSource();
        _written = null;
        Say(doing);
        Progress.IsIndeterminate = true;
        ShowState();
        string said, problem = null;
        try { said = await work(source.Token); }
        catch (OperationCanceledException) { said = "Cancelado."; }
        catch (Exception ex) { OcrLog.Current.Error(failed, ex); (said, problem) = (failed + ".", failed + ": " + ex.Message); }
        _work = null;
        Say(said);
        ShowState();
        if (_closing) { await KeepAsync(null); Close(); return; }
        if (problem != null) await MessageWindow.AskAsync(this, problem);
    }

    void Advance(string doing, int done, int total)
    {
        StatusText.Text = $"{doing} de {_items.Count}…";
        Progress.IsIndeterminate = false;
        (Progress.Maximum, Progress.Value) = (total, done);
    }

    void Say(string text)
    {
        // On macOS an empty text that is announced closes the program (Avalonia 12.1), and only when VoiceOver or the like is listening
        AutomationProperties.SetLiveSetting(StatusText, string.IsNullOrEmpty(text) ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite);
        StatusText.Text = text;
        ToolTip.SetTip(StatusText, text);
    }

    void ShowState()
    {
        bool open = _process != null, busy = _work != null;
        Welcome.IsVisible = !open;
        TurnsPanel.IsVisible = open && _reviewing;
        Work.IsVisible = open && !_reviewing;
        OpenButton.IsEnabled = !busy;
        SaveMoreButton.IsEnabled = SaveButton.IsEnabled = open && !busy && _languages.Count > 0;
        ShowPrepared();
        SettingsPanel.IsEnabled = TurnsPanel.IsEnabled = WordBar.IsEnabled = !busy;
        Progress.IsVisible = CancelButton.IsVisible = busy;
        CancelButton.IsEnabled = true;
        OpenResultButton.Content = _written?.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) == true ? "Abrir el ePub" : "Abrir el PDF";
        OpenResultButton.IsVisible = ShowResultButton.IsVisible = !busy && _written != null;
        FileText.Text = !open ? "" : _archivePath != null ? Path.GetFileName(_archivePath) + " (" + Count(_files.Count) + ")" : _files.Count == 1 ? Path.GetFileName(_files[0]) : Path.GetFileName(Path.GetDirectoryName(_files[0])) + " (" + Count(_files.Count) + ")";
        Title = open ? FileText.Text + " - " + AppInfo.Name : AppInfo.Name;
    }

    static string Count(int pages) => pages == 1 ? "1 página" : pages + " páginas";
    static string Size(long bytes) => bytes < 1_000_000 ? $"{Math.Max(1, bytes / 1000)} KB" : $"{bytes / 1_000_000.0:0.0} MB";

    async void Launch(string path)
    {
        if (path == null) return;
        var opened = Directory.Exists(path) ? await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path)) : File.Exists(path) && await Launcher.LaunchFileInfoAsync(new FileInfo(path));
        if (!opened) Say("No se pudo abrir «" + path + "».");
    }

    // ---- Window ----

    async void OnKey(object sender, KeyEventArgs e)
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers == command)
            switch (e.Key)
            {
                case Key.O: e.Handled = true; if (_work == null) await AskFilesAsync(); return;
                case Key.S: e.Handled = true; if (SaveButton.IsEnabled) await SaveAsync(); return;
                case Key.OemPlus or Key.Add: e.Handled = true; if (_reviewing) ResizeTurns(1); else ChangeZoom(1); return;
                case Key.OemMinus or Key.Subtract: e.Handled = true; if (_reviewing) ResizeTurns(-1); else ChangeZoom(-1); return;
                case Key.D0 or Key.NumPad0: e.Handled = true; if (!_reviewing) ChangeZoom(0); return;
            }
        if (_reviewing)
        {
            if (e.Key == Key.Escape) { e.Handled = true; LeaveTurns(); }
            return;
        }
        if (_framed >= 0 && e.Key == Key.Escape) { e.Handled = true; LeaveFrame(); return; }
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.PageDown or Key.PageUp && _process != null && e.Source is not TextBox)
        {
            e.Handled = true;
            Step(e.Key == Key.PageDown ? 1 : -1);
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!_closing && (_work != null || _unsaved))
        {
            e.Cancel = true;
            if (_work != null ? await MessageWindow.AskAsync(this, "Todavía hay trabajo a medias. ¿Lo dejo y cierro? Lo ya hecho se recupera al volver a abrir el documento.", "Cerrar", "Seguir aquí") != 0 : !await KeepAsync("Cerrar")) return;
            _closing = true;
            if (_work != null) _work.Cancel(); // it closes when that ends
            else Close();
            return;
        }
        _settings.Maximised = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) (_settings.Width, _settings.Height) = (Bounds.Width, Bounds.Height);
        _settings.Save();
        StopView();
        if (_archive != null) Forget(); // what is still in use goes the next time the program is opened
    }
}
