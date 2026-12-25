using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class SearchHelpWindow : Window
{
    private static SearchHelpWindow? _open;
    private static readonly (string Example, string Meaning)[] Rows =
    {
        ("casa jardín", "Ambos términos (AND por defecto)."),
        ("\"casa de campo\"", "La frase exacta."),
        ("casa OR jardín", "Uno u otro; OR debe ir en mayúsculas."),
        ("casa -jardín", "Excluir un término."),
        ("+casa jardín", "Hacer obligatorio un término."),
        ("(casa OR piso) AND jardín", "Agrupar expresiones."),
        ("jard*  ·  *ardín", "Comodín de varias letras, también al principio."),
        ("ca?a", "Comodín de una letra."),
        ("jardin~", "Palabra parecida; tolera algunas erratas."),
        ("\"casa jardín\"~5", "Proximidad (como NEAR): hasta 5 palabras entre ellas (3 si van en el orden contrario)."),
        ("casa^3 jardín", "Dar más peso a un término."),
        ("name:factura", "Buscar solo en el nombre del fichero."),
        ("content:factura", "Buscar solo en el contenido."),
        ("ext:pdf", "Limitar a PDF; puede combinarse con términos."),
    };

    public static void ShowSingle(Window owner)
    {
        if (_open is { IsVisible: true }) { _open.Activate(); return; }
        var window = new SearchHelpWindow();
        _open = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_open, window)) _open = null; };
        window.Show(owner);
    }

    private SearchHelpWindow()
    {
        Title = "Sintaxis de búsqueda";
        Width = 650;
        Height = 560;
        MinWidth = 560;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(18) };
        content.Children.Add(new TextBlock { Text = "Buscar en el contenido y los nombres", FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Añade términos para afinar. El buscador ignora mayúsculas y acentos; no reduce las palabras a su raíz.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*"), RowSpacing = 2, ColumnSpacing = 16 };
        foreach (var row in Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var example = new TextBlock { Text = row.Example, FontFamily = "Menlo, monospace", Margin = new Avalonia.Thickness(0, 4), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var meaning = new TextBlock { Text = row.Meaning, Margin = new Avalonia.Thickness(0, 4), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            Grid.SetRow(example, grid.RowDefinitions.Count - 1);
            Grid.SetRow(meaning, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(meaning, 1);
            grid.Children.Add(example);
            grid.Children.Add(meaning);
        }
        content.Children.Add(grid);
        content.Children.Add(new TextBlock
        {
            Text = "AND, OR y NOT van en mayúsculas. Si la consulta tiene errores de sintaxis (por ejemplo, un paréntesis sin cerrar), se busca como texto literal. Ruta, tamaño y fecha no se buscan con esta sintaxis.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Avalonia.Thickness(0, 6, 0, 0),
        });
        var close = new Button { Content = "Cerrar", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
        close.Click += (_, _) => Close();
        content.Children.Add(close);
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
    }
}
