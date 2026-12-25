using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Config;

namespace Scrinium.Core
{
    /// <summary>A computer that asks something to a Scrinium Server, with the address and the password of its web page. What goes wrong is a <see cref="Trouble"/>, in words to show.</summary>
    internal abstract class ServerClient : IDisposable
    {
        readonly string _address;
        readonly string _password;
        readonly HttpClient _http;
        bool _connected;

        protected ServerClient(string address, string password)
        {
            _address = Origin(address);
            _password = password;
            // No redirects: the password goes to the address that was typed and nowhere else
            _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer(), ConnectTimeout = TimeSpan.FromSeconds(6) }) { Timeout = TimeSpan.FromSeconds(90) };
            _http.DefaultRequestHeaders.Add("X-Anaquel", "1");
        }

        public void Dispose() => _http.Dispose();

        /// <summary>«mi-servidor:8787/lector» → «https://mi-servidor:8787»; null when it is not an address.</summary>
        public static string Origin(string typed) => ReaderAddress.Normalize(typed, "/") is { } full ? new Uri(full).GetLeftPart(UriPartial.Authority) : null;

        protected sealed class Trouble : Exception { public Trouble(string message) : base(message) { } }

        protected Task<string> PostAsync(string path, string json, CancellationToken ct) =>
            SendAsync(() => _http.PostAsync(_address + path, new StringContent(json, Encoding.UTF8, "application/json"), ct), ct);

        protected Task<string> GetAsync(string path, CancellationToken ct) => SendAsync(() => _http.GetAsync(_address + path, ct), ct);

        async Task<string> SendAsync(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
        {
            HttpResponseMessage response;
            string body;
            try
            {
                response = await send().ConfigureAwait(false);
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new Trouble("el servidor no responde (" + _address + ")."); }
            catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
            {
                throw new Trouble("este equipo no confía en el certificado del servidor. Abre " + _address + "/ca.cer, instálalo y márcalo como de confianza.");
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException) { throw new Trouble("el servidor no responde (" + _address + ")."); }
            using (response)
            {
                if (response.IsSuccessStatusCode) return body;
                if (response.StatusCode == HttpStatusCode.Unauthorized) _connected = false; // it was restarted, or the password changed: the next time enters again
                if (response.StatusCode == HttpStatusCode.NotFound && body.Length == 0 || response.StatusCode == HttpStatusCode.MethodNotAllowed)
                    throw new Trouble("el servidor es de una versión anterior: actualiza Scrinium en Windows.");
                string said = null;
                try { using var error = JsonDocument.Parse(body); said = error.RootElement.GetProperty("error").GetString(); }
                catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException) { }
                throw new Trouble(string.IsNullOrEmpty(said) ? "el servidor ha respondido con el error " + (int)response.StatusCode + "." : said);
            }
        }

        protected async Task ConnectAsync(CancellationToken ct)
        {
            if (_connected) return;
            if (_address == null) throw new Trouble("la dirección del servidor no es válida.");
            await PostAsync("/api/login", JsonSerializer.Serialize(new { password = _password }), ct).ConfigureAwait(false);
            _connected = true;
        }

        /// <summary>Ends the session, so that asking often does not leave the server full of them. Failing to is no matter: they expire.</summary>
        protected async Task DisconnectAsync()
        {
            if (!_connected) return;
            _connected = false;
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await PostAsync("/api/logout", "{}", soon.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is Trouble || ex is OperationCanceledException) { }
        }
    }
}
