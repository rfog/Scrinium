using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Scrinium.Search;
using Scrinium.Search.Scan;
using PdfPages = Scrinium.Search.PdfPages;

namespace Scrinium.Ocr;

internal sealed partial class OcrProcess
{
    /// <summary>Longest side of several pages joined, that have to keep the detail of each one. The helper of the Mac draws no more.</summary>
    const int MaxJoinedSide = 8000;

    /// <summary>
    /// Makes one page of several that follow each other, in the place of the first one; the others are no longer in the document. It has to be read again.
    /// Pages already joined can be among them: all are joined anew.
    /// </summary>
    /// <param name="layout">Null = side by side as they are read.</param>
    /// <param name="turned">How each one is turned before; null = as is usual.</param>
    /// <returns>The page they are now.</returns>
    public Task<int> JoinAsync(IReadOnlyCollection<int> pages, JoinLayout? layout, CancellationToken ct, List<int> turned = null) => OneAtATime(async () =>
    {
        var places = Project.PlacesToJoin(pages) ?? throw new ArgumentException("solo se unen páginas seguidas");
        var (turns, usual) = Project.HowToJoin(places);
        turns = turned ?? turns;
        var parts = places.ConvertAll(Project.Unjoined);
        var made = layout ?? usual;
        var joined = Project.IsPdf ? await JoinPdfAsync(parts, turns, made, ct).ConfigureAwait(false) : await JoinImagesAsync(parts, turns, made, ct).ConfigureAwait(false);
        var old = Project.Join(places[0], joined);
        foreach (var page in old) page.Dispose();
        Forget();
        return places[0];
    }, ct);

    /// <summary>The pages it was made of are back as they were.</summary>
    public Task SeparateAsync(int page, CancellationToken ct) => OneAtATime(() =>
    {
        Project.Separate(page)?.Dispose();
        Forget();
        return Task.FromResult(true);
    }, ct);

    void Forget() { _kept?.Dispose(); (_kept, _keptPage) = (null, -1); }

    async Task<JoinedPages> JoinPdfAsync(List<OcrProjectPage> parts, List<int> turns, JoinLayout layout, CancellationToken ct)
    {
        var file = WorkFile.NewPath(".pdf");
        try
        {
            double dpi = 0, paper = 1, longest;
            using (var opened = new Opened(Project.Working, PdfDocumentOpenMode.Import))
            using (var alone = new PdfDocument())
            {
                var pages = parts.ConvertAll(p => opened.Document.Pages[p.Index]);
                var sizes = pages.Select((p, i) => PageJoin.SizeOf(p, turns[i])).ToList();
                for (var i = 0; i < pages.Count; i++)
                {
                    var inches = sizes[i].Width / 72;
                    var (width, known) = ScanResolution(pages[i], inches, parts[i].Half);
                    double own = width / inches, scale = PageJoin.ScaleOf(sizes[0], sizes[i], layout);
                    dpi = Math.Max(dpi, own / scale);
                    if (i == 0) paper = (known > 0 ? known : OnA4(width, sizes[i].Height / 72 * own)) / own;
                }
                foreach (var page in pages) alone.AddPage(page);
                PageJoin.Join(alone, alone.Pages.Cast<PdfPage>().ToList(), turns, layout);
                while (alone.PageCount > 1) alone.Pages.RemoveAt(1);
                longest = Math.Max(alone.Pages[0].MediaBox.Width, alone.Pages[0].MediaBox.Height) / 72;
                alone.Save(file);
            }
            dpi = Math.Min(dpi, MaxJoinedSide / longest);
            ct.ThrowIfCancellationRequested();
            var source = await _engine.OpenAsync(file, ct).ConfigureAwait(false);
            return new JoinedPages { Parts = parts, Turns = turns, Layout = layout, File = file, Source = source, DrawDpi = dpi, Dpi = dpi * paper };
        }
        catch { TryDelete(file); throw; }
    }

    async Task<JoinedPages> JoinImagesAsync(List<OcrProjectPage> parts, List<int> turns, JoinLayout layout, CancellationToken ct)
    {
        var pictures = new List<PagePicture>();
        var file = WorkFile.NewPath(".jpg");
        try
        {
            foreach (var part in parts)
            {
                using var source = await _engine.OpenAsync(part.File, ct).ConfigureAwait(false);
                pictures.Add(await source.DrawAsync(0, 0, ct).ConfigureAwait(false));
            }
            var sizes = pictures.Select((p, i) => turns[i] % 2 != 0 ? (Width: (double)p.Height, Height: (double)p.Width) : (p.Width, p.Height)).ToList();
            // Those with more dots are reduced to the one with fewer, and all of them when together they are too many
            var across = sizes.Min(s => layout.Stacked ? s.Width : s.Height);
            var along = sizes.Sum(s => layout.Stacked ? s.Height * across / s.Width : s.Width * across / s.Height);
            across *= Math.Min(1, MaxJoinedSide / along);
            var scales = sizes.ConvertAll(s => across / (layout.Stacked ? s.Width : s.Height));
            var drawn = pictures.Select((p, i) => p.Turned(turns[i], Math.Max(1, (int)Math.Round(Math.Max(p.Width, p.Height) * scales[i])))).ToList();
            double own = pictures[0].Dpi, first = scales[0];
            if (layout.Reversed) drawn.Reverse();
            var all = PageJoin.Compose(drawn, layout.Stacked);
            ct.ThrowIfCancellationRequested();
            await File.WriteAllBytesAsync(file, _engine.Jpeg.EncodeJpeg(all.Rgb, all.Width, all.Height, false, 95), ct).ConfigureAwait(false);
            return new JoinedPages
            {
                Parts = parts, Turns = turns, Layout = layout, File = file, PixelWidth = all.Width,
                Dpi = (own is >= 100 and <= 1200 ? own : OnA4(sizes[0].Width, sizes[0].Height)) * first, OwnDpi = (own is >= 36 and <= 1200 ? own : 150) * first,
            };
        }
        catch { TryDelete(file); throw; }
        finally { foreach (var picture in pictures) picture.Dispose(); }
    }

    /// <summary>The resolution <see cref="MrcBuilder"/> gives a page of an unknown one.</summary>
    static double OnA4(double width, double height) => width <= height ? Math.Max(width / 8.27, height / 11.69) : Math.Max(width / 11.69, height / 8.27);

    /// <summary>The PDF with its joined pages, those that are now in another one still in their places; the same file when none is joined.</summary>
    string WithJoined(string path, CancellationToken ct)
    {
        if (Project.Pages.All(p => p.Joined == null)) return path;
        var target = WorkFile.NewPath(".pdf");
        try
        {
            using var opened = new Opened(path, PdfDocumentOpenMode.Modify);
            foreach (var joined in Project.Pages.Select(p => p.Joined).Where(j => j != null))
            {
                ct.ThrowIfCancellationRequested();
                PageJoin.Join(opened.Document, joined.Parts.Select(p => opened.Document.Pages[p.Index]).ToList(), joined.Turns, joined.Layout);
            }
            PdfPages.DropOddInfoEntries(opened.Document);
            opened.Document.Save(target);
            return target;
        }
        catch { TryDelete(target); throw; }
    }
}
