using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Scrinium.Audio;

namespace Anaquel.Mac;

internal sealed class AudioSettingsDialog : Window
{
    private readonly string _dataDirectory;
    private readonly string[] _readOnlyRoots;
    private readonly TextBox _input = new();
    private readonly TextBox _processed = new();
    private readonly TextBox _tools = new();
    private readonly TextBox _model = new() { MinWidth = 260 };
    private readonly TextBox _language = new() { MinWidth = 100 };
    private readonly CheckBox _clean = new() { Content = "Reducir ruido y guardar audio limpio (.m4a)" };
    private readonly CheckBox _transcribe = new() { Content = "Transcribir con Whisper y guardar .txt" };
    private readonly CheckBox _whisperGpu = new() { Content = "Priorizar CoreML/Metal para Whisper (si falla, reintenta en CPU)" };
    private readonly CheckBox _summarize = new() { Content = "Crear resumen con el modelo de IA configurado y guardar .md" };
    private readonly CheckBox _cacheClean = new() { Content = "Copiar el audio limpio a la caché" };
    private readonly CheckBox _transcribeNotes = new() { Content = "Transcribir las notas de audio grabadas en Scrinium (.md junto al audio)" };
    private readonly CheckBox _summarizeNotes = new() { Content = "… y poner también un resumen de la IA antes del texto" };
    private readonly TextBox _prompt = new() { AcceptsReturn = true, MinHeight = 100, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _toolsStatus = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _status = new();
    private readonly AudioSettings _settings;

    public AudioSettingsDialog(AudioSettings settings, string dataDirectory, IEnumerable<string> readOnlyRoots)
    {
        _settings = settings.Copy();
        _dataDirectory = dataDirectory;
        _readOnlyRoots = readOnlyRoots.ToArray();
        Title = "Configuración de audio";
        Width = 680;
        Height = 620;
        MinWidth = 560;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _input.Text = _settings.InputFolder;
        _processed.Text = _settings.ProcessedFolder;
        _tools.Text = _settings.ToolsFolder;
        _model.Text = _settings.WhisperModelFile;
        _language.Text = _settings.Language;
        _clean.IsChecked = _settings.CleanNoise;
        _transcribe.IsChecked = _settings.Transcribe;
        _whisperGpu.IsChecked = _settings.UseWhisperGpu;
        _summarize.IsChecked = _settings.Summarize;
        _transcribeNotes.IsChecked = _settings.TranscribeNotes;
        _summarizeNotes.IsChecked = _settings.SummarizeNotes;
        _cacheClean.IsChecked = _settings.CacheCleanAudio;
        _prompt.Text = string.IsNullOrWhiteSpace(_settings.SummaryPrompt) ? SummaryService.DefaultPrompt : _settings.SummaryPrompt;

        // Tabs, as the audio settings of Anaquel for Windows
        var process = MacDialogLayout.Page();
        process.Children.Add(MacDialogLayout.Heading("Carpeta de entrada", top: false));
        process.Children.Add(MacDialogLayout.Note("Se lee; los originales no se alteran."));
        process.Children.Add(FolderRow(_input, "Elegir…"));
        process.Children.Add(MacDialogLayout.Heading("Qué hacer con cada audio"));
        foreach (var box in new[] { _clean, _transcribe, _whisperGpu, _summarize, _cacheClean }) process.Children.Add(box);
        process.Children.Add(MacDialogLayout.Heading("Notas de audio grabadas en Scrinium"));
        process.Children.Add(_transcribeNotes);
        process.Children.Add(_summarizeNotes);
        process.Children.Add(MacDialogLayout.Heading("Whisper"));
        _language.MinWidth = 0;
        _language.Width = 100;
        _model.MinWidth = 0;
        process.Children.Add(MacDialogLayout.Labeled("Idioma (es, en, fr…)", _language, 160));
        var chooseModel = new Button { Content = "Buscar modelo…" };
        chooseModel.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Selecciona un modelo Whisper GGML",
                FileTypeFilter = new[] { new FilePickerFileType("Modelo Whisper") { Patterns = new[] { "*.bin" } } },
            });
            _model.Text = MacStorageItemPaths.GetLocalPathsAndDispose(files).FirstOrDefault() ?? _model.Text;
            UpdateToolsStatus();
        };
        process.Children.Add(MacDialogLayout.Note("Modelo: nombre de archivo o ruta."));
        process.Children.Add(MacDialogLayout.Fill(_model, chooseModel));

        var tools = MacDialogLayout.Page();
        tools.Children.Add(MacDialogLayout.Heading("Carpeta de herramientas", top: false));
        tools.Children.Add(MacDialogLayout.Note("Opcional: ffmpeg, deep-filter y la carpeta models/."));
        tools.Children.Add(FolderRow(_tools, "Elegir…"));
        tools.Children.Add(_toolsStatus);
        var check = new Button { Content = "Comprobar herramientas" };
        check.Click += async (_, _) => await CheckToolsAsync();
        var install = new Button { Content = "Instalar herramientas de audio…" };
        install.Click += async (_, _) => await InstallToolsAsync();
        tools.Children.Add(MacIcons.Row(MacIcons.WithIcon(check, "FileCheckOutline"), MacIcons.WithIcon(install, "Download")));

        var summary = MacDialogLayout.Page();
        summary.Children.Add(MacDialogLayout.Heading("Biblioteca de audio procesado", top: false));
        summary.Children.Add(MacDialogLayout.Note("Opcional: numeración y copia de los resultados limpios."));
        summary.Children.Add(FolderRow(_processed, "Elegir…"));
        summary.Children.Add(MacDialogLayout.Heading("Instrucciones del resumen"));
        summary.Children.Add(MacDialogLayout.Note("Usa {idioma}, {origen} y {texto}."));
        _prompt.MinHeight = 180;
        summary.Children.Add(_prompt);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        MacDialogLayout.Tabbed(this, new[] { ("Proceso", process), ("Herramientas", tools), ("Resumen y biblioteca", summary) }, buttons, _status);
        UpdateToolsStatus();
    }

    private Grid FolderRow(TextBox box, string label)
    {
        var pick = new Button { Content = label };
        pick.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            box.Text = MacStorageItemPaths.GetLocalPathsAndDispose(folders).FirstOrDefault() ?? box.Text;
        };
        return MacDialogLayout.Fill(box, pick);
    }

    private void UpdateToolsStatus()
    {
        var tools = AudioTools.Locate(_dataDirectory, _tools.Text?.Trim() ?? "", _model.Text?.Trim() ?? "");
        _toolsStatus.Text = $"{Mark(tools.Ffmpeg is not null)} ffmpeg: {tools.Ffmpeg ?? "no encontrado"}\n" +
                            $"{Mark(tools.DeepFilter is not null)} deep-filter: {tools.DeepFilter ?? "no encontrado (opcional salvo que actives reducción de ruido)"}\n" +
                            $"{Mark(tools.ModelExists)} Whisper: {(tools.ModelExists ? tools.ModelPath : "falta: " + tools.ModelPath)}";
    }

    private async Task CheckToolsAsync()
    {
        var tools = AudioTools.Locate(_dataDirectory, _tools.Text?.Trim() ?? "", _model.Text?.Trim() ?? "");
        _toolsStatus.Text = "Comprobando ffmpeg y el acceso al modelo…";
        var ffmpegStatus = await CheckFfmpegAsync(tools.Ffmpeg);
        var modelStatus = CheckModelFile(tools.ModelPath);
        var deepFilterStatus = tools.DeepFilter is null
            ? "no encontrado (necesario si activas reducción de ruido)"
            : tools.DeepFilter;
        _toolsStatus.Text = $"{ffmpegStatus}\n" +
                            $"{Mark(tools.DeepFilter is not null)} deep-filter: {deepFilterStatus}\n" +
                            $"{modelStatus}";
    }

    private async Task InstallToolsAsync()
    {
        if (!OperatingSystem.IsMacOS())
        {
            _toolsStatus.Text = "El instalador incluido requiere macOS con Apple Silicon.";
            return;
        }

        var model = Path.GetFileName((_model.Text ?? "").Trim());
        if (!model.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase) || !model.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || model.Contains("..", StringComparison.Ordinal))
        {
            _toolsStatus.Text = "Indica un nombre de modelo GGML .bin para instalarlo.";
            return;
        }

        var toolsDirectory = string.IsNullOrWhiteSpace(_tools.Text)
            ? AudioTools.DefaultToolsFolder(_dataDirectory)
            : Path.GetFullPath(_tools.Text.Trim());
        var folderError = MacWritableFolderPolicy.Validate(toolsDirectory, _readOnlyRoots);
        if (folderError is not null) { _toolsStatus.Text = folderError; return; }
        var confirm = new Window
        {
            Title = "Instalar herramientas de audio",
            Width = 510,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var content = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(22) };
        content.Children.Add(new TextBlock
        {
            Text = $"Scrinium descargará deep-filter y el modelo {model} (hasta unos 1,6 GB) en:\n{toolsDirectory}\n\nSe abrirá Terminal para mostrar el progreso. ffmpeg no se instala; si falta, el instalador indicará cómo añadirlo con Homebrew o MacPorts.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var proceed = new Button { Content = "Abrir Terminal" };
        cancel.Click += (_, _) => confirm.Close(false);
        proceed.Click += (_, _) => confirm.Close(true);
        actions.Children.Add(cancel);
        actions.Children.Add(proceed);
        content.Children.Add(actions);
        confirm.Content = content;

        if (await confirm.ShowDialog<bool>(this))
        {
            _tools.Text = toolsDirectory;
            _model.Text = model;
            _toolsStatus.Text = await MacAudioInstallerService.LaunchInTerminalAsync(toolsDirectory, model);
        }
    }

    private static async Task<string> CheckFfmpegAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "○ ffmpeg: no encontrado";
        string? version = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var exitCode = await ProcessRunner.RunAsync(path, new[] { "-version" }, line => version ??= line, timeout.Token);
            return exitCode == 0
                ? $"✓ ffmpeg: ejecutable ({version ?? path})"
                : $"○ ffmpeg: terminó con código {exitCode} ({path})";
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return $"○ ffmpeg: no respondió en 10 segundos ({path})";
        }
        catch (Exception ex)
        {
            return $"○ ffmpeg: no se pudo ejecutar ({path}): {ex.Message}";
        }
    }

    private static string CheckModelFile(string path)
    {
        if (!File.Exists(path)) return "○ Whisper: falta el modelo GGML: " + path;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length == 0) return "○ Whisper: el archivo del modelo está vacío: " + path;
            return $"✓ Whisper: archivo legible ({stream.Length / 1048576.0:0.#} MB); se validará el formato al procesar";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"○ Whisper: no se puede leer el modelo ({path}): {ex.Message}";
        }
    }

    private static string Mark(bool value) => value ? "✓" : "○";

    private void Save()
    {
        var processedError = MacWritableFolderPolicy.ValidateOutput(_processed.Text?.Trim());
        if (processedError is not null) { _status.Text = processedError; return; }
        var toolsError = MacWritableFolderPolicy.Validate(_tools.Text?.Trim(), _readOnlyRoots);
        if (toolsError is not null) { _status.Text = toolsError; return; }
        _settings.InputFolder = _input.Text?.Trim() ?? "";
        _settings.ProcessedFolder = _processed.Text?.Trim() ?? "";
        _settings.ToolsFolder = _tools.Text?.Trim() ?? "";
        _settings.WhisperModelFile = string.IsNullOrWhiteSpace(_model.Text) ? "ggml-large-v3-turbo.bin" : _model.Text.Trim();
        _settings.Language = string.IsNullOrWhiteSpace(_language.Text) ? "es" : _language.Text.Trim();
        _settings.CleanNoise = _clean.IsChecked == true;
        _settings.Transcribe = _transcribe.IsChecked == true;
        _settings.UseWhisperGpu = _whisperGpu.IsChecked == true;
        _settings.Summarize = _summarize.IsChecked == true;
        _settings.TranscribeNotes = _transcribeNotes.IsChecked == true;
        _settings.SummarizeNotes = _summarizeNotes.IsChecked == true;
        _settings.CacheCleanAudio = _cacheClean.IsChecked == true;
        var prompt = _prompt.Text?.Trim() ?? "";
        _settings.SummaryPrompt = prompt == SummaryService.DefaultPrompt.Trim() ? "" : _prompt.Text ?? "";
        Close(_settings);
    }
}
