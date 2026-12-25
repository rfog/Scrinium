using System.Text.Json.Nodes;
using Scrinium.Core;
using Xunit;

public sealed class SharedConfigTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-tests-" + Guid.NewGuid().ToString("N"));
    readonly MachineSettings _machine;

    public SharedConfigTests()
    {
        Directory.CreateDirectory(_dir);
        _machine = new MachineSettings
        {
            SharedFolder = Path.Combine(_dir, "shared"),
            Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Nube"] = Path.Combine(_dir, "nube") },
        };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    SharedSettings Sample()
    {
        var s = new SharedSettings
        {
            Bases = { Path.Combine(_dir, "nube", "Docs"), Path.Combine(_dir, "fuera") },
            CacheFolder = Path.Combine(_dir, "nube", "cache"),
        };
        s.Audio.ToolsFolder = "/mis/herramientas";
        s.Audio.InputFolder = Path.Combine(_dir, "nube", "audio");
        s.Rules.Items.Add(new AutoRule { Name = "r", Action = "Move", Destination = Path.Combine(_dir, "nube", "destino") });
        return s;
    }

    [Fact]
    public void ToPortableUsesAliasesAndDropsTheToolsFolder()
    {
        var portable = Sample().ToPortable(_machine.Roots);
        Assert.Equal("{Nube}/Docs", portable.Bases[0]);
        Assert.Equal(Path.Combine(_dir, "fuera"), portable.Bases[1]);
        Assert.Equal("{Nube}/cache", portable.CacheFolder);
        Assert.Equal("{Nube}/audio", portable.Audio.InputFolder);
        Assert.Equal("", portable.Audio.ToolsFolder);
        Assert.Equal("{Nube}/destino", portable.Rules.Items[0].Destination);
    }

    [Fact]
    public void ResolveIsTheInverseOfToPortable()
    {
        var original = Sample();
        var back = original.ToPortable(_machine.Roots).Resolve(_machine.Roots);
        Assert.Equal(original.Bases, back.Bases);
        Assert.Equal(original.CacheFolder, back.CacheFolder);
        Assert.Equal(original.Rules.Items[0].Destination, back.Rules.Items[0].Destination);
    }

    [Fact]
    public void WriteThenReadReturnsThisComputersPaths()
    {
        var store = new SharedConfigStore();
        Assert.True(store.Write(Sample(), _machine).Written);
        var read = store.Read(_machine);
        Assert.NotNull(read);
        Assert.Equal(Path.Combine(_dir, "nube", "Docs"), read.Bases[0]);
        Assert.Equal("{Nube}/Docs", JsonNode.Parse(File.ReadAllText(_machine.SharedFile))["Bases"][0].ToString());
    }

    [Fact]
    public void WritingTwiceWithoutChangesDoesNotRewriteTheFile()
    {
        var store = new SharedConfigStore();
        Assert.True(store.Write(Sample(), _machine).Written);
        var stamp = File.GetLastWriteTimeUtc(_machine.SharedFile);
        Assert.False(store.Write(Sample(), _machine).Written);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_machine.SharedFile));
    }

    [Fact]
    public void AChangeAnotherComputerMadeInTheFileSurvivesOurNextWrite()
    {
        var store = new SharedConfigStore();
        var mine = Sample();
        store.Write(mine, _machine);
        store.AccountFor(mine, _machine);

        // Another computer changes the feed profile and adds a key this version does not know
        var json = JsonNode.Parse(File.ReadAllText(_machine.SharedFile)).AsObject();
        json["FeedProfile"] = "Letter";
        json["ClaveDeOtraVersion"] = 42;
        File.WriteAllText(_machine.SharedFile, json.ToJsonString());

        // We change something else
        mine.SuggestFolders = false;
        Assert.True(store.Write(mine, _machine).Written);

        var after = JsonNode.Parse(File.ReadAllText(_machine.SharedFile)).AsObject();
        Assert.Equal("Letter", (string)after["FeedProfile"]);
        Assert.Equal(42, (int)after["ClaveDeOtraVersion"]);
        Assert.False((bool)after["SuggestFolders"]);
    }

    [Fact]
    public void ACorruptOrUnexpectedFileIsNeverReplaced()
    {
        var store = new SharedConfigStore();
        Directory.CreateDirectory(_machine.SharedFolder);

        File.WriteAllText(_machine.SharedFile, "{ esto no es json");
        Assert.Throws<InvalidDataException>(() => store.Write(Sample(), _machine));
        Assert.Equal("{ esto no es json", File.ReadAllText(_machine.SharedFile));

        File.WriteAllText(_machine.SharedFile, "[1,2,3]");
        Assert.Throws<InvalidDataException>(() => store.Write(Sample(), _machine));

        // A list where this version writes an object (Audio) is a file it does not understand
        File.WriteAllText(_machine.SharedFile, "{\"Version\":1,\"Audio\":[1]}");
        Assert.Throws<InvalidDataException>(() => store.Write(Sample(), _machine));
        Assert.Equal("{\"Version\":1,\"Audio\":[1]}", File.ReadAllText(_machine.SharedFile));
    }

    [Fact]
    public void WriteWithAnExplicitBaselineReportsWhenItKeptAnotherComputersValues()
    {
        var store = new SharedConfigStore();
        var mine = Sample();
        store.Write(mine, _machine);
        var baseline = SharedConfigStore.Snapshot(mine, _machine.Roots);

        var json = JsonNode.Parse(File.ReadAllText(_machine.SharedFile)).AsObject();
        json["FeedProfile"] = "Letter";
        File.WriteAllText(_machine.SharedFile, json.ToJsonString());

        mine.SuggestFolders = false;
        var result = store.Write(mine, _machine, baseline);
        Assert.True(result.Written);
        Assert.True(result.TookOthers);
        Assert.Contains("Letter", result.Text);
    }

    [Fact]
    public void WriteSuspendedNeverWrites()
    {
        var store = new SharedConfigStore { WriteSuspended = true };
        Assert.False(store.Write(Sample(), _machine).Written);
        Assert.False(File.Exists(_machine.SharedFile));
    }

    [Fact]
    public void MissingAliasesListsTheAliasesThisComputerLacks()
    {
        var store = new SharedConfigStore();
        var s = Sample();
        s.Bases.Add("{Otra}/x");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_machine.SharedFolder).FullName, SharedConfigStore.FileName),
            System.Text.Json.JsonSerializer.Serialize(s.ToPortable(_machine.Roots)));
        // The sample's own paths are aliased with Nube, which exists; {Otra} does not
        Assert.Equal(new[] { "Otra" }, store.MissingAliases(_machine));
    }

    [Fact]
    public void AComputerDoesNotRunTheInboxRulesUntilItIsChosen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "scrinium-machine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(MachineSettings.PathIn(dir), "{ \"SharedFolder\": \"x\" }");
            var machine = MachineSettings.Load(dir);
            Assert.False(machine.RunInboxRules);
            machine.RunInboxRules = true;
            machine.Save(dir);
            Assert.True(MachineSettings.Load(dir).RunInboxRules);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MachineSettingsKeepKeysOfOtherApps()
    {
        var m = new MachineSettings { SharedFolder = "x" };
        File.WriteAllText(MachineSettings.PathIn(_dir), "{\"SharedFolder\":\"x\",\"ToggleWindowHotKey\":\"Control+Option+Shift+W\"}");
        var loaded = MachineSettings.Load(_dir);
        loaded.Save(_dir);
        Assert.Contains("ToggleWindowHotKey", File.ReadAllText(MachineSettings.PathIn(_dir)));
    }
}
