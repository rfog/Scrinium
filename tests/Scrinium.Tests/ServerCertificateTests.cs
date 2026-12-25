using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Scrinium.Core.Platform;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>The HTTPS certificates of the server: signed by its authority, short enough for Apple devices, renewed with the same authority and made from an imported one.</summary>
[Collection("server")]
public sealed class ServerCertificateTests : IDisposable
{
    readonly string _dir = Path.Combine(AppContext.BaseDirectory, "tmp-cert-" + Guid.NewGuid().ToString("N"));

    public ServerCertificateTests()
    {
        Directory.CreateDirectory(_dir);
        PlatformServices.Paths = new ServerPaths(_dir);
        PlatformServices.Secrets = new FileSecretStore(_dir);
        Environment.SetEnvironmentVariable("SCRINIUM_PFX_PASSWORD", null);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static X509Certificate2 Server(string dir) =>
        X509CertificateLoader.LoadPkcs12FromFile(ServerCertificates.ServerPfx(dir), PlatformServices.Secrets.Get("server-pfx-password"));

    static bool Trusts(X509Certificate2 root, X509Certificate2 server)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(server);
    }

    [Fact]
    public void ANewAuthoritySignsAServerCertificateForTheNamesAndKeepsItUnderAppleLimit()
    {
        ServerCertificates.CreateCa(_dir);
        var names = ServerCertificates.Issue(_dir, new[] { "10.8.0.5", "scrinium.vpn" });
        Assert.Contains("10.8.0.5", names);
        Assert.Contains("scrinium.vpn", names);

        using var server = Server(_dir);
        using var root = X509CertificateLoader.LoadCertificateFromFile(ServerCertificates.CaCer(_dir));
        Assert.True(Trusts(root, server));
        Assert.False(File.ReadAllBytes(ServerCertificates.CaCer(_dir)).Length == 0);
        Assert.True((server.NotAfter - server.NotBefore).TotalDays < 825);
        var alternative = server.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        Assert.Contains("10.8.0.5", alternative.EnumerateIPAddresses().Select(a => a.ToString()));
        Assert.Contains("scrinium.vpn", alternative.EnumerateDnsNames());
        Assert.True(File.Exists(ServerCertificates.CaPfx(_dir)));
    }

    [Fact]
    public void ImportingTheAuthorityOfAnAppKeepsTheOneTheDevicesTrust()
    {
        // The authority an app exported: made elsewhere, with its own password
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Autoridad de la aplicación", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var exported = Path.Combine(_dir, "exportada.pfx");
        File.WriteAllBytes(exported, ca.Export(X509ContentType.Pfx, "clave-de-la-ca"));

        Assert.Throws<InvalidOperationException>(() => ServerCertificates.ImportCa(_dir, exported, "otra"));
        ServerCertificates.ImportCa(_dir, exported, "clave-de-la-ca");
        ServerCertificates.Issue(_dir, null);

        using var root = X509CertificateLoader.LoadCertificateFromFile(ServerCertificates.CaCer(_dir));
        Assert.Equal(ca.Thumbprint, root.Thumbprint); // the same authority: nothing to install again
        using var server = Server(_dir);
        Assert.True(Trusts(root, server));
    }

    [Fact]
    public void RenewalKeepsTheNamesAndTheAuthorityAndOnlyHappensWhenNeeded()
    {
        ServerCertificates.CreateCa(_dir);
        ServerCertificates.Issue(_dir, new[] { "vpn.casa" });
        Assert.Null(ServerCertificates.RenewIfNeeded(_dir)); // nothing to do yet

        // A name is missing → renewed, and what was covered stays
        File.WriteAllText(Path.Combine(_dir, "server-names.txt"), "vpn.casa");
        var reason = ServerCertificates.RenewIfNeeded(_dir);
        Assert.NotNull(reason);
        using var server = Server(_dir);
        using var root = X509CertificateLoader.LoadCertificateFromFile(ServerCertificates.CaCer(_dir));
        Assert.True(Trusts(root, server));
        Assert.Contains("vpn.casa", server.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single().EnumerateDnsNames());
    }

    [Theory]
    [InlineData("10.0.0.2,scrinium.vpn;otro", true)]
    [InlineData("nombre con \" comilla", false)]
    [InlineData("-malo", false)]
    public void NamesAreChecked(string text, bool valid)
    {
        var names = ServerCertificates.ParseNames(text, out var problem);
        Assert.Equal(valid, names != null);
        if (!valid) Assert.NotNull(problem);
    }
}
