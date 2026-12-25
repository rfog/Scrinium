using Avalonia.Controls;
using Avalonia.Layout;
using Scrinium.Search;

namespace Anaquel.Mac;

internal sealed record IndexSettings(string Name, bool Recursive, bool NamesFirst, bool VerifyContentHashes, bool DownloadOnlineFiles, bool TreatAsCloudManaged, List<string> IncludedFolders, List<string> Extensions,
    bool LocalOnly = false);

internal sealed class IndexSettingsDialog : Window
{
    private readonly TextBox _name = new() { MinWidth = 420 };
    private readonly TextBox _folders = new() { AcceptsReturn = true, MinHeight = 75, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBox _extensions = new() { PlaceholderText = ".pdf, .docx, .txt" };
    private readonly CheckBox _recursive = new() { Content = "Incluir subcarpetas" };
    private readonly CheckBox _namesFirst = new() { Content = "Indexar primero los nombres y después el contenido" };
    private readonly CheckBox _verifyContentHashes = new() { Content = "Verificar el contenido con SHA-256 en cada actualización (más lento)" };
    private readonly CheckBox _downloadCloud = new() { Content = "Leer archivos de nube y permitir que el proveedor los descargue al indexar" };
    private readonly CheckBox _treatCloudManaged = new() { Content = "Esta base usa una carpeta sincronizada personalizada" };
    private readonly CheckBox _localOnly = new() { Content = "Solo en este Mac (no se comparte con los demás equipos)" };
    private readonly TextBlock _error = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly string _folderName;

    /// <param name="localOnly">Null for the Inbox, which is never shared as a base; otherwise whether the base is of this Mac only.</param>
    public IndexSettingsDialog(IndexDefinition definition, bool? localOnly = null)
    {
        Title = "Opciones del índice";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _name.Text = definition.Name;
        _folderName = BaseNaming.FolderName(definition.BaseRoot);
        _name.PlaceholderText = _folderName;
        _localOnly.IsChecked = localOnly == true;
        _recursive.IsChecked = definition.Recursive;
        _namesFirst.IsChecked = definition.NamesFirst;
        _verifyContentHashes.IsChecked = definition.VerifyContentHashes;
        _downloadCloud.IsChecked = IsDownloadCloudEnabled(definition);
        _treatCloudManaged.IsChecked = definition.TreatAsCloudManaged;
        _folders.Text = string.Join(Environment.NewLine, definition.IncludedFolders);
        _extensions.Text = string.Join(", ", definition.Extensions);

        var panel = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(18) };
        _name.MinWidth = 0;
        if (localOnly is null)
        {
            Title = "Opciones del índice del Inbox";
            panel.Children.Add(MacDialogLayout.Note("Estas opciones son solo de este Mac: los demás equipos no las ven."));
        }
        else
        {
            panel.Children.Add(MacDialogLayout.Labeled("Nombre visible", _name, 120));
            panel.Children.Add(MacDialogLayout.Note("Vacío = el nombre de la carpeta («" + _folderName + "»). Cambiarlo no toca la carpeta ni su índice."));
            panel.Children.Add(_localOnly);
            panel.Children.Add(MacDialogLayout.Note("Una base de este Mac no pasa a la configuración compartida: los demás equipos no la ven."));
        }
        panel.Children.Add(MacDialogLayout.Heading("Cómo se indexa"));
        panel.Children.Add(_recursive);
        panel.Children.Add(_namesFirst);
        panel.Children.Add(_verifyContentHashes);
        panel.Children.Add(new TextBlock
        {
            Text = "Detecta cambios en los que se conserva el tamaño y la fecha del archivo. Solo lee los archivos que ya se pueden leer localmente; los placeholders de nube siguen sujetos a la opción de descarga de abajo.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        panel.Children.Add(MacDialogLayout.Heading("Archivos en la nube"));
        panel.Children.Add(new TextBlock { Opacity = 0.8, Text = "Por omisión no se extrae contenido que pueda estar solo en línea. iCloud informa el estado mediante metadatos; los File Provider de Dropbox, Box, Google Drive, OneDrive, Nextcloud, pCloud, Proton Drive y Synology Drive se tratan como potencialmente remotos dentro de Library/CloudStorage y en sus carpetas estándar.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(_downloadCloud);
        panel.Children.Add(_treatCloudManaged);
        panel.Children.Add(new TextBlock
        {
            Text = "Activa la primera casilla solo si permites que la lectura inicie descargas y ocupe espacio local. Si esta base está en otra carpeta sincronizada personalizada, marca la segunda: se indexarán nombres y rutas, pero no se leerá el contenido hasta activar la primera.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        panel.Children.Add(MacDialogLayout.Heading("Qué se indexa"));
        panel.Children.Add(MacDialogLayout.Note("Carpetas incluidas, relativas a la raíz (vacío = todas):"));
        panel.Children.Add(_folders);
        panel.Children.Add(MacDialogLayout.Note("Extensiones (vacío = todos los tipos compatibles):"));
        panel.Children.Add(_extensions);
        panel.Children.Add(MacDialogLayout.Note("El contenido de origen no se edita. La opción solo autoriza lectura; no sincroniza ni modifica archivos."));
        panel.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        buttons.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        panel.Children.Add(buttons);
        Content = panel;
    }

    internal static bool IsDownloadCloudEnabled(IndexDefinition definition) =>
        definition.DownloadOnlineFiles || (!definition.TreatAsCloudManaged && !definition.SkipCloudPlaceholders);

    private void Save()
    {
        var folders = (_folders.Text ?? "").Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim().Replace('\\', '/').Trim('/'))
            .Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Any(value => Path.IsPathRooted(value) || value.Split('/').Any(part => part is ".." or ".")))
        {
            _error.Text = "Las carpetas incluidas deben ser rutas relativas dentro de la raíz.";
            return;
        }
        var extensions = (_extensions.Text ?? "").Split(new[] { '\r', '\n', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .ToList();
        if (extensions.Any(value => value.Contains('/') || value.Contains('\\') || value.Contains('*') || value.Contains('?')))
        {
            _error.Text = "Escribe extensiones simples, por ejemplo .pdf o docx.";
            return;
        }
        extensions = extensions.Select(value => value.StartsWith('.') ? value : "." + value)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var name = string.IsNullOrWhiteSpace(_name.Text) ? _folderName : _name.Text.Trim();
        Close(new IndexSettings(name, _recursive.IsChecked == true, _namesFirst.IsChecked == true,
            _verifyContentHashes.IsChecked == true,
            _downloadCloud.IsChecked == true, _treatCloudManaged.IsChecked == true, folders, extensions, _localOnly.IsChecked == true));
    }
}
