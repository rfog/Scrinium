using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Anaquel.Mac;

internal static class LmStudioEndpointDiscovery
{
    private static readonly Regex PortPattern = new(@"\b(?:port|puerto)\s*[:=]?\s*(\d{1,5})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static int? ParsePort(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var match = PortPattern.Match(status);
        return match.Success && int.TryParse(match.Groups[1].Value, out var port) && port is > 0 and <= 65535
            ? port
            : null;
    }

    public static async Task<string?> DiscoverEndpointAsync(CancellationToken cancellationToken)
    {
        var executable = FindCli();
        if (executable is null) return null;

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("server");
        start.ArgumentList.Add("status");

        using var process = Process.Start(start);
        if (process is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try { await process.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { }
            try { await Task.WhenAll(stdout, stderr); }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return null;
        }

        var output = await stdout + "\n" + await stderr;
        if (process.ExitCode != 0) return null;
        var port = ParsePort(output);
        return port is null ? null : $"http://127.0.0.1:{port.Value}/v1";
    }

    private static string? FindCli()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var candidates = new List<string>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile)) candidates.Add(Path.Combine(userProfile, ".lmstudio", "bin", "lms"));
        var searchPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(searchPath))
            candidates.AddRange(searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => Path.Combine(directory, "lms")));
        return candidates.FirstOrDefault(File.Exists);
    }
}
