using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed record DevonthinkSettingsResult(MacDevonthinkSettings Settings, string? NewToken, bool RemoveToken);

/// <summary>
/// Ajustes ▸ DEVONthink…: whether the tree shows DEVONthink, how to reach its MCP server (as DeskPanel for macOS: HTTP with port and token, or its
/// helper as a local process) and which databases appear. «Probar y leer bases» tries what is typed, before saving it.
/// </summary>
internal sealed class DevonthinkSettingsDialog : Window
{
    private static readonly string[] TransportLabels = { "HTTP (servidor MCP de DEVONthink, con token)", "Proceso local (ayudante MCP, sin token)" };
    private readonly CheckBox _enabled = new() { Content = "Mostrar DEVONthink en la columna de carpetas, debajo del Inbox local" };
    private readonly ComboBox _transport = new() { ItemsSource = TransportLabels, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _port = new() { Width = 110 };
    private readonly TextBox _token = new() { PasswordChar = '●', PlaceholderText = "Token del servidor MCP" };
    private readonly TextBlock _tokenStatus = new() { Opacity = 0.75, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly CheckBox _removeToken = new() { Content = "Quitar el token guardado del Llavero" };
    private readonly TextBox _helper = new() { PlaceholderText = "Vacío: el ayudante de DEVONthink.app" };
    private readonly TextBox _maxResults = new() { Width = 110 };
    private readonly StackPanel _databases = new() { Spacing = 4 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly string? _storedToken;
    private List<MacDevonthinkDatabase> _knownDatabases;

    public DevonthinkSettingsDialog(MacDevonthinkSettings settings, string? storedToken)
    {
        _storedToken = storedToken;
        _knownDatabases = settings.Databases.Select(Copy).ToList();
        Title = "DEVONthink";
        Width = 620;
        Height = 640;
        MinWidth = 520;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _enabled.IsChecked = settings.Enabled;
        _transport.SelectedIndex = settings.Transport == MacDevonthinkSettings.TransportStdio ? 1 : 0;
        _port.Text = settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _helper.Text = settings.StdioCommand;
        _maxResults.Text = settings.MaxResults.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _tokenStatus.Text = string.IsNullOrEmpty(storedToken) ? "No hay token guardado." : "Hay un token guardado en el Llavero. Déjalo en blanco para conservarlo.";
        _removeToken.IsVisible = !string.IsNullOrEmpty(storedToken);
        _transport.SelectionChanged += (_, _) => UpdateTransportFields();

        var page = MacDialogLayout.Page();
        if (!MacDevonthinkService.IsInstalled)
            page.Children.Add(MacDialogLayout.Note("No se encuentra DEVONthink en /Applications: la rama no se mostrará hasta que esté instalado."));
        page.Children.Add(_enabled);
        page.Children.Add(MacDialogLayout.Heading("Conexión"));
        page.Children.Add(MacDialogLayout.Note("Scrinium usa el servidor MCP de DEVONthink, como DeskPanel, y solo para leer: bases, grupos, búsquedas y el fichero de cada documento para verlo. Actívalo en los ajustes de DEVONthink (MCP)."));
        page.Children.Add(_transport);
        page.Children.Add(MacDialogLayout.Labeled("Puerto", _port, 140));
        page.Children.Add(new TextBlock { Text = "Token" });
        page.Children.Add(_token);
        page.Children.Add(_tokenStatus);
        page.Children.Add(_removeToken);
        page.Children.Add(new TextBlock { Text = "Ayudante MCP para «Proceso local»" });
        page.Children.Add(_helper);
        page.Children.Add(MacDialogLayout.Labeled("Máximo de resultados al buscar", _maxResults, 260));
        page.Children.Add(MacDialogLayout.Heading("Bases de datos que se muestran"));
        var read = new Button { Content = "Probar y leer bases" };
        read.Click += async (_, _) => await ReadDatabasesAsync(read);
        page.Children.Add(MacDialogLayout.Fill(MacDialogLayout.Note("Marca las que quieras ver en el árbol. Si no hay ninguna leída, se leen al abrir la rama."),
            MacIcons.WithIcon(read, "Refresh")));
        page.Children.Add(_databases);
        FillDatabases();

        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        MacDialogLayout.Single(this, page, buttons, _status);
        UpdateTransportFields();
    }

    private static MacDevonthinkDatabase Copy(MacDevonthinkDatabase database) =>
        new() { Name = database.Name, Uuid = database.Uuid, RootUuid = database.RootUuid, Show = database.Show };

    private bool UsesHttp => _transport.SelectedIndex != 1;

    private void UpdateTransportFields()
    {
        _port.IsEnabled = _token.IsEnabled = _removeToken.IsEnabled = UsesHttp;
        _helper.IsEnabled = !UsesHttp;
    }

    private void FillDatabases()
    {
        _databases.Children.Clear();
        if (_knownDatabases.Count == 0)
        {
            _databases.Children.Add(MacDialogLayout.Note("Aún no se han leído las bases de datos."));
            return;
        }
        foreach (var database in _knownDatabases)
        {
            var box = new CheckBox { Content = database.Name, IsChecked = database.Show };
            box.IsCheckedChanged += (_, _) => database.Show = box.IsChecked == true;
            _databases.Children.Add(box);
        }
    }

    /// <summary>The settings as typed now; null with the reason in the status line when something is wrong.</summary>
    private MacDevonthinkSettings? ReadForm()
    {
        if (!int.TryParse(_port.Text?.Trim(), out var port) || port is < 1 or > 65535)
        {
            _status.Text = "El puerto debe ser un número entre 1 y 65535.";
            return null;
        }
        if (!int.TryParse(_maxResults.Text?.Trim(), out var max) || max is < 1 or > 1000)
        {
            _status.Text = "El máximo de resultados debe estar entre 1 y 1000.";
            return null;
        }
        var helper = _helper.Text?.Trim() ?? "";
        if (!UsesHttp && helper.Length > 0 && !File.Exists(helper))
        {
            _status.Text = "No existe el ayudante MCP indicado.";
            return null;
        }
        return new MacDevonthinkSettings
        {
            Enabled = _enabled.IsChecked == true,
            Transport = UsesHttp ? MacDevonthinkSettings.TransportHttp : MacDevonthinkSettings.TransportStdio,
            Port = port,
            StdioCommand = helper,
            MaxResults = max,
            Databases = _knownDatabases.Select(Copy).ToList(),
        };
    }

    private string? TokenForTest => _removeToken.IsChecked == true ? null : string.IsNullOrWhiteSpace(_token.Text) ? _storedToken : _token.Text.Trim();

    private async Task ReadDatabasesAsync(Button button)
    {
        if (ReadForm() is not { } settings) return;
        if (!MacDevonthinkService.IsRunning())
        {
            _status.Text = "DEVONthink no está abierto: ábrelo y vuelve a probar.";
            return;
        }
        button.IsEnabled = false;
        _status.Text = "Conectando con DEVONthink…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var token = UsesHttp ? TokenForTest : null;
            var found = await Task.Run(() => MacDevonthinkService.ReadDatabasesAsync(settings, token, cts.Token));
            // Keep what was unticked before; new databases appear ticked
            foreach (var database in found)
                database.Show = _knownDatabases.FirstOrDefault(known => known.Uuid == database.Uuid)?.Show ?? true;
            _knownDatabases = found;
            FillDatabases();
            _status.Text = $"Conexión correcta: {found.Count} bases de datos abiertas en DEVONthink.";
        }
        catch (Exception ex) { _status.Text = "No se pudo conectar: " + (ex is OperationCanceledException ? "DEVONthink no respondió." : ex.Message); }
        finally { button.IsEnabled = true; }
    }

    private void Save()
    {
        if (ReadForm() is not { } settings) return;
        var newToken = string.IsNullOrWhiteSpace(_token.Text) ? null : _token.Text.Trim();
        var removeToken = _removeToken.IsChecked == true && newToken is null;
        if (settings.Enabled && settings.Transport == MacDevonthinkSettings.TransportHttp && newToken is null && (removeToken || string.IsNullOrEmpty(_storedToken)))
        {
            _status.Text = "Con HTTP hace falta el token del servidor MCP de DEVONthink (o elige «Proceso local»).";
            return;
        }
        Close(new DevonthinkSettingsResult(settings, newToken, removeToken));
    }
}
