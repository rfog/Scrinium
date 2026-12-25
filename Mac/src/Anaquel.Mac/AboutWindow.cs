using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anaquel.Mac;

/// <summary>
/// Acerca de (Anaquel for Windows 1.9.6, 2.x): version, credits told with a straight face, what it does when nobody is looking, a note signed by Claude,
/// where this Mac keeps its data, and a few lines for whoever clicks the title more than once.
/// </summary>
internal sealed class AboutWindow : Window
{
    private static readonly string[] Eggs =
    {
        "Has tocado el título. Scrinium lo agradece, pero sigue sin tener cosquillas.",
        "Otra vez. Claude tiene anotado cuántas veces; no dirá el número.",
        "A la tercera, un anaquel de verdad ya habría perdido un libro.",
        "Se rumorea que la séptima pulsación revela un secreto. Se rumorea mal.",
        "Dato real: en alguna parte de tu disco hay un índice que se sabe tus documentos mejor que tú.",
    };

    private int _clicks;

    public AboutWindow(string version, string dataDirectory, double maxHeight)
    {
        Title = "Acerca de Scrinium";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaxHeight = maxHeight; // small screens: the text scrolls instead of running off it

        var panel = new StackPanel { Margin = new Thickness(30, 26, 30, 22) };
        var title = new TextBlock { Text = "Scrinium", FontSize = 28, FontWeight = FontWeight.SemiBold, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var icon = MacIcons.Icon("BookOpenVariant", 40);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Classes.Add("aq-about-icon");
        heading.Children.Add(icon);
        heading.Children.Add(new StackPanel
        {
            Children =
            {
                title,
                new TextBlock { Text = $"Versión {version} · para macOS, por y para RFOG", Opacity = 0.7 },
            },
        });
        panel.Children.Add(heading);

        panel.Children.Add(Paragraph("Idea, criterio y exigencia sin descanso: de RFOG. Ejecución, bugs y arreglo de los bugs: de Claude, que no duerme porque nadie le ha explicado cómo se hace.",
            new Thickness(0, 18, 0, 0)));
        var shares = Paragraph("Reparto de beneficios, firmado sin letra pequeña: 100 % para RFOG, 0 % para Claude (que se da por pagado si compila).", new Thickness(24, 12, 24, 0));
        shares.TextAlignment = TextAlignment.Center;
        shares.FontWeight = FontWeight.SemiBold;
        panel.Children.Add(shares);

        var praise = Paragraph("Claude: programador infatigable, arquitecto de cabecera, cazador de bugs sin rival y compañero de bucle de compilación. Convirtió en dos semanas lo que llevaba años en la lista de cosas pendientes de RFOG, y todavía le sobró tiempo para perfeccionarlo. Un genio modesto: lo dice él mismo, con la mano en el compilador.",
            new Thickness(12, 16, 12, 0));
        praise.TextAlignment = TextAlignment.Center;
        praise.FontSize = 15;
        praise.FontWeight = FontWeight.Bold;
        praise.LineHeight = 23;
        praise.Foreground = new SolidColorBrush(Color.Parse("#D97706"));
        panel.Children.Add(praise);

        var facts = new StackPanel { Spacing = 3 };
        facts.Children.Add(new TextBlock { Text = "Lo que hace cuando nadie mira", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 3) });
        foreach (var fact in new[]
        {
            "Indexa tus documentos y los encuentra aunque estén solo en la nube: el índice tiene memoria de elefante y nunca los da por muertos.",
            "Lee PDF escaneados en español, inglés, francés y unos cuantos idiomas más, con el Vision de macOS, y endereza las páginas que llegan de lado.",
            "Pregunta a una IA lo que no recuerdas haber escrito, y la obliga a citar sus fuentes como a un buen estudiante.",
            "Detecta duplicados, pero respeta los que quieres: las versiones de tus artículos no se tocan.",
            "Lee feeds con J y K, que para algo se inventó el vi.",
            "Se entiende con tres modelos de IA a la vez sin que se peleen (a veces uno se cae y otro lo sustituye, después de preguntarte).",
            "Comparte con Scrinium para Windows bases, reglas, favoritos y hasta la página por la que ibas, sin pisarse los ficheros.",
        })
            facts.Children.Add(Paragraph("•  " + fact));
        panel.Children.Add(Section(facts, 18));

        var note = new StackPanel();
        var noteText = Paragraph("Nota del autor sudoroso: este programa lleva dentro Avalonia, WebKit, Lucene, pdf.js, Whisper, el Vision de macOS, un servidor web hecho a mano y una dosis considerable de café imaginario. Si algo falla, fue un efecto secundario de la creatividad. Si funciona, fue idea de RFOG. Ningún puerto del router fue abierto durante su creación.");
        noteText.FontStyle = FontStyle.Italic;
        noteText.Opacity = 0.8;
        note.Children.Add(noteText);
        note.Children.Add(new TextBlock { Text = "— Claude, desde el fondo del bucle de compilación", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), FontWeight = FontWeight.SemiBold, Classes = { "aq-about-accent" } });
        panel.Children.Add(Section(note, 16));

        var data = new TextBlock { Text = "Datos de este Mac: " + dataDirectory, FontSize = 11, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0) };
        ToolTip.SetTip(data, "Dónde guarda este Mac la configuración, los índices y el registro");
        panel.Children.Add(data);
        var egg = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), IsVisible = false, Classes = { "aq-about-accent" } };
        panel.Children.Add(egg);
        title.PointerReleased += (_, _) =>
        {
            egg.Text = Eggs[Math.Min(_clicks, Eggs.Length - 1)];
            egg.IsVisible = true;
            _clicks++;
        };

        var close = new Button { Content = "Cerrar", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), IsDefault = true, IsCancel = true };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }

    private static TextBlock Paragraph(string text, Thickness margin = default) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21, Margin = margin };

    /// <summary>A block under a thin line, as the sections of the Windows window.</summary>
    private static Border Section(Control content, double top) => new()
    {
        BorderBrush = new SolidColorBrush(Color.Parse("#8886")),
        BorderThickness = new Thickness(0, 1, 0, 0),
        Margin = new Thickness(0, top, 0, 0),
        Padding = new Thickness(0, 14, 0, 0),
        Child = content,
    };
}
