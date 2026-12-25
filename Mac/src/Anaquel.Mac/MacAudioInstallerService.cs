using System.Diagnostics;
using System.Text;

namespace Anaquel.Mac;

internal static class MacAudioInstallerService
{
    public static async Task<string> LaunchInTerminalAsync(string toolsDirectory, string modelFile)
    {
        if (!OperatingSystem.IsMacOS()) return "El instalador de audio solo está disponible en macOS.";
        if (toolsDirectory.Contains('\0') || modelFile.Contains('\0'))
            return "La ruta o el nombre del modelo contiene un carácter no válido para Terminal.";
        if (toolsDirectory.Contains('\n') || toolsDirectory.Contains('\r') || modelFile.Contains('\n') || modelFile.Contains('\r'))
            return "La ruta o el nombre contiene un salto de línea y no se puede pasar a Terminal con seguridad.";
        var script = Path.Combine(AppContext.BaseDirectory, "scripts", "install-audio-tools.sh");
        if (!File.Exists(script)) return "No se encuentra el instalador incluido con Scrinium: " + script;

        var shellCommand = "/bin/bash " + ShellQuote(script) + " " + ShellQuote(toolsDirectory) + " " + ShellQuote(modelFile);
        var appleScript = "tell application id \"com.apple.Terminal\"\nactivate\ndo script " + AppleScriptQuote(shellCommand) + "\nend tell";
        try
        {
            await RunAppleScriptAsync("/usr/bin/osascript", appleScript, TimeSpan.FromSeconds(15)).ConfigureAwait(true);
            return "Terminal se ha abierto. Al terminar la instalación, pulsa «Comprobar herramientas».";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception)
        { return "No se pudo abrir el instalador en Terminal: " + ExplainAppleEventsFailure(ex.Message); }
    }

    internal static async Task RunAppleScriptAsync(string executable, string script, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, false),
            StandardErrorEncoding = new UTF8Encoding(false, false),
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add(script);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar AppleScript.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var detail = string.Join(" ", new[] { stderr.Trim(), stdout.Trim() }.Where(value => value.Length > 0));
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "AppleScript terminó con código " + process.ExitCode : ExplainAppleEventsFailure(detail));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException($"AppleScript no respondió en {timeout.TotalSeconds:0} segundos.");
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    internal static string ExplainAppleEventsFailure(string detail)
    {
        if (detail.Contains("-1743", StringComparison.Ordinal) ||
            detail.Contains("not authorized to send apple events", StringComparison.OrdinalIgnoreCase))
            return "macOS denegó a Scrinium el control de Terminal. En Ajustes del Sistema > Privacidad y seguridad > Automatización, permite a Scrinium controlar Terminal y vuelve a intentar. Detalle: " + detail;
        return detail;
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    private static string AppleScriptQuote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
