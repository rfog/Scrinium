using Scrinium.Core;
using Xunit;

public sealed class DocumentStoresTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-docs-" + Guid.NewGuid().ToString("N"));
    readonly string _inbox;
    readonly string _nube;
    readonly Dictionary<string, string> _roots;

    public DocumentStoresTests()
    {
        _inbox = Directory.CreateDirectory(Path.Combine(_dir, "Inbox")).FullName;
        _nube = Directory.CreateDirectory(Path.Combine(_dir, "nube")).FullName;
        _roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Nube"] = _nube };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    DocRelationStore Relations(string sharedFolder = null) =>
        new DocRelationStore(() => _inbox, () => sharedFolder, () => _roots, Path.Combine(_dir, "data"));

    ReadingPositionStore Positions(string sharedFolder = null) =>
        new ReadingPositionStore(() => _inbox, () => sharedFolder, Path.Combine(_dir, "data"));

    string Touch(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "x");
        return path;
    }

    // ---- relations ----

    [Fact]
    public void KeysAreTheSameOnEveryComputer()
    {
        var relations = Relations();
        Assert.Equal("{Inbox}/libro.pdf", relations.KeyOf(Path.Combine(_inbox, "libro.pdf")));
        Assert.Equal("{Nube}/Docs/a.md", relations.KeyOf(Path.Combine(_nube, "Docs", "a.md")));
        Assert.Equal(Path.Combine(_nube, "Docs", "a.md"), relations.PathOf("{Nube}/Docs/a.md"));
        Assert.Equal(Path.Combine(_inbox, "libro.pdf"), relations.PathOf("{Inbox}/libro.pdf"));
        Assert.Null(relations.PathOf("{Otra}/x")); // an alias this computer lacks
        Assert.Null(relations.PathOf("{Inbox}/../fuera.txt")); // never outside the Inbox
    }

    [Fact]
    public void ALinkRecordsWhereADocumentCameFrom()
    {
        var relations = Relations();
        var original = Touch(_inbox, "informe.pdf");
        var summary = Touch(_inbox, "informe - resumen.md");

        relations.Add(summary, original, "resumen");

        Assert.Equal(new[] { (original, "resumen") }, relations.OriginsOf(summary).Select(o => (o.Path!, o.Kind)));
        Assert.Equal(new[] { (summary, "resumen") }, relations.DerivativesOf(original).Select(d => (d.Path, d.Kind)));
    }

    [Fact]
    public void MakingItAgainReplacesTheLinkInsteadOfStackingIt()
    {
        var relations = Relations();
        var original = Touch(_inbox, "a.pdf");
        var copy = Touch(_inbox, "a - ocr.pdf");
        relations.Add(copy, original, "ocr");
        relations.Add(copy, original, "ocr");
        Assert.Single(relations.DerivativesOf(original));
    }

    [Fact]
    public void TheTableFollowsAMoveAndALinkKeepsWorking()
    {
        var relations = Relations();
        var original = Touch(_inbox, "a.pdf");
        var summary = Touch(_inbox, "a - resumen.md");
        relations.Add(summary, original, "resumen");
        var id = relations.IdsFor(new[] { summary })[summary];

        var moved = Path.Combine(_nube, "Docs", "a - resumen.md");
        Directory.CreateDirectory(Path.GetDirectoryName(moved));
        File.Move(summary, moved);
        relations.Moved(new[] { (summary, moved) });

        Assert.Equal(moved, relations.PathOfId(id)); // the same UUID, the new place
        Assert.Equal(new[] { moved }, relations.DerivativesOf(original).Select(d => d.Path));
    }

    [Fact]
    public void ADeletedDocumentLosesItsIdAndItsDerivedLinks()
    {
        var relations = Relations();
        var original = Touch(_inbox, "a.pdf");
        var summary = Touch(_inbox, "a - resumen.md");
        relations.Add(summary, original, "resumen");
        var id = relations.IdsFor(new[] { summary })[summary];

        File.Delete(summary);
        relations.Moved(new[] { (summary, summary) });

        Assert.Null(relations.PathOfId(id));
        Assert.Empty(relations.DerivativesOf(original));
    }

    [Fact]
    public void TheFileLivesInTheSharedFolderWhenThereIsOne()
    {
        var shared = Path.Combine(_dir, "shared");
        var relations = Relations(shared);
        relations.Add(Touch(_inbox, "b.md"), Touch(_inbox, "b.pdf"), "resumen");
        Assert.True(File.Exists(Path.Combine(shared, DocRelationStore.SharedFileName)));
        Assert.False(File.Exists(Path.Combine(_dir, "data", "relations.json")));
    }

    [Fact]
    public void CleanOrphansCountsBeforeApplying()
    {
        var relations = Relations();
        var original = Touch(_inbox, "keep.pdf");
        var gone = Touch(_inbox, "gone.md");
        relations.Add(gone, original, "resumen");
        File.Delete(gone);

        var counted = relations.CleanOrphans(apply: false);
        Assert.True(counted.Links >= 1);
        Assert.True(counted.Ids >= 1);
        relations.CleanOrphans(apply: true);
        Assert.Equal((0, 0), relations.CleanOrphans(apply: false));
    }

    // ---- reading positions ----

    [Fact]
    public void ThePageIsRememberedOnlyInsideTheInboxAndPageOneForgetsIt()
    {
        var positions = Positions();
        var pdf = Touch(_inbox, "libro.pdf");
        var outside = Touch(_nube, "otro.pdf");

        positions.Remember(pdf, 12, 80);
        positions.Remember(outside, 5, 10);
        Assert.Equal(12, positions.PageFor(pdf));
        Assert.Equal(0, positions.PageFor(outside));

        positions.Remember(pdf, 1, 80);
        Assert.Equal(0, positions.PageFor(pdf));
    }

    [Fact]
    public void AMarkdownNoteRemembersABlockAndHowFarIntoIt()
    {
        var positions = Positions();
        var note = Touch(_inbox, "nota.md");
        positions.RememberSpot(note, 4, 20, 0.5);
        Assert.Equal((4, 0.5), positions.SpotFor(note));
        positions.RememberSpot(note, 0, 20, 0);
        Assert.Equal((0, 0.0), positions.SpotFor(note));
    }

    [Fact]
    public void OnlyTheHundredMostRecentPositionsAreKept()
    {
        var positions = Positions();
        for (var i = 0; i < ReadingPositionStore.MaxEntries + 5; i++) positions.Remember(Touch(_inbox, $"p{i:D3}.pdf"), 3, 10);
        var kept = Enumerable.Range(0, ReadingPositionStore.MaxEntries + 5).Count(i => positions.PageFor(Path.Combine(_inbox, $"p{i:D3}.pdf")) > 0);
        Assert.Equal(ReadingPositionStore.MaxEntries, kept);
    }

    [Fact]
    public void APositionFollowsTheFileWhenItIsRenamedInsideTheInbox()
    {
        var positions = Positions();
        var pdf = Touch(_inbox, "viejo.pdf");
        positions.Remember(pdf, 7, 30);
        var renamed = Path.Combine(_inbox, "nuevo.pdf");
        File.Move(pdf, renamed);
        positions.Moved(new[] { (pdf, renamed) });
        Assert.Equal(7, positions.PageFor(renamed));
        Assert.Equal(0, positions.PageFor(pdf));
    }

    // ---- links ----

    [Fact]
    public void DocLinksRoundTrip()
    {
        var id = Guid.NewGuid().ToString("D");
        var url = DocLinks.Compose(id, 12);
        Assert.Equal("scrinium://doc/" + id + "#page=12", url);
        Assert.True(DocLinks.TryParse(url, out var parsed, out var page));
        Assert.Equal(id, parsed);
        Assert.Equal(12, page);
        Assert.Equal("scrinium://doc/" + id, DocLinks.Compose(id, 1));
    }

    [Theory]
    [InlineData("anaquel://doc/00000000-0000-0000-0000-000000000000")]
    [InlineData("scrinium://doc/no-es-un-uuid")]
    [InlineData("https://example.com")]
    [InlineData("")]
    public void ForeignOrBrokenLinksAreRefused(string url) => Assert.False(DocLinks.TryParse(url, out _, out _));

    [Fact]
    public void NotesKeepLinksToDocuments()
    {
        var link = DocLinks.Compose(Guid.NewGuid().ToString("D"), 1);
        Assert.Contains("href=\"" + link + "\"", Scrinium.Feeds.MarkdownView.ToPage("[nota](" + link + ")", "prueba"));
    }
}
