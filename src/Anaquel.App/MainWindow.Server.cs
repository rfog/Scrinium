using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace Anaquel
{
    /// <summary>Accepting the settings may leave the server of this computer behind (a new Inbox, another AI provider…): this offers to bring it up to date there and then.</summary>
    public partial class MainWindow
    {
        async void OfferServerUpdate(List<ServerConfigChange> changes)
        {
            if (changes == null || changes.Count == 0) return;
            var server = ServerLink.Find();
            if (server == null) return;

            var list = string.Join("\n", changes.Take(8).Select(c => "• " + c)) + (changes.Count > 8 ? "\n…" : "");
            var answer = MessageBox.Show(this, "Scrinium Server sigue con otra configuración:\n\n" + list + "\n\n¿La copio al servidor y lo reinicio? Los trabajos que tenga en marcha se cortan.",
                "Scrinium Server", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) { AppLog.Info("Servidor: no se copia la configuración (lo ha decidido el usuario)"); return; }

            Status.Text = "Reiniciando el servidor…";
            try
            {
                var machine = ServerConfig.Apply(server.ReadMachine(), ServerLink.SourceFrom(_config));
                var result = await server.ApplyAsync(machine, false, 0);
                Status.Text = result.Message;
                if (!result.Ok) MessageBox.Show(this, result.Message, "Scrinium Server", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                AppLog.Error("Servidor: no se pudo copiar la configuración", ex);
                Status.Text = "No se pudo copiar la configuración al servidor: " + ex.Message;
            }
        }
    }
}
