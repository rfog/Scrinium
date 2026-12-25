using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal sealed record IntegrityScope(string Name, string Root);

internal sealed class IntegrityWindow : Window
{
    private readonly IntegrityService _service;
    private readonly ChangeJournal? _journal;
    private readonly Func<string, bool>? _canReadSource;
    private readonly Func<VerifyServer?>? _openServer;
    private readonly Func<IDictionary<string, string>>? _roots;
    private readonly ListBox _scopes = new();
    private readonly ListBox _changesList = new();
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _verifySelected = new() { Content = "Verificar seleccionadas" };
    private readonly Button _verifyAll = new() { Content = "Verificar todas" };
    private readonly Button _acceptSelected = new() { Content = "Aceptar cambios seleccionados", IsEnabled = false };
    private readonly Button _acceptAll = new() { Content = "Aceptar todos los cambios", IsEnabled = false };
    private readonly Button _rebaseline = new() { Content = "Recrear línea base con hashes…", IsEnabled = false };
    private readonly Button _cancel = new() { Content = "Cancelar", IsEnabled = false };
    private readonly List<IntegrityChange> _changes = new();
    private readonly HashSet<string> _legacyHashRoots = new(PathSemantics.Comparer);
    private CancellationTokenSource? _cts;

    public IntegrityWindow(string dataDirectory, IEnumerable<IntegrityScope> scopes, Func<string, bool>? canReadSource = null, ChangeJournal? journal = null,
        Func<VerifyServer?>? openServer = null, Func<IDictionary<string, string>>? roots = null)
    {
        _openServer = openServer;
        _roots = roots;
        _journal = journal;
        _service = new IntegrityService(dataDirectory, journal);
        _canReadSource = canReadSource;
        Title = "Verificar cambios — Scrinium";
        Width = 1050;
        Height = 720;
        MinWidth = 800;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _scopes.ItemsSource = scopes.ToArray();
        _scopes.SelectionMode = SelectionMode.Multiple;
        _scopes.ItemTemplate = new FuncDataTemplate<IntegrityScope>((scope, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(6),
            Children =
            {
                new TextBlock { Text = scope?.Name ?? "", FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = scope?.Root ?? "", FontSize = 11, Foreground = Avalonia.Media.Brushes.Gray, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        });
        _changesList.SelectionMode = SelectionMode.Multiple;
        _changesList.ItemTemplate = new FuncDataTemplate<IntegrityChange>((change, _) => new StackPanel
        {
            Spacing = 3,
            Margin = new Avalonia.Thickness(7, 5),
            Children =
            {
                new TextBlock { Text = change is null ? "" : $"{change.KindText} · {change.RelativePath}", FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = change is null ? "" : $"{change.BaseName} · {change.DetailWithMaster}", FontSize = 11, Foreground = Avalonia.Media.Brushes.Gray },
            },
        });
        _scopes.SelectionChanged += (_, _) =>
        {
            _verifySelected.IsEnabled = _cts is null && _scopes.SelectedItems?.Count > 0;
            UpdateRebaselineState();
        };
        _changesList.SelectionChanged += (_, _) => _acceptSelected.IsEnabled = _cts is null && _changesList.SelectedItems?.Count > 0;
        _verifySelected.Click += async (_, _) => await VerifyAsync(_scopes.SelectedItems?.Cast<IntegrityScope>() ?? Enumerable.Empty<IntegrityScope>());
        _verifyAll.Click += async (_, _) => await VerifyAsync(_scopes.Items.Cast<IntegrityScope>());
        _acceptSelected.Click += async (_, _) => await AcceptAsync(_changesList.SelectedItems?.Cast<IntegrityChange>() ?? Enumerable.Empty<IntegrityChange>());
        _acceptAll.Click += async (_, _) => await AcceptAsync(_changes.ToArray());
        _rebaseline.Click += async (_, _) => await RebaselineSelectedAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();

        MacIcons.WithIcon(_verifySelected, "FileCheckOutline");
        MacIcons.WithIcon(_verifyAll, "FolderCheckOutline");
        MacIcons.WithIcon(_cancel, "StopCircleOutline");
        MacIcons.WithIcon(_acceptSelected, "Check");
        MacIcons.WithIcon(_acceptAll, "CheckAll");
        MacIcons.WithIcon(_rebaseline, "Pound");

        // As in Anaquel for Windows: verifying under the folders, accepting under the changes
        var left = new DockPanel { Margin = new Avalonia.Thickness(0, 0, 6, 0) };
        var leftTitle = new TextBlock { Text = "Carpetas (⌘-clic para varias)", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        var verify = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        foreach (var button in new[] { _verifySelected, _verifyAll, _cancel })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            verify.Children.Add(button);
        }
        DockPanel.SetDock(verify, Dock.Bottom);
        left.Children.Add(verify);
        left.Children.Add(_scopes);

        var right = new DockPanel { Margin = new Avalonia.Thickness(6, 0, 0, 0) };
        var rightTitle = new TextBlock { Text = "Cambios detectados", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(rightTitle, Dock.Top);
        right.Children.Add(rightTitle);
        var accept = MacIcons.Row(_acceptSelected, _acceptAll, _rebaseline);
        accept.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        DockPanel.SetDock(accept, Dock.Bottom);
        right.Children.Add(accept);
        right.Children.Add(_changesList);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("300, 5, *") };
        body.Children.Add(left);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ShowsPreview = true };
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        var root = new DockPanel { Margin = new Avalonia.Thickness(14) };
        var top = new TextBlock
        {
            Text = "El análisis solo lee las carpetas. La línea base se guarda dentro del perfil local de ScriniumMac, nunca dentro de las carpetas verificadas.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Avalonia.Thickness(0, 0, 0, 12),
        };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        _status.Margin = new Avalonia.Thickness(0, 10, 0, 0);
        _status.Opacity = 0.75;
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(body);
        Content = root;
        Closed += (_, _) => _cts?.Cancel();
    }

    private async Task VerifyAsync(IEnumerable<IntegrityScope> selected)
    {
        var scopes = selected.ToArray();
        if (scopes.Length == 0) { _status.Text = "Selecciona una o más carpetas."; return; }
        _cts = new CancellationTokenSource();
        SetBusy(true);
        _changes.Clear();
        _changesList.ItemsSource = null;
        var summaries = new List<string>();
        var failures = new List<string>();
        VerifyServer? server = null;
        try
        {
            server = await OpenServerAsync();
            for (var index = 0; index < scopes.Length; index++)
            {
                _cts.Token.ThrowIfCancellationRequested();
                var scope = scopes[index];
                _status.Text = $"Verificando {scope.Name} ({index + 1}/{scopes.Length})…";
                var progress = new Progress<string>(message => _status.Text = $"{scope.Name}: {message}");
                try
                {
                    var result = await _service.VerifyAsync(scope.Name, scope.Root, progress, _cts.Token, _canReadSource);
                    if (result.BaselineCreated)
                    {
                        if (result.RequiresHashBaselineRefresh) _legacyHashRoots.Add(scope.Root);
                        else _legacyHashRoots.Remove(scope.Root);
                        summaries.Add($"{scope.Name}: línea base creada ({result.FilesScanned:N0} archivos)." +
                                      (result.UnreadableFiles > 0 ? $" {result.UnreadableFiles:N0} archivos cloud omitidos por permisos." : ""));
                    }
                    else
                    {
                        var (changes, known) = server is null ? (result.Changes, 0) : await _service.CompareAsync(server, _roots!(), result, _cts.Token);
                        _changes.AddRange(changes);
                        if (result.RequiresHashBaselineRefresh) _legacyHashRoots.Add(scope.Root);
                        else _legacyHashRoots.Remove(scope.Root);
                        summaries.Add($"{scope.Name}: {result.FilesScanned:N0} archivos, {changes.Count:N0} cambio(s)" + (result.Own.Count > 0 ? " de fuera; " + result.OwnText(_journal?.Computer) : "") + (known > 0 ? $"; {known:N0} ya aceptado(s) en Windows" : "") + "." +
                                      (result.UnreadableFiles > 0 ? $" {result.UnreadableFiles:N0} archivos cloud omitidos por permisos." : "") +
                                      (result.RequiresHashBaselineRefresh ? " La línea base anterior no contiene hashes; recréala para activar la comparación de contenido." : ""));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures.Add(scope.Name + ": " + ex.Message); }
            }
            _changesList.ItemsSource = _changes.ToArray();
            _acceptAll.IsEnabled = _changes.Count > 0;
            UpdateRebaselineState();
            _status.Text = string.Join("  ", summaries) + (failures.Count > 0 ? "  Errores: " + string.Join("  ", failures) : "")
                + (server?.Problem is { } problem ? "  No se ha podido comparar con Windows: " + problem : "");
        }
        catch (OperationCanceledException) { _status.Text = "Verificación cancelada. Las líneas base terminadas se conservan; los cambios detectados no se aceptaron."; }
        finally
        {
            server?.Dispose();
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private Task<VerifyServer?> OpenServerAsync() => _openServer is null || _roots is null ? Task.FromResult<VerifyServer?>(null) : Task.Run(_openServer);

    private async Task RebaselineSelectedAsync()
    {
        var scopes = (_scopes.SelectedItems?.Cast<IntegrityScope>() ?? Enumerable.Empty<IntegrityScope>())
            .Where(scope => _legacyHashRoots.Contains(scope.Root)).ToArray();
        if (scopes.Length == 0)
        {
            _status.Text = "Selecciona una carpeta cuya línea base antigua no tenga hashes.";
            return;
        }
        if (await new IntegrityRebaselineDialog(scopes.Select(scope => scope.Name).ToArray()).ShowDialog<bool>(this) != true) return;
        _cts = new CancellationTokenSource();
        SetBusy(true);
        var updated = new List<string>();
        var failures = new List<string>();
        try
        {
            foreach (var scope in scopes)
            {
                _status.Text = $"Creando línea base con hashes para {scope.Name}…";
                var progress = new Progress<string>(message => _status.Text = $"{scope.Name}: {message}");
                try
                {
                    var result = await _service.RebaselineAsync(scope.Root, progress, _cts.Token, _canReadSource);
                    if (result.RequiresHashBaselineRefresh) _legacyHashRoots.Add(scope.Root);
                    else _legacyHashRoots.Remove(scope.Root);
                    _changes.RemoveAll(change => string.Equals(change.BaseRoot, scope.Root, StringComparison.Ordinal));
                    updated.Add($"{scope.Name} ({result.FilesScanned:N0} archivos" +
                                (result.UnreadableFiles > 0 ? $", {result.UnreadableFiles:N0} cloud omitidos" : "") + ")");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures.Add(scope.Name + ": " + ex.Message); }
            }
            _changesList.ItemsSource = _changes.ToArray();
            _acceptAll.IsEnabled = _changes.Count > 0;
            _status.Text = (updated.Count > 0 ? "Nuevas líneas base: " + string.Join(", ", updated) + "." : "No se actualizó ninguna línea base.") +
                           (failures.Count > 0 ? " Errores: " + string.Join(" ", failures) : "");
        }
        catch (OperationCanceledException) { _status.Text = "Actualización cancelada. Las fuentes permanecen intactas."; }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private void UpdateRebaselineState()
    {
        _rebaseline.IsEnabled = _cts is null && (_scopes.SelectedItems?.Cast<IntegrityScope>() ?? Enumerable.Empty<IntegrityScope>())
            .Any(scope => _legacyHashRoots.Contains(scope.Root));
    }

    private async Task AcceptAsync(IEnumerable<IntegrityChange> selected)
    {
        var changes = selected.Distinct().ToArray();
        if (changes.Length == 0) { _status.Text = "Selecciona los cambios que quieres aceptar."; return; }
        _cts = new CancellationTokenSource();
        SetBusy(true);
        VerifyServer? server = null;
        try
        {
            server = await OpenServerAsync();
            foreach (var group in changes.GroupBy(change => change.BaseRoot, StringComparer.Ordinal))
            {
                if (await _service.AcceptAsync(group.Key, group, _cts.Token)) _legacyHashRoots.Add(group.Key);
                else _legacyHashRoots.Remove(group.Key);
                // Seen once, accepted everywhere. What Windows has different stays accepted only here
                var same = group.Where(change => change.Master == MasterAnswer.Same).Select(change => change.Observed).ToList();
                if (server is not null && same.Count > 0) await server.AcceptAsync(group.Key, _roots!(), same, _cts.Token);
            }
            foreach (var change in changes) _changes.Remove(change);
            _changesList.ItemsSource = _changes.ToArray();
            _acceptAll.IsEnabled = _changes.Count > 0;
            UpdateRebaselineState();
            _status.Text = $"Aceptados {changes.Length:N0} cambio(s). Los ficheros no se han tocado."
                + (server?.Problem is { } problem ? " No se ha podido avisar a Windows: " + problem : "");
        }
        catch (Exception ex) { _status.Text = "No se pudieron aceptar los cambios: " + ex.Message; }
        finally
        {
            server?.Dispose();
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _scopes.IsEnabled = !busy;
        _verifySelected.IsEnabled = !busy && _scopes.SelectedItems?.Count > 0;
        _verifyAll.IsEnabled = !busy && _scopes.Items.Cast<IntegrityScope>().Any();
        _acceptSelected.IsEnabled = !busy && _changesList.SelectedItems?.Count > 0;
        _acceptAll.IsEnabled = !busy && _changes.Count > 0;
        UpdateRebaselineState();
        _cancel.IsEnabled = busy;
    }
}
