using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Anaquel.Mac;

internal sealed class MacAutoRulesDialog : Window
{
    private readonly List<AutoRule> _rules;
    private readonly IReadOnlyDictionary<string, string> _roots;
    private readonly ListBox _list = new() { MinWidth = 220, MinHeight = 220 };
    private readonly TextBox _name = new();
    private readonly CheckBox _enabled = new() { Content = "Activa", IsChecked = true };
    private readonly CheckBox _runHere = new() { Content = "Ejecutar en este Mac las reglas automáticas del Inbox (márcala en un solo equipo: si no, cada archivo que llegue se procesará una vez por equipo encendido)" };
    private readonly CheckBox _autoRun = new() { Content = "Aplicar automáticamente a archivos nuevos del Inbox" };
    private readonly TextBox _extensions = new();
    private readonly TextBox _nameContains = new();
    private readonly TextBox _nameRegex = new();
    private readonly TextBox _contentContains = new();
    private readonly TextBox _minKb = new();
    private readonly TextBox _maxKb = new();
    private readonly TextBox _olderDays = new();
    private readonly ComboBox _action = new()
    {
        ItemsSource = new[] { "Move", "Copy", "Rename", "Ocr", "Summarize", "Translate", "Transcribe" },
        SelectedIndex = 0,
        MinWidth = 150,
        // The codes are the ones Anaquel for Windows shares; what is shown is the Spanish label
        ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((code, _) => new TextBlock { Text = RuleEngine.ActionLabel(code ?? "Move") }),
    };
    private readonly TextBox _destination = new();
    private readonly TextBox _rename = new();
    private readonly CheckBox _stopAfter = new() { Content = "Detener reglas posteriores cuando coincida", IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _preview = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.78 };
    public bool RunInboxRules => _runHere.IsChecked == true;
    private AutoRule? _editing;
    private bool _loading;
    private bool _restoringSelection;

    public MacAutoRulesDialog(IEnumerable<AutoRule> rules, IReadOnlyDictionary<string, string> roots, bool runInboxRules)
    {
        _runHere.IsChecked = runInboxRules;
        _rules = rules.Select(Clone).ToList();
        _roots = roots;
        Title = "Reglas automáticas";
        Width = 1000; Height = 720; MinWidth = 800; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _list.ItemsSource = _rules;
        _list.SelectionChanged += (_, _) =>
        {
            if (_restoringSelection) return;
            if (!SaveSelected())
            {
                _restoringSelection = true;
                _list.SelectedItem = _editing;
                _restoringSelection = false;
                return;
            }
            LoadSelected();
        };
        _action.SelectionChanged += (_, _) => UpdateActionFields();
        _destination.TextChanged += (_, _) => UpdatePreview();
        _rename.TextChanged += (_, _) => UpdatePreview();

        var fields = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(12) };
        fields.Children.Add(_enabled);
        fields.Children.Add(_autoRun);
        AddField(fields, "Nombre", _name);
        AddField(fields, "Extensiones (coma o punto y coma)", _extensions);
        AddField(fields, "Nombre contiene (cualquiera)", _nameContains);
        AddField(fields, "Expresión regular del nombre", _nameRegex);
        AddField(fields, "Contenido contiene (cualquiera)", _contentContains);
        AddField(fields, "Tamaño mínimo · KB", _minKb);
        AddField(fields, "Tamaño máximo · KB", _maxKb);
        AddField(fields, "Antigüedad mínima · días", _olderDays);
        AddField(fields, "Acción", _action);
        var destinationRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        destinationRow.Children.Add(_destination);
        var chooseDestination = new Button { Content = "Elegir carpeta…" };
        Grid.SetColumn(chooseDestination, 1);
        destinationRow.Children.Add(chooseDestination);
        chooseDestination.Click += async (_, _) => await ChooseDestinationAsync();
        AddField(fields, "Destino absoluto o con alias {Alias}/carpeta", destinationRow);
        AddField(fields, "Renombrar · {yyyy} {yy} {MM} {dd} {name} {ext} {parent}", _rename);
        fields.Children.Add(_stopAfter);
        fields.Children.Add(_preview);
        fields.Children.Add(new TextBlock
        {
            Text = "Las condiciones cumplidas se ejecutan en orden sobre archivos seleccionados de bases o Inbox. Las acciones pueden mover, copiar o renombrar; evita elegir una carpeta de destino dentro de los datos internos de ScriniumMac.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.78,
        });
        fields.Children.Add(_status);

