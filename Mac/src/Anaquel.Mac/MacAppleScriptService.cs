using System.Diagnostics;
using System.Text;

namespace Anaquel.Mac;

internal static class MacAppleScriptService
{
    public static string SelectionCopyScript =>
        "delay 0.4\ntell application \"System Events\" to keystroke \"c\" using {command down}\ndelay 0.25";

    public static Task RunSelectionCopyAsync(CancellationToken cancellationToken = default) =>
        RunAsync("/usr/bin/osascript", SelectionCopyScript, TimeSpan.FromSeconds(12), cancellationToken);

    internal static async Task RunAsync(string executable, string script, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executable)) throw new ArgumentException("Falta el ejecutable de AppleScript.", nameof(executable));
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
                if (IsAutomationDenied(detail))
                    throw new MacAutomationPermissionException(ExplainFailure(detail));
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                    ? "macOS no permitió enviar ⌘C. En Privacidad y seguridad, permite a la app de lanzamiento controlar System Events y usar Accesibilidad."
                    : ExplainFailure(detail));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException("System Events no respondió en 12 segundos. Comprueba los permisos de Automatización y Accesibilidad de la app de lanzamiento.");
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    internal static string ExplainFailure(string detail)
    {
        if (IsAutomationDenied(detail))
            return "macOS denegó la automatización de System Events. Abre Ajustes del Sistema > Privacidad y seguridad > Automatización y permite a Scrinium controlar System Events. Si aún falla, revisa también Accesibilidad y vuelve a abrir Anaquel. Detalle: " + detail;
        return detail;
    }

    internal static bool IsAutomationDenied(string detail) =>
        detail.Contains("-1743", StringComparison.Ordinal) ||
        detail.Contains("not authorized to send apple events", StringComparison.OrdinalIgnoreCase) ||
        detail.Contains("no autorizado para enviar eventos Apple", StringComparison.OrdinalIgnoreCase);

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

internal sealed class MacAutomationPermissionException(string message) : InvalidOperationException(message);
