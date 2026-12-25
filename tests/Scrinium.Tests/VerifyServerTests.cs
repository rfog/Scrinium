using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Remote;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Tests;

/// <summary>«Verificar ficheros» of two computers with a synced disk each: the one of the server rules, and the other one asks it.</summary>
[Collection("server")]
public sealed class VerifyServerTests : IDisposable
{
    const string Password = "una contraseña larga";
    static readonly DateTime Day = new(2026, 5, 4, 10, 0, 0, DateTimeKind.Utc);

    readonly string _root = Path.Combine(Path.GetTempPath(), "scrinium-master-" + Guid.NewGuid().ToString("N"));
    readonly string _app, _windows, _mac;
    readonly Dictionary<string, string> _macRoots;
    readonly int _port;
    WebServer _web;

    public VerifyServerTests()
    {
        _app = Directory.CreateDirectory(Path.Combine(_root, "app")).FullName;
        _windows = Directory.CreateDirectory(Path.Combine(_root, "windows")).FullName;
        _mac = Directory.CreateDirectory(Path.Combine(_root, "mac")).FullName;
        foreach (var disk in new[] { _windows, _mac }) foreach (var folder in new[] { "Docs", "Entrada" }) Directory.CreateDirectory(Path.Combine(disk, folder));
        // The Mac always has an alias of its own for the Inbox
        _macRoots = new Dictionary<string, string> { ["nube"] = _mac, ["Inbox"] = Path.Combine(_mac, "Entrada") };
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
    }

    public void Dispose() { _web?.Dispose(); try { Directory.Delete(_root, true); } catch (IOException) { } }

