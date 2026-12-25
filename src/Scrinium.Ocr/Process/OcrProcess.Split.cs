using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;
using PdfPages = Scrinium.Search.PdfPages;

namespace Scrinium.Ocr;

/// <summary>A page upright and where it would be cut in two.</summary>
/// <param name="Double">It is as wide as two pages.</param>
internal readonly record struct GutterFound(ScanImage Picture, double At, bool Double);

internal sealed partial class OcrProcess
{
    /// <summary>Where the page would be cut in two; it is read first when its turn is not known.</summary>
    public Task<GutterFound> GutterAsync(int page, int width, CancellationToken ct) => OneAtATime(async () =>
    {
        if (NeedsReading(page)) await TryReadAsync(page, ct).ConfigureAwait(false);
        var (reading, turns) = AsWritten(page);
        using var picture = await DrawAsync(page, width, ct).ConfigureAwait(false);
        var upright = Fit(picture, turns, width);
        return new GutterFound(upright, PageGutter.Find(upright, reading?.Words ?? new List<ScanWord>(), reading?.PixelWidth ?? 0), PageGutter.LooksDouble(upright.Width, upright.Height));
    }, ct);

    /// <summary>
    /// Makes two pages of each of those, the left one first; the ones after them move on, and the new ones have to be read. All of them or none.
    /// In a PDF a working copy of it, with one page for each of the project, takes the place of the original.
    /// </summary>
    /// <param name="cuts">Page and where it is cut, as a fraction of its width once upright.</param>
    /// <param name="turns">How each one is made upright; null = as is known now.</param>
    public Task SplitAsync(IReadOnlyDictionary<int, double> cuts, CancellationToken ct, IReadOnlyDictionary<int, int> turns = null) => OneAtATime(async () =>
    {
        if (cuts.Keys.Any(i => !Project.CanSplit(i))) throw new ArgumentException("esa página ya está partida o unida a otra");
        var made = cuts.ToDictionary(c => c.Key, c => (First: Half(c.Key, c.Value, turns?[c.Key], false), Second: Half(c.Key, c.Value, turns?[c.Key], true)));
        if (Project.IsPdf) await RenewPdfAsync(p => made.TryGetValue(p, out var halves) ? new[] { halves.First, halves.Second } : new[] { Project.Unjoined(p) }, ct).ConfigureAwait(false);
        else
            try { foreach (var (first, second) in made.Values) { ct.ThrowIfCancellationRequested(); await CutImageAsync(first, second, ct).ConfigureAwait(false); } }
            catch { foreach (var (first, second) in made.Values) { TryDelete(first.File); TryDelete(second.File); } throw; }
        foreach (var (page, halves) in made.OrderByDescending(m => m.Key)) Project.Split(page, halves.First, halves.Second);
        Forget();
        return true;
    }, ct);

    /// <summary>The two halves of each one are a page again, as it was.</summary>
    /// <param name="pages">Either of them, or both.</param>
    public Task MendAsync(IReadOnlyCollection<int> pages, CancellationToken ct) => OneAtATime(async () =>
    {
        if (!pages.All(Project.CanMend)) throw new ArgumentException("las dos mitades tienen que estar sueltas");
        var firsts = pages.Select(p => Project.Pages[p].Half.Second ? p - 1 : p).ToHashSet();
        if (Project.IsPdf) await RenewPdfAsync(p => firsts.Contains(p) ? new[] { Project.Pages[p].Half.Whole } : firsts.Contains(p - 1) ? Array.Empty<OcrProjectPage>() : new[] { Project.Unjoined(p) }, ct).ConfigureAwait(false);
        foreach (var first in firsts.OrderDescending())
        {
            if (!Project.IsPdf) { TryDelete(Project.Pages[first].File); TryDelete(Project.Pages[first + 1].File); }
            Project.Mend(first);
        }
        Forget();
        return true;
    }, ct);

    OcrProjectPage Half(int page, double at, int? upright, bool second)
    {
        var whole = Project.Pages[page];
        var turns = upright ?? AsWritten(page).Turns;
        var own = whole.Own.Over(new());
        (own.Angle, own.Crop) = (null, null);
        return new OcrProjectPage
        {
            File = whole.File, Index = Project.IsPdf ? -1 : 0, Own = own, FoundTurns = turns,
            Half = new(whole, Math.Clamp(at, 0.05, 0.95), turns, second),
        };
    }

