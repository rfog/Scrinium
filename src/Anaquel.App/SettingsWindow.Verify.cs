using System;
using System.Threading;
using System.Windows;
using Scrinium.Core;
using Scrinium.Core.Projects;

namespace Anaquel
{
    /// <summary>The server this computer asks: in «Verificar ficheros», unless it is its own (that one rules), and by meaning in the «Documentalista».</summary>
    internal sealed partial class SettingsWindow
    {
        void InitVerifyServer()
        {
            var own = ServerLink.Find() != null;
            if (own)
            {
                VerifyServerTitle.Text = "Buscar por el significado en el Documentalista";
                VerifyServerHelp.Text = "El Documentalista puede preguntar además al servidor de este equipo, que encuentra documentos que hablan del tema con otras palabras. Pon la misma dirección con la que abres su web y su contraseña. Vacío: solo busca por palabras.";
            }
            var stored = _secretStore.Has(VerifyServer.PasswordSecret);
            VerifyServerBox.Text = _machine.VerifyServer ?? "";
            if (VerifyServerBox.Text.Length == 0 && !stored) VerifyServerBox.Text = VerifyServer.Origin(_config.ReaderUrl) ?? "";
            VerifyPasswordState.Text = stored ? "Hay una contraseña guardada: déjalo en blanco para conservarla." : "Sin contraseña no se pregunta al servidor.";
            MeaningBasesButton.Click += (_, __) =>
            {
                if (!MeaningBasesWindow.Open(this, _config, VerifyServerBox.Text, () => VerifyPasswordBox.Password.Length > 0 ? VerifyPasswordBox.Password : _secretStore.Get(VerifyServer.PasswordSecret)))
                    VerifyTestText.Text = "Faltan la dirección o la contraseña.";
            };
            VerifyTestButton.Click += async (_, __) =>
            {
                var password = VerifyPasswordBox.Password.Length > 0 ? VerifyPasswordBox.Password : _secretStore.Get(VerifyServer.PasswordSecret);
                if (VerifyServer.Origin(VerifyServerBox.Text) == null || string.IsNullOrEmpty(password)) { VerifyTestText.Text = "Faltan la dirección o la contraseña."; return; }
                VerifyTestButton.IsEnabled = false;
                VerifyTestText.Text = "Conectando…";
                if (own)
                    using (var server = MeaningServer.For(VerifyServerBox.Text, () => password))
                    {
                        var answer = await server.AskAsync(new MeaningQuestion { Queries = { "prueba" }, Max = 1 }, CancellationToken.None);
                        VerifyTestText.Text = answer == null ? "No se ha podido: " + server.Problem : answer.Ready ? "Conexión correcta." : "Conexión correcta, pero el servidor no tiene todavía nada preparado por significado: elígelo con «Bases por significado…».";
                    }
                else using (var server = new VerifyServer(VerifyServerBox.Text, password))
                {
                    var problem = await server.TestAsync(CancellationToken.None);
                    VerifyTestText.Text = problem == null ? "Conexión correcta." : "No se ha podido: " + problem;
                }
                VerifyTestButton.IsEnabled = true;
            };
        }

        /// <summary>Before the machine's settings are written.</summary>
        void CommitVerifyServer()
        {
            if (VerifyServerPanel.Visibility != Visibility.Visible) return;
            var address = VerifyServer.Origin(VerifyServerBox.Text) ?? "";
            if (address.Length == 0 && VerifyServerBox.Text.Trim().Length > 0)
            {
                MessageBox.Show(this, "La dirección del servidor no es válida: se queda como estaba.", "Configuración");
                return;
            }
            _machine.VerifyServer = address;
            try
            {
                if (address.Length == 0) { if (_secretStore.Has(VerifyServer.PasswordSecret)) _secretStore.Set(VerifyServer.PasswordSecret, null); }
                else if (VerifyPasswordBox.Password.Length > 0) _secretStore.Set(VerifyServer.PasswordSecret, VerifyPasswordBox.Password);
            }
            catch (Exception ex) { App.Log("Contraseña del servidor de verificaciones", ex); MessageBox.Show(this, "No se pudo guardar la contraseña: " + ex.Message, "Configuración"); }
        }
    }
}
