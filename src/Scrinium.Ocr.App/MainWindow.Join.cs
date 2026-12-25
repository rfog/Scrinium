using Avalonia.Interactivity;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

/// <summary>In the review of the turns, several pages made one, as a mural printed on two facing pages, and back.</summary>
internal sealed partial class MainWindow
{
    /// <summary>The pages of the document: those joined to another one are not.</summary>
    IEnumerable<PageItem> Present => _items.Where(i => !i.Gone);

    void InitializeJoin()
    {
        JoinButton.Click += async (_, _) => await JoinAsync(Picked(), null);
        SeparateButton.Click += async (_, _) => await SeparateAsync(Picked()[0]);
        OrderButton.Click += async (_, _) => await JoinAsync(Picked(), LayoutOf(Picked()[0]) with { Reversed = !LayoutOf(Picked()[0]).Reversed });
        StackButton.Click += async (_, _) => await JoinAsync(Picked(), JoinLayout.Seen(!IsStacked(Picked()[0]), _process.Project.TurnsOf(Picked()[0])));
        UnpickButton.Click += (_, _) => Unpick();
    }

    List<int> Picked() => _reviewed.Where(i => i.Picked).Select(i => i.Index).ToList();
    JoinLayout LayoutOf(int page) => _process.Project.Pages[page].Joined.Layout;

    /// <summary>One over the other as they are seen, once turned.</summary>
    bool IsStacked(int page) => LayoutOf(page).Stacked != (_process.Project.TurnsOf(page) % 2 != 0);

    void OnPick(object sender, RoutedEventArgs e) => ShowJoin();

    void Unpick()
    {
        foreach (var item in _items) item.Picked = false;
        ShowJoin();
    }

    /// <summary>What can be done with the pages that are marked.</summary>
    void ShowJoin()
    {
        var picked = Picked();
        // The bar is there with nothing marked: if it came with the first mark, it would push the pages down and the second click would miss
        UnpickButton.IsVisible = picked.Count > 0;
        if (picked.Count == 0 || _process == null)
        {
            JoinButton.IsVisible = SeparateButton.IsVisible = OrderButton.IsVisible = StackButton.IsVisible = false;
            JoinText.Text = "Para unir en una sola página una lámina a doble página, marca sus páginas.";
            return;
        }
        var project = _process.Project;
        var joined = picked.Count == 1 && project.Pages[picked[0]].Joined != null;
        var places = project.PlacesToJoin(picked);
        JoinButton.IsVisible = !joined;
        JoinButton.IsEnabled = places != null;
        SeparateButton.IsVisible = OrderButton.IsVisible = StackButton.IsVisible = joined;
        var split = SplitOf(picked);
        SplitPickedButton.IsVisible = !joined;
        SplitPickedButton.IsEnabled = split.Text != null;
        SplitPickedButton.Content = split.Text ?? "Partir en dos";
        if (joined) StackButton.Content = IsStacked(picked[0]) ? "Poner una al lado de otra" : "Poner una debajo de otra";
        JoinText.Text = joined ? $"Páginas {project.NumberOf(picked[0])}, unidas en una."
            : places != null ? $"Páginas {PageChoice.Describe(places)}."
            : picked.Count == 1 ? $"Página {picked[0] + 1}. Para unirla, marca también las que van con ella."
            : picked.Count > OcrProject.MostJoined ? $"Se pueden unir hasta {OcrProject.MostJoined} páginas." : "Solo se unen páginas seguidas.";
    }

    /// <param name="layout">Null = as is usual in the document.</param>
    async Task JoinAsync(List<int> pages, JoinLayout? layout)
    {
        if (_process is not { } process || _work != null || pages.Count == 0) return;
        await DoAsync("Uniendo las páginas…", async ct =>
        {
            var place = await Task.Run(() => process.JoinAsync(pages, layout, ct), ct);
            Renewed(place, process.Project.Pages[place].Joined.Parts.Count);
            await Task.Run(() => process.PrepareAsync(place, ct), ct); // its turn and its type
            Guess(process);
            return $"Páginas {process.Project.NumberOf(place)} unidas en una.";
        }, "No se pudieron unir las páginas");
        ShowAfterJoining();
    }

    async Task SeparateAsync(int page)
    {
        if (_process is not { } process || _work != null || process.Project.Pages[page].Joined is not { } joined) return;
        await DoAsync("Separando las páginas…", async ct =>
        {
            await Task.Run(() => process.SeparateAsync(page, ct), ct);
            Renewed(page, joined.Parts.Count);
            Guess(process);
            return $"Páginas {page + 1}-{page + joined.Parts.Count} separadas.";
        }, "No se pudieron separar las páginas");
        ShowAfterJoining();
    }

    /// <summary>Those places have other pages now.</summary>
    void Renewed(int first, int count)
    {
        _unsaved = true;
        var project = _process.Project;
        var changed = _items.GetRange(first, count);
        foreach (var item in changed) { item.Renew(project); item.Picked = true; }
        _reviewed = _reviewed.Union(changed).Where(i => !i.Gone).OrderBy(i => i.Index).ToList();
        _current = project.PlaceOf(_current);
        List(Listed());
    }

    void ShowAfterJoining()
    {
        if (_process == null || !_reviewing) return;
        List(Listed()); // of another type, perhaps
        CountTurns();
        LayOutTurns();
        ShowJoin();
        ShowChoices();
    }
}
