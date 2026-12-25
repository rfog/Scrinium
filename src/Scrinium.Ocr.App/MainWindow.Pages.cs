using Avalonia.Controls;
using Avalonia.Input;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>The list of pages: which one is seen, which ones are chosen, and their small drawings.</summary>
internal sealed partial class MainWindow
{
    const int ThumbnailWidth = 220;

    /// <summary>The page being looked at, from 0.</summary>
    int _current;

    /// <summary>The pages of the list: all, or those of a type.</summary>
    List<PageItem> _shown = new();
    PageType? _filter;

    /// <summary>Only those with many doubtful words. A page put right stays until another list is chosen: it is still being looked at.</summary>
    bool _onlyDoubtful;
    readonly Stack<PageItem> _toDraw = new();
    bool _drawing;

    void InitializePages()
    {
        PageList.SelectionChanged += OnSelection;
        PageList.ContainerPrepared += (_, e) => { if (e.Index >= 0 && e.Index < _shown.Count) DrawSoon(_shown[e.Index]); };
        AllButton.Click += (_, _) => Choose(_shown.Select(i => i.Index).ToList());
        TypeFilter.SelectionChanged += (_, _) => { if (!_filling && TypeFilter.SelectedItem is PageOption option) FilterBy(option.Value as PageType?, Equals(option.Value, Doubtful)); };
        RangeBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (OcrProject.ParsePages(RangeBox.Text, _items.Count) is { } pages) { Say(""); Choose(pages.Select(_process.Project.PlaceOf).Distinct().ToList()); }
            else Say("No entiendo esas páginas. Escribe, por ejemplo, 1-3, 8, 12- (hay " + _items.Count + ").");
        };
    }

    /// <param name="recovered">Null = nothing was done with it before.</param>
    void ShowPages(SavedWork recovered)
    {
        var project = _process.Project;
        _toDraw.Clear();
        _toEnlarge.Clear();
        _items = project.Pages.Select((p, i) => new PageItem(i, project.IsPdf ? null : PageItem.NameOf(p))).ToList();
        foreach (var item in _items) item.Renew(project);
        Guess(_process);
        _current = recovered == null ? 0 : project.PlaceOf(Math.Clamp(recovered.Page, 0, _items.Count - 1));
        RangeBox.Text = "";
        DocumentScope.IsChecked = true;
        (_filter, _onlyDoubtful) = (null, false);
        List(Listed());
        ShowFilter();
        _begun = recovered != null && project.Pages.Any(p => p.Type != null);
        LeaveTurns();
        ShowChoices();
        RefreshView();
    }

    List<int> Chosen() => PageList.SelectedItems?.OfType<PageItem>().Select(i => i.Index).OrderBy(i => i).ToList() ?? new();

    void Choose(List<int> pages)
    {
        if (pages.Any(p => !_shown.Contains(_items[p]))) FilterBy(null); // they were asked for by number
        PageList.Selection.BeginBatchUpdate();
        PageList.Selection.Clear();
        foreach (var page in pages) PageList.Selection.Select(_shown.IndexOf(_items[page]));
        PageList.Selection.EndBatchUpdate();
        PageList.ScrollIntoView(_items[pages[0]]);
        PagesScope.IsChecked = true;
    }

    void GoTo(int page)
    {
        if (page < 0 || page >= _items.Count) return;
        if (!_shown.Contains(_items[page])) FilterBy(null);
        PageList.SelectedItem = _items[page];
        PageList.ScrollIntoView(_items[page]);
    }

    /// <param name="step">1 the next page of the list, -1 the one before.</param>
    void Step(int step)
    {
        var at = _shown.IndexOf(_items[_current]) + step;
        if (at >= 0 && at < _shown.Count) GoTo(_shown[at].Index);
    }

    /// <summary>All the pages there are, or those of the type chosen.</summary>
    List<PageItem> Listed() => Present.Where(i => (_filter == null || TypeOf(i.Index) == _filter) && (!_onlyDoubtful || _process.Project.Pages[i.Index].ReadBadly)).ToList() is { Count: > 0 } some ? some : Present.ToList();

    /// <summary>Puts these pages in the list, with the one being looked at still chosen if it is among them.</summary>
    void List(List<PageItem> pages)
    {
        var chosen = Chosen().Where(i => i < _items.Count && pages.Contains(_items[i])).ToList();
        _filling = true;
        _shown = pages;
        PageList.ItemsSource = pages;
        if (chosen.Count == 0) chosen.Add(pages.Contains(_items[_current]) ? _current : pages[0].Index);
        foreach (var page in chosen) PageList.Selection.Select(pages.IndexOf(_items[page]));
        _filling = false;
        if (!chosen.Contains(_current)) _current = chosen[0];
        PageList.ScrollIntoView(_items[_current]);
    }

    /// <param name="type">Null = all.</param>
    void FilterBy(PageType? type, bool doubtful = false)
    {
        var was = _current;
        (_filter, _onlyDoubtful) = (type, doubtful);
        List(Listed());
        ShowFilter();
        // Whoever wants to see those of a type is about to choose how they are; and with all of them, the document
        (type == null ? _scope == Scope.Type ? DocumentScope : null : TypeScope)?.SetCurrentValue(RadioButton.IsCheckedProperty, true);
        ShowChoices();
        if (doubtful && _mode != TextMode) { _reviewingWords = true; TextMode.IsChecked = true; } // to put them right
        else if (_current != was) RefreshView();
    }

    const string Doubtful = "doubtful";

    PageType? TypeOf(int page) => _process.Project.Pages[page].Type;

    /// <summary>The types there are and how many pages of each; those that have just changed of type leave the list or come into it.</summary>
    void ShowFilter()
    {
        if (_process is not { } process) return;
        var ready = process.Project.IsPrepared && _work == null;
        var options = new List<PageOption> { new($"Todas ({Present.Count()})", null) };
        options.AddRange(PageChoice.Types.Select(t => (Type: t, Many: Present.Count(i => TypeOf(i.Index) == t))).Where(t => t.Many > 0).Select(t => new PageOption($"{PageChoice.TypeNames(t.Type)} ({t.Many})", t.Type)));
        var doubtful = Present.Count(i => process.Project.Pages[i.Index].ReadBadly);
        if (doubtful > 0 || _onlyDoubtful) options.Add(new PageOption($"Con texto dudoso ({doubtful})", Doubtful));
        object chosen = _onlyDoubtful ? Doubtful : _filter;
        TypeFilter.IsEnabled = ready;
        if (_onlyDoubtful && !_shown.All(i => _items.Contains(i) && !i.Gone)) { FilterBy(null); return; } // joined or cut
        if (_filter != null)
        {
            var pages = Present.Where(i => TypeOf(i.Index) == _filter).ToList();
            if (pages.Count == 0) { FilterBy(null); return; }
            if (!pages.SequenceEqual(_shown))
            {
                var was = _current;
                List(pages);
                ShowChoices(); // they are for other pages now
                if (_current != was) RefreshView();
            }
        }
        if (TypeFilter.ItemsSource is List<PageOption> old && old.SequenceEqual(options) && Equals((TypeFilter.SelectedItem as PageOption)?.Value, chosen)) return;
        var filling = _filling;
        _filling = true;
        TypeFilter.ItemsSource = options;
        TypeFilter.SelectedItem = options.First(o => Equals(o.Value, chosen));
        _filling = filling;
    }

    void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_process == null || _filling) return;
        var chosen = Chosen();
        if (chosen.Count == 0) { PageList.SelectedItem = _shown.Contains(_items[_current]) ? _items[_current] : _shown[0]; return; }
        // The last one that was added is looked at; of a group, the first
        var added = e.AddedItems.OfType<PageItem>().Select(i => i.Index).ToList();
        var page = added.Count == 1 ? added[0] : chosen.Contains(_current) ? _current : chosen[0];
        if (chosen.Count > 1) PagesScope.IsChecked = true; // choosing several has no other use
        ShowChoices();
        if (page == _current) return;
        _current = page;
        if (_begun) _unsaved = true; // one goes on where one was
        RefreshView();
    }

    /// <summary>Only what is on view is drawn, the last to appear first: a book has hundreds of pages.</summary>
    void DrawSoon(PageItem item)
    {
        if (item.Asked) return;
        item.Asked = true;
        _toDraw.Push(item);
        if (!_drawing) _ = DrawThumbnailsAsync();
    }

    /// <summary>After reading it: a page the system draws badly is known then, and from then on it is drawn in another way.</summary>
    void ShowRead(PageItem item)
    {
        var project = _process.Project;
        item.Refresh(project);
        if (project.Pages[item.Index].Reading?.Redrawn != true || item.Redrawn) return;
        item.Redrawn = true;
        item.Asked = false;
        DrawSoon(item);
    }

    async Task DrawThumbnailsAsync()
    {
        _drawing = true;
        try
        {
            while (_toDraw.TryPop(out var item))
            {
                if (_process is not { } process) continue;
                var version = item.Version;
                try
                {
                    var drawn = await Task.Run(() => process.OriginalAsync(item.Index, ThumbnailWidth * item.Across, CancellationToken.None));
                    if (item.Version == version) item.SetDrawing(drawn);
                }
                catch (Exception ex)
                {
                    if (!ReferenceEquals(process, _process) || item.Version != version) continue; // another document was opened meanwhile
                    OcrLog.Warn("Miniatura de la página " + item.Number, ex);
                    process.Project.Pages[item.Index].Problem ??= ex.Message;
                    item.Refresh(process.Project);
                }
            }
        }
        finally { _drawing = false; }
    }
}
