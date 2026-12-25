using Avalonia.Controls;
using Avalonia.Layout;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal sealed class FeedSourceDialog : Window
{
    private readonly TextBox _name = new() { PlaceholderText = "Nombre visible", MinWidth = 380 };
    private readonly TextBox _url = new() { PlaceholderText = "https://ejemplo.com/feed.xml", MinWidth = 380 };
    private readonly TextBlock _error = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public FeedSourceDialog(FeedSource? existing = null)
    {
        Title = existing is null ? "Añadir feed RSS o Atom" : "Editar feed RSS o Atom";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (existing is not null)
        {
            _name.Text = existing.Name;
            _url.Text = existing.Url;
        }

        var form = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(18) };
        form.Children.Add(new TextBlock { Text = "Nombre" });
        form.Children.Add(_name);
        form.Children.Add(new TextBlock { Text = "Dirección del feed" });
        form.Children.Add(_url);
        form.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var add = new Button { Content = existing is null ? "Añadir" : "Guardar" };
        cancel.Click += (_, _) => Close(null);
        add.Click += (_, _) => Accept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        form.Children.Add(buttons);
        Content = form;
    }

    private void Accept()
    {
        var name = _name.Text?.Trim();
        var url = _url.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _error.Text = "Escribe un nombre para el feed.";
            return;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _error.Text = "La dirección debe ser una URL http o https válida.";
            return;
        }

        Close(new FeedSource { Name = name, Url = uri.ToString() });
    }
}
