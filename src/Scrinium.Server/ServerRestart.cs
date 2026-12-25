using System.Diagnostics;
using System.Reflection;
using Scrinium.Core;
using Scrinium.Core.Platform;

namespace Scrinium.Server;

/// <summary>
/// A service cannot restart itself from inside: stopping it ends the process that would have to start it again. So when the app leaves a «restart-request» file in the data folder,
/// the service checks that the new settings can work and starts a copy of this program («restart-service») that stops and starts it from outside. The copy runs under the service's
/// account, which is why nobody is asked for an administrator's permission; a bad machine.json is refused and the service keeps running with the settings it has.
/// </summary>
static class ServerRestart
{
    public static string RequestPath(string dataDir) => Path.Combine(dataDir, ServerStatus.RestartRequestFile);

    /// <summary>Leaves the status file for the app to read. A stale request is dropped too: a service that has just started already has the settings.</summary>
    public static void Started(string dataDir, WebSettings web, int port, bool lan)
    {
        try
        {
            if (File.Exists(RequestPath(dataDir))) File.Delete(RequestPath(dataDir));
            new ServerStatus
            {
                StartedUtc = DateTime.UtcNow, Pid = Environment.ProcessId, Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "",
                Port = port, Https = web.Https, Lan = lan, RunsAsService = WindowsService.IsServiceProcess,
            }.Write(dataDir);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo escribir el estado del servidor", ex); }
    }

    /// <summary>Why the settings on disk would stop the server from starting, or null when they can work.</summary>
    public static string Problem(string dataDir)
    {
        var machine = MachineSettings.Load(dataDir);
        if (machine.LoadError != null) return "machine.json no se puede leer: " + machine.LoadError;
        var web = machine.Web ?? new WebSettings();
        if (web.Port < 1 || web.Port > 65535) return "El puerto " + web.Port + " no es válido.";
        if (web.Https && !File.Exists(ServerCertificates.ServerPfx(dataDir))) return "Está marcado HTTPS pero no hay certificado (server.pfx).";
        return null;
    }

    /// <summary>Takes a pending request, if there is one. True = restart now; a refusal is written where the app reads it.</summary>
    public static bool TakeRequest(string dataDir)
    {
        var request = RequestPath(dataDir);
        if (!File.Exists(request)) return false;
        try { File.Delete(request); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; } // still being written: the next look finds it

        var problem = Problem(dataDir);
        if (problem == null) return true;
        PlatformServices.Log.Error("No se reinicia el servicio: " + problem);
        try
        {
            var status = ServerStatus.Read(dataDir) ?? new ServerStatus();
            status.RestartRefused = problem;
            status.RestartRefusedUtc = DateTime.UtcNow;
            status.Write(dataDir);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo escribir el estado del servidor", ex); }
        return false;
    }

    /// <summary>While the service runs: looks for a request every couple of seconds (a plain look at a local file; a watcher would add nothing but ways to miss it).</summary>
    public static async Task WatchAsync(string dataDir, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                if (!TakeRequest(dataDir)) continue;
                PlatformServices.Log.Info("Reinicio pedido por la aplicación");
                var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
                start.ArgumentList.Add("--data");
                start.ArgumentList.Add(dataDir);
                start.ArgumentList.Add("restart-service");
                using (Process.Start(start)) { }
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { PlatformServices.Log.Error("No se pudo reiniciar el servicio", ex); }
    }
}
