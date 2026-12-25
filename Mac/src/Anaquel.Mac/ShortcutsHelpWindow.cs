using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class ShortcutsHelpWindow : Window
{
    private static ShortcutsHelpWindow? _open;

    public static void ShowSingle(Window owner, MacMachineSettings settings, string move, string copy, string go, string undo)
    {
        if (_open is { } existing) { existing.Activate(); return; }
        _open = new ShortcutsHelpWindow(settings, move, copy, go, undo) { WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _open.Closed += (_, _) => _open = null;
        _open.Show(owner);
    }

    private ShortcutsHelpWindow(MacMachineSettings settings, string move, string copy, string go, string undo)
    {
        Title = "Atajos de teclado";
        Width = 620;
        Height = 500;
        MinWidth = 480;
        MinHeight = 360;
        var panel = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(18) };
        AddSection("En cualquier aplicación", new[]
        {
            (settings.ToggleWindowHotKey, "Mostrar u ocultar Scrinium"),
            (settings.QuickCaptureHotKey, "Guardar en Inbox el texto o imagen copiados"),
            (settings.ScreenshotHotKey, "Capturar una región de pantalla en Inbox"),
            (settings.OpenFinderHotKey, "Abrir una ventana nueva del Finder (como Win+E en Windows)"),
        });
        AddSection("Con Scrinium en primer plano", new[]
        {
            ("⌘F", "Ir a la búsqueda de contenido; con el foco en la vista previa, buscar en el documento"),
            ("⌘G / ⇧⌘G", "Siguiente o anterior coincidencia en el documento"),
            ("⌘⇧F", "Buscar por nombre de fichero"),
            ("⌘O", "Añadir una carpeta indexada"),
            ("⌘R", "Actualizar el índice actual"),
            ("⌘⇧N", "Crear nota en Inbox"),
            ("⌘⇧A", "Abrir procesamiento de audio"),
            ("⌘⇧I", "Ir al Inbox local"),
            ("⌘H", "Ocultar Scrinium; volver a mostrarlo desde el icono de bandeja"),
            (move, "Mover la selección a otra carpeta"),
            (copy, "Copiar la selección a otra carpeta"),
            (go, "Ir a una carpeta"),
            (undo, "Deshacer la última operación"),
            ("Ctrl+Alt+I", "Cambiar el nombre del elemento seleccionado en una base o el Inbox usando el texto seleccionado en la vista previa; conserva la extensión"),
            ("⌘S (editor)", "Guardar el documento de texto o Markdown del Inbox que estás editando"),
            ("F3 · Mayús+F3", "Recorrer la coincidencia siguiente o anterior en la vista previa de un resultado"),
            ("Intro", "Buscar cuando el campo de búsqueda tiene el foco"),
            ("Esc (campo de búsqueda)", "Cerrar los resultados de contenido y volver a la carpeta"),
        });
        AddSection("Lista de archivos", FileListShortcutRows().ToArray());
        AddSection("Feeds (cuando no escribes en una caja de texto)", new[]
        {
            ("J · K", "Entrada siguiente · anterior"),
            ("G · Mayús+G", "Primera · última entrada"),
            ("Espacio", "Bajar una página en la vista previa; al final, pasar a la siguiente entrada"),
            ("W · F · P", "Descargar artículo completo · guardar favorito HTML · guardar PDF"),
            ("M · Mayús+A", "Marcar entrada · marcar todo el feed como leído"),
            ("O · S · T · R", "Abrir original · resumir · traducir · actualizar feed"),
        });
        foreach (var section in _sections)
        {
            panel.Children.Add(new TextBlock { Text = section.Title, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 8, 0, 2) });
            foreach (var (key, action) in section.Rows)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), Margin = new Avalonia.Thickness(0, 2) };
                row.Children.Add(new TextBlock { Text = key, FontFamily = "Menlo, monospace", FontWeight = Avalonia.Media.FontWeight.SemiBold });
                var description = new TextBlock { Text = action, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                Grid.SetColumn(description, 1);
                row.Children.Add(description);
                panel.Children.Add(row);
            }
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Capturar selección envía ⌘C a la app activa. macOS puede pedir Automatización para controlar System Events y permiso de Accesibilidad; permitir Finder es un ajuste distinto. Los atajos globales y los atajos de Scrinium se pueden cambiar desde Ajustes…",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Avalonia.Thickness(0, 8, 0, 0),
        });
        var close = new Button { Content = "Cerrar", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        Content = new ScrollViewer { Content = panel };

        void AddSection(string title, (string, string)[] rows) => _sections.Add((title, rows));
    }

    internal static IReadOnlyList<(string Key, string Action)> FileListShortcutRows() => new[]
    {
        ("Intro · doble clic", "Abrir el archivo con su aplicación; en una carpeta, entrar en ella"),
        ("⌫", "Subir a la carpeta superior"),
        ("⌘C · ⌘X · ⌘V", "Copiar, cortar y pegar archivos o carpetas con el portapapeles de Finder"),
        ("⌘⌫ · Supr", "Enviar la selección a la Papelera de Finder"),
        ("F2", "Cambiar el nombre del archivo o carpeta seleccionado"),
        ("F5", "Actualizar la lista de archivos"),
        ("⌘A", "Seleccionar todos los elementos de la lista"),
        ("Escribir letras", "Saltar al primer nombre que empiece por esas letras"),
    };

    private readonly List<(string Title, (string, string)[] Rows)> _sections = new();
}
