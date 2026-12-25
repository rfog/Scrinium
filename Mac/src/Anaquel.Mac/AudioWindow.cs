using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Scrinium.Ai;
using Scrinium.Audio;

namespace Anaquel.Mac;

internal sealed class AudioQueueItem : INotifyPropertyChanged
{
    private bool _selected = true;
    private bool _busy;
    private string _state = "En cola";
    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Details { get; }
    internal bool FromConfiguredFolder { get; set; }
    public bool Selected { get => _selected; set { _selected = value; Raise(nameof(Selected)); } }
    public bool Busy { get => _busy; set { _busy = value; Raise(nameof(Busy)); Raise(nameof(CanSelect)); } }
    public bool CanSelect => !Busy;
    public string State { get => _state; set { _state = value; Raise(nameof(State)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public AudioQueueItem(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        var info = new FileInfo(Path);
        Details = info.Exists ? $"{info.Length / 1048576.0:0.#} MB" : "";
    }
}

internal sealed class AudioWindow : Window
{
    private readonly string _dataDirectory;
    private readonly string _inboxDirectory;
    private readonly Func<Task<AiClientSelection>> _createAiClient;
    private readonly Func<Task<AudioSettings?>> _configure;
    private readonly Action<string, bool, bool> _mirrorGeneratedFile;
    private readonly Func<string, string?> _validateWritableFolder;
    private readonly Func<string, CancellationToken, Task<bool>> _canReadSource;
    private readonly ObservableCollection<AudioQueueItem> _items = new();
    private readonly ListBox _list = new();
    private readonly StackPanel _emptyState = new()
    {
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };
    private readonly TextBlock _info = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Text = "Cola vacía." };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.NoWrap, FontFamily = "Menlo, monospace", Height = 100, IsVisible = false };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 14, IsVisible = false };
    private readonly Button _process = new() { Content = "Procesar seleccionados" };
    private readonly Button _cancel = new() { Content = "Cancelar", IsEnabled = false };
    private AudioSettings _settings;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _folderLoadCts;
    private TaskCompletionSource<bool>? _processingCompletion;
    private bool _closeConfirmationPending;
    private bool _allowClose;

    internal bool IsBusy => _cts is not null;

    public AudioWindow(AudioSettings settings, string dataDirectory, string inboxDirectory, Func<Task<AiClientSelection>> createAiClient,
        Func<Task<AudioSettings?>> configure, Action<string, bool, bool> mirrorGeneratedFile, Func<string, string?> validateWritableFolder,
        Func<string, CancellationToken, Task<bool>> canReadSource)
    {
        _settings = settings.Copy();
        _dataDirectory = dataDirectory;
        _inboxDirectory = inboxDirectory;
        _createAiClient = createAiClient;
        _configure = configure;
        _mirrorGeneratedFile = mirrorGeneratedFile;
        _validateWritableFolder = validateWritableFolder;
        _canReadSource = canReadSource;
        Title = "Audio — Scrinium";
        Width = 980;
        Height = 560;
        MinWidth = 760;
        MinHeight = 460;
        _list.ItemsSource = _items;
        _list.Background = Avalonia.Media.Brushes.Transparent;
        _list.BorderBrush = Avalonia.Media.Brushes.Transparent;
        _items.CollectionChanged += (_, _) => UpdateEmptyState();
        _list.SelectionMode = SelectionMode.Multiple;
        DragDrop.SetAllowDrop(_list, true);
        DragDrop.AddDragOverHandler(_list, (_, e) =>
        {
            e.DragEffects = GetAudioDropPaths(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        });
        DragDrop.AddDropHandler(_list, (_, e) =>
        {
            var paths = GetAudioDropPaths(e);
            if (paths.Length == 0) return;
            e.DragEffects = DragDropEffects.Copy;
            var added = 0;
            foreach (var path in paths)
            {
                var before = _items.Count;
                AddPath(path);
                if (_items.Count > before) added++;
            }
            var duplicates = paths.Length - added;
            _status.Text = added > 0
                ? $"Añadidos {added} audio(s) desde Finder; los originales no se modifican." +
                  (duplicates > 0 ? $" {duplicates} ya estaban en la cola." : "")
                : "Esos audios ya estaban en la cola; no se añadieron duplicados.";
            e.Handled = true;
        });
        _list.ItemTemplate = new FuncDataTemplate<AudioQueueItem>((item, _) =>
        {
            if (item is null) return new TextBlock();
            var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(0, 0, 10, 0) };
            check.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(AudioQueueItem.Selected)));
            check.Bind(IsEnabledProperty, new Binding(nameof(AudioQueueItem.CanSelect)));
            var name = new TextBlock { TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.Bind(TextBlock.TextProperty, new Binding(nameof(AudioQueueItem.Name)));
            var detail = new TextBlock { Margin = new Avalonia.Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Avalonia.Media.Brushes.Gray };
            detail.Bind(TextBlock.TextProperty, new Binding(nameof(AudioQueueItem.Details)));
            var state = new TextBlock { Margin = new Avalonia.Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Avalonia.Media.Brushes.Gray };
            state.Bind(TextBlock.TextProperty, new Binding(nameof(AudioQueueItem.State)));
            var row = new DockPanel { Margin = new Avalonia.Thickness(5, 3) };
            DockPanel.SetDock(state, Dock.Right);
            DockPanel.SetDock(detail, Dock.Right);
            row.Children.Add(state);
            row.Children.Add(detail);
            row.Children.Add(check);
            row.Children.Add(name);
            return row;
        });

