using Scrinium.Search;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <param name="Unreadable">Pages left out because of what is in <see cref="OcrProjectPage.Problem"/>.</param>
internal sealed record WrittenEpub(int Pages, int Chapters, int Pictures, int Unreadable);

internal sealed partial class OcrProcess
{
    /// <summary>What a picture is reduced to, in pixels of its longest side.</summary>
    const int EpubPictureSide = 1500;

    /// <summary>Writes the text as a book whose letters can be made larger, with the pictures in their place, reading what is left to read.</summary>
    /// <param name="target">It appears finished, or not at all.</param>
    /// <param name="title">For when the document has none of its own; the same with the author.</param>
    public Task<WrittenEpub> WriteEpubAsync(string target, string title, string author, IProgress<PageStep> progress, CancellationToken ct) => OneAtATime(async () =>
    {
        var pages = Enumerable.Range(0, Project.Pages.Count).Where(i => Project.SettingsOf(i).Skip != true).ToList();
        if (pages.Count == 0) throw new InvalidOperationException("no queda ninguna página");
        var staging = WorkFile.NewPath(".epub");
        var folder = Directory.CreateDirectory(WorkFile.NewPath(".pictures")).FullName;
        try
        {
            var sources = new EpubSource[pages.Count];
            var files = new Dictionary<(int Page, PageBox Box), (string File, int Width, int Height)>();
            (string, int, int)? cover = null;
            var done = 0;
            // What is learnt of a page is only of use for the next ones when it is read
            foreach (var some in pages.Select((page, at) => (page, at)).Chunk(AtOnce))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new PageStep(done, pages.Count, Project.Pages[some[0].page].File));
                await Task.WhenAll(some.Select(s => Task.Run(async () =>
                {
                    try
                    {
                        if (NeedsPreparing(s.page)) await TryReadAsync(s.page, ct, learn: false).ConfigureAwait(false);
                        var (source, pictures) = await SourceAsync(s.page, s.at == 0, folder, ct).ConfigureAwait(false);
                        sources[s.at] = source;
                        lock (files)
                            foreach (var (box, picture) in pictures)
                                if (box is { } place) files[(s.page, place)] = picture; else cover = picture;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && IsOfThePage(ex)) { Project.Pages[s.page].Problem = ex.Message; }
                }, ct))).ConfigureAwait(false);
                foreach (var (page, _) in some) if (Project.Pages[page].Problem == null) Learn(Project.Pages[page]);
                done += some.Length;
            }
            var good = sources.Where(s => s != null).ToList();
            if (good.Count == 0) throw new InvalidOperationException("ninguna de las páginas se pudo leer");

            var chapters = ChaptersForEpub();
            // The cover is seen as it is: its few words are not the beginning of the book
            var text = cover != null && good[0].Page == pages[0] && good[0].Type != PageType.Text ? good.Skip(1).ToList() : good;
            chapters.RemoveAll(c => text.All(s => s.Page != c.Page));
            var book = new EpubBook
            {
                Title = string.IsNullOrWhiteSpace(Project.Title) ? title : Project.Title, Author = string.IsNullOrWhiteSpace(Project.Author) ? author : Project.Author,
                Language = good.Where(s => s.Reading?.Confident == true).GroupBy(s => s.Reading.Language).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? _languages[0],
                Blocks = EpubText.Of(text, chapters, HasDictionary ? Check.IsWord : null), Cover = cover,
            };
            foreach (var block in book.Blocks)
                if (block.Kind == EpubPiece.Picture && files.TryGetValue((block.Page, block.Box), out var picture)) book.Pictures[block] = picture;
            ct.ThrowIfCancellationRequested();
            using (var stream = File.Create(staging)) EpubWriter.Write(stream, book);
            WorkFile.Publish(staging, target);
            return new WrittenEpub(good.Count, book.Blocks.Count(b => b.Kind == EpubPiece.Chapter), book.Pictures.Count, pages.Count - good.Count);
        }
        finally
        {
            TryDelete(staging);
            try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }, ct);

    /// <summary>Those of the index of the document, or the ones found in it, with the title as it is written in the page.</summary>
    List<EpubChapter> ChaptersForEpub()
    {
        var found = Project.FindChapters().Select(c => (Page: Project.WhereIs(c.Page), c.Title, c.Level)).Where(c => c.Page >= 0).ToList();
        if (Project.Chapters is not { Count: > 0 } chosen) return found.ConvertAll(c => new EpubChapter(c.Page, c.Title, c.Title, c.Level));
        return chosen.Where(c => !string.IsNullOrWhiteSpace(c.Title)).Select(c => (Chapter: c, Page: Project.WhereIs(c.Page))).Where(c => c.Page >= 0).OrderBy(c => c.Page).Select(c =>
        {
            var here = found.Where(f => f.Page == c.Page).ToList();
            return new EpubChapter(c.Page, here.Count == 1 ? here[0].Title : c.Chapter.Title, c.Chapter.Title.Trim(), c.Chapter.Level);
        }).ToList();
    }

    /// <summary>What there is in a page, with its pictures as files.</summary>
    /// <returns>The picture without a box is the cover.</returns>
    async Task<(EpubSource Source, List<(PageBox? Box, (string, int, int) Picture)> Pictures)> SourceAsync(int page, bool isCover, string folder, CancellationToken ct)
    {
        var about = Project.Pages[page];
        var settings = Project.SettingsOf(page);
        if (about.Problem != null && about.Reading == null) throw new InvalidOperationException(about.Problem);
        var (reading, turns) = AsWritten(page);
        // A page that is not to be read can only be seen
        var type = settings.Recognise == false && about.Type != PageType.Blank ? PageType.Picture : about.Type ?? PageType.Text;
        var pictures = new List<(PageBox?, (string, int, int))>();
        var boxes = new List<PageBox>();
        double across = turns % 2 == 0 ? about.Width : about.Height, down = turns % 2 == 0 ? about.Height : about.Width;
        var height = across > 0 ? down / across : 1.4;
        if (isCover || type is PageType.Picture or PageType.Mixed)
        {
            using var drawn = await DrawAsync(page, 0, ct).ConfigureAwait(false);
            var upright = Fit(drawn, turns, 0);
            height = (double)upright.Height / upright.Width;
            var frame = FrameOf(page, upright, turns, settings);
            var even = settings.Paper > 0 ? new ScanImage { Rgb = PaperLight.Apply(upright.Rgb, upright.Width, upright.Height, upright.Dpi, settings.Paper.Value, Project.PaperOf(page)), Width = upright.Width, Height = upright.Height } : upright;
            if (isCover) pictures.Add((null, Save(frame.Apply(even), "cover")));
            if (type == PageType.Picture)
            {
                var whole = frame.Apply(even);
                boxes.Add(PageBox.Whole);
                pictures.Add((PageBox.Whole, Save(Cut(whole, Drawn(whole)), $"p{page + 1:0000}")));
            }
            else if (type == PageType.Mixed)
            {
                // In the page as it is written: what is dark around the sheet would be one more picture, with the whole page in it
                ScanImage straight = PageCut.Apply(upright, frame.Angle, frame.Cut), straightEven = even == upright ? straight : PageCut.Apply(even, frame.Angle, frame.Cut);
                var words = reading?.PixelWidth > 0 ? PageCut.Words(reading.Words, (double)upright.Width / reading.PixelWidth, upright.Width, upright.Height, frame.Angle, frame.Cut) : null;
                using var small = new RgbPicture(straight);
                foreach (var found in PageClassifier.Pictures(small.Turned(0, PageClassifier.Side), words, straight.Width))
                {
                    var box = AsRead(found, frame, upright.Width, upright.Height);
                    boxes.Add(box);
                    pictures.Add((box, Save(Cut(straightEven, found), $"p{page + 1:0000}-{boxes.Count}")));
                }
            }
        }
        var kept = about.Shape != null && about.ShapeTurns == turns ? OcrProject.SheetOf(settings, about.Shape, turns) : PageBox.Whole;
        return (new EpubSource(page, reading?.Level(about.Shape?.Angle ?? 0), type, height, boxes, kept), pictures);

        (string, int, int) Save(ScanImage image, string name)
        {
            using var picture = new RgbPicture(image);
            var fitted = picture.Turned(0, EpubPictureSide);
            var grey = IsGrey(fitted.Rgb);
            var path = Path.Combine(folder, name + ".jpg");
            File.WriteAllBytes(path, _engine.Jpeg.EncodeJpeg(fitted.Rgb, fitted.Width, fitted.Height, grey, 78));
            return (path, fitted.Width, fitted.Height);
        }
    }

    /// <summary>Where something of the page as it is written is in the page that was read, which may lean and has its edges.</summary>
    internal static PageBox AsRead(PageBox box, PageFrame frame, int width, int height)
    {
        double turn = frame.Angle * Math.PI / 180, cx = width / 2.0, cy = height / 2.0;
        double dx = frame.Cut.Left + (box.Left + box.Right) / 2 * frame.Cut.Width - cx, dy = frame.Cut.Top + (box.Top + box.Bottom) / 2 * frame.Cut.Height - cy;
        double x = cx + dx * Math.Cos(turn) + dy * Math.Sin(turn), y = cy - dx * Math.Sin(turn) + dy * Math.Cos(turn), halfWide = box.Width * frame.Cut.Width / 2, halfTall = box.Height * frame.Cut.Height / 2;
        return new((x - halfWide) / width, (y - halfTall) / height, (x + halfWide) / width, (y + halfTall) / height);
    }

    /// <summary>A picture page without the empty paper around it; one that reaches the edges, whole.</summary>
    static PageBox Drawn(ScanImage page)
    {
        using var small = new RgbPicture(page);
        var groups = PageClassifier.Pictures(small.Turned(0, PageClassifier.Side), null, 0);
        if (groups.Count == 0) return PageBox.Whole;
        const double Edge = 0.06, Air = 0.02;
        double left = groups.Min(b => b.Left), top = groups.Min(b => b.Top), right = groups.Max(b => b.Right), bottom = groups.Max(b => b.Bottom);
        return new(left < Edge ? 0 : left - Air, top < Edge ? 0 : top - Air, right > 1 - Edge ? 1 : right + Air, bottom > 1 - Edge ? 1 : bottom + Air);
    }

    static ScanImage Cut(ScanImage image, PageBox box)
    {
        int x0 = Math.Clamp((int)(box.Left * image.Width), 0, image.Width - 1), y0 = Math.Clamp((int)(box.Top * image.Height), 0, image.Height - 1);
        int w = Math.Clamp((int)Math.Ceiling(box.Right * image.Width), x0 + 1, image.Width) - x0, h = Math.Clamp((int)Math.Ceiling(box.Bottom * image.Height), y0 + 1, image.Height) - y0;
        if (w == image.Width && h == image.Height) return image;
        var rgb = new byte[w * h * 3];
        for (var y = 0; y < h; y++) Buffer.BlockCopy(image.Rgb, ((y0 + y) * image.Width + x0) * 3, rgb, y * w * 3, w * 3);
        return new ScanImage { Rgb = rgb, Width = w, Height = h, Dpi = image.Dpi };
    }

    static bool IsGrey(byte[] rgb)
    {
        long far = 0, all = 0;
        for (var i = 0; i + 2 < rgb.Length; i += 3 * 7, all++) if (Math.Max(rgb[i], Math.Max(rgb[i + 1], rgb[i + 2])) - Math.Min(rgb[i], Math.Min(rgb[i + 1], rgb[i + 2])) > 12) far++;
        return far * 200 < all;
    }
}
