using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>A page in the review of the turns, as wide as was chosen there.</summary>
internal sealed record TurnCell(PageItem Page, double Width);

/// <summary>All the rows are as high, so the place of any page is known without drawing those before it.</summary>
internal sealed record TurnRow(IReadOnlyList<TurnCell> Cells, double Height);

/// <summary>The review of the turns: all the pages as they will be, to put right those the program got wrong.</summary>
internal sealed partial class MainWindow
{
    /// <summary>Margins, buttons and frame around the picture of a cell.</summary>
    const double AroundPicture = 60, CellMargin = 12;
    const int LargeWidth = 640;

    readonly Stack<PageItem> _toEnlarge = new();
    bool _reviewing, _enlarging;

    /// <summary>Those of the button pressed, at that moment: one that is put right does not vanish from under the pointer.</summary>
    List<PageItem> _reviewed = new();
    int _columns;

    void InitializeTurns()
    {
        TurnSize.Value = Math.Clamp(_settings.TurnSize, TurnSize.Minimum, TurnSize.Maximum);
        PagesView.IsCheckedChanged += (_, _) => { if (PagesView.IsChecked == true) ReviewTurns(); else LeaveTurns(); };
        foreach (var button in new[] { AllTurns, FoundTurns, FixedTurns }) button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true && _reviewing) ShowTurnsOf(button); };
        TurnSize.ValueChanged += (_, _) => { _settings.TurnSize = TurnSize.Value; if (_reviewing) LayOutTurns(); };
        TurnsScroll.SizeChanged += (_, e) => { if (_reviewing && e.WidthChanged && ColumnsThatFit() != _columns) LayOutTurns(); };
        TurnRows.ContainerPrepared += (_, e) => { if (TurnRows.Items[e.Index] is TurnRow row) ShowRow(row); };
        TurnRows.ContainerClearing += (_, e) => { if (e.Container.DataContext is TurnRow row) foreach (var cell in row.Cells) HideCell(cell.Page); };
    }

    void ReviewTurns()
    {
        if (_reviewing || _process == null) return;
        StopView();
        _reviewing = true;
        ShowState();
        // Those that were turned are what there is to look at, if there are any
        var button = _items.Any(i => i.TurnedByItself) ? FoundTurns : AllTurns;
        if (button.IsChecked == true) ShowTurnsOf(button); else button.IsChecked = true;
    }

    void LeaveTurns()
    {
        DocumentView.IsChecked = true;
        if (!_reviewing) return;
        _reviewing = false;
        Unpick();
        TurnRows.ItemsSource = null;
        foreach (var item in _reviewed) HideCell(item);
        _reviewed = new();
        ShowState();
        RefreshView();
    }

    void ShowTurnsOf(RadioButton button)
    {
        Unpick();
        _reviewed = Present.Where(i => button == FoundTurns ? i.TurnedByItself : button != FixedTurns || i.Locked).ToList();
        NoTurns.Text = button == FixedTurns ? "No has fijado el giro de ninguna página." : "El programa no ha girado ninguna página.";
        NoTurns.IsVisible = _reviewed.Count == 0;
        CountTurns();
        LayOutTurns(fromTheTop: true);
    }

    void CountTurns()
    {
        AllTurns.Content = $"Todas ({Present.Count()})";
        FoundTurns.Content = $"Giradas por el programa ({Present.Count(i => i.TurnedByItself)})";
        FixedTurns.Content = $"Fijadas a mano ({Present.Count(i => i.Locked)})";
    }

    int ColumnsThatFit()
    {
        var width = (TurnsScroll.Bounds.Width > 0 ? TurnsScroll.Bounds.Width : Bounds.Width) - 24;
        return Math.Max(1, (int)(width / (TurnSize.Value + CellMargin)));
    }

    /// <summary>Puts the pages in rows of as many as fit, with the one that was at the top still there.</summary>
    void LayOutTurns(bool fromTheTop = false)
    {
        var first = !fromTheTop && TurnRows.ItemsSource is List<TurnRow> { Count: > 0 } old ? (int)(TurnsScroll.Offset.Y / old[0].Height) * _columns : 0;
        _columns = ColumnsThatFit();
        double width = TurnSize.Value, height = Math.Round(width * 1.35) + AroundPicture;
        var rows = _reviewed.Chunk(_columns).Select(pages => new TurnRow(pages.Select(p => new TurnCell(p, width)).ToList(), height)).ToList();
        TurnRows.ItemsSource = rows;
        TurnsScroll.UpdateLayout();
        TurnsScroll.Offset = new(0, first / _columns * height);
    }

    void ResizeTurns(int step) => TurnSize.Value += step * 40;

    void ShowRow(TurnRow row)
    {
        var large = row.Cells[0].Width * RenderScaling > ThumbnailWidth * 1.15;
        foreach (var cell in row.Cells.Reverse())
        {
            cell.Page.OnView = true;
            if (!large) { DrawSoon(cell.Page); continue; }
            if (cell.Page.HasLarge) continue;
            _toEnlarge.Push(cell.Page);
        }
        if (large && !_enlarging) _ = EnlargeAsync();
    }

    static void HideCell(PageItem page)
    {
        page.OnView = false;
        page.SetLarge(null);
    }

    /// <summary>Only the pages on view have a large drawing.</summary>
    async Task EnlargeAsync()
    {
        _enlarging = true;
        try
        {
            while (_toEnlarge.TryPop(out var item))
            {
                if (_process is not { } process || !item.OnView || item.HasLarge) continue;
                var version = item.Version;
                try
                {
                    var drawn = await Task.Run(() => process.OriginalAsync(item.Index, LargeWidth * item.Across, CancellationToken.None));
                    if (item.OnView && item.Version == version) item.SetLarge(drawn);
                }
                catch (Exception ex) { if (ReferenceEquals(process, _process)) { OcrLog.Warn("Página " + item.Number + " en la revisión de giros", ex); DrawSoon(item); } }
            }
        }
        finally { _enlarging = false; }
    }

    static PageItem PageOf(object sender) => ((sender as Control)?.DataContext as TurnCell)?.Page;

    void OnTurnLeft(object sender, RoutedEventArgs e) => Turn(PageOf(sender), (project, i) => project.FixTurn(i, -1));
    void OnTurnRight(object sender, RoutedEventArgs e) => Turn(PageOf(sender), (project, i) => project.FixTurn(i, 1));
    void OnTurnLock(object sender, RoutedEventArgs e) => Turn(PageOf(sender), (project, i) => { if (project.Pages[i].Own.Turns == null) project.FixTurn(i, 0); else project.Pages[i].Own.Turns = null; });

    void Turn(PageItem page, Action<OcrProject, int> change)
    {
        if (page == null || _process is not { } process || _work != null) return;
        change(process.Project, page.Index);
        _unsaved = true;
        page.Refresh(process.Project);
        CountTurns();
        ShowPrepared();
        ShowChoices();
        ShowJoin();
    }

    void OnTurnOpen(object sender, TappedEventArgs e)
    {
        if (PageOf(sender) is not { } page) return;
        LeaveTurns();
        GoTo(page.Index);
    }
}
