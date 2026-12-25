using System.Text.Json.Nodes;
using Scrinium.Core;
using Xunit;

/// <summary>Groups of bases in the tree (3.28).</summary>
public sealed class BaseGroupingTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-basegroups-" + Guid.NewGuid().ToString("N"));
    readonly MachineSettings _machine;

    public BaseGroupingTests()
    {
        Directory.CreateDirectory(_dir);
        _machine = new MachineSettings
        {
            SharedFolder = Path.Combine(_dir, "shared"),
            Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Nube"] = Path.Combine(_dir, "nube") },
        };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string In(params string[] parts) => Path.Combine(new[] { _dir, "nube" }.Concat(parts).ToArray());

    static BaseGroup Group(string name, params string[] bases) => new() { Name = name, Bases = bases.ToList() };

    [Fact]
    public void ABaseIsInOneGroupAtMost()
    {
        var groups = new List<BaseGroup>();
        BaseGrouping.Put(groups, In("Verne"), "Referencia");
        BaseGrouping.Put(groups, In("Verne") + Path.DirectorySeparatorChar, "Lecturas");
        Assert.Empty(groups[0].Bases);
        Assert.Equal("Lecturas", BaseGrouping.Of(groups, In("Verne"))!.Name);

        BaseGrouping.Put(groups, In("Verne"), null); // back to the root; the groups stay, empty
        Assert.Null(BaseGrouping.Of(groups, In("Verne")));
        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void TwoGroupsCannotHaveTheSameName()
    {
        var groups = new List<BaseGroup> { Group("Referencia"), Group("Lecturas") };
        Assert.Same(groups[0], BaseGrouping.Add(groups, " referencia "));
        Assert.False(BaseGrouping.Rename(groups, groups[1], "REFERENCIA"));
        Assert.False(BaseGrouping.Rename(groups, groups[1], " "));
        Assert.True(BaseGrouping.Rename(groups, groups[0], "referencia")); // only the case of its own name
        Assert.Equal("referencia", groups[0].Name);
    }

    [Fact]
    public void MovingABaseSkipsTheOnesOfOtherGroups()
    {
        var bases = new List<string> { "a", "x", "b", "y" };
        var groups = new List<BaseGroup> { Group("G", "x", "y") };
        Assert.True(BaseGrouping.Move(bases, groups, "b", -1));
        Assert.Equal(new[] { "b", "x", "a", "y" }, bases);
        Assert.True(BaseGrouping.Move(bases, groups, "x", 1));
        Assert.Equal(new[] { "b", "y", "a", "x" }, bases);
        Assert.False(BaseGrouping.Move(bases, groups, "x", 1));
        Assert.Equal(new[] { "y", "x" }, BaseGrouping.Members(groups[0], bases));
    }

    [Fact]
    public void GroupsTravelWithPortablePathsAndComeBack()
    {
        var store = new SharedConfigStore();
        var settings = new SharedSettings
        {
            Bases = { In("Referencia", "Verne"), In("Docs") },
            BaseGroups = { Group("Referencia", In("Referencia", "Verne"), In("ya-no-es-base")), Group("Vacío") },
            SavedSearches = { new SavedSearch { Name = "s", Query = "q", Group = "Referencia" }, new SavedSearch { Name = "t", Query = "q" } },
        };
        store.Write(settings, _machine);

        var json = JsonNode.Parse(File.ReadAllText(_machine.SharedFile))!.AsObject();
        Assert.Equal("{Nube}/Referencia/Verne", json["BaseGroups"]![0]!["Bases"]!.AsArray().Single()!.GetValue<string>());
        Assert.False(json["SavedSearches"]![1]!.AsObject().ContainsKey("Group"));

        var back = store.Read(_machine);
        Assert.Equal(new[] { "Referencia", "Vacío" }, back.BaseGroups.Select(g => g.Name));
        Assert.True(BaseNaming.SamePath(In("Referencia", "Verne"), back.BaseGroups[0].Bases.Single()));
        Assert.Equal("Referencia", back.SavedSearches[0].Group);
    }

    [Fact]
    public void AGroupMadeOnAnotherComputerIsKeptWhenThisOneWritesSomethingElse()
    {
        var mine = new SharedConfigStore();
        var other = new SharedConfigStore();
        var settings = new SharedSettings { Bases = { In("Docs") } };
        mine.Write(settings, _machine);
        mine.AccountFor(settings, _machine);

        var grouped = other.Read(_machine);
        BaseGrouping.Put(grouped.BaseGroups, grouped.Bases[0], "Papeles");
        other.Write(grouped, _machine);

        settings.FeedProfile = "A5";
        mine.Write(settings, _machine);
        Assert.Equal("Papeles", mine.Read(_machine).BaseGroups.Single().Name);
    }

    [Fact]
    public void ARepeatedGroupOrBaseIsReadOnce()
    {
        var clean = BaseGrouping.Clean(new[] { Group("G", "a", "b"), Group(" "), null!, Group("g", "b", "c", "zz") }, new[] { "a", "b", "c" });
        Assert.Equal(new[] { "a", "b", "c" }, clean.Single().Bases);
    }

    [Fact]
    public void ABaseOfThisComputerNeverReachesTheSharedGroups()
    {
        var groups = new List<BaseGroup> { Group("Mezcla", "shared", "local"), Group("Mía", "local2"), Group("Vacío") };
        var shared = BaseGrouping.Shared(groups, b => b.StartsWith("local"));
        Assert.Equal(new[] { "Mezcla", "Vacío" }, shared.Select(g => g.Name));
        Assert.Equal(new[] { "shared" }, shared[0].Bases);

        BaseGrouping.AddLocal(shared, new[] { new LocalBase { Path = "local", Group = "Mezcla" }, new LocalBase { Path = "local2", Group = "Mía" }, new LocalBase { Path = "suelta" } });
        Assert.Equal(new[] { "shared", "local" }, shared[0].Bases);
        Assert.Equal("Mía", BaseGrouping.Of(shared, "local2")!.Name);
        Assert.Null(BaseGrouping.Of(shared, "suelta"));
    }

    [Fact]
    public void TheGroupOfALocalBaseIsInMachineJsonAndIsNotADifferenceForTheServer()
    {
        var data = Path.Combine(_dir, "data");
        new MachineSettings { LocalBases = { new LocalBase { Path = "x", Group = "Mía" }, new LocalBase { Path = "y" } } }.Save(data);
        Assert.Equal("Mía", MachineSettings.Load(data).LocalBases[0].Group);
        Assert.False(JsonNode.Parse(File.ReadAllText(MachineSettings.PathIn(data)))!["LocalBases"]![1]!.AsObject().ContainsKey("Group"));
    }

    [Fact]
    public void ANewBaseNeverTakesTheNameOfAnother()
    {
        Assert.Equal("Comics", BaseGrouping.FreeName("Comics", "Referencia", new[] { "Libros" }));
        Assert.Equal("Referencia - Libros", BaseGrouping.FreeName("Libros", "Referencia", new[] { "libros" }));
        Assert.Equal("Referencia - Libros (2)", BaseGrouping.FreeName("Libros", "Referencia", new[] { "Libros", "Referencia - Libros" }));
    }

    [Fact]
    public void TheSubfoldersOfferedSkipTheHiddenOnesAndCountLooseFiles()
    {
        foreach (var name in new[] { "Verne", "Comics", ".git", "@eaDir", "#recycle" }) Directory.CreateDirectory(In("Referencia", name));
        File.WriteAllText(In("Referencia", "suelto.txt"), "x");
        File.WriteAllText(In("Referencia", ".DS_Store"), "x");
        var (folders, loose) = BaseGrouping.Subfolders(In("Referencia"), new[] { In("Referencia"), In("Referencia", "Verne") });
        Assert.Equal(new[] { "Comics", "Verne" }, folders.Select(f => f.Name));
        Assert.Equal(new[] { false, true }, folders.Select(f => f.IsBase));
        Assert.Equal(1, loose);
    }
}
