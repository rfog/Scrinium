using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>
/// What was done with a document, to go on another day: what was read, turns, types, settings, cuts, joins and index. Not the pages themselves: it only is of use with the same
/// files, which are known by what they have inside, so that they can be moved or given another name.
/// </summary>
internal sealed class SavedWork
{
    const int Current = 1;

    /// <summary>What is known of a page.</summary>
    internal sealed class PageState
    {
        public OcrPageSettings Own { get; set; }
        public PageReading Reading { get; set; }
        public PageType? FoundType { get; set; }
        public PageType? ChosenType { get; set; }
        public int? FoundTurns { get; set; }
        public double[] PaperColour { get; set; }
        public PageShape Shape { get; set; }
        public int ShapeTurns { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        public static PageState Of(OcrProjectPage page) => new()
        {
            Own = page.Own, Reading = page.Reading, FoundType = page.FoundType, ChosenType = page.ChosenType, FoundTurns = page.FoundTurns, PaperColour = page.PaperColour,
            Shape = page.Shape, ShapeTurns = page.ShapeTurns, Width = page.Width, Height = page.Height,
        };

        public void PutIn(OcrProjectPage page)
        {
            page.Own = Own ?? new();
            (page.Reading, page.FoundType, page.ChosenType, page.FoundTurns) = (Reading, FoundType, ChosenType, FoundTurns);
            (page.PaperColour, page.Shape, page.ShapeTurns, page.Width, page.Height) = (PaperColour, Shape, ShapeTurns, Width, Height);
        }
    }

    /// <param name="Page">Its place in the source, from 0.</param>
    internal sealed record CutPage(int Page, double At, int Turns, PageState First, PageState Second);

    /// <param name="First">The place of the first one once the cuts are made.</param>
    internal sealed record JoinedPlaces(int First, List<int> Turns, bool Stacked, bool Reversed, PageState State);

    /// <param name="Page">Its place in the source, from 0.</param>
    /// <param name="Half">0 the whole page, 1 or 2 one of its halves.</param>
    internal sealed record ChapterPlace(int Page, int Half, string Title, int Level);

    public int Version { get; set; } = Current;
    public DateTime Saved { get; set; }
    public List<string> Languages { get; set; }

    /// <summary>The one that was being looked at.</summary>
    public int Page { get; set; }
    public string Title { get; set; }
    public string Author { get; set; }
    public OcrPageSettings Document { get; set; }
    public Dictionary<PageType, OcrPageSettings> Types { get; set; }

    /// <summary>Those of the source, in its order.</summary>
    public List<PageState> Pages { get; set; }
    public List<CutPage> Cuts { get; set; }
    public List<JoinedPlaces> Joins { get; set; }
    public List<ChapterPlace> Chapters { get; set; }
    public List<string> Accepted { get; set; }

    static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    public static SavedWork Of(OcrProject project, IReadOnlyList<string> languages, int page = 0)
    {
        // The place each page has in the source: the two halves of one are there only once
        var now = Enumerable.Range(0, project.Pages.Count).Select(project.Unjoined).ToList();
        var sources = now.Where(p => p.Half is not { Second: true }).Select(p => p.Half?.Whole ?? p).ToList();
        var places = sources.Select((p, i) => (p, i)).ToDictionary(p => p.p, p => p.i);
        return new SavedWork
        {
            Saved = DateTime.UtcNow, Page = page, Accepted = project.Accepted.ToList(), Languages = languages.ToList(), Title = project.Title, Author = project.Author, Document = project.Document,
            Types = Enum.GetValues<PageType>().ToDictionary(t => t, project.OfType),
            Pages = sources.ConvertAll(PageState.Of),
            Cuts = Enumerable.Range(0, now.Count).Where(i => now[i].Half is { Second: false }).Select(i => new CutPage(places[now[i].Half.Whole], now[i].Half.At, now[i].Half.Turns, PageState.Of(now[i]), PageState.Of(now[i + 1]))).ToList(),
            Joins = Enumerable.Range(0, now.Count).Where(i => project.Pages[i].Joined != null)
                .Select(i => new JoinedPlaces(i, project.Pages[i].Joined.Turns.ToList(), project.Pages[i].Joined.Layout.Stacked, project.Pages[i].Joined.Layout.Reversed, PageState.Of(project.Pages[i]))).ToList(),
            Chapters = project.Chapters?.Where(c => places.ContainsKey(c.Page.Half?.Whole ?? c.Page))
                .Select(c => new ChapterPlace(places[c.Page.Half?.Whole ?? c.Page], c.Page.Half == null ? 0 : c.Page.Half.Second ? 2 : 1, c.Title, c.Level)).ToList(),
        };
    }

