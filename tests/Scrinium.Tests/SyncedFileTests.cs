using Scrinium.Core;
using Scrinium.Feeds;
using Xunit;

namespace Scrinium.Tests;

/// <summary>The files the computers share while the sync client has them open, which is what made saving fail.</summary>
public sealed class SyncedFileTests : IDisposable
{
    readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "scrinium-synced-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>Holds the file as a program that shares nothing, for a moment.</summary>
    static Task Hold(string path, int ms)
    {
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        return Task.Run(async () => { await Task.Delay(ms); held.Dispose(); });
    }

    string Leftovers => string.Join(",", Directory.GetFiles(_root, "*.tmp").Select(Path.GetFileName));

    [Fact]
    public async Task ReadMarksAreSavedOnceTheFileIsFree()
    {
        var path = Path.Combine(_root, "leidos.json");
        var store = new ReadStateStore(path);
        store.MarkRead("uno");
        store.Save();
        store.MarkRead("dos");
        var free = Hold(path, 500);
        store.Save();
        await free;
        var other = new ReadStateStore(path);
        other.Load();
        Assert.True(other.IsRead("uno") && other.IsRead("dos"));
        Assert.Equal("", Leftovers);
    }

    [Fact]
    public async Task TheSharedSettingsAreSavedOnceTheFileIsFree()
    {
        var machine = new MachineSettings { SharedFolder = _root };
        new SharedConfigStore().Write(new SharedSettings { SummaryPrompt = "antes" }, machine);
        var free = Hold(machine.SharedFile, 500);
        Assert.True(new SharedConfigStore().Write(new SharedSettings { SummaryPrompt = "después" }, machine).Written);
        await free;
        Assert.Equal("después", new SharedConfigStore().Read(machine).SummaryPrompt);
        Assert.Equal("", Leftovers);
    }

    [Fact]
    public void AFileHeldForLongIsAnErrorAndStaysAsItWas()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file can be replaced, so there is no error
        var path = Path.Combine(_root, "x.json");
        File.WriteAllText(path, "antes");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => SyncedFile.WriteAllText(path, "después"));
        Assert.Equal("antes", File.ReadAllText(path));
        Assert.Equal("", Leftovers);
    }

    [Fact]
    public async Task RelationsAreNotLostWhenTheFileCannotBeRead()
    {
        DocRelationStore Open() => new(() => Path.Combine(_root, "inbox"), () => _root, () => new Dictionary<string, string> { ["nube"] = _root }, _root);
        string At(string name) => Path.Combine(_root, name);
        Open().Add(At("a - resumen.md"), At("a.pdf"), "resumen");
        var file = Directory.GetFiles(_root, "*relations*.json").Single();
        var before = File.ReadAllText(file);

        var free = Hold(file, 3000); // longer than it waits
        Open().Add(At("b - resumen.md"), At("b.pdf"), "resumen");
        await free;
        Assert.Equal(before, File.ReadAllText(file));

        Open().Add(At("c - resumen.md"), At("c.pdf"), "resumen");
        Assert.Contains("a.pdf", File.ReadAllText(file));
        Assert.Contains("c.pdf", File.ReadAllText(file));
    }
}