    void Serve(bool knowsFolder = true, System.Security.Cryptography.X509Certificates.X509Certificate2 certificate = null)
    {
        var data = Directory.CreateDirectory(Path.Combine(_root, "server")).FullName;
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            InboxFolder = Path.Combine(_windows, "Entrada"),
            Bases = new[] { "{nube}/Docs" },
            Roots = new { nube = _windows },
            VerifyFolder = knowsFolder ? Path.Combine(_app, "verify") : "",
            Web = new { Enabled = true },
        }));
        var context = new ServerContext(data);
        File.WriteAllText(context.PasswordFile, PasswordHasher.Hash(Password));
        _web = new WebServer(new ServerBackend(context, null));
        _web.Start(false, _port, certificate);
        // From here on, what is verified is done by the apps. The state of each base goes by its path, so both computers can share the folder
        PlatformServices.Paths = new ServerPaths(_app);
    }

    VerifyServer Ask(string password = Password) => new("http://127.0.0.1:" + _port + "/lector", password);

    static string Write(string disk, string relative, string text, int hours = 0)
    {
        var path = Path.Combine(disk, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, Day.AddHours(hours));
        return path;
    }

    void Both(string relative, string text, int hours = 0) { Write(_windows, relative, text, hours); Write(_mac, relative, text, hours); }

    static VerifyResult Verify(string disk, string folder = "Docs") => FileVerifier.Verify(folder, Path.Combine(disk, folder), null!, default);

    async Task<Dictionary<string, MasterAnswer>> Check(VerifyServer server, string folder = "Docs") =>
        (await server.CheckAsync(Path.Combine(_mac, folder), _macRoots, Verify(_mac, folder).Changes.Select(c => c.Observed), default)).ToDictionary(a => a.Key.Replace('\\', '/'), a => a.Value);

    [Fact]
    public async Task TheOtherComputerLearnsWhatWindowsAcceptedHasOrLacks()
    {
        foreach (var name in new[] { "igual.txt", "borrado.txt", "borrado sin aceptar.txt", "solo en el mac.txt" }) Both("Docs/" + name, "x");
        Serve();
        Verify(_windows);
        Verify(_mac);

        // Accepted in Windows
        Both("Docs/a/nuevo.txt", "nuevo");
        Both("Docs/igual.txt", "otro texto", 1);
        File.Delete(Path.Combine(_windows, "Docs/borrado.txt"));
        File.Delete(Path.Combine(_mac, "Docs/borrado.txt"));
        FileVerifier.Accept(Path.Combine(_windows, "Docs"), Verify(_windows).Changes);
        // Not accepted, the same on both
        Both("Docs/sin aceptar.txt", "y");
        File.Delete(Path.Combine(_windows, "Docs/borrado sin aceptar.txt"));
        File.Delete(Path.Combine(_mac, "Docs/borrado sin aceptar.txt"));
        // Still syncing: different, missing here, missing there
        Write(_windows, "Docs/a medias.txt", "corto");
        Write(_mac, "Docs/a medias.txt", "bastante más largo");
        Write(_mac, "Docs/no ha llegado.txt", "z");
        File.Delete(Path.Combine(_mac, "Docs/solo en el mac.txt"));

        using var server = Ask();
        var answers = await Check(server);
        Assert.Null(server.Problem);
        Assert.Equal(new Dictionary<string, MasterAnswer>
        {
            ["a/nuevo.txt"] = MasterAnswer.Accepted, ["igual.txt"] = MasterAnswer.Accepted, ["borrado.txt"] = MasterAnswer.Accepted,
            ["sin aceptar.txt"] = MasterAnswer.Same, ["borrado sin aceptar.txt"] = MasterAnswer.Same,
            ["a medias.txt"] = MasterAnswer.Different, ["no ha llegado.txt"] = MasterAnswer.Different, ["solo en el mac.txt"] = MasterAnswer.Different,
        }.OrderBy(p => p.Key), answers.OrderBy(p => p.Key));
    }

    [Fact]
    public async Task WhatIsAcceptedOnOneIsAcceptedOnAll()
    {
        Both("Docs/de antes.txt", "x");
        Both("Docs/se borra.txt", "x");
        Serve();
        Verify(_windows);
        Verify(_mac);
        Both("Docs/Año/canción.txt", "x");
        Both("Docs/de antes.txt", "xx", 1);
        File.Delete(Path.Combine(_windows, "Docs/se borra.txt"));
        File.Delete(Path.Combine(_mac, "Docs/se borra.txt"));
        Write(_mac, "Docs/distinto.txt", "x");
        Write(_windows, "Docs/distinto.txt", "xyz");

        using var server = Ask();
        var changes = Verify(_mac).Changes.Select(c => c.Observed).ToList();
        // As macOS gives the names, with the accents apart
        changes = changes.Select(c => c with { Relative = c.Relative.Normalize(NormalizationForm.FormD) }).ToList();
        await server.AcceptAsync(Path.Combine(_mac, "Docs"), _macRoots, changes, default);

        Assert.Null(server.Problem);
        Assert.Equal("distinto.txt", Assert.Single(Verify(_windows).Changes).Relative);
        Assert.Equal(MasterAnswer.Accepted, (await Check(server))["de antes.txt"]);
    }

    [Fact]
    public async Task TheInboxIsTheSameWithTheAliasOfTheMac()
    {
        Serve();
        Verify(_windows, "Entrada");
        Verify(_mac, "Entrada");
        Both("Entrada/llegado.txt", "x");
        using var server = Ask();
        Assert.Equal(MasterAnswer.Same, (await Check(server, "Entrada"))["llegado.txt"]);
    }

    [Fact]
    public async Task NothingIsAnsweredAboutWhatIsNotABaseOfWindows()
    {
        Both("Docs/x.txt", "x");
        Write(_windows, "Secreto/clave.txt", "x");
        Serve();
        Verify(_windows);
        var clave = new ObservedChange("clave.txt", false, 1, Day.Ticks);
        using var server = Ask();

        Assert.Empty(await server.CheckAsync(Path.Combine(_mac, "Secreto"), _macRoots, [clave], default));
        Assert.Empty(await server.CheckAsync(Path.Combine(_mac, "Docs"), _macRoots, [clave with { Relative = "../Secreto/clave.txt" }, clave with { Relative = Path.Combine(_windows, "Secreto", "clave.txt") }], default));
        // A hidden stream of the file in Windows; elsewhere it is a name like any other
        if (OperatingSystem.IsWindows()) Assert.Empty(await server.CheckAsync(Path.Combine(_mac, "Docs"), _macRoots, [clave with { Relative = "x.txt:oculto" }], default));
        Assert.Null(server.Problem);

        // The disk of Windows is away: its files are not deleted
        Directory.Move(Path.Combine(_windows, "Docs"), Path.Combine(_windows, "Otro"));
        Assert.Empty(await server.CheckAsync(Path.Combine(_mac, "Docs"), _macRoots, [new("x.txt", true, 0, Day.Ticks)], default));
    }

    [Fact]
    public async Task ABaseNeverVerifiedInWindowsIsComparedButNotAccepted()
    {
        Serve();
        Verify(_mac);
        Both("Docs/x.txt", "x");
        using var server = Ask();
        Assert.Equal(MasterAnswer.Same, (await Check(server))["x.txt"]);
        await server.AcceptAsync(Path.Combine(_mac, "Docs"), _macRoots, Verify(_mac).Changes.Select(c => c.Observed), default);
        // A state with only that file would report all the others as new
        Assert.True(Verify(_windows).BaselineCreated);
    }

    [Fact]
    public async Task WhatGoesWrongWithTheServerIsSaidAndNothingElse()
    {
        Both("Docs/x.txt", "x");
        var change = new[] { new ObservedChange("x.txt", false, 1, Day.Ticks) };
        async Task<string> Problem(VerifyServer server)
        {
            using (server)
            {
                Assert.Empty(await server.CheckAsync(Path.Combine(_mac, "Docs"), _macRoots, change, default));
                return server.Problem;
            }
        }
        Assert.Contains("no responde", await Problem(Ask()));
        Serve(knowsFolder: false);
        Assert.Contains("Contraseña incorrecta", await Problem(Ask("otra cosa cualquiera")));
        Assert.Contains("Copiar al servidor", await Problem(Ask()));
        using var test = Ask();
        Assert.Contains("Copiar al servidor", await test.TestAsync(default));
        // Without a session nothing is answered
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("X-Anaquel", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("http://127.0.0.1:" + _port + VerifyMessage.CheckPath, new StringContent("{}"))).StatusCode);
    }

    [Fact]
    public async Task ACertificateNobodyTrustsIsNotUsed()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        using var own = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        Serve(certificate: System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(own.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null));
        using var server = new VerifyServer("localhost:" + _port, Password);
        Assert.Contains("/ca.cer", await server.TestAsync(default));
    }

    [Fact]
    public async Task ManyChangesGoInSeveralRequests()
    {
        Serve();
        Verify(_windows);
        var many = Enumerable.Range(0, VerifyMessage.MaxItems * 2 + 5).Select(i => new ObservedChange("carpeta con un nombre largo/ñandú " + i + ".txt", true, 0, 0)).ToList();
        using var server = Ask();
        var answers = await server.CheckAsync(Path.Combine(_mac, "Docs"), _macRoots, many, default);
        Assert.Null(server.Problem);
        Assert.Equal(many.Count, answers.Count(a => a.Value == MasterAnswer.Accepted));
    }

    [Theory]
    [InlineData("mi-servidor:8787", "https://mi-servidor:8787")]
    [InlineData("https://mi-servidor:8787/lector", "https://mi-servidor:8787")]
    [InlineData("http://10.0.0.2:80/", "http://10.0.0.2")]
    [InlineData("", null)]
    [InlineData("ftp://x", null)]
    public void TheAddressOfTheReaderIsEnough(string typed, string expected) => Assert.Equal(expected, VerifyServer.Origin(typed));
}