    async Task CutImageAsync(OcrProjectPage first, OcrProjectPage second, CancellationToken ct)
    {
        var whole = first.Half.Whole;
        using var source = await _engine.OpenAsync(whole.File, ct).ConfigureAwait(false);
        using var picture = await source.DrawAsync(0, 0, ct).ConfigureAwait(false);
        var all = picture.Turned(0, int.MaxValue);
        foreach (var half in new[] { first, second })
        {
            var piece = PageSplit.Piece(all, PageHalf.BoxOf(half.Half.At, half.Half.Turns, half.Half.Second));
            var jpeg = _engine.Jpeg.EncodeJpeg(piece.Rgb, piece.Width, piece.Height, false, 95);
            var file = WorkFile.NewPath(".jpg");
            half.File = file; // before it is there, so that it goes if it is left half written
            await File.WriteAllBytesAsync(file, PageSplit.WithDpi(jpeg, picture.Dpi > 0 ? picture.Dpi : 1), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Makes the working copy again from the original.</summary>
    /// <param name="now">What there will be in the place of each page there is.</param>
    async Task RenewPdfAsync(Func<int, OcrProjectPage[]> now, CancellationToken ct)
    {
        var pages = Enumerable.Range(0, Project.Pages.Count).SelectMany(now).ToList();
        var cut = pages.Any(p => p.Half != null);
        var file = cut ? WorkFile.NewPath(".pdf") : Project.File;
        IPageSource source;
        try
        {
            if (cut)
            {
                using (var opened = new Opened(Project.File, PdfDocumentOpenMode.Modify))
                {
                    // From the last one: the places before it are still those of the original
                    for (int i = pages.Count - 1, original = opened.Document.PageCount - 1; i >= 0; i--)
                    {
                        if (pages[i].Half is not { Second: var second } half) { original--; continue; }
                        if (second) continue;
                        ct.ThrowIfCancellationRequested();
                        var whole = opened.Document.Pages[original].MediaBox;
                        half.WholeInches = pages[i + 1].Half.WholeInches = Math.Max(whole.Width, whole.Height) / 72;
                        PageSplit.Split(opened.Document, original--, half.At, half.Turns);
                    }
                    PdfPages.DropOddInfoEntries(opened.Document);
                    opened.Document.Save(file);
                }
                using var made = new Opened(file, PdfDocumentOpenMode.Import);
                for (var i = 0; i < pages.Count; i++)
                {
                    if (pages[i].Half == null || pages[i].Index >= 0) continue;
                    pages[i].WhyNotLayers = ScannedPdf.WhyNotAScan(made.Document.Pages[i]);
                    if (pages[i].WhyNotLayers != null) pages[i].VisibleLetters = ScannedPdf.VisibleLetters(made.Document.Pages[i]);
                }
            }
            ct.ThrowIfCancellationRequested();
            source = await _engine.OpenAsync(file, ct).ConfigureAwait(false);
        }
        catch { if (cut) TryDelete(file); throw; }
        for (var i = 0; i < pages.Count; i++) (pages[i].File, pages[i].Index) = (file, i);
        var old = Project.Working;
        _pdf.Dispose();
        (_pdf, Project.Working) = (source, file);
        if (old != Project.File) TryDelete(old);
        TellHowTheyAreDrawn();
    }

    /// <summary>A source just opened does not know which pages the system draws badly.</summary>
    void TellHowTheyAreDrawn()
    {
        if (_pdf == null) return;
        for (var i = 0; i < Project.Pages.Count; i++) if (Project.Unjoined(i) is { Reading.Redrawn: true, Half: null } page) _pdf.DrawOtherwise(page.Index);
    }

    /// <summary>The files made to have the halves.</summary>
    void DeleteHalves()
    {
        if (Project.IsPdf) { if (Project.Working != Project.File) TryDelete(Project.Working); return; }
        foreach (var page in Project.Pages.Concat(Project.Pages.SelectMany(p => p.Joined?.Parts ?? Array.Empty<OcrProjectPage>()))) if (page.Half != null && page.Joined == null) TryDelete(page.File);
    }
}
