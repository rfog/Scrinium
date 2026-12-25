using Avalonia;

namespace Anaquel.Mac;

internal static class Program
{
    internal static bool StartHidden { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            StartHidden = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
            var dataDirectory = GetDataDirectory();
            MacConfigStore.EnsurePrivateDirectory(dataDirectory);
            MacAppLog.Initialize(dataDirectory);
            MacAppLog.Prune();
            MacPlatform.Register(dataDirectory);
            MacAppLog.Info("Inicio de ScriniumMac.");
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
                MacAppLog.Error("Excepción de .NET no controlada: " + (eventArgs.ExceptionObject is Exception exception
                    ? exception.ToString()
                    : eventArgs.ExceptionObject?.ToString() ?? "objeto de excepción nulo"));
            if (!OperatingSystem.IsMacOS())
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args.Where(argument => !string.Equals(argument, "--background", StringComparison.OrdinalIgnoreCase)).ToArray());
                return 0;
            }

            var requestQuit = args.Contains("--quit", StringComparer.OrdinalIgnoreCase);
            // The command-line quit action must work without initializing AppKit or needing an active display.
            MacAppLog.Info("Inicio: adquiriendo el bloqueo de instancia.");
            var instance = MacSingleInstanceService.TryStart(dataDirectory);
            if (instance is null)
            {
                MacAppLog.Info(requestQuit ? "Se solicitó cerrar la instancia existente." : "Se solicitó activar la instancia existente.");
                MacSingleInstanceService.SignalExistingAsync(dataDirectory, quit: requestQuit).GetAwaiter().GetResult();
                return 0;
            }
            if (requestQuit)
            {
                instance.Dispose();
                MacAppLog.Info("No había ninguna instancia activa; --quit no requiere iniciar ScriniumMac.");
                return 0;
            }

            // Avalonia's macOS backend initializes NSApplication and CVDisplayLink.
            // A display link can exist even when this process has no Quartz GUI
            // session; AppKit may abort while registering the app in that state.
            // Wait for both signals before initializing Avalonia.
            if (!MacDisplayAvailability.WaitForActiveDisplay(TimeSpan.FromSeconds(30)))
            {
                instance.Dispose();
                MacAppLog.Warn("Inicio cancelado: sesión gráfica o pantalla activa no disponibles.");
                Console.Error.WriteLine("ScriniumMac no se inició: no hay una sesión gráfica de macOS con pantalla activa. Abre la app desde una sesión de escritorio y vuelve a intentarlo.");
                return 1;
            }

            MacAppLog.Info($"Inicio: bloqueo adquirido; canal de activación {instance.ActivationChannel}.");
            App.InstanceService = instance;
            try
            {
                MacAppLog.Info("Inicio: inicializando Avalonia.");
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args.Where(argument => !string.Equals(argument, "--background", StringComparison.OrdinalIgnoreCase)).ToArray());
                MacAppLog.Info("Inicio: Avalonia terminó el ciclo de vida.");
            }
            finally
            {
                instance.Dispose();
                MacAppLog.Info("ScriniumMac finalizó.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            // Keep the message and inner exception chain in the private app log.
            // A macOS .ips report for an unhandled managed exception often only
            // shows IL_Throw and cannot identify the exception that caused it.
            MacAppLog.Error("Excepción no controlada durante el arranque o la ejecución: " + ex);
            Console.Error.WriteLine("ScriniumMac terminó por una excepción no controlada durante el arranque o la ejecución:");
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static string GetDataDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable("SCRINIUM_MAC_DATA_DIR");
        return string.IsNullOrWhiteSpace(overridePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Scrinium")
            : Path.GetFullPath(overridePath);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new MacOSPlatformOptions { DisableDefaultApplicationMenuItems = true }) // App has its own menu; Avalonia added another in English below it
        .LogToTrace();
}

internal static class MacDisplayAvailability
{
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [System.Runtime.InteropServices.DllImport(CoreGraphics)]
    private static extern IntPtr CGSessionCopyCurrentDictionary();

    [System.Runtime.InteropServices.DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);

    [System.Runtime.InteropServices.DllImport(CoreVideo)]
    private static extern int CVDisplayLinkCreateWithActiveCGDisplays(out IntPtr displayLink);

    [System.Runtime.InteropServices.DllImport(CoreVideo)]
    private static extern void CVDisplayLinkRelease(IntPtr displayLink);

    private static int _quartzProbeLogged;
    private static int _displayProbeLogged;

    public static bool WaitForActiveDisplay(TimeSpan timeout) => WaitUntil(HasAccessibleDisplay, timeout, TimeSpan.FromSeconds(1));

    internal static bool WaitUntil(Func<bool> isAvailable, TimeSpan timeout, TimeSpan pollInterval)
    {
        if (timeout < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        if (pollInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (isAvailable()) return true;
            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero) return false;
            Thread.Sleep(remaining < pollInterval ? remaining : pollInterval);
        }
    }

    private static bool HasActiveDisplay()
    {
        var reportProbe = Interlocked.Exchange(ref _displayProbeLogged, 1) == 0;
        if (reportProbe) MacAppLog.Info("Inicio: consultando el display link de CoreVideo.");
        var status = CVDisplayLinkCreateWithActiveCGDisplays(out var displayLink);
        if (reportProbe) MacAppLog.Info($"Inicio: CoreVideo devolvió {status} y {(displayLink == IntPtr.Zero ? "sin" : "con")} display link.");
        if (status == 0 && displayLink != IntPtr.Zero)
        {
            CVDisplayLinkRelease(displayLink);
            return true;
        }
        if (displayLink != IntPtr.Zero) CVDisplayLinkRelease(displayLink);
        return false;
    }

    private static bool HasAccessibleDisplay() => CanInitializeAppKit(HasQuartzSession, HasActiveDisplay);

    internal static bool CanInitializeAppKit(Func<bool> hasQuartzSession, Func<bool> hasActiveDisplay)
    {
        if (!hasQuartzSession()) return false;
        return hasActiveDisplay();
    }

    private static bool HasQuartzSession()
    {
        var reportProbe = Interlocked.Exchange(ref _quartzProbeLogged, 1) == 0;
        if (reportProbe) MacAppLog.Info("Inicio: consultando la sesión Quartz.");
        var session = CGSessionCopyCurrentDictionary();
        if (reportProbe) MacAppLog.Info($"Inicio: Quartz devolvió {(session == IntPtr.Zero ? "sesión no disponible" : "sesión disponible")}.");
        if (session == IntPtr.Zero) return false;
        CFRelease(session);
        return true;
    }
}
