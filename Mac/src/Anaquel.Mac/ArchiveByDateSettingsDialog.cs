using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Anaquel.Mac;

internal sealed record ArchiveByDateSettings(string Folder, string Subfolder);

internal sealed class ArchiveByDateSettingsDialog : Window
{
    private readonly TextBox _folder = new() { IsReadOnly = true, MinWidth = 360, PlaceholderText = "Desactivado" };
    private readonly TextBox _subfolder = new() { MinWidth = 220, Text = "scraps" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly string[] _baseRoots;

    public ArchiveByDateSettingsDialog(string folder, string subfolder, IEnumerable<string> baseRoots)
    {
        _baseRoots = baseRoots.ToArray();
        Title = "Archivo por fecha";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _folder.Text = folder;
        _subfolder.Text = string.IsNullOrWhiteSpace(subfolder) ? "scraps" : subfolder;
        var panel = MacDialogLayout.Page();
        panel.Children.Add(MacDialogLayout.Note("Al aplicar esta acción manualmente, mueve los archivos seleccionados a la carpeta indicada, organizados por fecha de creación en subcarpeta/año/mes. La carpeta de archivo debe estar dentro de una base configurada."));
        panel.Children.Add(MacDialogLayout.Heading("Carpeta de archivo"));
        var choose = new Button { Content = "Elegir…" };
        choose.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Elige una carpeta dentro de una base configurada",
            });
            _folder.Text = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() ?? _folder.Text;
        };
        var clear = new Button { Content = "Desactivar" };
        clear.Click += (_, _) => { _folder.Text = ""; _status.Text = "El archivo por fecha quedará desactivado."; };
        _folder.MinWidth = 0;
        panel.Children.Add(MacDialogLayout.Fill(_folder, choose, clear));
        panel.Children.Add(MacDialogLayout.Heading("Subcarpeta"));
        _subfolder.MinWidth = 0;
        panel.Children.Add(MacDialogLayout.Labeled("Ruta relativa", _subfolder, 110));
        panel.Children.Add(MacDialogLayout.Note("Ejemplo: con scraps y una fecha de marzo de 2026, el archivo va a scraps/2026/03."));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        MacDialogLayout.Single(this, panel, actions, _status);
    }

    private void Save()
    {
        var folder = _folder.Text?.Trim() ?? "";
        var subfolder = string.IsNullOrWhiteSpace(_subfolder.Text) ? "scraps" : _subfolder.Text.Trim();
        var problem = MacArchiveByDateService.Validate(folder, subfolder, _baseRoots);
        if (problem is not null) { _status.Text = problem; return; }
        Close(new ArchiveByDateSettings(folder, subfolder));
    }
}
