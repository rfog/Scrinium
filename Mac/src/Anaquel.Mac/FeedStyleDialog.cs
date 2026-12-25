using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class FeedStyleDialog : Window
{
    private readonly ComboBox _styles = new() { MinWidth = 300 };
    private readonly TextBox _newName = new() { Width = 190, PlaceholderText = "mi-estilo.css" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly string _folder;

    public FeedStyleDialog(IReadOnlyList<string> styles, string selected, string folder)
    {
        _folder = folder;
        Title = "Estilo de artículos";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _styles.ItemsSource = styles;
        _styles.SelectedItem = styles.Contains(selected, StringComparer.OrdinalIgnoreCase) ? selected : FeedCssService.None;

        var panel = MacDialogLayout.Page();
        panel.Children.Add(MacDialogLayout.Note("El estilo adicional se aplica después del diseño de artículo y se comparte dentro de la carpeta CSS del perfil compartido, si está configurado."));
        panel.Children.Add(MacDialogLayout.Heading("Hoja de estilo"));
        _styles.MinWidth = 0;
        _styles.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(_styles);
        panel.Children.Add(MacDialogLayout.Heading("Crear una hoja nueva"));
        var create = new Button { Content = "Crear hoja" };
        create.Click += (_, _) => CreateStyle();
        var open = new Button { Content = "Abrir carpeta CSS…" };
        open.Click += (_, _) => OpenFolder();
        _newName.Width = double.NaN;
        panel.Children.Add(MacDialogLayout.Fill(_newName, MacIcons.WithIcon(create, "FilePlusOutline"), MacIcons.WithIcon(open, "FolderOpenOutline")));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Close(_styles.SelectedItem as string ?? FeedCssService.None);
        MacDialogLayout.MarkButtons(cancel, save);
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        MacDialogLayout.Single(this, panel, actions, _status);
    }

    private void CreateStyle()
    {
        var name = _newName.Text?.Trim() ?? string.Empty;
        var error = FeedCssService.ValidateName(name);
        if (error is not null) { ShowStatus(error); return; }
        if (!name.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) name += ".css";
        try
        {
            FeedCssService.EnsureCustomFolder(_folder);
            var path = Path.Combine(_folder, name);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
                writer.Write("/* Estilo adicional para los artículos de Anaquel. */\narticle {\n  /* Tus reglas CSS */\n}\n");
            var styles = (_styles.ItemsSource as IEnumerable<string> ?? Array.Empty<string>()).Append(name)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToList();
            styles.Insert(0, FeedCssService.None);
            _styles.ItemsSource = styles;
            _styles.SelectedItem = name;
            _newName.Text = string.Empty;
        }
        catch (IOException ex) { ShowStatus("No se pudo crear la hoja: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { ShowStatus("No se pudo crear la hoja: " + ex.Message); }
    }

    private void OpenFolder()
    {
        try
        {
            FeedCssService.EnsureCustomFolder(_folder);
            var start = new System.Diagnostics.ProcessStartInfo("open") { UseShellExecute = false };
            start.ArgumentList.Add(_folder);
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex) { ShowStatus("No se pudo abrir la carpeta CSS: " + ex.Message); }
    }

    private void ShowStatus(string message) => _status.Text = message;
}
