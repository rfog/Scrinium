using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Scrinium.Ai;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal sealed record AiSettingsSelection(string Provider, string Endpoint, string Model, Dictionary<string, string> TaskModels,
    Dictionary<string, string> ProviderModels, List<string> LocalModels, List<string> ExtraModels,
    double Temperature, string Language, string SummaryPrompt, string TranslationPrompt, string SummaryDirectory, string? NewSecret, bool RemoveSecret, bool LmStudioNativeApi, bool AskBeforeFallback);
internal sealed record AiClientSelection(ILlmClient Client, string Model, double Temperature, string Language)
{
    public string ActiveModel => Client is Scrinium.Ai.IActiveLlmClient active ? active.ActiveModel : Model;
    public bool UsedFallback => Client is Scrinium.Ai.IActiveLlmClient active && active.UsedFallback;
}

internal sealed class AiSettingsDialog : Window
{
    private static readonly string[] ProviderLabels = { "LM Studio", "Gemini", "Claude" };
    private readonly ComboBox _provider = new() { };
    private readonly TextBox _endpoint = new() { PlaceholderText = "http://localhost:1234" };
    private readonly TextBox _model = new() { PlaceholderText = "nombre-del-modelo" };
    private readonly TextBox _secret = new() { PasswordChar = '●' };
    private readonly TextBox _summaryModel = new() { PlaceholderText = "Proveedor|modelo (vacío = predeterminado)" };
    private readonly TextBox _translateModel = new() { PlaceholderText = "Proveedor|modelo (vacío = predeterminado)" };
    private readonly TextBox _askModel = new() { PlaceholderText = "Proveedor|modelo (vacío = predeterminado)" };
    private readonly TextBox _projectsModel = new() { PlaceholderText = "Proveedor|modelo (vacío = predeterminado)" };
    private readonly TextBox _handwritingModel = new() { PlaceholderText = "Proveedor|modelo (vacío = Gemini o Claude, el que tenga clave)" };
    private readonly TextBox _temperature = new() { Width = 100, Text = "0.2" };
    private readonly TextBox _language = new() { Text = "español" };
    private readonly TextBox _summaryPrompt = new() { MinHeight = 130, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBox _translationPrompt = new() { MinHeight = 130, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBox _summaryDirectory = new() { IsReadOnly = true, PlaceholderText = "Vacío: Inbox local" };
    private readonly ListBox _models = new() { MaxHeight = 150 };
    private readonly TextBox _extraModels = new() { MinHeight = 72, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        PlaceholderText = "Un modelo por línea (Proveedor|modelo)" };
    private readonly TextBlock _endpointLabel = new() { Text = "URL de servidor compatible con OpenAI" };
    private readonly Button _detectLmStudio = new() { Content = "Detectar servidor LM Studio" };
    private readonly TextBlock _secretLabel = new();
    private readonly TextBlock _secretStatus = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.75 };
    private readonly CheckBox _removeSecret = new() { Content = "Quitar la clave guardada del Llavero" };
    private readonly CheckBox _askBeforeFallback = new()
    {
        Content = new TextBlock { Text = "Si el modelo de una tarea falla, preguntar antes de usar el predeterminado", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
    };
    private readonly CheckBox _lmStudioNativeApi = new()
    {
        Content = "LM Studio: usar su API propia (aplica el razonamiento de cada tarea y avisa si una respuesta se corta)",
    };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly IReadOnlyDictionary<string, string?> _storedSecrets;
    private readonly IReadOnlyDictionary<string, string> _storedTaskModels = new Dictionary<string, string>();
    private readonly Dictionary<string, string> _providerModels;
    private string _lastProvider;
    private readonly List<string> _localModelCache;
    private CancellationTokenSource? _modelListCts;
    private CancellationTokenSource? _taskModelsCts;
    private readonly List<ComboBox> _taskModelPickers = new();

    public AiSettingsDialog(string provider, string endpoint, string model, IReadOnlyDictionary<string, string?> storedSecrets,
        IReadOnlyDictionary<string, string>? taskModels = null, double temperature = 0.2, string language = "español",
        string? summaryPrompt = null, string? translationPrompt = null, string? summaryDirectory = null,
        IReadOnlyList<string>? localModels = null, IReadOnlyList<string>? extraModels = null,
        IReadOnlyDictionary<string, string>? providerModels = null, bool lmStudioNativeApi = true, bool askBeforeFallback = true)
    {
        _storedSecrets = storedSecrets;
        _storedTaskModels = taskModels ?? new Dictionary<string, string>();
        _providerModels = new Dictionary<string, string>(providerModels ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        _providerModels[provider] = model;
        _lastProvider = provider;
        _localModelCache = NormalizeModels(localModels);
        _extraModels.Text = string.Join("\n", NormalizeModels(extraModels));
        Title = "Configuración de IA";
        Width = 680;
        Height = 660;
        MinWidth = 560;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _provider.ItemsSource = ProviderLabels;
        _provider.SelectedItem = LabelFor(provider);
        _endpoint.Text = endpoint;
        _lmStudioNativeApi.IsChecked = lmStudioNativeApi;
        _askBeforeFallback.IsChecked = askBeforeFallback;
        ToolTip.SetTip(_lmStudioNativeApi, "Desmárcalo si el servidor no es LM Studio (Ollama u otro compatible con OpenAI). Los parámetros por modelo (Gemma 4, gpt-oss) vienen puestos; se cambian en LmStudioProfiles de config.json.");
        _lmStudioNativeApi.Content = new TextBlock { Text = (string)_lmStudioNativeApi.Content!, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        _model.Text = model;
        _temperature.Text = temperature.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _language.Text = language;
        _summaryPrompt.Text = summaryPrompt ?? FeedSummaryPrompt.Default;
        _translationPrompt.Text = translationPrompt ?? FeedTranslationPrompt.Default;
        _summaryDirectory.Text = summaryDirectory ?? "";
        _summaryModel.Text = _storedTaskModels.GetValueOrDefault("summary") ?? "";
        _translateModel.Text = _storedTaskModels.GetValueOrDefault("translate") ?? "";
        _askModel.Text = _storedTaskModels.GetValueOrDefault("ask") ?? "";
        _projectsModel.Text = _storedTaskModels.GetValueOrDefault("projects") ?? "";
        _handwritingModel.Text = _storedTaskModels.GetValueOrDefault("handwriting") ?? "";

        // Tabs, as the AI settings of Anaquel for Windows
        var list = new Button { Content = "Listar modelos" };
        var providerPage = MacDialogLayout.Page();
        providerPage.Children.Add(MacDialogLayout.Heading("Proveedor", top: false));
        _provider.HorizontalAlignment = HorizontalAlignment.Stretch;
        providerPage.Children.Add(_provider);
        providerPage.Children.Add(_endpointLabel);
        providerPage.Children.Add(MacDialogLayout.Fill(_endpoint, _detectLmStudio));
        providerPage.Children.Add(_lmStudioNativeApi);
        providerPage.Children.Add(_secretLabel);
        providerPage.Children.Add(_secret);
        providerPage.Children.Add(_secretStatus);
        providerPage.Children.Add(_removeSecret);
        providerPage.Children.Add(MacDialogLayout.Note("Las claves se guardan en el Llavero de macOS, no en config.json. Gemini y Claude pueden cobrar por uso; solo se envían datos cuando eliges una acción de IA. Si un modelo específico por tarea falla, se reintenta con el modelo predeterminado y el contenido podría enviarse a otro proveedor; con la casilla de la pestaña «Modelos», Scrinium pregunta antes."));
        providerPage.Children.Add(MacDialogLayout.Heading("Modelo"));
        providerPage.Children.Add(MacDialogLayout.Fill(_model, MacIcons.WithIcon(list, "FormatListBulleted")));
        providerPage.Children.Add(MacDialogLayout.Note("Modelos locales guardados (selecciona uno para usarlo; se actualizan al listar modelos):"));
        providerPage.Children.Add(_models);
        providerPage.Children.Add(MacDialogLayout.Labeled("Temperatura (0 = más literal, 2 = más creativo)", _temperature, 330));
        _models.ItemsSource = _localModelCache;

        var modelsPage = MacDialogLayout.Page();
        modelsPage.Children.Add(MacDialogLayout.Heading("Modelos añadidos a mano", top: false));
        modelsPage.Children.Add(MacDialogLayout.Note("Uno por línea, Proveedor|modelo."));
        modelsPage.Children.Add(_extraModels);
        modelsPage.Children.Add(MacDialogLayout.Heading("Modelo específico por tarea"));
        var refreshLocal = new Button { Content = "Actualizar modelos de LM Studio" };
        refreshLocal.Click += async (_, _) => await RefreshLmStudioModelsAsync();
        modelsPage.Children.Add(MacDialogLayout.Fill(
            MacDialogLayout.Note("Proveedor|modelo; vacío = el modelo predeterminado. Elige uno en el desplegable de cada tarea o escríbelo."),
            MacIcons.WithIcon(refreshLocal, "Refresh")));
        modelsPage.Children.Add(new TextBlock { Text = "Resumir (feeds, documentos y audio)" });
        modelsPage.Children.Add(TaskModelField(_summaryModel));
        modelsPage.Children.Add(new TextBlock { Text = "Traducir (feeds y documentos)" });
        modelsPage.Children.Add(TaskModelField(_translateModel));
        modelsPage.Children.Add(new TextBlock { Text = "Preguntar a documentos" });
        modelsPage.Children.Add(TaskModelField(_askModel));
        modelsPage.Children.Add(new TextBlock { Text = "Documentalista (proyectos)" });
        modelsPage.Children.Add(TaskModelField(_projectsModel));
        modelsPage.Children.Add(new TextBlock { Text = "Leer manuscritos (un modelo que vea imágenes; si falla, no se pasa a otro)" });
        modelsPage.Children.Add(TaskModelField(_handwritingModel));
        modelsPage.Children.Add(_askBeforeFallback);
        modelsPage.Children.Add(MacDialogLayout.Note("El modelo predeterminado puede ser de pago (Gemini, Claude). Con la casilla marcada, se pregunta una vez por tarea; si respondes que no, la tarea termina con el error del modelo que falló."));

        var textsPage = MacDialogLayout.Page();
        textsPage.Children.Add(MacDialogLayout.Heading("Resúmenes", top: false));
        textsPage.Children.Add(MacDialogLayout.Labeled("Idioma de los resúmenes", _language));
        textsPage.Children.Add(MacDialogLayout.Note("Carpeta para guardar los resúmenes de feeds:"));
        var chooseSummaryFolder = new Button { Content = "Elegir…" };
        chooseSummaryFolder.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Selecciona la carpeta de los resúmenes de feeds",
            });
            _summaryDirectory.Text = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() ?? _summaryDirectory.Text;
        };
        var useInbox = new Button { Content = "Inbox" };
        useInbox.Click += (_, _) => _summaryDirectory.Text = "";
        textsPage.Children.Add(MacDialogLayout.Fill(_summaryDirectory, chooseSummaryFolder, useInbox));
        var restoreSummary = new Button { Content = "Restaurar" };
        restoreSummary.Click += (_, _) => _summaryPrompt.Text = FeedSummaryPrompt.Default;
        textsPage.Children.Add(MacDialogLayout.Fill(MacDialogLayout.Note("Instrucciones para resumir ({texto}, {titulo}, {url}, {fuente}, {idioma})"), restoreSummary));
        _summaryPrompt.MaxHeight = _translationPrompt.MaxHeight = 220;
        textsPage.Children.Add(_summaryPrompt);
        textsPage.Children.Add(MacDialogLayout.Heading("Traducción"));
        var restoreTranslation = new Button { Content = "Restaurar" };
        restoreTranslation.Click += (_, _) => _translationPrompt.Text = FeedTranslationPrompt.Default;
        textsPage.Children.Add(MacDialogLayout.Fill(MacDialogLayout.Note("Instrucciones para traducir ({idioma}, {n}, {segmentos})"), restoreTranslation));
        textsPage.Children.Add(_translationPrompt);
        ToolTip.SetTip(restoreSummary, "Volver a las instrucciones de resumen de serie");
        ToolTip.SetTip(restoreTranslation, "Volver a las instrucciones de traducción de serie");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        list.Click += async (_, _) => await ListModelsAsync();
        _detectLmStudio.Click += async (_, _) => await DetectLmStudioAsync();
        _models.SelectionChanged += (_, _) => { if (_models.SelectedItem is string modelName) _model.Text = modelName; };
        _provider.SelectionChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_lastProvider)) _providerModels[_lastProvider] = _model.Text?.Trim() ?? "";
            _lastProvider = ProviderId();
            _model.Text = _providerModels.GetValueOrDefault(_lastProvider) ?? "";
            CancelModelList(clearResults: true);
            _secret.Text = "";
            _removeSecret.IsChecked = false;
            UpdateProviderFields();
            _status.Text = "";
        };
        _endpoint.TextChanged += (_, _) => CancelModelList(clearResults: true);
        _secret.TextChanged += (_, _) => CancelModelList(clearResults: true);
        Closed += (_, _) => { _modelListCts?.Cancel(); _taskModelsCts?.Cancel(); };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        MacDialogLayout.Tabbed(this, new[] { ("Proveedor", providerPage), ("Modelos", modelsPage), ("Resúmenes y traducción", textsPage) }, buttons, _status);
        UpdateProviderFields();
    }

    private string ProviderId() => _provider.SelectedItem?.ToString() switch
    {
        "Gemini" => LlmClientFactory.Gemini,
        "Claude" => LlmClientFactory.Claude,
        _ => LlmClientFactory.LmStudio,
    };

    private void CancelModelList(bool clearResults)
    {
        var wasRunning = _modelListCts is not null;
        _modelListCts?.Cancel();
        if (clearResults) _models.ItemsSource = ProviderId() == LlmClientFactory.LmStudio ? _localModelCache.ToList() : null;
        if (wasRunning) _status.Text = "";
    }

    /// <summary>The task's «Proveedor|modelo» field, a drop-down with every known model to fill it, and «Predeterminado» to clear it.</summary>
    private Control TaskModelField(TextBox field)
    {
        var picker = new ComboBox { PlaceholderText = "Elegir…", MinWidth = 150, MaxDropDownHeight = 360 };
        picker.DropDownOpened += (_, _) => picker.ItemsSource = TaskModelChoices();
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not string spec) return;
            field.Text = spec;
            _status.Text = "Modelo de tarea actualizado; guarda los ajustes para aplicarlo.";
            Avalonia.Threading.Dispatcher.UIThread.Post(() => picker.SelectedItem = null); // ready to pick again
        };
        _taskModelPickers.Add(picker);
        var reset = new Button { Content = "Predeterminado" };
        reset.Click += (_, _) => { field.Text = ""; _status.Text = "La tarea usará el modelo predeterminado al guardar."; };
        return MacDialogLayout.Fill(field, picker, reset);
    }

    /// <summary>
    /// What the task drop-downs offer, as «Proveedor|modelo»: the LM Studio models (the last list fetched, kept between sessions), the model chosen
    /// for Gemini and Claude (and the one being edited above), and those added by hand. Never the cloud catalogues.
    /// </summary>
    private List<string> TaskModelChoices()
    {
        var choices = new List<string>();
        void Add(string provider, string? model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            var spec = provider + "|" + model.Trim();
            if (!choices.Contains(spec, StringComparer.OrdinalIgnoreCase)) choices.Add(spec);
        }
        foreach (var model in _localModelCache) Add(LlmClientFactory.LmStudio, model);
        Add(ProviderId(), _model.Text);
        foreach (var provider in new[] { LlmClientFactory.Gemini, LlmClientFactory.Claude })
            Add(provider, _providerModels.GetValueOrDefault(provider));
        foreach (var spec in NormalizeModels((_extraModels.Text ?? "").Split('\n')))
        {
            var separator = spec.IndexOf('|');
            if (separator > 0 && separator < spec.Length - 1) Add(spec[..separator], spec[(separator + 1)..]);
        }
        return choices;
    }

    /// <summary>Asks LM Studio (at the address of the «Proveedor» tab, whichever provider is the default) for its models, for the task drop-downs.</summary>
    private async Task RefreshLmStudioModelsAsync()
    {
        _taskModelsCts?.Cancel();
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _taskModelsCts = request;
        var endpoint = _endpoint.Text?.Trim() ?? "";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _status.Text = "Escribe en la pestaña «Proveedor» la URL de LM Studio (elige LM Studio para verla) o usa «Detectar servidor LM Studio».";
            return;
        }
        try
        {
            _status.Text = "Consultando los modelos de LM Studio…";
            var token = ProviderId() == LlmClientFactory.LmStudio && !string.IsNullOrWhiteSpace(_secret.Text)
                ? _secret.Text.Trim() : _storedSecrets.GetValueOrDefault(LlmClientFactory.LmStudio);
            var models = await LlmClientFactory.Create(LlmClientFactory.LmStudio, endpoint, token ?? "").ListModelsAsync(request.Token);
            if (!ReferenceEquals(_taskModelsCts, request)) return;
            _localModelCache.Clear();
            _localModelCache.AddRange(NormalizeModels(models));
            if (ProviderId() == LlmClientFactory.LmStudio) _models.ItemsSource = _localModelCache.ToList();
            foreach (var picker in _taskModelPickers) picker.ItemsSource = TaskModelChoices();
            _status.Text = models.Count == 0 ? "LM Studio no tiene modelos disponibles." : $"Modelos de LM Studio: {models.Count}. Ya se pueden elegir en cada tarea.";
        }
        catch (OperationCanceledException) when (!ReferenceEquals(_taskModelsCts, request)) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_taskModelsCts, request))
                _status.Text = "No se pudo consultar LM Studio (¿está abierto su servidor?): " + (ex is OperationCanceledException ? "no respondió en 30 s." : ex.Message);
        }
        finally { if (ReferenceEquals(_taskModelsCts, request)) _taskModelsCts = null; }
    }

    private static string LabelFor(string provider) => provider switch
    {
        LlmClientFactory.Gemini => "Gemini",
        LlmClientFactory.Claude => "Claude",
        _ => "LM Studio",
    };

    private void UpdateProviderFields()
    {
        var provider = ProviderId();
        var local = provider == LlmClientFactory.LmStudio;
        _endpointLabel.IsVisible = _endpoint.IsVisible = local;
        _detectLmStudio.IsVisible = local;
        _secretLabel.Text = local ? "Token opcional (si tu servidor lo requiere)" : $"Clave de API de {LabelFor(provider)}";
        var stored = !string.IsNullOrEmpty(_storedSecrets.GetValueOrDefault(provider));
        _secretStatus.Text = stored ? "Hay una credencial guardada. Déjalo en blanco para conservarla." : "No hay ninguna credencial guardada.";
        _removeSecret.IsVisible = stored;
        if (!stored) _removeSecret.IsChecked = false;
    }

    private async Task DetectLmStudioAsync()
    {
        _modelListCts?.Cancel();
        var request = new CancellationTokenSource();
        _modelListCts = request;
        try
        {
            _status.Text = "Buscando el servidor local de LM Studio…";
            var endpoint = await LmStudioEndpointDiscovery.DiscoverEndpointAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_modelListCts, request)) return;
            if (endpoint is null)
            {
                _status.Text = "No se encontró un servidor activo. Inicia Local Server en LM Studio y vuelve a intentarlo.";
                return;
            }

            _endpoint.Text = endpoint;
            _status.Text = $"Servidor detectado en {endpoint}. Pulsa «Listar modelos» para comprobarlo.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_modelListCts, request)) _status.Text = "No se pudo detectar LM Studio: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_modelListCts, request)) _modelListCts = null;
            request.Dispose();
        }
    }

    private async Task ListModelsAsync()
    {
        _modelListCts?.Cancel();
        var request = new CancellationTokenSource();
        _modelListCts = request;
        var cancellationToken = request.Token;
        var provider = ProviderId();
        var endpoint = _endpoint.Text?.Trim() ?? "";
        if (provider == LlmClientFactory.LmStudio &&
            (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            _status.Text = "Escribe una URL http o https válida.";
            if (ReferenceEquals(_modelListCts, request)) _modelListCts = null;
            request.Dispose();
            return;
        }

        try
        {
            _status.Text = $"Consultando modelos de {LabelFor(provider)}…";
            var key = string.IsNullOrWhiteSpace(_secret.Text) ? _storedSecrets.GetValueOrDefault(provider) : _secret.Text.Trim();
            var client = LlmClientFactory.Create(provider, endpoint, key ?? "");
            var models = await client.ListModelsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_modelListCts, request)) return;
            if (provider == LlmClientFactory.LmStudio)
            {
                _localModelCache.Clear();
                _localModelCache.AddRange(NormalizeModels(models));
            }
            _models.ItemsSource = provider == LlmClientFactory.LmStudio ? _localModelCache.ToList() : models;
            _status.Text = models.Count == 0 ? "No se han encontrado modelos disponibles." : $"Modelos disponibles: {models.Count}.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_modelListCts, request)) _status.Text = "No se pudieron listar los modelos: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_modelListCts, request)) _modelListCts = null;
            request.Dispose();
        }
    }

    private void Save()
    {
        var provider = ProviderId();
        var endpoint = _endpoint.Text?.Trim() ?? "";
        if (provider == LlmClientFactory.LmStudio &&
            (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            _status.Text = "Escribe una URL http o https válida.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_model.Text))
        {
            _status.Text = "Escribe el nombre del modelo.";
            return;
        }
        var temperatureText = (_temperature.Text ?? "").Trim().Replace(',', '.');
        if (!double.TryParse(temperatureText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var temperature) ||
            double.IsNaN(temperature) || double.IsInfinity(temperature) || temperature < 0 || temperature > 2)
        {
            _status.Text = "La temperatura debe ser un número entre 0 y 2.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_language.Text))
        {
            _status.Text = "Escribe el idioma de los resúmenes.";
            return;
        }
        var newSecret = string.IsNullOrWhiteSpace(_secret.Text) ? null : _secret.Text.Trim();
        var removeSecret = _removeSecret.IsChecked == true;
        if (provider != LlmClientFactory.LmStudio && newSecret is null && !removeSecret &&
            string.IsNullOrEmpty(_storedSecrets.GetValueOrDefault(provider)))
        {
            _status.Text = $"Introduce una clave de API de {LabelFor(provider)} o guarda primero una en el Llavero.";
            return;
        }

        var taskModels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _storedTaskModels)
            if (!string.Equals(pair.Key, "summary", StringComparison.OrdinalIgnoreCase) && !string.Equals(pair.Key, "translate", StringComparison.OrdinalIgnoreCase) && !string.Equals(pair.Key, "ask", StringComparison.OrdinalIgnoreCase) && !string.Equals(pair.Key, "projects", StringComparison.OrdinalIgnoreCase) && !string.Equals(pair.Key, "handwriting", StringComparison.OrdinalIgnoreCase))
                taskModels[pair.Key] = pair.Value;
        foreach (var (task, value) in new[] { ("summary", _summaryModel.Text), ("translate", _translateModel.Text), ("ask", _askModel.Text), ("projects", _projectsModel.Text), ("handwriting", _handwritingModel.Text) })
        {
            var spec = value?.Trim() ?? "";
            if (spec.Length == 0) continue;
            var separator = spec.IndexOf('|');
            if (separator <= 0 || separator == spec.Length - 1 ||
                spec[..separator] is not (LlmClientFactory.LmStudio or LlmClientFactory.Gemini or LlmClientFactory.Claude))
            {
                _status.Text = $"El modelo de {task} debe tener el formato Proveedor|modelo, por ejemplo Gemini|gemini-3.5-flash-lite.";
                return;
            }
            var taskProvider = spec[..separator];
            var hasKey = taskProvider == provider
                ? !removeSecret && (newSecret is not null || !string.IsNullOrEmpty(_storedSecrets.GetValueOrDefault(taskProvider)))
                : !string.IsNullOrEmpty(_storedSecrets.GetValueOrDefault(taskProvider));
            if (taskProvider != LlmClientFactory.LmStudio && !hasKey)
            {
                _status.Text = $"Guarda primero la clave de {LabelFor(taskProvider)} para usarlo en la tarea {task}.";
                return;
            }
            taskModels[task] = spec;
        }

        var extraModels = NormalizeModels((_extraModels.Text ?? "").Split('\n'));
        foreach (var spec in extraModels)
        {
            var separator = spec.IndexOf('|');
            if (separator <= 0 || separator == spec.Length - 1 ||
                spec[..separator] is not (LlmClientFactory.LmStudio or LlmClientFactory.Gemini or LlmClientFactory.Claude))
            {
                _status.Text = "Cada modelo añadido debe usar Proveedor|modelo, por ejemplo Gemini|gemini-3.5-flash-lite.";
                return;
            }
        }
        _providerModels[provider] = _model.Text.Trim();
        Close(new AiSettingsSelection(provider, provider == LlmClientFactory.LmStudio ? endpoint.TrimEnd('/') : _endpoint.Text?.Trim() ?? "",
            _model.Text.Trim(), taskModels, new Dictionary<string, string>(_providerModels, StringComparer.OrdinalIgnoreCase), _localModelCache.ToList(), extraModels,
            temperature, _language.Text.Trim(), _summaryPrompt.Text ?? "", _translationPrompt.Text ?? "",
            _summaryDirectory.Text?.Trim() ?? "", newSecret, removeSecret, _lmStudioNativeApi.IsChecked == true,
            _askBeforeFallback.IsChecked == true));
    }

    private static List<string> NormalizeModels(IEnumerable<string>? models) => (models ?? Array.Empty<string>())
        .SelectMany(value => (value ?? "").Split(new[] { '\r', '\n', ',' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        .Where(value => value.Length <= 500 && !value.Any(char.IsControl))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(500).ToList();
}
