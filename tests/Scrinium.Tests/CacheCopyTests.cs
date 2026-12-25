using System.Text.Json;
using Scrinium.Core.Platform;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>The second copy in the cache folder: once per document, «(2)» only for a different one, and the server's own copies.</summary>
[Collection("server")]
public sealed class CacheCopyTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-cache-" + Guid.NewGuid().ToString("N"));

    public CacheCopyTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    string Write(string folder, string name, string text)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void TheSameDocumentTwiceLeavesOneCopyAndADifferentOneIsNumbered()
    {
        var cache = Path.Combine(_root, "cache");
        var note = Write(Path.Combine(_root, "inbox"), "nota - resumen.md", "# Resumen");

        // A rule's summary was copied when it was saved and again when the rule ended: the second time finds itself there
        Assert.Equal(Path.Combine(cache, "nota - resumen.md"), CacheCopy.Copy(cache, note, false));
        Assert.Equal(Path.Combine(cache, "nota - resumen.md"), CacheCopy.Copy(cache, note, false));
        Assert.Single(Directory.GetFiles(cache));

        var other = Write(Path.Combine(_root, "otra"), "nota - resumen.md", "# Otro resumen");
        Assert.Equal(Path.Combine(cache, "nota - resumen (2).md"), CacheCopy.Copy(cache, other, false));

        // A note saved again over itself replaces its copy
        File.WriteAllText(note, "# Resumen editado");
        CacheCopy.Copy(cache, note, true);
        Assert.Equal("# Resumen editado", File.ReadAllText(Path.Combine(cache, "nota - resumen.md")));
        Assert.Equal(2, Directory.GetFiles(cache).Length);

        Assert.Null(CacheCopy.Copy("", note, false));
        Assert.Null(CacheCopy.Copy(Path.Combine(_root, "inbox"), note, false)); // already in the cache
    }

    [Fact]
    public void TheServerCopiesWhatItMakesToTheCacheOfTheSharedProfile()
    {
        var data = Path.Combine(_root, "data");
        var shared = Path.Combine(_root, "compartida");
        var cache = Path.Combine(_root, "cache");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "scrinium-shared.json"), JsonSerializer.Serialize(new { CacheFolder = cache }));
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new { SharedFolder = shared, Web = new { Enabled = true, AllowInbox = true } }));
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        var context = new ServerContext(data);

        var pdf = Write(context.InboxPath, "2026-11-11 - Artículo.pdf", "%PDF-1.4");
        context.Created(pdf);

        Assert.Equal("%PDF-1.4", File.ReadAllText(Path.Combine(cache, "2026-11-11 - Artículo.pdf")));
    }
}
