using Scrinium.Search;
using Xunit;

public sealed class WorkFileTests : IDisposable
{
    readonly string _inbox = Directory.CreateTempSubdirectory("scrinium-work-").FullName;

    public void Dispose() => Directory.Delete(_inbox, true);

    [Fact]
    public void TheWorkFolderIsReachedWithoutLinks()
    {
        for (var folder = Path.GetDirectoryName(WorkFile.NewPath(".pdf")); folder != null; folder = Path.GetDirectoryName(folder))
            Assert.Null(new DirectoryInfo(folder).LinkTarget);
    }

    [Fact]
    public void ALinkInTheMiddleOfAFolderIsFollowed()
    {
        if (OperatingSystem.IsWindows()) return; // a link needs privileges there
        var inbox = WorkFile.WithoutLinks(_inbox);
        Directory.CreateDirectory(Path.Combine(inbox, "real", "dentro"));
        Directory.CreateSymbolicLink(Path.Combine(inbox, "enlace"), Path.Combine(inbox, "real"));
        Assert.Equal(Path.Combine(inbox, "real", "dentro"), WorkFile.WithoutLinks(Path.Combine(inbox, "enlace", "dentro")));
    }

    [Fact]
    public void TheWorkIsDoneElsewhereAndOnlyTheResultGoesToItsPlace()
    {
        var target = Path.Combine(_inbox, "Revista - OCR.pdf");
        var work = WorkFile.NewPath(".pdf");
        File.WriteAllText(work, "nuevo");
        Assert.Empty(Directory.GetFileSystemEntries(_inbox));
        File.WriteAllText(target, "viejo");
        WorkFile.Publish(work, target);
        Assert.Equal("nuevo", File.ReadAllText(target));
        Assert.False(File.Exists(work));
        Assert.Equal(new[] { target }, Directory.GetFileSystemEntries(_inbox));
    }
}
