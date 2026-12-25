using System.Runtime.Versioning;
using System.ServiceProcess;
using Scrinium.Core.Platform;

namespace Scrinium.Server;

/// <summary>
/// The Windows service host. A plain console program registered with sc.exe never answers the Service Control Manager (error 1053), so when the process is
/// not interactive «run» goes through <see cref="ServiceBase"/>: start returns at once, stop cancels the server and waits for it, and if the server ends by
/// itself (port taken, bad certificate…) the service stops with that exit code, which is what the Services console and the recovery options show.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class WindowsService : ServiceBase
{
    public const string Name = "ScriniumServer";

    readonly Func<CancellationToken, Task<int>> _run;
    readonly CancellationTokenSource _cancel = new();
    Task<int> _task;

    WindowsService(Func<CancellationToken, Task<int>> run)
    {
        ServiceName = Name;
        CanStop = true;
        CanShutdown = true;
        AutoLog = false; // the server writes its own file log under logs\
        _run = run;
    }

    /// <summary>True when Windows started this process as a service (a console or a scheduled task is interactive or has no service session).</summary>
    public static bool IsServiceProcess => OperatingSystem.IsWindows() && !Environment.UserInteractive;

    /// <summary>Hands the process to the Service Control Manager; returns when the service has stopped.</summary>
    public static int Host(Func<CancellationToken, Task<int>> run)
    {
        // A service starts in System32: everything relative (pdfjs, wwwroot…) must resolve next to the executable
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        Run(new WindowsService(run));
        return 0;
    }

    /// <summary>The name this data folder's service is registered with (a test installation uses another one).</summary>
    static string NameFor(string dataDir)
    {
        foreach (var candidate in new[] { Name, Name + "Prueba" })
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + candidate);
            if (key?.GetValue("ImagePath") is string image && image.Contains(dataDir, StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        return Name;
    }

    /// <summary>«restart-service»: stops and starts the service from outside it (see <see cref="ServerRestart"/>).</summary>
    public static int Restart(string dataDir)
    {
        var name = NameFor(dataDir);
        try
        {
            using var service = new ServiceController(name);
            if (service.Status != ServiceControllerStatus.Stopped)
            {
                if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            PlatformServices.Log.Info("Servicio " + name + " reiniciado");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ServiceProcess.TimeoutException || ex is System.ComponentModel.Win32Exception)
        {
            PlatformServices.Log.Error("No se pudo reiniciar el servicio " + name, ex);
            Console.Error.WriteLine("No se pudo reiniciar el servicio " + name + ": " + ex.Message);
            return 1;
        }
    }

    protected override void OnStart(string[] args)
    {
        PlatformServices.Log.Info("Servicio de Windows: arrancando");
        _task = Task.Run(async () =>
        {
            try { return await _run(_cancel.Token); }
            catch (OperationCanceledException) { return 0; }
            catch (Exception ex) { PlatformServices.Log.Error("El servidor terminó con un error", ex); return 1; }
        });
        _task.ContinueWith(finished =>
        {
            if (_cancel.IsCancellationRequested) return; // stopped on purpose
            var code = finished.Result == 0 ? 1 : finished.Result;
            PlatformServices.Log.Error("El servidor terminó solo (código " + code + "); se detiene el servicio.");
            ExitCode = code;
            Stop();
        }, TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    protected override void OnStop()
    {
        PlatformServices.Log.Info("Servicio de Windows: parando");
        _cancel.Cancel();
        try { _task?.Wait(TimeSpan.FromSeconds(20)); }
        catch (AggregateException) { } // already logged by the task itself
    }

    protected override void OnShutdown() => OnStop();
}
