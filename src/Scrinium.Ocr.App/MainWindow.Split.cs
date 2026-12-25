using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>A sheet with two pages of a book made two, and back.</summary>
internal sealed partial class MainWindow
{
    void InitializeSplit()
    {
        HalvesButton.Click += async (_, _) => await SplitOrMendAsync(Chosen(), look: true);
        SplitPickedButton.Click += async (_, _) => await SplitOrMendAsync(Picked(), look: false);
        CutApplyButton.Click += async (_, _) =>
        {
            var cut = new Dictionary<int, double> { [_framed] = FrameEditor.Cut ?? 0.5 };
            LeaveFrame(refresh: false);
            await SplitAsync(cut.Keys.ToList(), cut);
        };
        CutCancelButton.Click += (_, _) => LeaveFrame();
    }

    /// <summary>What the button does with those pages: null text = nothing.</summary>
    (string Text, bool Mends) SplitOf(List<int> pages)
    {
        if (_process?.Project is not { } project || pages.Count == 0) return (null, false);
        if (pages.All(project.CanMend)) return (pages.Count == 1 || pages.Count == 2 && pages[1] == pages[0] + 1 && !project.Pages[pages[0]].Half.Second ? "Juntar las dos mitades" : "Juntar las mitades", true);
        return pages.Any(project.CanSplit) ? (pages.Count == 1 ? "Partir en dos" : "Partir en dos las dobles", false) : (null, false);
    }

    /// <param name="look">With a single page, the place is shown before it is cut.</param>
    async Task SplitOrMendAsync(List<int> pages, bool look)
    {
        if (_work != null || SplitOf(pages) is not { Text: not null } does) return;
        if (does.Mends) await MendAsync(pages);
        else if (look && pages.Count == 1) OpenCut();
        else await SplitAsync(pages.Where(_process.Project.CanSplit).ToList(), null);
    }

    async void OpenCut()
    {
        if (_process is not { } process || _work != null) return;
        LeaveFrame(refresh: false);
        StopView();
        var source = _view = new CancellationTokenSource();
        var page = _current;
        BusyText.Text = "Buscando el lomo en la página " + (page + 1) + "…";
        Busy.IsVisible = true;
        try
        {
            var found = await Task.Run(() => process.GutterAsync(page, ViewWidth, source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            _framed = page;
            FrameEditor.Show(PageItem.ToBitmap(found.Picture));
            (FrameEditor.Angle, FrameEditor.Cut) = (0, found.At);
            (FrameBar.IsVisible, CutBar.IsVisible) = (false, true);
            FramePanel.IsVisible = true;
            FrameEditor.Focus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            OcrLog.Current.Error("Partir la página " + (page + 1), ex);
            Say("No se pudo preparar la página " + (page + 1) + ": " + ex.Message);
        }
        finally { if (ReferenceEquals(_view, source)) Busy.IsVisible = false; }
    }

    /// <param name="cuts">Null = where the spine is found, and only the pages that are as wide as two.</param>
    async Task SplitAsync(List<int> pages, Dictionary<int, double> cuts)
    {
        if (_process is not { } process || _work != null || pages.Count == 0) return;
        StopView();
        await DoAsync("Partiendo las páginas…", async ct =>
        {
            if (cuts == null)
            {
                cuts = new();
                for (var i = 0; i < pages.Count; i++)
                {
                    Advance("Buscando el lomo en la página " + (pages[i] + 1), i, pages.Count);
                    var page = pages[i];
                    var found = await Task.Run(() => process.GutterAsync(page, 1200, ct), ct);
                    if (found.Double) cuts[page] = found.At;
                }
                if (cuts.Count == 0) return pages.Count == 1 ? "Esta página no es más ancha que alta: ábrela en el documento para partirla por donde quieras." : "Ninguna de esas páginas es más ancha que alta.";
                Say("Partiendo las páginas…");
                Progress.IsIndeterminate = true;
            }
            var made = cuts.Keys.Order().ToList();
            var before = Places();
            await Task.Run(() => process.SplitAsync(cuts, ct), ct);
            Rebuild(before, made[0]);
            // Each cut moved on the ones after it
            await PrepareNewAsync(process, made.SelectMany((p, i) => new[] { p + i, p + i + 1 }).ToList(), ct);
            var left = pages.Count - made.Count;
            return (made.Count == 1 ? $"Página {made[0] + 1} partida en dos." : made.Count + " páginas partidas en dos.") + (left == 0 ? "" : left == 1 ? " Otra se queda entera porque no es más ancha que alta." : $" Otras {left} se quedan enteras porque no son más anchas que altas.");
        }, "No se pudo partir");
        ShowAfterSplitting();
    }

    async Task MendAsync(List<int> pages)
    {
        if (_process is not { } process) return;
        StopView();
        await DoAsync("Juntando las mitades…", async ct =>
        {
            var before = Places();
            var first = pages.Min();
            if (process.Project.Pages[first].Half.Second) first--;
            await Task.Run(() => process.MendAsync(pages, ct), ct);
            Rebuild(before, first);
            return "Vuelven a ser una página, como estaba.";
        }, "No se pudieron juntar");
        ShowAfterSplitting();
    }

    async Task PrepareNewAsync(OcrProcess process, List<int> pages, CancellationToken ct)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            Advance("Leyendo la página " + (pages[i] + 1), i, pages.Count);
            var page = pages[i];
            await Task.Run(() => process.PrepareAsync(page, ct), ct);
            ShowRead(_items[page]);
        }
        Guess(process);
    }

    Dictionary<OcrProjectPage, PageItem> Places() => _items.ToDictionary(i => _process.Project.Pages[i.Index]);

    /// <summary>There are more pages, or fewer: each one that was there keeps its drawing.</summary>
    void Rebuild(Dictionary<OcrProjectPage, PageItem> before, int current)
    {
        var project = _process.Project;
        var reviewed = _reviewed.ToHashSet();
        _unsaved = true;
        _toDraw.Clear();
        _toEnlarge.Clear();
        _reviewed = new();
        _items = project.Pages.Select((page, i) =>
        {
            var item = new PageItem(i, project.IsPdf ? null : "");
            item.Renew(project);
            var had = before.GetValueOrDefault(page);
            if (had != null) item.Take(had);
            if (_reviewing && !item.Gone && (had == null || reviewed.Contains(had))) { _reviewed.Add(item); item.Picked = had == null; }
            return item;
        }).ToList();
        foreach (var item in before.Values) item.Retire();
        _current = project.PlaceOf(current);
        _filling = true;
        PageList.ItemsSource = null; // what was chosen in it are the items of before
        _filling = false;
        List(Listed());
    }

    void ShowAfterSplitting()
    {
        if (_process == null) return;
        List(Listed());
        ShowChoices();
        if (!_reviewing) { RefreshView(); return; }
        CountTurns();
        LayOutTurns();
        ShowJoin();
    }
}
