using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Scrinium.Ocr.App;

/// <param name="Page">From 0.</param>
/// <param name="Level">1 = inside the one before of level 0.</param>
internal sealed record IndexRow(int Page, string Title, int Level);

/// <summary>The index of the new PDF, to be put right before it is accepted. The page of the entry one is in is seen in the window behind.</summary>
internal sealed class IndexWindow : Window
{
    sealed class Entry
    {
        public CheckBox Wanted;
        public TextBox Title, Page;
        public Button Inside;
        public Control Row;
        public int Level;
    }

    readonly List<Entry> _entries = new();
    readonly StackPanel _rows = new() { Spacing = 4 };
    readonly TextBlock _empty, _problem;
    readonly Button _accept;
    readonly int _pages;
    readonly Action<int> _look;
    readonly bool _had;

    public IndexWindow(List<IndexRow> rows, Func<List<IndexRow>> find, Func<int> current, int pages, int bookmarks, Action<int> look)
    {
        (_pages, _look, _had) = (pages, look, bookmarks > 0);
        Title = "Índice del PDF";
        (Width, Height, MinWidth, MinHeight) = (520, 640, 420, 320);
        ShowInTaskbar = false;
        _empty = new TextBlock { Text = "No se ha encontrado el comienzo de ningún capítulo. Puedes añadirlos a mano: elige la página en la otra ventana antes de abrir esta, o cambia aquí su número.", TextWrapping = TextWrapping.Wrap, Classes = { "soft" } };
        _problem = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _problem.Bind(TextBlock.ForegroundProperty, Application.Current.Resources.GetResourceObservable("WarnBrush"));

        Button Make(string text, Action does, string hint = null)
        {
            var button = new Button { Content = text };
            if (hint != null) ToolTip.SetTip(button, hint);
            button.Click += (_, _) => does();
            return button;
        }
        _accept = Make("Poner en el PDF", Accept);
        _accept.Classes.Add("accent");
        var cancel = Make("Cancelar", () => Close(null));
        cancel.IsCancel = true;
        var add = Make("Añadir una entrada", () => { var entry = Add(new(current(), "", 0), sorted: true); Changed(); entry.Title.Focus(); entry.Row.BringIntoView(); }, "En la página que se ve en la otra ventana");
        var again = Make("Buscar otra vez", () => Fill(find()), "Vuelve a la lista que encuentra el programa");
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Classes = { "soft" }, Margin = new Thickness(0, 0, 0, 10),
            Text = "Estos parecen los comienzos de los capítulos. Quita la marca a los que sobren y corrige los títulos; al entrar en uno se ve su página detrás. La flecha lo mete dentro del anterior."
                + (_had ? " El PDF ya tiene marcadores (" + bookmarks + "): esta lista los sustituye." : ""),
        };
        var below = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 0), Children = { _problem, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _accept, add, again, cancel } } } };
        DockPanel.SetDock(text, Dock.Top);
        DockPanel.SetDock(below, Dock.Bottom);
        Content = new DockPanel { Margin = new Thickness(16), Children = { text, below, new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { _empty, _rows } } } } };
        Fill(rows);
    }

    /// <returns>Null when nothing is to be changed.</returns>
    public Task<List<IndexRow>> AskAsync(Window owner)
    {
        // At the right, so that the page is seen
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = owner.PointToScreen(new Point(Math.Max(0, owner.Bounds.Width - Width - 24), 56));
        return ShowDialog<List<IndexRow>>(owner);
    }

    void Fill(List<IndexRow> rows)
    {
        _entries.Clear();
        _rows.Children.Clear();
        foreach (var row in rows) Add(row, sorted: false);
        Changed();
    }

    Entry Add(IndexRow row, bool sorted)
    {
        var entry = new Entry
        {
            Wanted = new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center },
            Title = new TextBox { Text = row.Title, PlaceholderText = "Título" }, Page = new TextBox { Text = (row.Page + 1).ToString(), Width = 56, MinWidth = 0, TextAlignment = TextAlignment.Right },
            Inside = new Button { Padding = new Thickness(8, 4) }, Level = row.Level,
        };
        AutomationProperties.SetName(entry.Wanted, "Incluir en el índice");
        AutomationProperties.SetName(entry.Title, "Título");
        AutomationProperties.SetName(entry.Page, "Página");
        ToolTip.SetTip(entry.Page, "Número de página");
        var grid = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), ColumnSpacing = 6 };
        foreach (var (control, at) in new (Control, int)[] { (entry.Wanted, 0), (entry.Inside, 1), (entry.Title, 2), (entry.Page, 3) }) { Grid.SetColumn(control, at); grid.Children.Add(control); }
        entry.Row = grid;
        entry.Wanted.IsCheckedChanged += (_, _) => Changed();
        entry.Inside.Click += (_, _) => { entry.Level = 1 - entry.Level; Changed(); };
        entry.Title.TextChanged += (_, _) => Changed();
        entry.Page.TextChanged += (_, _) => { Changed(); if (PageOf(entry) is { } page) _look(page); };
        foreach (var box in new[] { entry.Title, entry.Page }) box.GotFocus += (_, _) => { if (PageOf(entry) is { } page) _look(page); };
        var place = sorted ? _entries.FindIndex(e => PageOf(e) > row.Page) : -1;
        if (place < 0) place = _entries.Count;
        _entries.Insert(place, entry);
        _rows.Children.Insert(place, grid);
        return entry;
    }

    int? PageOf(Entry entry) => int.TryParse(entry.Page.Text, out var number) && number >= 1 && number <= _pages ? number - 1 : null;
    static bool Counts(Entry entry) => entry.Wanted.IsChecked == true;

    void Changed()
    {
        _empty.IsVisible = _entries.Count == 0;
        foreach (var entry in _entries)
        {
            entry.Title.Opacity = entry.Page.Opacity = Counts(entry) ? 1 : 0.4;
            entry.Title.Margin = new Thickness(entry.Level * 24, 0, 0, 0);
            entry.Inside.Content = entry.Level == 0 ? "→" : "←";
            var does = entry.Level == 0 ? "Meter dentro del anterior" : "Sacar al nivel principal";
            ToolTip.SetTip(entry.Inside, does);
            AutomationProperties.SetName(entry.Inside, does);
        }
        var wanted = _entries.Where(Counts).ToList();
        var bad = wanted.Any(e => PageOf(e) == null) ? $"El número de página va del 1 al {_pages}." : wanted.Any(e => string.IsNullOrWhiteSpace(e.Title.Text)) ? "Hay entradas sin título." : null;
        _problem.Text = bad ?? "";
        _problem.IsVisible = bad != null;
        _accept.IsEnabled = bad == null;
        _accept.Content = wanted.Count > 0 ? $"Poner en el PDF ({wanted.Count})" : _had ? "Dejar el PDF sin marcadores" : "Dejar sin índice";
    }

    void Accept() => Close(_entries.Where(Counts).Select(e => new IndexRow(PageOf(e).Value, e.Title.Text.Trim(), e.Level)).OrderBy(r => r.Page).ToList());
}
