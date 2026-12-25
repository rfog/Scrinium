using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Scrinium.Core.Platform;

namespace Scrinium.Server;

/// <summary>
/// HTTPS for the server with its own certificate authority and no outside service, as the apps do: the devices install the authority's public certificate once
/// (<c>ca.cer</c>) and the server certificate (<c>server.pfx</c>) is signed by it. iOS, iPadOS and macOS refuse server certificates valid for more than 825 days, so
/// the server one lasts <see cref="ServerDays"/> and is issued again by <see cref="RenewIfNeeded"/> (when it is about to end or a name is missing) with the kept authority
/// (<c>ca.pfx</c>, its password in the secret «server-ca-password»); the devices need nothing. The authority can be made new (the devices install it again) or imported from
/// the PFX that an app exported, to keep the one the devices already trust.
/// </summary>
static class ServerCertificates
{
    public const int ServerDays = 820;
    public const int CaYears = 10;
    public const int RenewDaysBefore = 60;
    const string CaPasswordSecret = "server-ca-password", PfxPasswordSecret = "server-pfx-password";

    public static string ServerPfx(string dataDir) => Path.Combine(dataDir, "server.pfx");
    public static string CaPfx(string dataDir) => Path.Combine(dataDir, "ca.pfx");
    public static string CaCer(string dataDir) => Path.Combine(dataDir, "ca.cer");
    static string NamesFile(string dataDir) => Path.Combine(dataDir, "server-names.txt");