        var listActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var add = new Button { Content = "Nueva" };
        add.Click += (_, _) => { SaveSelected(); var rule = new AutoRule(); _rules.Add(rule); RefreshList(_rules.Count - 1); };
        var remove = new Button { Content = "Quitar" };
        remove.Click += (_, _) => { if (_list.SelectedItem is AutoRule rule) { _rules.Remove(rule); RefreshList(Math.Max(0, _rules.Count - 1)); } };
        var up = new Button { Content = "↑" }; up.Click += (_, _) => MoveSelected(-1);
        var down = new Button { Content = "↓" }; down.Click += (_, _) => MoveSelected(1);
        add.Content = "Nueva regla"; remove.Content = "Quitar la regla"; up.Content = "Subir la regla"; down.Content = "Bajar la regla";
        MacIcons.Iconize(add, "Plus"); MacIcons.Iconize(remove, "Minus"); MacIcons.Iconize(up, "ArrowUp"); MacIcons.Iconize(down, "ArrowDown");
        listActions.Spacing = 2;
        listActions.Children.Add(add); listActions.Children.Add(remove); listActions.Children.Add(up); listActions.Children.Add(down);
        var body = MacDialogLayout.ListAndFields(_list, listActions, fields);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Avalonia.Thickness(12) };
        var cancel = new Button { Content = "Cancelar" }; cancel.Click += (_, _) => Close(null);
        var save = new Button { Content = "Guardar reglas", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (!SaveSelected()) return;
            foreach (var rule in _rules)
            {
                var issue = RuleEngine.Problem(rule);
                if (issue is null && rule.Action != "Rename" && !string.IsNullOrWhiteSpace(rule.Destination))
                {
                    try { _ = SharedProfileService.Resolve(rule.Destination, _roots); }
                    catch (InvalidDataException ex) { issue = ex.Message; }
                }
                if (issue is null) continue;
                _status.Text = issue; _list.SelectedItem = rule; return;
            }
            Close(_rules);
        };
        MacDialogLayout.MarkButtons(cancel, save);
        buttons.Children.Add(cancel); buttons.Children.Add(save);
        var root = new DockPanel(); DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        DockPanel.SetDock(_runHere, Dock.Top); root.Children.Add(_runHere);
        root.Children.Add(body); Content = root;
        if (_rules.Count == 0) { _rules.Add(new AutoRule()); RefreshList(0); } else RefreshList(0);
    }

    private bool SaveSelected()
    {
        if (_loading || _editing is null) return true;
        if (!TryParseOptionalInteger(_minKb.Text, out var min) || !TryParseOptionalInteger(_maxKb.Text, out var max) ||
            !TryParseOptionalInteger(_olderDays.Text, out var days) || days > int.MaxValue)
        {
            _status.Text = "Tamaño y antigüedad deben ser números enteros.";
            return false;
        }
        _editing.Name = _name.Text ?? "";
        _editing.Enabled = _enabled.IsChecked == true;
        _editing.AutoRun = _autoRun.IsChecked == true;
        _editing.Extensions = _extensions.Text ?? "";
        _editing.NameContains = _nameContains.Text ?? "";
        _editing.NameRegex = _nameRegex.Text ?? "";
        _editing.ContentContains = _contentContains.Text ?? "";
        _editing.MinSizeKb = min; _editing.MaxSizeKb = max; _editing.OlderThanDays = (int)days;
        _editing.Action = _action.SelectedItem?.ToString() ?? "Move";
        _editing.Destination = _destination.Text ?? "";
        _editing.RenamePattern = _rename.Text ?? "";
        _editing.StopAfter = _stopAfter.IsChecked == true;
        _status.Text = "";
        return true;
    }

    private void LoadSelected()
    {
        _loading = true;
        _editing = _list.SelectedItem as AutoRule;
        var rule = _editing;
        _name.Text = rule?.Name ?? "";
        _enabled.IsChecked = rule?.Enabled ?? false;
        _autoRun.IsChecked = rule?.AutoRun ?? false;
        _extensions.Text = rule?.Extensions ?? "";
        _nameContains.Text = rule?.NameContains ?? "";
        _nameRegex.Text = rule?.NameRegex ?? "";
        _contentContains.Text = rule?.ContentContains ?? "";
        _minKb.Text = (rule?.MinSizeKb ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _maxKb.Text = (rule?.MaxSizeKb ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _olderDays.Text = (rule?.OlderThanDays ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _action.SelectedItem = rule?.Action ?? "Move";
        _destination.Text = rule?.Destination ?? "";
        _rename.Text = rule?.RenamePattern ?? "";
        _stopAfter.IsChecked = rule?.StopAfter ?? true;
        _loading = false;
        UpdateActionFields();
        UpdatePreview();
    }

    private void UpdateActionFields()
    {
        var rename = _action.SelectedItem?.ToString() == "Rename";
        _destination.IsEnabled = !rename;
        _rename.IsEnabled = rename;
        UpdatePreview();
    }

    private async Task ChooseDestinationAsync()
    {
        try
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Carpeta de destino de la regla",
            });
            var path = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault();
            if (path is not null) _destination.Text = ToPortableDestination(path, _roots);
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo elegir la carpeta: " + ex.Message;
        }
    }

    internal static string ToPortableDestination(string path, IReadOnlyDictionary<string, string> roots)
    {
        var fullPath = Path.GetFullPath(path);
        foreach (var (alias, rootPath) in roots.OrderByDescending(pair => pair.Value.Length))
        {
            var root = Path.GetFullPath(rootPath);
            if (PathSemantics.PathsEqual(fullPath, root)) return "{" + alias + "}";
            if (PathSemantics.IsWithinRoot(fullPath, root))
                return "{" + alias + "}/" + Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        }
        return fullPath;
    }

    private void UpdatePreview()
    {
        if (_loading || _editing is null) { _preview.Text = ""; return; }
        var pattern = _action.SelectedItem?.ToString() == "Rename" ? _rename.Text : _destination.Text;
        var derive = RuleEngine.IsDerive(_action.SelectedItem?.ToString() ?? "");
        if (derive && string.IsNullOrWhiteSpace(pattern))
        {
            _preview.Text = "El documento nuevo se guarda junto al original, que no se mueve. Puede tardar: se procesa después de aplicar las reglas.";
            return;
        }
        if (string.IsNullOrWhiteSpace(pattern)) { _preview.Text = ""; return; }
        try
        {
            if (_action.SelectedItem?.ToString() == "Rename")
            {
                var expanded = ExpandExample(pattern);
                var name = Scrinium.Search.FileNames.Sanitize(expanded.Trim());
                _preview.Text = "Ejemplo: «Informe.pdf» se llamaría «" + (name.Length == 0 ? "Informe" : name) + ".pdf».";
            }
            else
            {
                var resolved = SharedProfileService.Resolve(pattern, _roots);
                _preview.Text = "Ejemplo: «Informe.pdf» iría a «" + ExpandExample(resolved) + "/Informe.pdf».";
            }
        }
        catch (InvalidDataException ex) { _preview.Text = "Ejemplo no disponible: " + ex.Message; }
    }

    private static string ExpandExample(string pattern) =>
        (pattern ?? "").Replace("{yyyy}", "2026", StringComparison.Ordinal)
            .Replace("{yy}", "26", StringComparison.Ordinal)
            .Replace("{MM}", "03", StringComparison.Ordinal)
            .Replace("{dd}", "05", StringComparison.Ordinal)
            .Replace("{name}", "Informe", StringComparison.Ordinal)
            .Replace("{ext}", "pdf", StringComparison.Ordinal)
            .Replace("{parent}", "Descargas", StringComparison.Ordinal);

    private void MoveSelected(int direction)
    {
        if (!SaveSelected() || _list.SelectedItem is not AutoRule rule) return;
        var index = _rules.IndexOf(rule);
        var target = index + direction;
        if (target < 0 || target >= _rules.Count) return;
        _rules.RemoveAt(index); _rules.Insert(target, rule); RefreshList(target);
    }

    private void RefreshList(int index)
    {
        _list.ItemsSource = null; _list.ItemsSource = _rules;
        if (_rules.Count > 0) _list.SelectedIndex = Math.Clamp(index, 0, _rules.Count - 1);
        else LoadSelected();
    }

    private static void AddField(Panel panel, string label, Control field)
    {
        panel.Children.Add(new TextBlock { Text = label });
        field.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(field);
    }

    private static bool TryParseOptionalInteger(string? value, out long result)
    {
        if (string.IsNullOrWhiteSpace(value)) { result = 0; return true; }
        return long.TryParse(value, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out result);
    }

    private static AutoRule Clone(AutoRule rule) => new()
    {
        Name = rule.Name, Enabled = rule.Enabled, AutoRun = rule.AutoRun, Extensions = rule.Extensions,
        NameContains = rule.NameContains, NameRegex = rule.NameRegex, ContentContains = rule.ContentContains,
        MinSizeKb = rule.MinSizeKb, MaxSizeKb = rule.MaxSizeKb, OlderThanDays = rule.OlderThanDays,
        Action = rule.Action, Destination = rule.Destination, RenamePattern = rule.RenamePattern, StopAfter = rule.StopAfter,
    };
}
