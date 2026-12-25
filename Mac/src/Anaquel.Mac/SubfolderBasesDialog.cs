using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <param name="Group">Null = in no group.</param>
/// <param name="RemoveParent">The base of the whole folder goes from the list.</param>
internal sealed record SubfolderBasesChoice(string? Group, IReadOnlyList<BaseGrouping.Candidate> Chosen, bool RemoveParent);

/// <summary>«Crear una base por cada subcarpeta»: which subfolders, and the group they go into. Mirrors SubfolderBasesWindow of Scrinium for Windows.</summary>
internal sealed class SubfolderBasesDialog : Window
{
    private readonly ComboBox _group = new() { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _all = new() { Content = "Todas", Margin = new Thickness(10, 0, 0, 0) };
    private readonly CheckBox _removeParent = new() { Content = "Quitar de la lista la base grande" };
    private readonly Button _ok = new();
    private readonly List<(CheckBox Box, BaseGrouping.Candidate Folder)> _folders = new();

    public SubfolderBasesDialog(string folder, string suggestedGroup, IReadOnlyList<BaseGrouping.Candidate> folders, int looseFiles, bool isBase, IEnumerable<string> groups)
    {
        Title = "Una base por cada subcarpeta";
        Width = 520;
        Height = 600;
        MinWidth = 400;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetName(_group, "Grupo");
        _group.ItemsSource = groups.ToList();
        _group.Text = suggestedGroup;

        var path = new TextBlock { Text = folder, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(path, folder);
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 6), Children = { path, new TextBlock { Text = "Grupo en el que se ponen (vacío = en ninguno)" }, _group, _all } };

        var list = new StackPanel { Margin = new Thickness(10, 6), Spacing = 2 };
        foreach (var candidate in folders)
        {
            var box = new CheckBox { Content = new TextBlock { Text = candidate.Name + (candidate.IsBase ? "  (ya es una base: solo entra en el grupo)" : "") }, IsChecked = true };
            AutomationProperties.SetName(box, candidate.Name);
            ToolTip.SetTip(box, candidate.Path);
            box.Click += (_, _) => UpdateChoice();
            _folders.Add((box, candidate));
            list.Children.Add(box);
        }
        _all.Click += (_, _) =>
        {
            var ticked = _folders.Any(item => item.Box.IsChecked != true);
            foreach (var (box, _) in _folders) box.IsChecked = ticked;
            UpdateChoice();
        };

        var cancel = new Button { Content = "Cancelar" };
        cancel.Click += (_, _) => Close(null);
        _ok.Click += (_, _) => Close(new SubfolderBasesChoice(string.IsNullOrWhiteSpace(_group.Text) ? null : _group.Text.Trim(),
            _folders.Where(item => item.Box.IsChecked == true).Select(item => item.Folder).ToList(), isBase && _removeParent.IsChecked == true));
        MacDialogLayout.MarkButtons(cancel, _ok);
        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(MacDialogLayout.Note("No se mueve ni se cambia ningún fichero. Cada base nueva necesita su propio índice, que se crea después en «Administrar índices…»."));
        if (isBase)
        {
            bottom.Children.Add(_removeParent);
            bottom.Children.Add(MacDialogLayout.Note("Si la quitas, no podrás buscar en esos documentos hasta crear los índices de las bases nuevas. Si la dejas, todo saldrá dos veces al buscar hasta que la quites."));
        }
        if (looseFiles > 0)
            bottom.Children.Add(MacDialogLayout.Note((looseFiles == 1 ? "Hay 1 fichero suelto" : "Hay " + looseFiles.ToString("N0") + " ficheros sueltos") + " en la carpeta, fuera de las subcarpetas: no estará en ninguna de estas bases."));
        bottom.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, _ok } });

        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                top, bottom,
                new Border { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), CornerRadius = new CornerRadius(4), Child = new ScrollViewer { Content = list } },
            },
        };
        UpdateChoice();
    }

    private void UpdateChoice()
    {
        var chosen = _folders.Count(item => item.Box.IsChecked == true);
        _all.IsChecked = chosen == _folders.Count ? true : chosen == 0 ? false : null;
        _ok.IsEnabled = chosen > 0;
        var made = _folders.Count(item => item.Box.IsChecked == true && !item.Folder.IsBase);
        _ok.Content = made == 0 ? "Poner en el grupo" : made == 1 ? "Crear 1 base" : "Crear " + made + " bases";
    }
}
