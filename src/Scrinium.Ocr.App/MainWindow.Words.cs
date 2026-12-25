using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Scrinium.Ocr;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr.App;

/// <summary>The text of a page beside its drawing, and its doubtful words one after another to put them right.</summary>
internal sealed partial class MainWindow
{
    ScanImage _wordPicture;
    PageReading _wordReading;
    List<TextToken> _words = new();

    /// <summary>The one in the box, that may not be a doubtful one: any of them can be clicked.</summary>
    TextToken? _word;

    /// <summary>What to show of the page that comes: its first doubtful word, or the last one when going back.</summary>
    bool _fromTheEnd;

    /// <summary>The box keeps the keyboard from one page to the next.</summary>
    bool _reviewingWords;

    void InitializeWords()
    {
        WordView.ZoomAsked += ChangeZoom;
        WordView.Pressed += at => PickAt(at);
        PageText.AddHandler(PointerReleasedEvent, (_, _) => PickInText(), RoutingStrategies.Bubble, handledEventsToo: true);
        CorrectButton.Click += async (_, _) => await CorrectAsync();
        AcceptButton.Click += async (_, _) => await AcceptAsync();
        NextWordButton.Click += (_, _) => GoToDoubt(1);
        PreviousWordButton.Click += (_, _) => GoToDoubt(-1);
        WordBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (WordBox.Text == _word?.Text) await AcceptAsync();
            else await CorrectAsync();
        };
        WordBox.TextChanged += (_, _) => CorrectButton.IsEnabled = _word != null && WordBox.Text != _word?.Text;
    }

    /// <summary>The page that has just been read, with its words.</summary>
    async Task ShowTextAsync(OcrProcess process, int page, CancellationToken ct)
    {
        await Task.Run(() => process.ReadAsync(new[] { page }, null, ct), ct);
        var reading = process.HasText(page) ? process.Project.Pages[page].Reading : null;
        var picture = await Task.Run(() => process.ReadPictureAsync(page, ViewWidth, ct), ct);
        var words = reading == null ? new() : await process.WordsAsync(page, ct);
        var doubts = await process.DoubtsAsync(page, ct);
        ct.ThrowIfCancellationRequested();
        (_wordPicture, _wordReading, _words) = (picture, reading, words);
        WordView.Show(PageItem.ToBitmap(picture));
        PageText.Text = reading == null ? process.Project.SettingsOf(page).Recognise == false ? "" : process.Project.Pages[page].Reading?.Text ?? "" : PageWords.TextOf(reading);
        TextToken? first = doubts.Count == 0 ? null : _fromTheEnd ? doubts[^1] : doubts[0];
        _fromTheEnd = false;
        await PickAsync(first);
    }

    List<TextToken> Doubts => _wordReading == null ? new() : _process?.Project.Pages[_current].Doubts ?? new();

    /// <summary>Puts a word in the box.</summary>
    /// <param name="token">Null = there is none left in this page.</param>
    async Task PickAsync(TextToken? token)
    {
        if (_process is not { } process) return;
        var page = _current;
        _word = token;
        ShowMarks();
        ShowWordState();
        Suggestions.Children.Clear();
        EverywhereBox.IsVisible = false;
        WordCrop.Source = null;
        WordBox.Text = token?.Text ?? "";
        if (token is not { } word) { PageText.SelectionEnd = PageText.SelectionStart; return; }
        WordCrop.Source = PageItem.ToBitmap(Crop(word));
        SelectInText(word);
        if (_reviewingWords) { WordBox.Focus(); Dispatcher.UIThread.Post(WordBox.SelectAll); } // the text put a moment ago is not measured yet
        var suggested = await process.SuggestAsync(page, word.Text, CancellationToken.None);
        var others = await process.OthersAsync(word.Text, CancellationToken.None);
        if (_word != token || page != _current || !ReferenceEquals(process, _process)) return; // another one was picked meanwhile
        foreach (var said in suggested)
        {
            var button = new Button { Content = said, Padding = new Thickness(8, 3) };
            button.Click += async (_, _) => { WordBox.Text = said; await CorrectAsync(); };
            Suggestions.Children.Add(button);
        }
        EverywhereBox.IsVisible = others > 0;
        EverywhereBox.Content = others == 1 ? "También en el otro sitio donde pone lo mismo" : $"También en los otros {others} sitios donde pone lo mismo";
        EverywhereBox.IsChecked = Doubts.Contains(word); // one that is in the dictionary is right almost everywhere
    }

    void ShowWordState()
    {
        if (_process is not { } process) return;
        var doubts = Doubts;
        var many = _shown.Sum(i => process.Project.Pages[i.Index].Doubts?.Count ?? 0);
        var at = _word is { } word ? doubts.IndexOf(word) : -1;
        WordStateText.Text = _wordReading == null ? (process.Project.Pages[_current].HasItsText ? "Esta página conserva el texto que ya tenía, y no se cambia." : "De esta página no se guarda ningún texto.")
            : at >= 0 ? $"Palabra dudosa {at + 1} de {doubts.Count} en esta página" + (many > doubts.Count ? $" ({many} en total)" : "")
            : _word != null ? "Palabra elegida por ti"
            : (doubts.Count > 0 ? "" : "En esta página no hay palabras dudosas.") + (many > doubts.Count ? $" Quedan {many} en otras." : "") + (_wordReading.WordCount > 0 ? " Pulsa cualquier palabra para corregirla." : "");
        WordPanel.IsVisible = _word != null;
        NextWordButton.IsEnabled = PreviousWordButton.IsEnabled = many > 0;
        AcceptButton.IsVisible = at >= 0;
    }

    /// <summary>The doubtful ones outlined, and the one in the box more.</summary>
    void ShowMarks()
    {
        if (_wordReading is not { } reading || _wordPicture is not { } picture) { WordView.Marks = null; return; }
        Rect Of(PageBox box) => new(Part(box.Left, reading.PixelWidth), Part(box.Top, HeightOf(reading, picture)), Part(box.Width, reading.PixelWidth), Part(box.Height, HeightOf(reading, picture)));
        var marks = Doubts.Where(t => t != _word).SelectMany(t => PageWords.BoxesOf(reading, t)).Select(b => (Of(b), false)).ToList();
        if (_word is { } word) marks.AddRange(PageWords.BoxesOf(reading, word).Select(b => (Of(b), true)));
        WordView.Marks = marks;
        if (marks.Count > 0 && marks[^1].Item2) WordView.Reveal(marks[^1].Item1);
    }

    static double Part(double length, double whole) => whole <= 0 ? 0 : length / whole;

    static double HeightOf(PageReading reading, ScanImage picture) => (double)reading.PixelWidth * picture.Height / picture.Width;

    /// <summary>The word with what is around it, that often tells what it is. Of a cut one, both ends.</summary>
    ScanImage Crop(TextToken token)
    {
        var scale = (double)_wordPicture.Width / _wordReading.PixelWidth;
        var pieces = PageWords.BoxesOf(_wordReading, token).Select(b =>
        {
            double tall = b.Height * scale, side = tall * 3;
            int left = (int)Math.Max(0, b.Left * scale - side), top = (int)Math.Max(0, b.Top * scale - tall * 0.35);
            return (Left: left, Top: top, Width: (int)Math.Min(_wordPicture.Width, b.Right * scale + side) - left, Height: (int)Math.Min(_wordPicture.Height, b.Bottom * scale + tall * 0.35) - top);
        }).Where(p => p.Width > 0 && p.Height > 0).ToList();
        const int Gap = 12;
        int width = Math.Max(1, pieces.Sum(p => p.Width + Gap) - Gap), height = pieces.Count == 0 ? 1 : pieces.Max(p => p.Height), at = 0;
        var rgb = new byte[width * height * 3];
        Array.Fill(rgb, (byte)255);
        foreach (var piece in pieces)
        {
            for (var y = 0; y < piece.Height; y++) Array.Copy(_wordPicture.Rgb, ((piece.Top + y) * _wordPicture.Width + piece.Left) * 3, rgb, (y * width + at) * 3, piece.Width * 3);
            at += piece.Width + Gap;
        }
        return new ScanImage { Width = width, Height = height, Rgb = rgb };
    }

    // ---- Picking one ----

    /// <param name="at">From 0 to 1 of the page.</param>
    async void PickAt(Point at)
    {
        if (_wordReading is not { } reading || _work != null) return;
        double x = at.X * reading.PixelWidth, y = at.Y * HeightOf(reading, _wordPicture);
        var hit = _words.Where(t => PageWords.BoxesOf(reading, t).Any(b => x >= b.Left && x <= b.Right && y >= b.Top && y <= b.Bottom)).Cast<TextToken?>().FirstOrDefault();
        if (hit == null) return;
        _reviewingWords = true;
        await PickAsync(hit);
    }

    /// <summary>Where the text of each one begins in the box of the text.</summary>
    Dictionary<int, int> PlacesInText()
    {
        var places = new Dictionary<int, int>();
        var at = 0;
        foreach (var (first, last) in PageWords.LinesOf(_wordReading))
            for (var i = first; i <= last; i++) { places[i] = at; at += _wordReading.Words[i].Text.Length + 1; }
        return places;
    }

    async void PickInText()
    {
        if (_wordReading == null || _work != null || PageText.SelectionStart != PageText.SelectionEnd) return; // it is being selected to copy it
        var caret = PageText.CaretIndex;
        var places = PlacesInText();
        var hit = _words.Where(t => In(t.Word, t.Start, t.Length) || t.Rest >= 0 && In(t.Rest, 0, t.RestLength)).Cast<TextToken?>().FirstOrDefault();
        bool In(int word, int start, int length) => places.TryGetValue(word, out var place) && caret >= place + start && caret <= place + start + length;
        if (hit == null) return;
        _reviewingWords = true;
        await PickAsync(hit);
    }

    void SelectInText(TextToken token)
    {
        if (!PlacesInText().TryGetValue(token.Word, out var place)) return;
        PageText.CaretIndex = place + token.Start; // brings it to view
        (PageText.SelectionStart, PageText.SelectionEnd) = (place + token.Start, place + token.Start + token.Length);
    }

    /// <summary>The next doubtful word, or the one before: of this page, and then of the next page of the list that has some.</summary>
    async void GoToDoubt(int step)
    {
        if (_process is not { } process || _work != null) return;
        _reviewingWords = true;
        var doubts = Doubts;
        static (int, int) Order(TextToken t) => (t.Word, t.Start);
        TextToken? next = null;
        if (_word is { } now) next = (step > 0 ? doubts.Where(t => Order(t).CompareTo(Order(now)) > 0) : doubts.Where(t => Order(t).CompareTo(Order(now)) < 0).Reverse()).Cast<TextToken?>().FirstOrDefault();
        if (next != null) { await PickAsync(next); return; }
        var at = _shown.IndexOf(_items[_current]);
        var pages = step > 0 ? _shown.Skip(at + 1).Concat(_shown.Take(at)) : _shown.Take(at).Reverse().Concat(_shown.Skip(at + 1).Reverse());
        if (pages.FirstOrDefault(i => process.Project.Pages[i.Index].Doubts?.Count > 0) is { } page)
        {
            _fromTheEnd = step < 0;
            GoTo(page.Index);
        }
        else if (doubts.Count > 0) await PickAsync(step > 0 ? doubts[0] : doubts[^1]);
        else { await PickAsync(null); Say(_filter == null && !_onlyDoubtful ? "No quedan palabras dudosas en el documento." : "No quedan palabras dudosas en las páginas de la lista."); }
    }

    // ---- Putting it right ----

    async Task CorrectAsync()
    {
        if (_process is not { } process || _word is not { } word || _work != null) return;
        var text = WordBox.Text ?? "";
        var page = _current;
        var everywhere = EverywhereBox.IsVisible && EverywhereBox.IsChecked == true;
        var changed = await process.CorrectAsync(page, word, text, everywhere);
        _unsaved = true;
        if (everywhere) Say(changed.Count == 1 ? $"«{word.Text}» corregida en toda la página." : $"«{word.Text}» corregida en {changed.Count} páginas.");
        await AfterWordAsync(process, page, word);
    }

    /// <summary>The word is right although no dictionary has it.</summary>
    async Task AcceptAsync()
    {
        if (_process is not { } process || _word is not { } word || _work != null) return;
        var page = _current;
        if (Doubts.Contains(word))
        {
            await process.AcceptAsync(word.Text);
            _unsaved = true;
        }
        await AfterWordAsync(process, page, word);
    }

    async Task AfterWordAsync(OcrProcess process, int page, TextToken word)
    {
        if (!ReferenceEquals(process, _process)) return;
        foreach (var item in _items) item.Refresh(process.Project);
        ShowFilter();
        if (page != _current || _mode != TextMode) return;
        _words = await process.WordsAsync(page, CancellationToken.None);
        if (page != _current || _wordReading == null) return;
        PageText.Text = PageWords.TextOf(_wordReading);
        ShowMarks();
        GoToDoubt(1);
    }
}
