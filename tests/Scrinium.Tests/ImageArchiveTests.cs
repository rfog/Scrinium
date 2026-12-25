using Xunit;
using Scrinium.Ocr;
using System.Diagnostics;
using System.IO.Compression;

namespace Scrinium.Tests;

public sealed class ImageArchiveTests : IDisposable
{
    static readonly string[] Kinds = { ".jpg", ".png" };
    readonly string _folder = Directory.CreateTempSubdirectory("scrinium-comprimidos-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    static string[] Names(ImageArchive archive) => archive.Images.Select(Path.GetFileName).ToArray();

    [Fact]
    public async Task TheImagesOfAZipComeInOrderWithoutWhatMacAdds()
    {
        var path = Path.Combine(_folder, "Año 1 – señal.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var name in new[] { "libro/p10.jpg", "libro/p2.JPG", "libro/ñu.png", "__MACOSX/libro/._p2.JPG", "libro/._p10.jpg", "libro/notas.txt", "../fuera.jpg", "a/z.jpg" })
                using (var entry = zip.CreateEntry(name).Open()) entry.Write(new byte[] { 1, 2, 3 });
        string where;
        using (var archive = await ImageArchive.OpenAsync(path, Kinds, CancellationToken.None))
        {
            Assert.Equal(new[] { "z.jpg", "ñu.png", "p2.JPG", "p10.jpg" }.Order(), Names(archive).Order());
            Assert.True(Array.IndexOf(Names(archive), "p2.JPG") < Array.IndexOf(Names(archive), "p10.jpg"));
            Assert.Equal("z.jpg", Names(archive)[0]);
            where = archive.Images[0];

            ImageArchive.RemoveOld(); // of another window: this one is in use
            Assert.True(File.Exists(where));
        }
        Assert.False(File.Exists(where));
    }

    /// <summary>With the tar of the system, which also writes 7z.</summary>
    [Theory]
    [InlineData("Los ñandúes – Ω.7z")]
    [InlineData("libro.tar")]
    public async Task A7zIsReadToo(string name)
    {
        if (OperatingSystem.IsLinux()) return; // its tar is another
        var pages = Directory.CreateDirectory(Path.Combine(_folder, "libro")).FullName;
        foreach (var page in new[] { "p1.jpg", "p2.jpg", "p11.jpg", "p12 a.jpg", "._p1.jpg", "leeme.txt" }) File.WriteAllText(Path.Combine(pages, page), page);
        var path = Path.Combine(_folder, "x" + Path.GetExtension(name));
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") : "/usr/bin/tar") { WorkingDirectory = _folder, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-a", "-c", "-f", Path.GetFileName(path), "libro" }) start.ArgumentList.Add(argument);
        using (var made = Process.Start(start)) { await made.WaitForExitAsync(); Assert.Equal(0, made.ExitCode); }
        File.Move(path, path = Path.Combine(_folder, name));

        using var archive = await ImageArchive.OpenAsync(path, Kinds, CancellationToken.None);
        Assert.Equal(new[] { "p1.jpg", "p2.jpg", "p11.jpg", "p12 a.jpg" }, Names(archive));
        Assert.Equal("p11.jpg", File.ReadAllText(archive.Images[2]));
    }

    [Theory]
    [InlineData("roto.zip")]
    [InlineData("roto.7z")]
    public async Task ABrokenOneSaysSo(string name)
    {
        if (OperatingSystem.IsLinux()) return;
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "esto no es un fichero comprimido");
        await Assert.ThrowsAsync<InvalidDataException>(() => ImageArchive.OpenAsync(path, Kinds, CancellationToken.None));
    }
}
