using System.Diagnostics;

namespace Anaquel.Mac;

internal static class MacAppBundleService
{
    public static bool IsAppBundle(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            return fullPath.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(fullPath)
                && File.Exists(Path.Combine(fullPath, "Contents", "Info.plist"));
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static async Task LaunchAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("El lanzamiento de aplicaciones .app requiere macOS.");
        var fullPath = Path.GetFullPath(path);
        if (!IsAppBundle(fullPath)) throw new InvalidOperationException("La ruta no apunta a una aplicación .app válida con Contents/Info.plist.");

        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add("-a");
        start.ArgumentList.Add(fullPath);
        await RunProcessAsync(start, TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
    }

    internal static async Task RunProcessAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        start.RedirectStandardError = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Launch Services.");
        var standardError = process.StandardError.ReadToEndAsync();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try { await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(cleanupTimeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            try { await standardError.WaitAsync(cleanupTimeout.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            throw new TimeoutException($"Launch Services no respondió en {timeout.TotalSeconds:0} segundos.");
        }

        var error = (await standardError.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                ? "Launch Services no pudo abrir la aplicación."
                : "Launch Services no pudo abrir la aplicación: " + error);
        }
    }
}
