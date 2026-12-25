using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Scrinium.Core;
using Scrinium.Core.Projects;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

/// <summary>What the «Documentalista» needs from the main window.</summary>
internal sealed class ProjectHost
{
    public required IndexCatalog Index { get; init; }
    public required Func<ProjectPlaces> Places { get; init; }

    /// <summary>The model of the task; throws, with what to do about it, when there is none.</summary>
    public required Func<Task<AiClientSelection>> CreateClient { get; init; }
    public required Func<bool> UsesLocalModel { get; init; }

    /// <summary>The server that searches by meaning, or null when its address or password is missing. Asks the Keychain: not for the interface thread.</summary>
    public required Func<MeaningServer?> OpenServer { get; init; }
    public required Func<string, string?> LinkTo { get; init; }

    /// <summary>The groups of the tree, by the folders of their bases and by their names.</summary>
    public required Func<IReadOnlyList<BaseGroup>> Groups { get; init; }
    public required Func<List<(string Name, List<string> Bases)>> GroupsByName { get; init; }

    /// <summary>Called with a folder before it is read: offers, over the window given, to save what is being edited in it; false = the user wants to stop.</summary>
    public required Func<string, Window, Task<bool>> SettleEdits { get; init; }

    /// <summary>Shows a document in the main window.</summary>
    public required Action<string> Show { get; init; }

    /// <summary>Opens «Preguntar» with those files as the only place to look.</summary>
    public required Func<IReadOnlyList<string>, Task> Ask { get; init; }

    /// <summary>Asks over the window given where to, and moves the project there, closing it.</summary>
    public required Func<string, Window, Task> Archive { get; init; }
}

/// <summary>A line of the results: a topic with its documents, or a document.</summary>
internal sealed class ProjectResultRow : INotifyPropertyChanged
{
    private string _label = "";
    private bool _expanded;

    public string Label { get => _label; set { _label = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label))); } }
    public bool IsExpanded { get => _expanded; set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); } }
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Which of the two groups that are not a topic.</summary>
    public string? Group;

    /// <summary>The title of a topic, which its label has with the number of documents.</summary>
    public string Title = "";

    /// <summary>What it says without documents.</summary>
    public string Empty = "nada";
    public string Detail { get; init; } = "";
    public ObservableCollection<ProjectResultRow> Children { get; } = new();

    /// <summary>The document (null in a topic, or when it is not on this Mac).</summary>
    public string? FullPath;
    public ProjectHit? Hit;

    /// <summary>How the project names a discarded document, which may not be on this Mac.</summary>
    public string? DiscardedName;

    /// <summary>A source of the project, in the group of what the user keeps.</summary>
    public ProjectSource? Source;

    public bool IsDocument => Hit is not null || DiscardedName is not null || Source is not null;
    public override string ToString() => Label;
}

/// <summary>
/// «Documentalista» of a project, as in Scrinium for Windows: the topics the model sees in what the user is writing, which the user corrects,
/// and the documents of the chosen bases about each one. What is chosen here is kept in the project's own file.
/// </summary>
internal sealed class ProjectWindow : Window
{
    private const string Discarded = "Descartados", Kept = "Sirven";

    private readonly ProjectHost _host;
    private readonly ProjectPlaces _places;
    private readonly ObservableCollection<ProjectResultRow> _results = new();
    private readonly List<CheckBox> _bases = new();
    private readonly List<(CheckBox Heading, List<CheckBox> Bases)> _groups = new();
    private readonly DispatcherTimer _saveSoon = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private Project _project;
    private CancellationTokenSource? _cts;
    private bool _loading, _cloudAccepted, _toggling;

