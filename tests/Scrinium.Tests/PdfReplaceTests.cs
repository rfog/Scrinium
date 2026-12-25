using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Search.Extraction;
using Xunit;

/// <summary>Taking out the text nobody sees of a scanned page, and the folder with the originals.</summary>
public sealed class PdfReplaceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-replace-" + Guid.NewGuid().ToString("N"));
    public PdfReplaceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    // ---- The text layer ----

    const string Picture = "q 595 0 0 842 0 0 cm /Im1 Do Q ";
    static readonly string[] Image = { "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 3 >>\nstream\nFF>\nendstream" };

    (int Hidden, int Visible, bool Locked, string Left) Clean(string content, string resources = "/XObject << /Im1 6 0 R >>", params string[] more)
    {
        string source = Path.Combine(_dir, "a.pdf"), target = Path.Combine(_dir, "b.pdf");
        File.WriteAllBytes(source, LaminaTextTests.Pdf(content, "/Encoding /WinAnsiEncoding", resources, Image.Concat(more).ToArray()));
        using (var document = PdfReader.Open(source, PdfDocumentOpenMode.Modify))
        {
            var layer = PdfTextLayer.Of(document.Pages[0]);
            if (layer.Locked) return (layer.Hidden, layer.Visible, true, null);
            layer.Remove();
            document.Save(target);
            using (var stream = File.OpenRead(target)) return (layer.Hidden, layer.Visible, false, new PdfTextExtractor().Extract(stream, "b.pdf").Trim());
        }
    }

    [Fact]
    public void InklessTextGoesAndTheRestStays()
    {
        Assert.Equal((2, 1, false, "sello"), Clean(Picture + "BT 3 Tr /F1 12 Tf 100 700 Td (viejo \\) raro) Tj 0 -20 Td [(o) -20 (tro)] TJ ET BT 0 Tr /F1 12 Tf 50 50 Td (sello) Tj ET"));
        // Our own words, drawn with a fully transparent colour
        Assert.Equal((1, 0, false, ""), Clean(Picture + "q /G0 gs BT /F1 12 Tf 100 700 Td (nuestro) Tj ET Q", "/XObject << /Im1 6 0 R >> /ExtGState << /G0 << /ca 0 >> >>"));
        // The mode ends with its q/Q
        Assert.Equal((0, 1, false, "visto"), Clean(Picture + "q 3 Tr Q BT /F1 12 Tf 100 700 Td (visto) Tj ET"));
    }

    [Fact]
    public void TextUnderThePictureGoesAndTextOverItStays()
    {
        Assert.Equal((1, 1, false, "encima"), Clean("BT /F1 12 Tf 100 700 Td (debajo) Tj ET " + Picture + "BT /F1 12 Tf 100 600 Td (encima) Tj ET"));
        // Beside a smaller picture it is seen
        Assert.Equal((0, 1, false, "al lado"), Clean("BT /F1 12 Tf 100 700 Td (al lado) Tj ET q 200 0 0 200 0 0 cm /Im1 Do Q"));
    }

    [Fact]
    public void TextInsideAFormGoesToo()
    {
        const string inner = "BT 3 Tr /F1 12 Tf 10 10 Td (dentro) Tj ET";
        var form = "<< /Type /XObject /Subtype /Form /BBox [0 0 595 842] /Matrix [1 0 0 1 50 50] /Resources << /Font << /F1 5 0 R >> >> /Length " + inner.Length + " >>\nstream\n" + inner + "\nendstream";
        Assert.Equal((1, 0, false, ""), Clean(Picture + "/Fm1 Do", "/XObject << /Im1 6 0 R /Fm1 7 0 R >>", form));
    }

    [Fact]
    public void APageThatIsNotUnderstoodIsLeftAlone()
    {
        Assert.True(Clean(Picture + "BT 3 Tr /F1 12 Tf 100 700 Td (uno) Tj 0 Tr (dos) Tj ET").Locked); // taking «uno» out would move «dos»
        Assert.True(Clean(Picture + "BT /F1 12 Tf (sin cerrar Tj ET").Locked);
        Assert.True(Clean(Picture + "1 2 inventado BT 3 Tr /F1 12 Tf (a) Tj ET").Locked);
    }

    [Fact]
    public void APictureInsideTheContentIsSkippedWhole()
    {
        // Its bytes look like operators
        Assert.Equal((1, 1, false, "fin"), Clean("BI /W 4 /H 4 /BPC 8 /CS /G ID Q BT EIX ( ) Tj \u0001\u0002 EI BT 3 Tr /F1 12 Tf 100 700 Td (viejo) Tj ET BT 0 Tr /F1 12 Tf 100 600 Td (fin) Tj ET"));
    }

    // ---- The originals ----

    OriginalsStore Store => new OriginalsStore(Path.Combine(_dir, "Originales"));

    string Make(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }

    OriginalFile Replace(string path) => Store.Replace(path, Make("nuevo.tmp", "nuevo"), OriginalsStore.Hash(path), "nota");

    [Fact]
    public void TheOriginalIsKeptAndComesBack()
    {
        var path = Make("libro.pdf", "viejo");
        Replace(path);
        Assert.Equal("nuevo", File.ReadAllText(path));
        var kept = Assert.Single(Store.List());
        Assert.Equal((path, "nota", 5L), (kept.Path, kept.Note, kept.Size));
        Assert.Equal("viejo", File.ReadAllText(Store.FullPath(kept)));
        Assert.Equal(OriginalState.Same, OriginalsStore.StateOf(kept));

        File.WriteAllText(path, "nuevo con notas");
        Assert.Equal(OriginalState.Changed, OriginalsStore.StateOf(kept));

        var trash = new List<string>();
        Store.Recover(kept, aside => { trash.Add(File.ReadAllText(aside)); File.Delete(aside); });
        Assert.Equal("viejo", File.ReadAllText(path));
        Assert.Equal("nuevo con notas", Assert.Single(trash));
        Assert.Empty(Store.List());
        Assert.Equal(new[] { "libro.pdf" }, Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void AFileThatChangedMeanwhileIsNotReplaced()
    {
        var path = Make("libro.pdf", "viejo");
        var before = OriginalsStore.Hash(path);
        File.WriteAllText(path, "anotado");
        Assert.Throws<IOException>(() => Store.Replace(path, Make("nuevo.tmp", "nuevo"), before, ""));
        Assert.Equal("anotado", File.ReadAllText(path));
        Assert.Empty(Store.List());
    }

    [Fact]
    public void AFileInUseStaysAndLeavesNothingBehind()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file can be replaced, and whoever has it open keeps the old one
        var path = Make("libro.pdf", "viejo");
        var hash = OriginalsStore.Hash(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => Store.Replace(path, Make("nuevo.tmp", "nuevo"), hash, ""));
        Assert.Equal("viejo", File.ReadAllText(path));
        Assert.Empty(Store.List());
    }

    [Fact]
    public void TheListFollowsTheFolderAndTheMovedFiles()
    {
        var a = Make(Path.Combine("Libros", "a.pdf"), "a");
        var b = Make("b.pdf", "b");
        Replace(a);
        Replace(b);
        Store.Moved(new[] { new KeyValuePair<string, string>(Path.Combine(_dir, "Libros"), Path.Combine(_dir, "Novelas")), new KeyValuePair<string, string>(b, null) });
        Assert.Equal(new[] { b, Path.Combine(_dir, "Novelas", "a.pdf") }.OrderBy(p => p), Store.List().Select(f => f.Path).OrderBy(p => p));

        File.Delete(Store.FullPath(Store.List().Single(f => f.Path == b))); // by hand
        File.WriteAllText(Path.Combine(Store.Folder, "suelto.pdf"), "x");
        Assert.Equal(new[] { "", Path.Combine(_dir, "Novelas", "a.pdf") }, Store.List().Select(f => f.Path).OrderBy(p => p.Length));

        Store.Delete(Store.List());
        Assert.Empty(Store.List());
        Assert.Equal("nuevo", File.ReadAllText(a));
    }

    [Fact]
    public void ADamagedListIsPutAsideAndTheFilesStay()
    {
        Replace(Make("libro.pdf", "viejo"));
        File.WriteAllText(Path.Combine(Store.Folder, "originales.json"), "[{roto");
        Assert.Equal("", Assert.Single(Store.List()).Path);
        Assert.True(File.Exists(Path.Combine(Store.Folder, "originales.json.dañado")));
    }
}
