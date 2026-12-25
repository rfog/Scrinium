using System.Text.Json;
using System.Text.Json.Nodes;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Xunit;

/// <summary>Bases with a name of their own and bases of this computer only (2.17).</summary>
public sealed class BaseNamingTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-basenames-" + Guid.NewGuid().ToString("N"));
    readonly MachineSettings _machine;

    public BaseNamingTests()
    {
        Directory.CreateDirectory(_dir);
        _machine = new MachineSettings
        {
            SharedFolder = Path.Combine(_dir, "shared"),
            Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Nube"] = Path.Combine(_dir, "nube") },
        };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string Docs => Path.Combine(_dir, "nube", "Docs");

    [Fact]
    public void ADisplayNameIsTheChosenOneOrTheFolders()
    {
        Assert.Equal("Docs", BaseNaming.DisplayName(Docs, null));
        Assert.Equal("Docs", BaseNaming.DisplayName(Docs + Path.DirectorySeparatorChar, "  "));
        Assert.Equal("Papeles", BaseNaming.DisplayName(Docs, " Papeles "));
    }

    [Fact]
    public void SettingTheFoldersOwnNameOrNothingRemovesTheName()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        BaseNaming.Set(names, Docs, "Papeles");
        Assert.Equal("Papeles", BaseNaming.Lookup(names, Docs + Path.DirectorySeparatorChar));
        BaseNaming.Set(names, Docs, "Docs");
        Assert.Empty(names);
        BaseNaming.Set(names, Docs, "Papeles");
        BaseNaming.Set(names, Docs, "");
        Assert.Empty(names);
    }

    [Fact]
    public void ALocalBasesNameWinsOverTheSharedOne()
    {
        var shared = new Dictionary<string, string> { [Docs] = "Compartida" };
        var local = new[] { new LocalBase { Path = Docs, Name = "Mía" } };
        Assert.Equal("Mía", BaseNaming.NameOf(Docs, shared, local));
        Assert.Equal("Compartida", BaseNaming.NameOf(Docs, shared, null));
        Assert.Null(BaseNaming.NameOf(Docs, shared, new[] { new LocalBase { Path = Docs } }));
    }

    [Fact]
    public void NamesTravelWithTheBasesAsPortablePathsAndComeBack()
    {
        var settings = new SharedSettings { Bases = { Docs } };
        settings.BaseNames[Docs] = "Papeles";
        settings.BaseNames[Path.Combine(_dir, "ya-no-es-base")] = "Vieja";

        var portable = settings.ToPortable(_machine.Roots);
        Assert.Equal("Papeles", portable.BaseNames["{Nube}/Docs"]);
        Assert.Single(portable.BaseNames); // the name of a base no longer listed is dropped

        var back = portable.Resolve(_machine.Roots);
        Assert.Equal("Papeles", BaseNaming.Lookup(back.BaseNames, Docs));
    }

    [Fact]
    public void TheBasesListStaysAListOfTextsForOlderVersions()
    {
        var store = new SharedConfigStore();
        var settings = new SharedSettings { Bases = { Docs } };
        settings.BaseNames[Docs] = "Papeles";
        store.Write(settings, _machine);

        var json = JsonNode.Parse(File.ReadAllText(_machine.SharedFile))!.AsObject();
        Assert.Equal("{Nube}/Docs", json["Bases"]![0]!.GetValue<string>());
        Assert.Equal("Papeles", json["BaseNames"]!["{Nube}/Docs"]!.GetValue<string>());

        // What a version before 2.17 does: it does not know BaseNames, keeps it aside and writes it back
        var old = JsonSerializer.Deserialize<OldShared>(File.ReadAllText(_machine.SharedFile))!;
        Assert.Equal(new[] { "{Nube}/Docs" }, old.Bases);
        Assert.True(old.Extra!.ContainsKey("BaseNames"));
    }

    sealed class OldShared
    {
        public List<string> Bases { get; set; } = new();
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    [Fact]
    public void ARenameOnAnotherComputerIsKeptWhenThisOneWritesSomethingElse()
    {
        var mine = new SharedConfigStore();
        var other = new SharedConfigStore();
        var settings = new SharedSettings { Bases = { Docs } };
        mine.Write(settings, _machine);
        mine.AccountFor(settings, _machine);

        var renamed = other.Read(_machine);
        renamed.BaseNames[Docs] = "Papeles";
        other.Write(renamed, _machine);

        settings.FeedProfile = "A5"; // this computer changes something else, with its old view of the names
        mine.Write(settings, _machine);
        Assert.Equal("Papeles", BaseNaming.Lookup(mine.Read(_machine).BaseNames, Docs));
        Assert.Equal("A5", mine.Read(_machine).FeedProfile);
    }

    [Fact]
    public void LocalBasesAreKeptInMachineJson()
    {
        var data = Path.Combine(_dir, "data");
        var machine = new MachineSettings { LocalBases = { new LocalBase { Path = Docs, Name = "Mía" }, new LocalBase { Path = "" } } };
        machine.Save(data);
        var back = MachineSettings.Load(data);
        Assert.Single(back.LocalBases);
        Assert.Equal("Mía", back.LocalBases[0].Name);
    }

    [Fact]
    public void TheIndexFolderDoesNotDependOnTheDisplayName()
    {
        var store = Path.Combine(_dir, "indexes");
        var a = new IndexDefinition { Name = "Docs", BaseRoot = Docs, PortableId = "{Nube}/Docs" };
        var b = new IndexDefinition { Name = "Papeles", BaseRoot = Docs, PortableId = "{Nube}/Docs" };
        Assert.Equal(IndexLocator.GetIndexDirectory(store, a), IndexLocator.GetIndexDirectory(store, b));
        Assert.StartsWith("Docs-", Path.GetFileName(IndexLocator.GetIndexDirectory(store, b)));

        var inbox = new IndexDefinition { Name = "Inbox", BaseRoot = Path.Combine(_dir, "otra-carpeta"), PortableId = "{Inbox}" };
        Assert.StartsWith("Inbox-", Path.GetFileName(IndexLocator.GetIndexDirectory(store, inbox)));
    }

    [Fact]
    public void AnIndexNamedAfterTheDisplayNameIsMovedToTheFoldersName()
    {
        var store = Path.Combine(_dir, "indexes");
        var definition = new IndexDefinition { Name = "Papeles", BaseRoot = Docs, PortableId = "{Nube}/Docs" };
        var old = IndexLocator.GetIndexDirectory(store, definition, byDisplayName: true);
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "marca"), "x");
        var catalog = new IndexCatalog(() => new[] { definition }, () => store, new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => _dir);

        var directory = catalog.DirectoryFor(definition);
        Assert.Equal(IndexLocator.GetIndexDirectory(store, definition), directory);
        Assert.True(File.Exists(Path.Combine(directory, "marca")));
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void AReadOnlyCatalogUsesTheOldIndexWhereItIs()
    {
        var store = Path.Combine(_dir, "indexes");
        var definition = new IndexDefinition { Name = "Papeles", BaseRoot = Docs, PortableId = "{Nube}/Docs" };
        var old = Directory.CreateDirectory(IndexLocator.GetIndexDirectory(store, definition, byDisplayName: true)).FullName;
        var catalog = new IndexCatalog(() => new[] { definition }, () => store, new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => _dir) { ReadOnly = true };
        Assert.Equal(old, catalog.DirectoryFor(definition));
        Assert.True(Directory.Exists(old));
    }

    [Fact]
    public void APublishedListWithTheFoldersNameStillPublishesARenamedBase()
    {
        var definition = new IndexDefinition { Name = "Papeles", BaseRoot = Docs, PortableId = "{Nube}/Docs" };
        Assert.True(BaseNaming.IsNamed(definition, new[] { "docs" }));
        Assert.True(BaseNaming.IsNamed(definition, new[] { "Papeles" }));
        Assert.False(BaseNaming.IsNamed(definition, new[] { "Otra" }));
    }

    [Fact]
    public void TheServerGetsTheLocalBasesAndTheNamesWithoutSharedFolder()
    {
        var app = new ServerConfigSource
        {
            Bases = { Docs },
            BaseNames = { [Docs] = "Papeles" },
            LocalBases = { new LocalBase { Path = Path.Combine(_dir, "solo-aqui"), Name = "Mía" } },
        };
        var applied = ServerConfig.Apply(new JsonObject(), app);
        Assert.Equal("Papeles", applied["BaseNames"]![Docs]!.GetValue<string>());
        Assert.Equal("Mía", applied["LocalBases"]![0]!["Name"]!.GetValue<string>());

        app.SharedFolder = Path.Combine(_dir, "shared"); // with a shared profile the server reads bases and names from it, but the local ones still come from here
        applied = ServerConfig.Apply(applied, app);
        Assert.Null(applied["Bases"]);
        Assert.Null(applied["BaseNames"]);
        Assert.NotNull(applied["LocalBases"]);
    }
}
