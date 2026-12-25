using System.Text.Json;
using System.Text.Json.Nodes;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

[Collection("server")]
public sealed class ServerConfigTests : IDisposable
{
    readonly string _data = Path.Combine(AppContext.BaseDirectory, "tmp-serverconfig-" + Guid.NewGuid().ToString("N"));

    public ServerConfigTests()
    {
        Directory.CreateDirectory(_data);
        PlatformServices.Paths = new ServerPaths(_data);
        PlatformServices.Log = new ServerLog(_data, false);
    }

    public void Dispose() { try { Directory.Delete(_data, true); } catch { } }

    static ServerConfigSource App() => new ServerConfigSource
    {
        InboxFolder = @"D:\Nube\ScriniumInbox",
        IndexFolder = @"C:\Users\x\AppData\Local\Scrinium\Indexes",
        SharedFolder = @"D:\Nube\Compartida",
        Roots = new Dictionary<string, string> { ["nube"] = @"D:\Nube" },
        Ai = new AiSettings { Provider = "Gemini", GeminiModel = "gemini-2.5-pro" },
        ToolsFolder = @"C:\Users\x\AppData\Local\Scrinium\tools",
    };

    const string OldServer = """
        {
          "InboxFolder": "D:\\Nube\\Inbox viejo",
          "IndexFolder": "C:\\Users\\x\\AppData\\Local\\Scrinium\\Indexes",
          "IndexReadOnly": true,
          "Calibre": "C:\\Calibre\\ebook-convert.exe",
          "Web": { "Enabled": true, "Lan": true, "Port": 8787, "Https": true, "MaxUploadMB": 900, "PasswordHash": "abc", "PublishedIndexes": ["Docs"], "Futuro": 1 },
          "Bases": ["D:\\Nube\\Vieja"],
          "Ai": { "Provider": "LmStudio", "LmStudioUrl": "http://mac:1234/v1" }
        }
        """;

    static JsonObject Server() => (JsonObject)JsonNode.Parse(OldServer);

    [Fact]
    public void MarkdownStyleIsCopiedAndShownWithoutItsText()
    {
        var source = App();
        source.MarkdownCss = "body { color: red }";
        var result = ServerConfig.Apply(Server(), source);
        Assert.Equal("body { color: red }", (string)result["MarkdownCss"]);

        var change = Assert.Single(ServerConfig.Differences(Server(), source), c => c.Label == "Estilo de los Markdown");
        Assert.Equal("el de serie", change.From);
        Assert.Equal("el de la aplicación", change.To);
        Assert.DoesNotContain(ServerConfig.Differences(result, source), c => c.Label == "Estilo de los Markdown");

        // Back to the built-in one: the server's copy goes
        source.MarkdownCss = "";
        Assert.Null(ServerConfig.Apply(result, source)["MarkdownCss"]);
    }

    [Fact]
    public void StyleSheetsAreCopiedOnlyWhenTheyDiffer()
    {
        var sheets = new Dictionary<string, string> { ["default.css"] = "body { color: red }\n", ["mio.css"] = "p { margin: 0 }", [@"..\fuera.css"] = "x", ["nota.txt"] = "x" };
        Assert.Equal(new[] { "Estilo default.css", "Estilo mio.css" }, ServerStyles.Differences(_data, sheets).Select(c => c.Label));
        Assert.Equal(2, ServerStyles.Copy(_data, sheets));
        Assert.Equal("body { color: red }\n", File.ReadAllText(Path.Combine(_data, "css", "default.css")));
        Assert.False(File.Exists(Path.Combine(_data, "fuera.css")));
        Assert.False(File.Exists(Path.Combine(_data, "css", "nota.txt")));
        Assert.Empty(ServerStyles.Differences(_data, sheets));

        // Other line endings are the same sheet; other text is not, and one the app no longer has stays
        File.WriteAllText(Path.Combine(_data, "css", "default.css"), "body { color: red }\r\n");
        File.WriteAllText(Path.Combine(_data, "css", "viejo.css"), "a {}");
        Assert.Empty(ServerStyles.Differences(_data, sheets));
        sheets["mio.css"] = "p { margin: 1em }";
        Assert.Equal("otro", Assert.Single(ServerStyles.Differences(_data, sheets)).From);
        Assert.Equal(1, ServerStyles.Copy(_data, sheets));
        Assert.Equal("p { margin: 1em }", File.ReadAllText(Path.Combine(_data, "css", "mio.css")));
        Assert.True(File.Exists(Path.Combine(_data, "css", "viejo.css")));
    }

