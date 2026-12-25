using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

internal sealed partial class OcrProcess
{
    TextCheck _check;

    /// <summary>What is always misread in the same way is put right when a page is read, and the doubtful words are looked for. Not in Scrinium, where nobody looks at them.</summary>
    public bool ChecksWords { get; init; }

    /// <summary>Null = nothing is checked.</summary>
    TextCheck Check
    {
        get
        {
            if (!ChecksWords) return null;
            var languages = _languages;
            if (_check == null || !_check.Languages.SequenceEqual(languages)) _check = new TextCheck(_engine.Spelling, languages);
            return _check;
        }
    }

    /// <summary>What was read in it goes to the new document.</summary>
    public bool HasText(int page) =>
        Project.Pages[page] is { PartOf: null, Reading: not null, HasItsText: false } && Project.SettingsOf(page) is { Skip: not true, Recognise: not false } && !NeedsReading(page);

    /// <summary>There are dictionaries: without them only what cannot be a word in any language is found.</summary>
    public bool HasDictionary => Check?.Works == true;

    /// <summary>Looks for the doubtful words in all that has been read (<see cref="OcrProjectPage.Doubts"/>).</summary>
    public Task FindDoubtsAsync(CancellationToken ct) => OneAtATime(() =>
    {
        if (Check is not { } check) return Task.FromResult(false);
        var read = Enumerable.Range(0, Project.Pages.Count).Where(HasText).Select(i => (i, Project.Pages[i].Reading)).ToList();
        var found = check.Doubts(read, Project.Accepted);
        for (var i = 0; i < Project.Pages.Count; i++) Project.Pages[i].Doubts = found.GetValueOrDefault(i);
        return Task.FromResult(true);
    }, ct);

    /// <summary>Those of a page, by what is known of the document.</summary>
    public Task<List<TextToken>> DoubtsAsync(int page, CancellationToken ct) => Task.Run(() =>
    {
        if (Check is not { } check || !HasText(page)) return new List<TextToken>();
        return Project.Pages[page].Doubts ??= check.DoubtsIn(Project.Pages[page].Reading, Project.Accepted);
    }, ct);

    /// <summary>All the words of a page.</summary>
    public Task<List<TextToken>> WordsAsync(int page, CancellationToken ct) => Task.Run(() => Project.Pages[page].Reading is { } reading ? PageWords.TokensOf(reading, Check is { Works: true } check ? check.IsWord : null) : new(), ct);

    public Task<List<string>> SuggestAsync(int page, string word, CancellationToken ct) => Task.Run(() => Check?.Suggest(Project.Pages[page].Reading?.Language ?? _languages[0], word) ?? new(), ct);

    /// <summary>In how many other places of the document that word is written.</summary>
    public Task<int> OthersAsync(string word, CancellationToken ct) => Task.Run(() => Enumerable.Range(0, Project.Pages.Count).Where(HasText).Sum(i => Places(i, word).Count) - 1, ct);

    List<TextToken> Places(int page, string word)
    {
        var reading = Project.Pages[page].Reading;
        return PageWords.TokensOf(reading, Check is { Works: true } check ? check.IsWord : null).Where(t => t.Text == word).ToList();
    }

    /// <summary>Writes what somebody saw in the place of a word that was read badly.</summary>
    /// <param name="text">Empty = there is nothing written there.</param>
    /// <param name="everywhere">Also in the other places where the same was read.</param>
    /// <returns>The pages that changed.</returns>
    public Task<List<int>> CorrectAsync(int page, TextToken token, string text, bool everywhere) => OneAtATime(() => Task.Run(() =>
    {
        text = string.Join(" ", text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        var changed = new List<int>();
        // Whoever writes a word knows it is right
        foreach (var word in PageWords.Split(text)) Project.Accepted.Add(word);
        foreach (var i in everywhere ? Enumerable.Range(0, Project.Pages.Count).Where(i => i == page || HasText(i)) : new[] { page })
        {
            var reading = Project.Pages[i].Reading;
            var places = everywhere ? Places(i, token.Text) : new() { token };
            if (places.Count == 0) continue;
            foreach (var place in Enumerable.Reverse(places)) PageWords.Replace(reading, place, text);
            reading.Corrected += places.Count;
            reading.Text = PageWords.TextOf(reading);
            Project.Pages[i].Doubts = Check?.DoubtsIn(reading, Project.Accepted);
            changed.Add(i);
        }
        return changed;
    }), CancellationToken.None);

    /// <summary>The word is right, here and wherever it is.</summary>
    public Task AcceptAsync(string word) => OneAtATime(() =>
    {
        Project.Accepted.Add(word);
        foreach (var page in Project.Pages) page.Doubts?.RemoveAll(t => t.Text == word);
        return Task.FromResult(true);
    }, CancellationToken.None);

    /// <summary>The page upright, with its dots where <see cref="PageReading.Words"/> say once it is taken to that width.</summary>
    public Task<ScanImage> ReadPictureAsync(int page, int width, CancellationToken ct) => OneAtATime(async () =>
    {
        using var picture = await DrawAsync(page, width, ct).ConfigureAwait(false);
        return Fit(picture, Project.Pages[page].Reading?.Turns ?? 0, width);
    }, ct);
}
