using System.Text.Json;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Remote;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

[Collection("server")]
public sealed class ServerTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-server-" + Guid.NewGuid().ToString("N"));
    readonly string _bases;

    public ServerTests()
    {
        _bases = Path.Combine(_root, "bases", "Docs");
        Directory.CreateDirectory(Path.Combine(_bases, "Facturas"));
        File.WriteAllText(Path.Combine(_bases, "Facturas", "luz.txt"), "factura de electricidad de marzo");
        PlatformServices.Paths = new ServerPaths(Path.Combine(_root, "data"));
        PlatformServices.RecycleBin = new TrashFolder(Path.Combine(_root, "data"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    async Task<(ServerContext Context, ServerBackend Backend)> Start(bool inbox = true, bool uploads = true, string archiveFolder = null)
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            Bases = new[] { _bases },
            Web = new { Enabled = true, AllowDownloads = true, AllowUploads = uploads, AllowInbox = inbox, PublishedIndexes = new[] { "Docs" } },
            Rules = new { ArchiveFolder = archiveFolder ?? "", ArchiveSubfolder = "scraps" },
        }));
        var context = new ServerContext(data);
        Directory.CreateDirectory(context.InboxPath);
        Assert.True(context.Catalog.TryBeginUpdate());
        try { await context.Catalog.UpdateAsync(context.Catalog.Definitions().First(d => d.Name == "Docs"), false, null, default); }
        finally { context.Catalog.EndUpdate(); }
        return (context, new ServerBackend(context, null));
    }

    [Fact]
    public async Task PublishedIndexIsSearchedAndPreviewed()
    {
        var (_, backend) = await Start();
        Assert.Equal(new[] { "Docs" }, backend.PublishedIndexes());
        var found = await backend.SearchAsync("electricidad", "", 10, default);
        Assert.Single(found.Hits);
        var preview = await backend.PreviewAsync("Docs", found.Hits[0].Id, "marzo", default);
        Assert.Contains("marzo", preview.Text);
        Assert.NotEmpty(preview.Matches);
    }

    /// <summary>Notes of several types and dates, beside what the class always has.</summary>
    void MoreDocuments()
    {
        void Add(string relative, string text, int daysOld)
        {
            var file = Path.Combine(_bases, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-daysOld));
        }
        Add("Legión/Águila romana.md", "estandarte", 400);
        Add("Legión/El águila y la legión.txt", "estandarte con plumas", 2);
        Add("Legión/Otra cosa.md", "el águila romana, estandarte", 20);
    }

    static async Task<string> Found(ServerBackend backend, string query, WebSearchFilter filter) =>
        string.Join("|", (await backend.SearchAsync(query, filter, 10, default)).Hits.Select(h => h.Name));

    [Fact]
    public async Task SearchInTheNamesAloneIgnoresTheTextAndTheAccents()
    {
        MoreDocuments();
        var (_, backend) = await Start();
        var names = new WebSearchFilter { NamesOnly = true };
        Assert.Equal("Águila romana.md|El águila y la legión.txt", await Found(backend, "aguila", names)); // the one that starts with it first
        Assert.Equal("Águila romana.md", await Found(backend, "romana guil", names)); // in any order, also inside a word
        Assert.Equal("El águila y la legión.txt", await Found(backend, "\"águila y\"", names));
        Assert.Equal("Águila romana.md", await Found(backend, "aguila -legion", names));
        Assert.Equal("", await Found(backend, "estandarte", names));
        Assert.Equal("", await Found(backend, "-aguila", names));
        var hit = (await backend.SearchAsync("romana", names, 10, default)).Hits.Single();
        Assert.Equal("Legión", hit.Folder);
        Assert.Equal("", hit.Snippet);
    }

    [Fact]
    public async Task SearchIsLimitedByTypeDateAndFolderAndOrdered()
    {
        MoreDocuments();
        var (_, backend) = await Start();
        Assert.Equal("Águila romana.md|Otra cosa.md", await Found(backend, "estandarte", new() { Extensions = { ".md" }, Order = "name" }));
        Assert.Equal("El águila y la legión.txt|Otra cosa.md", await Found(backend, "estandarte", new() { Days = 31, Order = "date" }));
        Assert.Equal("El águila y la legión.txt|Otra cosa.md|Águila romana.md", await Found(backend, "estandarte", new() { Order = "date" }));
        Assert.Equal("Águila romana.md", await Found(backend, "aguila", new() { NamesOnly = true, Extensions = { ".md" }, Indexes = { "Docs" }, Folder = "Legión" }));
        Assert.Equal("", await Found(backend, "estandarte", new() { Indexes = { "Docs" }, Folder = "Facturas" }));
        Assert.Equal("", await Found(backend, "estandarte", new() { Indexes = { "Otra" } }));
        Assert.Single((await backend.SearchAsync("estandarte", new WebSearchFilter { Order = "date" }, 1, default)).Hits);
        Assert.Equal(3, (await backend.SearchAsync("estandarte", new WebSearchFilter { Order = "date" }, 1, default)).Total);
    }

    [Fact]
    public async Task TheNamesFollowTheIndexWhenItChanges()
    {
        MoreDocuments();
        var (context, backend) = await Start();
        var names = new WebSearchFilter { NamesOnly = true };
        Assert.Equal("Otra cosa.md", await Found(backend, "otra", names));
        File.Move(Path.Combine(_bases, "Legión", "Otra cosa.md"), Path.Combine(_bases, "Legión", "Cambiada.md"));
        Assert.True(context.Catalog.TryBeginUpdate());
        try { await context.Catalog.UpdateAsync(context.Catalog.Definitions().First(d => d.Name == "Docs"), false, null, default); }
        finally { context.Catalog.EndUpdate(); }
        Assert.Equal("", await Found(backend, "otra", names));
        Assert.Equal("Cambiada.md", await Found(backend, "cambiada", names));
    }

    [Fact]
    public async Task SavedSearchesTellOnlyOfPublishedBases()
    {
        await Start();
        var shared = Path.Combine(_root, "perfil");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "scrinium-shared.json"), JsonSerializer.Serialize(new
        {
            Bases = new[] { _bases },
            SavedSearches = new object[]
            {
                new { Name = "Todo", Query = "luz" },
                new { Name = "Facturas", Query = "marzo", Base = _bases, Folder = Path.Combine(_bases, "Facturas") },
                new { Name = "Secreta", Query = "x", Base = Path.Combine(_root, "privada"), Folder = "" },
                new { Name = "Grupo", Query = "x", Group = "papeles" },
                new { Name = "Grupo que ya no está", Query = "x", Group = "Otro" },
                new { Name = "Grupo sin publicar", Query = "x", Group = "Privado" },
            },
            BaseGroups = new[]
            {
                new { Name = "Papeles", Bases = new[] { _bases } },
                new { Name = "Privado", Bases = new[] { Path.Combine(_root, "privada") } },
            },
        }));
        var machine = Path.Combine(_root, "data", "machine.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(machine))!;
        json["SharedFolder"] = shared;
        File.WriteAllText(machine, json.ToJsonString());
        var saved = new ServerBackend(new ServerContext(Path.Combine(_root, "data")), null).SavedSearches();
        Assert.Equal(new[] { "Todo|||", "Facturas|Docs|Facturas|", "Grupo|||Docs" }, saved.Select(s => s.Name + "|" + s.Index + "|" + s.Folder + "|" + string.Join(",", s.Indexes ?? new())));
    }

    [Fact]
    public async Task ResolveFileRefusesEscapesAndLinks()
    {
        var (_, backend) = await Start();
        Assert.NotNull(backend.ResolveFile("Docs", "Facturas/luz.txt"));
        Assert.Null(backend.ResolveFile("Docs", "../secreto.txt"));
        Assert.Null(backend.ResolveFile("Docs", "/etc/passwd"));
        Assert.Null(backend.ResolveFile("Docs", ""));
        Assert.Null(backend.ResolveFile("Otra", "Facturas/luz.txt"));
        var outside = Path.Combine(_root, "fuera"); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "x.txt"), "x");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(_bases, "enlace"), outside);
            Assert.Null(backend.ResolveFile("Docs", "enlace/x.txt"));
        }
    }

    [Fact]
    public async Task UploadsLandInTheInboxAndProgramsAreRefused()
    {
        var (context, backend) = await Start();
        var bytes = "hola"u8.ToArray();
        var name = await backend.SaveUploadAsync("nota.txt", new MemoryStream(bytes), bytes.Length, "text/plain");
        Assert.True(File.Exists(Path.Combine(context.InboxPath, name)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SaveUploadAsync("virus.exe", new MemoryStream(bytes), bytes.Length, ""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SaveUploadAsync("corta.txt", new MemoryStream(bytes), bytes.Length + 5, "text/plain"));
        Assert.Empty(Directory.GetFiles(context.InboxPath, "~*")); // nothing half-written is left
    }

    [Fact]
    public async Task InboxIsClosedUnlessAllowed()
    {
        var (context, backend) = await Start(inbox: false);
        File.WriteAllText(Path.Combine(context.InboxPath, "a.txt"), "a");
        Assert.Empty(backend.InboxItems());
        Assert.Null(backend.ResolveInboxFile("a.txt"));
    }

    [Fact]
    public async Task TheInboxDoesNotListHiddenFiles()
    {
        var (context, backend) = await Start();
        File.WriteAllText(Path.Combine(context.InboxPath, "visible.txt"), "a");
        // Linux has no such attribute: what hides a file there is the dot that starts its name
        var hiddenName = OperatingSystem.IsLinux() ? ".oculto.txt" : "oculto.txt";
        var hidden = Path.Combine(context.InboxPath, hiddenName);
        File.WriteAllText(hidden, "b");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        // Without its attribute, as a sync client may leave it
        File.WriteAllText(Path.Combine(context.InboxPath, "desktop.ini"), "c");

        Assert.Equal("visible.txt", Assert.Single(backend.InboxItems()).Name);
        Assert.NotNull(backend.ResolveInboxFile("visible.txt"));
        Assert.Null(backend.ResolveInboxFile(hiddenName));
        Assert.Null(backend.ResolveInboxFile("desktop.ini"));
    }

    [Fact]
    public async Task TheWebArchivesByDateWithTheRuleOfTheProfileAndOnlyInsideTheBases()
    {
        var (context, backend) = await Start();
        File.WriteAllText(Path.Combine(context.InboxPath, "recibo.txt"), "recibo del agua");
        Assert.Null(backend.ArchiveByDateTarget); // no rule: the web does not offer it
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.ArchiveFromInboxByDateAsync("recibo.txt"));

        (context, backend) = await Start(archiveFolder: Path.Combine(_root, "fuera")); // outside the bases: refused, as the apps refuse it
        Assert.Null(backend.ArchiveByDateTarget);

        (context, backend) = await Start(archiveFolder: _bases);
        Assert.Equal(Path.Combine(_bases, "scraps", "año", "mes"), backend.ArchiveByDateTarget);
        var created = File.GetCreationTime(Path.Combine(context.InboxPath, "recibo.txt"));
        File.WriteAllText(EnsureFolder(Path.Combine(_bases, "scraps", created.ToString("yyyy"), created.ToString("MM"), "recibo.txt")), "otro"); // the name is taken there
        var message = await backend.ArchiveFromInboxByDateAsync("recibo.txt");
        Assert.Contains(created.ToString("yyyy") + "/" + created.ToString("MM"), message);
        Assert.False(File.Exists(Path.Combine(context.InboxPath, "recibo.txt")));
        Assert.True(File.Exists(Path.Combine(_bases, "scraps", created.ToString("yyyy"), created.ToString("MM"), "recibo (2).txt")));
    }

    static string EnsureFolder(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return file;
    }

    [Fact]
    public async Task FilingMovesRenamesAndRecyclesAndTheIndexFollows()
    {
        var (context, backend) = await Start();
        File.WriteAllText(Path.Combine(context.InboxPath, "informe.txt"), "informe sobre gas natural");
        File.WriteAllText(Path.Combine(context.InboxPath, "viejo.txt"), "borrar");
        Assert.Equal(2, backend.InboxItems().Count);

        await backend.RenameInInboxAsync("informe.txt", "informe de gas");
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.RenameInInboxAsync("informe de gas.txt", "a/b"));
        await backend.MoveFromInboxAsync("informe de gas.txt", "Docs", "Facturas");
        Assert.True(File.Exists(Path.Combine(_bases, "Facturas", "informe de gas.txt")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.MoveFromInboxAsync("informe de gas.txt", "Docs", "Facturas")); // already gone
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.MoveFromInboxAsync("viejo.txt", "Docs", "../fuera"));

        await backend.RecycleFromInboxAsync("viejo.txt");
        Assert.False(File.Exists(Path.Combine(context.InboxPath, "viejo.txt")));
        Assert.True(File.Exists(Path.Combine(_root, "data", "Trash", "viejo.txt")));

        var found = await backend.SearchAsync("natural", "", 10, default);
        Assert.Single(found.Hits);
        Assert.Equal("Facturas", found.Hits[0].Folder);
    }

    [Fact]
    public async Task FolderSearchFindsDestinationsByName()
    {
        var (_, backend) = await Start();
        var folders = backend.FindDestinations("factura");
        Assert.Contains(folders, f => f.Base == "Docs" && f.Relative == "Facturas");
    }
}