    [Fact]
    public void CopyReplacesWhatComesFromTheAppAndKeepsTheRest()
    {
        var result = ServerConfig.Apply(Server(), App());

        Assert.Equal(@"D:\Nube\ScriniumInbox", (string)result["InboxFolder"]);
        Assert.Equal("Gemini", (string)result["Ai"]["Provider"]);
        Assert.Equal(@"D:\Nube", (string)result["Roots"]["nube"]);
        // Only the server's: its own keys, and the web block with what the tab does not show
        Assert.Equal(@"C:\Calibre\ebook-convert.exe", (string)result["Calibre"]);
        Assert.Equal(900, (int)result["Web"]["MaxUploadMB"]);
        Assert.Equal("abc", (string)result["Web"]["PasswordHash"]);
        Assert.Equal(1, (int)result["Web"]["Futuro"]);
        // With a shared profile the bases come from there: an old list must not linger
        Assert.Null(result["Bases"]);
        // Nobody is at the server to answer the question before the fallback
        Assert.False((bool)result["Ai"]["AskBeforeFallback"]);
    }

    [Fact]
    public void WithoutASharedProfileTheBasesAreCopied()
    {
        var app = App();
        app.SharedFolder = "";
        app.Bases = new List<string> { @"D:\Nube\Docs" };
        var result = ServerConfig.Apply(Server(), app);
        Assert.Equal(@"D:\Nube\Docs", (string)result["Bases"][0]);
        Assert.Null(result["SharedFolder"]);
    }

    [Fact]
    public void DifferencesNameTheInboxAndDisappearAfterCopying()
    {
        var changes = ServerConfig.Differences(Server(), App());
        var inbox = Assert.Single(changes, c => c.Label == "Inbox");
        Assert.Equal(@"D:\Nube\Inbox viejo", inbox.From);
        Assert.Equal(@"D:\Nube\ScriniumInbox", inbox.To);
        Assert.Contains(changes, c => c.Label == "IA: proveedor" && c.From == "LmStudio" && c.To == "Gemini");
        Assert.DoesNotContain(changes, c => c.Label == "Carpeta de índices");

        var copied = ServerConfig.Apply(Server(), App());
        Assert.Empty(ServerConfig.Differences(copied, App()));
        // Written and read back, the way the service will read it
        ServerConfig.Write(_data, copied);
        Assert.Empty(ServerConfig.Differences(ServerConfig.Read(_data), App()));
        var machine = MachineSettings.Load(_data);
        Assert.Null(machine.LoadError);
        Assert.Equal(@"D:\Nube\Compartida", machine.SharedFolder);
    }

    [Fact]
    public void PathsDifferingOnlyInCaseOrFinalBarAreTheSame()
    {
        var app = App();
        var server = ServerConfig.Apply(Server(), app);
        server["InboxFolder"] = @"d:\nube\scriniuminbox\";
        Assert.DoesNotContain(ServerConfig.Differences(server, app), c => c.Label == "Inbox");
    }

    [Fact]
    public void AFileWithoutAiCountsAsADifference()
    {
        var server = Server();
        server.Remove("Ai");
        Assert.Contains(ServerConfig.Differences(server, App()), c => c.Label == "IA");
    }

    [Fact]
    public void TheWebTabOnlyTouchesItsFields()
    {
        var server = Server();
        ServerConfig.SetWeb(server, new WebSettings { Port = 9000, Lan = false, AllowInbox = true, PublishedIndexes = new List<string> { "A", "B" } });
        var web = ServerConfig.ReadWeb(server);
        Assert.Equal(9000, web.Port);
        Assert.False(web.Lan);
        Assert.True(web.AllowInbox);
        Assert.Equal(new[] { "A", "B" }, web.PublishedIndexes);
        Assert.Equal(900, web.MaxUploadMB);
        Assert.Equal("abc", web.PasswordHash);
    }

