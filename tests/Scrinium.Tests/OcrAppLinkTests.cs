using Scrinium.Ocr;
using Xunit;

public sealed class OcrAppLinkTests : IDisposable
{
    static readonly string[] Images = { ".png", ".jpg" };
    readonly string _folder = Directory.CreateTempSubdirectory("scrinium-ocrapp-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    string New(string name)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "x");
        return path;
    }

    bool Accepts(params string[] paths) => OcrAppLink.Accepts(paths, Images);

    [Fact]
    public void TheNameComesFromTheFileOfTheApplication() => Assert.Matches("^[A-Za-z0-9]+$", OcrAppLink.Name);

    [Fact]
    public void OneDocumentOrSeveralImages()
    {
        string pdf = New("a.PDF"), other = New("b.pdf"), one = New("1.jpg"), two = New("2.PNG"), archive = New("c.cbz"), text = New("d.txt");
        Assert.True(Accepts(pdf));
        Assert.True(Accepts(one));
        Assert.True(Accepts(one, two));
        Assert.True(Accepts(archive));
        Assert.False(Accepts());
        Assert.False(Accepts(text));
        Assert.False(Accepts(pdf, other));
        Assert.False(Accepts(pdf, one));
        Assert.False(Accepts(archive, one));
        Assert.False(Accepts(Path.Combine(_folder, "no existe.pdf")));
    }

    [Fact]
    public void AFolderOnlyWithImagesInside()
    {
        New("notas/a.txt");
        New("libro/1.jpg");
        Assert.True(Accepts(Path.Combine(_folder, "libro")));
        Assert.False(Accepts(Path.Combine(_folder, "notas")));
        Assert.False(Accepts(Path.Combine(_folder, "libro"), Path.Combine(_folder, "notas")));
    }
}