    private readonly CheckBox _allBases = new() { Content = "Todas las bases y el Inbox", VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _basesPanel = new() { Margin = new Thickness(8, 4) };
    private readonly TextBox _instructions = Field("Instrucciones (opcional): qué te interesa y qué no", "Instrucciones", multiline: true);
    private readonly TextBox _ideas = Field("Si trata de varias cosas a la vez: una por línea", "Ideas que deben estar todas", multiline: true);
    private readonly TextBox _subject = Field("De qué trata todo: palabras separadas por comas", "Palabras del asunto", multiline: false);
    private readonly Button _propose = new() { Content = "Proponer temas" };
    private readonly Button _addTopic = new() { Content = "Añadir un tema a mano" };
    private readonly StackPanel _topicsPanel = new();
    private readonly TextBlock _noTopics = new()
    {
        Text = "Aún no hay temas. Pulsa «Proponer temas» para que la IA los saque de lo que has escrito, o añádelos a mano con +. Podrás corregirlos antes de buscar.",
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14), Opacity = 0.7,
    };
    private readonly CheckBox _meaning = new() { Content = "Buscar también por el significado", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _meaningBases = new() { Content = "Bases…" };
    private readonly Button _search = new() { Content = "Buscar documentos" };

    private readonly Grid _resultsPane = new() { RowDefinitions = new RowDefinitions("Auto,3*,8,2*,Auto,Auto") };
    private readonly TextBlock _warnings = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 8), IsVisible = false };
    private readonly TreeView _tree = new() { SelectionMode = SelectionMode.Single };
    private readonly SelectableTextBlock _passage = new() { Margin = new Thickness(12, 8), TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer _passageScroll = new();
    private readonly Button _show = new() { Content = "Ver en Scrinium" };
    private readonly Button _open = new() { Content = "Abrir" };
    private readonly Button _keep = new() { Content = "Sirve" };
    private readonly Button _discard = new() { Content = "Descartar" };
    private readonly Button _note = new() { Content = "Nota de fuentes" };
    private readonly Button _report = new() { Content = "Hacer informe" };
    private readonly Button _ask = new() { Content = "Preguntar a las fuentes" };
    private readonly Button _archive = new() { Content = "Cerrar proyecto…" };
    private readonly CheckBox _newOnly = new();
    private DateTime? _lastReport;

    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, Width = 120, MinWidth = 0, Height = 4, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Button _cancel = new() { Content = "Parar", IsVisible = false };

    public string Folder => _project.Folder;

    public ProjectWindow(ProjectHost host, Project project)
    {
        _host = host;
        _places = host.Places();
        _project = project;
        Width = 1240;
        Height = 800;
        MinWidth = 860;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildLayout();
        ShowProject(project);

        _saveSoon.Tick += (_, _) => SaveNow();
        // Avalonia raises TextChanged after the text is set, not inside the assignment, so _loading does not cover it: compare with what the project has
        _instructions.TextChanged += (_, _) => { if ((_instructions.Text ?? "") == (_project.Instructions ?? "")) return; _project.Instructions = _instructions.Text ?? ""; Changed(); };
        _subject.TextChanged += (_, _) =>
        {
            var words = ProjectTopics.CleanTerms((_subject.Text ?? "").Split(',', ';', '\n'));
            if (words.SequenceEqual(_project.Subject)) return;
            _project.Subject = words;
            Changed();
        };
        _ideas.TextChanged += (_, _) =>
        {
            var ideas = ProjectTopics.IdeasIn(_ideas.Text ?? "");
            if (IdeasText(ideas) == IdeasText(_project.Ideas)) return;
            _project.Ideas = ideas;
            Changed();
        };
        _meaningBases.Click += async (_, _) => await OpenMeaningBasesAsync();
        _meaning.Click += (_, _) => { _project.Meaning = _meaning.IsChecked == true; Changed(); };
        _allBases.Click += (_, _) => BasesChanged();
        _addTopic.Click += (_, _) =>
        {
            var topic = new ProjectTopic();
            _project.Topics.Add(topic);
            AddTopicRow(topic).Focus();
            TopicsChanged();
        };
        _propose.Click += async (_, _) => await RunAsync(ProposeAsync);
        _search.Click += async (_, _) => await RunAsync(SearchAsync);
        _report.Click += async (_, _) => await RunAsync(ReportAsync);
        _cancel.Click += (_, _) => _cts?.Cancel();
        _ask.Click += async (_, _) =>
        {
            var files = _project.Sources.Select(source => _places.Resolve(source.Path)).Where(path => path is not null && File.Exists(path)).Select(path => path!).ToList();
            if (files.Count == 0) { _status.Text = _project.Sources.Count == 0 ? "Para preguntar, marca antes con «Sirve» algún documento." : "Ninguna de las fuentes está en este equipo."; return; }
            if (files.Count < _project.Sources.Count) _status.Text = "Sin contar con " + (_project.Sources.Count - files.Count) + " fuente(s) que no están en este equipo.";
            await _host.Ask(files);
        };
        _archive.Click += async (_, _) => await ToggleAsync(async () =>
        {
            if (_cts is not null || !await _host.SettleEdits(_project.Folder, this)) return;
            if (_saveSoon.IsEnabled) SaveNow();
            await _host.Archive(_project.Folder, this);
        });
        _tree.SelectionChanged += (_, _) => ShowSelected();
        _tree.DoubleTapped += (_, e) => { if (Selected is { IsDocument: true }) { ShowInMain(); e.Handled = true; } };
        // In the whole side of the results, so that they still work after pressing one of its buttons; there is nowhere to write in it
        _resultsPane.AddHandler(KeyDownEvent, OnResultsKey, RoutingStrategies.Tunnel);
        _show.Click += (_, _) => ShowInMain();
        _open.Click += (_, _) => OpenOutside();
        _discard.Click += async (_, _) => await ToggleAsync(ToggleDiscardedAsync);
        _keep.Click += async (_, _) => await ToggleAsync(ToggleKeptAsync);
        _note.Click += (_, _) =>
        {
            var note = ProjectNote.PathIn(_project.Folder);
            if (File.Exists(note)) _host.Show(note); else _status.Text = "Todavía no hay nota: marca con «Sirve» algún documento.";
        };

        // Another computer may have changed the project while this window was open
        Activated += (_, _) =>
        {
            if (_cts is not null || _saveSoon.IsEnabled || _toggling) return;
            try
            {
                if (!_project.ChangedOutside()) return;
                ShowProject(Project.Load(_project.Folder));
                _status.Text = "El proyecto ha cambiado en otro equipo: se muestra como está ahora.";
            }
            catch (Exception ex) { MacAppLog.Warn("Documentalista: " + ex); _status.Text = ex.Message; }
        };
        Closing += (_, _) => { _cts?.Cancel(); if (_saveSoon.IsEnabled) SaveNow(); };
    }

    // ---- the window ----

    private static TextBox Field(string hint, string name, bool multiline)
    {
        var box = new TextBox { PlaceholderText = hint, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap, MaxHeight = 96 };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static Border Boxed(Control content) => new() { Child = content, BorderThickness = new Thickness(1), BorderBrush = Line, CornerRadius = new CornerRadius(4) };

    private static readonly IBrush Line = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));

    private void BuildLayout()
    {
        ToolTip.SetTip(_ideas, "Para lo que trata de dos o tres cosas a la vez, como Verne y España. Una idea en cada línea, la principal primero, con sus palabras en cualquier idioma separadas por comas («España, español, Spain, Spanish, Espagne»). Lo que hable de todas a la vez sale en un grupo aparte, «Lo central», y los temas solo traen documentos que hablen de la primera. Si está vacío, decide el asunto");
        ToolTip.SetTip(_subject, "Las palabras que nombran aquello de lo que escribes, en cualquier idioma («jenever, genever, Schiedam»). Un documento solo sale si tiene alguna de ellas cerca de las palabras de un tema. Si está vacío, «Proponer» lo rellena; sin ellas, sale cualquier documento con una palabra de un tema. Si has puesto ideas, estas palabras solo ayudan a ordenar");
        ToolTip.SetTip(_propose, "El modelo de IA lee la carpeta del proyecto y propone de qué buscar documentos. Los temas que ya hay no se tocan: solo añade los nuevos, y el asunto si está vacío");
        ToolTip.SetTip(_meaning, "Pregunta además a Scrinium Server, que encuentra documentos que hablan del tema con otras palabras. Solo conoce las bases elegidas con «Bases…». Si no responde, se busca solo por palabras. Nada sale a la nube");
        ToolTip.SetTip(_meaningBases, "Elegir qué bases prepara el servidor para buscar por el significado, y ver cómo van");
        ToolTip.SetTip(_search, "Buscar en las bases elegidas los documentos de cada tema marcado");
        ToolTip.SetTip(_show, "Ver el documento en la ventana de Scrinium (doble clic)");
        ToolTip.SetTip(_open, "Abrir el documento con su programa");
        ToolTip.SetTip(_keep, "Guardar este documento como fuente del proyecto: queda en la nota «Fuentes», con su enlace y este fragmento. Tecla S");
        ToolTip.SetTip(_discard, "No volver a mostrar este documento en este proyecto (no lo borra). Tecla D o Suprimir");
        ToolTip.SetTip(_note, "Ver en Scrinium la nota con los documentos que has marcado con «Sirve» (Informes/Fuentes.md)");
        ToolTip.SetTip(_report, "El modelo de IA lee los documentos marcados con «Sirve» y escribe un informe nuevo en la carpeta Informes del proyecto: qué dice cada tema, lo que no está en tu borrador y lo que lo contradice, con enlaces a las fuentes. Los informes anteriores no se tocan");
        MacIcons.WithIcon(_propose, "LightbulbOnOutline");
        MacIcons.Iconize(_addTopic, "Plus");
        MacIcons.WithIcon(_search, "Magnify");
        _search.Classes.Add("accent");
        MacIcons.WithIcon(_show, "FileFindOutline");
        MacIcons.WithIcon(_open, "OpenInNew");
        MacIcons.WithIcon(_keep, "CheckBold", label => label.StartsWith("Ya no", StringComparison.Ordinal) ? "Undo" : null);
        MacIcons.WithIcon(_discard, "EyeOffOutline", label => label.StartsWith("Recuperar", StringComparison.Ordinal) ? "Undo" : null);
        MacIcons.WithIcon(_note, "NoteTextOutline");
        MacIcons.WithIcon(_report, "FileDocumentEditOutline");
        ToolTip.SetTip(_ask, "Hacer una pregunta a la IA solo sobre los documentos marcados con «Sirve»");
        ToolTip.SetTip(_archive, "Has terminado: mueve la carpeta del proyecto, con todo lo que tiene, del Inbox a la carpeta de una base que elijas. Se puede reabrir");
        ToolTip.SetTip(_newOnly, "Busca solo en los documentos que han llegado a las bases o han cambiado desde que hiciste el último informe, y sin los que ya has marcado con «Sirve». Antes hay que hacer un informe");

        // What to look for, and where
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,*,Auto,Auto,Auto"), RowSpacing = 8 };
        void AddRow(Control control, int row) { Grid.SetRow(control, row); left.Children.Add(control); }
        var where = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        where.Children.Add(Label("Buscar en"));
        where.Children.Add(_allBases);
        AddRow(where, 0);
        AddRow(Boxed(new ScrollViewer { Content = _basesPanel, MaxHeight = 130 }), 1);
        AddRow(_instructions, 2);
        AddRow(Labeled("Ideas", _ideas), 3);
        AddRow(Labeled("Asunto", _subject), 4);
        var topicsHead = new DockPanel { LastChildFill = false };
        var topicsLabel = Label("Temas");
        DockPanel.SetDock(topicsLabel, Dock.Left);
        DockPanel.SetDock(_addTopic, Dock.Right);
        DockPanel.SetDock(_propose, Dock.Right);
        topicsHead.Children.Add(topicsLabel);
        topicsHead.Children.Add(_addTopic);
        topicsHead.Children.Add(_propose);
        AddRow(topicsHead, 5);
        AddRow(Boxed(new Panel { Children = { _noTopics, new ScrollViewer { Content = _topicsPanel } } }), 6);
        var meaningRow = new DockPanel();
        DockPanel.SetDock(_meaningBases, Dock.Right);
        meaningRow.Children.Add(_meaningBases);
        meaningRow.Children.Add(_meaning);
        AddRow(meaningRow, 7);
        _search.HorizontalAlignment = HorizontalAlignment.Stretch;
        _search.HorizontalContentAlignment = HorizontalAlignment.Center;
        AddRow(_newOnly, 8);
        AddRow(_search, 9);

        // What was found
        _tree.ItemsSource = _results;
        _tree.ItemTemplate = new FuncTreeDataTemplate<ProjectResultRow>((row, _) =>
        {
            var panel = new StackPanel { Margin = new Thickness(0, 2) };
            if (row is null) return panel;
            var label = new TextBlock { FontWeight = row.IsDocument ? FontWeight.Normal : FontWeight.SemiBold };
            label.Bind(TextBlock.TextProperty, new Binding(nameof(ProjectResultRow.Label)));
            panel.Children.Add(label);
            if (row.Detail.Length > 0)
            {
                var detail = new TextBlock { Text = row.Detail, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(detail, row.Detail);
                panel.Children.Add(detail);
            }
            return panel;
        }, row => row.Children);
        _tree.Styles.Add(new Style(selector => selector.OfType<TreeViewItem>())
        {
            Setters = { new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(ProjectResultRow.IsExpanded)) { Mode = BindingMode.TwoWay }) },
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_tree, "Documentos encontrados");
        _passageScroll.Content = _passage;
        void AddResult(Control control, int row) { Grid.SetRow(control, row); _resultsPane.Children.Add(control); }
        AddResult(_warnings, 0);
        AddResult(Boxed(_tree), 1);
        AddResult(new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent }, 2);
        AddResult(Boxed(_passageScroll), 3);
        _resultsPane.RowDefinitions[3].MinHeight = 90;
        AddResult(new TextBlock
        {
            Text = "Teclas:  S  sirve / ya no sirve  ·  D o Suprimir  descartar y pasar al siguiente  ·  ↑ ↓  cambiar de documento  ·  Intro  ver en Scrinium",
            FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        }, 4);
        var actions = MacIcons.Row(_show, _open, _keep, _discard, _note, _report, _ask, _archive);
        actions.Margin = new Thickness(0, 8, 0, 0);
        AddResult(actions, 5);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("440,12,*"), Margin = new Thickness(12, 10) };
        body.ColumnDefinitions[0].MinWidth = 320;
        body.ColumnDefinitions[2].MinWidth = 380;
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(_resultsPane, 2);
        body.Children.Add(left);
        body.Children.Add(splitter);
        body.Children.Add(_resultsPane);

        var foot = new DockPanel { MinHeight = 28 };
        DockPanel.SetDock(_cancel, Dock.Right);
        DockPanel.SetDock(_busy, Dock.Right);
        foot.Children.Add(_cancel);
        foot.Children.Add(_busy);
        foot.Children.Add(_status);
        var footer = new Border { Child = foot, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Line, Padding = new Thickness(12, 6) };
        DockPanel.SetDock(footer, Dock.Bottom);
        Content = new DockPanel { Children = { footer, body } };
    }

    private static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private static Grid Labeled(string text, Control field)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("60,*") };
        grid.Children.Add(Label(text));
        Grid.SetColumn(field, 1);
        grid.Children.Add(field);
        return grid;
    }

    private void OnResultsKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || Selected is not { IsDocument: true } row) return;
        // Intro on a button presses it
        if (e.Key == Key.Enter && _tree.IsKeyboardFocusWithin) { e.Handled = true; ShowInMain(); }
        else if (e.Key == Key.S && row.DiscardedName is null) { e.Handled = true; _ = ToggleAsync(ToggleKeptAsync); }
        else if (e.Key is Key.D or Key.Delete or Key.Back && row.Hit is not null) { e.Handled = true; _ = ToggleAsync(ToggleDiscardedAsync); }
    }

    // ---- the project ----

    private static string IdeasText(IEnumerable<List<string>> ideas) => string.Join("\n", ideas.Select(idea => string.Join(", ", idea)));

    private void ShowProject(Project project)
    {
        _loading = true;
        _project = project;
        Title = project.Name + " · Documentalista";
        _instructions.Text = project.Instructions;
        _subject.Text = string.Join(", ", project.Subject);
        _ideas.Text = IdeasText(project.Ideas);
        _meaning.IsChecked = project.Meaning;
        _topicsPanel.Children.Clear();
        foreach (var topic in project.Topics) AddTopicRow(topic);
        FillBases();
        var last = ProjectResults.Load(project, _places);
        ShowWarnings(last?.Findings.Warnings ?? new List<string>());
        ShowFindings(last?.Findings ?? new ProjectFindings());
        _loading = false;
        TopicsChanged(save: false);
        ShowSelected();
        ShowLastReport();
        _newOnly.IsChecked = _lastReport is not null && last?.Saved.Since is not null;
        _status.Text = last is not null ? (last.Value.Saved.Since is { } since ? "Lo nuevo desde el " + since.ToLocalTime().ToString("dd/MM/yyyy") + ", buscado el " : "Lo que se encontró el ") + last.Value.Saved.At.ToLocalTime().ToString("dd/MM/yyyy 'a las' HH:mm") + ". Para ponerlo al día, «Buscar documentos»."
            : project.Topics.Count == 0 ? "Empieza por «Proponer temas»." : "Revisa los temas y pulsa «Buscar documentos».";
    }

    private void FillBases()
    {
        _basesPanel.Children.Clear();
        _bases.Clear();
        _groups.Clear();
        _allBases.IsChecked = _project.Bases.Count == 0;
        var definitions = _host.Index.Definitions();
        CheckBox Add(Scrinium.Search.IndexDefinition definition, double indent = 0) =>
            AddBase(definition.Name + (_host.Index.MetadataFor(definition) is not null ? "" : " (sin índice)"), _places.Name(definition.BaseRoot), definition.BaseRoot,
                _places.Contains(_project.Bases, definition.BaseRoot), indent);
        // The groups with their bases under them, then the rest
        var rest = definitions.ToList();
        foreach (var group in _host.Groups())
        {
            var members = rest.Where(definition => group.Bases.Any(root => FileOps.SamePath(root, definition.BaseRoot))).ToList();
            if (members.Count == 0) continue;
            rest.RemoveAll(members.Contains);
            var heading = new CheckBox { Content = new TextBlock { Text = "Grupo «" + group.Name + "»" } };
            ToolTip.SetTip(heading, "Marca o desmarca todas las bases del grupo");
            _basesPanel.Children.Add(heading);
            var boxes = members.Select(definition => Add(definition, 22)).ToList();
            _groups.Add((heading, boxes));
            heading.Click += (_, _) =>
            {
                var tick = boxes.Any(box => box.IsChecked != true);
                foreach (var box in boxes) box.IsChecked = tick;
                BasesChanged();
            };
        }
        foreach (var definition in rest) Add(definition);
        // Chosen on another computer and not here: shown, so that it is not a surprise, and kept
        foreach (var name in _project.Bases.Where(chosen => _places.Resolve(chosen) is not { } local || !definitions.Any(definition => FileOps.SamePath(definition.BaseRoot, local))).ToList())
            AddBase(name + " (no está en este equipo)", name, name, true);
        UpdateBases();
    }

    private CheckBox AddBase(string label, string name, string tip, bool chosen, double indent = 0)
    {
        var box = new CheckBox { Content = label, Tag = name, IsChecked = chosen, Margin = new Thickness(indent, 0, 0, 0) };
        ToolTip.SetTip(box, tip);
        box.Click += (_, _) => BasesChanged();
        _bases.Add(box);
        _basesPanel.Children.Add(box);
        return box;
    }

    private void BasesChanged()
    {
        _project.Bases = _allBases.IsChecked == true ? new List<string>() : _bases.Where(box => box.IsChecked == true).Select(box => (string)box.Tag!).ToList();
        UpdateBases();
        Changed();
    }

    private void UpdateBases()
    {
        _basesPanel.IsEnabled = _allBases.IsChecked != true;
        foreach (var (heading, boxes) in _groups)
        {
            var chosen = boxes.Count(box => box.IsChecked == true);
            heading.IsChecked = chosen == boxes.Count ? true : chosen == 0 ? false : null;
        }
    }

    /// <returns>The box of its title.</returns>
    private TextBox AddTopicRow(ProjectTopic topic)
    {
        var enabled = new CheckBox { IsChecked = topic.Enabled, VerticalAlignment = VerticalAlignment.Top, MinWidth = 0, Margin = new Thickness(0, 0, 6, 0) };
        ToolTip.SetTip(enabled, "Buscar este tema");
        AutomationProperties.SetName(enabled, "Buscar «" + topic.Title + "»");
        var title = new TextBox { Text = topic.Title, FontWeight = FontWeight.SemiBold, PlaceholderText = "Título del tema" };
        AutomationProperties.SetName(title, "Título del tema");
        var terms = new TextBox { Text = string.Join(", ", topic.Terms), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), PlaceholderText = "Palabras que buscar, separadas por comas" };
        AutomationProperties.SetName(terms, "Palabras del tema");
        ToolTip.SetTip(terms, "Palabras o expresiones separadas por comas, en cualquier idioma. Basta con que un documento tenga una; cuantas más tenga juntas, más arriba sale");
        var remove = new Button { Content = "Quitar este tema", VerticalAlignment = VerticalAlignment.Top };
        MacIcons.Iconize(remove, "Close");
        enabled.Click += (_, _) => { topic.Enabled = enabled.IsChecked == true; Changed(); };
        title.TextChanged += (_, _) => { if ((title.Text ?? "") == topic.Title) return; topic.Title = title.Text ?? ""; Changed(); };
        terms.TextChanged += (_, _) =>
        {
            var words = ProjectTopics.CleanTerms((terms.Text ?? "").Split(',', ';', '\n'));
            if (words.SequenceEqual(topic.Terms)) return;
            topic.Terms = words;
            Changed();
        };
        var fields = new StackPanel { Children = { title, terms } };
        Grid.SetColumn(fields, 1);
        Grid.SetColumn(remove, 2);
        var row = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Line, Padding = new Thickness(8, 6),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { enabled, fields, remove } },
        };
        remove.Click += (_, _) => { _project.Topics.Remove(topic); _topicsPanel.Children.Remove(row); TopicsChanged(); };
        _topicsPanel.Children.Add(row);
        return title;
    }

    private void TopicsChanged(bool save = true)
    {
        _noTopics.IsVisible = _project.Topics.Count == 0;
        _propose.Content = _project.Topics.Count == 0 ? "Proponer temas" : "Proponer más temas";
        if (save) Changed();
    }

    private void Changed()
    {
        if (_loading) return;
        _saveSoon.Stop();
        _saveSoon.Start();
    }

    private void SaveNow()
    {
        _saveSoon.Stop();
        try
        {
            // Moved or deleted with the window open: writing would bring the folder back with only this file in it
            if (!Directory.Exists(_project.Folder)) { _status.Text = "La carpeta del proyecto ya no está en " + _project.Folder + ": cierra esta ventana y ábrela desde su sitio nuevo."; return; }
            _project.Save();
        }
        catch (Exception ex) { MacAppLog.Warn("Documentalista, guardar: " + ex); _status.Text = "No se pudo guardar el proyecto: " + ex.Message; }
    }

    private async Task OpenMeaningBasesAsync()
    {
        MeaningServer? server;
        try { server = await Task.Run(_host.OpenServer); }
        catch (Exception ex) { _status.Text = "No se pudo consultar el Llavero: " + ex.Message; return; }
        if (server is null) { _status.Text = "Pon antes la dirección y la contraseña del servidor en Ajustes ▸ Servidor de Scrinium…"; return; }
        await new MeaningBasesWindow(server, _host.GroupsByName()).ShowDialog(this);
    }

    // ---- the work ----

    private void UpdateWorking()
    {
        var idle = _cts is null;
        _propose.IsEnabled = _search.IsEnabled = _report.IsEnabled = _ask.IsEnabled = _archive.IsEnabled = _addTopic.IsEnabled = _subject.IsEnabled = _ideas.IsEnabled = _topicsPanel.IsEnabled = idle;
        _busy.IsVisible = _cancel.IsVisible = !idle;
        ShowSelected();
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (_cts is not null || _toggling) return;
        if (_saveSoon.IsEnabled) SaveNow();
        _cts = new CancellationTokenSource();
        UpdateWorking();
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { _status.Text = "Parado."; }
        catch (Exception ex) { MacAppLog.Warn("Documentalista: " + ex); _status.Text = ex.Message; }
        finally
        {
            _cts.Dispose();
            _cts = null;
            UpdateWorking();
        }
    }

    private void Progress(string message) => Dispatcher.UIThread.Post(() => { if (_cts is not null) _status.Text = message; });

    private async Task ProposeAsync(CancellationToken ct)
    {
        if (!await _host.SettleEdits(_project.Folder, this)) { _status.Text = "Parado."; return; }
        if (await ModelAsync("el texto de la carpeta del proyecto") is not { } ai) return;

        _status.Text = "Leyendo la carpeta del proyecto…";
        var started = Stopwatch.StartNew();
        var folder = _project.Folder;
        var text = await Task.Run(() => ProjectText.Read(_host.Index, folder, ct), ct);
        if (text.Files.Count == 0) { _status.Text = "La carpeta del proyecto no tiene todavía ningún texto. Escribe algo en ella y vuelve a probar."; return; }
        var instructions = _project.Instructions;
        var (topics, subject, ideas, cut) = await Task.Run(() => ProjectTopics.ProposeAsync(ai.Client, ai.Model, text, instructions, Progress, ct), ct);
        ct.ThrowIfCancellationRequested();

        var added = ProjectTopics.Merge(_project.Topics, topics);
        foreach (var topic in _project.Topics.Skip(_project.Topics.Count - added).ToList()) AddTopicRow(topic);
        var newSubject = _project.Subject.Count == 0 && subject.Count > 0;
        if (newSubject) { _project.Subject = subject; _subject.Text = string.Join(", ", subject); } // what the user has written there is left alone
        var newIdeas = _project.Ideas.Count == 0 && ideas.Count > 0;
        if (newIdeas) { _project.Ideas = ideas; _ideas.Text = IdeasText(ideas); }
        TopicsChanged();
        SaveNow();
        var seconds = started.Elapsed.TotalSeconds.ToString("0");
        MacAppLog.Info($"Documentalista: «{_project.Name}», {added} tema(s) nuevos de {text.Files.Count} fichero(s), con {ai.Client.DisplayName} ({ai.ActiveModel}) en {seconds} s");
        _status.Text = (added == 0 ? "No ha salido ningún tema que no estuviera ya." : added + (added == 1 ? " tema nuevo" : " temas nuevos") + " en " + seconds + " s.") +
            (newSubject ? " También ha propuesto las palabras del asunto: son las que más deciden lo que sale." : "") + (newIdeas ? " Y las ideas que deben estar a la vez en «" + Project.CentralName + "»." : "") +
            " Corrígelo y pulsa «Buscar documentos»." + (cut ? " Había ficheros muy largos: de esos solo se ha leído el principio." : "") +
            (text.WithoutText.Count > 0 ? " Sin texto que leer: " + string.Join(", ", text.WithoutText.Take(3)) + (text.WithoutText.Count > 3 ? "…" : "") + "." : "");
    }

    /// <summary>The model of the «Documentalista»; null when it is in the cloud and the user does not want to send it <paramref name="what"/>.</summary>
    private async Task<AiClientSelection?> ModelAsync(string what)
    {
        if (!_host.UsesLocalModel() && !_cloudAccepted)
        {
            if (!await ConfirmDialog.AskAsync(this, "Documentalista", "El modelo elegido para el Documentalista no está en tu equipo, sino en la nube: se le enviará " + what +
                    ".\n\n¿Seguir?\n\n(El modelo se elige en Ajustes ▸ Inteligencia artificial…)", "Enviar")) { _status.Text = "No se ha enviado nada."; return null; }
            _cloudAccepted = true;
        }
        return await _host.CreateClient();
    }

    private async Task ReportAsync(CancellationToken ct)
    {
        if (_project.Sources.Count == 0) { _status.Text = "Para hacer el informe, marca antes con «Sirve» los documentos que quieras en él."; return; }
        if (!await _host.SettleEdits(_project.Folder, this)) { _status.Text = "Parado."; return; }
        if (await ModelAsync("el texto de la carpeta del proyecto y fragmentos de los documentos marcados con «Sirve»") is not { } ai) return;

        _status.Text = "Leyendo el borrador…";
        var started = Stopwatch.StartNew();
        var project = _project;
        var path = await Task.Run(async () =>
        {
            var draft = ProjectText.Read(_host.Index, project.Folder, ct);
            return await ProjectReport.WriteAsync(_host.Index, project, _places, draft, ai.Client, ai.Model, source => Dispatcher.UIThread.Invoke(() => LinkTo(source)), Progress, ct);
        }, ct);
        MacAppLog.Info($"Documentalista: informe de «{project.Name}» con {project.Sources.Count} fuente(s), con {ai.Client.DisplayName} ({ai.ActiveModel}) en {started.Elapsed.TotalSeconds:0} s: {path}");
        _status.Text = "Informe hecho en " + FormatTime(started.Elapsed) + ": Informes/" + Path.GetFileName(path) + ". Comprueba los datos en sus fuentes antes de usarlos.";
        ShowLastReport();
        _host.Show(path);
    }

    private void ShowLastReport()
    {
        _lastReport = ProjectReport.Last(_project.Folder);
        _newOnly.IsEnabled = _lastReport is not null;
        _newOnly.Content = "Solo lo nuevo desde el último informe" + (_lastReport is { } at ? " (" + at.ToString("dd/MM/yyyy HH:mm") + ")" : "");
    }

    private static string FormatTime(TimeSpan time) => time.TotalMinutes >= 1 ? (int)time.TotalMinutes + " min " + time.Seconds + " s" : time.TotalSeconds.ToString("0") + " s";

    private async Task SearchAsync(CancellationToken ct)
    {
        if (_project.Ideas.Count < 2 && !_project.Topics.Any(topic => topic.Enabled && topic.Terms.Count > 0)) { _status.Text = "No hay ningún tema marcado que tenga palabras que buscar."; return; }
        if (_allBases.IsChecked != true && _project.Bases.Count == 0) { _status.Text = "Marca al menos una base, o «Todas las bases y el Inbox»."; return; }
        FillBases(); // the indexes may have been made since the window was opened
        var started = Stopwatch.StartNew();
        var warnings = new List<string>();
        var scope = ProjectFinder.Scope(_project, _places, _host.Index.Definitions(), _host.Index.MetadataFor, warnings);
        if (scope.Count == 0) { ShowWarnings(warnings); _status.Text = "No hay ningún índice en el que buscar: créalos desde «Índices…»."; return; }

        _status.Text = "Buscando…";
        var project = _project;
        MeaningServer? server = null;
        if (project.Meaning)
            try { server = await Task.Run(_host.OpenServer, ct); }
            catch (IOException ex) { warnings.Add("Solo por palabras: no se pudo consultar el Llavero (" + ex.Message + ")."); }
        ShowLastReport();
        var since = _newOnly.IsChecked == true && _lastReport is { } at ? new DateTimeOffset(at) : (DateTimeOffset?)null;
        ProjectFindings findings;
        using (server)
        {
            findings = await Task.Run(() => ProjectFinder.FindAsync(_host.Index, scope, project, _places, Progress, ct, server is null ? null : server.AskAsync, since), ct);
            if (server?.Problem is { } problem) warnings.Add("Solo por palabras, porque no se ha podido buscar por el significado: " + problem);
            else if (project.Meaning && server is null) warnings.Add("Solo por palabras: para buscar también por el significado, pon la dirección y la contraseña del servidor en Ajustes ▸ Servidor de Scrinium…");
        }
        if (since is not null && findings.NewFiles == 0)
        {
            _status.Text = "No ha llegado ni cambiado ningún documento desde el " + since.Value.ToString("dd/MM/yyyy") + ". Se deja lo que había." + string.Concat(findings.Warnings.Select(warning => " " + warning));
            return;
        }
        warnings.AddRange(findings.Warnings);
        ShowWarnings(warnings);
        ShowFindings(findings);
        var kept = "";
        try { ProjectResults.Save(project.Folder, findings, warnings, _places); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Warn("Documentalista, resultados: " + ex); kept = " No se han podido guardar los resultados: " + ex.Message; }
        var documents = findings.Topics.SelectMany(topic => topic.Hits).Select(hit => hit.FullPath).Distinct(IndexSchema.PathComparer).Count();
        var seconds = started.Elapsed.TotalSeconds.ToString("0.0");
        MacAppLog.Info($"Documentalista: «{project.Name}», {findings.Topics.Count} tema(s) en {scope.Count} índice(s): {documents} documento(s) en {seconds} s");
        _status.Text = documents + (documents == 1 ? " documento" : " documentos") + " en " + seconds + " s" + (since is not null ? ", entre " + findings.NewFiles + (findings.NewFiles == 1 ? " fichero nuevo o cambiado" : " ficheros nuevos o cambiados") + " desde el último informe" : "") + ". Marca con «Sirve» los que quieras guardar como fuentes y descarta los que no: no volverán a salir." + kept;
    }

    private void ShowWarnings(IReadOnlyCollection<string> warnings)
    {
        _warnings.Text = string.Join("\n", warnings);
        _warnings.IsVisible = warnings.Count > 0;
    }

    // ---- the results ----

    private ProjectResultRow? Selected => _tree.SelectedItem as ProjectResultRow;

    private void ShowFindings(ProjectFindings findings)
    {
        var topicsOf = findings.Topics.SelectMany(topic => topic.Hits.Select(hit => (hit.FullPath, topic.Topic.Title))).ToLookup(x => x.FullPath, x => x.Title, IndexSchema.PathComparer);
        _results.Clear();
        foreach (var topic in findings.Topics)
        {
            var central = topic.Topic.Title.StartsWith(Project.CentralName, StringComparison.Ordinal);
            var row = new ProjectResultRow { Title = topic.Topic.Title, IsExpanded = findings.Topics.Count <= 3 || central };
            foreach (var hit in topic.Hits)
            {
                var others = topicsOf[hit.FullPath].Where(title => title != topic.Topic.Title).ToList();
                row.Children.Add(new ProjectResultRow
                {
                    Label = LabelOf(hit), Hit = hit, FullPath = hit.FullPath,
                    Detail = hit.IndexName + (hit.Terms.Count > 0 ? " · " + string.Join(", ", hit.Terms.Take(6)) : hit.ByMeaning ? " · por el significado" : " · solo por el nombre") +
                             (others.Count > 0 ? " · también en «" + string.Join("», «", others) + "»" : "") + (hit.Copies.Count > 0 ? " · " + (hit.Copies.Count == 1 ? "otra copia" : hit.Copies.Count + " copias más") : ""),
                });
            }
            // With every one of its documents already in «Lo central», «nada» would say the opposite of what happens
            if (row.Children.Count == 0 && findings.Topics[0] is { Hits.Count: > 0 } first && first.Topic.Title.StartsWith(Project.CentralName, StringComparison.Ordinal))
                row.Empty = "nada más que lo central";
            SetTopicLabel(row);
            _results.Add(row);
        }
        ShowKept();
        ShowDiscarded();
    }

    private ProjectSource? SourceOf(string path) => _project.Sources.FirstOrDefault(source => _places.Resolve(source.Path) is { } local && FileOps.SamePath(local, path));

    private string LabelOf(ProjectHit hit) => (SourceOf(hit.FullPath) is not null ? "✓ " : "") + hit.FileName;

    /// <summary>The first line of the results: what the user keeps, whether or not the last search brings it.</summary>
    private void ShowKept()
    {
        var old = _results.FirstOrDefault(row => row.Group == Kept);
        if (old is not null) _results.Remove(old);
        if (_project.Sources.Count == 0) return;
        var group = new ProjectResultRow { Group = Kept, Label = Kept + " (" + _project.Sources.Count + ")", IsExpanded = old?.IsExpanded == true };
        foreach (var source in _project.Sources)
            group.Children.Add(new ProjectResultRow { Label = source.Name, Detail = source.Base + " · " + source.Topic, Source = source, FullPath = _places.Resolve(source.Path) });
        _results.Insert(0, group);
    }

    private static void SetTopicLabel(ProjectResultRow row) => row.Label = (row.Title.Trim().Length > 0 ? row.Title : "(sin título)") + " (" + (row.Children.Count == 0 ? row.Empty : row.Children.Count.ToString()) + ")";

    /// <summary>The last line of the results: what was discarded, to be able to bring it back.</summary>
    private void ShowDiscarded()
    {
        var old = _results.FirstOrDefault(row => row.Group == Discarded);
        if (old is not null) _results.Remove(old);
        if (_project.Discarded.Count == 0) return;
        var group = new ProjectResultRow { Group = Discarded, Label = Discarded + " (" + _project.Discarded.Count + ")", IsExpanded = old?.IsExpanded == true };
        foreach (var name in _project.Discarded)
            group.Children.Add(new ProjectResultRow { Label = name[(name.LastIndexOfAny(new[] { '/', '\\' }) + 1)..], Detail = name, DiscardedName = name, FullPath = _places.Resolve(name) });
        _results.Add(group);
    }

    private void ShowSelected()
    {
        var row = Selected;
        var document = row is { IsDocument: true };
        var idle = _cts is null;
        _show.IsEnabled = _open.IsEnabled = document && row!.FullPath is not null;
        _discard.Content = row?.DiscardedName is not null ? "Recuperar" : "Descartar";
        _discard.IsEnabled = document && idle;
        _discard.IsVisible = row?.Source is null;
        var kept = row?.Source is not null || row?.Hit is not null && SourceOf(row.FullPath!) is not null;
        _keep.Content = kept ? "Ya no sirve" : "Sirve";
        _keep.IsEnabled = (row?.Hit is not null || row?.Source is not null) && idle;

        var inlines = new InlineCollection();
        var passage = row?.Hit?.Passage ?? row?.Source?.Passage;
        if (string.IsNullOrEmpty(passage))
            inlines.Add(new Run(passage is not null ? "Sale por el nombre: su texto no se ha podido leer." : document ? row!.Detail : "Elige un documento para ver el fragmento en el que más se habla del tema.") { Foreground = Brushes.Gray });
        else
            foreach (var (text, marked) in new TermSet((row!.Hit?.Terms ?? row.Source?.Terms ?? new List<string>()).Concat(_project.Words)).Mark(Regex.Replace(passage, @"[ \t]*\r?\n[ \t]*(?:\r?\n[ \t]*)+", "\n\n")))
                inlines.Add(marked ? new Run(text) { FontWeight = FontWeight.Bold } : new Run(text));
        _passage.Inlines = inlines;
        _passageScroll.Offset = default;
    }

    private string? ExistingSelected()
    {
        if (Selected?.FullPath is not { } path) return null;
        if (File.Exists(path)) return path;
        _status.Text = "El fichero ya no existe: " + path;
        return null;
    }

    private void ShowInMain()
    {
        if (ExistingSelected() is { } path) _host.Show(path);
    }

    private void OpenOutside()
    {
        if (ExistingSelected() is not { } path) return;
        try { using var process = Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { path } }); }
        catch (Exception ex) { _status.Text = "No se pudo abrir: " + ex.Message; }
    }

    /// <summary>One at a time: a question may be open over the window while another key arrives.</summary>
    private async Task ToggleAsync(Func<Task> toggle)
    {
        if (_cts is not null || _toggling) return;
        _toggling = true;
        try { await toggle(); }
        finally { _toggling = false; }
    }

    private async Task ToggleDiscardedAsync()
    {
        if (Selected is not { IsDocument: true, Source: null } row) return;
        if (row.DiscardedName is not null)
        {
            _project.Discarded.Remove(row.DiscardedName);
            _status.Text = "«" + row.Label + "» volverá a salir la próxima vez que busques.";
        }
        else
        {
            var path = row.FullPath!;
            if (SourceOf(path) is { } source && !await UnkeepAsync(source)) return;
            // The copies too: without this one, the next search would bring one of them in its place
            foreach (var name in row.Hit!.Copies.Prepend(path).Select(_places.Name)) if (!_project.Discarded.Contains(name)) _project.Discarded.Add(name);
            // Out of every topic it was in, and the next one of this topic takes its place, to go through a list with one key
            foreach (var topic in _results.ToList())
            {
                if (topic.Children.FirstOrDefault(child => child.Hit is not null && FileOps.SamePath(child.FullPath, path)) is not { } gone) continue;
                var mine = ReferenceEquals(gone, row);
                var at = topic.Children.IndexOf(gone);
                topic.Children.Remove(gone);
                SetTopicLabel(topic);
                if (mine) Select(topic.Children.Count > 0 ? topic.Children[Math.Min(at, topic.Children.Count - 1)] : topic);
            }
            _status.Text = "«" + row.Hit.FileName + "» descartado en este proyecto. Para recuperarlo, está al final de la lista, en «Descartados».";
        }
        SaveNow();
        ShowDiscarded();
        ShowSelected();
    }

    /// <summary>Keeps the selected document as a source of the project, or stops keeping it: in the project's file and in its note.</summary>
    private async Task ToggleKeptAsync()
    {
        if (Selected is not { } row || row.Hit is null && row.Source is null) return;
        var source = row.Source ?? SourceOf(row.FullPath!);
        var at = row.Source is null ? -1 : _results.FirstOrDefault(group => group.Group == Kept)?.Children.IndexOf(row) ?? -1;
        if (source is not null) { if (!await UnkeepAsync(source)) return; }
        else
        {
            if (!await _host.SettleEdits(Path.GetDirectoryName(ProjectNote.PathIn(_project.Folder))!, this)) return;
            var topic = _results.FirstOrDefault(group => group.Children.Contains(row));
            source = ProjectSource.Of(row.Hit!, topic?.Title ?? "", _places);
            try { ProjectNote.Add(_project, source, LinkTo(row.FullPath!)); }
            catch (Exception ex) { MacAppLog.Warn("Documentalista, fuente: " + ex); _status.Text = "No se pudo escribir en la nota de fuentes: " + ex.Message; return; }
            _project.Sources.Add(source);
            _status.Text = "«" + source.Name + "» guardado como fuente, en la nota del proyecto (Informes/Fuentes.md).";
        }
        SaveNow();
        RefreshKept();
        // The group is made again: without this the keyboard is left nowhere
        if (row.Source is not null && _results.FirstOrDefault(group => group.Group == Kept) is { } kept) Select(kept.Children[Math.Clamp(at, 0, kept.Children.Count - 1)]);
    }

    /// <summary>False when the user wants to stop, or the note could not be written.</summary>
    private async Task<bool> UnkeepAsync(ProjectSource source)
    {
        if (!await _host.SettleEdits(Path.GetDirectoryName(ProjectNote.PathIn(_project.Folder))!, this)) return false;
        try
        {
            var gone = ProjectNote.Remove(_project, source, _places.Resolve(source.Path) is { } path ? LinkTo(path) : null);
            _project.Sources.Remove(source);
            _status.Text = "«" + source.Name + "» ya no es una fuente del proyecto." + (gone ? "" : " En la nota sigue, porque la has cambiado: quítalo tú si sobra.");
            RefreshKept();
            return true;
        }
        catch (Exception ex) { MacAppLog.Warn("Documentalista, fuente: " + ex); _status.Text = "No se pudo cambiar la nota de fuentes: " + ex.Message; return false; }
    }

    private void RefreshKept()
    {
        foreach (var row in _results.SelectMany(topic => topic.Children)) if (row.Hit is not null) row.Label = LabelOf(row.Hit);
        ShowKept();
        ShowSelected();
    }

    private string? LinkTo(string path) => File.Exists(path) ? _host.LinkTo(path) : null;

    private void Select(ProjectResultRow row)
    {
        _tree.UpdateLayout();
        _tree.SelectedItem = row;
        if (_tree.TreeContainerFromItem(row) is not { } container) return;
        container.BringIntoView();
        container.Focus(NavigationMethod.Directional);
    }
}
