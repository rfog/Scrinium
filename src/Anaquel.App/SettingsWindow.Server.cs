using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>
    /// Configuración › Servidor: the «Scrinium Server» service of this computer. What it shares with the app (Inbox, indexes, aliases, AI) is not edited here, it is copied from the
    /// app; the web settings (port, what is published and allowed) are the server's own and are edited here. Everything takes effect with one button that writes machine.json and restarts it.
    /// </summary>
    internal sealed partial class SettingsWindow
    {
        sealed class PublishedRow
        {
            public string Name { get; set; }
            public bool Publish { get; set; }
        }

        ServerLink _server;
        WebSettings _serverWeb;
        bool _serverCloudFallback;
        List<PublishedRow> _publishedRows = new List<PublishedRow>();

        /// <summary>Set when accepting this window left the app's settings different from the server's in a way they were not when it opened.</summary>
        public List<ServerConfigChange> ServerChangesToOffer { get; private set; }

        string _serverChangesAtOpen;

        void InitServerTab()
        {
            _server = ServerLink.Find();
            if (_server == null)
            {
                ServerMissingText.Visibility = Visibility.Visible;
                ServerPanel.Visibility = Visibility.Collapsed;
                return;
            }
            ServerMissingText.Visibility = Visibility.Collapsed;
            SrvApplyButton.Click += async (_, __) => await ApplyServerAsync();
            SrvRestartButton.Click += async (_, __) =>
            {
                await RunServerActionAsync("Reiniciando el servicio…", () => _server.RestartAsync());
            };
            SrvLogsButton.Click += (_, __) =>
            {
                try { Process.Start(new ProcessStartInfo(_server.LogsFolder) { UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { SrvResultText.Text = "No se pudo abrir el registro: " + ex.Message; }
            };
            LoadServerWeb();
            ShowServerState();
            _serverChangesAtOpen = ServerSignature();
        }

        void LoadServerWeb()
        {
            try
            {
                var machine = _server.ReadMachine();
                _serverWeb = ServerConfig.ReadWeb(machine);
                _serverCloudFallback = ServerConfig.ReadCloudFallback(machine);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                App.Log("Servidor: leer machine.json", ex);
                _serverWeb = new WebSettings();
                _serverCloudFallback = false;
                SrvResultText.Text = "No se puede leer la configuración del servidor: " + ex.Message;
            }
            SrvLanBox.IsChecked = _serverWeb.Lan;
            SrvPortBox.Text = _serverWeb.Port.ToString();
            SrvHttpsBox.IsChecked = _serverWeb.Https;
            SrvDownloadsBox.IsChecked = _serverWeb.AllowDownloads;
            SrvUploadsBox.IsChecked = _serverWeb.AllowUploads;
            SrvInboxBox.IsChecked = _serverWeb.AllowInbox;
            SrvAnnotateBox.IsChecked = _serverWeb.AllowAnnotations;
            SrvCloudFallbackBox.IsChecked = _serverCloudFallback;

            // The names the server gives its indexes: each base's name. Before bases could be renamed the list held folder names, which still count
            // (BaseNaming.IsNamed); such an entry is shown under the base's name. What is already published stays listed even if the base is gone, so it can be unticked
            var published = new HashSet<string>(_serverWeb.PublishedIndexes ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var rows = _config.Bases.Select(b => new PublishedRow { Name = _config.BaseName(b), Publish = published.Contains(_config.BaseName(b)) || published.Contains(BaseNaming.FolderName(b)) }).ToList();
            var accounted = new HashSet<string>(_config.Bases.SelectMany(b => new[] { _config.BaseName(b), BaseNaming.FolderName(b) }), StringComparer.OrdinalIgnoreCase);
            rows.AddRange(published.Where(n => !accounted.Contains(n)).Select(n => new PublishedRow { Name = n, Publish = true }));
            _publishedRows = rows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => new PublishedRow { Name = g.Key, Publish = g.Any(r => r.Publish) }).ToList();
            SrvPublishedList.ItemsSource = _publishedRows;
        }

        void ShowServerState()
        {
            var running = _server.IsRunning;
            var status = _server.ReadStatus();
            var state = running == true ? "En marcha" : running == false ? "Parado" : "Sin datos del servicio";
            if (running == true && status != null) state += " desde el " + status.StartedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") + " (puerto " + status.Port + (status.Https ? ", HTTPS" : ", HTTP") + (status.Lan ? ", red local" : ", solo este equipo") + ")";
            SrvStateText.Text = state + "\r\nDatos: " + _server.DataDir;

            try
            {
                var changes = _server.Differences(_config);
                SrvChangesText.Text = changes.Count == 0
                    ? "El servidor usa lo mismo que la aplicación."
                    : "Es distinto en el servidor (servidor → aplicación):\r\n" + string.Join("\r\n", changes.Select(c => "• " + c));
                if (changes.Count == 0 && _server.WaitingForRestart) SrvChangesText.Text += "\r\nHay cambios guardados que el servidor aún no usa: reinícialo.";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { SrvChangesText.Text = "No se puede comparar: " + ex.Message; }
        }

        bool TryReadServerWeb(out WebSettings web)
        {
            web = null;
            if (!int.TryParse(SrvPortBox.Text.Trim(), out var port) || port < 1 || port > 65535) { SrvResultText.Text = "El puerto debe ser un número entre 1 y 65535."; return false; }
            if (SrvHttpsBox.IsChecked == true && !_server.HasCertificate)
            {
                SrvResultText.Text = "Para usar HTTPS falta el certificado: créalo con el acceso «Certificado HTTPS» del menú Inicio, en Scrinium Server.";
                return false;
            }
            web = new WebSettings
            {
                Lan = SrvLanBox.IsChecked == true, Port = port, Https = SrvHttpsBox.IsChecked == true,
                AllowDownloads = SrvDownloadsBox.IsChecked == true, AllowUploads = SrvUploadsBox.IsChecked == true,
                AllowInbox = SrvInboxBox.IsChecked == true, AllowAnnotations = SrvAnnotateBox.IsChecked == true,
                PublishedIndexes = _publishedRows.Where(r => r.Publish).Select(r => r.Name).ToList(),
            };
            return true;
        }

        async Task ApplyServerAsync()
        {
            if (!TryReadServerWeb(out var web)) return;
            if (web.PublishedIndexes.Count == 0 && !web.AllowUploads && !web.AllowInbox)
            {
                SrvResultText.Text = "Sin nada publicado, sin subidas y sin Inbox el servidor no arranca: marca al menos una de esas opciones.";
                return;
            }
            var copyKeys = SrvKeysBox.IsChecked == true;
            var cloudFallback = SrvCloudFallbackBox.IsChecked == true;
            await RunServerActionAsync("Copiando y reiniciando…", async () =>
            {
                var machine = ServerConfig.Apply(_server.ReadMachine(), ServerLink.SourceFrom(_config));
                ServerConfig.SetWeb(machine, web);
                ServerConfig.SetCloudFallback(machine, cloudFallback);
                var keys = 0;
                var keysProblem = "";
                if (copyKeys)
                {
                    try { keys = _server.CopySecrets(_secretStore); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { keysProblem = " Las claves no se han copiado: " + ex.Message; }
                }
                var result = await _server.ApplyAsync(machine, web.Port != _serverWeb.Port, web.Port);
                AppLog.Info("Servidor: configuración aplicada" + (keys > 0 ? " con " + keys + " clave(s)" : "") + (cloudFallback ? "; con respaldo en la nube" : ""));
                _serverWeb = web;
                _serverCloudFallback = cloudFallback;
                return (result.Ok, result.Message + (keys > 0 ? " Claves copiadas: " + keys + "." : "") + keysProblem);
            });
        }

        async Task RunServerActionAsync(string working, Func<Task<(bool Ok, string Message)>> action)
        {
            SrvApplyButton.IsEnabled = SrvRestartButton.IsEnabled = false;
            SrvResultText.Text = working;
            try { SrvResultText.Text = (await action()).Message; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                App.Log("Servidor", ex);
                SrvResultText.Text = "No se pudo: " + ex.Message;
            }
            finally
            {
                SrvApplyButton.IsEnabled = SrvRestartButton.IsEnabled = true;
                ShowServerState();
                _serverChangesAtOpen = ServerSignature();
            }
        }

        string ServerSignature()
        {
            if (_server == null) return "";
            try { return string.Join("\n", _server.Differences(_config).Select(c => c.ToString())); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { return ""; }
        }

        /// <summary>After the dialog's values are in the configuration: whether accepting it created differences worth offering to copy.</summary>
        void CommitServer()
        {
            if (_server == null || ServerSignature() == _serverChangesAtOpen) return;
            var changes = _server.Differences(_config);
            if (changes.Count > 0) ServerChangesToOffer = changes;
        }
    }
}
