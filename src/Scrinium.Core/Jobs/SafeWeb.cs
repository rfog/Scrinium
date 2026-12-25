using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Scrinium.Core;

/// <summary>The HTTP client for capturing web pages on behalf of someone else (the web interface): it never connects to this machine or the local network.</summary>
public static class SafeWeb
{
    public static readonly HttpClient Client = CreateWebClient();

    /// <summary>
    /// A client for fetching pages that refuses to connect to this machine or the local network: the server fetches what a person types, and must not become a way
    /// to reach the router, the NAS or its own services. The address actually connected to is checked (so redirects and DNS tricks cannot get round it).
    /// </summary>
    static HttpClient CreateWebClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
                var allowed = addresses.Where(a => !IsPrivate(a)).ToArray();
                if (allowed.Length == 0) throw new HttpRequestException("La dirección es de la red local: no se captura desde el servidor.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            },
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Scrinium/1.0 (lector RSS personal)");
        return client;
    }

    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (address.GetAddressBytes()[0] & 0xFE) == 0xFC; // fc00::/7 unique local
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224;
    }
}
