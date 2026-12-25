using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed record MergePdfChoice(IReadOnlyList<string> Paths, string Name);

/// <summary>«Unir PDF» (port of Anaquel 1.12.0): the PDFs to join in the order they will have (move them up or down, drop one) and the name of the result. Enter joins, Escape cancels.</summary>
internal sealed class MergePdfDialog : Window
{
    private readonly ListBox _list = new() { MinHeight = 160, MaxHeight = 320 };
    private readonly TextBox _name = new();
    private readonly List<string> _paths;

    public MergePdfDialog(IEnumerable<string> paths, string suggestedName)
    {
        _paths = paths.ToList();
        Title = "Unir PDF";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var up = new Button { Content = "Subir" };
        var down = new Button { Content = "Bajar" };
        var remove = new Button { Content = "Quitar" };
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        remove.Click += (_, _) =>
        {
            var index = _list.SelectedIndex;
            if (index < 0 || _paths.Count <= 2) return;
            _paths.RemoveAt(index);
            Fill(Math.Min(index, _paths.Count - 1));
        };
        up.Content = "Subir en la lista"; down.Content = "Bajar en la lista"; remove.Content = "Quitar de la lista";
        MacIcons.Iconize(up, "ArrowUp");
        MacIcons.Iconize(down, "ArrowDown");
        MacIcons.Iconize(remove, "Minus");
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        tools.Children.Add(up);
        tools.Children.Add(down);
        tools.Children.Add(remove);

        var join = new Button { Content = "Unir" };
        var cancel = new Button { Content = "Cancelar" };
        join.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);
        MacIcons.WithIcon(join, "FileMultipleOutline");
        join.Classes.Add("accent");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(join);

        var panel = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Se unirán en este orden (el primero queda al principio):", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(_list);
        panel.Children.Add(tools);
        panel.Children.Add(new TextBlock { Text = "Nombre del PDF nuevo (se guarda en el Inbox):", Margin = new Avalonia.Thickness(0, 8, 0, 0) });
        _name.Text = suggestedName;
        panel.Children.Add(_name);
        panel.Children.Add(buttons);
        Content = panel;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(null); }
            else if (e.Key == Key.Enter) { e.Handled = true; Accept(); }
        };
        Fill(0);
        Opened += (_, _) => _list.Focus();
    }

    private void Accept()
    {
        var name = _name.Text?.Trim() ?? "";
        if (name.Length == 0) return;
        Close(new MergePdfChoice(_paths.ToArray(), name));
    }

    private void Fill(int select)
    {
        _list.ItemsSource = _paths.Select((path, index) => $"{index + 1}.  {Path.GetFileName(path)}").ToArray();
        if (_paths.Count > 0) _list.SelectedIndex = select;
    }

    private void Move(int delta)
    {
        var index = _list.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _paths.Count) return;
        (_paths[index], _paths[target]) = (_paths[target], _paths[index]);
        Fill(target);
    }
}