        var addFiles = new Button { Content = "Añadir audios…" };
        var loadFolder = new Button { Content = "Leer carpeta configurada" };
        var remove = new Button { Content = "Quitar de la cola" };
        var selectAll = new Button { Content = "Marcar todos" };
        var settingsButton = new Button { Content = "Configuración…" };
        var openInbox = new Button { Content = "Abrir Inbox" };
        addFiles.Click += async (_, _) => await AddFilesAsync();
        loadFolder.Click += async (_, _) => await LoadFolderAsync();
        remove.Click += (_, _) => RemoveSelected();
        selectAll.Click += (_, _) => ToggleAll();
        settingsButton.Click += async (_, _) => await OpenSettingsAsync();
        openInbox.Click += (_, _) => OpenInbox();
        _process.Click += async (_, _) => await ProcessSelectedAsync();
        _cancel.Click += (_, _) => { _cts?.Cancel(); _cancel.IsEnabled = false; AppendLog("Cancelando… los originales se conservan."); };
        Closing += OnClosing;
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Meta || e.Key != Key.W) return;
            e.Handled = true;
            Close();
        };

        _emptyState.Children.Add(new TextBlock
        {
            Text = "♫",
            FontSize = 34,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Avalonia.Media.Brushes.Gray,
        });
        _emptyState.Children.Add(new TextBlock
        {
            Text = "La cola está vacía",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        _emptyState.Children.Add(new TextBlock
        {
            Text = "Añade audios arriba o arrástralos aquí. Los originales se conservan intactos.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            MaxWidth = 420,
            Opacity = 0.7,
        });
        UpdateEmptyState();

        var panel = new DockPanel { Margin = new Avalonia.Thickness(18) };
        var top = new StackPanel { Spacing = 9 };
        _info.Opacity = 0.75;
        top.Children.Add(_info);
        MacIcons.WithIcon(addFiles, "FileMusicOutline");
        MacIcons.WithIcon(loadFolder, "FolderDownloadOutline");
        MacIcons.WithIcon(remove, "PlaylistRemove");
        MacIcons.WithIcon(selectAll, "CheckAll");
        MacIcons.WithIcon(_process, "Play");
        MacIcons.WithIcon(_cancel, "StopCircleOutline");
        MacIcons.WithIcon(settingsButton, "Cog");
        MacIcons.WithIcon(openInbox, "Inbox");
        _process.Classes.Add("accent");
        var queueActions = MacIcons.Row(addFiles, loadFolder, MacIcons.Separator(), remove, selectAll);
        var processActions = MacIcons.Row(_process, _cancel, MacIcons.Separator(), settingsButton, openInbox);
        var actions = new StackPanel { Spacing = 5 };
        actions.Children.Add(queueActions);
        actions.Children.Add(processActions);
        top.Children.Add(actions);
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        var bottom = new StackPanel { Spacing = 5, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        bottom.Children.Add(_status);
        bottom.Children.Add(_progress);
        bottom.Children.Add(_log);
        DockPanel.SetDock(bottom, Dock.Bottom);
        panel.Children.Add(bottom);
        var listHost = new Grid();
        listHost.Children.Add(_list);
        listHost.Children.Add(_emptyState);
        panel.Children.Add(listHost);
        Content = panel;
        Closed += (_, _) =>
        {
            _folderLoadCts?.Cancel();
            _cts?.Cancel();
        };
        _ = LoadFolderAsync();
    }

    private async Task LoadFolderAsync()
    {
        var request = new CancellationTokenSource();
        var previous = _folderLoadCts;
        _folderLoadCts = request;
        previous?.Cancel();
        var folder = _settings.InputFolder;
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                if (!IsCurrentFolderLoad(request)) return;
                var noAvailableFiles = new HashSet<string>(PathSemantics.Comparer);
                foreach (var stale in _items.Where(item => AudioQueueFolderPolicy.IsStale(item.Path, item.FromConfiguredFolder, item.Busy,
                             noAvailableFiles)).ToArray())
                    _items.Remove(stale);
                RefreshQueueStatus();
                _info.Text = "Elige una carpeta de audio en Configuración, o añade archivos manualmente. La carpeta de origen se conserva intacta.";
                return;
            }

            _info.Text = $"Leyendo audios de {folder}…";
            var files = await Task.Run(() => ReadAudioFiles(folder, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (!IsCurrentFolderLoad(request)) return;
            var available = new HashSet<string>(files.Select(Path.GetFullPath), PathSemantics.Comparer);
            foreach (var stale in _items.Where(item => AudioQueueFolderPolicy.IsStale(item.Path, item.FromConfiguredFolder, item.Busy, available)).ToArray())
                _items.Remove(stale);
            RefreshQueueStatus();
            foreach (var path in files) AddPath(path, fromConfiguredFolder: true);
            _info.Text = files.Length == 0
                ? $"No hay archivos de audio en {folder}. Añade archivos manualmente o cambia la carpeta de entrada."
                : $"Entrada: {folder} — {files.Length} archivo(s) de audio. Solo lectura; los resultados se guardan en el Inbox.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException)
        {
            if (IsCurrentFolderLoad(request))
                _info.Text = $"No se pudo leer la carpeta de audio «{folder}»: {ex.Message} Puedes añadir archivos manualmente o elegir otra carpeta.";
        }
        finally
        {
            if (IsCurrentFolderLoad(request)) _folderLoadCts = null;
            request.Dispose();
        }
    }

    private bool IsCurrentFolderLoad(CancellationTokenSource request) =>
        ReferenceEquals(_folderLoadCts, request) && !request.IsCancellationRequested;

    private static string[] ReadAudioFiles(string folder, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (AudioFileTypes.IsAudio(path)) files.Add(path);
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        cancellationToken.ThrowIfCancellationRequested();
        return files.ToArray();
    }

    private async Task AddFilesAsync()
    {
        var types = new FilePickerFileType("Audio") { Patterns = new[] { "*.m4a", "*.mp3", "*.wav", "*.flac", "*.ogg", "*.opus", "*.aac", "*.wma", "*.mp4", "*.m4b", "*.aiff", "*.aif", "*.amr" } };
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, FileTypeFilter = new[] { types } });
        foreach (var path in MacStorageItemPaths.GetLocalPathsAndDispose(files))
            if (AudioFileTypes.IsAudio(path)) AddPath(path);
    }

    private void AddPath(string path, bool fromConfiguredFolder = false)
    {
        if (!File.Exists(path) || !AudioFileTypes.IsAudio(path)) return;
        var fullPath = Path.GetFullPath(path);
        var existing = _items.FirstOrDefault(item => PathSemantics.PathsEqual(item.Path, fullPath));
        if (existing is not null)
        {
            if (fromConfiguredFolder) existing.FromConfiguredFolder = true;
            return;
        }
        _items.Add(new AudioQueueItem(fullPath) { FromConfiguredFolder = fromConfiguredFolder });
        RefreshQueueStatus();
    }

    private static string[] GetAudioDropPaths(DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return Array.Empty<string>();
        return FilterAudioDropPaths(MacStorageItemPaths.GetLocalPathsAndDispose(e.DataTransfer.TryGetFiles()));
    }

    internal static string[] FilterAudioDropPaths(IEnumerable<string?> candidates) => candidates
        .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path) && AudioFileTypes.IsAudio(path))
        .Cast<string>()
        .Distinct(PathSemantics.Comparer)
        .ToArray();

    private void RemoveSelected()
    {
        foreach (var item in _list.SelectedItems?.Cast<AudioQueueItem>().Where(item => !item.Busy).ToArray() ?? Array.Empty<AudioQueueItem>()) _items.Remove(item);
        RefreshQueueStatus();
    }

    private void RefreshQueueStatus()
    {
        if (_cts is not null) return;
        _status.Text = _items.Count == 0
            ? "Cola vacía."
            : _items.Count == 1 ? "1 audio en cola." : $"{_items.Count} audios en cola.";
    }

    private void UpdateEmptyState() => _emptyState.IsVisible = _items.Count == 0;

    private void ToggleAll()
    {
        var shouldSelect = _items.Any(item => !item.Selected);
        foreach (var item in _items.Where(item => !item.Busy)) item.Selected = shouldSelect;
    }

    private async Task OpenSettingsAsync()
    {
        var updated = await _configure();
        if (updated is null) return;
        _settings = updated.Copy();
        await LoadFolderAsync();
    }

    private async Task ProcessSelectedAsync()
    {
        if (_cts is not null || !_process.IsEnabled) return;
        var chosen = _items.Where(item => item.Selected && !item.Busy).ToList();
        if (chosen.Count == 0) { _status.Text = "Marca primero uno o más audios."; return; }
        _process.IsEnabled = false;
        _status.Text = "Comprobando permisos de lectura de los audios…";
        HashSet<string> readablePaths;
        try
        {
            readablePaths = await AudioQueueFolderPolicy.FilterReadablePathsAsync(chosen.Select(item => item.Path), _canReadSource, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _process.IsEnabled = true;
            _status.Text = "No se pudieron comprobar los permisos de lectura de audio: " + ex.Message;
            return;
        }
        var denied = chosen.Where(item => !readablePaths.Contains(item.Path)).ToArray();
        foreach (var item in denied) item.State = "Omitido: lectura cloud sin permiso";
        chosen = chosen.Where(item => readablePaths.Contains(item.Path)).ToList();
        if (chosen.Count == 0)
        {
            _process.IsEnabled = true;
            _status.Text = $"No se procesó ningún audio: {denied.Length} archivo(s) sin permiso de lectura cloud.";
            return;
        }
        var tools = AudioTools.Locate(_dataDirectory, _settings.ToolsFolder, _settings.WhisperModelFile);
        var problems = new List<string>();
        if (!_settings.CleanNoise && !_settings.Transcribe && !_settings.Summarize) problems.Add("Activa al menos un paso de audio en Configuración.");
        if (tools.Ffmpeg is null) problems.Add("No se encuentra ffmpeg.");
        if (_settings.CleanNoise && tools.DeepFilter is null) problems.Add("No se encuentra deep-filter.");
        if ((_settings.Transcribe || _settings.Summarize) && !tools.ModelExists) problems.Add("Falta el modelo Whisper: " + tools.ModelPath);
        if (problems.Count > 0) { _process.IsEnabled = true; _status.Text = string.Join(" ", problems); return; }

        AiClientSelection? summary = null;
        if (_settings.Summarize)
        {
            try { summary = await _createAiClient(); }
            catch (Exception ex) { _process.IsEnabled = true; _status.Text = "No se pudo preparar el proveedor de IA: " + ex.Message; return; }
        }

        if (await new AudioProcessConfirmationDialog(chosen.Count).ShowDialog<bool>(this) != true)
        {
            _process.IsEnabled = true;
            _status.Text = "Procesamiento cancelado; los originales se conservan.";
            return;
        }

        _cts = new CancellationTokenSource();
        _processingCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _process.IsEnabled = false;
        _cancel.IsEnabled = true;
        _progress.IsVisible = true;
        foreach (var item in chosen) { item.State = "En cola"; item.Busy = true; }
        var succeeded = 0;
        var failed = 0;
        var cancelled = 0;
        var skippedForCloud = denied.Length;
        try
        {
            for (var i = 0; i < chosen.Count; i++)
            {
                var item = chosen[i];
                if (_cts.IsCancellationRequested) { item.State = "Cancelado"; item.Busy = false; cancelled++; continue; }
                try
                {
                    if (!await _canReadSource(item.Path, _cts.Token))
                    {
                        item.State = "Omitido: lectura cloud sin permiso";
                        skippedForCloud++;
                        AppendLog("Omitido: el archivo cloud no tiene permiso de lectura.");
                        continue;
                    }
                    item.State = "Procesando…";
                    _progress.Value = 0;
                    AppendLog("— " + item.Name);
                    await RunOneAsync(item, tools, summary, _cts.Token);
                    item.State = "Hecho";
                    item.Selected = false;
                    succeeded++;
                }
                catch (OperationCanceledException) { item.State = "Cancelado"; cancelled++; AppendLog("Cancelado; el original se conserva."); }
                catch (Exception ex) { item.State = "Falló"; failed++; AppendLog("Error: " + ex.Message + "; el original se conserva."); }
                finally { item.Busy = false; }
            }
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _process.IsEnabled = true;
            _cancel.IsEnabled = false;
            _progress.Value = 0;
            _progress.IsVisible = false;
            _status.Text = $"Terminado: {succeeded} correcto(s), {failed} con error, {cancelled} cancelado(s), {skippedForCloud} omitido(s) sin permiso cloud. Los originales solo se envían a la Papelera tras completar el procesamiento; consulta el registro si macOS no pudo mover alguno.";
            _processingCompletion?.TrySetResult(true);
            _processingCompletion = null;
            if (succeeded > 0)
            {
                var notificationError = await MacNotificationService.ShowAsync("Scrinium", "Audio completado",
                    $"{succeeded} archivo(s) terminado(s); {failed} con error; {cancelled} cancelado(s); {skippedForCloud} omitido(s) por permisos cloud.");
                if (notificationError is not null)
                {
                    AppendLog("No se pudo mostrar la notificación de macOS: " + notificationError);
                    _status.Text += " La notificación no se pudo mostrar; consulta el registro.";
                }
            }
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_cts is null || _allowClose) return;
        e.Cancel = true;
        if (_closeConfirmationPending) return;
        _closeConfirmationPending = true;
        try
        {
            if (await new AudioCloseConfirmationDialog().ShowDialog<bool>(this) != true) return;
            var completion = _processingCompletion?.Task;
            _cts?.Cancel();
            _cancel.IsEnabled = false;
            _status.Text = "Cancelando el audio antes de cerrar… los originales se conservan.";
            if (completion is not null) await completion;
            Dispatcher.UIThread.Post(() =>
            {
                _allowClose = true;
                Close();
            });
        }
        finally { _closeConfirmationPending = false; }
    }

    internal async Task StopForApplicationExitAsync()
    {
        _allowClose = true;
        if (_cts is not null)
        {
            var completion = _processingCompletion?.Task;
            _cts.Cancel();
            _cancel.IsEnabled = false;
            _status.Text = "Cancelando el audio antes de salir… los originales se conservan.";
            if (completion is not null) await completion;
        }
        if (IsVisible) Close();
    }

    private async Task RunOneAsync(AudioQueueItem item, AudioTools tools, AiClientSelection? summary, CancellationToken ct)
    {
        Directory.CreateDirectory(_inboxDirectory);
        // The number goes in the names of the results (the incoming audio keeps its name); the log says it, as Windows shows the renamed audio
        long? sequence = _settings.CleanNoise && !string.IsNullOrWhiteSpace(_settings.ProcessedFolder)
            ? await Task.Run(() => Scrinium.Audio.AudioNumbering.HighestNumber(_settings.ProcessedFolder, ct), ct) + 1
            : null;
        var outputName = Scrinium.Audio.AudioNumbering.GetOutputBaseName(item.Path, sequence);
        AppendLog(outputName == Path.GetFileNameWithoutExtension(item.Path)
            ? "Los resultados se guardarán como «" + outputName + "»."
            : $"Número {sequence}: los resultados se guardarán como «{outputName}».");
        var job = new AudioJobOptions
        {
            InputPath = item.Path,
            TempRoot = Path.Combine(_dataDirectory, "Temp"),
            Tools = tools,
            CleanNoise = _settings.CleanNoise,
            Transcribe = _settings.Transcribe,
            UseWhisperGpu = _settings.UseWhisperGpu,
            Summarize = _settings.Summarize,
            OutputSequenceNumber = sequence,
            OutputFolder = _inboxDirectory,
            Language = _settings.Language,
            SummaryLanguage = summary?.Language ?? _settings.Language,
            Llm = summary?.Client,
            LlmModel = summary?.Model ?? "",
            Temperature = summary?.Temperature ?? 0.2,
            SummaryPrompt = _settings.SummaryPrompt,
            OutputWritten = path =>
            {
                var isAudio = string.Equals(Path.GetExtension(path), ".m4a", StringComparison.OrdinalIgnoreCase);
                if (isAudio)
                {
                    if (!string.IsNullOrWhiteSpace(_settings.ProcessedFolder)) CopyUnique(path, _settings.ProcessedFolder);
                }
                _mirrorGeneratedFile(path, isAudio,
                    AudioCachePolicy.ShouldMirrorToConfiguredCache(isAudio, _settings.CacheCleanAudio));
            },
        };
        var progress = new Progress<AudioProgress>(value =>
        {
            _status.Text = item.Name + " — " + value.Step + $" ({value.StepNumber}/{value.StepCount})";
            _progress.Value = value.StepCount == 0 ? 0 : Math.Clamp((Math.Max(0, value.StepNumber - 1) + (value.Fraction ?? 0)) / value.StepCount, 0, 1);
        });
        var result = await Task.Run(() => AudioPipeline.RunAsync(job, progress, AppendLog, ct), ct);
        if (summary?.UsedFallback == true)
            AppendLog($"El modelo de tarea falló; el resumen usó el modelo predeterminado {summary.Client.DisplayName} ({summary.ActiveModel}).");
        AppendLog("Terminado: " + result.Outputs.Count + " resultado(s) en Inbox.");
        ct.ThrowIfCancellationRequested();
        if (!await _canReadSource(item.Path, ct))
        {
            AppendLog("El original se conserva: el permiso cloud dejó de estar disponible al terminar el procesamiento.");
            return;
        }
        try
        {
            await InboxTrashService.TrashAudioSourcesAsync(new[] { item.Path });
            OwnChanges.Changed(item.Path);
            AppendLog("Original movido a la Papelera de Finder.");
        }
        catch (Exception ex)
        {
            AppendLog("El procesamiento terminó, pero el original se conserva porque no se pudo mover a la Papelera: " + ex.Message);
        }
    }

    private void CopyUnique(string source, string destinationFolder)
    {
        try
        {
            var error = _validateWritableFolder(destinationFolder);
            if (error is not null)
            {
                AppendLog("Copia secundaria omitida: " + error);
                return;
            }
            Directory.CreateDirectory(destinationFolder);
            error = _validateWritableFolder(destinationFolder);
            if (error is not null)
            {
                AppendLog("Copia secundaria omitida: " + error);
                return;
            }
            var name = Path.GetFileName(source);
            var extension = Path.GetExtension(name);
            var stem = Path.GetFileNameWithoutExtension(name);
            for (var index = 1; index < 10000; index++)
            {
                var target = Path.Combine(destinationFolder, stem + (index == 1 ? "" : $" ({index})") + extension);
                try { File.Copy(source, target, overwrite: false); OwnChanges.Changed(target); return; }
                catch (IOException) when (File.Exists(target)) { }
            }
            throw new IOException("No se pudo guardar una copia única del audio limpio.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog("No se pudo guardar la copia secundaria del audio limpio: " + ex.Message);
        }
    }

    private void AppendLog(string message) => Dispatcher.UIThread.Post(() =>
    {
        _log.IsVisible = true;
        _log.Text += DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine;
        _log.CaretIndex = _log.Text?.Length ?? 0;
    });

    private void OpenInbox()
    {
        Directory.CreateDirectory(_inboxDirectory);
        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add(_inboxDirectory);
        Process.Start(start);
    }
}

internal sealed class AudioCloseConfirmationDialog : Window
{
    public AudioCloseConfirmationDialog()
    {
        Title = "Audio en curso";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        MinWidth = 420;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "Hay audios en proceso. Si cancelas y cierras ahora, los originales se conservarán y se detendrá el trabajo pendiente.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var keepOpen = new Button { Content = "Seguir procesando", MinWidth = 120 };
        var cancelAndClose = new Button { Content = "Cancelar y cerrar", MinWidth = 120 };
        keepOpen.Click += (_, _) => Close(false);
        cancelAndClose.Click += (_, _) => Close(true);
        buttons.Children.Add(keepOpen);
        buttons.Children.Add(cancelAndClose);
        panel.Children.Add(buttons);
        Content = panel;
    }
}

internal sealed class AudioProcessConfirmationDialog : Window
{
    public AudioProcessConfirmationDialog(int count)
    {
        Title = "Procesar audio";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        MinWidth = 440;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Se procesarán {count} audio(s). Los resultados se guardarán en el Inbox. Cuando todos los pasos de un audio terminen correctamente, su original se moverá a la Papelera de Finder; si falla o se cancela, se conservará.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Puedes recuperar los originales desde la Papelera de Finder.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var process = new Button { Content = "Procesar seleccionados", IsDefault = true };
        cancel.Click += (_, _) => Close(false);
        process.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(process);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
