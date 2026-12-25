using Scrinium.Audio;

namespace Anaquel.Mac;

internal static class MacScreenshotService
{
    private const string SystemScreenshotTool = "/usr/sbin/screencapture";
    private const string ScreenCapturePermissionMessage =
        "macOS aún no ha autorizado a Scrinium a grabar la pantalla. Si no apareció el aviso del sistema, abre Ajustes del Sistema > Privacidad y seguridad > Grabación de pantalla. Si Scrinium no aparece, pulsa «+» y elige la aplicación .app que estás usando; después actívala y vuelve a iniciar Anaquel.";

    public static Task<string?> CaptureRegionAsync(string inboxDirectory, CancellationToken cancellationToken) =>
        CaptureRegionAsync(inboxDirectory, SystemScreenshotTool, cancellationToken, RequestScreenCaptureAccessIfNeeded);

    internal static async Task<string?> CaptureRegionAsync(
        string inboxDirectory, string executable, CancellationToken cancellationToken) =>
        await CaptureRegionAsync(inboxDirectory, executable, cancellationToken, screenCaptureAccess: null)
            .ConfigureAwait(false);

    internal static async Task<string?> CaptureRegionAsync(
        string inboxDirectory,
        string executable,
        CancellationToken cancellationToken,
        Func<bool>? screenCaptureAccess)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new FileNotFoundException("No se encuentra la herramienta de captura de pantalla.", executable);
        if (screenCaptureAccess is not null && !screenCaptureAccess())
            throw new UnauthorizedAccessException(ScreenCapturePermissionMessage);

        inboxDirectory = InboxCaptureService.PrepareDirectory(inboxDirectory);
        var staging = Path.Combine(inboxDirectory, ".capture-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var output = new List<string>();
            var exitCode = await ProcessRunner.RunAsync(executable, new[] { "-i", "-x", staging }, output.Add, cancellationToken)
                .ConfigureAwait(false);
            if (!File.Exists(staging))
            {
                if (exitCode == 0) return null; // Esc cancels the interactive selection.
                throw new InvalidOperationException("La captura de pantalla terminó con código " + exitCode + ". " + string.Join(" | ", output));
            }
            if (exitCode != 0) throw new InvalidOperationException("La captura de pantalla terminó con código " + exitCode + ". " + string.Join(" | ", output));
            var signature = new byte[8];
            using (var image = File.OpenRead(staging))
            {
                if (image.Read(signature, 0, signature.Length) != signature.Length || !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    throw new InvalidDataException("La captura de pantalla no produjo un PNG válido.");
            }

            var stem = "Captura " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            for (var suffix = 1; suffix < 10000; suffix++)
            {
                var name = stem + (suffix == 1 ? "" : $" ({suffix})") + ".png";
                var destination = Path.Combine(inboxDirectory, name);
                try
                {
                    File.Move(staging, destination);
                    return destination;
                }
                catch (IOException) when (File.Exists(destination)) { }
            }
            throw new IOException("No se pudo asignar un nombre único a la captura.");
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    private static bool HasScreenCaptureAccess()
    {
        if (!OperatingSystem.IsMacOS()) return true;
        try { return CGPreflightScreenCaptureAccess(); }
        catch (DllNotFoundException) { return true; }
        catch (EntryPointNotFoundException) { return true; }
    }

    private static bool RequestScreenCaptureAccessIfNeeded()
    {
        if (!OperatingSystem.IsMacOS()) return true;
        try
        {
            return TryRequestScreenCaptureAccess(CGPreflightScreenCaptureAccess, CGRequestScreenCaptureAccess);
        }
        catch (DllNotFoundException) { return true; }
        catch (EntryPointNotFoundException) { return true; }
    }

    internal static bool TryRequestScreenCaptureAccess(Func<bool> preflight, Func<bool> request)
    {
        if (preflight()) return true;
        if (!request()) return false;
        return preflight();
    }

    [System.Runtime.InteropServices.DllImport(
        "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.I1)]
    private static extern bool CGPreflightScreenCaptureAccess();

    [System.Runtime.InteropServices.DllImport(
        "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.I1)]
    private static extern bool CGRequestScreenCaptureAccess();
}
