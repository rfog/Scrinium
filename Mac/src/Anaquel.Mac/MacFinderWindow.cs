using System.Diagnostics;

namespace Anaquel.Mac;

/// <summary>
/// The global «open the Finder» shortcut (Win+E in Windows). Activating the Finder alone only brings back the windows it has, or none: a new
/// window is asked for through Apple Events, opened on the user's folder.
/// </summary>
internal static class MacFinderWindow
{
    // Without a target the new window shows «Computer» (the root of every disk), whatever Finder's settings say: it goes to the user's folder
    private const string Script = "tell application \"Finder\"\nmake new Finder window to (path to home folder)\nactivate\nend tell";

    public static void OpenNew() => _ = Task.Run(async () =>
    {
        try
        {
            var info = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardError = true };
            info.ArgumentList.Add("-e");
            info.ArgumentList.Add(Script);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("No se pudo iniciar osascript.");
            var error = process.StandardError.ReadToEndAsync();
            // The first time, macOS asks whether Scrinium may control the Finder and the script waits for the answer
            if (!process.WaitForExit(120_000)) { try { process.Kill(); } catch { } throw new TimeoutException("El Finder no respondió en 2 minutos."); }
            if (process.ExitCode == 0) return;
            // Without the Automation permission for the Finder (or if it is refused), at least bring the Finder forward
            MacAppLog.Warn("Abrir el Finder: Apple Events falló (" + (await error).Trim() + "); se activa el Finder sin ventana nueva.");
        }
        catch (Exception ex) { MacAppLog.Warn("Abrir el Finder: " + ex.Message); }
        try
        {
            var fallback = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            fallback.ArgumentList.Add("-a");
            fallback.ArgumentList.Add("Finder");
            Process.Start(fallback)?.Dispose();
        }
        catch (Exception ex) { MacAppLog.Warn("No se pudo activar el Finder: " + ex.Message); }
    });
}
