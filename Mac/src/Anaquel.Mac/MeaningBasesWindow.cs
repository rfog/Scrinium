using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Scrinium.Core.Projects;

namespace Anaquel.Mac;

/// <summary>What the server prepares to be searched by meaning, with what each base would take and how far it has got. The same choice as in its web page, in «Preguntar».</summary>
internal sealed class MeaningBasesWindow : Window
{
    /// <param name="Base">Null = the Inbox, which the server keeps apart from the bases.</param>
    private sealed record Row(string? Base, CheckBox Chosen, TextBlock Detail);

    private readonly MeaningServer _server;
    private readonly CancellationTokenSource _closed = new();
    private readonly DispatcherTimer _again = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly StackPanel _list = new() { Margin = new Thickness(10, 6), Spacing = 6 };
    private readonly TextBlock _state = new() { Text = "Preguntando al servidor…", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _save = new() { Content = "Guardar y preparar", IsEnabled = false };
    private readonly List<(string Name, List<string> Bases)> _groups;
    private List<Row>? _rows;
    private bool _busy;

    /// <summary>Takes the server, and closes its session with the window.</summary>
    /// <param name="groups">The groups of the tree with the names of their bases: the server only knows names.</param>
    public MeaningBasesWindow(MeaningServer server, List<(string Name, List<string> Bases)> groups)
    {
        _server = server;
        _groups = groups;
        Title = "Bases por significado";
        Width = 620;
        Height = 560;
        MinWidth = 460;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var note = MacDialogLayout.Note("Lo que marques lo prepara el servidor, poco a poco y empezando por lo más nuevo, aunque cierres esta ventana. Vale para el Documentalista y para Preguntar en la web. "
            + "Usa el texto de los índices y nada sale a la nube. Al desmarcar una base se borra lo preparado de ella; tus documentos no se tocan.");
        note.Margin = new Thickness(0, 0, 0, 10);
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        _save.Classes.Add("accent");
        _save.Click += async (_, _) => await SaveAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { close, _save } };
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), Children = { buttons, _result } };
        _state.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(note, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(_state, Dock.Bottom);
        Content = new DockPanel
        {
            Margin = new Thickness(18, 14),
            Children =
            {
                note, footer, _state,
                new Border { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), CornerRadius = new CornerRadius(4), Child = new ScrollViewer { Content = _list } },
            },
        };

        _again.Tick += async (_, _) => await RefreshAsync();
        Opened += async (_, _) => await RefreshAsync();
        Closed += async (_, _) =>
        {
            _again.Stop();
            _closed.Cancel();
            await _server.LeaveAsync();
            _server.Dispose();
        };
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        _again.Stop();
        try
        {
            var setup = await _server.SetupAsync(_closed.Token);
            if (_closed.IsCancellationRequested) return;
            if (setup is null)
            {
                _state.Text = "No se ha podido preguntar al servidor: " + _server.Problem;
                if (_rows is not null) _again.Start(); // it answered before: it may be restarting
                return;
            }
            Show(setup);
            _again.Start();
        }
        catch (OperationCanceledException) { }
        finally { _busy = false; }
    }

    private void Show(MeaningSetup setup)
    {
        var status = setup.Status;
        var chosen = new HashSet<string>(status.Bases, StringComparer.OrdinalIgnoreCase);
        if (_rows is null)
        {
            // Only once: afterwards what is ticked is the user's, and only the details change
            _rows = new List<Row> { AddRow(null, status.Inbox, true, "Lo que está por ordenar, con tus proyectos") };
            Row Add(MeaningBase b, double indent = 0)
            {
                var row = AddRow(b.Name, chosen.Contains(b.Name), chosen.Contains(b.Name) || b.Indexed && !b.TooBig, "", indent);
                _rows.Add(row);
                return row;
            }
            var rest = setup.Available.ToList();
            foreach (var (name, bases) in _groups)
            {
                var members = rest.Where(b => bases.Contains(b.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                if (members.Count == 0) continue;
                rest.RemoveAll(members.Contains);
                AddGroup(name, () => members.Select(b => Add(b, 22).Chosen).ToList());
            }
            foreach (var b in rest) Add(b);
            _save.IsEnabled = true;
        }
        foreach (var b in setup.Available)
            if (_rows.FirstOrDefault(row => row.Base == b.Name) is { } row)
            {
                row.Detail.Text = DetailOf(b, chosen.Contains(b.Name));
                AutomationProperties.SetHelpText(row.Chosen, row.Detail.Text);
            }
        _state.Text = !status.Model ? "Falta el modelo en el servidor: instálalo con «Instalar ffmpeg y Whisper para el servidor», en el menú Inicio de su equipo."
            : status.Running ? "Preparando: quedan " + status.Pending.ToString("N0") + " documentos y artículos."
            : !string.IsNullOrEmpty(status.Problem) ? status.Problem : "Todo lo elegido está al día.";
    }

    /// <summary>A box that ticks all the bases under it at once, and shows a dash when only some are.</summary>
    private void AddGroup(string name, Func<List<CheckBox>> addMembers)
    {
        var heading = new CheckBox { Content = new TextBlock { Text = "Grupo «" + name + "»" } };
        _list.Children.Add(heading);
        var able = addMembers().Where(box => box.IsEnabled).ToList();
        heading.IsEnabled = able.Count > 0;
        void Recount()
        {
            var chosen = able.Count(box => box.IsChecked == true);
            heading.IsChecked = chosen == 0 ? false : chosen == able.Count ? true : null;
        }
        heading.Click += (_, _) =>
        {
            var tick = able.Any(box => box.IsChecked != true);
            foreach (var box in able) box.IsChecked = tick;
            Recount();
        };
        foreach (var box in able) box.Click += (_, _) => Recount();
        Recount();
    }

    private Row AddRow(string? name, bool chosen, bool canChoose, string detail, double indent = 0)
    {
        var row = new Row(name, new CheckBox { Content = name ?? "Inbox", IsChecked = chosen, IsEnabled = canChoose },
            new TextBlock { Text = detail, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0) });
        _list.Children.Add(new StackPanel { Margin = new Thickness(indent, 0, 0, 0), Children = { row.Chosen, row.Detail } });
        return row;
    }

    private static string DetailOf(MeaningBase b, bool chosen)
    {
        if (!b.Indexed) return "Sin índice en el servidor: créalo antes desde «Índices…»";
        if (b.Documents == 0) return "";
        var documents = b.Documents == 1 ? "1 documento" : b.Documents.ToString("N0") + " documentos";
        if (b.TooBig && !chosen) return documents + " · demasiado grande: no cabría en la memoria del servidor";
        if (chosen) return documents + (b.Done >= b.Documents ? " · preparada" : " · " + b.Done.ToString("N0") + " preparados");
        var minutes = Math.Max(1, Math.Round(b.Hours * 60));
        return documents + " · tardará " + (minutes < 2 ? "menos de 2 min" : minutes < 50 ? "unos " + minutes + " min" : b.Hours < 48 ? "unas " + Math.Max(1, Math.Round(b.Hours)) + " h" : "unos " + Math.Round(b.Hours / 24) + " días");
    }

    private async Task SaveAsync()
    {
        if (_rows is null) return;
        _save.IsEnabled = false;
        _result.Text = "Guardando…";
        while (_busy) await Task.Delay(50); // a look at how it goes is under way: the click must not be lost
        if (_closed.IsCancellationRequested) return;
        _busy = true;
        _again.Stop();
        try
        {
            var bases = _rows.Where(row => row.Base is not null && row.Chosen.IsChecked == true).Select(row => row.Base!).ToList();
            var saved = await _server.SaveSetupAsync(bases, _rows.First(row => row.Base is null).Chosen.IsChecked == true, _closed.Token);
            _result.Text = saved ? "Guardado: el servidor ya se pone a ello." : "No se ha guardado: " + _server.Problem;
            if (saved) MacAppLog.Info("Servidor: bases por significado: " + (bases.Count == 0 ? "ninguna" : string.Join(", ", bases)));
        }
        catch (OperationCanceledException) { return; }
        finally { _busy = false; _save.IsEnabled = true; }
        await Task.Delay(1500);
        if (!_closed.IsCancellationRequested) await RefreshAsync();
    }
}