    /// <summary>The name of this computer, «localhost» and every IPv4 address it has now.</summary>
    public static List<string> DefaultNames()
    {
        var names = new List<string> { Environment.MachineName, "localhost", "127.0.0.1" };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var text = address.Address.ToString();
                    if (!text.StartsWith("169.254.")) names.Add(text);
                }
            }
        }
        catch (Exception ex) { PlatformServices.Log.Warn("Certificado: no se pudieron leer las direcciones de red: " + ex.Message); }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Splits what the user typed (commas, semicolons or spaces) into valid names or addresses; null when something is not valid.</summary>
    public static List<string> ParseNames(string text, out string problem)
    {
        problem = null;
        var result = new List<string>();
        foreach (var item in (text ?? "").Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (IPAddress.TryParse(item, out _) || System.Text.RegularExpressions.Regex.IsMatch(item, @"^[A-Za-z0-9]([A-Za-z0-9.\-]{0,251}[A-Za-z0-9])?$")) result.Add(item);
            else { problem = "«" + item + "» no es un nombre ni una dirección IP válidos."; return null; }
        }
        return result;
    }

    public static bool HasCa(string dataDir) => File.Exists(CaPfx(dataDir)) && !string.IsNullOrEmpty(PlatformServices.Secrets.Get(CaPasswordSecret));

    /// <summary>Makes a new authority and keeps it. The devices have to install its <c>ca.cer</c>: an old authority stops being of any use.</summary>
    public static void CreateCa(string dataDir)
    {
        var now = DateTimeOffset.UtcNow;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Scrinium (autoridad local de " + Environment.MachineName + ")", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true)); // can sign certificates, but not other authorities
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var ca = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(CaYears));
        Keep(dataDir, ca);
    }

    /// <summary>Keeps the authority of an app's export (a PFX with its key and password), so the devices that trust it go on doing so.</summary>
    public static void ImportCa(string dataDir, string pfxFile, string password)
    {
        X509Certificate2 ca;
        try { ca = X509CertificateLoader.LoadPkcs12FromFile(pfxFile, password, X509KeyStorageFlags.Exportable); }
        catch (CryptographicException ex) { throw new InvalidOperationException("No se pudo abrir la autoridad (¿contraseña incorrecta?): " + ex.Message); }
        using (ca)
        {
            if (!ca.HasPrivateKey) throw new InvalidOperationException("El fichero no lleva la clave privada de la autoridad: sin ella no se pueden firmar certificados.");
            var basic = ca.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
            if (basic == null || !basic.CertificateAuthority) throw new InvalidOperationException("Ese certificado no es una autoridad (no puede firmar otros).");
            if (ca.NotAfter < DateTime.Now.AddDays(1)) throw new InvalidOperationException("La autoridad ha caducado el " + ca.NotAfter.ToString("dd/MM/yyyy") + ".");
            Keep(dataDir, ca);
        }
    }

    static void Keep(string dataDir, X509Certificate2 ca)
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        PlatformServices.Secrets.Set(CaPasswordSecret, password);
        WritePrivate(CaPfx(dataDir), ca.Export(X509ContentType.Pfx, password));
        File.WriteAllBytes(CaCer(dataDir), ca.Export(X509ContentType.Cert)); // public part only: what the devices install
    }

    static void WritePrivate(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    static X509Certificate2 LoadCa(string dataDir)
    {
        var password = PlatformServices.Secrets.Get(CaPasswordSecret);
        if (!File.Exists(CaPfx(dataDir)) || string.IsNullOrEmpty(password)) return null;
        return X509CertificateLoader.LoadPkcs12FromFile(CaPfx(dataDir), password, X509KeyStorageFlags.Exportable);
    }

    static List<string> CoveredNames(string dataDir) =>
        File.Exists(NamesFile(dataDir)) ? File.ReadAllText(NamesFile(dataDir)).Split('\n').Select(n => n.Trim()).Where(n => n.Length > 0).ToList() : new List<string>();

    /// <summary>The password of server.pfx: the environment's (SCRINIUM_PFX_PASSWORD), else the secret (made when there is none).</summary>
    static string ServerPassword()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("SCRINIUM_PFX_PASSWORD");
        if (!string.IsNullOrEmpty(fromEnvironment)) return fromEnvironment;
        var stored = PlatformServices.Secrets.Get(PfxPasswordSecret);
        if (!string.IsNullOrEmpty(stored)) return stored;
        stored = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        PlatformServices.Secrets.Set(PfxPasswordSecret, stored);
        return stored;
    }

    /// <summary>
    /// Issues the server certificate, valid for the default names, those already covered (never dropped) and <paramref name="extra"/>. Returns the names it covers.
    /// </summary>
    public static List<string> Issue(string dataDir, IEnumerable<string> extra)
    {
        using var ca = LoadCa(dataDir) ?? throw new InvalidOperationException("No hay autoridad guardada: usa --ca FICHERO.pfx o --new-ca.");
        var names = DefaultNames().Concat(CoveredNames(dataDir)).Concat(extra ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddDays(ServerDays);
        if (notAfter > ca.NotAfter) notAfter = ca.NotAfter; // a certificate cannot outlive its issuer

        using var serverKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=Scrinium (" + Environment.MachineName + ")", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // server authentication
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var caIdentifier = ca.Extensions.OfType<X509SubjectKeyIdentifierExtension>().First().SubjectKeyIdentifier;
        request.CertificateExtensions.Add(AuthorityKeyIdentifier(caIdentifier));

        var alternative = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
        {
            if (IPAddress.TryParse(name, out var ip)) alternative.AddIpAddress(ip); else alternative.AddDnsName(name);
        }
        request.CertificateExtensions.Add(alternative.Build());

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F; // a positive number
        using var signed = request.Create(ca, notBefore, notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(serverKey);
        WritePrivate(ServerPfx(dataDir), withKey.Export(X509ContentType.Pfx, ServerPassword()));
        File.WriteAllText(NamesFile(dataDir), string.Join("\n", names), new UTF8Encoding(false));
        return names;
    }

    /// <summary>
    /// Issues the server certificate again when it ends within <see cref="RenewDaysBefore"/> days or does not cover a current name or address of this computer.
    /// Returns why it was renewed, or null (nothing to do, or no authority kept).
    /// </summary>
    public static string RenewIfNeeded(string dataDir, IEnumerable<string> extra = null)
    {
        if (!HasCa(dataDir) || !File.Exists(ServerPfx(dataDir))) return null;
        DateTime ends;
        try { using var server = X509CertificateLoader.LoadPkcs12FromFile(ServerPfx(dataDir), ServerPassword()); ends = server.NotAfter; }
        catch (CryptographicException) { ends = DateTime.MinValue; }
        var covered = CoveredNames(dataDir);
        var missing = DefaultNames().Concat(extra ?? Enumerable.Empty<string>()).Where(n => !covered.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        string reason = null;
        if (ends < DateTime.Now.AddDays(RenewDaysBefore)) reason = "caducaba el " + ends.ToString("dd/MM/yyyy");
        else if (missing.Count > 0) reason = "faltaba " + string.Join(", ", missing);
        if (reason == null) return null;
        Issue(dataDir, extra);
        PlatformServices.Log.Info("Certificado del servidor renovado (" + reason + "); los dispositivos no tienen que hacer nada");
        return reason;
    }

    static X509Extension AuthorityKeyIdentifier(string subjectKeyIdentifierHex)
    {
        var id = Convert.FromHexString(subjectKeyIdentifierHex);
        var value = new byte[4 + id.Length]; // SEQUENCE { [0] keyIdentifier }
        value[0] = 0x30;
        value[1] = (byte)(2 + id.Length);
        value[2] = 0x80;
        value[3] = (byte)id.Length;
        Array.Copy(id, 0, value, 4, id.Length);
        return new X509Extension(new Oid("2.5.29.35"), value, false);
    }
}
