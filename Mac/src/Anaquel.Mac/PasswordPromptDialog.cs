using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class PasswordPromptDialog : Window
{
    private readonly TextBox _password = new() { MinWidth = 320, PasswordChar = '●' };
    private readonly TextBox _confirmPassword = new() { MinWidth = 320, PasswordChar = '●' };
    private readonly TextBlock _error = new() { Foreground = Avalonia.Media.Brushes.IndianRed };
    private readonly bool _confirm;

    public PasswordPromptDialog(string fileName, string? instruction = null, bool confirm = false)
    {
        _confirm = confirm;
        Title = "PDF protegido";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = instruction ?? $"Introduce la contraseña de «{fileName}». Solo se usará durante esta operación y no se guardará.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(_password);
        if (_confirm)
        {
            panel.Children.Add(new TextBlock { Text = "Repite la contraseña" });
            panel.Children.Add(_confirmPassword);
            panel.Children.Add(_error);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var unlock = new Button { Content = "Continuar" };
        cancel.Click += (_, _) => Close(null);
        unlock.Click += (_, _) => Continue();
        buttons.Children.Add(cancel);
        buttons.Children.Add(unlock);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) => _password.Focus();
    }

    private void Continue()
    {
        if (string.IsNullOrEmpty(_password.Text)) { Close(null); return; }
        if (_confirm && !string.Equals(_password.Text, _confirmPassword.Text, StringComparison.Ordinal))
        {
            _error.Text = "Las contraseñas no coinciden.";
            return;
        }
        Close(_password.Text);
    }
}
