using Avalonia;
using Scrinium.Ocr;

namespace Scrinium.Ocr.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
#if WINDOWS
        // Before anything of the window: this one only draws pages for the other (WindowsPdf)
        if (args.Length == 1 && args[0] == Scrinium.Core.DrawingProcess.Argument) { Scrinium.Drawing.WindowsPdf.Serve(); return; }
#endif
        AppLogFile.Start();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OcrLog.Current.Error("Error no controlado", e.ExceptionObject as Exception);
        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        catch (Exception ex) { OcrLog.Current.Error("El programa se cerró por un error", ex); throw; }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect()
        .With(new MacOSPlatformOptions { DisableDefaultApplicationMenuItems = true }) // App has its own, in Spanish
        .LogToTrace();
}
