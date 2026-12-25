using Xunit;
using System.Text;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;

namespace Scrinium.Tests;

/// <summary>«Verificar ficheros» leaves out what was done from Scrinium, on this computer or on another one with the same shared folder.</summary>
[Collection("server")] // the tests that choose the data folder, where the saved state is
public sealed class ChangeJournalTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "scrinium-journal-" + Guid.NewGuid().ToString("N"));

    public ChangeJournalTests() => Core.Platform.PlatformServices.Paths = new Server.ServerPaths(Directory.CreateDirectory(Path.Combine(_root, "state")).FullName);

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    /// <summary>One computer: its data folder, its own copy of the synced disk (as Synology Drive keeps) and the journal. The state of «Verificar» is per base path, so each has its own.</summary>
    sealed class Computer
    {
        public readonly string Data, Disk, Base;
        public readonly ChangeJournal Journal;
        public bool SharedReachable = true;

        public Computer(string root, string name, bool local = false)
        {
            Data = Directory.CreateDirectory(Path.Combine(root, name, "data")).FullName;
            Disk = Directory.CreateDirectory(Path.Combine(root, name, "disk")).FullName;
            Base = Directory.CreateDirectory(Path.Combine(Disk, "Docs")).FullName;
            var shared = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
            Journal = new ChangeJournal(Data, () => SharedReachable ? shared : Path.Combine(root, "gone"), () => new Dictionary<string, string> { ["nube"] = Disk },
                () => new[] { Base, Path.Combine(Base, "Dentro") }, _ => local, name);
        }

        public string Write(string relative, string text, DateTime? date = null)
        {
            var path = Path.Combine(Base, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            if (date != null) File.SetLastWriteTimeUtc(path, date.Value);
            return path;
        }

        public void Changed(string path) => Journal.Note([new(path, path)], false);
        public void Moved(string from, string to) => Journal.Note([new(from, to)], true);
        public VerifyResult Verify() => FileVerifier.Verify("Docs", Base, null!, default, Journal);
    }

    static string[] Names(VerifyResult result) => result.Changes.Select(c => c.KindText + " " + c.Relative.Replace('\\', '/')).Order().ToArray();

    [Fact]
    public void TheInboxAliasOfTheMacDoesNotHideWhatWasDoneThere()
    {
        var pc = new Computer(_root, "PC");
        var disk = Directory.CreateDirectory(Path.Combine(_root, "MAC", "disk")).FullName;
        var inbox = Directory.CreateDirectory(Path.Combine(disk, "Docs")).FullName;
        var mac = new ChangeJournal(Path.Combine(_root, "MAC", "data"), () => Path.Combine(_root, "shared"), () => new Dictionary<string, string> { ["nube"] = disk, ["Inbox"] = inbox }, () => new[] { inbox }, _ => false, "MAC");
        pc.Verify();
        var date = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var made = Path.Combine(inbox, "nota.md");
        File.WriteAllText(made, "x");
        File.SetLastWriteTimeUtc(made, date);
        mac.Note([new(made, made)], false);
        pc.Write("nota.md", "x", date);
        var result = pc.Verify();
        Assert.Empty(result.Changes);
        Assert.Equal("MAC", Assert.Single(result.Own).Value);
    }

    [Fact]
    public void OnlyWhatOthersDidIsReported()
    {
        var pc = new Computer(_root, "PC");
        var note = pc.Write("a/nota.txt", "uno");
        var old = pc.Write("viejo.txt", "x");
        var gone = pc.Write("borrado.txt", "x");
        pc.Write("ajeno.txt", "x");
        Assert.True(pc.Verify().BaselineCreated);

        File.WriteAllText(note, "dos y más"); pc.Changed(note);
        var moved = Path.Combine(pc.Base, "a", "nuevo.txt"); File.Move(old, moved); pc.Moved(old, moved);
        File.Delete(gone); pc.Changed(gone);
        pc.Write("ajeno.txt", "cambiado fuera");
        pc.Write("llegado.txt", "de fuera");

        var result = pc.Verify();
        Assert.Equal(new[] { "Nuevo llegado.txt", "Tamaño cambiado ajeno.txt" }, Names(result));
        Assert.Equal(4, result.Own.Count);
        Assert.Equal("4 hechos con Scrinium, ya anotados", result.OwnText("PC"));

        // Already part of the saved state: the next time they are not even counted, and what nobody accepted is still there
        var again = pc.Verify();
        Assert.Empty(again.Own);
        Assert.Equal(2, again.Changes.Count);
    }

    [Fact]
    public void AChangeMadeOutsideAfterOursIsReported()
    {
        var pc = new Computer(_root, "PC");
        var file = pc.Write("doc.txt", "uno");
        pc.Verify();
        File.WriteAllText(file, "dos!"); pc.Changed(file);
        File.WriteAllText(file, "otro programa");
        Assert.Equal(new[] { "Tamaño cambiado doc.txt" }, Names(pc.Verify()));
    }

    [Fact]
    public void ADeletionExplainsOnlyTheFileItDeleted()
    {
        var pc = new Computer(_root, "PC");
        var file = pc.Write("doc.txt", "uno", DateTime.UtcNow.AddDays(-5));
        pc.Verify();
        File.Delete(file); pc.Changed(file);
        // The sync client brings another file with that name, and then something else deletes it
        Thread.Sleep(20);
        pc.Write("doc.txt", "otro", DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(new[] { "Tamaño cambiado doc.txt" }, Names(pc.Verify()));
        FileVerifier.Accept(pc.Base, pc.Verify().Changes);
        File.Delete(file);
        Assert.Equal(new[] { "Borrado doc.txt" }, Names(pc.Verify()));
    }

    [Fact]
    public void FoldersThatMoveTakeTheirFilesAndAFolderNamedAloneSaysNothing()
    {
        var pc = new Computer(_root, "PC");
        pc.Write("carpeta/uno.txt", "1");
        pc.Write("carpeta/sub/dos.txt", "2");
        pc.Write("carpeta 2/tres.txt", "3");
        pc.Verify();
        var from = Path.Combine(pc.Base, "carpeta");
        var to = Path.Combine(pc.Base, "Dentro", "carpeta");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to); pc.Moved(from, to);
        File.Delete(Path.Combine(pc.Base, "carpeta 2", "tres.txt")); // its name begins like the folder that moved

        pc.Write("carpeta 2/fuera.txt", "4");
        pc.Changed(Path.Combine(pc.Base, "carpeta 2"));

        var result = pc.Verify();
        Assert.Equal(new[] { "Borrado carpeta 2/tres.txt", "Nuevo carpeta 2/fuera.txt" }, Names(result));
        Assert.Equal(4, result.Own.Count);
    }

    [Fact]
    public void WhatIsDoneOnAnotherComputerIsKnownHere()
    {
        var pc = new Computer(_root, "PC");
        var mac = new Computer(_root, "MAC");
        foreach (var computer in new[] { pc, mac })
        {
            computer.Write("canción.txt", "uno", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            computer.Write("sobra.txt", "x", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            computer.Verify();
        }

        mac.SharedReachable = false; // away from home: it is written down here and published later
        var edited = Path.Combine(mac.Base, "canción.txt");
        File.WriteAllText(edited, "cambiado en el Mac");
        mac.Journal.Note([new(edited.Normalize(NormalizationForm.FormD), edited)], false);
        mac.Changed(edited);
        var trashed = Path.Combine(mac.Base, "sobra.txt");
        File.Delete(trashed); mac.Changed(trashed);

        // Synology Drive does its part, with the date rounded to the second
        File.Copy(edited, Path.Combine(pc.Base, "canción.txt"), true);
        var date = File.GetLastWriteTimeUtc(edited);
        File.SetLastWriteTimeUtc(Path.Combine(pc.Base, "canción.txt"), new DateTime(date.Ticks - date.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc));
        File.Delete(Path.Combine(pc.Base, "sobra.txt"));

        Assert.Equal(2, pc.Verify().Changes.Count); // the Mac's list has not arrived yet: shown, not lost
        mac.SharedReachable = true;
        mac.Journal.Publish();
        var result = pc.Verify();
        Assert.Empty(result.Changes);
        Assert.Equal("2 hechos con Scrinium (2 en MAC), ya anotados", result.OwnText("PC"));
        Assert.Equal("2 hechos con Scrinium, ya anotados", mac.Verify().OwnText("MAC"));

        // Each computer only wrote its own file, and no path of one computer is in it
        var shared = Directory.GetFiles(Path.Combine(_root, "shared", ChangeJournal.SharedFolderName));
        Assert.StartsWith("MAC~", Path.GetFileName(Assert.Single(shared)));
        Assert.DoesNotContain(_root, File.ReadAllText(shared[0]));
    }

    [Fact]
    public void ABaseOfThisComputerOnlyIsNotToldToTheOthers()
    {
        var pc = new Computer(_root, "PC", local: true);
        pc.Verify();
        pc.Changed(pc.Write("privado.txt", "x"));
        Assert.Single(pc.Verify().Own);
        Assert.Empty(Directory.Exists(Path.Combine(_root, "shared", "cambios")) ? Directory.GetFiles(Path.Combine(_root, "shared", "cambios")) : []);
    }

    [Fact]
    public void ALineBroughtHalfwayAndAnUnwritableListDoNotSpoilAnything()
    {
        var pc = new Computer(_root, "PC");
        pc.Verify();
        var file = pc.Write("a.txt", "x");
        var shared = Directory.CreateDirectory(Path.Combine(_root, "shared", "cambios")).FullName;
        File.WriteAllText(Path.Combine(shared, "MAC~abcdef~" + DateTime.UtcNow.ToString("yyyy-MM") + ".txt"),
            "basura\n" + DateTime.UtcNow.Ticks + "|W|1|" + File.GetLastWriteTimeUtc(file).Ticks + "|{nube}/Docs/a.txt"); // no end mark
        Assert.Single(pc.Verify().Changes);

        File.WriteAllText(Path.Combine(_root, "file"), "");
        var broken = new ChangeJournal(Path.Combine(_root, "file"), () => null!, () => new Dictionary<string, string>(), () => [pc.Base], _ => false);
        broken.Note([new(file, file)], false);
    }

    [Fact]
    public async Task TheCatalogWritesDownWhatPassesThroughItButNotWhatWasOnlyRead()
    {
        var pc = new Computer(_root, "PC");
        pc.Verify();
        var catalog = new IndexCatalog(() => [], () => Path.Combine(_root, "idx"), new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => Path.Combine(_root, "inbox")) { Journal = pc.Journal, ReadOnly = true };
        var ours = pc.Write("nuestro.txt", "x");
        var theirs = pc.Write("ajeno.txt", "x");
        await catalog.UpdateAfterTransferAsync([new(ours, ours)], false);
        await catalog.UpdateAfterTransferAsync([new(theirs, theirs)], false, ours: false);
        Assert.Equal(new[] { "Nuevo ajeno.txt" }, Names(pc.Verify()));
    }
}
