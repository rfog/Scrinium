using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Scrinium.Core;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>The settings of the right, for the whole document or for the pages chosen in the list.</summary>
internal sealed partial class MainWindow
{
    readonly List<ComboBox> _boxes = new();
    readonly List<Grid> _rows = new();

    /// <summary>The lists are being filled, not chosen from.</summary>
    bool _filling;

    enum Scope { Document, Type, Pages }

    /// <summary>What the settings on view are for. Kept apart because a button tells it is on before the other one is off.</summary>
    Scope _scope;

    /// <summary>The type of <see cref="Scope.Type"/>: that of the list, or that of the page being looked at.</summary>
    PageType? ScopeType => _filter ?? (_process == null || _current >= _items.Count ? null : TypeOf(_current));

    void InitializeChoices()
    {
        foreach (var choice in _choices)
        {
            var box = new ComboBox
            {
                PlaceholderText = "Distinto en cada una",
                SelectionBoxItemTemplate = new FuncDataTemplate<PageOption>((option, _) => new TextBlock { Text = option?.Brief, TextTrimming = TextTrimming.CharacterEllipsis }),
            };
            Avalonia.Automation.AutomationProperties.SetName(box, choice.Title);
            Avalonia.Automation.AutomationProperties.SetAutomationId(box, "Choice" + _boxes.Count);
            ToolTip.SetTip(box, choice.Hint);
            box.SelectionChanged += (_, _) => { if (!_filling && box.SelectedItem is PageOption option) Change(choice, option); };
            _boxes.Add(box);
            Grid.SetColumn(box, 1);
            var row = new Grid { ColumnDefinitions = new("*,184"), Children = { new TextBlock { Text = choice.Title }, box } };
            row.Classes.Add("choice");
            _rows.Add(row);
            (choice.Group switch { ChoiceGroup.Turn => TurnChoices, ChoiceGroup.Place => PlaceChoices, ChoiceGroup.Look => LookChoices, ChoiceGroup.Text => TextChoices, _ => FileChoices }).Children.Add(row);
        }
        foreach (var (fold, name) in new[] { (PlaceFold, "Place"), (LookFold, "Look"), (TextFold, "Text"), (FileFold, "File") })
        {
            fold.IsChecked = _settings.Folded?.Contains(name) != true;
            fold.IsCheckedChanged += (_, _) =>
            {
                _settings.Folded = (_settings.Folded ?? new()).Where(n => n != name).ToList();
                if (fold.IsChecked != true) _settings.Folded.Add(name);
            };
        }
        foreach (var (button, scope) in new[] { (DocumentScope, Scope.Document), (TypeScope, Scope.Type), (PagesScope, Scope.Pages) })
            button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true) { _scope = scope; ShowChoices(); } };
        InitializeFrame();
        ResetButton.Click += (_, _) =>
        {
            if (_scope == Scope.Pages) _process.Project.Reset(Chosen());
            else if (ScopeType is { } type) _process.Project.ResetType(type);
            Changed();
        };
        TypeBox.SelectionChanged += (_, _) => { if (!_filling && TypeBox.SelectedItem is PageOption option) ChangeType((PageType?)option.Value); };
        InitializeLanguages();
    }

    void ShowChoices()
    {
        if (_process is not { } process) return;
        var project = process.Project;
        var pages = Chosen();
        PagesScope.Content = pages.Count == 1 ? _items[pages[0]].Title : pages.Count + " páginas";
        var type = ScopeType;
        var alike = type == null ? new() : Present.Select(i => i.Index).Where(i => TypeOf(i) == type).ToList();
        TypeScope.Content = type == null ? "Tipo" : $"{PageChoice.TypeNames(type.Value)} ({alike.Count})";
        var forType = _scope == Scope.Type && type != null;
        var own = project.Pages.Select((p, i) => (p.Own, i)).Where(p => PageChoice.IsOwn(p.Own) && project.Pages[p.i].PartOf == null).Select(p => p.i).ToList();
        var apart = PageChoice.Types.Where(t => alike.Count > 0 && PageChoice.IsOwn(project.OfType(t)) && Present.Any(i => TypeOf(i.Index) == t)).Select(PageChoice.TheOnes).ToList();
        if (forType) { own = own.Intersect(alike).ToList(); apart.Clear(); }
        if (own.Count > 0) apart.Add((own.Count == 1 ? "la página " : "las páginas ") + PageChoice.Describe(own));
        var but = apart.Count == 0 ? "." : ", salvo lo elegido aparte para " + string.Join(", ", apart.SkipLast(1)) + (apart.Count > 1 ? " y " : "") + apart[^1] + ".";
        ScopeText.Text = _scope == Scope.Pages
            ? pages.Count == 1 ? "Solo cambia esta página." : "Cambian las páginas " + PageChoice.Describe(pages) + "."
            : (forType ? $"Valen para {PageChoice.TheOnes(type.Value)}" : "Valen para todas las páginas") + but;
        ResetButton.IsVisible = _scope == Scope.Pages ? pages.Any(p => PageChoice.IsOwn(project.Pages[p].Own)) : forType && PageChoice.IsOwn(project.OfType(type.Value));
        ResetButton.Content = forType ? "Quitar los ajustes de este tipo" : "Quitar los ajustes propios";
        FrameButton.IsVisible = _scope == Scope.Pages;
        FrameButton.IsEnabled = CanFrame(_current);
        var split = SplitOf(pages);
        HalvesButton.IsVisible = _scope == Scope.Pages;
        HalvesButton.IsEnabled = split.Text != null;
        HalvesButton.Content = (split.Text ?? "Partir en dos") + (pages.Count == 1 && !split.Mends ? "…" : "");
        ShowIndex();
        LanguagesPanel.IsVisible = GuessBox.IsVisible = _scope == Scope.Document;
        KeptPanel.IsVisible = _scope == Scope.Document;
        TypePanel.IsVisible = _scope == Scope.Pages && project.IsPrepared && pages.All(p => TypeOf(p) != null);

        _filling = true;
        for (var i = 0; i < _choices.Count; i++)
        {
            var options = _scope == Scope.Pages ? _choices[i].ForPages(project, pages) : forType ? _choices[i].ForPages(project.Document) : _choices[i].Options;
            _boxes[i].ItemsSource = options;
            _boxes[i].SelectedItem = _scope == Scope.Pages ? _choices[i].OfPages(options, pages.Select(p => project.Pages[p].Own))
                : forType ? _choices[i].OfPages(options, new[] { project.OfType(type.Value) }) : _choices[i].OfDocument(project.Document);
            var taken = _scope != Scope.Document && _boxes[i].SelectedItem is PageOption { Value: null };
            _rows[i].Classes.Set("taken", taken);
            _rows[i].Classes.Set("own", _scope != Scope.Document && !taken);
        }
        ShowSummaries();
        if (TypePanel.IsVisible)
        {
            var found = pages.Select(p => project.Pages[p].FoundType).Distinct().ToList();
            var types = PageChoice.Types.Select(t => new PageOption(PageChoice.TypeName(t), t)).Prepend(new PageOption(found.Count == 1 && found[0] is { } one ? "Detectado (" + PageChoice.TypeName(one).ToLower() + ")" : "Detectado", null)).ToList();
            var said = pages.Select(p => project.Pages[p].ChosenType).Distinct().ToList();
            TypeBox.ItemsSource = types;
            TypeBox.SelectedItem = said.Count == 1 ? types.First(t => Equals(t.Value, said[0])) : null;
        }
        _filling = false;
    }

    /// <summary>What is not as usual in each group, that is seen also when it is closed.</summary>
    void ShowSummaries()
    {
        var project = _process.Project;
        var own = _scope == Scope.Pages ? Chosen().Select(p => project.Pages[p].Own).ToList() : _scope == Scope.Type && ScopeType is { } type ? new() { project.OfType(type) } : null;
        var byHand = own?.Any(o => o.Angle != null || o.Crop != null) == true;
        string Summary(bool hand, params ChoiceGroup[] groups)
        {
            var changed = Enumerable.Range(0, _choices.Count).Where(i => groups.Contains(_choices[i].Group) && (own == null ? _choices[i].IsChanged(project.Document) : own.Any(_choices[i].IsSaid))).ToList();
            var many = changed.Count + (hand ? 1 : 0);
            if (many == 0) return own == null ? "De serie" : _scope == Scope.Pages && project.IsPrepared ? "Como las demás" : "Como el documento";
            if (many > 1) return many + " cambios";
            return hand ? "Recorte a mano" : $"{_choices[changed[0]].Title}: {(_boxes[changed[0]].SelectedItem is PageOption option ? PageChoice.Lower(option.Brief) : "distinto en cada una")}";
        }
        PlaceSummary.Text = Summary(byHand, ChoiceGroup.Turn, ChoiceGroup.Place);
        LookSummary.Text = Summary(false, ChoiceGroup.Look);
        TextSummary.Text = own == null && !_choices.Any(c => c.Group == ChoiceGroup.Text && c.IsChanged(project.Document))
            ? string.Join(", ", _languages.Where(l => _process.Languages.Contains(l.Key)).Select(l => l.Name)) : Summary(false, ChoiceGroup.Text);
        FileSummary.Text = own == null && !_choices.Any(c => c.Group == ChoiceGroup.File && c.IsChanged(project.Document)) ? "Título, autor, índice" : Summary(false, ChoiceGroup.File);
    }

    void Change(PageChoice choice, PageOption option)
    {
        var project = _process.Project;
        if (_scope == Scope.Pages) project.Change(Chosen(), own => choice.Set(own, option));
        else if (_scope == Scope.Type) { if (ScopeType is { } type) choice.Set(project.OfType(type), option); }
        else
        {
            choice.Set(project.Document, option);
            // How the pages are made is remembered for the next document; the rest is of this one
            _settings.Thickness = project.Document.Thickness ?? 1;
            _settings.Blackness = project.Document.Blackness ?? 0;
            _settings.Paper = project.Document.Paper ?? 0;
            _settings.Straighten = project.Document.Straighten ?? false;
            _settings.Margins = project.Document.Margins ?? 0;
            _settings.Background = project.Document.Background ?? 1;
            _settings.RemoveSpecks = project.Document.RemoveSpecks ?? true;
        }
        Changed();
    }

    /// <param name="type">Null = the one found.</param>
    void ChangeType(PageType? type)
    {
        foreach (var page in Chosen()) _process.Project.Pages[page].ChosenType = type;
        Guess(_process);
        Changed();
    }

    void Changed()
    {
        LeaveFrame(refresh: false);
        _unsaved = true;
        foreach (var item in _items) item.Refresh(_process.Project);
        ShowChoices();
        ShowPrepared();
        RefreshView();
    }

    void InitializeLanguages()
    {
        LanguagesHint.Text = $"Hasta {OcrSettings.MaxActive}. Cuantos menos, más rápido y menos confusiones.";
        MoreLanguages.Text = SystemEngine.MoreLanguages;
        MoreLanguages.IsVisible = MoreLanguages.Text.Length > 0 && OcrLanguages.Known.Any(k => _languages.All(l => l.Key != k.Key));
        foreach (var (key, name) in OcrLanguages.Known)
        {
            var box = new CheckBox { Content = name, Tag = key, IsChecked = _settings.Languages.Contains(key), IsEnabled = _languages.Any(l => l.Key == key), Width = 132 };
            box.IsCheckedChanged += (_, _) => { if (!_filling) ChangeLanguages(box); };
            LanguageBoxes.Children.Add(box);
        }
    }

    /// <summary>Those of the document, that may not be the ones of the last one.</summary>
    void ShowLanguages()
    {
        _filling = true;
        foreach (var box in LanguageBoxes.Children.OfType<CheckBox>()) box.IsChecked = _process.Languages.Contains((string)box.Tag);
        _filling = false;
    }

    void ChangeLanguages(CheckBox changed)
    {
        var chosen = LanguageBoxes.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
        if (chosen.Count is 0 or > OcrSettings.MaxActive)
        {
            _filling = true;
            changed.IsChecked = chosen.Count == 0;
            _filling = false;
            Say(chosen.Count == 0 ? "Tiene que quedar al menos un idioma." : $"Como mucho {OcrSettings.MaxActive} idiomas a la vez: quita uno antes.");
            return;
        }
        _settings.Languages = chosen;
        Say("");
        if (_process == null) return;
        StopView();
        _process.Languages = chosen;
        Changed();
    }
}