    /// <summary>It appears whole, or the one there was stays.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var work = path + ".tmp";
        using (var file = File.Create(work))
        using (var packed = new GZipStream(file, CompressionLevel.Fastest))
            JsonSerializer.Serialize(packed, this, Options);
        File.Move(work, path, overwrite: true);
    }

    /// <summary>Null when there is none, or it is of a later version of the program.</summary>
    /// <exception cref="InvalidDataException">It is damaged.</exception>
    public static SavedWork Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var file = File.OpenRead(path);
            using var packed = new GZipStream(file, CompressionMode.Decompress);
            var work = JsonSerializer.Deserialize<SavedWork>(packed, Options);
            return work is { Version: <= Current, Pages: not null, Document: not null } ? work : null;
        }
        catch (JsonException ex) { throw new InvalidDataException("está dañado", ex); }
    }

    /// <summary>The name of the document by what it has inside. Of a file, its size and both ends; of several images, their names and sizes, and the first one.</summary>
    public static string KeyOf(IReadOnlyList<string> files)
    {
        const int End = 1 << 16;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in files)
            hash.AppendData(Encoding.UTF8.GetBytes((files.Count > 1 ? Path.GetFileName(path) : "") + "|" + new FileInfo(path).Length + "\n"));
        using var first = File.OpenRead(files[0]);
        var bytes = new byte[End];
        hash.AppendData(bytes, 0, first.ReadAtLeast(bytes, End, throwOnEndOfStream: false));
        first.Position = Math.Max(0, first.Length - End);
        hash.AppendData(bytes, 0, first.ReadAtLeast(bytes, End, throwOnEndOfStream: false));
        return Convert.ToHexString(hash.GetHashAndReset())[..32].ToLowerInvariant();
    }
}

internal sealed partial class OcrProcess
{
    /// <summary>Keeps what was done, between one step and the next.</summary>
    /// <param name="page">The one being looked at.</param>
    public Task SaveWorkAsync(string path, int page, CancellationToken ct) => OneAtATime(() => { SavedWork.Of(Project, _languages, page).Save(path); return Task.FromResult(true); }, ct);

    /// <summary>Puts back what was done with this document. Only for one that has just been opened.</summary>
    /// <returns>False = it is not of this document, and nothing was changed.</returns>
    public async Task<bool> RestoreAsync(SavedWork work, CancellationToken ct)
    {
        if (work.Pages.Count != Project.Pages.Count) return false;
        for (var i = 0; i < work.Pages.Count; i++) work.Pages[i].PutIn(Project.Pages[i]);
        Project.Document = work.Document;
        foreach (var (type, settings) in work.Types ?? new()) Project.SetType(type, settings);
        (Project.Title, Project.Author) = (work.Title, work.Author);
        Project.Accepted.UnionWith(work.Accepted ?? new());
        var installed = (work.Languages ?? new()).Intersect(_engine.Installed()).ToList();
        if (installed.Count > 0) _languages = installed; // not through the property, that forgets what was read in others

        TellHowTheyAreDrawn();
        var sources = Project.Pages.ToList();
        var halves = new Dictionary<(int, int), OcrProjectPage>();
        if (work.Cuts is { Count: > 0 } cuts)
        {
            await SplitAsync(cuts.ToDictionary(c => c.Page, c => c.At), ct, cuts.ToDictionary(c => c.Page, c => c.Turns)).ConfigureAwait(false);
            foreach (var page in Project.Pages.Where(p => p.Half != null))
            {
                var at = sources.IndexOf(page.Half.Whole);
                var cut = cuts.First(c => c.Page == at);
                (page.Half.Second ? cut.Second : cut.First).PutIn(page);
                halves[(at, page.Half.Second ? 2 : 1)] = page;
            }
        }
        Project.Chapters = work.Chapters?.ConvertAll(c => new Chapter(halves.GetValueOrDefault((c.Page, c.Half)) ?? sources[c.Page], c.Title, c.Level));
        foreach (var join in work.Joins ?? new())
        {
            await JoinAsync(Enumerable.Range(join.First, join.Turns.Count).ToList(), new JoinLayout(join.Stacked, join.Reversed), ct, join.Turns).ConfigureAwait(false);
            var page = Project.Pages[join.First];
            join.State.PutIn(page);
            if (page.Reading?.Redrawn == true) page.Joined.Source?.DrawOtherwise(page.Index);
        }
        return true;
    }
}
