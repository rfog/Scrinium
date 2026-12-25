using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

/// <param name="Address">"" = nobody is asked.</param>
/// <param name="NewPassword">Null = the stored one stays.</param>
internal sealed record VerifyServerSettings(string Address, string? NewPassword);

/// <summary>Ajustes ▸ Servidor de Scrinium…: the server of the Windows computer whose accepted changes «Verificar cambios» follows, and which the «Documentalista» asks by meaning. «Probar» tries what is typed, before saving it.</summary>
internal sealed class VerifyServerDialog : Window
{
    private readonly TextBox _address = new() { PlaceholderText = "mi-servidor:8787" };
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly string? _stored;

    public VerifyServerDialog(string address, string? storedPassword)
    {
        _stored = storedPassword;
        Title = "Servidor de Scrinium";
        Width = 560;
        Height = 420;
        MinWidth = 460;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _address.Text = address;

        var page = MacDialogLayout.Page();
        page.Children.Add(MacDialogLayout.Note("En «Verificar cambios» manda el equipo de Windows: lo que ya se haya aceptado allí se acepta aquí solo, y lo demás se compara con lo que hay en Windows. "
            + "Es el mismo servidor del lector, y la contraseña es la de su web. Sin dirección, este Mac verifica por su cuenta. El Documentalista le pregunta también, para buscar por el significado."));
        page.Children.Add(new TextBlock { Text = "Dirección" });
        page.Children.Add(_address);
        page.Children.Add(new TextBlock { Text = "Contraseña" });
        page.Children.Add(_password);
        page.Children.Add(MacDialogLayout.Note(string.IsNullOrEmpty(storedPassword) ? "No hay contraseña guardada: sin ella no se pregunta al servidor." : "Hay una contraseña guardada en el Llavero. Déjalo en blanco para conservarla."));
        var test = new Button { Content = "Probar" };
        test.Click += async (_, _) => await TestAsync(test);
        page.Children.Add(test);

        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        MacDialogLayout.Single(this, page, buttons, _status);
    }

    private string? Typed => string.IsNullOrEmpty(_password.Text) ? null : _password.Text;

    private async Task TestAsync(Button button)
    {
        var password = Typed ?? _stored;
        if (VerifyServer.Origin(_address.Text) is null || string.IsNullOrEmpty(password)) { _status.Text = "Faltan la dirección o la contraseña."; return; }
        button.IsEnabled = false;
        _status.Text = "Conectando…";
        using (var server = new VerifyServer(_address.Text, password))
            _status.Text = await Task.Run(() => server.TestAsync(CancellationToken.None)) is { } problem ? "No se ha podido: " + problem : "Conexión correcta.";
        button.IsEnabled = true;
    }

    private void Save()
    {
        var typed = _address.Text?.Trim() ?? "";
        var address = VerifyServer.Origin(typed);
        if (typed.Length > 0 && address is null) { _status.Text = "La dirección no es válida."; return; }
        if (address is not null && Typed is null && string.IsNullOrEmpty(_stored)) { _status.Text = "Falta la contraseña de la web del servidor."; return; }
        Close(new VerifyServerSettings(address ?? "", Typed));
    }
}
