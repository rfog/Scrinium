using Avalonia.Controls;
using Avalonia.Layout;
using Scrinium.Core;

namespace Anaquel.Mac;

internal sealed record BaseNameChoice(string Name, bool LocalOnly);

/// <summary>
/// When a base is added, and «Cambiar nombre…» of its menu: the name it shows (its folder's by default; changing it touches neither the folder nor its
/// index) and whether it stays on this Mac only. Mirrors NewBaseWindow of Scrinium for Windows.
/// </summary>
internal sealed class BaseNameDialog : Window
{
    private readonly TextBox _name = new() { MinWidth = 380 };
    private readonly CheckBox _local = new() { Content = "Solo en este Mac (no se comparte con los demás equipos)" };
    private readonly string _folderName;

    /// <param name="adding">True when the base is being added (button «Añadir»); false to rename an existing one.</param>
    /// <param name="sharing">Whether this Mac shares its settings with other computers (only changes the explanation).</param>
    public BaseNameDialog(string root, string currentName, bool localOnly, bool adding, bool sharing)
    {
        _folderName = BaseNaming.FolderName(root);
        Title = adding ? "Nueva base" : "Cambiar el nombre de la base";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _name.Text = currentName;
        _name.PlaceholderText = _folderName;
        _local.IsChecked = localOnly;

        var panel = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(18) };
        var path = new TextBlock { Text = root, Opacity = 0.7, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(path, root);
        panel.Children.Add(path);
        panel.Children.Add(new TextBlock { Text = "Nombre (vacío = el de la carpeta, «" + _folderName + "»)" });
        panel.Children.Add(_name);
        panel.Children.Add(MacDialogLayout.Note("Cambiar el nombre no toca la carpeta ni su índice: solo cómo se ve en Scrinium."));
        panel.Children.Add(_local);
        panel.Children.Add(MacDialogLayout.Note(sharing
            ? "Las bases normales se ven en todos los equipos que comparten la configuración; una de este Mac solo se ve aquí."
            : "Este Mac no comparte la configuración. Si la compartes más adelante, una base de este Mac seguirá viéndose solo aquí."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Avalonia.Thickness(0, 6, 0, 0) };
        var cancel = new Button { Content = "Cancelar" };
        var ok = new Button { Content = adding ? "Añadir" : "Guardar" };
        cancel.Click += (_, _) => Close(null);
        ok.Click += (_, _) => Close(new BaseNameChoice(string.IsNullOrWhiteSpace(_name.Text) ? _folderName : _name.Text.Trim(), _local.IsChecked == true));
        MacDialogLayout.MarkButtons(cancel, ok);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }
}