    [Fact]
    public void WritingKeepsThePreviousVersionBeside()
    {
        File.WriteAllText(MachineSettings.PathIn(_data), OldServer);
        ServerConfig.Write(_data, ServerConfig.Apply(Server(), App()));
        Assert.Contains("Inbox viejo", File.ReadAllText(MachineSettings.PathIn(_data) + ".anterior"));
        Assert.Contains("ScriniumInbox", File.ReadAllText(MachineSettings.PathIn(_data)));
        Assert.Empty(Directory.GetFiles(_data, "*.tmp"));
    }

    void Ask() => File.WriteAllText(ServerRestart.RequestPath(_data), "");

    [Fact]
    public void WithoutARequestThereIsNothingToDo() => Assert.False(ServerRestart.TakeRequest(_data));

    [Fact]
    public void ARequestWithGoodSettingsIsTakenOnce()
    {
        File.WriteAllText(MachineSettings.PathIn(_data), OldServer.Replace("\"Https\": true", "\"Https\": false"));
        Ask();
        Assert.True(ServerRestart.TakeRequest(_data));
        Assert.False(File.Exists(ServerRestart.RequestPath(_data)));
        Assert.False(ServerRestart.TakeRequest(_data));
    }

    [Theory]
    [InlineData("{ esto no es json", "machine.json no se puede leer")]
    [InlineData("{ \"Web\": { \"Port\": 70000 } }", "puerto")]
    [InlineData("{ \"Web\": { \"Https\": true } }", "certificado")]
    public void BadSettingsAreRefusedAndTheServiceKeepsRunning(string machine, string reason)
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        new ServerStatus { StartedUtc = before, Pid = 123 }.Write(_data);
        File.WriteAllText(MachineSettings.PathIn(_data), machine);
        Ask();

        Assert.False(ServerRestart.TakeRequest(_data));

        Assert.False(File.Exists(ServerRestart.RequestPath(_data)));
        var status = ServerStatus.Read(_data);
        Assert.Contains(reason, status.RestartRefused);
        Assert.True(status.RestartRefusedUtc > before);
        Assert.Equal(before, status.StartedUtc); // what it says about the running server stays
        Assert.Equal(123, status.Pid);
    }

    [Fact]
    public void StartingLeavesTheStatusAndDropsAnOldRequest()
    {
        Ask();
        var before = DateTime.UtcNow.AddSeconds(-1);
        ServerRestart.Started(_data, new WebSettings { Https = true }, 8787, true);
        Assert.False(File.Exists(ServerRestart.RequestPath(_data)));
        var status = ServerStatus.Read(_data);
        Assert.True(status.StartedUtc > before);
        Assert.Equal(Environment.ProcessId, status.Pid);
        Assert.Equal(8787, status.Port);
        Assert.True(status.Https);
        Assert.True(status.Lan);
        Assert.False(status.RunsAsService);
    }

    [Fact]
    public void AServerReadsTheToolsFolderOfTheAppWhenTheProfileHasNone()
    {
        File.WriteAllText(MachineSettings.PathIn(_data), JsonSerializer.Serialize(new { ToolsFolder = @"C:\Herramientas" }));
        Assert.Equal(@"C:\Herramientas", new ServerContext(_data).Audio().ToolsFolder);
    }

    [Fact]
    public async Task SavingAPdfWaitsForWhoeverHoldsTheFile()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file does not stop a rename, so there is nothing to wait for

        var target = Path.Combine(_data, "doc.pdf");
        var source = Path.Combine(_data, "~nuevo.tmp");
        File.WriteAllText(target, "viejo");
        File.WriteAllText(source, "nuevo");

        var holder = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read); // like a sync client reading it, without letting it be deleted
        Assert.ThrowsAny<IOException>(() => File.Replace(source, target, null, true));
        var saving = ServerBackend.ReplaceWhenFreeAsync(source, target, TimeSpan.FromSeconds(15));
        await Task.Delay(400);
        Assert.False(saving.IsCompleted);
        holder.Dispose();
        await saving;
        Assert.Equal("nuevo", File.ReadAllText(target));

        // A file that never comes free still reports it, so the person is told
        File.WriteAllText(source, "otro");
        using var stuck = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        await Assert.ThrowsAnyAsync<IOException>(() => ServerBackend.ReplaceWhenFreeAsync(source, target, TimeSpan.FromMilliseconds(300)));
    }
}
