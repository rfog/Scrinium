using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class ConfigurationImportConfirmationDialog : Window
{
    private readonly CheckBox? _applyStartAtLogin;
    private readonly CheckBox? _applyCloudDownloadPermissions;

    public bool ApplyImportedStartAtLogin => _applyStartAtLogin?.IsChecked == true;
    public bool ApplyImportedCloudDownloadPermissions => _applyCloudDownloadPermissions?.IsChecked == true;

    public ConfigurationImportConfirmationDialog(int bases, int feeds, int automaticRules,
        bool? importedStartAtLogin = null, bool canApplyStartAtLogin = false, int importedCloudDownloadPermissions = 0)
    {
        Title = "Importar configuración";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Se reemplazarán los ajustes locales con el archivo seleccionado: {bases} base(s), {feeds} feed(s) y {automaticRules} regla(s). Si hay un perfil compartido activo, se actualizará con estos ajustes. Se conservarán las claves del Llavero, el Inbox, los índices y la carpeta vigilada locales; se descartará el historial de deshacer importado. Al migrar desde Windows, las rutas que no existen en este Mac se omiten y, si no queda ninguna base utilizable, se conservan las actuales. Las reglas generales se aplican a archivos seleccionados en bases o Inbox y sus destinos deben existir como alias configurado o ruta absoluta. Los atajos específicos de Windows no se migran. Las carpetas base y sus documentos no se copian ni se modifican.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        if (importedStartAtLogin is not null && canApplyStartAtLogin)
        {
            _applyStartAtLogin = new CheckBox
            {
                Content = importedStartAtLogin.Value
                    ? "Aplicar la preferencia de Windows: abrir Scrinium al iniciar sesión en macOS"
                    : "Aplicar la preferencia de Windows: no abrir Scrinium al iniciar sesión en macOS",
                IsChecked = false,
            };
            panel.Children.Add(_applyStartAtLogin);
            panel.Children.Add(new TextBlock
            {
                Text = "Si no marcas esta opción, se conservará la preferencia de inicio de sesión que ya tiene este Mac.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Opacity = 0.8,
            });
        }
        if (importedCloudDownloadPermissions > 0)
        {
            _applyCloudDownloadPermissions = new CheckBox
            {
                Content = $"Aplicar también el permiso para descargar archivos de nube al indexar ({importedCloudDownloadPermissions} base(s))",
                IsChecked = false,
            };
            panel.Children.Add(_applyCloudDownloadPermissions);
            panel.Children.Add(new TextBlock
            {
                Text = "Si no marcas esta opción, se conservan los permisos de este Mac; las bases nuevas quedan solo por nombre hasta que autorices la descarga en sus opciones.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Opacity = 0.8,
            });
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 90 };
        var apply = new Button { Content = "Importar", MinWidth = 100 };
        cancel.Click += (_, _) => Close(false);
        apply.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
