using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Scrinium.Core.Platform;
using Scrinium.Remote;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>A session of the web outlives a restart of the service, and ends with a new password or on leaving.</summary>
[Collection("server")]
public sealed class WebSessionTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-sessions-" + Guid.NewGuid().ToString("N"));

    public WebSessionTests()
    {
        PlatformServices.Paths = new ServerPaths(Path.Combine(_root, "data"));
        PlatformServices.RecycleBin = new TrashFolder(Path.Combine(_root, "data"));
        PlatformServices.Secrets = new FileSecretStore(Path.Combine(_root, "data"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static async Task<bool> SignedInAsync(HttpClient client)
    {
        var json = await client.GetStringAsync("/api/session");
        return JsonDocument.Parse(json).RootElement.GetProperty("authenticated").GetBoolean();
    }

    [Fact]
    public async Task ASessionOutlivesARestartAndEndsWithANewPasswordOrOnLeaving()
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new { Web = new { Enabled = true, AllowInbox = true } }));
        var context = new ServerContext(data);
        Directory.CreateDirectory(context.InboxPath);
        File.WriteAllText(context.PasswordFile, PasswordHasher.Hash("una contraseña larga"));
        var sessions = Path.Combine(data, "web-sessions.json");
        var port = FreePort();

        WebServer Serve()
        {
            var server = new WebServer(new ServerBackend(context, null)) { SessionFile = sessions };
            server.Start(false, port);
            return server;
        }

        var cookies = new CookieContainer();
        using var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = new Uri("http://127.0.0.1:" + port) };
        client.DefaultRequestHeaders.Add("X-Anaquel", "1");

        using (Serve())
        {
            var login = await client.PostAsync("/api/login", new StringContent("{\"password\":\"una contraseña larga\"}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            Assert.True(await SignedInAsync(client));
        }

        // Only a hash of the token is on disk
        var token = cookies.GetCookies(client.BaseAddress)["aq_session"].Value;
        Assert.DoesNotContain(token, File.ReadAllText(sessions));

        // The service restarts: the same cookie still opens
        using (Serve()) Assert.True(await SignedInAsync(client));

        // Leaving ends it, also for the next start
        var other = new CookieContainer();
        using var second = new HttpClient(new HttpClientHandler { CookieContainer = other }) { BaseAddress = client.BaseAddress };
        second.DefaultRequestHeaders.Add("X-Anaquel", "1");
        using (Serve())
        {
            await second.PostAsync("/api/login", new StringContent("{\"password\":\"una contraseña larga\"}", Encoding.UTF8, "application/json"));
            Assert.True(await SignedInAsync(second));
            var left = other.GetCookies(client.BaseAddress)["aq_session"].Value;
            await second.PostAsync("/api/logout", new StringContent(""));
            Assert.False(await SignedInAsync(second));
            other.Add(client.BaseAddress, new Cookie("aq_session", left));
        }
        using (Serve())
        {
            Assert.False(await SignedInAsync(second));
            Assert.True(await SignedInAsync(client));

            // A new password, set while running, ends every session
            File.WriteAllText(context.PasswordFile, PasswordHasher.Hash("otra contraseña larga"));
            Assert.False(await SignedInAsync(client));
        }

        // ...and stays ended after a restart, even if the old password comes back
        File.WriteAllText(context.PasswordFile, PasswordHasher.Hash("una contraseña larga"));
        using (Serve()) Assert.False(await SignedInAsync(client));
    }
}
