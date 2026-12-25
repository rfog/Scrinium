using Scrinium.Search;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Scrinium.Tests;

/// <summary>«Organizar páginas» with pages of other PDFs.</summary>
public sealed class PdfAssembleTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("scrinium-assemble-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    string At(string name) => Path.Combine(_folder, name);

    string Make(string name, int pages, string password = null)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 1; i <= pages; i++) builder.AddPage(300, 400).AddText(name + i, 12, new PdfPoint(40, 300), font);
        builder.DocumentInformation.Title = "Title " + name;
        File.WriteAllBytes(At(name + ".pdf"), builder.Build());
        if (password == null) return At(name + ".pdf");
        PdfPages.Extract(At(name + ".pdf"), Enumerable.Range(1, pages), At(name + "-locked.pdf"));
        using var document = PdfSharp.Pdf.IO.PdfReader.Open(At(name + "-locked.pdf"), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify);
        document.SecuritySettings.UserPassword = document.SecuritySettings.OwnerPassword = password;
        document.Save(At(name + "-locked.pdf"));
        return At(name + "-locked.pdf");
    }

    static string[] Words(string path, string password = null)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(path, new UglyToad.PdfPig.ParsingOptions { Password = password });
        return document.GetPages().Select(p => p.Text.Trim()).ToArray();
    }

    [Fact]
    public void APageIsReplacedByThatOfAnotherPdf()
    {
        var magazine = Make("m", 4);
        var page = Make("x", 1);
        var before = File.ReadAllBytes(magazine);
        var table = new PdfPageTable(magazine, 4);
        var added = table.Add(page, 1);
        Assert.Equal(new[] { 5 }, added);
        Assert.True(table.IsAdded(5));
        Assert.False(table.IsAdded(4));

        var count = PdfPages.Assemble(table.Picks(new[] { 1, 2, 5, 4 }, null), At("out.pdf"), null, magazine);

        Assert.Equal(4, count);
        Assert.Equal(new[] { "m1", "m2", "x1", "m4" }, Words(At("out.pdf")));
        Assert.Equal(before, File.ReadAllBytes(magazine));
        using var result = PdfSharp.Pdf.IO.PdfReader.Open(At("out.pdf"), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Assert.Equal("Title m", result.Info.Title);
    }

    [Fact]
    public void PagesOfSeveralPdfsGoInWhereAsked()
    {
        var magazine = Make("m", 2);
        var table = new PdfPageTable(magazine, 2);
        table.Add(Make("x", 2), 2);
        table.Add(Make("y", 1), 1);
        table.Add(magazine, 2); // the document itself, again
        PdfPages.Assemble(table.Picks(new[] { 5, 1, 3, 4, 7, 2 }, null), At("out.pdf"), null, magazine);
        Assert.Equal(new[] { "y1", "m1", "x1", "x2", "m2", "m2" }, Words(At("out.pdf")));
    }

    [Fact]
    public void AProtectedDocumentStaysProtected()
    {
        var locked = Make("m", 2, "clave");
        var table = new PdfPageTable(locked, 2);
        table.Add(Make("x", 1), 1);
        PdfPages.Assemble(table.Picks(new[] { 1, 3 }, "clave"), At("out.pdf"), "clave", locked);
        Assert.True(PdfPages.Inspect(At("out.pdf")).NeedsPassword);
        Assert.Equal(new[] { "m1", "x1" }, Words(At("out.pdf"), "clave"));
    }

    [Fact]
    public void AProtectedOrMissingAddedPdfIsRefusedByNameAndLeavesNothing()
    {
        var magazine = Make("m", 2);
        var table = new PdfPageTable(magazine, 2);
        table.Add(Make("x", 1, "clave"), 1);
        var problem = Assert.Throws<PdfPagesException>(() => PdfPages.Assemble(table.Picks(new[] { 1, 3 }, null), At("out.pdf"), null, magazine));
        Assert.Contains("x-locked.pdf", problem.Message);
        Assert.NotEqual(PdfPagesProblem.PasswordRequired, problem.Problem); // the window would ask for the document's password again
        File.Delete(At("x-locked.pdf"));
        Assert.Equal(PdfPagesProblem.NotFound, Assert.Throws<PdfPagesException>(() => PdfPages.Assemble(table.Picks(new[] { 1, 3 }, null), At("out.pdf"), null, magazine)).Problem);
        Assert.False(File.Exists(At("out.pdf")));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }
}
